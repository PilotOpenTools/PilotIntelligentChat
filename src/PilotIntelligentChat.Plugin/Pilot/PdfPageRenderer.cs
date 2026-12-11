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
                using (var output = new InMemoryRandomAccessStream())
                {
                    var width = pdfPage.Size.Width;
                    var height = pdfPage.Size.Height;
                    var effective = Math.Min(scale, maxSide / Math.Max(Math.Max(width, height), 1));
                    var options = new PdfPageRenderOptions
                    {
                        DestinationWidth = (uint)Math.Max(1, Math.Round(width * effective)),
                        DestinationHeight = (uint)Math.Max(1, Math.Round(height * effective)),
                        BitmapEncoderId = BitmapEncoder.PngEncoderId,
                    };
                    await pdfPage.RenderToStreamAsync(output, options).AsTask().ConfigureAwait(false);

                    using (var png = new MemoryStream())
                    using (var read = output.AsStreamForRead())
                    {
                        read.Seek(0, SeekOrigin.Begin);
                        await read.CopyToAsync(png).ConfigureAwait(false);
                        return new Rendered
                        {
                            Png = png.ToArray(),
                            Pages = pages,
                            PixelWidth = (int)options.DestinationWidth,
                            PixelHeight = (int)options.DestinationHeight,
                            Scale = effective,
                            PageWidth = width,
                            PageHeight = height,
                        };
                    }
                }
            }
        }
    }
}
