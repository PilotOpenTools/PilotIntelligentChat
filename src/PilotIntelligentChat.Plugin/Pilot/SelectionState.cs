using System;
using System.Linq;
using Ascon.Pilot.SDK;
using PilotIntelligentChat.Core.Pilot;

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>
    /// Выбранные объекты обозревателя. Отдельного сервиса выделения в SDK нет: панель инструментов и контекстное меню обозревателя
    /// перестраиваются при смене выделения, и в их Build приходит контекст с SelectedObjects. Запоминаем последний.
    /// </summary>
    internal sealed class SelectionState
    {
        private readonly object _gate = new object();
        private SelectedObject[] _items = new SelectedObject[0];
        private string _source = "нет данных";
        private DateTime? _at;

        /// <summary>Вызывается из Build на UI-потоке клиента: читать IDataObject здесь безопасно.</summary>
        public void Update(ObjectsViewContext context, string source)
        {
            var items = (context?.SelectedObjects ?? Enumerable.Empty<IDataObject>())
                .Select(o => new SelectedObject { Id = o.Id, Name = o.DisplayName, Type = o.Type?.Name })
                .ToArray();
            lock (_gate)
            {
                _items = items;
                _source = source;
                _at = DateTime.Now;
            }
        }

        public SelectionInfo Snapshot(string activeTab)
        {
            lock (_gate)
            {
                return new SelectionInfo
                {
                    ActiveTab = activeTab,
                    Selected = _items,
                    Source = _source,
                    CapturedAt = _at?.ToString("HH:mm:ss"),
                };
            }
        }
    }
}
