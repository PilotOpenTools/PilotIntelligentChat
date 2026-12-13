using System;
using System.Collections.Generic;
using System.Linq;
using Ascon.Pilot.Common.Annotations;
using Ascon.Pilot.DataClasses.Markups;

namespace PilotIntelligentChat.Markup
{
    /// <summary>Одна фигура замечания, прочитанная из атрибута markups.</summary>
    public sealed class MarkupShapeInfo
    {
        /// <summary>Страница с 1.</summary>
        public int Page { get; set; }

        public string Subtype { get; set; }
        public string Color { get; set; }
        public double StrokeWidth { get; set; }

        /// <summary>Границы в DIP страницы (сверху вниз, начало слева сверху); пусто, если высота страницы неизвестна.</summary>
        public double? X { get; set; }

        public double? Y { get; set; }
        public double? Width { get; set; }
        public double? Height { get; set; }
    }

    public sealed class MarkupDescription
    {
        public List<MarkupShapeInfo> Shapes { get; } = new List<MarkupShapeInfo>();

        /// <summary>Версия разметки совпадает с текущим файлом документа (иначе показана последняя).</summary>
        public bool IsCurrent { get; set; }
    }

    /// <summary>Упаковка и разбор байтов атрибута markups замечания.</summary>
    public static class MarkupCodec
    {
        private const double DipPerPt = 96.0 / 72.0;

        /// <summary>Байты атрибута markups для новой версии разметки. <paramref name="versionTicks"/>: ticks времени файла (UTC), к которому относится замечание.</summary>
        public static byte[] Pack(long versionTicks, IEnumerable<Ascon.Pilot.DataClasses.Markups.Markup> markups)
        {
            var collection = new MarkupCollection();
            collection.AddOrReplace(new MarkupVersion(versionTicks, markups));
            return MarkupSerializer.Serialize(collection);
        }

        /// <summary>
        /// Разбор атрибута markups. <paramref name="pageHeightDip"/> возвращает высоту страницы (с 1) в DIP; без неё границы не считаются.
        /// Бросает исключение, если байты не разбираются: вызывающий решает, как это показать.
        /// </summary>
        /// <summary>
        /// Отпечаток замечания для поиска повторов: текст (без лишних пробелов) и фигуры (вид, страница, цвет, границы с точностью 0.1 DIP).
        /// Два замечания с одним отпечатком выглядят в клиенте одинаково. Бросает исключение, если байты не разбираются.
        /// </summary>
        public static string Signature(byte[] bytes, long currentVersionTicks, Func<int, double?> pageHeightDip, string comment)
        {
            var description = Describe(bytes, currentVersionTicks, pageHeightDip);
            string N(double? value) => value == null ? "" : value.Value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);
            var shapes = description.Shapes.Select(s => string.Join(",", s.Subtype, s.Page, s.Color, N(s.X), N(s.Y), N(s.Width), N(s.Height)));
            var text = string.Join(" ", (comment ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            return text + "\n" + string.Join(";", shapes);
        }

        public static MarkupDescription Describe(byte[] bytes, long currentVersionTicks, Func<int, double?> pageHeightDip)
        {
            var collection = MarkupSerializer.Deserialize(bytes);
            var current = collection.GetVersion(currentVersionTicks);
            var version = current ?? collection.GetLatestVersion();
            var description = new MarkupDescription { IsCurrent = current != null };
            if (version == null)
                return description;

            foreach (var markup in version.Markups)
            {
                var info = new MarkupShapeInfo
                {
                    Page = markup.Page,
                    Subtype = markup.ToCompact().Subtype.ToString(),
                    Color = MarkupBuilder.FormatColor(markup.Style.ColorRgb ?? 0),
                    StrokeWidth = markup.Style.StrokeWidth ?? 0,
                };
                var height = pageHeightDip?.Invoke(markup.Page);
                var points = MarkupBuilder.Outline(markup).ToList();
                if (height != null && points.Count > 0)
                {
                    var xs = points.Select(p => p.X * DipPerPt).ToList();
                    var ys = points.Select(p => height.Value - p.Y * DipPerPt).ToList();
                    info.X = xs.Min();
                    info.Y = ys.Min();
                    info.Width = xs.Max() - xs.Min();
                    info.Height = ys.Max() - ys.Min();
                }
                description.Shapes.Add(info);
            }
            return description;
        }
    }
}
