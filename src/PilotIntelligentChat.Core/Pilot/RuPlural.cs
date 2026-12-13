using System;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>Русские числительные в текстах ответов: «1 файл, 2 файла, 5 файлов».</summary>
    public static class RuPlural
    {
        public static string Form(long count, string one, string few, string many)
        {
            var n = Math.Abs(count) % 100;
            var last = n % 10;
            if (n >= 11 && n <= 14)
                return many;
            if (last == 1)
                return one;
            return last >= 2 && last <= 4 ? few : many;
        }

        /// <summary>«3 файла».</summary>
        public static string Count(long count, string one, string few, string many) => count + " " + Form(count, one, few, many);
    }
}
