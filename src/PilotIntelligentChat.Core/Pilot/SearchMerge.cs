using System;
using System.Collections.Generic;
using System.Linq;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>
    /// Объединение ответа сервера и локального кэша клиента. Только что созданные или изменённые объекты клиент знает сразу, а индекс сервера
    /// их ещё не видит (иногда минутами): если брать один ответ сервера, они пропадают (например, задание сразу после create_task).
    /// </summary>
    public static class SearchMerge
    {
        public sealed class Merged
        {
            public List<Guid> Ids { get; set; }

            /// <summary>Сколько всего найдено (с учётом добавленного из кэша).</summary>
            public long Total { get; set; }

            /// <summary>Сколько объектов добавлено из локального кэша к ответу сервера (0, если сервер не отвечал).</summary>
            public int FromCache { get; set; }
        }

        /// <param name="remote">Ответ сервера или null.</param>
        /// <param name="local">Ответ локального кэша или null.</param>
        public static Merged Combine(IEnumerable<Guid> remote, long remoteTotal, IEnumerable<Guid> local, long localTotal, int take)
        {
            var ids = new List<Guid>();
            var seen = new HashSet<Guid>();
            foreach (var id in remote ?? Enumerable.Empty<Guid>())
                if (seen.Add(id))
                    ids.Add(id);
            var remoteCount = ids.Count;
            foreach (var id in local ?? Enumerable.Empty<Guid>())
                if (seen.Add(id))
                    ids.Add(id);
            var fromCache = remote == null ? 0 : ids.Count - remoteCount;

            var total = remote == null ? Math.Max(localTotal, ids.Count) : Math.Max(remoteTotal + fromCache, remoteCount + fromCache);
            return new Merged { Ids = ids.Take(Math.Max(0, take)).ToList(), Total = total, FromCache = fromCache };
        }
    }
}
