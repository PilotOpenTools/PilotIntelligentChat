using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace PilotIntelligentChat.Core.Reports
{
    /// <summary>Правка отчёта не может быть выполнена: сообщение возвращается модели как есть.</summary>
    public sealed class ReportEditException : Exception
    {
        public ReportEditException(string message)
            : base(message)
        {
        }
    }

    /// <summary>
    /// Точечные правки текста отчёта вместо пересылки файла целиком (отчёт 20-30 тысяч символов). Работают на тексте и не пересобирают XML:
    /// всё, что не затронуто правкой, остаётся байт в байт.
    /// </summary>
    public static class ReportPatch
    {
        public const int MaxEdits = 50;

        /// <summary>То же, формат определяется по тексту отчёта.</summary>
        public static string Apply(string content, JArray edits, List<string> log) => Apply(ReportFormats.Detect(content), content, edits, log);

        /// <summary>Применяет правки по порядку. Если одна не прошла, бросает исключение с её номером, и ничего не применяется.</summary>
        public static string Apply(IReportFormat format, string content, JArray edits, List<string> log)
        {
            if (edits == null || edits.Count == 0)
                throw new ReportEditException("Нет правок: передай edits.");
            if (edits.Count > MaxEdits)
                throw new ReportEditException("Правок " + edits.Count + ", за один вызов не больше " + MaxEdits + ".");

            var current = content;
            var structural = false;
            for (var i = 0; i < edits.Count; i++)
            {
                var edit = edits[i] as JObject ?? throw new ReportEditException("Правка " + (i + 1) + ": ожидается объект с полем op.");
                var op = ((string)edit["op"] ?? "").Trim().ToLowerInvariant();
                try
                {
                    string note;
                    switch (op)
                    {
                        case "replace":
                            current = Replace(format, current, Required(edit, "find"), Text(edit, "with"), Flag(edit, "all"), false, out note);
                            break;
                        case "script_replace":
                            current = Replace(format, current, Required(edit, "find"), Text(edit, "with"), Flag(edit, "all"), true, out note);
                            break;
                        case "script_set":
                            current = format.SetScript(current, Required(edit, "text"));
                            note = "скрипт заменён целиком";
                            break;
                        case "set_attributes":
                            current = SetAttributes(format, current, Required(edit, "name"), edit["attributes"] as JObject ?? throw new ReportEditException("Нужен объект attributes: имя атрибута → значение (null убирает атрибут)."), out note);
                            break;
                        case "element_replace":
                            current = ReplaceElement(format, current, Required(edit, "name"), Required(edit, "xml"), out note);
                            structural = true;
                            break;
                        case "element_remove":
                            current = RemoveElement(current, Required(edit, "name"), out note);
                            structural = true;
                            break;
                        case "element_insert":
                            current = format.HasRefs
                                ? InsertElement(current, Required(edit, "name"), (string)edit["into"] ?? "Controls", Required(edit, "xml"), (string)edit["before"], (string)edit["after"], out note)
                                : InsertFrxElement(current, Required(edit, "name"), Required(edit, "xml"), (string)edit["before"], (string)edit["after"], out note);
                            structural = true;
                            break;
                        case "renumber":
                            if (!format.HasRefs)
                                throw new ReportEditException("Операция renumber есть только у .repx: в .frx номеров Ref нет.");
                            current = format.Renumber(current, out var changed);
                            note = "номера Ref приведены в порядок (изменено " + changed + ")";
                            break;
                        default:
                            throw new ReportEditException("Неизвестная операция «" + op + "». Можно: replace, script_replace, script_set, set_attributes, element_replace, element_remove, element_insert, renumber.");
                    }
                    log?.Add((i + 1) + ". " + op + ": " + note);
                }
                catch (ReportEditException ex)
                {
                    throw new ReportEditException("Правка " + (i + 1) + " (" + op + "): " + ex.Message + " Ничего не применено.");
                }
                catch (FormatException ex)
                {
                    throw new ReportEditException("Правка " + (i + 1) + " (" + op + "): XML не разбирается: " + ex.Message + " Ничего не применено.");
                }
            }

            if (format.HasRefs && (structural || current.IndexOf("Ref=\"new\"", StringComparison.Ordinal) >= 0))
            {
                var renumbered = format.Renumber(current, out var count);
                if (count > 0)
                {
                    current = renumbered;
                    log?.Add("Номера Ref выровнены автоматически (изменено " + count + ").");
                }
            }
            return current;
        }

        private static string Required(JObject edit, string name)
        {
            var value = (string)edit[name];
            if (string.IsNullOrEmpty(value))
                throw new ReportEditException("Не задано поле " + name + ".");
            return value;
        }

        private static string Text(JObject edit, string name) => (string)edit[name] ?? "";

        private static bool Flag(JObject edit, string name) => edit[name] != null && edit[name].Type == JTokenType.Boolean && (bool)edit[name];

        // ---- текст ----

        private static string Replace(IReportFormat format, string content, string find, string with, bool all, bool inScript, out string note)
        {
            var target = inScript ? format.GetScript(content).Replace("\r\n", "\n") : content;
            var haystack = target;
            var needle = inScript ? find.Replace("\r\n", "\n") : find;
            var positions = new List<int>();
            for (var at = haystack.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = haystack.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
                positions.Add(at);
            if (positions.Count == 0)
                throw new ReportEditException("Текст не найден" + (inScript ? " в скрипте" : "") + ": «" + Cut(find) + "». Скопируй его из get_report дословно, с пробелами и переводами строк.");
            if (positions.Count > 1 && !all)
                throw new ReportEditException("Текст «" + Cut(find) + "» встречается " + positions.Count + " раза" + (inScript ? " в скрипте (строки " + string.Join(", ", positions.Take(6).Select(p => haystack.Take(p).Count(c => c == '\n') + 1)) + ")" : " (строки " + string.Join(", ", positions.Take(6).Select(p => XmlSpans.LineOf(haystack, p))) + ")") + ". Добавь соседний текст, чтобы он был единственным, или all=true.");

            var replacement = inScript ? with.Replace("\r\n", "\n") : with;
            var changed = all ? haystack.Replace(needle, replacement) : haystack.Substring(0, positions[0]) + replacement + haystack.Substring(positions[0] + needle.Length);
            note = (all ? positions.Count + " замен" : "1 замена") + (inScript ? " в скрипте" : "");
            return inScript ? format.SetScript(content, changed) : changed;
        }

        private static string Cut(string text)
        {
            var one = text.Replace("\r", "").Replace("\n", "⏎");
            return one.Length <= 60 ? one : one.Substring(0, 60) + "…";
        }

        // ---- элементы ----

        private static XmlSpan Find(XmlSpan root, string name) =>
            XmlSpans.FindByName(root, name) ?? throw new ReportEditException("Элемента с Name=\"" + name + "\" нет. Имена смотри в get_report (outline).");

        private static string SetAttributes(IReportFormat format, string content, string name, JObject attributes, out string note)
        {
            var element = Find(XmlSpans.Parse(content), name);
            var tag = content.Substring(element.Start, element.OpenEnd - element.Start);
            var closing = element.SelfClosing ? "/>" : ">";
            var body = tag.Substring(0, tag.Length - closing.Length);
            var changed = new List<string>();
            foreach (var property in attributes.Properties())
            {
                if (property.Name == "Ref")
                    throw new ReportEditException("Атрибут Ref правится только через renumber.");
                var regex = new Regex("(\\s)" + Regex.Escape(property.Name) + "=\"[^\"]*\"");
                if (property.Value.Type == JTokenType.Null)
                {
                    if (regex.IsMatch(body))
                    {
                        body = regex.Replace(body, "", 1);
                        changed.Add(property.Name + " убран");
                    }
                    continue;
                }
                var value = format.HasRefs ? ReportXml.Escape((string)property.Value) : EscapeAttribute((string)property.Value);
                var text = " " + property.Name + "=\"" + value + "\"";
                if (regex.IsMatch(body))
                    body = regex.Replace(body, m => m.Groups[1].Value + property.Name + "=\"" + value + "\"", 1);
                else
                    body = body.TrimEnd() + text;
                changed.Add(property.Name);
            }
            note = name + ": " + (changed.Count == 0 ? "ничего не изменилось" : string.Join(", ", changed));
            return content.Substring(0, element.Start) + (element.SelfClosing ? body.TrimEnd() + " />" : body + ">") + content.Substring(element.OpenEnd);
        }

        private static string ReplaceElement(IReportFormat format, string content, string name, string xml, out string note)
        {
            var root = XmlSpans.Parse(content);
            var element = Find(root, name);
            if (element == root)
                throw new ReportEditException("Корневой элемент заменять нельзя.");
            note = name + " заменён";
            return content.Substring(0, element.Start) + (format.HasRefs ? WithTag(xml, element.Tag) : OneElement(xml)) + content.Substring(element.End);
        }

        private static string RemoveElement(string content, string name, out string note)
        {
            var root = XmlSpans.Parse(content);
            var element = Find(root, name);
            if (element == root)
                throw new ReportEditException("Корневой элемент удалять нельзя.");
            var start = element.Start;
            while (start > 0 && (content[start - 1] == ' ' || content[start - 1] == '\t'))
                start--;
            if (start > 0 && content[start - 1] == '\n')
            {
                start--;
                if (start > 0 && content[start - 1] == '\r')
                    start--;
            }
            var descendants = element.Descendants().Count(d => d.Attribute("Name") != null);
            note = name + " удалён" + (descendants > 0 ? " вместе с вложенными элементами (" + descendants + ")" : "");
            return content.Substring(0, start) + content.Substring(element.End);
        }

        private static string InsertElement(string content, string name, string into, string xml, string before, string after, out string note)
        {
            var root = XmlSpans.Parse(content);
            var element = Find(root, name);
            if (!Regex.IsMatch(into, "^[A-Z][A-Za-z]*$"))
                throw new ReportEditException("Список into должен быть именем вида Controls, Bands, Rows, Cells.");
            var container = element.Children.FirstOrDefault(c => c.Tag == into);

            var insertion = WithTag(xml, "Item");
            string result;
            if (container == null)
            {
                // у элемента ещё нет такого списка (например, у пустой полосы нет Controls): создаём его первым вложенным
                var newList = "<" + into + ">\n" + insertion + "\n</" + into + ">";
                if (element.SelfClosing)
                {
                    var open = content.Substring(element.Start, element.OpenEnd - element.Start);
                    result = content.Substring(0, element.Start) + open.Substring(0, open.Length - 2).TrimEnd() + ">\n" + newList + "\n</" + element.Tag + ">" + content.Substring(element.End);
                }
                else
                    result = content.Substring(0, element.OpenEnd) + "\n" + newList + content.Substring(element.OpenEnd);
            }
            else if (container.SelfClosing)
            {
                var open = content.Substring(container.Start, container.OpenEnd - container.Start);
                var expanded = open.Substring(0, open.Length - 2).TrimEnd() + ">" + "\n" + insertion + "\n</" + container.Tag + ">";
                result = content.Substring(0, container.Start) + expanded + content.Substring(container.End);
            }
            else
            {
                int at;
                if (before != null || after != null)
                {
                    var sibling = container.Children.FirstOrDefault(c => c.Attribute("Name") == (before ?? after)) ?? throw new ReportEditException("В списке " + into + " элемента «" + name + "» нет «" + (before ?? after) + "».");
                    at = before != null ? sibling.Start : sibling.End;
                }
                else
                    at = container.CloseStart;
                result = content.Substring(0, at) + (before != null ? insertion + "\n" : "\n" + insertion + (at == container.CloseStart ? "\n" : "")) + content.Substring(at);
            }

            // нумерация ItemN внутри списка идёт подряд
            var reparsed = XmlSpans.Parse(result);
            var again = Find(reparsed, name);
            var list = again.Children.First(c => c.Tag == into);
            var edits = new List<(int index, string from, string to)>();
            var number = 1;
            foreach (var child in list.Children.Where(c => Regex.IsMatch(c.Tag, "^Item\\d*$")))
            {
                var wanted = "Item" + number++;
                if (child.Tag != wanted)
                {
                    edits.Add((child.Start + 1, child.Tag, wanted));
                    if (!child.SelfClosing)
                        edits.Add((child.CloseStart + 2, child.Tag, wanted));
                }
            }
            var sb = new StringBuilder(result);
            foreach (var edit in edits.OrderByDescending(e => e.index))
                sb.Remove(edit.index, edit.from.Length).Insert(edit.index, edit.to);
            note = "в " + name + "/" + into + " добавлен элемент";
            return sb.ToString();
        }

        /// <summary>В атрибуте FastReport переводы строк пишутся как есть, кавычка и угловые скобки экранируются.</summary>
        private static string EscapeAttribute(string text) =>
            (text ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

        private static string OneElement(string xml)
        {
            var text = xml.Trim();
            var span = XmlSpans.Parse(text);
            if (span.Start != 0 || span.End != text.Length)
                throw new ReportEditException("В xml должен быть ровно один элемент без текста вокруг.");
            return text;
        }

        /// <summary>
        /// .frx: объекты вложены прямо в страницу или полосу (Page1 → Data1 → Text1), списков Controls и Item нет.
        /// Новый элемент добавляется последним ребёнком элемента <paramref name="name"/> или рядом с соседом before/after.
        /// </summary>
        private static string InsertFrxElement(string content, string name, string xml, string before, string after, out string note)
        {
            var root = XmlSpans.Parse(content);
            var element = Find(root, name);
            var insertion = OneElement(xml);
            var newName = XmlSpans.Parse(insertion).Attribute("Name");
            if (newName != null && XmlSpans.FindByName(root, newName) != null)
                throw new ReportEditException("Элемент с Name=\"" + newName + "\" уже есть: имена в отчёте уникальны.");
            string result;
            if (before != null || after != null)
            {
                var wanted = before ?? after;
                var sibling = element.Children.FirstOrDefault(c => c.Attribute("Name") == wanted) ?? throw new ReportEditException("Внутри «" + name + "» нет элемента «" + wanted + "».");
                var at = before != null ? sibling.Start : sibling.End;
                result = content.Substring(0, at) + (before != null ? insertion + "\n" : "\n" + insertion) + content.Substring(at);
            }
            else if (element.SelfClosing)
            {
                var open = content.Substring(element.Start, element.OpenEnd - element.Start);
                result = content.Substring(0, element.Start) + open.Substring(0, open.Length - 2).TrimEnd() + ">\n" + insertion + "\n</" + element.Tag + ">" + content.Substring(element.End);
            }
            else
                result = content.Substring(0, element.CloseStart) + insertion + "\n" + content.Substring(element.CloseStart);
            note = "в " + name + " добавлен элемент";
            return result;
        }

        /// <summary>Корневой тег вставляемого XML получает нужное имя (Item1, Item2… в списках DevExpress нумеруются подряд).</summary>
        private static string WithTag(string xml, string tag)
        {
            var text = xml.Trim();
            var span = XmlSpans.Parse(text);
            if (span.Start != 0 || span.End != text.Length)
                throw new ReportEditException("В xml должен быть ровно один элемент без текста вокруг.");
            var result = new StringBuilder(text);
            if (!span.SelfClosing)
                result.Remove(span.CloseStart + 2, span.Tag.Length).Insert(span.CloseStart + 2, tag);
            result.Remove(1, span.Tag.Length).Insert(1, tag);
            return result.ToString();
        }
    }
}
