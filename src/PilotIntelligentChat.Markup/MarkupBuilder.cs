using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Ascon.Pilot.DataClasses.Markups;
using Ascon.Pilot.DataClasses.Markups.Primitives;
using PilotIntelligentChat.Core.Pilot;

namespace PilotIntelligentChat.Markup
{
    /// <summary>
    /// Строит фигуры замечаний Pilot (формат клиента 26.20+) из фигур в пикселях картинки страницы (начало слева сверху).
    /// Единицы Markup: пункты (DIP × 72/96), ось Y вверх от низа страницы, номер страницы с 1.
    /// Порт построителя из PilotMCP; правила клиента (прямоугольник с отрицательной высотой, чёрный как 0xFF000000, три вида выделения текста) оттуда же.
    /// </summary>
    public static class MarkupBuilder
    {
        private const double PtPerDip = 72.0 / 96.0;
        private const float StickerSize = 24;

        // Squiggly намеренно нет: список замечаний клиента 26.20 падает на нём («Unknown MarkupSubtype»).
        public static readonly IReadOnlyDictionary<string, MarkupTextDecorationKind> TextDecorationKinds = new Dictionary<string, MarkupTextDecorationKind>
        {
            ["highlight"] = MarkupTextDecorationKind.Highlight,
            ["underline"] = MarkupTextDecorationKind.Underline,
            ["strikeout"] = MarkupTextDecorationKind.StrikeOut,
        };

        private static readonly Dictionary<string, string> Colors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["red"] = "FFFF0000",
            ["green"] = "FF00FF00",
            ["blue"] = "FF0000FF",
            ["yellow"] = "FFFFFF00",
            ["orange"] = "FFFF8C00",
            ["purple"] = "FF800080",
            ["pink"] = "FFFF1493",
            ["deeppink"] = "FFFF1493",
            ["black"] = "FF000000",
            ["white"] = "FFFFFFFF",
            ["gray"] = "FF808080",
            ["grey"] = "FF808080",
            ["cyan"] = "FF00FFFF",
            ["magenta"] = "FFFF00FF",
        };

        public const string ColorNames = "red, green, blue, yellow, orange, purple, pink, black, white, gray, cyan, magenta, #RRGGBB";

        /// <summary>Доли страницы вне этого предела считаются ошибкой модели (она передала пиксели вместо долей).</summary>
        private const double FractionLimit = 1.1;

        /// <summary>
        /// Фигура с unit=fraction (x, y, width, height и points в долях страницы от 0 до 1, начало слева сверху) → та же фигура в пикселях
        /// картинки при <paramref name="scale"/>. Для unit=px возвращает фигуру как есть. Доли не зависят от того, во что провайдер ужал картинку.
        /// </summary>
        public static RemarkShape ToPixels(RemarkShape s, double scale, double pageWidthDip, double pageHeightDip)
        {
            var unit = (s.Unit ?? "px").Trim().ToLowerInvariant();
            if (unit.Length == 0 || unit == "px")
                return s;
            if (unit != "fraction")
                throw new ArgumentException("Неизвестный unit: " + s.Unit + ". Можно: px (пиксели картинки), fraction (доли страницы 0-1).");

            var kx = pageWidthDip * scale;
            var ky = pageHeightDip * scale;
            double Part(string name, double value)
            {
                if (double.IsNaN(value) || double.IsInfinity(value) || Math.Abs(value) > FractionLimit)
                    throw new ArgumentException("При unit=fraction поле " + name + " должно быть долей страницы от 0 до 1, получено " + value.ToString(CultureInfo.InvariantCulture) + ".");
                return value;
            }

            var points = s.Points ?? "";
            if (points.Length > 0)
            {
                points = string.Join(";", points.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(p =>
                {
                    var xy = p.Trim().Split(',');
                    if (xy.Length != 2
                        || !double.TryParse(xy[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                        || !double.TryParse(xy[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
                        throw new ArgumentException("Точка «" + p + "» не разобрана: нужно «x,y».");
                    return (Part("points", x) * kx).ToString("R", CultureInfo.InvariantCulture) + "," + (Part("points", y) * ky).ToString("R", CultureInfo.InvariantCulture);
                }));
            }

            // Ширина и высота есть только у фигур с размером; у ломаных, многоугольников, чернил и точки они не используются.
            var shape = (s.Shape ?? "").Trim().ToLowerInvariant();
            var sized = shape == "rectangle" || shape == "rect" || shape == "ellipse" || shape == "circle" || shape == "triangle" || shape == "arrow" || shape == "line";
            return new RemarkShape
            {
                Shape = s.Shape,
                Unit = "px",
                X = Part("x", s.X) * kx,
                Y = Part("y", s.Y) * ky,
                Width = sized ? Part("width", s.Width) * kx : s.Width,
                Height = sized ? Part("height", s.Height) * ky : s.Height,
                Page = s.Page,
                Color = s.Color,
                StrokeWidth = s.StrokeWidth,
                Points = points,
                Cloud = s.Cloud,
                StartEnding = s.StartEnding,
                EndEnding = s.EndEnding,
            };
        }

        /// <summary>Фигура в пикселях картинки (<paramref name="scale"/> пикселей на DIP) → Markup. Ошибки данных: <see cref="ArgumentException"/>.</summary>
        public static Ascon.Pilot.DataClasses.Markups.Markup Build(int id, RemarkShape s, double scale, double pageHeightDip)
        {
            Validate(s);
            var k = 1.0 / scale; // пиксели → DIP
            float X(double px) => (float)(px * k * PtPerDip);
            float Y(double px) => (float)((pageHeightDip - px * k) * PtPerDip);
            float L(double px) => (float)(px * k * PtPerDip);
            MarkupPoint P(double px, double py) => new MarkupPoint(X(px), Y(py));

            var shape = s.Shape.Trim().ToLowerInvariant();
            var page = s.Page;
            var style = BuildStyle(s);

            if (s.Cloud && shape != "polyline" && shape != "polygon")
                throw new ArgumentException("cloud применим только к polyline и polygon.");
            if ((s.StartEnding.Length > 0 || s.EndEnding.Length > 0) && shape != "arrow" && shape != "line")
                throw new ArgumentException("startEnding и endEnding применимы только к arrow и line.");
            var border = s.Cloud ? BorderEffect.Cloud : BorderEffect.None;

            if ((shape == "rectangle" || shape == "rect" || shape == "ellipse" || shape == "circle" || shape == "triangle") && (s.Width <= 0 || s.Height <= 0))
                throw new ArgumentException("Для " + shape + " width и height должны быть больше 0.");

            switch (shape)
            {
                case "rectangle":
                case "rect":
                    // Прямоугольник клиент хранит как Y верхнего края (ось вверх) и ОТРИЦАТЕЛЬНУЮ высоту.
                    return new RectangleMarkup(id, page, new MarkupRect(X(s.X), Y(s.Y), L(s.Width), -L(s.Height)), style);
                case "ellipse":
                case "circle":
                    return new EllipseMarkup(id, page, P(s.X, s.Y), L(s.Width) / 2, L(s.Height) / 2, style);
                case "triangle":
                    return new PolygonMarkup(id, page, new[] { P(s.X, s.Y + s.Height), P(s.X + s.Width / 2, s.Y), P(s.X + s.Width, s.Y + s.Height) }, style);
                case "arrow":
                case "line":
                {
                    // (x, y) = остриё, хвост = (x+width, y+height); стрелка стоит на конце линии (End).
                    var start = ParseEnding(s.StartEnding, MarkupLineEndings.None);
                    var end = ParseEnding(s.EndEnding, shape == "arrow" ? MarkupLineEndings.OpenArrow : MarkupLineEndings.None);
                    return new LineMarkup(id, page, P(s.X + s.Width, s.Y + s.Height), P(s.X, s.Y), start, end, style);
                }
                case "polyline":
                    return new PolylineMarkup(id, page, ParsePoints(s.Points, 2, P), style, border);
                case "polygon":
                    return new PolygonMarkup(id, page, ParsePoints(s.Points, 3, P), style, border);
                case "ink":
                    return new InkMarkup(id, page, ParsePoints(s.Points, 2, P), style);
                case "point":
                case "textnote":
                    return new TextMarkup(id, page, new MarkupRect(X(s.X), Y(s.Y), StickerSize, StickerSize), style);
                default:
                    throw new ArgumentException("Неизвестная фигура: " + s.Shape + ". Можно: rectangle, ellipse, triangle, arrow, line, polyline, polygon, ink, point.");
            }
        }

        /// <summary>
        /// Выделение текста одной строкой: четырёхугольник в DIP (верх слева, сверху вниз). Вершины идут TL, TR, BR, BL в системе с осью вверх,
        /// как их пишет клиент; линия сплошная толщиной 2.
        /// </summary>
        public static Ascon.Pilot.DataClasses.Markups.Markup TextDecoration(int id, int page, double xDip, double topDip, double widthDip, double heightDip,
            string kind, string color, double pageHeightDip)
        {
            if (!TextDecorationKinds.TryGetValue((kind ?? "").Trim().ToLowerInvariant(), out var decoration))
                throw new ArgumentException("Неизвестный стиль: " + kind + ". Можно: " + string.Join(", ", TextDecorationKinds.Keys) + ".");
            MarkupPoint P(double x, double y) => new MarkupPoint((float)(x * PtPerDip), (float)((pageHeightDip - y) * PtPerDip));
            var quad = new[] { P(xDip, topDip), P(xDip + widthDip, topDip), P(xDip + widthDip, topDip + heightDip), P(xDip, topDip + heightDip) };
            return new TextDecorationMarkup(id, page, quad, decoration, new MarkupStyle(ParseColor(color), 2, null, MarkupLineStyle.Solid));
        }

        /// <summary>Ключевые точки фигуры в единицах Markup: по ним считается ограничивающий прямоугольник.</summary>
        public static IEnumerable<MarkupPoint> Outline(Ascon.Pilot.DataClasses.Markups.Markup m)
        {
            switch (m)
            {
                case RectangleMarkup r: return Corners(r.Bounds);
                case FreeTextMarkup f: return Corners(f.Bounds);
                case TextMarkup t: return Corners(t.Bounds);
                case EllipseMarkup e: return Corners(e.GetBounds());
                case LineMarkup l: return new[] { l.Start, l.End };
                case PolylineMarkup p: return p.Points;
                case PolygonMarkup p: return p.Points;
                case InkMarkup i: return i.Points.Where(p => !float.IsNaN(p.X) && !float.IsNaN(p.Y));
                case TextDecorationMarkup d: return d.QuadPoints;
                default: return new MarkupPoint[0];
            }
        }

        private static MarkupPoint[] Corners(MarkupRect r) => new[] { new MarkupPoint(r.X, r.Y), new MarkupPoint(r.Right, r.Bottom) };

        /// <summary>
        /// Цвет в число для MarkupStyle: непрозрачный хранится как 0xRRGGBB, как делает клиент; чёрный как 0xFF000000, потому что 0 клиент читает как прозрачный.
        /// </summary>
        public static int ParseColor(string color)
        {
            var text = (color ?? "").Trim();
            string argb;
            if (Regex.IsMatch(text, "^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$"))
                argb = text.Length == 7 ? "FF" + text.Substring(1).ToUpperInvariant() : text.Substring(1).ToUpperInvariant();
            else if (!Colors.TryGetValue(text, out argb))
                throw new ArgumentException("Неизвестный цвет: «" + color + "». Можно: " + ColorNames + " или #AARRGGBB.");

            var value = Convert.ToUInt32(argb, 16);
            if ((value >> 24) == 0)
                return 0;
            if ((value >> 24) != 0xFF)
                return unchecked((int)value);
            var rgb = (int)(value & 0xFFFFFF);
            return rgb == 0 ? unchecked((int)0xFF000000) : rgb;
        }

        /// <summary>
        /// Цвет для карточки подтверждения в чате: код и, если цвет задан именем, имя в скобках («#FFFF00 (yellow)»). Карточка рисует образец цвета перед
        /// #RRGGBB и #AARRGGBB, так что пользователь видит, каким цветом будет замечание, ещё до нажатия «Подтвердить». Полностью прозрачный остаётся словом.
        /// </summary>
        public static string DescribeColor(string color)
        {
            var text = (color ?? "").Trim();
            var value = ParseColor(text);
            if (value == 0)
                return "transparent";
            var argb = unchecked((uint)value);
            var alpha = argb >> 24;
            var code = alpha == 0 || alpha == 0xFF ? "#" + (argb & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture) : "#" + argb.ToString("X8", CultureInfo.InvariantCulture);
            return text.StartsWith("#", StringComparison.Ordinal) ? code : code + " (" + text.ToLowerInvariant() + ")";
        }

        /// <summary>Цвет стиля в текст: «transparent» для 0, #AARRGGBB при ненулевой прозрачности, иначе #RRGGBB.</summary>
        public static string FormatColor(int c) => c == 0 ? "transparent" : ((uint)c >> 24) != 0 ? "#" + ((uint)c).ToString("X8", CultureInfo.InvariantCulture) : "#" + c.ToString("X6", CultureInfo.InvariantCulture);

        private static MarkupStyle BuildStyle(RemarkShape s)
        {
            if (s.StrokeWidth <= 0)
                throw new ArgumentException("strokeWidth должен быть больше 0.");
            return new MarkupStyle(ParseColor(s.Color), (float)s.StrokeWidth, null, MarkupLineStyle.Solid);
        }

        private static void Validate(RemarkShape s)
        {
            if (string.IsNullOrWhiteSpace(s.Shape))
                throw new ArgumentException("Поле shape обязательно.");
            s.Color = s.Color ?? "red";
            s.Points = s.Points ?? "";
            s.StartEnding = s.StartEnding ?? "";
            s.EndEnding = s.EndEnding ?? "";
            if (s.Page < 1)
                throw new ArgumentException("Страница считается с 1.");
            foreach (var pair in new[] { Tuple.Create("x", s.X), Tuple.Create("y", s.Y), Tuple.Create("width", s.Width), Tuple.Create("height", s.Height), Tuple.Create("strokeWidth", s.StrokeWidth) })
            {
                if (double.IsNaN(pair.Item2) || double.IsInfinity(pair.Item2))
                    throw new ArgumentException("Поле " + pair.Item1 + " должно быть конечным числом.");
            }
        }

        private static MarkupLineEndings ParseEnding(string name, MarkupLineEndings fallback)
        {
            if (string.IsNullOrEmpty(name))
                return fallback;
            switch (name.Trim().ToLowerInvariant())
            {
                case "none": return MarkupLineEndings.None;
                case "openarrow": return MarkupLineEndings.OpenArrow;
                default: throw new ArgumentException("Окончание линии «" + name + "» не поддерживается. Можно: none, openarrow.");
            }
        }

        private static MarkupPoint[] ParsePoints(string points, int min, Func<double, double, MarkupPoint> convert)
        {
            var result = points.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(p =>
            {
                var xy = p.Trim().Split(',');
                if (xy.Length != 2
                    || !double.TryParse(xy[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                    || !double.TryParse(xy[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                    || double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y))
                    throw new ArgumentException("Точка «" + p + "» не разобрана: нужно «x,y».");
                return convert(x, y);
            }).ToArray();
            if (result.Length < min)
                throw new ArgumentException("Нужно минимум " + min + " точек в points («x1,y1;x2,y2;...»), получено " + result.Length + ".");
            return result;
        }
    }
}
