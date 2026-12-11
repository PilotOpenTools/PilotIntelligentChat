using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PilotIntelligentChat.Core.Documents
{
    /// <summary>Страница XPS: путь части и разобранный XML (FixedPage).</summary>
    public sealed class XpsPage
    {
        public XpsPage(string path, XDocument document)
        {
            Path = path;
            Document = document;
        }

        public string Path { get; }
        public XDocument Document { get; }

        /// <summary>Ширины символов шрифтов страницы по значению FontUri из Glyphs (только те, что удалось разобрать).</summary>
        public IReadOnlyDictionary<string, XpsFontWidths> Fonts { get; internal set; } = new Dictionary<string, XpsFontWidths>();
    }

    /// <summary>
    /// Читает страницы XPS в порядке документа: _rels/.rels → FixedDocumentSequence → FixedDocument → PageContent
    /// (так же нумерует страницы рендер). Части могут лежать целиком (Pages/1.fpage) или кусками (Pages/1.fpage/[0].piece).
    /// XPS приходит из базы Pilot, загрузить его может любой пользователь, поэтому распаковка ограничена против zip-бомб.
    /// </summary>
    public static class XpsPackage
    {
        private const long MaxPartBytes = 64L << 20;
        private const long MaxTotalBytes = 512L << 20;
        private const int MaxPages = 10000;

        private sealed class Budget
        {
            public long Remaining = MaxTotalBytes;
        }

        /// <summary>Страницы по порядку. Бросает <see cref="InvalidDataException"/>, если файл не XPS или слишком велик.</summary>
        public static List<XpsPage> Pages(byte[] xps)
        {
            try
            {
                using (var zip = new ZipArchive(new MemoryStream(xps), ZipArchiveMode.Read))
                {
                    var budget = new Budget();
                    var order = PageOrder(zip, budget);
                    var result = new List<XpsPage>();
                    if (order != null)
                    {
                        foreach (var path in order)
                        {
                            var text = ReadPart(zip, path, budget) ?? throw new InvalidDataException("В XPS нет страницы «" + path + "», указанной в FixedDocument.");
                            result.Add(new XpsPage(path, XDocument.Parse(text)));
                        }
                    }
                    else
                    {
                        // пакет без FixedDocumentSequence: порядок по числам в именах файлов
                        var direct = zip.Entries.Where(e => e.FullName.EndsWith(".fpage", StringComparison.OrdinalIgnoreCase)).OrderBy(e => NumericKey(e.FullName)).ToList();
                        if (direct.Count > MaxPages)
                            throw new InvalidDataException("В XPS больше " + MaxPages + " страниц.");
                        foreach (var entry in direct)
                            result.Add(new XpsPage(entry.FullName, XDocument.Parse(Decode(ReadEntries(new[] { entry }, entry.FullName, budget)))));

                        if (result.Count == 0)
                        {
                            var groups = zip.Entries.Where(e => e.FullName.IndexOf(".fpage/", StringComparison.OrdinalIgnoreCase) >= 0 && e.FullName.EndsWith(".piece", StringComparison.OrdinalIgnoreCase))
                                .GroupBy(e => e.FullName.Substring(0, e.FullName.IndexOf(".fpage/", StringComparison.OrdinalIgnoreCase) + 6)).OrderBy(g => NumericKey(g.Key)).ToList();
                            foreach (var group in groups)
                                result.Add(new XpsPage(group.Key, XDocument.Parse(Decode(ReadEntries(group.OrderBy(e => NumericKey(e.FullName)), group.Key, budget)))));
                        }
                    }
                    if (result.Count == 0)
                        throw new InvalidDataException("В XPS нет страниц.");
                    LoadFonts(zip, result, budget);
                    return result;
                }
            }
            catch (Exception ex) when (ex is System.Xml.XmlException || ex is InvalidOperationException || ex is IOException || ex is NullReferenceException)
            {
                throw new InvalidDataException("Файл не похож на XPS: " + ex.Message);
            }
        }

        /// <summary>
        /// Вшитые шрифты страниц: по ним считаются ширины символов у текста без Indices. Шрифт, который не читается или слишком велик, пропускается:
        /// текст тогда читается с оценочными ширинами, как раньше.
        /// </summary>
        private static void LoadFonts(ZipArchive zip, List<XpsPage> pages, Budget budget)
        {
            var cache = new Dictionary<string, XpsFontWidths>(StringComparer.OrdinalIgnoreCase);
            foreach (var page in pages)
            {
                var fonts = new Dictionary<string, XpsFontWidths>(StringComparer.Ordinal);
                var uris = page.Document.Descendants().Where(e => e.Name.LocalName == "Glyphs" && NeedsFont(e)).Select(e => (string)e.Attribute("FontUri"))
                    .Where(u => !string.IsNullOrEmpty(u)).Distinct(StringComparer.Ordinal).ToList();
                foreach (var uri in uris)
                {
                    string part;
                    try
                    {
                        var hash = uri.IndexOf('#');
                        part = Resolve(page.Path, hash >= 0 ? uri.Substring(0, hash) : uri);
                    }
                    catch (UriFormatException)
                    {
                        continue;
                    }
                    if (!cache.TryGetValue(part, out var widths))
                    {
                        widths = null;
                        try
                        {
                            var bytes = ReadPartBytes(zip, part, budget);
                            if (bytes != null)
                                widths = XpsFontWidths.FromPart(bytes, part);
                        }
                        catch (InvalidDataException)
                        {
                        }
                        cache[part] = widths;
                    }
                    if (widths != null)
                        fonts[uri] = widths;
                }
                page.Fonts = fonts;
            }
        }

        /// <summary>Шрифт нужен, только если у текста нет ширин: Indices пуст или в какой-то записи нет «глиф,ширина».</summary>
        private static bool NeedsFont(XElement glyphs)
        {
            var indices = (string)glyphs.Attribute("Indices");
            return string.IsNullOrWhiteSpace(indices) || indices.Split(';').Any(entry => entry.IndexOf(',') < 0);
        }

        private static List<string> PageOrder(ZipArchive zip, Budget budget)
        {
            var rels = ReadPart(zip, "_rels/.rels", budget);
            var target = rels == null ? null : XDocument.Parse(rels).Root?.Elements()
                .FirstOrDefault(r => ((string)r.Attribute("Type") ?? "").EndsWith("/fixedrepresentation", StringComparison.OrdinalIgnoreCase))?.Attribute("Target")?.Value;
            if (target == null)
                return null;
            var sequencePath = Resolve("", target);
            var sequence = ReadPart(zip, sequencePath, budget);
            if (sequence == null)
                return null;

            var pages = new List<string>();
            foreach (var reference in XDocument.Parse(sequence).Root.Elements().Where(e => e.Name.LocalName == "DocumentReference"))
            {
                var documentPath = Resolve(sequencePath, (string)reference.Attribute("Source"));
                var document = ReadPart(zip, documentPath, budget) ?? throw new InvalidDataException("В XPS нет FixedDocument «" + documentPath + "».");
                pages.AddRange(XDocument.Parse(document).Root.Elements().Where(e => e.Name.LocalName == "PageContent").Select(p => Resolve(documentPath, (string)p.Attribute("Source"))));
                if (pages.Count > MaxPages)
                    throw new InvalidDataException("В XPS больше " + MaxPages + " страниц.");
            }
            return pages.Count == 0 ? null : pages;
        }

        private static string ReadPart(ZipArchive zip, string name, Budget budget)
        {
            var bytes = ReadPartBytes(zip, name, budget);
            return bytes == null ? null : Decode(bytes);
        }

        /// <summary>Часть пакета целиком или собранная из кусков name/[0].piece, name/[1].last.piece…; null, если части нет.</summary>
        private static byte[] ReadPartBytes(ZipArchive zip, string name, Budget budget)
        {
            var direct = zip.Entries.FirstOrDefault(e => e.FullName.Equals(name, StringComparison.OrdinalIgnoreCase));
            var parts = direct != null
                ? new[] { direct }
                : zip.Entries.Where(e => e.FullName.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".piece", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(e => PieceNumber(e.Name)).ToArray();
            return parts.Length == 0 ? null : ReadEntries(parts, name, budget);
        }

        private static int PieceNumber(string name)
        {
            var match = Regex.Match(name, "^\\[(\\d+)\\]");
            return match.Success ? int.Parse(match.Groups[1].Value) : 0;
        }

        private static byte[] ReadEntries(IEnumerable<ZipArchiveEntry> entries, string name, Budget budget)
        {
            using (var memory = new MemoryStream())
            {
                var buffer = new byte[81920];
                foreach (var entry in entries)
                {
                    using (var stream = entry.Open())
                    {
                        int n;
                        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (memory.Length + n > MaxPartBytes || n > budget.Remaining)
                                throw new InvalidDataException("Часть XPS «" + name + "» после распаковки превышает допустимый размер.");
                            budget.Remaining -= n;
                            memory.Write(buffer, 0, n);
                        }
                    }
                }
                return memory.ToArray();
            }
        }

        private static string Decode(byte[] bytes)
        {
            using (var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true))
                return reader.ReadToEnd();
        }

        /// <summary>Ссылка Source (абсолютная или относительно части) → имя записи в ZIP.</summary>
        private static string Resolve(string basePart, string source) =>
            Uri.UnescapeDataString(new Uri(new Uri("http://xps/" + basePart), source).AbsolutePath).TrimStart('/');

        private static string NumericKey(string name) => Regex.Replace(name, "\\d+", m => m.Value.PadLeft(10, '0'));
    }
}
