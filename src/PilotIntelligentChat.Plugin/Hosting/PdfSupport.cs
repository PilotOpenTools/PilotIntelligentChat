using System;
using System.IO;
using System.Runtime.CompilerServices;
using PilotIntelligentChat.Core.Documents;
using PilotIntelligentChat.Pdf;

namespace PilotIntelligentChat.Plugin.Hosting
{
    /// <summary>Подключает чтение PDF: сначала загрузчик вшитых сборок, потом PdfPig. Если библиотека не загрузилась, инструменты скажут об этом понятно.</summary>
    internal static class PdfSupport
    {
        /// <param name="trace">Вызывается, когда клиент не нашёл сборку сам и она взята из ресурсов модуля (имя и версия): в журнале видно, что PdfPig загружена.</param>
        public static void Install(Action<string, string> trace = null)
        {
            EmbeddedLibraries.Install(trace);
            DocumentReader.PdfReader = Read;
        }

        // Без встраивания: типы PdfPig должны подгружаться внутри PdfTextReader.Read, под этим try, а не при компиляции этого метода.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static DocumentContent Read(byte[] bytes)
        {
            try
            {
                return PdfTextReader.Read(bytes);
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is FileLoadException || ex is BadImageFormatException || ex is TypeLoadException || ex is MissingMethodException || ex is TypeInitializationException)
            {
                throw new InvalidDataException("Библиотека чтения PDF не загрузилась в этом клиенте (" + ex.GetType().Name + "): " + ex.Message + " Страницу можно посмотреть через get_page_image.");
            }
        }
    }
}
