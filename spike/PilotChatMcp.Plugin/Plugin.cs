using System.ComponentModel.Composition;
using System.Linq;
using Ascon.Pilot.SDK;
using Ascon.Pilot.SDK.Menu;
using Ascon.Pilot.SDK.Toolbar;

namespace PilotChatMcp
{
    // Точка входа: главное меню создаётся при старте клиента, поэтому хост поднимается вместе с ним.
    [Export(typeof(IMenu<MainViewContext>))]
    public sealed class MainMenu : IMenu<MainViewContext>
    {
        private const string OpenItem = "PilotChatMcpOpen";

        [ImportingConstructor]
        public MainMenu(IObjectsRepository repository,
            ITabServiceProvider tabs,
            [Import(AllowDefault = true)] ISearchService search,
            [Import(AllowDefault = true)] IObjectModifier modifier,
            [Import(AllowDefault = true)] IClientInfo clientInfo)
        {
            Host.EnsureStarted(repository, tabs, search, modifier, clientInfo);
        }

        public void Build(IMenuBuilder builder, MainViewContext context)
        {
            builder.AddItem(OpenItem, builder.Count).WithHeader("PilotChat MCP (спайк)");
        }

        public void OnMenuItemClick(string name, MainViewContext context)
        {
            if (name == OpenItem)
                Host.Current?.OpenTab();
        }
    }

    // Отдельного сервиса выделения в SDK нет: панель инструментов обозревателя перестраивается при смене выделения,
    // поэтому запоминаем выделение в её Build. Это проверяемая гипотеза спайка, результат пишется в журнал вызовов.
    [Export(typeof(IToolbar<ObjectsViewContext>))]
    public sealed class SelectionTracker : IToolbar<ObjectsViewContext>
    {
        public void Build(IToolbarBuilder builder, ObjectsViewContext context) => Host.Current?.Selection.Update(context, "toolbar");

        public void OnToolbarItemClick(string name, ObjectsViewContext context)
        {
        }
    }

    // Контекстное меню объектов: второй источник выделения (правый клик).
    [Export(typeof(IMenu<ObjectsViewContext>))]
    public sealed class SelectionContextMenu : IMenu<ObjectsViewContext>
    {
        public void Build(IMenuBuilder builder, ObjectsViewContext context) => Host.Current?.Selection.Update(context, "context-menu");

        public void OnMenuItemClick(string name, ObjectsViewContext context)
        {
        }
    }

    internal sealed class SelectionState
    {
        private readonly object _gate = new object();
        private object[] _items = new object[0];
        private string _source = "нет данных";
        private System.DateTime? _at;

        public void Update(ObjectsViewContext context, string source)
        {
            // Build вызывается на UI-потоке, поэтому читать IDataObject здесь безопасно.
            var items = (context?.SelectedObjects ?? Enumerable.Empty<IDataObject>())
                .Select(o => (object)new { id = o.Id, name = o.DisplayName, type = o.Type?.Name })
                .ToArray();
            lock (_gate)
            {
                _items = items;
                _source = source;
                _at = System.DateTime.Now;
            }
            Host.Current?.Log.Write("selection", new { source, count = items.Length });
        }

        public object Snapshot()
        {
            lock (_gate)
                return new { selected = _items, source = _source, capturedAt = _at?.ToString("HH:mm:ss") };
        }
    }
}
