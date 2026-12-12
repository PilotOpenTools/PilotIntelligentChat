using System.IO;
using System.Linq;
using System.Reflection;
using PilotIntelligentChat.Core.Documents;
using PilotIntelligentChat.Pdf;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>Текст PDF на настоящих файлах: reportlab (шрифт DejaVu вшит), LibreOffice и скан из одних картинок.</summary>
    [Collection("DocumentReader.PdfReader")]
    public sealed class PdfTextTests
    {
        private static byte[] Fixture(string name)
        {
            using (var stream = typeof(PdfTextTests).Assembly.GetManifestResourceStream("Fixtures." + name))
            {
                Assert.NotNull(stream);
                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    return memory.ToArray();
                }
            }
        }

        [Fact]
        public void Reads_cyrillic_text_page_by_page_in_reading_order()
        {
            var content = PdfTextReader.Read(Fixture("cyrillic-3p.pdf"));

            Assert.Equal("pdf", content.Kind);
            Assert.Equal(3, content.Pages.Count);
            Assert.Null(content.Note);
            var lines = content.Pages[0].Split('\n').Where(l => l.Length > 0).ToArray();
            Assert.Equal("Договор поставки № 15", lines[0]);
            Assert.Equal("Заказчик: ООО «Ромашка»", lines[1]);
            Assert.Contains("Сумма договора 5 млн рублей, срок оплаты 30 дней.", lines);
            Assert.Contains("Последняя страница: подписи сторон.", content.Pages[2]);
        }

        [Fact]
        public void Keeps_a_hyphenated_code_in_one_piece()
        {
            var content = PdfTextReader.Read(Fixture("cyrillic-3p.pdf"));

            Assert.Contains("PDF-МАРКЕР-2", content.Pages[0]);
        }

        [Fact]
        public void Table_columns_are_separated_by_tabs()
        {
            var content = PdfTextReader.Read(Fixture("cyrillic-3p.pdf"));

            var rows = content.Pages[1].Split('\n');
            Assert.Equal("Спецификация", rows[0]);
            Assert.Contains("Болт М10\t120\t15,50", rows);
            Assert.Contains("Шайба 10\t240\t1,10", rows);
        }

        [Fact]
        public void Reads_a_pdf_made_by_libreoffice()
        {
            var content = PdfTextReader.Read(Fixture("libreoffice-act.pdf"));

            var page = Assert.Single(content.Pages);
            Assert.Contains("Акт приёмки работ № 7", page);
            Assert.Contains("«Мост через реку Тура»", page);
            Assert.Contains("1 250 000,00 руб.", page);
        }

        [Fact]
        public void A_scan_has_pages_but_no_text_and_says_where_to_look()
        {
            var content = PdfTextReader.Read(Fixture("scan-2p.pdf"));

            Assert.Equal(2, content.Pages.Count);
            Assert.All(content.Pages, p => Assert.Equal("", p));
            Assert.Contains("нет текстового слоя", content.Note);
            Assert.Contains("get_page_image", content.Note);
        }

        [Fact]
        public void Garbage_is_reported_as_a_damaged_file()
        {
            var ex = Assert.Throws<InvalidDataException>(() => PdfTextReader.Read(System.Text.Encoding.ASCII.GetBytes("это не PDF, просто текст")));

            Assert.Contains("PDF", ex.Message);
        }

        [Fact]
        public void Installed_reader_serves_document_text_for_pdf_files()
        {
            var before = DocumentReader.PdfReader;
            try
            {
                PdfTextReader.Install();

                Assert.True(DocumentReader.CanRead("чертёж.PDF"));
                Assert.Contains("pdf", DocumentReader.SupportedList);
                var content = DocumentReader.Read("договор.pdf", Fixture("cyrillic-3p.pdf"));
                Assert.Equal(3, content.Pages.Count);
            }
            finally
            {
                DocumentReader.PdfReader = before;
            }
        }
    }
}
