using System;
using System.Globalization;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>
    /// Сколько модуль ждёт ответ клиента Pilot на загрузку объекта и на поиск. Умолчания 30 и 60 секунд; на медленной базе или тяжёлом поиске их можно поднять
    /// переменными среды <see cref="LoadVariable"/> и <see cref="SearchVariable"/> (в секундах, от 5 до 600), которые читаются при запуске клиента.
    /// </summary>
    public static class PilotTimeouts
    {
        public const string LoadVariable = "PILOT_CHAT_LOAD_TIMEOUT_SECONDS";
        public const string SearchVariable = "PILOT_CHAT_SEARCH_TIMEOUT_SECONDS";

        public const int DefaultLoadSeconds = 30;
        public const int DefaultSearchSeconds = 60;
        private const int MinSeconds = 5;
        private const int MaxSeconds = 600;

        /// <summary>Загрузка объектов пачкой.</summary>
        public static TimeSpan Load { get; } = Parse(Environment.GetEnvironmentVariable(LoadVariable), DefaultLoadSeconds);

        /// <summary>Поиск (для больших выборок вдвое дольше).</summary>
        public static TimeSpan Search { get; } = Parse(Environment.GetEnvironmentVariable(SearchVariable), DefaultSearchSeconds);

        /// <summary>
        /// Через сколько без ответа к основной подписке добавляется запасная (старый метод SDK): у объектов 5 секунд, у поиска 8,
        /// но не больше половины всего ожидания.
        /// </summary>
        public static TimeSpan LoadFallbackAfter { get; } = Half(Load, 5);

        public static TimeSpan SearchFallbackAfter { get; } = Half(Search, 8);

        /// <summary>Секунды из текста; пустое или неверное значение даёт <paramref name="defaultSeconds"/>, выход за границы 5…600 подтягивается к ним.</summary>
        public static TimeSpan Parse(string text, int defaultSeconds)
        {
            if (!string.IsNullOrWhiteSpace(text) && double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && !double.IsNaN(seconds) && !double.IsInfinity(seconds))
                return TimeSpan.FromSeconds(Math.Min(MaxSeconds, Math.Max(MinSeconds, Math.Round(seconds))));
            return TimeSpan.FromSeconds(defaultSeconds);
        }

        private static TimeSpan Half(TimeSpan total, int seconds) => TimeSpan.FromSeconds(Math.Min(seconds, total.TotalSeconds / 2));
    }
}
