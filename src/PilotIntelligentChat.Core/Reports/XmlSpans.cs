using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace PilotIntelligentChat.Core.Reports
{
    /// <summary>
    /// Элемент XML с позициями в исходном тексте. Нужен, чтобы править отчёт точечно (заменить, вставить, убрать элемент)
    /// и не переписывать файл целиком: DevExpress хранит отчёт XML-ом с очень точной разметкой, а модель не должна его пересобирать.
    /// Разбор терпимый, а не проверяющий: корректность XML до этого проверяет настоящий разбор (<c>XDocument</c>).
    /// </summary>
    public sealed class XmlSpan
    {
        public string Tag { get; set; }
        public Dictionary<string, string> Attributes { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public List<XmlSpan> Children { get; } = new List<XmlSpan>();
        public XmlSpan Parent { get; set; }

        /// <summary>Индекс «&lt;» начала элемента.</summary>
        public int Start { get; set; }

        /// <summary>Индекс сразу за «&gt;» открывающего тега.</summary>
        public int OpenEnd { get; set; }

        /// <summary>Индекс «&lt;» закрывающего тега; у элемента вида «&lt;A /&gt;» равен <see cref="End"/>.</summary>
        public int CloseStart { get; set; }

        /// <summary>Индекс сразу за элементом.</summary>
        public int End { get; set; }

        public bool SelfClosing { get; set; }

        public string Attribute(string name) => Attributes.TryGetValue(name, out var value) ? value : null;

        public IEnumerable<XmlSpan> Descendants()
        {
            foreach (var child in Children)
            {
                yield return child;
                foreach (var inner in child.Descendants())
                    yield return inner;
            }
        }
    }

    public static class XmlSpans
    {
        private static readonly Regex AttributeRegex = new Regex("([^\\s=/<>]+)\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)')", RegexOptions.Compiled);

        /// <summary>Корневой элемент с вложенными. Бросает <see cref="FormatException"/>, если теги не сходятся.</summary>
        public static XmlSpan Parse(string text)
        {
            XmlSpan root = null;
            XmlSpan current = null;
            var i = 0;
            while (i < text.Length)
            {
                var lt = text.IndexOf('<', i);
                if (lt < 0)
                    break;
                if (string.CompareOrdinal(text, lt, "<!--", 0, 4) == 0)
                {
                    var close = text.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                    i = close < 0 ? text.Length : close + 3;
                    continue;
                }
                if (string.CompareOrdinal(text, lt, "<![CDATA[", 0, 9) == 0)
                {
                    var close = text.IndexOf("]]>", lt + 9, StringComparison.Ordinal);
                    i = close < 0 ? text.Length : close + 3;
                    continue;
                }
                if (lt + 1 < text.Length && (text[lt + 1] == '?' || text[lt + 1] == '!'))
                {
                    var close = text.IndexOf('>', lt + 2);
                    i = close < 0 ? text.Length : close + 1;
                    continue;
                }
                if (lt + 1 < text.Length && text[lt + 1] == '/')
                {
                    var close = text.IndexOf('>', lt + 2);
                    if (close < 0 || current == null)
                        throw new FormatException("Лишний закрывающий тег на позиции " + lt + ".");
                    var name = text.Substring(lt + 2, close - lt - 2).Trim();
                    if (name != current.Tag)
                        throw new FormatException("Тег </" + name + "> не закрывает <" + current.Tag + ">.");
                    current.CloseStart = lt;
                    current.End = close + 1;
                    current = current.Parent;
                    i = close + 1;
                    continue;
                }

                // открывающий тег: имя, атрибуты в кавычках, «>» или «/>»
                var p = lt + 1;
                while (p < text.Length && !char.IsWhiteSpace(text[p]) && text[p] != '>' && text[p] != '/')
                    p++;
                var tag = text.Substring(lt + 1, p - lt - 1);
                var attributesStart = p;
                char quote = '\0';
                for (; p < text.Length; p++)
                {
                    var c = text[p];
                    if (quote != '\0')
                    {
                        if (c == quote)
                            quote = '\0';
                    }
                    else if (c == '"' || c == '\'')
                        quote = c;
                    else if (c == '>')
                        break;
                }
                if (p >= text.Length)
                    throw new FormatException("Не закрыт тег <" + tag + "> на позиции " + lt + ".");
                var selfClosing = text[p - 1] == '/' && quote == '\0';
                var element = new XmlSpan { Tag = tag, Start = lt, OpenEnd = p + 1, SelfClosing = selfClosing, Parent = current };
                foreach (Match m in AttributeRegex.Matches(text.Substring(attributesStart, p - attributesStart)))
                    element.Attributes[m.Groups[1].Value] = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
                if (selfClosing)
                {
                    element.CloseStart = element.End = p + 1;
                }
                if (current != null)
                    current.Children.Add(element);
                else if (root == null)
                    root = element;
                else
                    throw new FormatException("В XML больше одного корневого элемента.");
                if (!selfClosing)
                    current = element;
                i = p + 1;
            }
            if (root == null)
                throw new FormatException("В тексте нет XML-элементов.");
            if (current != null)
                throw new FormatException("Не закрыт элемент <" + current.Tag + ">.");
            return root;
        }

        /// <summary>Первый элемент с атрибутом Name, равным <paramref name="name"/> (как в дизайнере отчётов).</summary>
        public static XmlSpan FindByName(XmlSpan root, string name)
        {
            if (root.Attribute("Name") == name)
                return root;
            foreach (var element in root.Descendants())
                if (element.Attribute("Name") == name)
                    return element;
            return null;
        }

        /// <summary>Номер строки с 1 для индекса в тексте.</summary>
        public static int LineOf(string text, int index)
        {
            var line = 1;
            for (var i = 0; i < index && i < text.Length; i++)
                if (text[i] == '\n')
                    line++;
            return line;
        }
    }
}
