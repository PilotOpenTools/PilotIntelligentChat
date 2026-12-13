using System;
using System.Collections.Generic;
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

        /// <summary>Размеры страниц PDF в единицах 1/96 дюйма (для замечаний). Сбой загрузки PdfPig даёт понятную <see cref="InvalidDataException"/>.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static List<XpsPageSize> Pages(byte[] bytes)
        {
            try
            {
                return PdfGeometry.Pages(bytes);
            }
            catch (Exception ex) when (IsLoadFailure(ex))
            {
                throw LoadFailure(ex);
            }
        }

        /// <summary>Слова страниц PDF с координатами (для поиска фразы в замечаниях).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static List<XpsTextBlock> Blocks(byte[] bytes)
        {
            try
            {
                return PdfGeometry.Blocks(bytes);
            }
            catch (Exception ex) when (IsLoadFailure(ex))
            {
                throw LoadFailure(ex);
            }
        }

        private static bool IsLoadFailure(Exception ex) =>
            ex is FileNotFoundException || ex is FileLoadException || ex is BadImageFormatException || ex is TypeLoadException || ex is MissingMethodException || ex is TypeInitializationException;

        private static InvalidDataException LoadFailure(Exception ex) =>
            new InvalidDataException("Библиотека чтения PDF не загрузилась в этом клиенте (" + ex.GetType().Name + "): " + ex.Message);

        // Без встраивания: типы PdfPig должны подгружаться внутри PdfTextReader.Read, под этим try, а не при компиляции этого метода.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static DocumentContent Read(byte[] bytes)
        {
            try
            {
                return PdfTextReader.Read(bytes);
            }
            catch (Exception ex) when (IsLoadFailure(ex))
            {
                throw new InvalidDataException(LoadFailure(ex).Message + " Страницу можно посмотреть через get_page_image.");
            }
        }
    }
}
