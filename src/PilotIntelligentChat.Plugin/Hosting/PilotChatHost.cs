using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Ascon.Pilot.SDK;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Wpf;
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

        private readonly PilotTabSurface _surface;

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
            _surface = new PilotTabSurface(tabs);
            PdfSupport.Install((name, version) => Chat?.Log.Write("embedded-library", new { name, version }));

            var builder = new ChatHostBuilder(PilotProfile.Create(), ui)
                .Context(new ChatContext(clientInfo?.ConnectionString?.AbsolutePath.Trim('/'), clientInfo?.ConnectionString?.Host))
                .Surface(_surface)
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

        /// <summary>
        /// «Спросить у ИИ» в контекстном меню объектов: открывает чат и вписывает в поле ввода начало вопроса про выбранное
        /// («Про выбранный объект «Имя»: »). Сообщение отправляет человек сам. Если поле ввода найти не удалось, чат просто открывается.
        /// </summary>
        public void AskAboutSelection(ObjectsViewContext context)
        {
            Selection.Update(context, "Спросить у ИИ");
            var snapshot = Selection.Snapshot(null, null, null);
            var text = AskPrompt.Build(snapshot.Selected, snapshot.SelectedTotal);
            OpenChat();
            try
            {
                Prefill(text);
            }
            catch (Exception ex)
            {
                Chat.Log.Write("ask-ai-prefill-failed", new { ex.Message });
            }
        }

        private void Prefill(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;
            var box = FindInput(_surface.View);
            if (box == null)
            {
                Chat.Log.Write("ask-ai-no-input", new { view = _surface.View?.GetType().Name });
                return;
            }
            var current = box.Text ?? string.Empty;
            box.Text = current.Trim().Length == 0 ? text : current.TrimEnd() + Environment.NewLine + text;
            box.CaretIndex = box.Text.Length;
            box.Focus();
        }

        /// <summary>Поле ввода чата ищется по логическому дереву: оно строится вместе с представлением, до показа на экране.</summary>
        private static TextBox FindInput(DependencyObject root)
        {
            if (root == null)
                return null;
            if (root is TextBox box && AutomationProperties.GetAutomationId(box) == UiIds.Input)
                return box;
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            {
                var found = FindInput(child);
                if (found != null)
                    return found;
            }
            return null;
        }
    }
}
