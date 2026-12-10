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
using PilotIntelligentChat.Core.Extensions;
using PilotIntelligentChat.Core.History;
using PilotIntelligentChat.Core.Tools;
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
        private HttpClient _httpNoRedirect;
        private IChatHistory _history;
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
            : this(Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher,
                ChatPaths.ForLocalAppData(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
                clientInfo?.ConnectionString?.AbsolutePath.Trim('/'), clientInfo?.ConnectionString?.Host,
                (ui, selection, log) => new PilotGateway(repository, search, modifier, tabs, ui, selection, log))
        {
            _tabs = tabs;
        }

        private ChatHost(Dispatcher ui, ChatPaths paths, string database, string server, Func<Dispatcher, SelectionState, Action<string, object>, PilotGateway> gateway)
        {
            Ui = ui;
            Paths = paths;
            Paths.EnsureCreated();
            Redactor = new SecretRedactor();
            Log = new FileLog(Paths.Logs, Redactor);
            Store = new ChatSettingsStore(Paths.SettingsFile, new DpapiProtector());
            Settings = Store.Load();
            Database = database;
            Server = server;

            Selection = new SelectionState();
            Gateway = gateway(Ui, Selection, Log.Write);
            Mode = new WriteModeSwitch(Settings.DefaultWriteMode);
            Tools = new PilotTools(Gateway, this, Mode, Log.Write);
            McpServer = new McpServer(Tools, "pilot-chat", Version, null);
            Secrets = new SessionSecrets();

            Ui.ShutdownStarted += (s, e) => Shutdown();
            Log.Write("host-started", new { Version, Database, Server, engine = Settings.EngineId, allowed = Settings.IsDatabaseAllowed(Database) });
        }

        /// <summary>
        /// Хозяин без клиента Pilot для снимков интерфейса (UiPreview): настройки и история лежат в указанной папке,
        /// инструменты Pilot не подключены. В клиенте не используется.
        /// </summary>
        internal static ChatHost CreateForPreview(string folder, string database, string server) =>
            new ChatHost(Dispatcher.CurrentDispatcher, ChatPaths.ForLocalAppData(folder), database, server,
                (ui, selection, log) => new PilotGateway(null, null, null, null, ui, selection, log));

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

        /// <summary>История чатов по текущим настройкам: пустая, если пользователь её отключил.</summary>
        public IChatHistory History
        {
            get
            {
                lock (_gate)
                {
                    if (_history == null)
                    {
                        _history = Settings.SaveHistory
                            ? (IChatHistory)new ChatHistoryStore(Paths.Chats, new DpapiProtector(), Settings.HistoryMaxChats, Log.Write)
                            : new NullChatHistory();
                    }
                    return _history;
                }
            }
        }

        /// <summary>Подменяет историю чатов (для снимков интерфейса: чаты с заданным временем изменения).</summary>
        internal void UsePreviewHistory(IChatHistory history)
        {
            lock (_gate)
                _history = history;
        }

        /// <summary>Команды чата из папки commands. Читаются при каждом сообщении, чтобы новый файл работал без перезапуска.</summary>
        public IReadOnlyList<SlashCommand> Commands() => SlashCommands.Load(Paths.Commands);

        // ---- окно чата ----

        /// <summary>Открывает вкладку чата. Если вкладка уже открыта, вторую не создаёт, а делает открытую активной.</summary>
        public void OpenChat() => Ui.Invoke(() => ShowTab());

        /// <summary>Только в UI-потоке: показывает вкладку чата и возвращает её вид. Закрытую вкладку открывает с прежним видом (беседа сохраняется).</summary>
        private ChatView ShowTab()
        {
            lock (_gate)
            {
                if (_view != null && TabIsOpen())
                {
                    try
                    {
                        _tabs.ActivateTabPage(Title);
                    }
                    catch (InvalidOperationException ex)
                    {
                        Log.Write("tab-activate-failed", new { ex.Message });
                    }
                    return _view;
                }

                if (_view == null)
                    _view = new ChatView(this);
                try
                {
                    _tabs.OpenTabPage(Title, _view, true);
                }
                catch (InvalidOperationException)
                {
                    // Элемент уже живёт в другом месте: берём новый вид, прежний завершится.
                    Log.Write("view-reopen-conflict", null);
                    _view.Dispose();
                    _view = new ChatView(this);
                    _tabs.OpenTabPage(Title, _view, true);
                }
                return _view;
            }
        }

        /// <summary>Есть ли уже вкладка с таким названием. Если клиент не ответил, считаем, что вкладки нет.</summary>
        private bool TabIsOpen()
        {
            try
            {
                var titles = _tabs.GetTabPageTitles();
                return titles != null && titles.Any(t => string.Equals(t, Title, StringComparison.Ordinal));
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is NullReferenceException)
            {
                Log.Write("tab-titles-failed", new { ex.Message });
                return false;
            }
        }

        // ---- подтверждение записи: карточка в окне чата, независимо от агента ----

        public async Task<ConfirmationDecision> RequestAsync(ConfirmationRequest request, TimeSpan timeout, CancellationToken cancellation)
        {
            var view = await Ui.InvokeAsync(() => ShowTab()).Task.ConfigureAwait(false);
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
                foreach (var provider in settings.Providers)
                {
                    Redactor.Add(provider.ApiKey);
                    foreach (var header in provider.Headers.Where(h => h.Secret))
                        Redactor.Add(header.Value);
                }
                foreach (var server in settings.McpServers)
                {
                    foreach (var item in server.Headers.Concat(server.Environment).Where(h => h.Secret))
                        Redactor.Add(item.Value);
                }
                var tools = BuildBuiltInTools(settings, sink, out var capabilities);
                capabilities.UserInstructions = InstructionFiles.Load(Paths.Instructions);
                var builtInPrompt = ChatPrompts.System(settings.ExtraInstructions, capabilities);
                return new BuiltInAgentConnection(Http(), settings.BuiltIn, settings.ModelId, builtInPrompt, tools, sink, Log.Write);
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

        /// <summary>
        /// Набор инструментов встроенного агента: Pilot всегда первым, затем файлы, сеть и расширения, если они включены.
        /// Внешние движки получают только инструменты Pilot (через мост): свои файлы и сеть у них собственные.
        /// </summary>
        private IMcpToolProvider BuildBuiltInTools(ChatSettings settings, IChatSink sink, out PromptCapabilities capabilities)
        {
            capabilities = new PromptCapabilities();
            var providers = new List<IMcpToolProvider> { Tools };
            var owned = new List<IMcpToolProvider>();

            if (settings.Files.Enabled)
            {
                var policy = new FolderPolicy(settings.Files.Folders, Paths.Protected);
                if (policy.HasFolders)
                {
                    providers.Add(new FileTools(policy, Mode, this, settings.Files.MaxReadKb, Log.Write));
                    capabilities.FileFolders = policy.Grants.Select(g => g.Path + (g.Write ? " (чтение и запись)" : " (чтение)")).ToList();
                }
            }

            if (settings.Web.Enabled)
            {
                providers.Add(new WebTools(NoRedirectHttp(), this, settings.Web.AllowedHosts, Log.Write));
                capabilities.Web = true;
            }

            var servers = settings.McpServers.Where(s => s.Enabled).ToList();
            if (servers.Count > 0)
            {
                var extensions = new McpExtensions(servers, settings.AllowLocalMcpServers,
                    McpExtensions.DefaultTransports(NoRedirectHttp, Paths.Workspace, Environment.GetEnvironmentVariable("PATH")),
                    this, sink.Notice, Log.Write);
                providers.Add(extensions);
                owned.Add(extensions);
                capabilities.Extensions = true;
            }

            return providers.Count == 1 ? (IMcpToolProvider)Tools : new CompositeToolProvider(providers, owned);
        }

        /// <summary>Список моделей провайдера (GET /models). Результат сохраняется в настройках как кэш для выпадающего списка.</summary>
        public async Task<List<string>> RefreshModelsAsync(string providerId, CancellationToken cancellation)
        {
            var provider = Settings.Providers.FirstOrDefault(p => p.Id == providerId) ?? Settings.BuiltIn;
            using (var http = HttpClients.Create(Log.Write))
            {
                var models = await new OpenAiChatClient(http, provider).ListModelsAsync(cancellation).ConfigureAwait(false);
                var updated = Settings.Clone();
                var target = updated.Providers.FirstOrDefault(p => p.Id == provider.Id);
                if (target != null)
                {
                    target.Models = models;
                    Store.Save(updated);
                    Settings = updated;
                }
                return models;
            }
        }

        /// <summary>Общий HttpClient встроенного агента; пересоздаётся после смены настроек.</summary>
        private HttpClient Http()
        {
            lock (_gate)
                return _http ?? (_http = HttpClients.Create(Log.Write));
        }

        /// <summary>Клиент без автоматических перенаправлений: сеть и расширения проверяют каждый переход сами.</summary>
        private HttpClient NoRedirectHttp()
        {
            lock (_gate)
                return _httpNoRedirect ?? (_httpNoRedirect = HttpClients.Create(Log.Write, followRedirects: false));
        }

        /// <summary>Клиент для проверки подключения в окне настроек: отдельный, чтобы не зависеть от состояния чата.</summary>
        public HttpClient CreateHttpClient() => HttpClients.Create(Log.Write);

        /// <summary>Меняет только оформление: настройки сохраняются, но чат не перезапускается и беседа не прерывается.</summary>
        public void SetTheme(string mode)
        {
            var updated = Settings.Clone();
            updated.Theme = ThemeModes.Normalize(mode);
            Store.Save(updated);
            Settings = updated;
            ChatTheme.Apply(updated.Theme);
        }

        public void ApplySettings(ChatSettings settings)
        {
            Store.Save(settings);
            var previous = Settings;
            Settings = settings;
            lock (_gate)
            {
                // Идущий ответ ещё пользуется старыми клиентами: закрывать их сразу нельзя (запрос оборвался бы ложной ошибкой), их закроют позже.
                RetireLater(_http);
                _http = null;
                RetireLater(_httpNoRedirect);
                _httpNoRedirect = null;
                if (previous == null || previous.SaveHistory != settings.SaveHistory || previous.HistoryMaxChats != settings.HistoryMaxChats)
                    _history = null;
            }
            Log.Write("settings-saved", new { engine = settings.EngineId, model = settings.ModelId, allowed = settings.AllowedDatabases });
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }

        private static void RetireLater(HttpClient client)
        {
            if (client == null)
                return;
            Task.Delay(TimeSpan.FromMinutes(5)).ContinueWith(_ =>
            {
                try
                {
                    client.Dispose();
                }
                catch (ObjectDisposedException)
                {
                    // Уже закрыт.
                }
            });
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
            _httpNoRedirect?.Dispose();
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
