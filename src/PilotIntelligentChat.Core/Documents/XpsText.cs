using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PilotIntelligentChat.Core.Documents
{
    /// <summary>Фрагмент текста на странице XPS с координатами: единицы 1/96 дюйма, Y сверху вниз (верх текста).</summary>
    public sealed class XpsTextBlock
    {
        public string Text { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double FontSize { get; set; }

        /// <summary>Номер страницы с 1.</summary>
        public int Page { get; set; }

        /// <summary>Ширина каждого символа; пусто, если шрифт её не задаёт (тогда символы считаются одинаковыми).</summary>
        public double[] Advances { get; set; }

        /// <summary>Ширина блока посчитана по Indices шрифта (а не по запасной ширине символа): по ней можно судить о пробеле между блоками.</summary>
        public bool ExactAdvances { get; set; }

        public XpsTextBlock Copy() => (XpsTextBlock)MemberwiseClone();
    }

    /// <summary>
    /// Текст страниц XPS с координатами и поиск фразы. Координаты считаются по элементам Glyphs с учётом RenderTransform;
    /// ширина символов берётся из Indices, а где их нет, из вшитого шрифта (XpsFontWidths).
    /// </summary>
    public static class XpsText
    {
        public static List<XpsTextBlock> Blocks(byte[] xps) => Blocks(XpsPackage.Pages(xps));

        public static List<XpsTextBlock> Blocks(IList<XpsPage> pages)
        {
            var result = new List<XpsTextBlock>();
            for (var i = 0; i < pages.Count; i++)
            {
                var root = pages[i].Document.Root;
                if (root == null)
                    continue;
                foreach (var glyph in root.Descendants().Where(e => e.Name.LocalName == "Glyphs"))
                {
                    var block = ToBlock(glyph, root, i + 1, pages[i].Fonts);
                    if (block != null)
                        result.Add(block);
                }
            }
            return result;
        }

        private static XpsTextBlock ToBlock(XElement glyph, XElement root, int page, IReadOnlyDictionary<string, XpsFontWidths> fonts)
        {
            var text = glyph.Attribute("UnicodeString")?.Value;
            if (text != null && text.StartsWith("{}", StringComparison.Ordinal))
                text = text.Substring(2); // префикс «{}» в XPS экранирует строку и в текст не входит
            if (string.IsNullOrEmpty(text))
                return null;

            var originX = Number(glyph.Attribute("OriginX")?.Value);
            var originY = Number(glyph.Attribute("OriginY")?.Value);
            var fontSize = Number(glyph.Attribute("FontRenderingEmSize")?.Value);

            var chain = new List<double[]>();
            for (var current = glyph; current != null && current != root; current = current.Parent)
            {
                var transform = RenderTransformOf(current);
                if (!string.IsNullOrEmpty(transform))
                    chain.Add(ParseMatrix(transform));
            }

            var point = Apply(chain, originX, originY);
            var scale = ScaleX(chain);
            var effectiveSize = fontSize * scale;
            XpsFontWidths font = null;
            var fontUri = glyph.Attribute("FontUri")?.Value;
            if (fontUri != null && fonts != null)
                fonts.TryGetValue(fontUri, out font);
            var advances = ParseAdvances(glyph.Attribute("Indices")?.Value, text, fontSize, scale, font, out var exact);
            return new XpsTextBlock
            {
                Text = text,
                X = point.Item1,
                Y = point.Item2 - effectiveSize, // от базовой линии к верху текста
                Width = advances.Sum(),
                FontSize = effectiveSize,
                Page = page,
                Advances = advances,
                ExactAdvances = exact,
            };
        }

        /// <summary>
        /// Текст одной страницы: строки сверху вниз, внутри строки слева направо. Пробел между соседними фрагментами ставится только там,
        /// где между ними есть зазор: приложения режут «XPS-МАРКЕР-2» на отдельные куски вокруг дефиса, и склеивать их через пробел нельзя.
        /// </summary>
        public static string PageText(IEnumerable<XpsTextBlock> blocks)
        {
            var text = new System.Text.StringBuilder();
            foreach (var line in Lines(blocks))
            {
                if (text.Length > 0)
                    text.Append('\n');
                XpsTextBlock previous = null;
                foreach (var block in line)
                {
                    if (previous != null && NeedsSpace(previous, block))
                        text.Append(' ');
                    text.Append(block.Text);
                    previous = block;
                }
            }
            return text.ToString();
        }

        private static bool NeedsSpace(XpsTextBlock previous, XpsTextBlock next)
        {
            if (char.IsWhiteSpace(previous.Text[previous.Text.Length - 1]) || char.IsWhiteSpace(next.Text[0]))
                return false;
            if (!previous.ExactAdvances)
                return true; // ширина оценочная: по зазору судить нельзя, оставляем пробел
            var gap = next.X - (previous.X + previous.Width);
            return gap > Math.Max(previous.FontSize, next.FontSize) * 0.12;
        }

        /// <summary>
        /// Все вхождения фразы без учёта регистра в порядке чтения. Ищется по тексту строк с теми же пробелами между кусками, что видит модель в doc_text,
        /// поэтому фраза находится и внутри куска, и на стыке соседних кусков строки.
        /// </summary>
        public static List<XpsTextBlock> Find(IList<XpsTextBlock> blocks, string phrase) => Find(blocks, phrase, 0);

        /// <summary>
        /// То же, но строка рвётся на колонки там, где между соседними кусками зазор больше <paramref name="columnGapEm"/> размеров шрифта:
        /// так doc_text для PDF ставит табуляцию между колонками, и фраза не должна склеиваться через колонки. 0: строки не рвутся.
        /// </summary>
        public static List<XpsTextBlock> Find(IList<XpsTextBlock> blocks, string phrase, double columnGapEm)
        {
            if (string.IsNullOrEmpty(phrase))
                throw new ArgumentException("Фраза для поиска пуста.", nameof(phrase));
            return FindInLines(blocks, phrase, columnGapEm, null);
        }

        /// <summary>
        /// Ищет <paramref name="context"/> (фразу из одной строки), а границы выделения даёт только <paramref name="focus"/>, первое вхождение которого внутри context.
        /// Так одно и то же слово, стоящее в странице несколько раз, находится в нужном месте, а выделяется само слово, а не фраза вокруг него.
        /// </summary>
        public static List<XpsTextBlock> FindWithin(IList<XpsTextBlock> blocks, string context, string focus, double columnGapEm)
        {
            if (string.IsNullOrEmpty(context) || string.IsNullOrEmpty(focus))
                throw new ArgumentException("Фраза для поиска пуста.", nameof(focus));
            if (context.IndexOf(focus, StringComparison.OrdinalIgnoreCase) < 0)
                throw new ArgumentException("Искомая фраза должна входить в контекст.", nameof(focus));
            return FindInLines(blocks, context, columnGapEm, focus);
        }

        private static double OffsetIn(XpsTextBlock block, int count)
        {
            if (block.Advances != null && block.Advances.Length >= block.Text.Length)
                return block.Advances.Take(count).Sum();
            return count * block.Width / Math.Max(block.Text.Length, 1);
        }

        private static List<XpsTextBlock> FindInLines(IList<XpsTextBlock> blocks, string phrase, double columnGapEm, string focus)
        {
            var inside = focus == null ? 0 : phrase.IndexOf(focus, StringComparison.OrdinalIgnoreCase);
            var length = focus == null ? phrase.Length : focus.Length;
            var found = new List<XpsTextBlock>();
            foreach (var line in Lines(blocks).SelectMany(l => Columns(l, columnGapEm)))
            {
                var text = new System.Text.StringBuilder();
                var starts = new int[line.Count];
                for (var i = 0; i < line.Count; i++)
                {
                    if (i > 0 && NeedsSpace(line[i - 1], line[i]))
                        text.Append(' ');
                    starts[i] = text.Length;
                    text.Append(line[i].Text);
                }
                var lineText = text.ToString();

                for (var start = 0; start <= lineText.Length - phrase.Length;)
                {
                    var index = lineText.IndexOf(phrase, start, StringComparison.OrdinalIgnoreCase);
                    if (index < 0)
                        break;
                    start = index + phrase.Length;
                    var from = index + inside;     // выделяется focus (если он задан), а не вся найденная фраза
                    var end = from + length;
                    var first = BlockAt(starts, from);
                    if (from >= starts[first] + line[first].Text.Length)
                        first++; // совпадение начинается с добавленного пробела между кусками
                    var last = BlockAt(starts, end - 1);
                    if (end - 1 >= starts[last] + line[last].Text.Length)
                        last--; // и заканчивается им
                    if (first >= line.Count || last < first)
                        continue;
                    var x0 = line[first].X + OffsetIn(line[first], Math.Max(0, from - starts[first]));
                    var x1 = line[last].X + OffsetIn(line[last], Math.Min(line[last].Text.Length, end - starts[last]));
                    found.Add(new XpsTextBlock { Text = lineText.Substring(from, length), X = x0, Y = line[first].Y, Width = x1 - x0, FontSize = line[first].FontSize, Page = line[first].Page });
                }
            }
            return found;
        }

        private static IEnumerable<List<XpsTextBlock>> Columns(List<XpsTextBlock> line, double columnGapEm)
        {
            if (columnGapEm <= 0 || line.Count < 2)
            {
                yield return line;
                yield break;
            }
            var column = new List<XpsTextBlock> { line[0] };
            for (var i = 1; i < line.Count; i++)
            {
                var gap = line[i].X - (line[i - 1].X + line[i - 1].Width);
                if (gap > Math.Max(line[i - 1].FontSize, line[i].FontSize) * columnGapEm)
                {
                    yield return column;
                    column = new List<XpsTextBlock>();
                }
                column.Add(line[i]);
            }
            yield return column;
        }

        private static int BlockAt(int[] starts, int position)
        {
            var i = Array.BinarySearch(starts, position);
            return i >= 0 ? i : ~i - 1;
        }

        /// <summary>Блоки в строки по базовой линии с допуском в полразмера шрифта; внутри строки по X.</summary>
        private static List<List<XpsTextBlock>> Lines(IEnumerable<XpsTextBlock> blocks)
        {
            var lines = new List<List<XpsTextBlock>>();
            foreach (var block in blocks.OrderBy(b => b.Page).ThenBy(b => b.Y + b.FontSize).ThenBy(b => b.X))
            {
                var head = lines.Count > 0 ? lines[lines.Count - 1][0] : null;
                var tolerance = Math.Max(block.FontSize * 0.5, 1);
                if (head == null || head.Page != block.Page || Math.Abs(head.Y + head.FontSize - (block.Y + block.FontSize)) > tolerance)
                    lines.Add(new List<XpsTextBlock>());
                lines[lines.Count - 1].Add(block);
            }
            return lines.Select(l => l.OrderBy(b => b.X).ToList()).ToList();
        }

        // ---- преобразования и ширины ----

        private static string RenderTransformOf(XElement element)
        {
            var attribute = element.Attribute("RenderTransform")?.Value;
            if (!string.IsNullOrEmpty(attribute))
                return attribute;
            return element.Elements().FirstOrDefault(c => c.Name.LocalName == element.Name.LocalName + ".RenderTransform")
                ?.Elements().FirstOrDefault(m => m.Name.LocalName == "MatrixTransform")?.Attribute("Matrix")?.Value;
        }

        /// <summary>Матрица «a,b,c,d,e,f»: x' = a·x + c·y + e, y' = b·x + d·y + f.</summary>
        private static double[] ParseMatrix(string text)
        {
            var parts = text.Split(',');
            return parts.Length == 6 ? parts.Select(Number).ToArray() : new double[] { 1, 0, 0, 1, 0, 0 };
        }

        private static Tuple<double, double> Apply(List<double[]> chain, double x, double y)
        {
            foreach (var m in chain)
            {
                var nx = m[0] * x + m[2] * y + m[4];
                var ny = m[1] * x + m[3] * y + m[5];
                x = nx;
                y = ny;
            }
            return Tuple.Create(x, y);
        }

        private static double ScaleX(List<double[]> chain)
        {
            var one = Apply(chain, 1, 0);
            var zero = Apply(chain, 0, 0);
            var dx = one.Item1 - zero.Item1;
            var dy = one.Item2 - zero.Item2;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>
        /// Ширины символов из Indices: «[(символов:глифов)]глиф,ширина[,u,v]» через «;», ширина в сотых долях размера шрифта.
        /// Кластер «(n:m)»: n символов на m глифов, суммарная ширина делится поровну между символами.
        /// Где Indices нет или ширина в записи не задана, берётся обычная ширина символа из вшитого шрифта; если шрифта нет, полразмера шрифта.
        /// <paramref name="exact"/>: все ширины настоящие (из Indices или из шрифта), и по зазору между блоками можно судить о пробеле.
        /// </summary>
        private static double[] ParseAdvances(string indices, string text, double fontSize, double scaleX, XpsFontWidths font, out bool exact)
        {
            var count = text.Length;
            var advances = new double[count];
            var allKnown = true;

            // ширина count символов с позиции from: из шрифта, иначе оценка
            double Natural(int from, int n)
            {
                double sum = 0;
                for (var k = from; k < from + n && k < count; k++)
                {
                    if (char.IsLowSurrogate(text[k]) && k > 0 && char.IsHighSurrogate(text[k - 1]))
                        continue; // ширина пары уже учтена у старшей половины
                    var code = char.IsHighSurrogate(text[k]) && k + 1 < count && char.IsLowSurrogate(text[k + 1]) ? char.ConvertToUtf32(text[k], text[k + 1]) : text[k];
                    var em = font?.Advance(code);
                    if (em == null)
                        allKnown = false;
                    sum += (em ?? 0.5) * fontSize * scaleX;
                }
                return sum;
            }

            if (string.IsNullOrEmpty(indices))
            {
                for (var k = 0; k < count; k++)
                    advances[k] = Natural(k, 1);
                exact = allKnown;
                return advances;
            }

            var entries = indices.Split(';');
            int e = 0, i = 0;
            while (i < count)
            {
                if (e >= entries.Length)
                {
                    advances[i] = Natural(i, 1);
                    i++;
                    continue;
                }
                var cluster = Cluster(entries[e]);
                var n = Math.Min(cluster.Item1, count - i);
                double sum = 0;
                for (var g = 0; g < cluster.Item2 && e + g < entries.Length; g++)
                {
                    var advance = EntryAdvance(entries[e + g], fontSize, scaleX);
                    sum += advance ?? Natural(i, n) / cluster.Item2;
                }
                e += cluster.Item2;
                for (var k = 0; k < n; k++)
                    advances[i + k] = sum / n;
                i += n;
            }
            exact = allKnown;
            return advances;
        }

        private static Tuple<int, int> Cluster(string entry)
        {
            var m = Regex.Match(entry, "^\\s*\\((\\d+):(\\d+)\\)");
            if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var codeUnits) && int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var glyphs) && codeUnits > 0 && glyphs > 0)
                return Tuple.Create(codeUnits, glyphs);
            return Tuple.Create(1, 1);
        }

        private static double? EntryAdvance(string entry, double fontSize, double scaleX)
        {
            var close = entry.IndexOf(')');
            if (entry.TrimStart().StartsWith("(", StringComparison.Ordinal) && close >= 0)
                entry = entry.Substring(close + 1);
            var comma = entry.IndexOf(',');
            if (comma < 0)
                return null;
            var after = entry.Substring(comma + 1);
            var next = after.IndexOf(',');
            var raw = Number(next >= 0 ? after.Substring(0, next) : after);
            return raw > 0 ? raw / 100.0 * fontSize * scaleX : (double?)null;
        }

        private static double Number(string text) => XpsGeometry.Number(text);
    }
}
