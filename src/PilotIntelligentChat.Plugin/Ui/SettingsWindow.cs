using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Newtonsoft.Json.Linq;
using PilotIntelligentChat.Core.Acp;
using PilotIntelligentChat.Core.Agent;
using PilotIntelligentChat.Core.Chat;
using PilotIntelligentChat.Core.Pilot;
using PilotIntelligentChat.Core.Settings;
using PilotIntelligentChat.Plugin.Hosting;

namespace PilotIntelligentChat.Plugin.Ui
{
    /// <summary>Окно настроек чата: агент и модель, ключи, режим записи, ограничение по базам. Разметка в коде.</summary>
    internal sealed class SettingsWindow : Window
    {
        private static readonly KeyValuePair<string, string>[] Engines =
        {
            new KeyValuePair<string, string>(EngineIds.BuiltIn, "Встроенный агент (внутри Pilot, без внешних программ)"),
            new KeyValuePair<string, string>(EngineIds.OpenCode, "OpenCode (внешняя программа)"),
            new KeyValuePair<string, string>(EngineIds.Goose, "Goose (внешняя программа)"),
            new KeyValuePair<string, string>(EngineIds.Custom, "Другой ACP-движок (внешняя программа)"),
        };

        private static readonly KeyValuePair<string, string>[] Presets =
        {
            new KeyValuePair<string, string>("OpenAI", "https://api.openai.com/v1"),
            new KeyValuePair<string, string>("DeepSeek", "https://api.deepseek.com"),
            new KeyValuePair<string, string>("OpenRouter", "https://openrouter.ai/api/v1"),
            new KeyValuePair<string, string>("Ollama (локально)", "http://localhost:11434/v1"),
            new KeyValuePair<string, string>("LM Studio (локально)", "http://localhost:1234/v1"),
        };

        private readonly ChatHost _host;
        private readonly ChatSettings _settings;

        private readonly ComboBox _engine = new ComboBox();
        private readonly StackPanel _builtInPanel = new StackPanel();
        private readonly StackPanel _externalPanel = new StackPanel();
        private readonly StackPanel _openCodePanel = new StackPanel();

        private readonly ComboBox _preset = new ComboBox();
        private readonly TextBox _baseUrl = new TextBox();
        private readonly TextBox _model = new TextBox();
        private readonly TextBlock _modelLabel = new TextBlock { Margin = new Thickness(0, 0, 0, 2), TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _modelHint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = SystemColors.GrayTextBrush, Margin = new Thickness(0, 2, 0, 0) };
        private readonly PasswordBox _apiKey = new PasswordBox();
        private readonly CheckBox _clearKey = new CheckBox { Content = "Удалить сохранённый ключ" };
        private readonly TextBox _headers = Multiline(60);
        private readonly Button _test = new Button { Content = "Проверить подключение", Padding = new Thickness(12, 4, 12, 4), HorizontalAlignment = HorizontalAlignment.Left };
        private readonly TextBlock _testResult = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

        private readonly TextBox _path = new TextBox();
        private readonly TextBox _args = new TextBox();
        private readonly TextBox _env = Multiline(80);
        private readonly TextBox _overrideJson = Multiline(80);
        private readonly CheckBox _askAgent = new CheckBox
        {
            Content = "Двойное подтверждение: спрашивать разрешение у движка перед каждым вызовом инструмента (помимо карточки в Pilot)",
            Margin = new Thickness(0, 6, 0, 0),
        };

        private readonly ComboBox _defaultMode = new ComboBox { ItemsSource = new[] { "Только чтение", "Запись с подтверждением" } };
        private readonly TextBox _allowedDatabases = new TextBox();
        private readonly TextBox _instructions = Multiline(80);
        private CancellationTokenSource _testCancellation;

        public SettingsWindow(ChatHost host)
        {
            _host = host;
            _settings = host.Settings.Clone();

            Title = "Чат с ИИ: настройки";
            Width = 640;
            Height = 700;
            MinWidth = 520;
            MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var content = new StackPanel { Margin = new Thickness(16) };
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = content };
            root.Children.Add(scroll);

            BuildEngineSection(content);
            BuildBuiltInSection();
            BuildExternalSection();
            content.Children.Add(_builtInPanel);
            content.Children.Add(_externalPanel);
            BuildCommonSection(content);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16, 8, 16, 12) };
            var logs = new Button { Content = "Папка журналов", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 24, 0) };
            logs.Click += (s, e) => OpenLogs();
            var save = new Button { Content = "Сохранить", Padding = new Thickness(16, 4, 16, 4), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            AutomationProperties.SetAutomationId(save, UiIds.SettingsSave);
            save.Click += (s, e) => Save();
            var cancel = new Button { Content = "Отмена", Padding = new Thickness(16, 4, 16, 4), IsCancel = true };
            AutomationProperties.SetAutomationId(cancel, UiIds.SettingsCancel);
            buttons.Children.Add(logs);
            buttons.Children.Add(save);
            buttons.Children.Add(cancel);
            Grid.SetRow(buttons, 1);
            root.Children.Add(buttons);
            Content = root;

            Load();
            Closed += (s, e) => _testCancellation?.Cancel();
        }

        // ---- разметка ----

        private void BuildEngineSection(StackPanel content)
        {
            content.Children.Add(Heading("Агент"));
            _engine.ItemsSource = Engines;
            _engine.DisplayMemberPath = "Value";
            _engine.SelectedValuePath = "Key";
            AutomationProperties.SetAutomationId(_engine, UiIds.SettingsEngine);
            _engine.SelectionChanged += (s, e) => UpdatePanels();
            content.Children.Add(_engine);
            content.Children.Add(Hint("Встроенный агент работает внутри клиента и не запускает программ: подходит там, где внешние запуски запрещены политикой. " +
                                      "OpenCode и Goose нужно установить отдельно и указать путь к ним; они в поставку модуля не входят."));

            AutomationProperties.SetAutomationId(_model, UiIds.SettingsModel);
            var modelPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            modelPanel.Children.Add(_modelLabel);
            modelPanel.Children.Add(_model);
            modelPanel.Children.Add(_modelHint);
            content.Children.Add(modelPanel);
        }

        private void BuildBuiltInSection()
        {
            _builtInPanel.Children.Add(Heading("Модель (OpenAI-совместимый API)"));

            _preset.ItemsSource = Presets;
            _preset.DisplayMemberPath = "Key";
            _preset.SelectionChanged += (s, e) =>
            {
                if (_preset.SelectedItem is KeyValuePair<string, string> chosen)
                    _baseUrl.Text = chosen.Value;
            };
            _builtInPanel.Children.Add(Labeled("Шаблон адреса", _preset));

            AutomationProperties.SetAutomationId(_baseUrl, UiIds.SettingsBaseUrl);
            _builtInPanel.Children.Add(Labeled("Адрес API (без /chat/completions)", _baseUrl));

            AutomationProperties.SetAutomationId(_apiKey, UiIds.SettingsApiKey);
            _builtInPanel.Children.Add(Labeled("Ключ API", _apiKey));
            _clearKey.Margin = new Thickness(0, 4, 0, 0);
            _builtInPanel.Children.Add(_clearKey);
            _builtInPanel.Children.Add(Hint("Ключ хранится в зашифрованном виде (DPAPI, ваша учётная запись Windows) и в журнал не попадает. Для локальных моделей ключ не нужен."));

            _builtInPanel.Children.Add(Labeled("Дополнительные заголовки (по одному в строке: Имя: значение)", _headers));

            AutomationProperties.SetAutomationId(_test, UiIds.SettingsTest);
            _test.Click += async (s, e) => await TestConnectionAsync();
            _builtInPanel.Children.Add(_test);
            _builtInPanel.Children.Add(_testResult);
        }

        private void BuildExternalSection()
        {
            _externalPanel.Children.Add(Heading("Внешний движок"));

            var pathRow = new DockPanel();
            var browse = new Button { Content = "Обзор…", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2) };
            DockPanel.SetDock(browse, Dock.Right);
            browse.Click += (s, e) => BrowseForExecutable();
            pathRow.Children.Add(browse);
            pathRow.Children.Add(_path);
            _externalPanel.Children.Add(Labeled("Путь к программе (пусто: искать в PATH и привычных папках)", pathRow));
            _externalPanel.Children.Add(Labeled("Дополнительные аргументы (для «другого движка» — вся команда после пути, например acp)", _args));
            _externalPanel.Children.Add(Labeled("Переменные окружения для движка (по одной в строке: ИМЯ=значение; ключи шифруются)", _env));
            _externalPanel.Children.Add(_askAgent);

            _openCodePanel.Children.Add(Labeled("Наложение на конфигурацию OpenCode (JSON, для своих провайдеров и адресов шлюза)", _overrideJson));
            _externalPanel.Children.Add(_openCodePanel);
            _externalPanel.Children.Add(Hint("Внешний движок запускается как дочерний процесс клиента. Он изолирован: свой каталог конфигурации и данных, оболочка и файлы запрещены, доступны только инструменты Pilot."));
        }

        private void BuildCommonSection(StackPanel content)
        {
            content.Children.Add(Heading("Общее"));
            content.Children.Add(Labeled("Режим записи при открытии чата", _defaultMode));
            content.Children.Add(Labeled("Базы Pilot, где чат разрешён (имена через запятую; пусто: любая база)", _allowedDatabases));
            content.Children.Add(Labeled("Дополнительные инструкции агенту (терминология компании, правила ответов)", _instructions));
        }

        private void UpdatePanels()
        {
            var id = (string)_engine.SelectedValue;
            _builtInPanel.Visibility = id == EngineIds.BuiltIn ? Visibility.Visible : Visibility.Collapsed;
            _externalPanel.Visibility = id == EngineIds.BuiltIn ? Visibility.Collapsed : Visibility.Visible;
            _openCodePanel.Visibility = id == EngineIds.OpenCode ? Visibility.Visible : Visibility.Collapsed;

            if (id == EngineIds.BuiltIn)
            {
                _modelLabel.Text = "Имя модели";
                _modelHint.Text = "Например gpt-4.1, deepseek-chat или имя модели в Ollama. Модель должна поддерживать вызов инструментов (tools).";
            }
            else if (id == EngineIds.OpenCode)
            {
                _modelLabel.Text = "Модель в виде провайдер/модель";
                _modelHint.Text = "Пусто: модель по умолчанию из конфигурации OpenCode.";
            }
            else
            {
                _modelLabel.Text = "Модель (идентификатор движка; пусто: по умолчанию)";
                _modelHint.Text = "Для Goose: идентификатор модели провайдера. Для другого движка: как его сообщает ACP.";
            }
        }

        // ---- загрузка и сохранение ----

        private void Load()
        {
            _engine.SelectedValue = _settings.EngineId;
            _baseUrl.Text = _settings.BuiltIn.BaseUrl ?? "";
            _model.Text = _settings.ModelId ?? "";
            _headers.Text = SettingsText.FormatHeaders(_settings.BuiltIn.Headers);
            _clearKey.IsEnabled = !string.IsNullOrEmpty(_settings.BuiltIn.ApiKey);
            _clearKey.Content = _clearKey.IsEnabled ? "Удалить сохранённый ключ (сейчас ключ сохранён; оставьте поле пустым, чтобы не менять)" : "Сохранённого ключа нет";

            _path.Text = _settings.ExecutablePath ?? "";
            _args.Text = _settings.ExtraArguments ?? "";
            _env.Text = SettingsText.FormatEnvironment(_settings.Environment);
            _overrideJson.Text = _settings.OpenCodeConfigOverride ?? "";
            _askAgent.IsChecked = _settings.AskAgentPermissions;

            _defaultMode.SelectedIndex = _settings.DefaultWriteMode == WriteMode.ReadWrite ? 1 : 0;
            _allowedDatabases.Text = _settings.AllowedDatabases ?? "";
            _instructions.Text = _settings.ExtraInstructions ?? "";
            UpdatePanels();
        }

        private ChatSettings Collect()
        {
            var result = _settings.Clone();
            result.EngineId = (string)_engine.SelectedValue ?? EngineIds.BuiltIn;
            result.ModelId = _model.Text.Trim();
            result.BuiltIn.BaseUrl = _baseUrl.Text.Trim();
            if (_clearKey.IsChecked == true)
                result.BuiltIn.ApiKey = null;
            else if (_apiKey.Password.Length > 0)
                result.BuiltIn.ApiKey = _apiKey.Password;
            result.BuiltIn.Headers = SettingsText.ParseHeaders(_headers.Text, _settings.BuiltIn.Headers);

            result.ExecutablePath = _path.Text.Trim();
            result.ExtraArguments = _args.Text.Trim();
            result.Environment = SettingsText.ParseEnvironment(_env.Text, _settings.Environment);
            result.OpenCodeConfigOverride = _overrideJson.Text.Trim();
            result.AskAgentPermissions = _askAgent.IsChecked == true;

            result.DefaultWriteMode = _defaultMode.SelectedIndex == 1 ? WriteMode.ReadWrite : WriteMode.ReadOnly;
            result.AllowedDatabases = _allowedDatabases.Text.Trim();
            result.ExtraInstructions = _instructions.Text.Trim();
            return result;
        }

        private void Save()
        {
            var settings = Collect();
            var problem = Validate(settings);
            if (problem != null)
            {
                MessageBox.Show(this, problem, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                _host.ApplySettings(settings);
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                MessageBox.Show(this, "Не удалось сохранить настройки: " + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            Close();
        }

        private static string Validate(ChatSettings settings)
        {
            if (settings.EngineId == EngineIds.BuiltIn && !string.IsNullOrWhiteSpace(settings.BuiltIn.BaseUrl))
            {
                try
                {
                    OpenAiChatClient.EndpointOf(settings.BuiltIn.BaseUrl);
                }
                catch (AgentException ex)
                {
                    return ex.Message;
                }
            }
            if (!string.IsNullOrWhiteSpace(settings.OpenCodeConfigOverride))
            {
                try
                {
                    JObject.Parse(settings.OpenCodeConfigOverride);
                }
                catch (Newtonsoft.Json.JsonException ex)
                {
                    return "Наложение конфигурации OpenCode — некорректный JSON: " + ex.Message;
                }
            }
            return null;
        }

        // ---- проверка подключения ----

        /// <summary>Отправляет модели короткий запрос без инструментов: проверяет адрес, ключ, TLS и прокси из процесса клиента.</summary>
        private async Task TestConnectionAsync()
        {
            var settings = Collect();
            _testCancellation?.Cancel();
            var cancellation = _testCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            _test.IsEnabled = false;
            _testResult.Foreground = SystemColors.GrayTextBrush;
            _testResult.Text = "Проверяю…";
            var timer = Stopwatch.StartNew();
            try
            {
                string answer;
                using (var http = _host.CreateHttpClient())
                {
                    var client = new OpenAiChatClient(http, settings.BuiltIn);
                    var messages = new List<JObject> { new JObject { ["role"] = "user", ["content"] = "Ответь одним словом: ок" } };
                    var response = await Task.Run(() => client.CompleteAsync(settings.ModelId, messages, new List<JObject>(), null, null, cancellation.Token));
                    answer = response.Content.Trim();
                }
                _testResult.Foreground = Brushes.SeaGreen;
                _testResult.Text = "Подключение работает за " + timer.ElapsedMilliseconds + " мс. Ответ модели: «" + (answer.Length > 80 ? answer.Substring(0, 80) + "…" : answer) + "».";
            }
            catch (AgentException ex)
            {
                _testResult.Foreground = Brushes.Firebrick;
                _testResult.Text = ex.Message;
            }
            catch (OperationCanceledException)
            {
                _testResult.Foreground = Brushes.Firebrick;
                _testResult.Text = "Проверка прервана или не уложилась в 45 с.";
            }
            finally
            {
                _test.IsEnabled = true;
            }
        }

        private void BrowseForExecutable()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Программа движка", Filter = "Программы (*.exe;*.cmd)|*.exe;*.cmd|Все файлы|*.*", CheckFileExists = true };
            if (dialog.ShowDialog(this) == true)
                _path.Text = dialog.FileName;
        }

        private void OpenLogs()
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = _host.Paths.Logs, UseShellExecute = true });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
            {
                MessageBox.Show(this, "Папка журналов: " + _host.Paths.Logs, Title);
            }
        }

        // ---- мелочи разметки ----

        private static TextBox Multiline(double height) => new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            Height = height,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Consolas"),
        };

        private static TextBlock Heading(string text) => new TextBlock
        {
            Text = text,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 14, 0, 6),
        };

        private static TextBlock Hint(string text) => new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = SystemColors.GrayTextBrush,
            Margin = new Thickness(0, 4, 0, 4),
        };

        private static UIElement Labeled(string label, UIElement control)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 2), TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(control);
            return panel;
        }
    }
}
