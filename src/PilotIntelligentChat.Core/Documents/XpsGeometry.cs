using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace PilotIntelligentChat.Core.Documents
{
    /// <summary>Размер страницы XPS или PDF в единицах WPF (1/96 дюйма): так же считает рендер страницы и так же задаются координаты замечаний.</summary>
    public sealed class XpsPageSize
    {
        public int Number { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }

        /// <summary>У страницы PDF задан поворот (/Rotate): как клиент кладёт на неё замечания, не проверено, поэтому они не рисуются.</summary>
        public bool Rotated { get; set; }
    }

    /// <summary>Размеры страниц XPS без WPF: из атрибутов Width и Height корня FixedPage.</summary>
    public static class XpsGeometry
    {
        /// <summary>Страницы по порядку, номера с 1. Бросает <see cref="InvalidDataException"/>, если это не XPS или у страницы нет размера.</summary>
        public static List<XpsPageSize> Pages(byte[] xps)
        {
            var sizes = new List<XpsPageSize>();
            foreach (var page in XpsPackage.Pages(xps))
            {
                var width = Number(page.Document.Root?.Attribute("Width")?.Value);
                var height = Number(page.Document.Root?.Attribute("Height")?.Value);
                if (width <= 0 || height <= 0)
                    throw new InvalidDataException("Страница " + (sizes.Count + 1) + ": у FixedPage нет корректных Width и Height.");
                sizes.Add(new XpsPageSize { Number = sizes.Count + 1, Width = width, Height = height });
            }
            return sizes;
        }

        internal static double Number(string text) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }
}
