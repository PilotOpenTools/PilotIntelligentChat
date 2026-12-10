using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PilotIntelligentChat.Core.Acp;
using PilotIntelligentChat.Core.Chat;
using PilotIntelligentChat.Core.Pilot;
using PilotIntelligentChat.Core.Settings;
using PilotIntelligentChat.Plugin.Hosting;

namespace PilotIntelligentChat.Plugin.Ui
{
    /// <summary>
    /// Вкладка чата: история беседы, поле ввода, переключатель режима записи, карточки подтверждения.
    /// Разметка собрана в коде (без XAML), чтобы проект собирался и проверялся в любой среде.
    /// События агента приходят из фоновых потоков и переносятся в UI-поток методом Post.
    /// </summary>
    internal sealed class ChatView : Grid, IChatSink, IDisposable
    {
        private static readonly string[] ModeNames = { "Только чтение", "Запись с подтверждением" };

        private readonly ChatHost _host;
        private readonly Dispatcher _ui;
        private readonly StackPanel _transcript = new StackPanel { Margin = new Thickness(12, 8, 12, 8) };
        private readonly ScrollViewer _scroll;
        private readonly TextBox _input;
        private readonly Button _send;
        private readonly Button _stop;
        private readonly ComboBox _mode;
        private readonly TextBlock _status;
        private readonly TextBlock _agentInfo;
        private readonly List<DecisionCard> _openCards = new List<DecisionCard>();
        private readonly Dictionary<string, TextBlock> _toolLines = new Dictionary<string, TextBlock>();

        private ChatSession _session;
        private AssistantMessage _assistant;
        private bool _busy;
        private bool _updatingMode;
        private int _disposed;

        public ChatView(ChatHost host)
        {
            _host = host;
            _ui = host.Ui;
            AutomationProperties.SetName(this, ChatHost.Title);

            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // ---- шапка ----
            var header = new DockPanel { Margin = new Thickness(12, 8, 12, 4), LastChildFill = true };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(buttons, Dock.Right);

            _mode = new ComboBox { Width = 190, Margin = new Thickness(0, 0, 8, 0), ItemsSource = ModeNames, ToolTip = "Только чтение: агент не видит инструментов записи. Запись: каждое изменение подтверждается карточкой в этом окне." };
            AutomationProperties.SetAutomationId(_mode, UiIds.Mode);
            AutomationProperties.SetName(_mode, "Режим записи");
            _mode.SelectedIndex = host.Mode.Mode == WriteMode.ReadWrite ? 1 : 0;
            _mode.SelectionChanged += OnModeSelected;
            host.Mode.Changed += OnModeChangedElsewhere;

            var newChat = new Button { Content = "Новый чат", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 8, 0) };
            AutomationProperties.SetAutomationId(newChat, UiIds.NewChat);
            newChat.Click += (s, e) => StartNewChat();

            var settings = new Button { Content = "Настройки", Padding = new Thickness(10, 3, 10, 3) };
            AutomationProperties.SetAutomationId(settings, UiIds.Settings);
            settings.Click += (s, e) => OpenSettings();

            buttons.Children.Add(_mode);
            buttons.Children.Add(newChat);
            buttons.Children.Add(settings);

            _agentInfo = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = SystemColors.GrayTextBrush, TextTrimming = TextTrimming.CharacterEllipsis };
            header.Children.Add(buttons);
            header.Children.Add(_agentInfo);
            SetRow(header, 0);
            Children.Add(header);

            // ---- история ----
            _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _transcript };
            AutomationProperties.SetAutomationId(_transcript, UiIds.Transcript);
            SetRow(_scroll, 1);
            Children.Add(_scroll);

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
                ToolTip = "Enter отправляет, Shift+Enter переносит строку",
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
            Children.Add(footer);

            _host.SettingsChanged += OnSettingsChanged;
            Loaded += (s, e) => _input.Focus();
            ShowWelcome();
            UpdateHeader();
            SetStatus("Готов к работе.");
        }

        // ---- сообщения пользователя ----

        private void Send()
        {
            var text = _input.Text.Trim();
            if (text.Length == 0 || _busy)
                return;
            if (!EnsureSession())
                return;
            _input.Clear();
            _assistant = null;
            Add(MessageFactory.User(text));
            var session = _session;
            Task.Run(async () =>
            {
                try
                {
                    await session.SendAsync(text).ConfigureAwait(false);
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
                var connection = _host.CreateConnection(this);
                _session = new ChatSession(connection, this, _host.Log.Write);
                return true;
            }
            catch (EngineConfigurationException ex)
            {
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
                ? "Запись включена: агент сможет менять атрибуты и создавать объекты, каждое изменение подтверждается карточкой."
                : "Режим «Только чтение»: инструменты записи недоступны агенту."));
        }

        private void OnModeChangedElsewhere(object sender, EventArgs e) => Post(() =>
        {
            _updatingMode = true;
            _mode.SelectedIndex = _host.Mode.Mode == WriteMode.ReadWrite ? 1 : 0;
            _updatingMode = false;
        });

        // ---- шапка, настройки, новый чат ----

        private void OnSettingsChanged(object sender, EventArgs e) => Post(() =>
        {
            StartNewChat();
            UpdateHeader();
        });

        private void UpdateHeader()
        {
            var settings = _host.Settings;
            var text = EngineProfiles.DisplayName(settings.EngineId);
            if (!string.IsNullOrWhiteSpace(settings.ModelId))
                text += " · " + settings.ModelId;
            if (settings.EngineId == EngineIds.BuiltIn && Uri.TryCreate(settings.BuiltIn.BaseUrl, UriKind.Absolute, out var uri))
                text += " · " + uri.Host;
            _agentInfo.Text = text;
            _agentInfo.ToolTip = "База: " + _host.Database + " (" + _host.Server + ")";
        }

        private void OpenSettings()
        {
            var window = new SettingsWindow(_host) { Owner = Window.GetWindow(this) };
            window.ShowDialog();
        }

        private void StartNewChat()
        {
            CancelOpenCards();
            var old = _session;
            _session = null;
            if (old != null)
                Task.Run(() => old.Dispose());
            _assistant = null;
            _busy = false;
            _toolLines.Clear();
            _transcript.Children.Clear();
            ShowWelcome();
            SetBusy(false);
            SetStatus("Новый чат.");
        }

        private void ShowWelcome()
        {
            var settings = _host.Settings;
            var title = new TextBlock { Text = "Чат с ИИ-агентом", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
            _transcript.Children.Add(title);

            var lines = new List<string>
            {
                "Агент работает от вашей учётной записи Pilot и видит только то, что доступно вам. Ищет объекты, читает атрибуты и структуру, видит выбранное в обозревателе.",
                "Данные объектов, которые запрашивает агент (названия, атрибуты, список файлов), уходят выбранной вами модели: " + Destination(settings) + ". Текстов документов агент не читает.",
                "Режим «Только чтение» включён по умолчанию. Запись включается переключателем сверху и подтверждается карточкой на каждое изменение.",
            };
            foreach (var line in lines)
                _transcript.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });

            if (NeedsSetup(settings))
            {
                _transcript.Children.Add(new TextBlock
                {
                    Text = "Перед первым вопросом укажите модель в настройках: адрес API, имя модели и ключ.",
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

        // ---- IChatSink: события агента из фоновых потоков ----

        public void StateChanged(ChatState state, string detail) => Post(() =>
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

        public void AssistantText(string chunk) => Post(() =>
        {
            var message = CurrentAssistant();
            message.AppendText(chunk);
            ScrollToEndIfAtBottom();
        });

        public void AssistantThought(string chunk) => Post(() => CurrentAssistant().AppendThought(chunk));

        public void ToolActivity(string id, string title, string status) => Post(() =>
        {
            _assistant = null; // следующий текст ответа идёт новым блоком под вызовом инструмента
            var label = string.IsNullOrWhiteSpace(title) ? "инструмент" : title;
            if (!_toolLines.TryGetValue(id, out var line))
            {
                line = new TextBlock { FontSize = 12, Foreground = SystemColors.GrayTextBrush, Margin = new Thickness(0, 2, 0, 2), TextTrimming = TextTrimming.CharacterEllipsis };
                _toolLines[id] = line;
                Add(line);
            }
            line.Text = "▸ " + label + " — " + ToolStatusText(status);
            line.Foreground = status == "failed" ? Brushes.Firebrick : SystemColors.GrayTextBrush;
        });

        public void TurnFinished(string stopReason) => Post(() =>
        {
            _assistant = null;
            switch (stopReason)
            {
                case "cancelled":
                    Add(MessageFactory.Notice("Ответ остановлен."));
                    break;
                case "max_tokens":
                    Add(MessageFactory.Notice("Ответ оборван: модель достигла предела длины."));
                    break;
                case "refusal":
                    Add(MessageFactory.Notice("Модель отказалась отвечать на этот запрос."));
                    break;
            }
        });

        public void Error(string message) => Post(() =>
        {
            _assistant = null;
            Add(MessageFactory.Error(message));
        });

        public void Notice(string message) => Post(() => Add(MessageFactory.Notice(message)));

        /// <summary>Вопрос внешнего движка о разрешении. Для настроенных нами движков он приходит только если включено двойное подтверждение или запрошено что-то необычное.</summary>
        public async Task<string> AskPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation)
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

        /// <summary>Карточка подтверждения записи в Pilot. Показывается всегда, какой бы агент ни работал: это граница безопасности.</summary>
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
                SetStatus("Ожидается ваше решение по изменению в Pilot.");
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

        private static string ToolStatusText(string status)
        {
            switch (status)
            {
                case "completed": return "готово";
                case "failed": return "ошибка";
                case "pending": return "ожидает";
                default: return "выполняется…";
            }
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
        }

        private void SetStatus(string text) => _status.Text = text;

        private void Post(Action action)
        {
            if (Volatile.Read(ref _disposed) == 1)
                return;
            if (_ui.CheckAccess())
                action();
            else
                _ui.BeginInvoke(action);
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
