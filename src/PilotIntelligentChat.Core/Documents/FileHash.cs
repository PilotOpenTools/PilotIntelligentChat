using System;
using System.Linq;

namespace PilotIntelligentChat.Core.Documents
{
    /// <summary>Сравнение контрольной суммы файла из Pilot с посчитанной при скачивании: формат записи в Pilot может быть разным.</summary>
    public static class FileHash
    {
        /// <summary>
        /// Сумма из Pilot может быть шестнадцатеричной (в любом регистре, с дефисами) или base64.
        /// Незнакомый формат не считается расхождением: проверить нечем.
        /// </summary>
        public static bool Same(string reported, string actualHex)
        {
            var wanted = ToHex(reported);
            if (wanted == null || string.IsNullOrEmpty(actualHex))
                return true;
            return string.Equals(wanted, actualHex.Trim().ToLowerInvariant(), StringComparison.Ordinal);
        }

        internal static string ToHex(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;
            var plain = text.Trim().Replace("-", "").Replace(" ", "");
            if (plain.Length == 32 && plain.All(Uri.IsHexDigit))
                return plain.ToLowerInvariant();
            if (plain.Length == 24 && plain.EndsWith("==", StringComparison.Ordinal))
            {
                try
                {
                    var bytes = Convert.FromBase64String(plain);
                    if (bytes.Length == 16)
                        return string.Concat(bytes.Select(b => b.ToString("x2")));
                }
                catch (FormatException)
                {
                    return null;
                }
            }
            return null;
        }
    }
}
