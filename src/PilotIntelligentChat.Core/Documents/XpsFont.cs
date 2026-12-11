using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace PilotIntelligentChat.Core.Documents
{
    /// <summary>
    /// Ширины символов из шрифта, вшитого в XPS (TrueType/OpenType, чаще всего .odttf: обфусцированный шрифт).
    /// Нужны для текста без Indices: WPF пишет Indices только там, где ширины отличаются от обычных, и по зазору между кусками «XPS», «-», «2»
    /// без настоящих ширин нельзя отличить склейку от пробела. Разбираются только таблицы head, hhea, hmtx, maxp и cmap (форматы 4 и 12).
    /// </summary>
    public sealed class XpsFontWidths
    {
        private readonly byte[] _data;
        private readonly int _unitsPerEm;
        private readonly int _hmtx;
        private readonly int _metrics;
        private readonly int _glyphs;
        private readonly int _cmapTable;
        private readonly int _cmapFormat;

        private XpsFontWidths(byte[] data, int unitsPerEm, int hmtx, int metrics, int glyphs, int cmapTable, int cmapFormat)
        {
            _data = data;
            _unitsPerEm = unitsPerEm;
            _hmtx = hmtx;
            _metrics = metrics;
            _glyphs = glyphs;
            _cmapTable = cmapTable;
            _cmapFormat = cmapFormat;
        }

        /// <summary>
        /// Шрифт из части пакета. Если имя части .odttf, шрифт обфусцирован GUID из имени файла и сначала расшифровывается.
        /// null, если это не TrueType/OpenType или нужных таблиц нет.
        /// </summary>
        public static XpsFontWidths FromPart(byte[] data, string partName)
        {
            try
            {
                var plain = IsFont(data) ? data : Deobfuscate(data, partName);
                return plain == null ? null : Parse(plain);
            }
            catch (Exception ex) when (ex is IndexOutOfRangeException || ex is ArgumentException || ex is OverflowException || ex is InvalidDataException)
            {
                return null;
            }
        }

        /// <summary>Расшифровка .odttf: первые 32 байта XOR с ключом из GUID имени файла (hex-цифры GUID, прочитанные справа налево). Нужный вариант ключа определяется по подписи sfnt.</summary>
        public static byte[] Deobfuscate(byte[] data, string partName)
        {
            if (data == null || data.Length < 32)
                return null;
            var name = Path.GetFileNameWithoutExtension(partName ?? "");
            if (!Guid.TryParse(name, out var guid))
                return null;
            var hex = guid.ToString("N");
            foreach (var reversed in new[] { true, false })
            {
                var key = new byte[16];
                for (var i = 0; i < 16; i++)
                    key[i] = byte.Parse(hex.Substring(reversed ? 30 - 2 * i : 2 * i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                var copy = (byte[])data.Clone();
                for (var i = 0; i < 32; i++)
                    copy[i] ^= key[i % 16];
                if (IsFont(copy))
                    return copy;
            }
            return null;
        }

        /// <summary>Подпись sfnt: TrueType (00 01 00 00, «true») или OpenType с CFF («OTTO»). Коллекции .ttc не разбираются.</summary>
        private static bool IsFont(byte[] data)
        {
            if (data == null || data.Length < 12)
                return false;
            var tag = (uint)((data[0] << 24) | (data[1] << 16) | (data[2] << 8) | data[3]);
            return tag == 0x00010000 || tag == 0x74727565 || tag == 0x4F54544F;
        }

        private static XpsFontWidths Parse(byte[] d)
        {
            var tableCount = U16(d, 4);
            var tables = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < tableCount; i++)
            {
                var record = 12 + 16 * i;
                var tag = "" + (char)d[record] + (char)d[record + 1] + (char)d[record + 2] + (char)d[record + 3];
                var offset = (int)U32(d, record + 8);
                if (offset < 0 || offset >= d.Length)
                    continue;
                tables[tag] = offset;
            }
            if (!tables.TryGetValue("head", out var head) || !tables.TryGetValue("hhea", out var hhea) || !tables.TryGetValue("hmtx", out var hmtx)
                || !tables.TryGetValue("maxp", out var maxp) || !tables.TryGetValue("cmap", out var cmap))
                return null;

            var unitsPerEm = U16(d, head + 18);
            var metrics = U16(d, hhea + 34);
            var glyphs = U16(d, maxp + 4);
            if (unitsPerEm == 0 || metrics == 0 || glyphs == 0)
                return null;

            // подтаблица cmap: Unicode полностью (формат 12) предпочтительнее BMP (формат 4)
            var best = -1;
            var bestFormat = 0;
            var bestRank = 0;
            var count = U16(d, cmap + 2);
            for (var i = 0; i < count; i++)
            {
                var platform = U16(d, cmap + 4 + 8 * i);
                var encoding = U16(d, cmap + 6 + 8 * i);
                var sub = cmap + (int)U32(d, cmap + 8 + 8 * i);
                if (sub < 0 || sub + 4 > d.Length)
                    continue;
                var format = U16(d, sub);
                var unicode = (platform == 3 && (encoding == 1 || encoding == 10)) || platform == 0;
                if (!unicode || (format != 4 && format != 12))
                    continue;
                var rank = (format == 12 ? 2 : 1) + (platform == 3 ? 1 : 0);
                if (rank > bestRank)
                {
                    bestRank = rank;
                    best = sub;
                    bestFormat = format;
                }
            }
            return best < 0 ? null : new XpsFontWidths(d, unitsPerEm, hmtx, metrics, glyphs, best, bestFormat);
        }

        /// <summary>Ширина символа в долях размера шрифта (em); null, если в шрифте нет такого символа.</summary>
        public double? Advance(int codePoint)
        {
            try
            {
                var glyph = GlyphOf(codePoint);
                if (glyph <= 0 || glyph >= _glyphs)
                    return null;
                var index = Math.Min(glyph, _metrics - 1);
                return U16(_data, _hmtx + 4 * index) / (double)_unitsPerEm;
            }
            catch (Exception ex) when (ex is IndexOutOfRangeException || ex is ArgumentException)
            {
                return null;
            }
        }

        private int GlyphOf(int c)
        {
            var d = _data;
            var t = _cmapTable;
            if (_cmapFormat == 12)
            {
                var groups = (int)U32(d, t + 12);
                var low = 0;
                var high = groups - 1;
                while (low <= high)
                {
                    var mid = (low + high) / 2;
                    var g = t + 16 + 12 * mid;
                    var start = (long)U32(d, g);
                    var end = (long)U32(d, g + 4);
                    if (c < start)
                        high = mid - 1;
                    else if (c > end)
                        low = mid + 1;
                    else
                        return (int)(U32(d, g + 8) + (uint)(c - start));
                }
                return 0;
            }

            if (c > 0xFFFF)
                return 0;
            var segments = U16(d, t + 6) / 2;
            var endCodes = t + 14;
            var startCodes = endCodes + 2 * segments + 2;
            var deltas = startCodes + 2 * segments;
            var rangeOffsets = deltas + 2 * segments;
            for (var i = 0; i < segments; i++)
            {
                if (U16(d, endCodes + 2 * i) < c)
                    continue;
                var start = U16(d, startCodes + 2 * i);
                if (start > c)
                    return 0;
                var delta = U16(d, deltas + 2 * i);
                var rangeOffset = U16(d, rangeOffsets + 2 * i);
                if (rangeOffset == 0)
                    return (c + delta) & 0xFFFF;
                var glyph = U16(d, rangeOffsets + 2 * i + rangeOffset + 2 * (c - start));
                return glyph == 0 ? 0 : (glyph + delta) & 0xFFFF;
            }
            return 0;
        }

        private static int U16(byte[] d, int at) => (d[at] << 8) | d[at + 1];

        private static uint U32(byte[] d, int at) => (uint)((d[at] << 24) | (d[at + 1] << 16) | (d[at + 2] << 8) | d[at + 3]);
    }
}
