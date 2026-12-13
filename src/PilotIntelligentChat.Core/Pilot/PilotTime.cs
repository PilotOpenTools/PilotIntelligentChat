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
    }
}
