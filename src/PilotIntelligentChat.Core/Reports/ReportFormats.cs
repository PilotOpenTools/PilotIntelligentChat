using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace PilotIntelligentChat.Core.Reports
{
    /// <summary>
    /// Формат файла отчёта Pilot. Клиент строит отчёт по расширению файла объекта: .frx открывает встроенный FastReport (26.20+),
    /// .repx открывает отдельный модуль ASCON с DevExpress. Инструменты не знают подробностей и работают через этот интерфейс.
    /// </summary>
    public interface IReportFormat
    {
        /// <summary>Короткое имя: repx или frx.</summary>
        string Id { get; }

        string Extension { get; }

        /// <summary>Как назвать формат пользователю.</summary>
        string Title { get; }

        /// <summary>Номера Ref (DevExpress) нужны и правятся автоматически; у FastReport их нет.</summary>
        bool HasRefs { get; }

        string Decode(byte[] bytes);
        byte[] Encode(string content);
        string GetScript(string content);
        string SetScript(string content, string script);
        string WithoutScript(string content, string placeholder = "");
        JObject Outline(string content);
        List<ReportIssue> Validate(string content);
        string Renumber(string content, out int changed);
    }

    public static class ReportFormats
    {
        public static readonly IReportFormat Repx = new RepxFormat();
        public static readonly IReportFormat Frx = new FrxFormat();

        public static IReadOnlyList<IReportFormat> All { get; } = new[] { Frx, Repx };

        /// <summary>Формат по имени или расширению файла («отчёт.frx», «.repx»); null, если это ни тот ни другой.</summary>
        public static IReportFormat ByFileName(string fileName)
        {
            var name = fileName ?? "";
            return All.FirstOrDefault(f => name.EndsWith(f.Extension, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Формат по тексту: корень Report это FastReport, XtraReportsLayoutSerializer это DevExpress. Непонятное считается DevExpress (как до появления .frx).</summary>
        public static IReportFormat Detect(string content)
        {
            if (string.IsNullOrEmpty(content))
                return Repx;
            var start = content.IndexOf("<Report", StringComparison.Ordinal);
            var other = content.IndexOf("<XtraReportsLayoutSerializer", StringComparison.Ordinal);
            if (start >= 0 && (other < 0 || start < other))
            {
                var after = start + "<Report".Length;
                if (after < content.Length && (char.IsWhiteSpace(content[after]) || content[after] == '>' || content[after] == '/'))
                    return Frx;
            }
            return Repx;
        }

        public static IReportFormat ById(string id) =>
            All.FirstOrDefault(f => string.Equals(f.Id, (id ?? "").Trim().TrimStart('.'), StringComparison.OrdinalIgnoreCase));
    }

    internal sealed class RepxFormat : IReportFormat
    {
        public string Id => "repx";
        public string Extension => ".repx";
        public string Title => "DevExpress (.repx)";
        public bool HasRefs => true;
        public string Decode(byte[] bytes) => ReportXml.Decode(bytes);
        public byte[] Encode(string content) => ReportXml.Encode(content);
        public string GetScript(string content) => ReportXml.GetScript(content);
        public string SetScript(string content, string script) => ReportXml.SetScript(content, script);
        public string WithoutScript(string content, string placeholder = "") => ReportXml.WithoutScript(content, placeholder);
        public JObject Outline(string content) => ReportXml.Outline(content);
        public List<ReportIssue> Validate(string content) => ReportXml.Validate(content);
        public string Renumber(string content, out int changed) => ReportXml.Renumber(content, out changed);
    }

    internal sealed class FrxFormat : IReportFormat
    {
        public string Id => "frx";
        public string Extension => ".frx";
        public string Title => "FastReport (.frx)";
        public bool HasRefs => false;
        public string Decode(byte[] bytes) => ReportXml.Decode(bytes);
        public byte[] Encode(string content) => ReportXml.Encode(content);
        public string GetScript(string content) => FrxXml.GetScript(content);
        public string SetScript(string content, string script) => FrxXml.SetScript(content, script);
        public string WithoutScript(string content, string placeholder = "") => FrxXml.WithoutScript(content, placeholder);
        public JObject Outline(string content) => FrxXml.Outline(content);
        public List<ReportIssue> Validate(string content) => FrxXml.Validate(content);

        public string Renumber(string content, out int changed)
        {
            changed = 0;
            return content;
        }
    }
}
