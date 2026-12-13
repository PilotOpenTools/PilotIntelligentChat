using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PilotIntelligentChat.Core.Documents;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace PilotIntelligentChat.Pdf
{
    /// <summary>
    /// Текстовый слой PDF по страницам. Слова собираются в строки по базовой линии, строки идут сверху вниз, слова в строке слева направо;
    /// большой зазор между словами (колонки таблицы) передаётся табуляцией, пустая строка между абзацами сохраняется.
    /// У скана текстового слоя нет: тогда выдаётся пустая страница и подсказка про get_page_image.
    /// </summary>
    public static class PdfTextReader
    {
        public const string Kind = "pdf";

        /// <summary>Зазор между словами строки (в кеглях), с которого doc_text ставит табуляцию (колонки таблицы или стиха); по нему же разделяет колонки поиск фразы.</summary>
        public const double ColumnGapEm = 2.5;

        /// <summary>Подключает чтение PDF к <see cref="DocumentReader"/>.</summary>
        public static void Install() => DocumentReader.PdfReader = Read;

        /// <summary>NoInlining: хозяин ловит сбой загрузки библиотеки вокруг вызова, а типы PdfPig должны подгружаться уже внутри метода.</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static DocumentContent Read(byte[] bytes)
        {
            var content = new DocumentContent { Kind = Kind };
            try
            {
                var options = new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true };
                using (var document = PdfDocument.Open(bytes, options))
                    foreach (var page in document.GetPages())
                        content.Pages.Add(PageText(page));
            }
            catch (UglyToad.PdfPig.Exceptions.PdfDocumentEncryptedException)
            {
                throw new InvalidDataException("PDF защищён паролем: текст не прочитать. Страницу можно посмотреть через get_page_image, если клиент её откроет.");
            }
            catch (Exception ex) when (ex is InvalidDataException == false && ex is OutOfMemoryException == false && ex is OperationCanceledException == false)
            {
                throw new InvalidDataException("PDF повреждён или устроен нестандартно: " + ex.Message);
            }

            if (content.Pages.Count == 0)
                throw new InvalidDataException("В PDF нет страниц.");
            if (content.Pages.All(p => p.Length == 0))
                content.Note = "У PDF нет текстового слоя (скан или чертёж): текст не извлечь. Страницу можно посмотреть через get_page_image.";
            return content;
        }

        private sealed class Fragment
        {
            public string Text;
            public double Left;
            public double Right;
            public double Baseline;
            public double Size;
        }

        private static string PageText(Page page)
        {
            var fragments = new List<Fragment>();
            foreach (var word in page.GetWords())
            {
                if (string.IsNullOrWhiteSpace(word.Text) || word.Letters.Count == 0)
                    continue;
                var size = word.Letters.Average(l => l.PointSize);
                fragments.Add(new Fragment
                {
                    Text = word.Text,
                    Left = word.BoundingBox.Left,
                    Right = word.BoundingBox.Right,
                    Baseline = word.Letters.Average(l => l.StartBaseLine.Y),
                    Size = size > 0 ? size : Math.Max(word.BoundingBox.Height, 1),
                });
            }
            if (fragments.Count == 0)
                return "";

            var lines = new List<List<Fragment>>();
            foreach (var fragment in fragments.OrderByDescending(f => f.Baseline).ThenBy(f => f.Left))
            {
                var line = lines.Count > 0 ? lines[lines.Count - 1] : null;
                if (line == null || Math.Abs(line[0].Baseline - fragment.Baseline) > Math.Max(fragment.Size, line[0].Size) * 0.5)
                    lines.Add(line = new List<Fragment>());
                line.Add(fragment);
            }

            var text = new StringBuilder();
            double? previousBaseline = null;
            double previousSize = 0;
            foreach (var line in lines)
            {
                var ordered = line.OrderBy(f => f.Left).ToList();
                var baseline = line[0].Baseline;
                var size = line.Max(f => f.Size);
                if (previousBaseline.HasValue)
                {
                    text.Append('\n');
                    if (previousBaseline.Value - baseline > Math.Max(size, previousSize) * 1.9)
                        text.Append('\n'); // заметно больше межстрочного интервала: новый абзац
                }
                for (var i = 0; i < ordered.Count; i++)
                {
                    if (i > 0)
                        text.Append(ordered[i].Left - ordered[i - 1].Right > size * ColumnGapEm ? '\t' : ' ');
                    text.Append(ordered[i].Text);
                }
                previousBaseline = baseline;
                previousSize = size;
            }
            return text.ToString();
        }
    }
}
