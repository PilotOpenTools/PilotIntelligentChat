using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PilotIntelligentChat.Core.Documents;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace PilotIntelligentChat.Pdf
{
    /// <summary>
    /// Размеры страниц и положение слов PDF в тех же единицах, что у XPS: 1/96 дюйма, Y сверху вниз. Так замечания на PDF строятся тем же кодом, что на XPS:
    /// клиент Pilot хранит фигуры в пунктах PDF (DIP × 72/96) с осью Y вверх от низа страницы, а картинка страницы (get_page_image) считает пиксели от левого верха.
    /// Размер страницы берётся по CropBox (его же показывает Windows.Data.Pdf и клиент), PdfPig уже сдвигает координаты букв к его левому нижнему углу.
    /// </summary>
    public static class PdfGeometry
    {
        private const double DipPerPoint = 96.0 / 72.0;

        private static ParsingOptions Options => new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true };

        /// <summary>Страницы по порядку, номера с 1. Бросает <see cref="InvalidDataException"/>, если это не PDF, он защищён паролем или в нём нет страниц.</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static List<XpsPageSize> Pages(byte[] pdf)
        {
            var sizes = new List<XpsPageSize>();
            Open(pdf, document =>
            {
                for (var number = 1; number <= document.NumberOfPages; number++)
                {
                    var page = document.GetPage(number);
                    var bounds = page.CropBox.Bounds;
                    sizes.Add(new XpsPageSize { Number = number, Width = bounds.Width * DipPerPoint, Height = bounds.Height * DipPerPoint, Rotated = page.Rotation.Value != 0 });
                }
            });
            if (sizes.Count == 0)
                throw new InvalidDataException("В PDF нет страниц.");
            return sizes;
        }

        /// <summary>
        /// Слова страниц с положением и шириной каждой буквы: по ним <see cref="XpsText.Find(IList{XpsTextBlock},string,double)"/> находит фразу и границы выделения.
        /// Y блока — верх букв (базовая линия минус кегль), как у XPS. Слова на повёрнутых страницах (/Rotate) и повёрнутый текст не попадают: как клиент кладёт замечания на такие страницы, не проверено.
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static List<XpsTextBlock> Blocks(byte[] pdf)
        {
            var blocks = new List<XpsTextBlock>();
            Open(pdf, document =>
            {
                for (var number = 1; number <= document.NumberOfPages; number++)
                {
                    var page = document.GetPage(number);
                    if (page.Rotation.Value != 0)
                        continue;
                    var height = page.CropBox.Bounds.Height;
                    foreach (var word in page.GetWords())
                    {
                        var block = ToBlock(word, number, height);
                        if (block != null)
                            blocks.Add(block);
                    }
                }
            });
            return blocks;
        }

        private static XpsTextBlock ToBlock(Word word, int page, double pageHeightPoints)
        {
            if (string.IsNullOrWhiteSpace(word.Text) || word.Letters.Count == 0 || word.TextOrientation != TextOrientation.Horizontal)
                return null;

            var letters = word.Letters;
            var size = letters.Average(l => l.PointSize);
            if (size <= 0)
                size = Math.Max(word.BoundingBox.Height, 1);
            var baseline = letters.Average(l => l.StartBaseLine.Y);
            var left = letters[0].StartBaseLine.X;

            // Ширина буквы — шаг до следующей (advance); буква из нескольких знаков (лигатура) делит её поровну между знаками.
            var advances = new List<double>();
            foreach (var letter in letters)
            {
                var length = Math.Max(1, (letter.Value ?? "").Length);
                var width = Math.Max(0, letter.EndBaseLine.X - letter.StartBaseLine.X);
                for (var k = 0; k < length; k++)
                    advances.Add(width / length * DipPerPoint);
            }
            var text = string.Concat(letters.Select(l => l.Value));
            if (advances.Count != text.Length)
            {
                var each = Math.Max(0, (letters[letters.Count - 1].EndBaseLine.X - left) / Math.Max(text.Length, 1)) * DipPerPoint;
                advances = Enumerable.Repeat(each, text.Length).ToList();
            }

            return new XpsTextBlock
            {
                Text = text,
                X = left * DipPerPoint,
                Y = (pageHeightPoints - baseline - size) * DipPerPoint,
                Width = advances.Sum(),
                FontSize = size * DipPerPoint,
                Page = page,
                Advances = advances.ToArray(),
                ExactAdvances = false, // doc_text ставит между словами пробел всегда: ищем в том же тексте
            };
        }

        private static void Open(byte[] pdf, Action<PdfDocument> body)
        {
            try
            {
                using (var document = PdfDocument.Open(pdf, Options))
                    body(document);
            }
            catch (UglyToad.PdfPig.Exceptions.PdfDocumentEncryptedException)
            {
                throw new InvalidDataException("PDF защищён паролем: страницы не разобрать.");
            }
            catch (Exception ex) when (ex is InvalidDataException == false && ex is OutOfMemoryException == false && ex is OperationCanceledException == false
                                       && ex is TypeLoadException == false && ex is FileNotFoundException == false && ex is FileLoadException == false
                                       && ex is BadImageFormatException == false && ex is MissingMethodException == false && ex is TypeInitializationException == false)
            {
                throw new InvalidDataException("PDF повреждён или устроен нестандартно: " + ex.Message);
            }
        }
    }
}
