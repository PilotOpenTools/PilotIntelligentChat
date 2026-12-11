using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace PilotIntelligentChat.Core.Reports
{
    /// <summary>Образцы отчётов Pilot (.repx), встроенные в модуль: эталон формата для новых отчётов.</summary>
    public static class ReportSamples
    {
        private const string Prefix = "PilotIntelligentChat.ReportSamples.";
        private static readonly Assembly Source = typeof(ReportSamples).Assembly;

        public static IReadOnlyList<string> Names() =>
            Source.GetManifestResourceNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal) && n.EndsWith(".repx", StringComparison.OrdinalIgnoreCase))
                .Select(n => n.Substring(Prefix.Length, n.Length - Prefix.Length - ".repx".Length)).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();

        /// <summary>Образец по имени: точное совпадение, иначе единственное, в имени которого есть фраза (без учёта регистра). Нет или несколько: null и список совпавших.</summary>
        public static string Find(string name, out string resolvedName, out IReadOnlyList<string> candidates)
        {
            resolvedName = null;
            candidates = new string[0];
            if (string.IsNullOrWhiteSpace(name))
                return null;
            var names = Names();
            var exact = names.FirstOrDefault(n => string.Equals(n, name.Trim(), StringComparison.OrdinalIgnoreCase));
            var matches = exact != null ? new List<string> { exact } : names.Where(n => n.IndexOf(name.Trim(), StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            candidates = matches;
            if (matches.Count != 1)
                return null;
            resolvedName = matches[0];
            using (var stream = Source.GetManifestResourceStream(Prefix + resolvedName + ".repx"))
            using (var reader = new StreamReader(stream, new System.Text.UTF8Encoding(false), true))
                return reader.ReadToEnd();
        }
    }
}
