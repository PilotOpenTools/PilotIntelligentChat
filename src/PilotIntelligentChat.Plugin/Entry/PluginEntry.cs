using System.ComponentModel.Composition;
using Ascon.Pilot.SDK;
using Ascon.Pilot.SDK.Menu;
using Ascon.Pilot.SDK.Toolbar;
using NetIntelligentChat.Wpf;
using PilotIntelligentChat.Plugin.Hosting;
using PilotIntelligentChat.Plugin.Pilot;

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
            [Import(AllowDefault = true)] IFileProvider files,
            [Import(AllowDefault = true)] ITaskModifier taskModifier,
            [Import(AllowDefault = true)] IMessagesRepository messages,
            [Import(AllowDefault = true)] IMessageBuilder messageBuilder,
            [Import(AllowDefault = true)] IPersonalSettings personalSettings)
        {
            var extra = new PilotServices { Tasks = taskModifier, Messages = messages, MessageBuilder = messageBuilder, Settings = personalSettings };
            PilotChatHost.EnsureStarted(repository, tabs, search, modifier, clientInfo, dialogs, files, extra);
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

    /// <summary>Документ, открытый в просмотрщике: клиент перестраивает панель и меню просмотрщика при открытии и смене документа.</summary>
    [Export(typeof(IToolbar<XpsRenderContext>))]
    public sealed class DocumentViewToolbar : IToolbar<XpsRenderContext>
    {
        public void Build(IToolbarBuilder builder, XpsRenderContext context) => PilotChatHost.Current?.Selection.UpdateDocument(context);

        public void OnToolbarItemClick(string name, XpsRenderContext context)
        {
        }
    }

    [Export(typeof(IMenu<XpsRenderContext>))]
    public sealed class DocumentViewMenu : IMenu<XpsRenderContext>
    {
        public void Build(IMenuBuilder builder, XpsRenderContext context) => PilotChatHost.Current?.Selection.UpdateDocument(context);

        public void OnMenuItemClick(string name, XpsRenderContext context)
        {
        }
    }

    /// <summary>Выбранные задания в списке заданий клиента.</summary>
    [Export(typeof(IMenu<TasksViewContext2>))]
    public sealed class TasksContextMenu : IMenu<TasksViewContext2>
    {
        public void Build(IMenuBuilder builder, TasksViewContext2 context) => PilotChatHost.Current?.Selection.UpdateTasks(context);

        public void OnMenuItemClick(string name, TasksViewContext2 context)
        {
        }
    }

    /// <summary>Выбранные замечания в списке замечаний документа.</summary>
    [Export(typeof(IMenu<DocumentAnnotationsListContext>))]
    public sealed class RemarksContextMenu : IMenu<DocumentAnnotationsListContext>
    {
        public void Build(IMenuBuilder builder, DocumentAnnotationsListContext context) => PilotChatHost.Current?.Selection.UpdateRemarks(context);

        public void OnMenuItemClick(string name, DocumentAnnotationsListContext context)
        {
        }
    }

    /// <summary>Те же списки, но через панель инструментов: она перестраивается при смене выбора, а меню строится только по правому клику.</summary>
    [Export(typeof(IToolbar<TasksViewContext2>))]
    public sealed class TasksToolbar : IToolbar<TasksViewContext2>
    {
        public void Build(IToolbarBuilder builder, TasksViewContext2 context) => PilotChatHost.Current?.Selection.UpdateTasks(context);

        public void OnToolbarItemClick(string name, TasksViewContext2 context)
        {
        }
    }

    [Export(typeof(IToolbar<DocumentAnnotationsListContext>))]
    public sealed class RemarksToolbar : IToolbar<DocumentAnnotationsListContext>
    {
        public void Build(IToolbarBuilder builder, DocumentAnnotationsListContext context) => PilotChatHost.Current?.Selection.UpdateRemarks(context);

        public void OnToolbarItemClick(string name, DocumentAnnotationsListContext context)
        {
        }
    }
}
