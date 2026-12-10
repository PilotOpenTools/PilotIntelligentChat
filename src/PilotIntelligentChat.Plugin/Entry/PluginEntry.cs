using System.ComponentModel.Composition;
using Ascon.Pilot.SDK;
using Ascon.Pilot.SDK.Menu;
using Ascon.Pilot.SDK.Toolbar;
using NetIntelligentChat.Wpf;
using PilotIntelligentChat.Plugin.Hosting;

namespace PilotIntelligentChat.Plugin.Entry
{
    /// <summary>Точка входа модуля: главное меню создаётся при старте клиента, поэтому хост поднимается вместе с ним.</summary>
    [Export(typeof(IMenu<MainViewContext>))]
    public sealed class ChatMainMenu : IMenu<MainViewContext>
    {
        [ImportingConstructor]
        public ChatMainMenu(IObjectsRepository repository,
            ITabServiceProvider tabs,
            [Import(AllowDefault = true)] ISearchService search,
            [Import(AllowDefault = true)] IObjectModifier modifier,
            [Import(AllowDefault = true)] IClientInfo clientInfo,
            [Import(AllowDefault = true)] IPilotDialogService dialogs,
            [Import(AllowDefault = true)] IFileProvider files)
        {
            PilotChatHost.EnsureStarted(repository, tabs, search, modifier, clientInfo, dialogs, files);
        }

        public void Build(IMenuBuilder builder, MainViewContext context)
        {
            builder.AddItem(UiIds.MenuOpen, builder.Count).WithHeader(PilotProfile.Title);
        }

        public void OnMenuItemClick(string name, MainViewContext context)
        {
            if (name == UiIds.MenuOpen)
                PilotChatHost.Current?.OpenChat();
        }
    }

    /// <summary>
    /// Отдельного сервиса выделения в SDK нет: панель инструментов и контекстное меню обозревателя перестраиваются при смене выделения,
    /// поэтому выбранные объекты запоминаются в их Build.
    /// </summary>
    [Export(typeof(IToolbar<ObjectsViewContext>))]
    public sealed class SelectionToolbar : IToolbar<ObjectsViewContext>
    {
        public void Build(IToolbarBuilder builder, ObjectsViewContext context) => PilotChatHost.Current?.Selection.Update(context, "панель инструментов");

        public void OnToolbarItemClick(string name, ObjectsViewContext context)
        {
        }
    }

    [Export(typeof(IMenu<ObjectsViewContext>))]
    public sealed class SelectionContextMenu : IMenu<ObjectsViewContext>
    {
        public void Build(IMenuBuilder builder, ObjectsViewContext context) => PilotChatHost.Current?.Selection.Update(context, "контекстное меню");

        public void OnMenuItemClick(string name, ObjectsViewContext context)
        {
        }
    }
}
