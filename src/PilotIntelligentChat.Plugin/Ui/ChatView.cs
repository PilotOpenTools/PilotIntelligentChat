using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using PilotIntelligentChat.Core.Acp;
using PilotIntelligentChat.Core.Agent;
using PilotIntelligentChat.Core.Chat;
using PilotIntelligentChat.Core.Extensions;
using PilotIntelligentChat.Core.History;
using PilotIntelligentChat.Core.Pilot;
using PilotIntelligentChat.Core.Settings;
using PilotIntelligentChat.Plugin.Hosting;

namespace PilotIntelligentChat.Plugin.Ui
{
    /// <summary>
    /// Вкладка чата: список чатов слева, справа беседа, шапка с провайдером, моделью и режимом записи, поле ввода, карточки подтверждения.
    /// Разметка собрана в коде (без XAML), чтобы проект собирался и проверялся в любой среде.
    /// События агента приходят из фоновых потоков и переносятся в UI-поток методом Post.
    /// </summary>
    internal sealed class ChatView : Grid, IDisposable
    {
        private static readonly string[] ModeNames = { "Только чтение", "Запись с подтверждением" };

        private readonly ChatHost _host;
        private readonly Dispatcher _ui;
        private readonly ColumnDefinition _sidebarColumn = new ColumnDefinition { Width = new GridLength(250) };
        private UIElement _sidebar;
        private readonly ListBox _chatList = new ListBox { BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        private readonly StackPanel _transcript = new StackPanel { Margin = new Thickness(12, 8, 12, 8) };
        private readonly ScrollViewer _scroll;
        private readonly TextBox _input;
        private readonly Button _send;
        private readonly Button _stop;
        private readonly ComboBox _mode;
        private readonly ComboBox _provider = new ComboBox { MinWidth = 150, Margin = new Thickness(0, 0, 6, 0), DisplayMemberPath = "Name", SelectedValuePath = "Id", VerticalAlignment = VerticalAlignment.Center };
        private readonly ComboBox _model = new ComboBox { Width = 220, IsEditable = true, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly Button _refreshModels = new Button { Content = "↻", Width = 26, Margin = new Thickness(0, 0, 8, 0), ToolTip = "Получить список моделей у провайдера" };
        private readonly TextBlock _status;
        private readonly TextBlock _agentInfo;
        private readonly List<DecisionCard> _openCards = new List<DecisionCard>();
        private readonly Dictionary<string, TextBlock> _toolLines = new Dictionary<string, TextBlock>();

        private ChatRecord _record;
        private ChatSession _session;
        private IAgentConnection _connection;
        private ChatRecorder _recorder;
        private JArray _pendingRestore;
        private string _sessionEngine;
        private AssistantMessage _assistant;
        private bool _busy;
        private bool _updatingMode;
        private bool _updatingHeader;
        private bool _updatingList;
        private int _generation;
        private int _disposed;

        public ChatView(ChatHost host)
        {
            _host = host;
            _ui = host.Ui;
            AutomationProperties.SetName(this, ChatHost.Title);
            ColumnDefinitions.Add(_sidebarColumn);
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var sidebar = BuildSidebar();
            _sidebar = sidebar;
            SetColumn(sidebar, 0);
            Children.Add(sidebar);

            var main = new Grid();
            main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            SetColumn(main, 1);
            Children.Add(main);

            // ---- шапка ----
            // WrapPanel: на узком окне элементы шапки переносятся на вторую строку и не обрезаются.
            var header = new WrapPanel { Margin = new Thickness(8, 8, 12, 4) };
            var toggle = new Button { Content = "☰", Width = 30, Margin = new Thickness(0, 0, 8, 0), ToolTip = "Показать или скрыть список чатов", VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(toggle, UiIds.Sidebar);
            toggle.Click += (s, e) => ToggleSidebar();

            var providerItem = new Style(typeof(ComboBoxItem));
            providerItem.Setters.Add(new Setter(AutomationProperties.NameProperty, new System.Windows.Data.Binding("Name")));
            _provider.ItemContainerStyle = providerItem;
            AutomationProperties.SetAutomationId(_provider, UiIds.Provider);
            AutomationProperties.SetName(_provider, "Провайдер");
            _provider.SelectionChanged += OnProviderSelected;
            AutomationProperties.SetAutomationId(_model, UiIds.Model);
            AutomationProperties.SetName(_model, "Модель");
            _model.SelectionChanged += (s, e) => CommitModel();
            _model.AddHandler(TextBoxBase.LostFocusEvent, new RoutedEventHandler((s, e) => CommitModel()));
            _model.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    CommitModel();
                    e.Handled = true;
                }
            };
            AutomationProperties.SetAutomationId(_refreshModels, UiIds.RefreshModels);
            _refreshModels.Click += async (s, e) => await RefreshModelsAsync();

            _mode = new ComboBox { MinWidth = 190, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, ItemsSource = ModeNames, ToolTip = "Только чтение: агент не видит инструментов записи. Запись: каждое изменение подтверждается карточкой в этом окне." };
            AutomationProperties.SetAutomationId(_mode, UiIds.Mode);
            AutomationProperties.SetName(_mode, "Режим записи");
            _mode.SelectedIndex = host.Mode.Mode == WriteMode.ReadWrite ? 1 : 0;
            _mode.SelectionChanged += OnModeSelected;
            host.Mode.Changed += OnModeChangedElsewhere;

            var settings = new Button { Content = "Настройки", Padding = new Thickness(10, 3, 10, 3), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(settings, UiIds.Settings);
            settings.Click += (s, e) => RunGuarded(OpenSettings);
            _refreshModels.VerticalAlignment = VerticalAlignment.Center;

            _agentInfo = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = SystemColors.GrayTextBrush, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 280, Margin = new Thickness(0, 0, 8, 0) };
            header.Children.Add(toggle);
            header.Children.Add(_agentInfo);
            header.Children.Add(_provider);
            header.Children.Add(_model);
            header.Children.Add(_refreshModels);
            header.Children.Add(_mode);
            header.Children.Add(settings);
            SetRow(header, 0);
            main.Children.Add(header);

            // ---- беседа ----
            _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _transcript };
            AutomationProperties.SetAutomationId(_transcript, UiIds.Transcript);
            SetRow(_scroll, 1);
            main.Children.Add(_scroll);

            // ---- ввод ----
            var footer = new Grid { Margin = new Thickness(12, 4, 12, 10) };
            footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _input = new TextBox
            {
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 48,
                MaxHeight = 160,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(6),
                ToolTip = "Enter отправляет, Shift+Enter переносит строку. /help показывает команды чата.",
            };
            AutomationProperties.SetAutomationId(_input, UiIds.Input);
            AutomationProperties.SetName(_input, "Сообщение агенту");
            _input.PreviewKeyDown += OnInputKeyDown;
            SetColumn(_input, 0);

            var actions = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
            _send = new Button { Content = "Отправить", Padding = new Thickness(14, 6, 14, 6) };
            AutomationProperties.SetAutomationId(_send, UiIds.Send);
            _send.Click += (s, e) => Send();
            _stop = new Button { Content = "Стоп", Padding = new Thickness(14, 6, 14, 6), Visibility = Visibility.Collapsed };
            AutomationProperties.SetAutomationId(_stop, UiIds.Stop);
            _stop.Click += (s, e) => _session?.CancelTurn();
            actions.Children.Add(_send);
            actions.Children.Add(_stop);
            SetColumn(actions, 1);

            _status = new TextBlock { Margin = new Thickness(0, 4, 0, 0), FontSize = 12, Foreground = SystemColors.GrayTextBrush, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetAutomationId(_status, UiIds.Status);
            SetRow(_status, 1);
            SetColumnSpan(_status, 2);

            footer.Children.Add(_input);
            footer.Children.Add(actions);
            footer.Children.Add(_status);
            SetRow(footer, 2);
            main.Children.Add(footer);

            _host.SettingsChanged += OnSettingsChanged;
            Loaded += (s, e) => _input.Focus();
            _record = NewRecord();
            ShowWelcome();
            UpdateHeader();
            RefreshList();
            SetStatus("Готов к работе.");
        }

        // ---- левая панель: чаты ----

        private UIElement BuildSidebar()
        {
            var panel = new DockPanel { Background = SystemColors.ControlLightBrush };
            var top = new DockPanel { Margin = new Thickness(10, 10, 10, 6) };
            var newChat = new Button { Content = "＋ Новый чат", Padding = new Thickness(10, 4, 10, 4) };
            AutomationProperties.SetAutomationId(newChat, UiIds.NewChat);
            newChat.Click += (s, e) => RunGuarded(StartNewChat);
            top.Children.Add(newChat);
            DockPanel.SetDock(top, Dock.Top);
            panel.Children.Add(top);

            var clear = new Button { Content = "Очистить историю…", Margin = new Thickness(10, 6, 10, 10), Padding = new Thickness(8, 3, 8, 3), Visibility = Visibility.Visible };
            clear.Click += (s, e) => RunGuarded(ClearHistory);
            DockPanel.SetDock(clear, Dock.Bottom);
            panel.Children.Add(clear);

            AutomationProperties.SetAutomationId(_chatList, UiIds.ChatList);
            _chatList.Background = Brushes.Transparent;
            ScrollViewer.SetHorizontalScrollBarVisibility(_chatList, ScrollBarVisibility.Disabled); // длинные названия обрезаются многоточием, а не уходят в горизонтальную прокрутку
            _chatList.SelectionChanged += OnChatSelected;
            panel.Children.Add(_chatList);

            var border = new Border { BorderBrush = SystemColors.ControlDarkBrush, BorderThickness = new Thickness(0, 0, 1, 0), Child = panel };
            return border;
        }

        private void ToggleSidebar()
        {
            var show = _sidebarColumn.Width.Value <= 0;
            _sidebarColumn.Width = show ? new GridLength(250) : new GridLength(0);
            // Скрытый элемент закрывает и открытую подсказку списка: иначе она зависает над беседой.
            if (_sidebar != null)
                _sidebar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            // Подсказка, открытая над списком, сама не закрывается при скрытии (курсор не двигался): закрываем явно.
            if (!show)
                CloseListToolTips();
        }

        private void CloseListToolTips()
        {
            foreach (var entry in _chatList.Items)
            {
                if (entry is ListBoxItem item && item.ToolTip is ToolTip tip && tip.IsOpen)
                    tip.IsOpen = false;
            }
        }

        private void RefreshList()
        {
            _updatingList = true;
            try
            {
                _chatList.Items.Clear();
                ListBoxItem selected = null;
                foreach (var summary in _host.History.List())
                {
                    var item = BuildListItem(summary);
                    _chatList.Items.Add(item);
                    if (_record != null && summary.Id == _record.Id)
                        selected = item;
                }
                _chatList.SelectedItem = selected;
                if (_chatList.Items.Count == 0)
                {
                    _chatList.Items.Add(new ListBoxItem
                    {
                        Content = new TextBlock
                        {
                            Text = _host.Settings.SaveHistory ? "Здесь появятся ваши чаты." : "История чатов выключена в настройках.",
                            Foreground = SystemColors.GrayTextBrush,
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(4),
                        },
                        IsEnabled = false,
                    });
                    AutomationProperties.SetName((DependencyObject)_chatList.Items[0], "Список чатов пуст");
                }
            }
            finally
            {
                _updatingList = false;
            }
        }

        private ListBoxItem BuildListItem(ChatSummary summary)
        {
            var title = new TextBlock { Text = summary.Title, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold };
            var sub = new TextBlock
            {
                Text = summary.UpdatedUtc.ToLocalTime().ToString("dd.MM HH:mm") + (string.IsNullOrWhiteSpace(summary.Model) ? "" : " · " + summary.Model),
                FontSize = 11,
                Foreground = SystemColors.GrayTextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var content = new StackPanel { Margin = new Thickness(2, 3, 2, 3) };
            content.Children.Add(title);
            content.Children.Add(sub);

            var item = new ListBoxItem { Content = content, Tag = summary.Id, ToolTip = new ToolTip { Content = summary.Title } };
            AutomationProperties.SetName(item, summary.Title); // иначе читалки экрана и автотесты видят имя типа ListBoxItem
            var menu = new ContextMenu();
            var rename = new MenuItem { Header = "Переименовать…" };
            rename.Click += (s, e) => RunGuarded(() => RenameChat(summary));
            var delete = new MenuItem { Header = "Удалить" };
            delete.Click += (s, e) => RunGuarded(() => DeleteChat(summary));
            menu.Items.Add(rename);
            menu.Items.Add(delete);
            item.ContextMenu = menu;
            return item;
        }

        private void OnChatSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingList || !(_chatList.SelectedItem is ListBoxItem item) || !(item.Tag is string id))
                return;
            if (_record != null && _record.Id == id)
                return;
            OpenChat(id);
        }

        private void RenameChat(ChatSummary summary)
        {
            var title = TextPrompt.Ask(OwnerWindow(), "Переименовать чат", "Название чата:", summary.Title);
            if (title == null)
                return;
            _host.History.Rename(summary.Id, title);
            if (_record != null && _record.Id == summary.Id)
                _record.Title = title;
            RefreshList();
        }

        private void DeleteChat(ChatSummary summary)
        {
            if (Confirm("Удалить чат «" + summary.Title + "»?", MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            _host.History.Delete(summary.Id);
            if (_record != null && _record.Id == summary.Id)
                StartNewChat();
            else
                RefreshList();
        }

        private void ClearHistory()
        {
            if (_host.History.List().Count == 0)
                return;
            if (Confirm("Удалить все сохранённые чаты? Это нельзя отменить.", MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            _host.History.Clear();
            StartNewChat();
        }

        // ---- открытие сохранённого чата ----

        private void OpenChat(string id)
        {
            var record = _host.History.Load(id);
            if (record == null)
            {
                Add(MessageFactory.Error("Не удалось прочитать чат: файл повреждён или удалён."));
                RefreshList();
                return;
            }

            ResetSession();
            _record = record;
            _transcript.Children.Clear();
            Render(record);

            var current = _host.Settings.EngineId;
            if (record.EngineId == EngineIds.BuiltIn && current == EngineIds.BuiltIn && record.AgentHistory != null)
            {
                _pendingRestore = record.AgentHistory;
            }
            else
            {
                Add(MessageFactory.Notice("Продолжение этого чата начнёт новую беседу без памяти о прежней: чат вёл другой агент («" + EngineProfiles.DisplayName(record.EngineId ?? current) + "») или контекст не сохранился."));
            }
            SetStatus("Открыт чат «" + record.Title + "».");
            _input.Focus();
        }

        /// <summary>Показывает сохранённую беседу так же, как она выглядела в живом чате.</summary>
        private void Render(ChatRecord record)
        {
            AssistantMessage assistant = null;
            foreach (var item in record.Items)
            {
                switch (item.Kind)
                {
                    case TranscriptKind.User:
                        assistant = null;
                        Add(MessageFactory.User(item.Text));
                        break;
                    case TranscriptKind.Thought:
                        assistant = assistant ?? AddAssistant();
                        assistant.AppendThought(item.Text);
                        break;
                    case TranscriptKind.Assistant:
                        assistant = assistant ?? AddAssistant();
                        assistant.AppendText(item.Text);
                        assistant.Complete();
                        break;
                    case TranscriptKind.Tool:
                        assistant = null;
                        Add(NewToolLine(item.Text, item.Status == "in_progress" || item.Status == "pending" ? "failed" : item.Status));
                        break;
                    case TranscriptKind.Notice:
                        Add(MessageFactory.Notice(item.Text));
                        break;
                    case TranscriptKind.Error:
                        Add(MessageFactory.Error(item.Text));
                        break;
                }
            }
            _scroll.ScrollToEnd();
        }

        private AssistantMessage AddAssistant()
        {
            var message = new AssistantMessage();
            Add(message);
            return message;
        }

        // ---- сообщения пользователя ----

        private void Send()
        {
            var typed = _input.Text.Trim();
            if (typed.Length == 0 || _busy)
                return;

            var resolved = SlashCommands.Resolve(typed, _host.Commands());
            if (resolved.Kind == SlashKind.Local)
            {
                _input.Clear();
                Add(MessageFactory.Notice(resolved.Text));
                return;
            }

            if (!EnsureSession())
                return;
            var toSend = resolved.Kind == SlashKind.Expanded ? resolved.Text : typed;
            _input.Clear();
            _assistant = null;
            Add(MessageFactory.User(typed));
            _recorder.UserMessage(typed);
            RefreshList();

            var session = _session;
            Task.Run(async () =>
            {
                try
                {
                    await session.SendAsync(toSend).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _host.Log.Write("send-crashed", ex.GetType().Name + ": " + ex.Message);
                    Post(() => Add(MessageFactory.Error("Внутренняя ошибка чата: " + ex.Message)));
                }
            });
        }

        private bool EnsureSession()
        {
            if (_session != null)
                return true;
            if (!_host.DatabaseAllowed)
            {
                Add(MessageFactory.Error("Чат отключён для этой базы («" + _host.Database + "»): список разрешённых баз в настройках — «" + _host.Settings.AllowedDatabases + "»."));
                return false;
            }
            try
            {
                var settings = _host.Settings;
                _record.EngineId = settings.EngineId;
                _record.Provider = settings.EngineId == EngineIds.BuiltIn ? settings.BuiltIn.Name : EngineProfiles.DisplayName(settings.EngineId);
                _record.Model = settings.ModelId;

                var generation = _generation;
                var gate = new GatedSink(this, generation);
                IAgentConnection connection = null;
                _recorder = new ChatRecorder(gate, _record, _host.History,
                    () => (connection as IRestorableAgent)?.ExportHistory(), _host.Log.Write);
                connection = _host.CreateConnection(_recorder);
                if (_pendingRestore != null && connection is IRestorableAgent restorable)
                    restorable.RestoreHistory(_pendingRestore);
                _pendingRestore = null;

                _connection = connection;
                _sessionEngine = settings.EngineId;
                _session = new ChatSession(connection, _recorder, _host.Log.Write);
                return true;
            }
            catch (EngineConfigurationException ex)
            {
                _recorder = null;
                Add(MessageFactory.Error(ex.Message));
                return false;
            }
        }

        private void OnInputKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                Send();
            }
        }

        // ---- режим записи ----

        private void OnModeSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingMode)
                return;
            var mode = _mode.SelectedIndex == 1 ? WriteMode.ReadWrite : WriteMode.ReadOnly;
            _host.Mode.Set(mode);
            _host.Log.Write("write-mode", mode.ToString());
            Add(MessageFactory.Notice(mode == WriteMode.ReadWrite
                ? "Запись включена: агент сможет менять атрибуты и создавать объекты в Pilot, а при доступе к файлам и писать файлы. Каждое изменение подтверждается карточкой."
                : "Режим «Только чтение»: инструменты записи недоступны агенту."));
        }

        private void OnModeChangedElsewhere(object sender, EventArgs e) => Post(() =>
        {
            _updatingMode = true;
            _mode.SelectedIndex = _host.Mode.Mode == WriteMode.ReadWrite ? 1 : 0;
            _updatingMode = false;
        });

        // ---- провайдер, модель, настройки ----

        private void OnSettingsChanged(object sender, EventArgs e) => Post(() =>
        {
            var interrupted = _busy;
            UpdateHeader();
            RefreshList();
            if (_sessionEngine != null && _sessionEngine != _host.Settings.EngineId)
            {
                StartNewChat();
                return;
            }
            // Тот же агент: беседа продолжается с новыми настройками, историю сообщений переносим в новое соединение.
            KeepHistoryAndReset();
            if (interrupted)
                Add(MessageFactory.Notice("Ответ прерван: настройки изменены. Задайте вопрос ещё раз, чат продолжится с новыми настройками."));
            SetStatus("Настройки применены.");
        });

        private void OnProviderSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingHeader || !(_provider.SelectedValue is string id))
                return;
            if (id == _host.Settings.ActiveProviderId)
                return;
            var settings = _host.Settings.Clone();
            var provider = settings.Providers.FirstOrDefault(p => p.Id == id);
            if (provider == null)
                return;
            settings.ActiveProviderId = id;
            settings.ModelId = !string.IsNullOrWhiteSpace(provider.LastModel) ? provider.LastModel : provider.Models.FirstOrDefault() ?? "";
            _host.ApplySettings(settings);
        }

        private void CommitModel()
        {
            if (_updatingHeader)
                return;
            var text = (_model.Text ?? "").Trim();
            if (text == (_host.Settings.ModelId ?? ""))
                return;
            var settings = _host.Settings.Clone();
            settings.ModelId = text;
            settings.BuiltIn.LastModel = text;
            _host.ApplySettings(settings);
        }

        private async Task RefreshModelsAsync()
        {
            var providerId = _host.Settings.ActiveProviderId;
            _refreshModels.IsEnabled = false;
            SetStatus("Запрашиваю список моделей…");
            try
            {
                var models = await Task.Run(() => _host.RefreshModelsAsync(providerId, CancellationToken.None));
                UpdateHeader();
                Add(MessageFactory.Notice("Моделей у провайдера: " + models.Count + (models.Count == 0 ? ". Введите имя модели вручную." : ". Выберите её в списке.")));
                SetStatus("Готов к работе.");
            }
            catch (AgentException ex)
            {
                Add(MessageFactory.Error(ex.Message));
                SetStatus("Список моделей получить не удалось.");
            }
            finally
            {
                _refreshModels.IsEnabled = true;
            }
        }

        private void UpdateHeader()
        {
            var settings = _host.Settings;
            var builtIn = settings.EngineId == EngineIds.BuiltIn;
            _updatingHeader = true;
            try
            {
                _provider.Visibility = _model.Visibility = _refreshModels.Visibility = builtIn ? Visibility.Visible : Visibility.Collapsed;
                if (builtIn)
                {
                    _provider.ItemsSource = settings.Providers.ToList();
                    _provider.SelectedValue = settings.BuiltIn.Id;
                    var models = new List<string>(settings.BuiltIn.Models);
                    if (!string.IsNullOrWhiteSpace(settings.ModelId) && !models.Contains(settings.ModelId))
                        models.Insert(0, settings.ModelId);
                    _model.ItemsSource = models;
                    _model.Text = settings.ModelId ?? "";
                    _agentInfo.Text = "";
                }
                else
                {
                    var text = EngineProfiles.DisplayName(settings.EngineId);
                    if (!string.IsNullOrWhiteSpace(settings.ModelId))
                        text += " · " + settings.ModelId;
                    _agentInfo.Text = text;
                }
            }
            finally
            {
                _updatingHeader = false;
            }
            _agentInfo.ToolTip = "База: " + _host.Database + " (" + _host.Server + ")";
        }

        private void OpenSettings()
        {
            var owner = OwnerWindow();
            var window = new SettingsWindow(_host) { Owner = owner };
            if (owner == null)
                window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.ShowDialog();
        }

        /// <summary>Окно клиента для диалогов. Вид во вкладке не всегда принадлежит Window (GetWindow возвращает null), тогда берём главное окно приложения.</summary>
        private Window OwnerWindow() => Window.GetWindow(this) ?? Application.Current?.MainWindow;

        private MessageBoxResult Confirm(string text, MessageBoxImage image)
        {
            var owner = OwnerWindow();
            return owner != null
                ? MessageBox.Show(owner, text, ChatHost.Title, MessageBoxButton.YesNo, image)
                : MessageBox.Show(text, ChatHost.Title, MessageBoxButton.YesNo, image);
        }

        // ---- новый чат, сброс соединения ----

        private ChatRecord NewRecord()
        {
            var settings = _host.Settings;
            return new ChatRecord
            {
                EngineId = settings.EngineId,
                Provider = settings.EngineId == EngineIds.BuiltIn ? settings.BuiltIn.Name : EngineProfiles.DisplayName(settings.EngineId),
                Model = settings.ModelId,
            };
        }

        private void StartNewChat()
        {
            ResetSession();
            _record = NewRecord();
            _pendingRestore = null;
            _transcript.Children.Clear();
            ShowWelcome();
            RefreshList();
            SetStatus("Новый чат.");
            _input.Focus();
        }

        /// <summary>Закрывает соединение с агентом и забывает его: события старого соединения больше не попадают в окно.</summary>
        private void ResetSession()
        {
            _generation++;
            CancelOpenCards();
            var old = _session;
            _session = null;
            _connection = null;
            _recorder = null;
            _sessionEngine = null;
            if (old != null)
                Task.Run(() => old.Dispose());
            _assistant = null;
            _toolLines.Clear();
            SetBusy(false);
        }

        /// <summary>Применяет новые настройки: соединение пересоздаётся при следующем сообщении, а история беседы переходит в него.</summary>
        private void KeepHistoryAndReset()
        {
            var exported = (_connection as IRestorableAgent)?.ExportHistory() ?? _pendingRestore;
            ResetSession();
            _pendingRestore = exported;
        }

        private void ShowWelcome()
        {
            var settings = _host.Settings;
            _transcript.Children.Add(new TextBlock { Text = "Чат с ИИ-агентом", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });

            var lines = new List<string>
            {
                "Агент работает от вашей учётной записи Pilot и видит только то, что доступно вам: ищет объекты, читает атрибуты и структуру, видит выбранное в обозревателе.",
                "Данные, которые запрашивает агент, уходят выбранной вами модели: " + Destination(settings) + ".",
                _host.Mode.Mode == WriteMode.ReadWrite
                    ? "Включён режим записи: каждое изменение подтверждается карточкой. Вернуться к чтению можно переключателем сверху."
                    : "Режим «Только чтение»: запись включается переключателем сверху и подтверждается карточкой на каждое изменение.",
            };
            if (settings.EngineId == EngineIds.BuiltIn)
            {
                var access = new List<string>();
                var folders = settings.Files.Enabled ? settings.Files.Folders.Where(f => !string.IsNullOrWhiteSpace(f.Path)).ToList() : new List<FolderGrant>();
                if (folders.Count > 0)
                    access.Add("файлы: " + string.Join("; ", folders.Select(f => f.Path + (f.Write ? " (чтение и запись)" : " (чтение)"))));
                if (settings.Web.Enabled)
                    access.Add("сеть: включена" + (string.IsNullOrWhiteSpace(settings.Web.AllowedHosts) ? ", каждый новый узел подтверждается" : ""));
                var servers = settings.McpServers.Count(s => s.Enabled);
                if (servers > 0)
                    access.Add("расширения (MCP): " + servers);
                lines.Add(access.Count == 0
                    ? "Доступ к файлам, сети и расширениям выключен: агент работает только с Pilot. Включается в настройках."
                    : "Дополнительный доступ: " + string.Join(" · ", access) + ". Pilot остаётся главным источником, остальное агент использует по запросу.");
                lines.Add("Команды чата: /help.");
            }
            foreach (var line in lines)
                _transcript.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });

            if (NeedsSetup(settings))
            {
                _transcript.Children.Add(new TextBlock
                {
                    Text = "Перед первым вопросом укажите провайдера и модель в настройках: адрес API, ключ и имя модели.",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Brushes.DarkOrange,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 4, 0, 6),
                });
            }
            if (!_host.DatabaseAllowed)
                _transcript.Children.Add(MessageFactory.Error("Чат отключён для базы «" + _host.Database + "». Разрешённые базы: " + settings.AllowedDatabases));
        }

        private static bool NeedsSetup(ChatSettings settings) =>
            settings.EngineId == EngineIds.BuiltIn && (string.IsNullOrWhiteSpace(settings.BuiltIn.BaseUrl) || string.IsNullOrWhiteSpace(settings.ModelId));

        private static string Destination(ChatSettings settings)
        {
            if (settings.EngineId == EngineIds.BuiltIn)
                return Uri.TryCreate(settings.BuiltIn.BaseUrl, UriKind.Absolute, out var uri) ? uri.Host : "адрес API не задан";
            return "через движок «" + EngineProfiles.DisplayName(settings.EngineId) + "» к провайдеру, указанному в его настройках";
        }

        // ---- IChatSink: события агента из фоновых потоков (через GatedSink) ----

        private void OnState(ChatState state, string detail) => Post(() =>
        {
            switch (state)
            {
                case ChatState.Starting:
                    SetBusy(true);
                    SetStatus("Запуск: " + detail + "…");
                    break;
                case ChatState.Busy:
                    SetBusy(true);
                    SetStatus("Агент отвечает…");
                    break;
                case ChatState.Failed:
                    SetBusy(false);
                    SetStatus("Агент недоступен. Исправьте настройки или повторите сообщение.");
                    break;
                case ChatState.Stopped:
                    SetBusy(false);
                    break;
                default:
                    SetBusy(false);
                    SetStatus("Готов к работе.");
                    break;
            }
        });

        private void OnAssistantText(string chunk) => Post(() =>
        {
            CurrentAssistant().AppendText(chunk);
            ScrollToEndIfAtBottom();
        });

        private void OnAssistantThought(string chunk) => Post(() => CurrentAssistant().AppendThought(chunk));

        private void OnToolActivity(string id, string title, string status) => Post(() =>
        {
            _assistant?.Complete();
            _assistant = null; // следующий текст ответа идёт новым блоком под вызовом инструмента
            if (!_toolLines.TryGetValue(id, out var line))
            {
                line = NewToolLine(title, status);
                _toolLines[id] = line;
                Add(line);
            }
            else
            {
                FillToolLine(line, string.IsNullOrWhiteSpace(title) ? (string)line.Tag : title, status);
            }
        });

        private void OnTurnFinished(string stopReason) => Post(() =>
        {
            _assistant?.Complete();
            _assistant = null;
            var notice = ChatTexts.StopNotice(stopReason);
            if (notice != null)
                Add(MessageFactory.Notice(notice));
            RefreshList();
        });

        private void OnError(string message) => Post(() =>
        {
            _assistant?.Complete();
            _assistant = null;
            Add(MessageFactory.Error(message));
            RefreshList();
        });

        private void OnNotice(string message) => Post(() => Add(MessageFactory.Notice(message)));

        /// <summary>Приёмник событий одного соединения: после сброса соединения его события в окно уже не попадают.</summary>
        private sealed class GatedSink : IChatSink
        {
            private readonly ChatView _view;
            private readonly int _generation;

            public GatedSink(ChatView view, int generation)
            {
                _view = view;
                _generation = generation;
            }

            private bool Live => _view._generation == _generation;

            public void StateChanged(ChatState state, string detail)
            {
                if (Live)
                    _view.OnState(state, detail);
            }

            public void AssistantText(string chunk)
            {
                if (Live)
                    _view.OnAssistantText(chunk);
            }

            public void AssistantThought(string chunk)
            {
                if (Live)
                    _view.OnAssistantThought(chunk);
            }

            public void ToolActivity(string id, string title, string status)
            {
                if (Live)
                    _view.OnToolActivity(id, title, status);
            }

            public void TurnFinished(string stopReason)
            {
                if (Live)
                    _view.OnTurnFinished(stopReason);
            }

            public void Error(string message)
            {
                if (Live)
                    _view.OnError(message);
            }

            public void Notice(string message)
            {
                if (Live)
                    _view.OnNotice(message);
            }

            public Task<string> AskPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation) =>
                Live ? _view.AskPermissionAsync(request, cancellation) : Task.FromResult<string>(null);
        }

        /// <summary>Вопрос внешнего движка о разрешении. Для настроенных нами движков он приходит только если включено двойное подтверждение или запрошено что-то необычное.</summary>
        private async Task<string> AskPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation)
        {
            var card = await _ui.InvokeAsync(() =>
            {
                _assistant = null;
                var lines = new List<string>();
                if (!string.IsNullOrWhiteSpace(request.Kind))
                    lines.Add("Тип: " + request.Kind);
                if (!string.IsNullOrWhiteSpace(request.RawInput))
                    lines.Add(request.RawInput.Length > 600 ? request.RawInput.Substring(0, 600) + "…" : request.RawInput);
                var buttons = request.Options.Select((o, i) => new CardButton(string.IsNullOrWhiteSpace(o.Name) ? o.OptionId : o.Name, UiIds.PermissionPrefix + i)).ToList();
                var created = new DecisionCard("Движок «" + (request.Title ?? "инструмент") + "» просит разрешение", lines, buttons, Brushes.SteelBlue);
                AddCard(created);
                return created;
            }).Task.ConfigureAwait(false);

            using (cancellation.Register(() => Post(() => card.Resolve(-1, "отменено"))))
            {
                var index = await card.Result.ConfigureAwait(false);
                return index >= 0 && index < request.Options.Length ? request.Options[index].OptionId : null;
            }
        }

        /// <summary>Карточка подтверждения записи в Pilot, на диск или вызова расширения. Показывается всегда, какой бы агент ни работал: это граница безопасности.</summary>
        public async Task<ConfirmationDecision> RequestConfirmationAsync(ConfirmationRequest request, TimeSpan timeout, CancellationToken cancellation)
        {
            var card = await _ui.InvokeAsync(() =>
            {
                _assistant = null;
                var lines = new List<string>(request.Lines ?? new string[0])
                {
                    "Ожидает вашего решения до " + DateTime.Now.Add(timeout).ToString("HH:mm:ss") + ".",
                };
                var created = new DecisionCard("Агент просит: " + request.Title, lines,
                    new[] { new CardButton("Подтвердить", UiIds.Approve), new CardButton("Отклонить", UiIds.Reject) }, Brushes.DarkOrange);
                AddCard(created);
                SetStatus("Ожидается ваше решение.");
                return created;
            }).Task.ConfigureAwait(false);

            using (cancellation.Register(() => Post(() => card.Resolve(-1, "отменено"))))
            {
                var finished = await Task.WhenAny(card.Result, Task.Delay(timeout)).ConfigureAwait(false);
                if (finished != card.Result)
                {
                    Post(() => card.Resolve(-1, "время ожидания вышло"));
                    return ConfirmationDecision.TimedOut;
                }
                var index = await card.Result.ConfigureAwait(false);
                if (index == 0)
                    return ConfirmationDecision.Approved;
                if (index == 1)
                    return ConfirmationDecision.Rejected;
                return cancellation.IsCancellationRequested || Volatile.Read(ref _disposed) == 1 ? ConfirmationDecision.Cancelled : ConfirmationDecision.TimedOut;
            }
        }

        // ---- вспомогательное ----

        private AssistantMessage CurrentAssistant()
        {
            if (_assistant == null)
            {
                _assistant = new AssistantMessage();
                Add(_assistant);
            }
            return _assistant;
        }

        private static TextBlock NewToolLine(string title, string status)
        {
            var line = new TextBlock { FontSize = 12, Margin = new Thickness(0, 2, 0, 2), TextTrimming = TextTrimming.CharacterEllipsis };
            FillToolLine(line, title, status);
            return line;
        }

        private static void FillToolLine(TextBlock line, string title, string status)
        {
            var label = string.IsNullOrWhiteSpace(title) ? "инструмент" : title;
            line.Tag = label;
            line.Text = "▸ " + label + " — " + ChatTexts.ToolStatus(status);
            line.ToolTip = label;
            line.Foreground = status == "failed" ? Brushes.Firebrick : SystemColors.GrayTextBrush;
        }

        private void AddCard(DecisionCard card)
        {
            _openCards.Add(card);
            _ = card.Result.ContinueWith(_ => Post(() => _openCards.Remove(card)));
            Add(card);
        }

        private void CancelOpenCards()
        {
            foreach (var card in _openCards.ToArray())
                card.Resolve(-1, "отменено");
            _openCards.Clear();
        }

        private void Add(UIElement element)
        {
            var atBottom = IsAtBottom();
            _transcript.Children.Add(element);
            if (atBottom)
                _scroll.ScrollToEnd();
        }

        private bool IsAtBottom() => _scroll.ScrollableHeight - _scroll.VerticalOffset < 40;

        private void ScrollToEndIfAtBottom()
        {
            if (IsAtBottom())
                _ui.BeginInvoke(new Action(_scroll.ScrollToEnd), DispatcherPriority.Background);
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _send.IsEnabled = !busy;
            _stop.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            _provider.IsEnabled = _model.IsEnabled = _refreshModels.IsEnabled = !busy;
        }

        private void SetStatus(string text) => _status.Text = text;

        private void Post(Action action)
        {
            if (Volatile.Read(ref _disposed) == 1)
                return;
            if (_ui.CheckAccess())
                RunGuarded(action);
            else
                _ui.BeginInvoke(new Action(() => RunGuarded(action)));
        }

        /// <summary>Исключение в обработчике события чата не должно уходить в Dispatcher клиента: оно могло бы закрыть вкладку или уронить клиент. Записываем его в журнал.</summary>
        private void RunGuarded(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                _host.Log.Write("ui-exception", new { type = ex.GetType().Name, ex.Message, stack = ex.StackTrace });
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
                return;
            _host.SettingsChanged -= OnSettingsChanged;
            _host.Mode.Changed -= OnModeChangedElsewhere;
            var session = _session;
            _session = null;
            session?.Dispose();
            foreach (var card in _openCards.ToArray())
                card.Resolve(-1, "отменено");
        }
    }
}
