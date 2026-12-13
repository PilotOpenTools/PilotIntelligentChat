using System;
using System.Globalization;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>
    /// Время в ответах инструментов: всегда UTC с суффиксом Z. Раньше одни поля были местными, другие UTC, и обе без пометки,
    /// поэтому модель не могла сравнить время создания объекта и время сообщения.
    /// </summary>
    public static class PilotTime
    {
        /// <summary>Местное время переводится в UTC; время без указания пояса считается UTC (так отдаёт Pilot).</summary>
        public static string Iso(DateTime value)
        {
            var utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
            return utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        public static string Iso(DateTime? value) => value == null ? null : Iso(value.Value);

        /// <summary>Смещение пояса от UTC в виде +03:00 или -05:30: по нему модель называет пользователю время в его поясе.</summary>
        public static string Offset(TimeSpan offset)
        {
            var sign = offset < TimeSpan.Zero ? "-" : "+";
            var abs = offset.Duration();
            return sign + abs.Hours.ToString("00", CultureInfo.InvariantCulture) + ":" + abs.Minutes.ToString("00", CultureInfo.InvariantCulture);
        }
    }
}
