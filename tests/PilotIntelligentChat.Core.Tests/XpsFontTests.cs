using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using PilotIntelligentChat.Core.Documents;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>Собирает в памяти минимальный шрифт TrueType (head, hhea, maxp, hmtx, cmap), чтобы проверять разбор ширин без настоящих шрифтов.</summary>
    internal static class TestFont
    {
        public const int UnitsPerEm = 1000;

        /// <param name="advances">Символ → ширина в единицах em/1000. Глиф 0 это .notdef шириной 500.</param>
        /// <param name="format12">cmap формата 12 (полный Unicode) вместо формата 4.</param>
        public static byte[] Build(IDictionary<int, int> advances, bool format12 = false)
        {
            var chars = advances.Keys.OrderBy(c => c).ToList();
            var glyphCount = chars.Count + 1;

            var head = new byte[54];
            Put16(head, 18, UnitsPerEm);
            var hhea = new byte[36];
            Put16(hhea, 34, glyphCount);
            var maxp = new byte[6];
            Put16(maxp, 4, glyphCount);
            var hmtx = new byte[4 * glyphCount];
            Put16(hmtx, 0, 500);
            for (var i = 0; i < chars.Count; i++)
                Put16(hmtx, 4 * (i + 1), advances[chars[i]]);

            byte[] cmap;
            if (format12)
            {
                var sub = new byte[16 + 12 * chars.Count];
                Put16(sub, 0, 12);
                Put32(sub, 4, sub.Length);
                Put32(sub, 12, chars.Count);
                for (var i = 0; i < chars.Count; i++)
                {
                    Put32(sub, 16 + 12 * i, chars[i]);
                    Put32(sub, 20 + 12 * i, chars[i]);
                    Put32(sub, 24 + 12 * i, i + 1);
                }
                cmap = Cmap(sub, platform: 3, encoding: 10);
            }
            else
            {
                var segments = chars.Count + 1;
                var sub = new byte[16 + 8 * segments];
                Put16(sub, 0, 4);
                Put16(sub, 2, sub.Length);
                Put16(sub, 6, segments * 2);
                var ends = 14;
                var starts = ends + 2 * segments + 2;
                var deltas = starts + 2 * segments;
                for (var i = 0; i < chars.Count; i++)
                {
                    Put16(sub, ends + 2 * i, chars[i]);
                    Put16(sub, starts + 2 * i, chars[i]);
                    Put16(sub, deltas + 2 * i, (i + 1 - chars[i]) & 0xFFFF);
                }
                Put16(sub, ends + 2 * chars.Count, 0xFFFF);
                Put16(sub, starts + 2 * chars.Count, 0xFFFF);
                Put16(sub, deltas + 2 * chars.Count, 1);
                cmap = Cmap(sub, platform: 3, encoding: 1);
            }

            var tables = new[] { ("cmap", cmap), ("head", head), ("hhea", hhea), ("hmtx", hmtx), ("maxp", maxp) };
            var offset = 12 + 16 * tables.Length;
            var font = new List<byte> { 0, 1, 0, 0, 0, (byte)tables.Length, 0, 0, 0, 0, 0, 0 };
            var body = new List<byte>();
            foreach (var (tag, data) in tables)
            {
                font.AddRange(Encoding.ASCII.GetBytes(tag));
                font.AddRange(new byte[4]);
                font.AddRange(new[] { (byte)(offset >> 24), (byte)(offset >> 16), (byte)(offset >> 8), (byte)offset });
                font.AddRange(new[] { (byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length });
                body.AddRange(data);
                offset += data.Length;
            }
            font.AddRange(body);
            return font.ToArray();
        }

        private static byte[] Cmap(byte[] subtable, int platform, int encoding)
        {
            var cmap = new byte[12 + subtable.Length];
            Put16(cmap, 2, 1);
            Put16(cmap, 4, platform);
            Put16(cmap, 6, encoding);
            Put32(cmap, 8, 12);
            Array.Copy(subtable, 0, cmap, 12, subtable.Length);
            return cmap;
        }

        /// <summary>Обфускация .odttf: те же 32 байта и тот же ключ (XOR обратим).</summary>
        public static byte[] Obfuscate(byte[] font, Guid guid)
        {
            var hex = guid.ToString("N");
            var key = Enumerable.Range(0, 16).Select(i => byte.Parse(hex.Substring(30 - 2 * i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
            var copy = (byte[])font.Clone();
            for (var i = 0; i < 32; i++)
                copy[i] ^= key[i % 16];
            return copy;
        }

        private static void Put16(byte[] d, int at, int v)
        {
            d[at] = (byte)(v >> 8);
            d[at + 1] = (byte)v;
        }

        private static void Put32(byte[] d, int at, int v)
        {
            d[at] = (byte)(v >> 24);
            d[at + 1] = (byte)(v >> 16);
            d[at + 2] = (byte)(v >> 8);
            d[at + 3] = (byte)v;
        }
    }

    public sealed class XpsFontTests
    {
        private static readonly Dictionary<int, int> Widths = new Dictionary<int, int>
        {
            { ' ', 250 }, { '-', 300 }, { '2', 550 }, { 'X', 640 }, { 'P', 580 }, { 'S', 560 },
            { 'М', 860 }, { 'А', 640 }, { 'Р', 580 }, { 'К', 620 }, { 'Е', 560 },
        };

        private static byte[] Package(string pageXml, string fontPart, byte[] fontBytes, bool inPieces = false)
        {
            var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                void Text(string name, string content)
                {
                    using (var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)))
                        writer.Write(content);
                }
                Text("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"R1\" Type=\"http://schemas.microsoft.com/xps/2005/06/fixedrepresentation\" Target=\"/FixedDocumentSequence.fdseq\"/></Relationships>");
                Text("FixedDocumentSequence.fdseq", "<FixedDocumentSequence xmlns=\"" + XpsFixture.Ns + "\"><DocumentReference Source=\"/Documents/1/FixedDocument.fdoc\"/></FixedDocumentSequence>");
                Text("Documents/1/FixedDocument.fdoc", "<FixedDocument xmlns=\"" + XpsFixture.Ns + "\"><PageContent Source=\"Pages/1.fpage\"/></FixedDocument>");
                Text("Documents/1/Pages/1.fpage", pageXml);
                if (inPieces)
                {
                    // как пишет Pilot: шрифт кусками fonts/X.odttf/[0].piece и [1].last.piece
                    var half = fontBytes.Length / 2;
                    using (var entry = zip.CreateEntry(fontPart + "/[0].piece").Open())
                        entry.Write(fontBytes, 0, half);
                    using (var entry = zip.CreateEntry(fontPart + "/[1].last.piece").Open())
                        entry.Write(fontBytes, half, fontBytes.Length - half);
                }
                else
                {
                    using (var entry = zip.CreateEntry(fontPart).Open())
                        entry.Write(fontBytes, 0, fontBytes.Length);
                }
            }
            return stream.ToArray();
        }

        /// <summary>Глифы без Indices, как их пишет WPF для обычного текста: ширины знает только шрифт.</summary>
        private static string Run(string text, double x, string fontUri) =>
            "<Glyphs OriginX=\"" + x.ToString(CultureInfo.InvariantCulture) + "\" OriginY=\"40\" FontRenderingEmSize=\"16\" FontUri=\"" + fontUri + "\" UnicodeString=\"" + text + "\"/>";

        private static double Em(string text) => text.Sum(c => Widths[c]) / 1000.0 * 16;

        [Fact]
        public void Widths_are_read_from_a_plain_font_with_either_cmap_format()
        {
            foreach (var format12 in new[] { false, true })
            {
                var font = XpsFontWidths.FromPart(TestFont.Build(Widths, format12), "/Resources/Fonts/plain.ttf");

                Assert.NotNull(font);
                Assert.Equal(0.64, font.Advance('X').Value, 3);
                Assert.Equal(0.86, font.Advance('М').Value, 3);
                Assert.Equal(0.3, font.Advance('-').Value, 3);
                Assert.Null(font.Advance('Ж'));
            }
        }

        [Fact]
        public void An_astral_character_is_found_through_cmap_format_12()
        {
            var widths = new Dictionary<int, int>(Widths) { { 0x1F600, 900 } };

            var font = XpsFontWidths.FromPart(TestFont.Build(widths, format12: true), "f.ttf");

            Assert.Equal(0.9, font.Advance(0x1F600).Value, 3);
        }

        [Fact]
        public void An_obfuscated_font_is_decoded_with_the_guid_of_its_file_name()
        {
            var guid = Guid.Parse("0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0");
            var obfuscated = TestFont.Obfuscate(TestFont.Build(Widths), guid);

            var font = XpsFontWidths.FromPart(obfuscated, "/Resources/Fonts/" + guid.ToString("D").ToUpperInvariant() + ".odttf");

            Assert.Equal(0.58, font.Advance('P').Value, 3);
            Assert.Null(XpsFontWidths.FromPart(obfuscated, "/Resources/Fonts/not-a-guid.odttf"));
        }

        [Fact]
        public void Garbage_and_truncated_fonts_give_null_instead_of_failing()
        {
            Assert.Null(XpsFontWidths.FromPart(new byte[] { 1, 2, 3 }, "a.ttf"));
            Assert.Null(XpsFontWidths.FromPart(Enumerable.Repeat((byte)7, 400).ToArray(), "a.ttf"));
            var truncated = TestFont.Build(Widths).Take(90).ToArray();
            Assert.Null(XpsFontWidths.FromPart(truncated, "a.ttf"));
        }

        [Fact]
        public void Runs_without_indices_are_joined_by_the_widths_of_the_embedded_font()
        {
            // WPF пишет Indices у одного куска из многих: ширины остальных знает только вшитый шрифт.
            var guid = Guid.NewGuid();
            var uri = "/Resources/Fonts/" + guid.ToString("D").ToUpperInvariant() + ".odttf";
            var x = 10.0;
            var runs = new List<string>();
            foreach (var piece in new[] { "XPS", "-", "МАРКЕР", "-", "2" })
            {
                runs.Add(Run(piece, x, uri));
                x += Em(piece);
            }
            var xps = Package(XpsFixture.Page(300, 100, runs.ToArray()), uri.TrimStart('/'), TestFont.Obfuscate(TestFont.Build(Widths), guid));

            var content = DocumentReader.Read("a.xps", xps);

            Assert.Equal("XPS-МАРКЕР-2", content.Pages[0]);
        }

        [Fact]
        public void A_font_stored_in_pieces_is_assembled_before_reading_widths()
        {
            var guid = Guid.NewGuid();
            var uri = "/Resources/Fonts/" + guid.ToString("D").ToUpperInvariant() + ".odttf";
            var runs = new[] { Run("XPS", 10, uri), Run("-", 10 + Em("XPS"), uri), Run("2", 10 + Em("XPS-"), uri) };
            var xps = Package(XpsFixture.Page(300, 100, runs), uri.TrimStart('/'), TestFont.Obfuscate(TestFont.Build(Widths), guid), inPieces: true);

            var content = DocumentReader.Read("a.xps", xps);

            Assert.Equal("XPS-2", content.Pages[0]);
        }

        [Fact]
        public void Fonts_are_read_only_for_text_that_has_no_widths_of_its_own()
        {
            var guid = Guid.NewGuid();
            var uri = "/Resources/Fonts/" + guid.ToString("D").ToUpperInvariant() + ".odttf";
            var font = TestFont.Obfuscate(TestFont.Build(Widths), guid);
            var withIndices = Package(XpsFixture.Page(300, 100, XpsFixture.Glyphs("XPS", 10, 40, 16, "FontUri=\"" + uri + "\"")), uri.TrimStart('/'), font);
            var without = Package(XpsFixture.Page(300, 100, Run("XPS", 10, uri)), uri.TrimStart('/'), font);

            Assert.Empty(XpsPackage.Pages(withIndices)[0].Fonts);
            Assert.Single(XpsPackage.Pages(without)[0].Fonts);
        }

        [Fact]
        public void A_real_gap_between_runs_without_indices_is_still_a_space()
        {
            var guid = Guid.NewGuid();
            var uri = "/Resources/Fonts/" + guid.ToString("D").ToUpperInvariant() + ".odttf";
            var first = Run("XPS", 10, uri);
            var second = Run("МАРКЕР", 10 + Em("XPS") + 4, uri); // зазор 4 при размере 16: больше 12 %
            var xps = Package(XpsFixture.Page(300, 100, first, second), uri.TrimStart('/'), TestFont.Obfuscate(TestFont.Build(Widths), guid));

            var content = DocumentReader.Read("a.xps", xps);

            Assert.Equal("XPS МАРКЕР", content.Pages[0]);
        }

        [Fact]
        public void Search_positions_use_the_real_widths_of_the_font()
        {
            var guid = Guid.NewGuid();
            var uri = "/Resources/Fonts/" + guid.ToString("D").ToUpperInvariant() + ".odttf";
            var xps = Package(XpsFixture.Page(300, 100, Run("XPS-2", 10, uri)), uri.TrimStart('/'), TestFont.Obfuscate(TestFont.Build(Widths), guid));

            var hit = XpsText.Find(XpsText.Blocks(xps), "-2").Single();

            Assert.Equal(10 + Em("XPS"), hit.X, 3);
            Assert.Equal(Em("-2"), hit.Width, 3);
        }

        [Fact]
        public void A_missing_or_unreadable_font_keeps_the_old_behaviour_of_a_space()
        {
            var uri = "/Resources/Fonts/missing.odttf";
            var xps = Package(XpsFixture.Page(300, 100, Run("XPS", 10, uri), Run("2", 10 + 24, uri)), "other.bin", new byte[] { 1, 2, 3 });

            var content = DocumentReader.Read("a.xps", xps);

            Assert.Equal("XPS 2", content.Pages[0]);
        }
    }
}
