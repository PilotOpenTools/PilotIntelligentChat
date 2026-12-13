using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using PilotIntelligentChat.Core.Documents;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>Сборка небольших XPS в памяти для проверок разбора страниц, размеров и текста с координатами.</summary>
    internal static class XpsFixture
    {
        public const string Ns = "http://schemas.microsoft.com/xps/2005/06";

        /// <summary>Глифы строки: каждый символ шириной 50 сотых размера шрифта (при размере 16 это 8 единиц).</summary>
        public static string Glyphs(string text, double x, double baseline, double fontSize = 16, string extra = "") =>
            "<Glyphs OriginX=\"" + x.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\" OriginY=\"" + baseline.ToString(System.Globalization.CultureInfo.InvariantCulture) +
            "\" FontRenderingEmSize=\"" + fontSize.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\" UnicodeString=\"" + System.Security.SecurityElement.Escape(text) +
            "\" Indices=\"" + string.Join(";", Enumerable.Repeat("0,50", text.Length)) + "\" " + extra + "/>";

        public static string Page(double width, double height, params string[] body) =>
            "<FixedPage xmlns=\"" + Ns + "\" Width=\"" + width.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\" Height=\"" + height.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\">" + string.Concat(body) + "</FixedPage>";

        public static byte[] Zip(params (string name, string content)[] entries)
        {
            var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
                foreach (var (name, content) in entries)
                    using (var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)))
                        writer.Write(content);
            return stream.ToArray();
        }

        /// <summary>Настоящая структура: _rels/.rels → fdseq → fdoc → страницы; порядок страниц задаёт fdoc, а не имена файлов.</summary>
        public static byte[] Package(IList<(string file, string xml)> pages, IList<string> order = null)
        {
            var entries = new List<(string, string)>
            {
                ("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"R1\" Type=\"http://schemas.microsoft.com/xps/2005/06/fixedrepresentation\" Target=\"/FixedDocumentSequence.fdseq\"/></Relationships>"),
                ("FixedDocumentSequence.fdseq", "<FixedDocumentSequence xmlns=\"" + Ns + "\"><DocumentReference Source=\"/Documents/1/FixedDocument.fdoc\"/></FixedDocumentSequence>"),
                ("Documents/1/FixedDocument.fdoc", "<FixedDocument xmlns=\"" + Ns + "\">" + string.Concat((order ?? pages.Select(p => p.file).ToList()).Select(f => "<PageContent Source=\"Pages/" + f + "\"/>")) + "</FixedDocument>"),
            };
            entries.AddRange(pages.Select(p => ("Documents/1/Pages/" + p.file, p.xml)));
            return Zip(entries.ToArray());
        }
    }

    public sealed class XpsTests
    {
        [Fact]
        public void Pages_follow_the_document_order_not_file_names()
        {
            var xps = XpsFixture.Package(
                new List<(string, string)>
                {
                    ("1.fpage", XpsFixture.Page(100, 200, XpsFixture.Glyphs("первая по имени", 10, 30))),
                    ("2.fpage", XpsFixture.Page(100, 200, XpsFixture.Glyphs("вторая по имени", 10, 30))),
                },
                new[] { "2.fpage", "1.fpage" });

            var blocks = XpsText.Blocks(xps);

            Assert.Equal(new[] { "вторая по имени", "первая по имени" }, blocks.OrderBy(b => b.Page).Select(b => b.Text).ToArray());
            Assert.Equal(new[] { 1, 2 }, blocks.OrderBy(b => b.Page).Select(b => b.Page).ToArray());
        }

        [Fact]
        public void Package_without_a_sequence_is_read_by_numbers_in_file_names()
        {
            var xps = XpsFixture.Zip(
                ("Documents/1/Pages/10.fpage", XpsFixture.Page(100, 200, XpsFixture.Glyphs("десятая", 10, 30))),
                ("Documents/1/Pages/2.fpage", XpsFixture.Page(100, 200, XpsFixture.Glyphs("вторая", 10, 30))));

            var texts = XpsText.Blocks(xps).Select(b => b.Text).ToArray();

            Assert.Equal(new[] { "вторая", "десятая" }, texts);
        }

        [Fact]
        public void Interleaved_pieces_are_joined_in_piece_order()
        {
            var page = XpsFixture.Page(100, 200, XpsFixture.Glyphs("по кускам", 10, 30));
            var xps = XpsFixture.Zip(
                ("Documents/1/Pages/1.fpage/[1].piece", page.Substring(page.Length / 2)),
                ("Documents/1/Pages/1.fpage/[0].piece", page.Substring(0, page.Length / 2)));

            Assert.Equal("по кускам", Assert.Single(XpsText.Blocks(xps)).Text);
        }

        [Fact]
        public void A_file_that_is_not_xps_is_rejected_with_a_clear_error()
        {
            Assert.Throws<InvalidDataException>(() => XpsPackage.Pages(new byte[] { 1, 2, 3, 4 }));
            Assert.Throws<InvalidDataException>(() => XpsPackage.Pages(XpsFixture.Zip(("readme.txt", "нет страниц"))));
            Assert.Throws<InvalidDataException>(() => XpsPackage.Pages(XpsFixture.Zip(("Documents/1/Pages/1.fpage", "<FixedPage"))));
        }

        [Fact]
        public void A_page_that_unpacks_beyond_the_budget_is_refused()
        {
            var huge = XpsFixture.Page(100, 200, "<!--" + new string('x', 70 << 20) + "-->");
            var xps = XpsFixture.Zip(("Documents/1/Pages/1.fpage", huge));

            var ex = Assert.Throws<InvalidDataException>(() => XpsPackage.Pages(xps));

            Assert.Contains("допустимый размер", ex.Message);
        }

        [Fact]
        public void Geometry_reads_page_sizes_in_order()
        {
            var xps = XpsFixture.Package(new List<(string, string)>
            {
                ("1.fpage", XpsFixture.Page(793.7, 1122.5)),
                ("2.fpage", XpsFixture.Page(1122.5, 793.7)),
            });

            var sizes = XpsGeometry.Pages(xps);

            Assert.Equal(2, sizes.Count);
            Assert.Equal(1, sizes[0].Number);
            Assert.Equal(793.7, sizes[0].Width);
            Assert.Equal(1122.5, sizes[0].Height);
            Assert.Equal(1122.5, sizes[1].Width);
        }

        [Fact]
        public void Geometry_refuses_a_page_without_size()
        {
            var xps = XpsFixture.Zip(("Documents/1/Pages/1.fpage", "<FixedPage xmlns=\"" + XpsFixture.Ns + "\"/>"));

            Assert.Throws<InvalidDataException>(() => XpsGeometry.Pages(xps));
        }

        // ---- текст ----

        [Fact]
        public void A_block_starts_at_the_top_of_the_text_and_is_as_wide_as_its_advances()
        {
            var xps = XpsFixture.Package(new List<(string, string)> { ("1.fpage", XpsFixture.Page(300, 300, XpsFixture.Glyphs("Привет", 40, 100, 16))) });

            var block = Assert.Single(XpsText.Blocks(xps));

            Assert.Equal(40, block.X, 6);
            Assert.Equal(84, block.Y, 6);        // базовая линия 100 минус размер шрифта 16
            Assert.Equal(6 * 8, block.Width, 6); // шесть символов по 8
            Assert.Equal(16, block.FontSize, 6);
        }

        [Fact]
        public void Render_transforms_of_parents_move_and_scale_the_block()
        {
            var inner = XpsFixture.Glyphs("AB", 10, 20, 10);
            var xps = XpsFixture.Package(new List<(string, string)>
            {
                ("1.fpage", XpsFixture.Page(300, 300, "<Canvas RenderTransform=\"2,0,0,2,5,7\">" + inner + "</Canvas>")),
            });

            var block = Assert.Single(XpsText.Blocks(xps));

            Assert.Equal(25, block.X, 6);         // 2*10+5
            Assert.Equal(47 - 20, block.Y, 6);    // базовая линия 2*20+7=47, шрифт стал 20
            Assert.Equal(20, block.FontSize, 6);
            Assert.Equal(2 * 10, block.Width, 6); // два символа по 5 единиц, удвоенных
        }

        [Fact]
        public void The_escape_prefix_is_not_part_of_the_text()
        {
            var xps = XpsFixture.Package(new List<(string, string)>
            {
                ("1.fpage", XpsFixture.Page(300, 300, "<Glyphs OriginX=\"1\" OriginY=\"20\" FontRenderingEmSize=\"10\" UnicodeString=\"{}{abc}\"/>")),
            });

            Assert.Equal("{abc}", Assert.Single(XpsText.Blocks(xps)).Text);
        }

        [Fact]
        public void Find_inside_a_block_returns_the_exact_span_ignoring_case()
        {
            var xps = XpsFixture.Package(new List<(string, string)> { ("1.fpage", XpsFixture.Page(300, 300, XpsFixture.Glyphs("Срок оплаты 30 дней", 10, 50, 16))) });
            var blocks = XpsText.Blocks(xps);

            var hit = Assert.Single(XpsText.Find(blocks, "ОПЛАТЫ"));

            Assert.Equal("оплаты", hit.Text);
            Assert.Equal(10 + 5 * 8, hit.X, 6);
            Assert.Equal(6 * 8, hit.Width, 6);
            Assert.Equal(1, hit.Page);
        }

        [Fact]
        public void Find_returns_every_occurrence_in_reading_order_of_the_blocks()
        {
            var xps = XpsFixture.Package(new List<(string, string)>
            {
                ("1.fpage", XpsFixture.Page(300, 300, XpsFixture.Glyphs("да да", 10, 50), XpsFixture.Glyphs("и ещё да", 10, 80))),
                ("2.fpage", XpsFixture.Page(300, 300, XpsFixture.Glyphs("да", 10, 50))),
            });

            var hits = XpsText.Find(XpsText.Blocks(xps), "да");

            Assert.Equal(4, hits.Count);
            Assert.Equal(new[] { 1, 1, 1, 2 }, hits.Select(h => h.Page).ToArray());
        }

        [Fact]
        public void Find_joins_neighbouring_blocks_of_one_line_when_the_phrase_is_split()
        {
            var xps = XpsFixture.Package(new List<(string, string)>
            {
                ("1.fpage", XpsFixture.Page(300, 300, XpsFixture.Glyphs("Сумма дого", 10, 50, 16), XpsFixture.Glyphs("вора 5 млн", 90, 50, 16))),
            });

            var hit = Assert.Single(XpsText.Find(XpsText.Blocks(xps), "договора"));

            Assert.Equal("договора", hit.Text);
            Assert.Equal(10 + 6 * 8, hit.X, 6);          // «дого» начинается с седьмого символа
            Assert.Equal(90 + 4 * 8 - (10 + 6 * 8), hit.Width, 6);
        }

        [Fact]
        public void Find_matches_a_phrase_across_a_gap_between_blocks_the_way_the_page_text_reads()
        {
            var xps = XpsFixture.Package(new List<(string, string)>
            {
                ("1.fpage", XpsFixture.Page(300, 300, XpsFixture.Glyphs("Иванов", 10, 50, 16), XpsFixture.Glyphs("директор", 62, 50, 16))),
            });

            var hit = Assert.Single(XpsText.Find(XpsText.Blocks(xps), "Иванов директор"));

            Assert.Equal(10, hit.X, 6);
            Assert.Equal(62 + 8 * 8 - 10, hit.Width, 6);
            Assert.Equal("Иванов директор", hit.Text);
        }

        [Fact]
        public void FindWithin_marks_only_the_word_and_finds_the_right_one_of_several()
        {
            var xps = XpsFixture.Package(new List<(string, string)>
            {
                ("1.fpage", XpsFixture.Page(400, 300,
                    XpsFixture.Glyphs("спаленная", 10, 50, 16), XpsFixture.Glyphs("пажаром", 90, 50, 16),
                    XpsFixture.Glyphs("и снова пажаром", 10, 100, 16))),
            });
            var blocks = XpsText.Blocks(xps);

            Assert.Equal(2, XpsText.Find(blocks, "пажаром").Count);
            var hit = Assert.Single(XpsText.FindWithin(blocks, "спаленная пажаром", "пажаром", 0));

            Assert.Equal("пажаром", hit.Text);
            Assert.Equal(90, hit.X, 6);          // начало второго куска строки, а не всей фразы
            Assert.Equal(7 * 8, hit.Width, 6);
            Assert.Equal(blocks.First(b => b.Text == "пажаром").Y, hit.Y, 6); // первая строка, не вторая
        }

        [Fact]
        public void FindWithin_inside_one_block_starts_at_the_word_not_at_the_context()
        {
            var xps = XpsFixture.Package(new List<(string, string)>
            {
                ("1.fpage", XpsFixture.Page(400, 300, XpsFixture.Glyphs("руские штыки", 10, 50, 16))),
            });

            var hit = Assert.Single(XpsText.FindWithin(XpsText.Blocks(xps), "руские штыки", "руские", 0));

            Assert.Equal("руские", hit.Text);
            Assert.Equal(10, hit.X, 6);
            Assert.Equal(6 * 8, hit.Width, 6);

            var second = Assert.Single(XpsText.FindWithin(XpsText.Blocks(xps), "руские штыки", "штыки", 0));
            Assert.Equal(10 + 7 * 8, second.X, 6);
            Assert.Equal(5 * 8, second.Width, 6);
        }

        [Fact]
        public void FindWithin_needs_the_word_to_be_part_of_the_context()
        {
            var xps = XpsFixture.Package(new List<(string, string)> { ("1.fpage", XpsFixture.Page(400, 300, XpsFixture.Glyphs("руские штыки", 10, 50, 16))) });

            Assert.Throws<ArgumentException>(() => XpsText.FindWithin(XpsText.Blocks(xps), "руские штыки", "пушки", 0));
        }

        [Fact]
        public void Find_counts_a_phrase_both_inside_a_block_and_across_blocks()
        {
            var xps = XpsFixture.Package(new List<(string, string)>
            {
                ("1.fpage", XpsFixture.Page(400, 300,
                    XpsFixture.Glyphs("Шифр ГП-01-АР.02", 10, 50, 16),
                    XpsFixture.Glyphs("ГП-01", 10, 100, 16), XpsFixture.Glyphs("-", 50, 100, 16), XpsFixture.Glyphs("АР.02", 58, 100, 16))),
            });

            var hits = XpsText.Find(XpsText.Blocks(xps), "ГП-01-АР.02");

            Assert.Equal(2, hits.Count);
            Assert.Equal(10 + 5 * 8, hits[0].X, 6);
            Assert.Equal(10, hits[1].X, 6);
            Assert.Equal(11 * 8, hits[1].Width, 6);
        }

        [Fact]
        public void Find_does_not_glue_text_from_different_lines()
        {
            var xps = XpsFixture.Package(new List<(string, string)>
            {
                ("1.fpage", XpsFixture.Page(300, 300, XpsFixture.Glyphs("Сумма дого", 10, 50), XpsFixture.Glyphs("вора", 10, 120))),
            });

            Assert.Empty(XpsText.Find(XpsText.Blocks(xps), "договора"));
        }

        [Fact]
        public void Find_requires_a_phrase()
        {
            Assert.Throws<ArgumentException>(() => XpsText.Find(new List<XpsTextBlock>(), ""));
        }

        [Fact]
        public void Wide_clusters_split_their_width_between_characters()
        {
            // «fi» одним глифом шириной 100 сотых: по 0,5 размера на каждый символ
            var xps = XpsFixture.Package(new List<(string, string)>
            {
                ("1.fpage", XpsFixture.Page(300, 300, "<Glyphs OriginX=\"0\" OriginY=\"20\" FontRenderingEmSize=\"10\" UnicodeString=\"fi!\" Indices=\"(2:1)5,100;6,50\"/>")),
            });

            var block = Assert.Single(XpsText.Blocks(xps));

            Assert.Equal(new[] { 5.0, 5.0, 5.0 }, block.Advances);
        }
    }

    public sealed class XpsDocumentTextTests
    {
        [Fact]
        public void Document_text_follows_the_page_order_of_the_package()
        {
            var xps = XpsFixture.Package(
                new List<(string, string)>
                {
                    ("1.fpage", XpsFixture.Page(100, 200, XpsFixture.Glyphs("по имени первая", 10, 30))),
                    ("2.fpage", XpsFixture.Page(100, 200, XpsFixture.Glyphs("по имени вторая", 10, 30))),
                },
                new[] { "2.fpage", "1.fpage" });

            var content = DocumentReader.Read("a.xps", xps);

            Assert.Equal(new[] { "по имени вторая", "по имени первая" }, content.Pages.ToArray());
            Assert.Null(content.Note);
        }

        [Fact]
        public void Document_text_reads_pages_stored_as_pieces()
        {
            var page = XpsFixture.Page(100, 200, XpsFixture.Glyphs("слово", 10, 30));
            var half = page.Length / 2;
            var xps = XpsFixture.Zip(
                ("Documents/1/Pages/1.fpage/[0].piece", page.Substring(0, half)),
                ("Documents/1/Pages/1.fpage/[1].piece", page.Substring(half)));

            var content = DocumentReader.Read("a.xps", xps);

            Assert.Equal(new[] { "слово" }, content.Pages.ToArray());
        }

        [Fact]
        public void Document_text_does_not_put_spaces_around_a_hyphen_split_into_its_own_run()
        {
            // Приложение режет «XPS-МАРКЕР-2» на пять кусков, они идут встык: пробелов в тексте быть не должно.
            var xps = XpsFixture.Package(new List<(string, string)>
            {
                ("1.fpage", XpsFixture.Page(300, 100,
                    XpsFixture.Glyphs("XPS", 10, 30), XpsFixture.Glyphs("-", 34, 30), XpsFixture.Glyphs("МАРКЕР", 42, 30),
                    XpsFixture.Glyphs("-", 90, 30), XpsFixture.Glyphs("2", 98, 30))),
            });

            var content = DocumentReader.Read("a.xps", xps);

            Assert.Equal("XPS-МАРКЕР-2", content.Pages[0]);
        }

        [Fact]
        public void Document_text_keeps_a_space_where_runs_have_a_gap_and_for_runs_of_unknown_width()
        {
            var noIndices = "<Glyphs OriginX=\"10\" OriginY=\"60\" FontRenderingEmSize=\"16\" UnicodeString=\"раз\"/>" +
                            "<Glyphs OriginX=\"40\" OriginY=\"60\" FontRenderingEmSize=\"16\" UnicodeString=\"два\"/>";
            var xps = XpsFixture.Package(new List<(string, string)>
            {
                ("1.fpage", XpsFixture.Page(300, 100, XpsFixture.Glyphs("Иванов", 10, 30), XpsFixture.Glyphs("директор", 62, 30), noIndices)),
            });

            var content = DocumentReader.Read("a.xps", xps);

            Assert.Equal("Иванов директор\nраз два", content.Pages[0]);
        }

        [Fact]
        public void Pages_without_a_text_layer_say_so_instead_of_claiming_there_are_no_pages()
        {
            var xps = XpsFixture.Package(new List<(string, string)> { ("1.fpage", XpsFixture.Page(100, 200, "<Path Data=\"M 0,0 L 10,10\"/>")) });

            var content = DocumentReader.Read("чертёж.xps", xps);

            Assert.Single(content.Pages);
            Assert.Equal("", content.Pages[0]);
            Assert.Contains("нет текстового слоя", content.Note);
            Assert.Contains("get_page_image", content.Note);
        }
    }
}
