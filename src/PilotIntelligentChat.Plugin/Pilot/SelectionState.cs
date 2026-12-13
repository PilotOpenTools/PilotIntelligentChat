using System;
using System.Collections.Generic;
using System.Linq;
using Ascon.Pilot.SDK;
using PilotIntelligentChat.Core.Pilot;

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>
    /// Что у пользователя в клиенте. Отдельного сервиса выделения в SDK нет: панели инструментов и контекстные меню клиента перестраиваются
    /// при смене выделения или открытого документа, и в их Build приходит контекст (ObjectsViewContext, XpsRenderContext, TasksViewContext2,
    /// DocumentAnnotationsListContext). Запоминаем последний каждого вида.
    /// </summary>
    internal sealed class SelectionState
    {
        private const int MaxShown = 100;

        private readonly object _gate = new object();
        private SelectedObject[] _items = new SelectedObject[0];
        private Guid[] _ids = new Guid[0];
        private bool? _isContext;
        private string _source = "нет данных";
        private DateTime? _at;
        private OpenDocumentInfo _document;
        private SelectedObject[] _tasks;
        private SelectedObject[] _remarks;
        private string _tasksAt;
        private string _remarksAt;

        /// <summary>Вызывается из Build на UI-потоке клиента: читать IDataObject здесь безопасно.</summary>
        public void Update(ObjectsViewContext context, string source)
        {
            var objects = (context?.SelectedObjects ?? Enumerable.Empty<IDataObject>()).ToArray();
            var items = objects.Select(Describe).ToArray();
            lock (_gate)
            {
                _items = items;
                _ids = items.Select(i => i.Id).ToArray();
                _isContext = context?.IsContext;
                _source = source;
                _at = DateTime.Now;
            }
        }

        public void UpdateDocument(XpsRenderContext context)
        {
            var target = context?.DataObject;
            if (target == null)
                return;
            var info = new OpenDocumentInfo
            {
                Id = target.Id,
                Name = target.DisplayName,
                Type = target.Type?.Name,
                Version = context.SelectedVersion.Year > 1 ? PilotTime.Iso(context.SelectedVersion) : null,
                Loaded = context.IsDocumentLoaded,
                CapturedAt = DateTime.Now.ToString("HH:mm:ss"),
            };
            lock (_gate)
                _document = info;
        }

        public void UpdateTasks(TasksViewContext2 context)
        {
            var items = (context?.SelectedTasks ?? Enumerable.Empty<IDataObject>()).Select(Describe).ToArray();
            lock (_gate)
            {
                _tasks = items;
                _tasksAt = DateTime.Now.ToString("HH:mm:ss");
            }
        }

        public void UpdateRemarks(DocumentAnnotationsListContext context)
        {
            var items = (context?.SelectedAnnotations ?? Enumerable.Empty<IDataObject>()).Select(Describe).ToArray();
            lock (_gate)
            {
                _remarks = items;
                _remarksAt = DateTime.Now.ToString("HH:mm:ss");
            }
        }

        public SelectionInfo Snapshot(string activeTab, string[] tabs, ClientBrief client)
        {
            lock (_gate)
            {
                return new SelectionInfo
                {
                    ActiveTab = activeTab,
                    Tabs = tabs,
                    Selected = _items.Take(MaxShown).ToArray(),
                    SelectedTotal = _items.Length,
                    AllSelectedIds = _ids,
                    IsContext = _isContext,
                    Source = _source,
                    CapturedAt = _at?.ToString("HH:mm:ss"),
                    Document = _document,
                    SelectedTasks = _tasks == null || _tasks.Length == 0 ? null : _tasks.Take(MaxShown).ToArray(),
                    SelectedTasksAt = _tasks == null || _tasks.Length == 0 ? null : _tasksAt,
                    SelectedRemarks = _remarks == null || _remarks.Length == 0 ? null : _remarks.Take(MaxShown).ToArray(),
                    SelectedRemarksAt = _remarks == null || _remarks.Length == 0 ? null : _remarksAt,
                    Client = client,
                };
            }
        }

        private static SelectedObject Describe(IDataObject o) => new SelectedObject { Id = o.Id, Name = o.DisplayName, Type = o.Type?.Name };
    }
}
