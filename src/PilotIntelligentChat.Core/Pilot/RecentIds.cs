using System;
using System.Collections.Generic;
using System.Linq;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>
    /// Объекты, только что созданные чатом. Индекс сервера показывает новое задание минутами позже (на живом клиенте find_tasks был пуст
    /// на 63-й секунде, а поиск клиента увидел задание на 93-й), и локальный кэш клиента его тоже не отдаёт. Id из ответа create_task
    /// запоминаем сами и подмешиваем в поиск, пока сервер их не покажет или не пройдёт время жизни записи.
    /// </summary>
    public sealed class RecentIds
    {
        private readonly object _gate = new object();
        private readonly Dictionary<Guid, DateTime> _items = new Dictionary<Guid, DateTime>();
        private readonly TimeSpan _lifetime;
        private readonly Func<DateTime> _now;

        public RecentIds(TimeSpan lifetime, Func<DateTime> now = null)
        {
            _lifetime = lifetime;
            _now = now ?? (() => DateTime.UtcNow);
        }

        public void Add(Guid id)
        {
            lock (_gate)
                _items[id] = _now();
        }

        /// <summary>Сервер уже показывает эти объекты: подмешивать их больше не нужно.</summary>
        public void Forget(IEnumerable<Guid> ids)
        {
            lock (_gate)
                foreach (var id in ids ?? Enumerable.Empty<Guid>())
                    _items.Remove(id);
        }

        /// <summary>Запомненные и ещё не устаревшие объекты, которых нет среди найденных. Устаревшие записи удаляются.</summary>
        public List<Guid> Missing(IEnumerable<Guid> found)
        {
            var have = new HashSet<Guid>(found ?? Enumerable.Empty<Guid>());
            lock (_gate)
            {
                var now = _now();
                foreach (var stale in _items.Where(p => now - p.Value > _lifetime).Select(p => p.Key).ToList())
                    _items.Remove(stale);
                return _items.OrderBy(p => p.Value).Select(p => p.Key).Where(id => !have.Contains(id)).ToList();
            }
        }
    }
}
