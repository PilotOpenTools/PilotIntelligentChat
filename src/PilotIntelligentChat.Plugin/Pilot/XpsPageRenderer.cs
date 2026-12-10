using System;
using System.IO;
using System.IO.Packaging;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Xps.Packaging;

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>Рисует одну страницу XPS картинкой PNG средствами WPF: только поток интерфейса клиента, лишних библиотек нет.</summary>
    internal static class XpsPageRenderer
    {
        internal sealed class Rendered
        {
            public byte[] Png;
            public int PixelWidth;
            public int PixelHeight;
        }

        /// <summary>Страница с индексом <paramref name="index"/> (с 0) в масштабе <paramref name="scale"/> пикселей на единицу WPF (1/96 дюйма), на белом фоне.</summary>
        public static Rendered Render(byte[] xps, int index, double scale)
        {
            using (var stream = new MemoryStream(xps, false))
            {
                var package = Package.Open(stream, FileMode.Open, FileAccess.Read);
                var uri = new Uri("memorystream://pilotchat/" + Guid.NewGuid().ToString("N") + ".xps");
                PackageStore.AddPackage(uri, package);
                try
                {
                    var document = new XpsDocument(package, CompressionOption.NotCompressed, uri.AbsoluteUri);
                    var sequence = document.GetFixedDocumentSequence();
                    var paginator = sequence.DocumentPaginator;
                    using (var page = paginator.GetPage(index))
                    {
                        var size = page.Size;
                        var width = Math.Max(1, (int)Math.Ceiling(size.Width * scale));
                        var height = Math.Max(1, (int)Math.Ceiling(size.Height * scale));
                        var visual = new DrawingVisual();
                        using (var context = visual.RenderOpen())
                        {
                            context.PushTransform(new ScaleTransform(scale, scale));
                            context.DrawRectangle(Brushes.White, null, new Rect(size));
                            context.DrawRectangle(new VisualBrush(page.Visual), null, new Rect(size));
                        }

                        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(visual);
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using (var output = new MemoryStream())
                        {
                            encoder.Save(output);
                            return new Rendered { Png = output.ToArray(), PixelWidth = width, PixelHeight = height };
                        }
                    }
                }
                finally
                {
                    PackageStore.RemovePackage(uri);
                    package.Close();
                }
            }
        }
    }
}
