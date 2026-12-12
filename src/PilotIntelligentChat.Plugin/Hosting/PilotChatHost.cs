using System;
using System.Windows;
using System.Windows.Threading;
using Ascon.Pilot.SDK;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Wpf.Hosting;
using PilotIntelligentChat.Core.Pilot;
using PilotIntelligentChat.Plugin.Pilot;
#if NIC_ENGINES
using NetIntelligentChat.Wpf.Modules;
#endif

namespace PilotIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Единственный объект модуля внутри клиента: собирает общий чат (NetIntelligentChat) из частей Pilot: профиль, инструменты Pilot,
    /// вкладку клиента, текущую базу. Создаётся при старте клиента вместе с главным меню (MEF вызывает конструктор вне UI-потока).
    /// </summary>
    internal sealed class PilotChatHost
    {
        private static readonly object StartGate = new object();

        public static PilotChatHost Current { get; private set; }

        public static void EnsureStarted(IObjectsRepository repository, ITabServiceProvider tabs, ISearchService search, IObjectModifier modifier, IClientInfo clientInfo,
            IPilotDialogService dialogs = null, IFileProvider files = null, PilotServices extra = null)
        {
            lock (StartGate)
            {
                if (Current != null)
                    return;
                try
                {
                    Current = new PilotChatHost(repository, tabs, search, modifier, clientInfo, dialogs, files, extra);
                }
                catch (Exception ex)
                {
                    // Сбой модуля не должен мешать запуску клиента: пишем причину рядом с настройками и продолжаем без чата.
                    ChatHost.TryWriteStartupFailure(PilotProfile.ProductId, ex);
                }
            }
        }

        private PilotChatHost(IObjectsRepository repository, ITabServiceProvider tabs, ISearchService search, IObjectModifier modifier, IClientInfo clientInfo, IPilotDialogService dialogs, IFileProvider files, PilotServices extra)
        {
            var ui = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            Selection = new SelectionState();
            PdfSupport.Install((name, version) => Chat?.Log.Write("embedded-library", new { name, version }));

            var builder = new ChatHostBuilder(PilotProfile.Create(), ui)
                .Context(new ChatContext(clientInfo?.ConnectionString?.AbsolutePath.Trim('/'), clientInfo?.ConnectionString?.Host))
                .Surface(new PilotTabSurface(tabs))
                .HostTheme(() => PilotTheme.PrefersDark(dialogs, name => Chat?.Log.Write("host-theme", new { pilot = name })))
                .HostLanguage(() => PilotLanguage.Current(ui.Thread, name => Chat?.Log.Write("host-language", new { culture = name })))
                .Tools(services => new PilotTools(
                    new PilotGateway(repository, search, modifier, tabs, services.Ui, Selection, services.Log, files, dialogs, clientInfo, extra),
                    services.Confirmations, services.Mode, services.Log, groupEnabled: services.IsToolGroupEnabled, filePolicy: services.FilePolicy))
                .StandardModules();
#if NIC_ENGINES
            builder.Module(new ExternalEnginesModule());
#endif
            Chat = builder.Build();
            // Язык читается ещё при сборке чата, когда журнала нет: записываем то, что прочитано, сейчас (дальнейшие смены пишет обратный вызов выше).
            Chat.Log.Write("host-language", new { culture = PilotLanguage.Last });
        }

        /// <summary>Общий чат: окно, агент, история, настройки.</summary>
        public ChatHost Chat { get; }

        /// <summary>Выбранные объекты обозревателя: их запоминают панель инструментов и контекстное меню.</summary>
        public SelectionState Selection { get; }

        public void OpenChat() => Chat.OpenChat();
    }
}
