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
    /// <summary>
    /// Отчёт FastReport (.frx), который встроенный построитель клиента Pilot 26.20 открывает без дополнительных модулей: корень Report,
    /// скрипт в элементе ScriptText, словарь данных в Dictionary, страницы ReportPage с полосами. Данные в отчёт клиент не передаёт:
    /// скрипт получает их сам через ReportContainerKeeper.BuildReportData и регистрирует таблицы (Report.RegisterData).
    /// </summary>
    public static class FrxXml
    {
        public const string RootName = "Report";
        public const string SourceTypesParameter = "source_types_names";
        public const int MaxChars = 3 * 1024 * 1024;
        private const int MaxObjectsPerBand = 20;
        private const int MaxObjectsTotal = 120;

        /// <summary>Параметры, которые клиент задаёт отчёту при построении.</summary>
        public static readonly string[] ClientParameters = { "access_key", "connection_id", "timezone_offset", "objects_ids" };

        // ---- скрипт ----

        private static XmlSpan ScriptElement(string content, out XmlSpan root)
        {
            root = XmlSpans.Parse(content);
            if (root.Tag != RootName)
                throw new FormatException("Корень .frx должен быть <Report>, а не <" + root.Tag + ">.");
            return root.Children.FirstOrDefault(c => c.Tag == "ScriptText");
        }

        /// <summary>Скрипт отчёта (элемент ScriptText) обычным текстом C#; пусто, если скрипта нет.</summary>
        public static string GetScript(string content)
        {
            var element = ScriptElement(content, out _);
            if (element == null || element.SelfClosing)
                return "";
            return DecodeText(content.Substring(element.OpenEnd, element.CloseStart - element.OpenEnd));
        }

        /// <summary>Заменяет содержимое ScriptText (создаёт элемент первым в корне, если его не было); остальной файл не трогает.</summary>
        public static string SetScript(string content, string script)
        {
            var element = ScriptElement(content, out var root);
            var newline = content.Contains("\r\n") ? "\r\n" : "\n";
            var text = EscapeText(script, newline);
            if (element == null)
            {
                var tag = "<ScriptText>" + text + "</ScriptText>";
                if (root.SelfClosing)
                {
                    var open = content.Substring(root.Start, root.OpenEnd - root.Start);
                    return content.Substring(0, root.Start) + open.Substring(0, open.Length - 2).TrimEnd() + ">" + newline + "  " + tag + newline + "</Report>" + content.Substring(root.End);
                }
                return content.Substring(0, root.OpenEnd) + newline + "  " + tag + content.Substring(root.OpenEnd);
            }
            if (element.SelfClosing)
            {
                var open = content.Substring(element.Start, element.OpenEnd - element.Start);
                return content.Substring(0, element.Start) + open.Substring(0, open.Length - 2).TrimEnd() + ">" + text + "</ScriptText>" + content.Substring(element.End);
            }
            return content.Substring(0, element.OpenEnd) + text + content.Substring(element.CloseStart);
        }

        public static string WithoutScript(string content, string placeholder = "")
        {
            XmlSpan element;
            try
            {
                element = ScriptElement(content, out _);
            }
            catch (FormatException)
            {
                return content;
            }
            if (element == null || element.SelfClosing)
                return content;
            return content.Substring(0, element.OpenEnd) + placeholder + content.Substring(element.CloseStart);
        }

        private static string DecodeText(string raw)
        {
            var sb = new StringBuilder();
            var at = 0;
            foreach (Match cdata in Regex.Matches(raw, "<!\\[CDATA\\[(.*?)\\]\\]>", RegexOptions.Singleline))
            {
                sb.Append(ReportXml.Unescape(raw.Substring(at, cdata.Index - at)));
                sb.Append(cdata.Groups[1].Value);
                at = cdata.Index + cdata.Length;
            }
            sb.Append(ReportXml.Unescape(raw.Substring(at)));
            return sb.ToString();
        }

        /// <summary>В тексте элемента экранируются только &amp;, &lt; и &gt;; переводы строк остаются настоящими, как в файлах FastReport.</summary>
        private static string EscapeText(string text, string newline) =>
            (text ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", newline);

        /// <summary>Типы из параметра source_types_names (через «;»): их клиент берёт при «Добавить отчёт с диска». Пусто, если параметра нет или файл не разбирается.</summary>
        public static string[] SourceTypes(string content)
        {
            try
            {
                var root = XDocument.Parse(content.TrimStart('\uFEFF')).Root;
                var parameter = root?.Elements().Where(e => e.Name.LocalName == "Dictionary").SelectMany(d => d.Elements())
                    .FirstOrDefault(e => e.Name.LocalName == "Parameter" && (string)e.Attribute("Name") == SourceTypesParameter);
                var value = (string)parameter?.Attribute("AsString") ?? "";
                return value.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).Where(t => t.Length > 0).ToArray();
            }
            catch (System.Xml.XmlException)
            {
                return new string[0];
            }
        }

        // ---- устройство отчёта ----

        private static readonly string[] BandSuffix = { "Band" };

        private static bool IsBand(XElement e) => e.Name.LocalName.EndsWith("Band", StringComparison.Ordinal);

        /// <summary>Краткое описание отчёта для модели: параметры, источники данных, страницы с полосами и объектами, скрипт.</summary>
        public static JObject Outline(string content)
        {
            var doc = XDocument.Parse(content.TrimStart('﻿'));
            var root = doc.Root ?? throw new FormatException("В отчёте нет корневого элемента.");
            var result = new JObject { ["format"] = "frx", ["scriptLanguage"] = (string)root.Attribute("ScriptLanguage") };
            Set(result, "startReportEvent", (string)root.Attribute("StartReportEvent"));
            Set(result, "finishReportEvent", (string)root.Attribute("FinishReportEvent"));
            Set(result, "description", (string)root.Attribute("ReportInfo.Description"));

            var dictionary = root.Elements().FirstOrDefault(e => e.Name.LocalName == "Dictionary");
            var parameters = new JArray();
            var sources = new JArray();
            var totals = new JArray();
            var relations = new JArray();
            if (dictionary != null)
                foreach (var item in dictionary.Elements())
                {
                    var tag = item.Name.LocalName;
                    if (tag == "Parameter")
                    {
                        var p = new JObject { ["name"] = (string)item.Attribute("Name"), ["type"] = ShortType((string)item.Attribute("DataType")) };
                        Set(p, "value", (string)item.Attribute("AsString") ?? (string)item.Attribute("Expression"));
                        Set(p, "description", (string)item.Attribute("Description"));
                        parameters.Add(p);
                    }
                    else if (tag == "Total")
                        totals.Add(new JObject { ["name"] = (string)item.Attribute("Name"), ["expression"] = (string)item.Attribute("Expression"), ["evaluator"] = (string)item.Attribute("Evaluator") });
                    else if (tag == "Relation")
                        relations.Add(new JObject { ["name"] = (string)item.Attribute("Name"), ["parent"] = (string)item.Attribute("ParentDataSource"), ["child"] = (string)item.Attribute("ChildDataSource") });
                    else if (tag.EndsWith("DataSource", StringComparison.Ordinal) || tag.EndsWith("DataConnection", StringComparison.Ordinal))
                    {
                        var s = new JObject { ["name"] = (string)item.Attribute("Name"), ["kind"] = tag };
                        Set(s, "referenceName", (string)item.Attribute("ReferenceName"));
                        s["columns"] = new JArray(Columns(item).Select(c => (string)c.Attribute("Name") + ":" + ShortType((string)c.Attribute("DataType"))));
                        sources.Add(s);
                    }
                }
            result["parameters"] = parameters;
            result["dataSources"] = sources;
            if (relations.Count > 0)
                result["relations"] = relations;
            if (totals.Count > 0)
                result["totals"] = totals;
            var sourceTypes = parameters.OfType<JObject>().FirstOrDefault(p => (string)p["name"] == SourceTypesParameter);
            if (sourceTypes != null)
                result["sourceTypes"] = sourceTypes["value"];

            var budget = new Budget { Left = MaxObjectsTotal };
            var pages = new JArray();
            foreach (var page in root.Elements().Where(e => e.Name.LocalName == "ReportPage"))
            {
                var p = new JObject { ["name"] = (string)page.Attribute("Name") };
                Set(p, "paper", Paper(page));
                if (PaperSize(page, out var paperWidth, out var paperHeight) && paperWidth > paperHeight)
                    p["landscape"] = true;
                p["bands"] = new JArray(page.Elements().Where(IsBand).Select(b => Band(b, budget)));
                pages.Add(p);
            }
            result["pages"] = pages;
            if (budget.Cut)
                result["note"] = "Список объектов сокращён: нужный элемент читай через get_report part=element:Имя.";

            var styles = (root.Elements().FirstOrDefault(e => e.Name.LocalName == "Styles")?.Elements() ?? Enumerable.Empty<XElement>()).Select(s => (string)s.Attribute("Name")).Where(n => n != null).ToList();
            if (styles.Count > 0)
                result["styles"] = new JArray(styles);

            var script = GetScript(content);
            var masked = CSharp4Scanner.Mask(script, new List<ScriptIssue>());
            var scriptInfo = new JObject
            {
                ["lines"] = script.Length == 0 ? 0 : script.Split('\n').Length,
                ["chars"] = script.Length,
                ["classes"] = new JArray(Regex.Matches(masked, "\\bclass\\s+(\\w+)").Cast<Match>().Select(m => m.Groups[1].Value).Distinct()),
                ["methods"] = new JArray(Regex.Matches(masked, "(?:^|[\\s;}])(?:public|private|protected|internal)?\\s*(?:static\\s+)?[\\w<>\\[\\],.?]+\\s+(\\w+)\\s*\\([^)]*\\)\\s*\\{", RegexOptions.Multiline).Cast<Match>().Select(m => m.Groups[1].Value).Where(n => n != "if" && n != "for" && n != "foreach" && n != "while" && n != "switch" && n != "catch" && n != "using" && n != "lock").Distinct()),
            };
            var registered = RegisteredNames(masked, script).ToList();
            if (registered.Count > 0)
                scriptInfo["registerData"] = new JArray(registered);
            scriptInfo["usesReportContainer"] = script.IndexOf("ReportContainerKeeper", StringComparison.Ordinal) >= 0;
            result["script"] = scriptInfo;

            var handlers = new JArray();
            foreach (var element in doc.Descendants())
                foreach (var attribute in element.Attributes().Where(a => a.Name.LocalName.EndsWith("Event", StringComparison.Ordinal) && a.Value.Length > 0))
                    handlers.Add((element == root ? "отчёт" : (string)element.Attribute("Name") ?? element.Name.LocalName) + ": " + attribute.Name.LocalName + " = " + attribute.Value);
            if (handlers.Count > 0)
                result["handlers"] = handlers;
            return result;
        }

        private sealed class Budget
        {
            public int Left;
            public bool Cut;
        }

        private static IEnumerable<XElement> Columns(XElement source) =>
            source.Elements().Where(e => e.Name.LocalName == "Column").SelectMany(c => new[] { c }.Concat(Columns(c)));

        private static JObject Band(XElement band, Budget budget)
        {
            var json = new JObject { ["kind"] = band.Name.LocalName, ["name"] = (string)band.Attribute("Name") };
            Set(json, "height", (string)band.Attribute("Height"));
            Set(json, "dataSource", (string)band.Attribute("DataSource"));
            Set(json, "condition", (string)band.Attribute("Condition"));
            Set(json, "filter", (string)band.Attribute("Filter"));
            Set(json, "sort", band.Elements().FirstOrDefault(e => e.Name.LocalName == "Sort")?.Elements().Select(s => (string)s.Attribute("Expression")).FirstOrDefault());

            var items = new JArray();
            var perBand = 0;
            foreach (var obj in band.Elements().Where(e => !IsBand(e) && e.Name.LocalName != "Sort" && e.Name.LocalName != "Highlight"))
            {
                if (perBand >= MaxObjectsPerBand || budget.Left <= 0)
                {
                    budget.Cut = true;
                    break;
                }
                var text = (string)obj.Attribute("Text") ?? obj.Elements().FirstOrDefault(e => e.Name.LocalName == "Text")?.Value;
                items.Add(obj.Name.LocalName + " " + (string)obj.Attribute("Name") + (string.IsNullOrEmpty(text) ? "" : " «" + Cut(text, 50) + "»"));
                perBand++;
                budget.Left--;
            }
            if (items.Count > 0)
                json["objects"] = items;
            var inner = band.Elements().Where(IsBand).Select(b => Band(b, budget)).ToList();
            if (inner.Count > 0)
                json["bands"] = new JArray(inner);
            return json;
        }

        private static string Paper(XElement page)
        {
            var width = (string)page.Attribute("PaperWidth");
            var height = (string)page.Attribute("PaperHeight");
            if (width == null && height == null)
                return "A4 (по умолчанию)";
            return (width ?? "210") + "x" + (height ?? "297") + " мм";
        }

        /// <summary>Размер листа в мм (по умолчанию A4 книжный). Ориентацию FastReport берёт только из PaperWidth и PaperHeight: Landscape=true при 210x297 даёт книжный лист.</summary>
        private static bool PaperSize(XElement page, out double width, out double height)
        {
            width = 210;
            height = 297;
            var w = (string)page.Attribute("PaperWidth");
            var h = (string)page.Attribute("PaperHeight");
            var ok = true;
            if (w != null && !double.TryParse(w, NumberStyles.Float, CultureInfo.InvariantCulture, out width))
                ok = false;
            if (h != null && !double.TryParse(h, NumberStyles.Float, CultureInfo.InvariantCulture, out height))
                ok = false;
            return ok;
        }

        private static IEnumerable<string> RegisteredNames(string masked, string script)
        {
            // имя в кавычках маскировано, поэтому ищем по исходному тексту, а комментарии отсекаем через позиции в маске
            foreach (Match m in Regex.Matches(script, "RegisterData\\s*\\(\\s*[^,()]+,\\s*\"([^\"]+)\""))
                if (m.Index < masked.Length && masked.Substring(m.Index, "RegisterData".Length) == "RegisterData")
                    yield return m.Groups[1].Value;
        }

        private static void Set(JObject json, string name, string value)
        {
            if (!string.IsNullOrEmpty(value))
                json[name] = value;
        }

        private static string ShortType(string type)
        {
            if (string.IsNullOrEmpty(type))
                return type;
            var dot = type.LastIndexOf('.');
            return dot >= 0 ? type.Substring(dot + 1) : type;
        }

        private static string Cut(string text, int max) =>
            text.Length <= max ? text.Replace('\r', ' ').Replace('\n', ' ') : text.Substring(0, max).Replace('\r', ' ').Replace('\n', ' ') + "…";

        // ---- проверка ----

        /// <summary>
        /// Проверка записи отчёта без клиента: XML, корень, страницы, уникальные имена объектов, скрипт (C# 5), обработчики, привязки к словарю данных.
        /// Что отчёт откроется и покажет данные, видно только в клиенте.
        /// </summary>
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
                using (var reader = XmlReader.Create(new System.IO.StringReader(content.TrimStart('﻿')), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                    doc = XDocument.Load(reader, LoadOptions.SetLineInfo);
            }
            catch (XmlException ex)
            {
                issues.Add(new ReportIssue("error", "xml", "XML не разбирается: " + ex.Message, ex.LineNumber));
                return issues;
            }

            var root = doc.Root;
            if (root.Name.LocalName != RootName)
            {
                issues.Add(new ReportIssue("error", "root", "Корневой элемент .frx должен быть Report, а не " + root.Name.LocalName + ".", LineOf(root)));
                return issues;
            }
            var language = (string)root.Attribute("ScriptLanguage");
            if (language != null && !string.Equals(language, "CSharp", StringComparison.OrdinalIgnoreCase))
                issues.Add(new ReportIssue("error", "language", "ScriptLanguage=\"" + language + "\": скрипты отчётов Pilot пишутся на C#, нужен ScriptLanguage=\"CSharp\".", LineOf(root)));

            var pages = root.Elements().Where(e => e.Name.LocalName == "ReportPage").ToList();
            if (pages.Count == 0)
                issues.Add(new ReportIssue("error", "pages", "В отчёте нет ни одной страницы ReportPage.", LineOf(root)));

            var dictionary = root.Elements().FirstOrDefault(e => e.Name.LocalName == "Dictionary");
            var dictionaryItems = dictionary?.Elements().ToList() ?? new List<XElement>();
            var sources = dictionaryItems.Where(e => e.Name.LocalName.EndsWith("DataSource", StringComparison.Ordinal)).ToList();
            var sourceNames = new HashSet<string>(sources.SelectMany(s => new[] { (string)s.Attribute("Name"), (string)s.Attribute("ReferenceName") }).Where(n => !string.IsNullOrEmpty(n)), StringComparer.Ordinal);

            CheckNames(root, dictionaryItems, issues);
            var script = FrxXml.GetScript(content);
            var masked = CSharp4Scanner.Mask(script, new List<ScriptIssue>());
            CheckScript(root, script, masked, issues);
            CheckData(root, pages, dictionaryItems, sources, sourceNames, script, masked, issues);
            CheckLayout(pages, issues);
            CheckExpressions(root, sources, issues);

            if (!dictionaryItems.Any(p => p.Name.LocalName == "Parameter" && (string)p.Attribute("Name") == SourceTypesParameter))
                issues.Add(new ReportIssue("warning", "source-types", "Нет параметра " + SourceTypesParameter + " (<Parameter Name=\"source_types_names\" DataType=\"System.String\" AsString=\"тип1;тип2\"/>): по нему клиент узнаёт типы при «Добавить отчёт с диска». В Pilot типы для меню «Построить отчёт» задаются при сохранении (types).", LineOf(root)));
            return issues;
        }

        private static int LineOf(XObject element) => (element as IXmlLineInfo)?.LineNumber ?? 0;

        private static void CheckNames(XElement root, List<XElement> dictionaryItems, List<ReportIssue> issues)
        {
            var objects = root.Elements().Where(e => e.Name.LocalName == "ReportPage" || e.Name.LocalName == "DialogPage").SelectMany(p => new[] { p }.Concat(p.Descendants())).Where(e => e.Attribute("Name") != null);
            foreach (var group in objects.GroupBy(e => (string)e.Attribute("Name")).Where(g => g.Count() > 1))
                issues.Add(new ReportIssue("error", "names", "Имя «" + group.Key + "» повторяется " + group.Count() + " раза: имена объектов отчёта уникальны.", LineOf(group.Skip(1).First())));
            foreach (var group in dictionaryItems.Where(e => e.Name.LocalName == "Parameter").GroupBy(e => (string)e.Attribute("Name")).Where(g => g.Key != null && g.Count() > 1))
                issues.Add(new ReportIssue("error", "names", "Параметр «" + group.Key + "» объявлен " + group.Count() + " раза.", LineOf(group.Skip(1).First())));
        }

        private static void CheckScript(XElement root, string script, string masked, List<ReportIssue> issues)
        {
            if (script.Length == 0)
            {
                issues.Add(new ReportIssue("warning", "script", "У отчёта нет скрипта (ScriptText): данные никто не загрузит, клиент ничего в отчёт не передаёт.", LineOf(root)));
                return;
            }
            foreach (var issue in CSharp4Scanner.Scan(script, true))
                issues.Add(new ReportIssue("error", "script-" + issue.Code, issue.Message.Replace("C# 4", "C# 5"), issue.Line, "script"));

            if (!Regex.IsMatch(masked, "\\bclass\\s+ReportScript\\b"))
                issues.Add(new ReportIssue("error", "script-class", "В скрипте нет класса ReportScript внутри namespace FastReport: FastReport ищет код отчёта именно в нём.", 0, "script"));

            var startEvent = (string)root.Attribute("StartReportEvent");
            foreach (var element in new[] { root }.Concat(root.Descendants()))
                foreach (var attribute in element.Attributes().Where(a => a.Name.LocalName.EndsWith("Event", StringComparison.Ordinal) && a.Value.Length > 0))
                    if (!Regex.IsMatch(masked, "\\b" + Regex.Escape(attribute.Value) + "\\s*\\("))
                        issues.Add(new ReportIssue("error", "handler", "Обработчик " + attribute.Value + " (" + attribute.Name.LocalName + ") не найден в скрипте: отчёт не скомпилируется.", LineOf(element)));
            if (startEvent == null && script.IndexOf("ReportContainerKeeper", StringComparison.Ordinal) >= 0)
                issues.Add(new ReportIssue("warning", "start-event", "В скрипте есть загрузка данных, но у корня нет StartReportEvent: метод, который вызывает BuildReportData, не будет запущен (StartReportEvent=\"_StartReport\").", LineOf(root)));
        }

        private static void CheckData(XElement root, List<XElement> pages, List<XElement> dictionaryItems, List<XElement> sources, HashSet<string> sourceNames, string script, string masked, List<ReportIssue> issues)
        {
            var registered = RegisteredNames(masked, script).ToList();
            foreach (var name in registered)
                if (sources.Count > 0 && !sources.Any(s => (string)s.Attribute("ReferenceName") == name || (string)s.Attribute("Name") == name))
                    issues.Add(new ReportIssue("warning", "register", "В скрипте RegisterData(..., \"" + name + "\"), но в Dictionary нет источника с таким Name или ReferenceName: объект станет доступен только по имени из скрипта, привязать к нему DataBand в XML нельзя.", 0, "script"));
            foreach (var source in sources)
            {
                var reference = (string)source.Attribute("ReferenceName") ?? (string)source.Attribute("Name");
                if (script.Length > 0 && registered.Count > 0 && !registered.Contains(reference))
                    issues.Add(new ReportIssue("warning", "register", "Источник «" + (string)source.Attribute("Name") + "» (ReferenceName " + reference + ") не зарегистрирован в скрипте через RegisterData: данных в нём не будет.", LineOf(source)));
            }

            foreach (var band in pages.SelectMany(p => p.Descendants()).Where(e => e.Name.LocalName == "DataBand"))
            {
                var bandName = (string)band.Attribute("Name");
                var source = (string)band.Attribute("DataSource");
                if (source != null)
                {
                    if (!sourceNames.Contains(source))
                        issues.Add(new ReportIssue("warning", "data-band", "У полосы " + bandName + " DataSource=\"" + source + "\", а в Dictionary такого источника нет.", LineOf(band)));
                }
                else if (bandName != null && !Regex.IsMatch(masked, "\\b" + Regex.Escape(bandName) + "\\.DataSource\\s*="))
                    issues.Add(new ReportIssue("warning", "data-band", "Полоса данных " + bandName + " не привязана к источнику: нет атрибута DataSource и скрипт не присваивает " + bandName + ".DataSource.", LineOf(band)));
            }

            foreach (var total in dictionaryItems.Where(e => e.Name.LocalName == "Total"))
            {
                var evaluator = (string)total.Attribute("Evaluator");
                if (evaluator != null && !pages.SelectMany(p => p.Descendants()).Any(e => (string)e.Attribute("Name") == evaluator))
                    issues.Add(new ReportIssue("warning", "total", "Итог " + (string)total.Attribute("Name") + ": полосы Evaluator=\"" + evaluator + "\" в отчёте нет.", LineOf(total)));
            }
        }

        private static readonly string[] SizeAttributes = { "Left", "Top", "Width", "Height", "PaperWidth", "PaperHeight" };

        /// <summary>Молчаливые ошибки FastReport: клиент их не показывает, отчёт просто получается неверным (проверено построением отчётов в клиентской сборке FastReport).</summary>
        private static void CheckLayout(List<XElement> pages, List<ReportIssue> issues)
        {
            foreach (var page in pages)
            {
                if (string.Equals((string)page.Attribute("Landscape"), "true", StringComparison.OrdinalIgnoreCase) && PaperSize(page, out var width, out var height) && width <= height)
                    issues.Add(new ReportIssue("warning", "orientation", "У страницы " + (string)page.Attribute("Name") + " Landscape=\"true\", но PaperWidth=" + width.ToString(CultureInfo.InvariantCulture) + " меньше PaperHeight=" + height.ToString(CultureInfo.InvariantCulture) +
                        ": лист останется книжным. Ориентацию задают размеры: для альбомной A4 PaperWidth=\"297\" PaperHeight=\"210\".", LineOf(page)));
                foreach (var element in new[] { page }.Concat(page.Descendants()))
                {
                    foreach (var name in SizeAttributes)
                    {
                        var value = (string)element.Attribute(name);
                        if (value != null && Regex.IsMatch(value, "^-?\\d+,\\d+$"))
                            issues.Add(new ReportIssue("warning", "number", "У «" + ((string)element.Attribute("Name") ?? element.Name.LocalName) + "» " + name + "=\"" + value + "\": дробная часть через точку (37.8), с запятой FastReport читает без ошибки, но размеры получаются неверными.", LineOf(element)));
                    }
                    var text = (string)element.Attribute("Text");
                    if (text == null)
                        continue;
                    var name2 = (string)element.Attribute("Name");
                    var aggregate = Regex.Match(text, "\\[\\s*(Count|Sum|Avg|Min|Max)\\s*\\(");
                    if (aggregate.Success)
                        issues.Add(new ReportIssue("error", "aggregate", "В объекте «" + name2 + "» агрегат " + aggregate.Groups[1].Value + "(...) в выражении: в FastReport такой функции нет (ошибка компиляции CS0103). Объяви в Dictionary <Total Name=\"Итог1\" TotalType=\"" + aggregate.Groups[1].Value + "\" Expression=\"[Источник.Колонка]\" Evaluator=\"Data1\"/> и пиши [Итог1].", LineOf(element)));
                    if (Regex.IsMatch(text, "\\[TotalPages\\]"))
                        issues.Add(new ReportIssue("warning", "total-pages", "В объекте «" + name2 + "» [TotalPages] без решётки выводит 0: пиши [TotalPages#] (и [Page#] для номера страницы).", LineOf(element)));
                }
            }
        }

        private static void CheckExpressions(XElement root, List<XElement> sources, List<ReportIssue> issues)
        {
            if (sources.Count == 0)
                return;
            var columns = sources.ToDictionary(s => (string)s.Attribute("ReferenceName") ?? (string)s.Attribute("Name"),
                s => new HashSet<string>(Columns(s).Select(c => (string)c.Attribute("Name")), StringComparer.OrdinalIgnoreCase), StringComparer.Ordinal);
            foreach (var element in root.Elements().Where(e => e.Name.LocalName == "ReportPage").SelectMany(p => p.Descendants()))
            {
                var text = (string)element.Attribute("Text");
                if (text == null)
                    continue;
                if (text.Count(c => c == '[') != text.Count(c => c == ']'))
                    issues.Add(new ReportIssue("warning", "binding", "В тексте объекта «" + (string)element.Attribute("Name") + "» не сходятся квадратные скобки: «" + Cut(text, 40) + "».", LineOf(element)));
                foreach (Match m in Regex.Matches(text, "\\[([A-Za-z_]\\w*)\\.([A-Za-z_][\\w.]*)\\]"))
                    if (columns.TryGetValue(m.Groups[1].Value, out var known) && known.Count > 0 && !known.Contains(m.Groups[2].Value.Split('.')[0]))
                        issues.Add(new ReportIssue("warning", "column", "В объекте «" + (string)element.Attribute("Name") + "» привязка [" + m.Groups[1].Value + "." + m.Groups[2].Value + "]: у источника " + m.Groups[1].Value + " нет колонки " + m.Groups[2].Value + " (есть: " + string.Join(", ", known.Take(8)) + ").", LineOf(element)));
            }
        }
    }
}
