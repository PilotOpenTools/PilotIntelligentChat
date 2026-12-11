using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using PilotIntelligentChat.Core.Pilot;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>
    /// Рисует страницу PDF картинкой PNG средствами Windows 10 (Windows.Data.Pdf): библиотек PDF в модуль не добавляется.
    /// Размер страницы приходит в единицах 1/96 дюйма, как у XPS, поэтому масштаб «пикселей на единицу страницы» значит то же самое.
    /// Все ожидания идут с ConfigureAwait(false): вызов с заблокированного потока интерфейса иначе встанет намертво.
    /// </summary>
    internal static class PdfPageRenderer
    {
        internal sealed class Rendered
        {
            public byte[] Png;
            public int Pages;
            public int PixelWidth;
            public int PixelHeight;
            public double Scale;
            public double PageWidth;
            public double PageHeight;
        }

        /// <summary>
        /// Windows.Data.Pdf считает DestinationWidth и DestinationHeight в DIP и умножает их на масштаб экрана (1,4 при 144 dpi), а не берёт пиксели.
        /// Коэффициент узнаётся по ширине настоящего PNG при первом вызове и дальше запоминается; если он разошёлся с заказом больше чем на пиксель
        /// (сменили масштаб экрана), страница рисуется ещё раз с поправкой.
        /// </summary>
        private static double _screenFactor;

        /// <summary>
        /// Страница <paramref name="page"/> (с 1) в масштабе <paramref name="scale"/>; если длинная сторона получилась бы больше
        /// <paramref name="maxSide"/> пикселей, масштаб уменьшается.
        /// </summary>
        public static async Task<Rendered> RenderAsync(byte[] pdf, int page, double scale, double maxSide)
        {
            using (var input = new InMemoryRandomAccessStream())
            {
                await input.WriteAsync(pdf.AsBuffer()).AsTask().ConfigureAwait(false);
                input.Seek(0);
                var document = await PdfDocument.LoadFromStreamAsync(input).AsTask().ConfigureAwait(false);
                var pages = (int)document.PageCount;
                if (page < 1 || page > pages)
                    throw new PilotToolException("В PDF страниц: " + pages + ", запрошена " + page + ".");

                using (var pdfPage = document.GetPage((uint)(page - 1)))
                {
                    var width = pdfPage.Size.Width;
                    var height = pdfPage.Size.Height;
                    var effective = Math.Min(scale, maxSide / Math.Max(Math.Max(width, height), 1));
                    var targetWidth = Math.Max(1, Math.Round(width * effective));
                    var targetHeight = Math.Max(1, Math.Round(height * effective));

                    if (_screenFactor <= 0)
                    {
                        var probe = await RenderRawAsync(pdfPage, 100, Math.Max(1, Math.Round(100 * height / Math.Max(width, 1)))).ConfigureAwait(false);
                        _screenFactor = Math.Max(0.25, Math.Min(8, PngWidth(probe) / 100.0));
                    }

                    var png = await RenderRawAsync(pdfPage, targetWidth / _screenFactor, targetHeight / _screenFactor).ConfigureAwait(false);
                    var actual = PngWidth(png);
                    if (Math.Abs(actual - targetWidth) > 1)
                    {
                        _screenFactor = Math.Max(0.25, Math.Min(8, _screenFactor * actual / targetWidth));
                        png = await RenderRawAsync(pdfPage, targetWidth / _screenFactor, targetHeight / _screenFactor).ConfigureAwait(false);
                        actual = PngWidth(png);
                    }

                    return new Rendered
                    {
                        Png = png,
                        Pages = pages,
                        PixelWidth = (int)actual,
                        PixelHeight = (int)PngHeight(png),
                        Scale = actual / Math.Max(width, 1),
                        PageWidth = width,
                        PageHeight = height,
                    };
                }
            }
        }

        private static async Task<byte[]> RenderRawAsync(PdfPage pdfPage, double widthDip, double heightDip)
        {
            using (var output = new InMemoryRandomAccessStream())
            {
                var options = new PdfPageRenderOptions
                {
                    DestinationWidth = (uint)Math.Max(1, Math.Round(widthDip)),
                    DestinationHeight = (uint)Math.Max(1, Math.Round(heightDip)),
                    BitmapEncoderId = BitmapEncoder.PngEncoderId,
                };
                await pdfPage.RenderToStreamAsync(output, options).AsTask().ConfigureAwait(false);
                using (var png = new MemoryStream())
                using (var read = output.AsStreamForRead())
                {
                    read.Seek(0, SeekOrigin.Begin);
                    await read.CopyToAsync(png).ConfigureAwait(false);
                    return png.ToArray();
                }
            }
        }

        // Размеры берём из заголовка IHDR настоящего PNG: заказанные значения от фактических отличаются.
        private static uint PngWidth(byte[] png) => (uint)(png[16] << 24 | png[17] << 16 | png[18] << 8 | png[19]);

        private static uint PngHeight(byte[] png) => (uint)(png[20] << 24 | png[21] << 16 | png[22] << 8 | png[23]);
    }
}
