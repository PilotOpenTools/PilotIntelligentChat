using System;
using System.IO;
using System.Linq;
using Ascon.Pilot.DataClasses.Markups;
using PilotIntelligentChat.Core.Documents;
using PilotIntelligentChat.Core.Pilot;
using PilotIntelligentChat.Markup;
using PilotIntelligentChat.Pdf;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>
    /// Замечания на PDF: размеры страниц и положение слов в тех же единицах, что у XPS (1/96 дюйма, Y сверху вниз), и итоговые фигуры в пунктах PDF.
    /// Файл remarks-layout.pdf (reportlab, DejaVu вшит): стр. 1 A4 с заголовком, двумя колонками на одной базовой линии и строкой с тем же словом;
    /// стр. 2 с CropBox (50,50)-(550,800); стр. 3 с /Rotate 90.
    /// </summary>
    public sealed class PdfRemarksTests
    {
        private const double Dip = 96.0 / 72.0;

        private static byte[] Fixture(string name)
        {
            using (var stream = typeof(PdfRemarksTests).Assembly.GetManifestResourceStream("Fixtures." + name))
            {
                Assert.NotNull(stream);
                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    return memory.ToArray();
                }
            }
        }

        private static readonly byte[] Layout = Fixture("remarks-layout.pdf");

        [Fact]
        public void Page_sizes_are_in_dip_and_follow_the_crop_box()
        {
            var pages = PdfGeometry.Pages(Layout);

            Assert.Equal(3, pages.Count);
            Assert.Equal(595.2756 * Dip, pages[0].Width, 2);
            Assert.Equal(841.8898 * Dip, pages[0].Height, 2);
            Assert.Equal(500 * Dip, pages[1].Width, 2);
            Assert.Equal(750 * Dip, pages[1].Height, 2);
            Assert.False(pages[0].Rotated);
            Assert.False(pages[1].Rotated);
            Assert.True(pages[2].Rotated);
        }

        [Fact]
        public void Words_sit_where_they_were_drawn_and_y_is_the_top_of_the_letters_counted_from_the_page_top()
        {
            var title = PdfGeometry.Blocks(Layout).Single(b => b.Page == 1 && b.Text == "Бородино");

            // drawString(100, 760) шрифтом 20: база на 760 pt от низа, верх букв (база минус кегль) на 841.8898 - 760 - 20 pt от верха страницы
            Assert.Equal(100 * Dip, title.X, 2);
            Assert.Equal((841.8898 - 760 - 20) * Dip, title.Y, 2);
            Assert.Equal(20 * Dip, title.FontSize, 3);
            Assert.True(title.Width > 80 * Dip && title.Width < 110 * Dip, "ширина слова из букв: " + title.Width);
            Assert.Equal(title.Text.Length, title.Advances.Length);
        }

        [Fact]
        public void The_crop_box_origin_is_the_page_origin()
        {
            var word = PdfGeometry.Blocks(Layout).First(b => b.Page == 2 && b.Text == "Страница");

            // drawString(100, 700) при CropBox, начинающемся с (50, 50): на странице это (50, 650) от левого низа, высота страницы 750
            Assert.Equal(50 * Dip, word.X, 2);
            Assert.Equal((750 - 650 - 14) * Dip, word.Y, 2);
        }

        [Fact]
        public void Text_of_a_rotated_page_is_not_offered()
        {
            Assert.DoesNotContain(PdfGeometry.Blocks(Layout), b => b.Page == 3);
        }

        [Fact]
        public void A_phrase_is_found_inside_one_line_and_gets_the_width_of_its_letters()
        {
            var hits = XpsText.Find(PdfGeometry.Blocks(Layout), "ведь не даром", PdfTextReader.ColumnGapEm);

            var hit = Assert.Single(hits);
            Assert.Equal(1, hit.Page);
            var first = PdfGeometry.Blocks(Layout).Single(b => b.Text == "ведь");
            var last = PdfGeometry.Blocks(Layout).Single(b => b.Text == "даром");
            Assert.Equal(first.X, hit.X, 3);
            Assert.Equal(first.Y, hit.Y, 3);
            Assert.Equal(last.X + last.Width - first.X, hit.Width, 2);
        }

        [Fact]
        public void A_word_in_the_second_column_is_found_with_its_own_position()
        {
            var hits = XpsText.Find(PdfGeometry.Blocks(Layout), "пажаром", PdfTextReader.ColumnGapEm);

            Assert.Equal(2, hits.Count); // колонка справа и строка ниже
            Assert.True(hits[0].Y < hits[1].Y, "порядок чтения: сверху вниз");
            Assert.True(hits[0].X > 300 * Dip, "первое вхождение в правой колонке: " + hits[0].X);
            Assert.True(hits[1].X > 72 * Dip + 10 && hits[1].X < 150 * Dip, "второе вхождение внутри строки, не в её начале: " + hits[1].X);
        }

        [Fact]
        public void A_phrase_does_not_glue_two_columns_together()
        {
            // doc_text ставит между колонками табуляцию, так что фраза «дядя, ведь не даром Москва» не существует
            Assert.Empty(XpsText.Find(PdfGeometry.Blocks(Layout), "не даром Москва", PdfTextReader.ColumnGapEm));
            Assert.NotEmpty(XpsText.Find(PdfGeometry.Blocks(Layout), "не даром Москва", 0));
        }

        [Fact]
        public void A_scan_has_no_text_blocks_but_has_pages()
        {
            var scan = Fixture("scan-2p.pdf");

            Assert.Empty(PdfGeometry.Blocks(scan));
            Assert.Equal(2, PdfGeometry.Pages(scan).Count);
        }

        [Fact]
        public void Not_a_pdf_gives_a_clear_error()
        {
            Assert.Throws<InvalidDataException>(() => PdfGeometry.Pages(System.Text.Encoding.ASCII.GetBytes("это не PDF")));
            Assert.Throws<InvalidDataException>(() => PdfGeometry.Blocks(System.Text.Encoding.ASCII.GetBytes("это не PDF")));
        }

        [Fact]
        public void A_found_phrase_becomes_a_highlight_in_pdf_points_with_the_y_axis_up()
        {
            var pages = PdfGeometry.Pages(Layout);
            var hit = XpsText.Find(PdfGeometry.Blocks(Layout), "Бородино", PdfTextReader.ColumnGapEm).Single();

            var markup = Assert.IsType<TextDecorationMarkup>(
                MarkupBuilder.TextDecoration(1, hit.Page, hit.X, hit.Y, hit.Width, hit.FontSize * 1.2, "highlight", "red", pages[hit.Page - 1].Height));

            // Рамка в пунктах PDF от левого низа: от верха букв (база 760 + кегль 20 = 780) вниз на 1.2 кегля, то есть до 4 pt под базовой линией.
            var topY = markup.QuadPoints.Max(p => p.Y);
            var bottomY = markup.QuadPoints.Min(p => p.Y);
            Assert.Equal(760 + 20, topY, 1);
            Assert.Equal(760 + 20 - 20 * 1.2, bottomY, 1);
            Assert.Equal(100, markup.QuadPoints.Min(p => p.X), 1);
            Assert.Equal(100 + hit.Width / Dip, markup.QuadPoints.Max(p => p.X), 1);
        }

        [Fact]
        public void A_circle_drawn_by_picture_pixels_lands_on_the_same_pdf_point()
        {
            // Картинка get_page_image при масштабе 1.5 px на DIP: пиксель (x, y) от левого верха страницы A4 → пункты PDF от левого низа.
            var pages = PdfGeometry.Pages(Layout);
            const double scale = 1.5;
            var shape = new RemarkShape { Shape = "ellipse", X = 300 * scale * Dip, Y = 400 * scale * Dip, Width = 60 * scale * Dip, Height = 40 * scale * Dip };

            var ellipse = Assert.IsType<EllipseMarkup>(MarkupBuilder.Build(1, shape, scale, pages[0].Height));

            Assert.Equal(300, ellipse.Center.X, 1);                    // 300 pt от левого края
            Assert.Equal(841.8898 - 400, ellipse.Center.Y, 1);        // 400 pt от верха = 441.89 pt от низа
            Assert.Equal(30, ellipse.RadiusX, 1);
            Assert.Equal(20, ellipse.RadiusY, 1);
        }
    }
}
