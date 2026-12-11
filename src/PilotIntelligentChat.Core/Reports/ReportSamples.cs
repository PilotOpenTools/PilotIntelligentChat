using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace PilotIntelligentChat.Core.Reports
{
    /// <summary>Образец отчёта из ресурсов модуля: имя без расширения, формат и имя ресурса.</summary>
    public sealed class ReportSample
    {
        public string Name { get; set; }
        public IReportFormat Format { get; set; }
        internal string Resource { get; set; }
    }

    /// <summary>
    /// Образцы отчётов Pilot, встроенные в модуль: 15 образцов DevExpress (.repx) из PilotMCP и свои образцы FastReport (.frx),
    /// проверенные построением. Это эталон формата для новых отчётов.
    /// </summary>
    public static class ReportSamples
    {
        private const string Prefix = "PilotIntelligentChat.ReportSamples.";
        private static readonly Assembly Source = typeof(ReportSamples).Assembly;

        public static IReadOnlyList<ReportSample> Entries() =>
            Source.GetManifestResourceNames()
                .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal))
                .Select(n => new { Resource = n, Format = ReportFormats.ByFileName(n) })
                .Where(x => x.Format != null)
                .Select(x => new ReportSample { Resource = x.Resource, Format = x.Format, Name = x.Resource.Substring(Prefix.Length, x.Resource.Length - Prefix.Length - x.Format.Extension.Length) })
                .OrderBy(x => x.Format.Id == "frx" ? 0 : 1).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        /// <summary>Имена образцов DevExpress (.repx).</summary>
        public static IReadOnlyList<string> Names() => Entries().Where(e => e.Format.Id == "repx").Select(e => e.Name).ToList();

        /// <summary>Образец .repx по имени (см. <see cref="FindSample"/>).</summary>
        public static string Find(string name, out string resolvedName, out IReadOnlyList<string> candidates)
        {
            var text = FindSample(name, "repx", out var sample, out candidates);
            resolvedName = sample?.Name;
            return text;
        }

        /// <summary>
        /// Образец по имени: точное совпадение, иначе единственное, в имени которого есть фраза (без учёта регистра).
        /// <paramref name="formatId"/> ограничивает поиск форматом (repx, frx); пусто: любой. Нет или несколько: null и список совпавших.
        /// </summary>
        public static string FindSample(string name, string formatId, out ReportSample resolved, out IReadOnlyList<string> candidates)
        {
            resolved = null;
            candidates = new string[0];
            if (string.IsNullOrWhiteSpace(name))
                return null;
            var entries = Entries().Where(e => string.IsNullOrWhiteSpace(formatId) || e.Format.Id == formatId).ToList();
            var wanted = name.Trim();
            var exact = entries.Where(e => string.Equals(e.Name, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            var matches = exact.Count > 0 ? exact : entries.Where(e => e.Name.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            candidates = matches.Select(m => m.Name).ToList();
            if (matches.Count != 1)
                return null;
            resolved = matches[0];
            using (var stream = Source.GetManifestResourceStream(resolved.Resource))
            using (var reader = new StreamReader(stream, new System.Text.UTF8Encoding(false), true))
                return reader.ReadToEnd();
        }
    }
}
