using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Ascon.Pilot.SDK;
using PilotIntelligentChat.Core.Acp;
using PilotIntelligentChat.Core.Agent;
using PilotIntelligentChat.Core.Chat;
using PilotIntelligentChat.Core.Mcp;
using PilotIntelligentChat.Core.Pilot;
using PilotIntelligentChat.Core.Settings;
using PilotIntelligentChat.Plugin.Pilot;
using PilotIntelligentChat.Plugin.Ui;

namespace PilotIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Единственный объект модуля внутри клиента: собирает шлюз к Pilot, инструменты, настройки и журнал, открывает вкладку чата
    /// и создаёт агента. Создаётся при старте клиента вместе с главным меню (MEF вызывает конструктор вне UI-потока).
    /// </summary>
    internal sealed class ChatHost : IConfirmationService
    {
        public const string Title = "Чат с ИИ";
        public const string Version = "0.1.0";

        private static readonly object StartGate = new object();
        public static ChatHost Current { get; private set; }

        private readonly ITabServiceProvider _tabs;
        private readonly object _gate = new object();
        private HttpClient _http;
        private PipeHost _pipe;
        private ChatView _view;

        public static void EnsureStarted(IObjectsRepository repository, ITabServiceProvider tabs, ISearchService search, IObjectModifier modifier, IClientInfo clientInfo)
        {
            lock (StartGate)
            {
                if (Current != null)
                    return;
                try
                {
                    Current = new ChatHost(repository, tabs, search, modifier, clientInfo);
                }
                catch (Exception ex)
                {
                    // Сбой модуля не должен мешать запуску клиента: пишем причину рядом с настройками и продолжаем без чата.
                    TryWriteStartupFailure(ex);
                }
            }
        }

        private ChatHost(IObjectsRepository repository, ITabServiceProvider tabs, ISearchService search, IObjectModifier modifier, IClientInfo clientInfo)
        {
            _tabs = tabs;
            Ui = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            Paths = ChatPaths.ForLocalAppData(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            Paths.EnsureCreated();
            Redactor = new SecretRedactor();
            Log = new FileLog(Paths.Logs, Redactor);
            Store = new ChatSettingsStore(Paths.SettingsFile, new DpapiProtector());
            Settings = Store.Load();
            Database = clientInfo?.ConnectionString?.AbsolutePath.Trim('/');
            Server = clientInfo?.ConnectionString?.Host;

            Selection = new SelectionState();
            Gateway = new PilotGateway(repository, search, modifier, tabs, Ui, Selection, Log.Write);
            Mode = new WriteModeSwitch(Settings.DefaultWriteMode);
            Tools = new PilotTools(Gateway, this, Mode, Log.Write);
            McpServer = new McpServer(Tools, "pilot-chat", Version, null);
            Secrets = new SessionSecrets();

            Ui.ShutdownStarted += (s, e) => Shutdown();
            Log.Write("host-started", new { Version, Database, Server, engine = Settings.EngineId, allowed = Settings.IsDatabaseAllowed(Database) });
        }

        public Dispatcher Ui { get; }
        public ChatPaths Paths { get; }
        public ChatSettingsStore Store { get; }
        public SecretRedactor Redactor { get; }
        public FileLog Log { get; }
        public ChatSettings Settings { get; private set; }
        public WriteModeSwitch Mode { get; }
        public PilotTools Tools { get; }
        public SelectionState Selection { get; }
        public string Database { get; }
        public string Server { get; }

        private PilotGateway Gateway { get; }
        private McpServer McpServer { get; }
        private SessionSecrets Secrets { get; }

        public event EventHandler SettingsChanged;

        public bool DatabaseAllowed => Settings.IsDatabaseAllowed(Database);

        // ---- окно чата ----

        /// <summary>Открывает вкладку чата. Если вкладка уже открыта, вторую не создаёт.</summary>
        public void OpenChat()
        {
            Ui.Invoke(() =>
            {
                lock (_gate)
                {
                    if (_view != null)
                    {
                        try
                        {
                            _tabs.OpenTabPage(Title, _view, true);
                            return;
                        }
                        catch (InvalidOperationException)
                        {
                            // Элемент уже живёт в открытой вкладке: берём новый вид, прежний завершится.
                            Log.Write("view-reopen-conflict", null);
                            _view.Dispose();
                            _view = null;
                        }
                    }
                    _view = new ChatView(this);
                    _tabs.OpenTabPage(Title, _view, true);
                }
            });
        }

        // ---- подтверждение записи: карточка в окне чата, независимо от агента ----

        public async Task<ConfirmationDecision> RequestAsync(ConfirmationRequest request, TimeSpan timeout, CancellationToken cancellation)
        {
            var view = await Ui.InvokeAsync(() =>
            {
                lock (_gate)
                {
                    if (_view == null)
                    {
                        _view = new ChatView(this);
                        _tabs.OpenTabPage(Title, _view, true);
                    }
                    return _view;
                }
            }).Task.ConfigureAwait(false);
            return await view.RequestConfirmationAsync(request, timeout, cancellation).ConfigureAwait(false);
        }

        // ---- агент ----

        /// <summary>Создаёт соединение с агентом по текущим настройкам. Бросает <see cref="EngineConfigurationException"/> с текстом для пользователя.</summary>
        public IAgentConnection CreateConnection(IChatSink sink)
        {
            var settings = Settings.Clone();
            var prompt = ChatPrompts.System(settings.ExtraInstructions);

            if (settings.EngineId == EngineIds.BuiltIn)
            {
                Redactor.Add(settings.BuiltIn.ApiKey);
                foreach (var header in settings.BuiltIn.Headers.Where(h => h.Secret))
                    Redactor.Add(header.Value);
                return new BuiltInAgentConnection(Http(), settings.BuiltIn, settings.ModelId, prompt, Tools, sink, Log.Write);
            }

            var bridge = ModulePaths.Bridge();
            if (!File.Exists(bridge))
                throw new EngineConfigurationException("Не найден мост pilot-chat-bridge.exe для внешних движков: " + bridge + ". Переустановите модуль.");

            PipeHost pipe;
            lock (_gate)
                pipe = _pipe ?? (_pipe = new PipeHost(McpServer, Tools, Secrets, Log.Write));
            pipe.EnsureStarted();

            var environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
                .GroupBy(e => (string)e.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (string)g.First().Value, StringComparer.OrdinalIgnoreCase);
            var launch = EngineProfiles.Build(new EngineBuildContext
            {
                Settings = settings,
                Paths = Paths,
                BridgePath = bridge,
                ReadTools = Tools.AllTools.Where(t => t.ReadOnly).Select(t => t.Name).ToArray(),
                WriteTools = Tools.AllTools.Where(t => !t.ReadOnly).Select(t => t.Name).ToArray(),
                HostEnvironment = environment,
                PathVariable = Environment.GetEnvironmentVariable("PATH"),
                ExtraDirectories = EngineLocator.WellKnownDirectories(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
            });
            Redactor.AddRange(launch.SecretValues);

            return new AcpAgentConnection(launch, new AcpConnectionOptions
            {
                BridgePath = bridge,
                PipeName = pipe.PipeName,
                Secrets = Secrets,
                SystemPrompt = prompt,
                ModelId = settings.ModelId,
                AskAgentPermissions = settings.AskAgentPermissions,
                WorkingDirectory = Paths.Workspace,
                ClientVersion = Version,
            }, sink, Log.Write);
        }

        /// <summary>Общий HttpClient встроенного агента; пересоздаётся после смены настроек.</summary>
        private HttpClient Http()
        {
            lock (_gate)
                return _http ?? (_http = HttpClients.Create(Log.Write));
        }

        /// <summary>Клиент для проверки подключения в окне настроек: отдельный, чтобы не зависеть от состояния чата.</summary>
        public HttpClient CreateHttpClient() => HttpClients.Create(Log.Write);

        public void ApplySettings(ChatSettings settings)
        {
            Store.Save(settings);
            Settings = settings;
            lock (_gate)
            {
                _http?.Dispose();
                _http = null;
            }
            Log.Write("settings-saved", new { engine = settings.EngineId, model = settings.ModelId, allowed = settings.AllowedDatabases });
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }

        private void Shutdown()
        {
            Log.Write("host-stopping", null);
            ChatView view;
            lock (_gate)
            {
                view = _view;
                _view = null;
            }
            try
            {
                view?.Dispose();
            }
            catch (Exception ex)
            {
                Log.Write("shutdown-error", ex.GetType().Name + ": " + ex.Message);
            }
            _pipe?.Dispose();
            _http?.Dispose();
        }

        private static void TryWriteStartupFailure(Exception ex)
        {
            try
            {
                var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PilotIntelligentChat");
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, "startup-failure.txt"), DateTime.Now.ToString("s") + " " + ex + Environment.NewLine);
            }
            catch (Exception)
            {
                // Писать некуда: молча продолжаем.
            }
        }
    }
}
