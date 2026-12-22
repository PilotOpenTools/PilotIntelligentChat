// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace PilotIntelligentChat.Update
{
    /// <summary>
    /// Версии модуля. Тег vX.Y.Z и версия сборки X.Y.Z.0 обозначают один выпуск.
    /// В Pilot версия модуля лежит строкой в атрибуте «Дополнительно» («Версия 2.8.1 - Размер 3,3 МБ»), её пишут
    /// Pilot-myAdmin (два вида записи: «2.8.1.0» и «2.8.1») и админка PilotProAdmin.
    /// </summary>
    internal static class ModuleVersion
    {
        private static readonly Regex AdditionalVersion = new Regex(
            @"Верси[яи]\s+([0-9]+(?:\.[0-9]+){1,3})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// «2.8.1» и «2.8.1.0» - одна версия, но в .NET <c>new Version(2,8,1) &lt; new Version(2,8,1,0)</c> (Revision -1 &lt; 0).
        /// Поэтому перед сравнением все версии приводятся к четырём числам.
        /// </summary>
        public static Version Normalize(Version version) =>
            new Version(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));

        /// <summary>Разбор тега или записи вида «v2.8.1.0». Не версия («latest», «2.9.0-beta») - false.</summary>
        public static bool TryParse(string text, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(text))
                return false;
            if (!Version.TryParse(text.Trim().TrimStart('v', 'V'), out var parsed))
                return false;
            version = Normalize(parsed);
            return true;
        }

        public static int Compare(Version left, Version right) => Normalize(left).CompareTo(Normalize(right));

        /// <summary>«2.8.1» для 2.8.1.0 и «2.8.1.6» для 2.8.1.6: ненулевая четвёртая часть остаётся видна, как в админке.</summary>
        public static string Display(Version version)
        {
            var v = Normalize(version);
            return v.Revision == 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : v.ToString();
        }

        /// <summary>Версия из атрибута «Дополнительно» объекта модуля; нет версии в строке - false.</summary>
        public static bool TryFromAdditional(string additional, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(additional))
                return false;
            var match = AdditionalVersion.Match(additional);
            return match.Success && TryParse(match.Groups[1].Value, out version);
        }

        /// <summary>Строка «Дополнительно» в том же виде, что у Pilot-myAdmin и админки: «Версия 2.8.1 - Размер 3,3 МБ».</summary>
        public static string BuildAdditional(Version version, long sizeBytes) =>
            $"Версия {Display(version)} - Размер {FormatSize(sizeBytes)}";

        /// <summary>Размер как в Pilot-myAdmin: «93 КБ», «1,8 МБ» (не зависит от региональных настроек).</summary>
        public static string FormatSize(long bytes)
        {
            if (bytes < 1024 * 1024)
                return $"{Math.Max(1, (long)Math.Round(bytes / 1024.0)).ToString(CultureInfo.InvariantCulture)} КБ";
            return $"{(bytes / 1024.0 / 1024.0).ToString("0.#", CultureInfo.InvariantCulture).Replace('.', ',')} МБ";
        }
    }
}
