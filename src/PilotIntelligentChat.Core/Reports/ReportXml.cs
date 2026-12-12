using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;

namespace PilotIntelligentChat.Core.Reports
{
    public sealed class ReportIssue
    {
        public ReportIssue(string severity, string code, string message, int line = 0, string where = null)
        {
            Severity = severity;
            Code = code;
            Message = message;
            Line = line;
            Where = where;
        }

        /// <summary>error: отчёт не откроется или не загрузится; warning: подозрительно, но может работать.</summary>
        public string Severity { get; }

        public string Code { get; }
        public string Message { get; }

        /// <summary>Строка с 1 в XML или, при <see cref="Where"/> = «script», в скрипте.</summary>
        public int Line { get; }

        public string Where { get; }
        public bool IsError => Severity == "error";

        public JObject ToJson()
        {
            var json = new JObject { ["severity"] = Severity, ["code"] = Code, ["message"] = Message };
            if (Line > 0)
                json["line"] = Line;
            if (Where != null)
                json["where"] = Where;
            return json;
        }
    }

    /// <summary>
    /// Разбор отчёта Pilot (.repx, DevExpress XtraReports): краткое описание структуры, скрипт, перенумерация Ref и проверка без клиента.
    /// Всё работает на тексте файла и на любой ОС; поведение отчёта в клиенте (данные, вёрстка) проверить нельзя.
    /// </summary>
    public static class ReportXml
    {
        public const string RootName = "XtraReportsLayoutSerializer";
        public const int MaxChars = 3 * 1024 * 1024;
        private const int MaxItemsPerBand = 25;
        private const int MaxItemsTotal = 150;

        private static readonly string[] RequiredExtensions = { "DataSerializationExtension", "DataEditorExtension", "ParameterEditorExtension" };
        private static readonly Regex EntityRegex = new Regex("&(#x[0-9A-Fa-f]+|#[0-9]+|amp|lt|gt|quot|apos);", RegexOptions.Compiled);

        // ---- чтение текста файла ----

        /// <summary>Текст .repx из байтов файла: BOM определяет кодировку, без него UTF-8.</summary>
        public static string Decode(byte[] bytes)
        {
            using (var reader = new System.IO.StreamReader(new System.IO.MemoryStream(bytes), new UTF8Encoding(false), true))
                return reader.ReadToEnd();
        }

        /// <summary>Байты для записи в Pilot: UTF-8 с BOM, как сохраняет дизайнер отчётов.</summary>
        public static byte[] Encode(string content)
        {
            var body = new UTF8Encoding(false).GetBytes(content.TrimStart('\uFEFF'));
            var result = new byte[body.Length + 3];
            result[0] = 0xEF;
            result[1] = 0xBB;
            result[2] = 0xBF;
            Buffer.BlockCopy(body, 0, result, 3, body.Length);
            return result;
        }

        // ---- скрипт ----

        public static string Unescape(string raw) =>
            EntityRegex.Replace(raw ?? "", m =>
            {
                var v = m.Groups[1].Value;
                switch (v)
                {
                    case "amp": return "&";
                    case "lt": return "<";
                    case "gt": return ">";
                    case "quot": return "\"";
                    case "apos": return "'";
                }
                var code = v[1] == 'x' ? int.Parse(v.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) : int.Parse(v.Substring(1), CultureInfo.InvariantCulture);
                return char.ConvertFromUtf32(code);
            });

        public static string Escape(string text)
        {
            var normalized = (text ?? "").Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
            return normalized.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;")
                .Replace("\r", "&#xD;").Replace("\n", "&#xA;").Replace("\t", "&#x9;");
        }

        /// <summary>Скрипт отчёта (атрибут ScriptsSource корня) в виде обычного текста C#; пусто, если скрипта нет.</summary>
        public static string GetScript(string content)
        {
            var root = XmlSpans.Parse(content);
            return Unescape(root.Attribute("ScriptsSource"));
        }

        /// <summary>Подставляет скрипт на место ScriptsSource, остальной файл не трогает.</summary>
        public static string SetScript(string content, string script)
        {
            var root = XmlSpans.Parse(content);
            var escaped = Escape(script);
            var start = content.IndexOf("ScriptsSource=\"", root.Start, root.OpenEnd - root.Start, StringComparison.Ordinal);
            if (start < 0)
            {
                var insertAt = root.OpenEnd - 1 - (root.SelfClosing ? 1 : 0);
                return content.Substring(0, insertAt).TrimEnd() + " ScriptsSource=\"" + escaped + "\"" + content.Substring(insertAt);
            }
            var valueStart = start + "ScriptsSource=\"".Length;
            var valueEnd = content.IndexOf('"', valueStart);
            return content.Substring(0, valueStart) + escaped + content.Substring(valueEnd);
        }

        /// <summary>Текст отчёта с пустым значением ScriptsSource: так видны структура и отличия XML, не утонув в длинной строке скрипта.</summary>
        public static string WithoutScript(string content, string placeholder = "")
        {
            var start = content.IndexOf("ScriptsSource=\"", StringComparison.Ordinal);
            if (start < 0)
                return content;
            var valueStart = start + "ScriptsSource=\"".Length;
            var end = content.IndexOf('"', valueStart);
            return end < 0 ? content : content.Substring(0, valueStart) + placeholder + content.Substring(end);
        }

        // ---- Ref ----

        /// <summary>
        /// Приводит нумерацию Ref к виду, который ждёт DevExpress: уникальные подряд идущие номера с 1 (номер 0 у пустого источника данных остаётся).
        /// Порядок существующих номеров сохраняется, поэтому после удаления элемента номера сдвигаются минимально; элементы с Ref="new"
        /// и повторные объявления получают номера после последнего. Ссылки «#Ref-N» переписываются вместе с объявлениями.
        /// </summary>
        public static string Renumber(string content, out int changed)
        {
            var declared = new List<int>();
            var texts = new List<string>();
            var regex = new Regex("(?<=\\s)Ref=\"([^\"]*)\"");
            foreach (Match m in regex.Matches(content))
                texts.Add(m.Groups[1].Value);

            var numbers = texts.Where(t => int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out _)).Select(t => int.Parse(t, CultureInfo.InvariantCulture)).Distinct().OrderBy(n => n).ToList();
            var map = new Dictionary<int, int>();
            var next = 1;
            foreach (var n in numbers)
                map[n] = n == 0 ? 0 : next++;

            var seen = new HashSet<int>();
            var count = 0;
            var result = regex.Replace(content, m =>
            {
                var text = m.Groups[1].Value;
                int value;
                if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) || !seen.Add(value))
                {
                    count++;
                    return "Ref=\"" + (next++).ToString(CultureInfo.InvariantCulture) + "\"";
                }
                var mapped = map[value];
                if (mapped != value)
                    count++;
                return "Ref=\"" + mapped.ToString(CultureInfo.InvariantCulture) + "\"";
            });
            changed = count;
            return Regex.Replace(result, "#Ref-(\\d+)", m =>
                int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var old) && map.TryGetValue(old, out var mapped)
                    ? "#Ref-" + mapped.ToString(CultureInfo.InvariantCulture)
                    : m.Value);
        }

        // ---- описание структуры ----

        /// <summary>Краткое описание отчёта для модели: параметры, полосы с элементами, обработчики, скрипт. Тысячи символов вместо десятков тысяч XML.</summary>
        public static JObject Outline(string content)
        {
            var doc = XDocument.Parse(content);
            var root = doc.Root ?? throw new FormatException("В отчёте нет корневого элемента.");
            var result = new JObject
            {
                ["name"] = (string)root.Attribute("Name"),
                ["paper"] = (string)root.Attribute("PaperKind"),
                ["page"] = (string)root.Attribute("PageWidth") + "x" + (string)root.Attribute("PageHeight"),
                ["landscape"] = string.Equals((string)root.Attribute("Landscape"), "true", StringComparison.OrdinalIgnoreCase),
                ["serializerVersion"] = (string)root.Attribute("SerializerVersion"),
            };

            var storage = doc.Descendants().Where(e => e.Name.LocalName == "ObjectStorage").Elements().ToDictionary(e => (string)e.Attribute("Ref") ?? "", e => (string)e.Attribute("Content"));
            var parameters = new JArray();
            foreach (var p in Child(root, "Parameters")?.Elements() ?? Enumerable.Empty<XElement>())
            {
                var type = (string)p.Attribute("Type");
                if (type != null && type.StartsWith("#Ref-", StringComparison.Ordinal) && storage.TryGetValue(type.Substring(5), out var content2))
                    type = content2;
                parameters.Add(new JObject { ["name"] = (string)p.Attribute("Name"), ["type"] = Short(type), ["description"] = (string)p.Attribute("Description") });
            }
            result["parameters"] = parameters;

            var calculated = new JArray(Child(root, "CalculatedFields")?.Elements().Select(f => new JObject
            {
                ["name"] = (string)f.Attribute("Name"),
                ["type"] = (string)f.Attribute("FieldType"),
                ["expression"] = Cut((string)f.Attribute("Expression"), 80),
            }) ?? Enumerable.Empty<JObject>());
            if (calculated.Count > 0)
                result["calculatedFields"] = calculated;

            var budget = new Budget { Left = MaxItemsTotal };
            result["bands"] = new JArray((Child(root, "Bands")?.Elements() ?? Enumerable.Empty<XElement>()).Select(b => Band(b, budget)));
            if (budget.Cut)
                result["note"] = "Список элементов сокращён: нужный элемент читай через get_report part=element:Имя.";

            var handlers = new JArray();
            foreach (var scripts in doc.Descendants().Where(e => e.Name.LocalName == "Scripts"))
            {
                var owner = scripts.Parent == root ? "отчёт" : (string)scripts.Parent?.Attribute("Name") ?? "?";
                foreach (var attribute in scripts.Attributes().Where(a => a.Name.LocalName.StartsWith("On", StringComparison.Ordinal)))
                    handlers.Add(owner + ": " + attribute.Name.LocalName + " = " + attribute.Value);
            }
            if (handlers.Count > 0)
                result["handlers"] = handlers;

            var styles = Child(root, "StyleSheet")?.Elements().Select(s => (string)s.Attribute("Name")).Where(n => n != null).ToList();
            if (styles != null && styles.Count > 0)
                result["styles"] = new JArray(styles);

            var script = Unescape((string)root.Attribute("ScriptsSource"));
            var masked = CSharp4Scanner.Mask(script, new List<ScriptIssue>());
            result["script"] = new JObject
            {
                ["lines"] = script.Length == 0 ? 0 : script.Split('\n').Length,
                ["chars"] = script.Length,
                ["classes"] = new JArray(Regex.Matches(masked, "\\bclass\\s+(\\w+)").Cast<Match>().Select(m => m.Groups[1].Value).Distinct()),
                ["methods"] = new JArray(Regex.Matches(masked, "(?:^|[\\s;}])(?:public|private|protected|internal)?\\s*(?:static\\s+)?[\\w<>\\[\\],.?]+\\s+(\\w+)\\s*\\([^)]*\\)\\s*\\{", RegexOptions.Multiline).Cast<Match>().Select(m => m.Groups[1].Value).Where(n => n != "if" && n != "for" && n != "foreach" && n != "while" && n != "switch" && n != "catch" && n != "using" && n != "lock").Distinct()),
            };
            return result;
        }

        private sealed class Budget
        {
            public int Left;
            public bool Cut;
        }

        private static JObject Band(XElement band, Budget budget)
        {
            var json = new JObject
            {
                ["kind"] = (string)band.Attribute("ControlType"),
                ["name"] = (string)band.Attribute("Name"),
            };
            Set(json, "height", (string)band.Attribute("HeightF"));
            Set(json, "level", (string)band.Attribute("Level"));
            Set(json, "dataMember", (string)band.Attribute("DataMember"));
            Set(json, "visible", string.Equals((string)band.Attribute("Visible"), "false", StringComparison.OrdinalIgnoreCase) ? "false" : null);

            var items = new JArray();
            var perBand = 0;
            foreach (var control in Child(band, "Controls")?.Elements() ?? Enumerable.Empty<XElement>())
                foreach (var line in Describe(control))
                {
                    if (perBand >= MaxItemsPerBand || budget.Left <= 0)
                    {
                        budget.Cut = true;
                        break;
                    }
                    items.Add(line);
                    perBand++;
                    budget.Left--;
                }
            if (items.Count > 0)
                json["items"] = items;
            var inner = Child(band, "Bands")?.Elements().Select(b => Band(b, budget)).ToList();
            if (inner != null && inner.Count > 0)
                json["bands"] = new JArray(inner);
            return json;
        }

        private static IEnumerable<string> Describe(XElement control)
        {
            var type = (string)control.Attribute("ControlType") ?? control.Name.LocalName;
            var name = (string)control.Attribute("Name");
            if (type == "XRTable")
            {
                var rows = Child(control, "Rows")?.Elements().ToList() ?? new List<XElement>();
                var cells = rows.Select(r => Child(r, "Cells")?.Elements().Select(c => Cut(TextOf(c), 30)).ToList() ?? new List<string>()).ToList();
                yield return "XRTable " + name + " (строк " + rows.Count + (cells.Count > 0 ? ", ячеек в первой " + cells[0].Count : "") + ")" + (cells.Count > 0 ? ": " + string.Join(" | ", cells[0]) : "");
                yield break;
            }
            var text = TextOf(control);
            yield return type + " " + name + (string.IsNullOrEmpty(text) ? "" : " «" + Cut(text, 50) + "»");
            foreach (var inner in Child(control, "Controls")?.Elements() ?? Enumerable.Empty<XElement>())
                foreach (var line in Describe(inner))
                    yield return "  " + line;
        }

        private static string TextOf(XElement control)
        {
            var text = (string)control.Attribute("Text");
            if (!string.IsNullOrEmpty(text))
                return text;
            var binding = Child(control, "ExpressionBindings")?.Elements().FirstOrDefault(b => (string)b.Attribute("PropertyName") == "Text");
            return binding == null ? null : "=" + (string)binding.Attribute("Expression");
        }

        private static XElement Child(XElement parent, string name) => parent.Elements().FirstOrDefault(e => e.Name.LocalName == name);

        private static void Set(JObject json, string name, string value)
        {
            if (!string.IsNullOrEmpty(value))
                json[name] = value;
        }

        private static string Short(string type)
        {
            if (string.IsNullOrEmpty(type))
                return type;
            var comma = type.IndexOf(',');
            var full = comma >= 0 ? type.Substring(0, comma) : type;
            var dot = full.LastIndexOf('.');
            return dot >= 0 ? full.Substring(dot + 1) : full;
        }

        private static string Cut(string text, int max) =>
            text == null ? null : text.Length <= max ? text.Replace('\r', ' ').Replace('\n', ' ') : text.Substring(0, max).Replace('\r', ' ').Replace('\n', ' ') + "…";

        // ---- проверка ----

        public static List<ReportIssue> Validate(string content)
        {
            var issues = new List<ReportIssue>();
            if (string.IsNullOrWhiteSpace(content))
            {
                issues.Add(new ReportIssue("error", "empty", "Отчёт пуст."));
                return issues;
            }
            if (content.Length > MaxChars)
            {
                issues.Add(new ReportIssue("error", "size", "Отчёт больше " + MaxChars / 1048576 + " МБ."));
                return issues;
            }

            XDocument doc;
            try
            {
                using (var reader = XmlReader.Create(new System.IO.StringReader(content.TrimStart('\uFEFF')), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                    doc = XDocument.Load(reader, LoadOptions.SetLineInfo);
            }
            catch (XmlException ex)
            {
                issues.Add(new ReportIssue("error", "xml", "XML не разбирается: " + ex.Message, ex.LineNumber));
                return issues;
            }

            var root = doc.Root;
            if (root.Name.LocalName != RootName)
                issues.Add(new ReportIssue("error", "root", "Корневой элемент должен быть " + RootName + ", а не " + root.Name.LocalName + ".", LineOf(root)));
            var controlType = (string)root.Attribute("ControlType") ?? "";
            if (controlType.Length == 0)
                issues.Add(new ReportIssue("error", "root", "У корня нет ControlType: нужен Ascon.Pilot.Pilot.Reports.PilotReport, Ascon.Pilot.Pilot, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null.", LineOf(root)));
            else if (!controlType.Contains("PilotReport") && !controlType.StartsWith("DevExpress.XtraReports.UI.XtraReport,", StringComparison.Ordinal))
                issues.Add(new ReportIssue("warning", "root", "ControlType корня необычный: в отчётах Pilot он Ascon.Pilot.Pilot.Reports.PilotReport или DevExpress.XtraReports.UI.XtraReport.", LineOf(root)));
            if (root.Attribute("SerializerVersion") == null)
                issues.Add(new ReportIssue("warning", "root", "У корня нет SerializerVersion (в образцах 20.1.8.0).", LineOf(root)));

            CheckExtensions(root, issues);
            CheckRefs(doc, issues);
            CheckNames(root, issues);
            CheckScript(content, root, issues);
            CheckBindings(root, issues);

            var bands = Child(root, "Bands");
            if (bands == null || !bands.Elements().Any(b => ((string)b.Attribute("ControlType") ?? "").StartsWith("Detail", StringComparison.Ordinal)))
                issues.Add(new ReportIssue("warning", "bands", "В отчёте нет полосы Detail: данные выводить некуда."));
            return issues;
        }

        private static int LineOf(XObject element) => (element as IXmlLineInfo)?.LineNumber ?? 0;

        private static void CheckExtensions(XElement root, List<ReportIssue> issues)
        {
            var extensions = Child(root, "Extensions");
            var items = extensions?.Elements().ToList() ?? new List<XElement>();
            foreach (var key in RequiredExtensions)
            {
                var item = items.FirstOrDefault(i => (string)i.Attribute("Key") == key);
                if (item == null)
                    issues.Add(new ReportIssue("error", "extensions", "В Extensions нет элемента Key=\"" + key + "\" Value=\"PilotReportContext\": без трёх расширений клиент не загрузит данные.", extensions == null ? LineOf(root) : LineOf(extensions)));
                else if ((string)item.Attribute("Value") != "PilotReportContext")
                    issues.Add(new ReportIssue("error", "extensions", "Расширение " + key + " должно иметь Value=\"PilotReportContext\".", LineOf(item)));
            }
        }

        private static void CheckRefs(XDocument doc, List<ReportIssue> issues)
        {
            var declared = new List<(string text, int line)>();
            var used = new List<(string text, int line)>();
            foreach (var element in doc.Descendants())
            {
                var refAttribute = element.Attribute("Ref");
                if (refAttribute != null)
                    declared.Add((refAttribute.Value, LineOf(element)));
                foreach (var attribute in element.Attributes())
                    if (attribute.Value.StartsWith("#Ref-", StringComparison.Ordinal))
                        used.Add((attribute.Value.Substring(5), LineOf(element)));
            }

            var notNumbers = declared.Where(d => !int.TryParse(d.text, NumberStyles.None, CultureInfo.InvariantCulture, out _)).ToList();
            if (notNumbers.Count > 0)
                issues.Add(new ReportIssue("error", "refs", "Есть элементы без номера Ref (" + notNumbers.Count + ", например Ref=\"" + notNumbers[0].text + "\"): вызови patch_report с операцией renumber.", notNumbers[0].line));

            var numbers = declared.Where(d => int.TryParse(d.text, NumberStyles.None, CultureInfo.InvariantCulture, out _)).Select(d => (n: int.Parse(d.text, CultureInfo.InvariantCulture), d.line)).ToList();
            foreach (var group in numbers.GroupBy(n => n.n).Where(g => g.Count() > 1))
                issues.Add(new ReportIssue("error", "refs", "Номер Ref=\"" + group.Key + "\" повторяется " + group.Count() + " раза: номера должны быть уникальны.", group.Skip(1).First().line));

            var set = new HashSet<int>(numbers.Select(n => n.n));
            if (set.Count > 0)
            {
                var missing = Enumerable.Range(0, set.Max() + 1).Where(n => !set.Contains(n)).ToList();
                if (missing.Count > 0 && !(missing.Count == 1 && missing[0] == 0))
                    issues.Add(new ReportIssue("error", "refs", "В нумерации Ref пропущены номера: " + string.Join(", ", missing.Where(m => m != 0).Take(8)) + (missing.Count > 8 ? "…" : "") + ". Нумерация должна идти подряд: patch_report с операцией renumber.", 0));
            }
            foreach (var use in used)
                if (int.TryParse(use.text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && !set.Contains(n))
                    issues.Add(new ReportIssue("error", "refs", "Ссылка #Ref-" + n + " ведёт на несуществующий Ref.", use.line));
        }

        private static void CheckNames(XElement root, List<ReportIssue> issues)
        {
            foreach (var group in root.Descendants().Where(e => e.Attribute("ControlType") != null && e.Attribute("Name") != null).GroupBy(e => (string)e.Attribute("Name")).Where(g => g.Count() > 1))
                issues.Add(new ReportIssue("error", "names", "Имя элемента «" + group.Key + "» повторяется " + group.Count() + " раза: в отчёте имена уникальны.", LineOf(group.Skip(1).First())));
            var parameters = Child(root, "Parameters")?.Elements().ToList() ?? new List<XElement>();
            foreach (var group in parameters.GroupBy(e => (string)e.Attribute("Name")).Where(g => g.Key != null && g.Count() > 1))
                issues.Add(new ReportIssue("error", "names", "Параметр «" + group.Key + "» объявлен " + group.Count() + " раза.", LineOf(group.Skip(1).First())));
        }

        private static void CheckScript(string content, XElement root, List<ReportIssue> issues)
        {
            var scriptAttribute = root.Attribute("ScriptsSource");
            var script = scriptAttribute?.Value ?? "";
            if (scriptAttribute == null)
                issues.Add(new ReportIssue("warning", "script", "У отчёта нет скрипта (ScriptsSource): данные никто не загрузит.", LineOf(root)));
            else
            {
                // литеральные переводы строк и табуляции внутри атрибута XML превращает в пробелы: однострочные комментарии «съедят» остальной код
                try
                {
                    var span = XmlSpans.Parse(content.TrimStart('\uFEFF'));
                    var raw = span.Attribute("ScriptsSource") ?? "";
                    if (raw.IndexOf('\n') >= 0 || raw.IndexOf('\r') >= 0 || raw.IndexOf('\t') >= 0)
                        issues.Add(new ReportIssue("error", "script-escape", "В ScriptsSource переводы строк и табуляции записаны как есть: XML заменит их пробелами и скрипт сломается. Их пишут как &#xD;&#xA; и &#x9; (patch_report script_set делает это сам).", LineOf(root), "xml"));
                }
                catch (FormatException)
                {
                }
            }

            foreach (var issue in CSharp4Scanner.Scan(script))
                issues.Add(new ReportIssue("error", "script-" + issue.Code, issue.Message, issue.Line, "script"));

            var masked = CSharp4Scanner.Mask(script, new List<ScriptIssue>());
            foreach (var scripts in root.Descendants().Where(e => e.Name.LocalName == "Scripts"))
                foreach (var attribute in scripts.Attributes().Where(a => a.Name.LocalName.StartsWith("On", StringComparison.Ordinal)))
                    if (!Regex.IsMatch(masked, "\\b" + Regex.Escape(attribute.Value) + "\\s*\\("))
                        issues.Add(new ReportIssue("warning", "handler", "Обработчик " + attribute.Value + " (" + attribute.Name.LocalName + ") не найден в скрипте: в образцах Pilot такие ссылки встречаются и не мешают, но событие ничего не сделает.", LineOf(scripts)));
        }

        private static void CheckBindings(XElement root, List<ReportIssue> issues)
        {
            foreach (var element in root.Descendants())
            {
                var text = (string)element.Attribute("Text");
                if (text != null && text.Count(c => c == '[') != text.Count(c => c == ']'))
                    issues.Add(new ReportIssue("warning", "binding", "В тексте элемента «" + (string)element.Attribute("Name") + "» не сходятся квадратные скобки привязки: «" + Cut(text, 40) + "».", LineOf(element)));
            }
        }
    }
}
