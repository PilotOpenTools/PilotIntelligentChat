using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NetIntelligentChat.Core.Data;

namespace PilotIntelligentChat.Core.Documents
{
    /// <summary>Текст документа по страницам (лист, слайд, страница XPS) или одной страницей, если разбиения нет.</summary>
    public sealed class DocumentContent
    {
        public string Kind { get; set; }
        public List<string> Pages { get; } = new List<string>();
        public string Note { get; set; }
    }

    /// <summary>
    /// Достаёт текст из файлов документов без внешних программ и библиотек: обычный текст и разметка, docx, pptx, xlsx, xps.
    /// PDF подключается хозяином через <see cref="PdfReader"/>: без него выдаётся ясное сообщение.
    /// </summary>
    public static class DocumentReader
    {
        private static readonly string[] TextExtensions = { "txt", "csv", "tsv", "json", "jsonl", "xml", "md", "log", "yml", "yaml", "ini", "cfg", "bat", "ps1", "sql" };
        private static readonly string[] MarkupExtensions = { "html", "htm" };
        private static readonly string[] ZipExtensions = { "docx", "pptx", "xlsx", "xps", "oxps" };
        private const int MaxSheetRows = 3000;

        /// <summary>Чтение PDF, если хозяин его подключил (например, через библиотеку, которая есть у него в сборке).</summary>
        public static Func<byte[], DocumentContent> PdfReader { get; set; }

        public static string SupportedList => "txt, csv, json, xml, html, docx, pptx, xlsx, xps" + (PdfReader != null ? ", pdf" : "");

        public static string ExtensionOf(string fileName)
        {
            var dot = (fileName ?? "").LastIndexOf('.');
            return dot < 0 ? "" : fileName.Substring(dot + 1).ToLowerInvariant();
        }

        public static bool CanRead(string fileName)
        {
            var ext = ExtensionOf(fileName);
            return TextExtensions.Contains(ext) || MarkupExtensions.Contains(ext) || ZipExtensions.Contains(ext) || (ext == "pdf" && PdfReader != null);
        }

        /// <summary>Читает документ. Бросает <see cref="InvalidDataException"/>, если формат не поддержан или файл повреждён.</summary>
        public static DocumentContent Read(string fileName, byte[] bytes)
        {
            var ext = ExtensionOf(fileName);
            try
            {
                if (TextExtensions.Contains(ext))
                    return Single(ext, DecodeText(bytes));
                if (MarkupExtensions.Contains(ext))
                    return Single(ext, StripMarkup(DecodeText(bytes)));
                switch (ext)
                {
                    case "docx": return ReadDocx(bytes);
                    case "pptx": return ReadPptx(bytes);
                    case "xlsx": return ReadXlsx(bytes);
                    case "xps":
                    case "oxps": return ReadXps(bytes);
                    case "pdf":
                        if (PdfReader != null)
                            return PdfReader(bytes);
                        throw new InvalidDataException("Текст из PDF в этой сборке не извлекается. Скачай файл (download_files) и открой его в программе просмотра.");
                }
            }
            catch (Exception ex) when (ex is InvalidDataException == false && (ex is IOException || ex is System.Xml.XmlException || ex is FormatException || ex is NullReferenceException))
            {
                throw new InvalidDataException("Файл повреждён или не похож на " + ext + ": " + ex.Message);
            }
            throw new InvalidDataException("Формат «" + ext + "» не поддержан. Можно: " + SupportedList + ".");
        }

        private static DocumentContent Single(string kind, string text)
        {
            var content = new DocumentContent { Kind = kind };
            content.Pages.Add(text);
            return content;
        }

        // ---- текст ----

        public static string DecodeText(byte[] bytes)
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
            try
            {
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return Cp1251(bytes);
            }
        }

        /// <summary>Windows-1251 без зависимости от кодовых страниц платформы.</summary>
        private static string Cp1251(byte[] bytes)
        {
            var chars = new char[bytes.Length];
            for (var i = 0; i < bytes.Length; i++)
            {
                var b = bytes[i];
                if (b < 0x80)
                    chars[i] = (char)b;
                else if (b >= 0xC0)
                    chars[i] = (char)(0x0410 + (b - 0xC0));
                else if (b == 0xA8)
                    chars[i] = 'Ё';
                else if (b == 0xB8)
                    chars[i] = 'ё';
                else if (b == 0xB9)
                    chars[i] = '№';
                else
                    chars[i] = '?';
            }
            return new string(chars);
        }

        private static string StripMarkup(string html)
        {
            var text = Regex.Replace(html, "<(script|style)[^>]*>.*?</\\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            text = Regex.Replace(text, "<br\\s*/?>|</p>|</div>|</tr>|</h[1-6]>|</li>", "\n", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, "<[^>]+>", " ");
            text = WebUtility.HtmlDecode(text);
            text = Regex.Replace(text, "[ \\t]+", " ");
            return Regex.Replace(text, "\\s*\\n\\s*", "\n").Trim();
        }

        // ---- офисные форматы ----

        private static ZipArchive OpenZip(byte[] bytes) => new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);

        private static XDocument LoadEntry(ZipArchiveEntry entry)
        {
            using (var stream = entry.Open())
                return XDocument.Load(stream);
        }

        private static DocumentContent ReadDocx(byte[] bytes)
        {
            using (var zip = OpenZip(bytes))
            {
                var entry = zip.GetEntry("word/document.xml") ?? throw new InvalidDataException("В docx нет word/document.xml.");
                XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
                var lines = new List<string>();
                foreach (var paragraph in LoadEntry(entry).Descendants(w + "p"))
                {
                    var builder = new StringBuilder();
                    foreach (var node in paragraph.Descendants())
                    {
                        if (node.Name == w + "t")
                            builder.Append(node.Value);
                        else if (node.Name == w + "tab")
                            builder.Append('\t');
                        else if (node.Name == w + "br" || node.Name == w + "cr")
                            builder.Append('\n');
                    }
                    lines.Add(builder.ToString());
                }
                return Single("docx", string.Join("\n", lines).Trim());
            }
        }

        private static DocumentContent ReadPptx(byte[] bytes)
        {
            using (var zip = OpenZip(bytes))
            {
                XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
                var content = new DocumentContent { Kind = "pptx" };
                foreach (var entry in zip.Entries.Where(e => Regex.IsMatch(e.FullName, "^ppt/slides/slide\\d+\\.xml$")).OrderBy(e => Number(e.FullName)))
                {
                    var lines = LoadEntry(entry).Descendants(a + "p").Select(p => string.Concat(p.Descendants(a + "t").Select(t => t.Value))).Where(l => l.Length > 0);
                    content.Pages.Add(string.Join("\n", lines));
                }
                if (content.Pages.Count == 0)
                    content.Pages.Add("");
                return content;
            }
        }

        private static DocumentContent ReadXlsx(byte[] bytes)
        {
            var loaded = DataFormats.Read(bytes, "xlsx", null, MaxSheetRows);
            var lines = new List<string> { string.Join("\t", loaded.Columns) };
            foreach (var row in loaded.Rows)
                lines.Add(string.Join("\t", row.Select(Cells.Text)));
            var content = Single("xlsx", string.Join("\n", lines));
            content.Note = "Первый лист" + (loaded.Rows.Count >= MaxSheetRows ? ", первые " + MaxSheetRows + " строк" : "") + ". Для работы с таблицей целиком используй load_table.";
            return content;
        }

        private static DocumentContent ReadXps(byte[] bytes)
        {
            var content = new DocumentContent { Kind = "xps" };
            // Страницы берём так же, как рисование замечаний: по порядку из FixedDocument, с разобранными кусками .piece.
            foreach (var xpsPage in XpsPackage.Pages(bytes))
            {
                var glyphs = new List<Tuple<double, double, string>>();
                foreach (var glyph in xpsPage.Document.Descendants().Where(e => e.Name.LocalName == "Glyphs"))
                {
                    var text = (string)glyph.Attribute("UnicodeString");
                    if (string.IsNullOrEmpty(text))
                        continue;
                    glyphs.Add(Tuple.Create(Coordinate(glyph, "OriginY"), Coordinate(glyph, "OriginX"), text));
                }

                // Строки собираются кластерами по вертикали: фрагменты одной строки чуть расходятся по Y, поэтому округления мало.
                var lines = new List<List<Tuple<double, double, string>>>();
                foreach (var glyph in glyphs.OrderBy(g => g.Item1))
                {
                    var line = lines.LastOrDefault();
                    if (line == null || Math.Abs(glyph.Item1 - line[0].Item1) > 3)
                        lines.Add(line = new List<Tuple<double, double, string>>());
                    line.Add(glyph);
                }
                var page = new StringBuilder();
                foreach (var line in lines)
                {
                    if (page.Length > 0)
                        page.Append('\n');
                    page.Append(string.Join(" ", line.OrderBy(g => g.Item2).Select(g => g.Item3)));
                }
                content.Pages.Add(page.ToString());
            }
            if (content.Pages.Count == 0)
                throw new InvalidDataException("В XPS нет страниц.");
            if (content.Pages.All(p => p.Length == 0))
                content.Note = "На страницах нет текстового слоя (чертёж или скан): текст не извлечь. Страницу можно посмотреть через get_page_image.";
            return content;
        }

        private static double Coordinate(XElement glyph, string name)
        {
            var text = (string)glyph.Attribute(name);
            return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : 0;
        }

        private static int Number(string path)
        {
            var match = Regex.Match(path, "(\\d+)(?!.*\\d)");
            return match.Success && int.TryParse(match.Value, out var n) ? n : 0;
        }
    }
}
