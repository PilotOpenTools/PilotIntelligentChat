using System;
using System.Globalization;
using System.Threading;

namespace PilotIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Язык клиента Pilot для режима чата «как в Pilot». Тема оформления клиента Pilot (Ascon.Pilot.Theme) берёт язык из
    /// <c>CultureInfo.CurrentUICulture</c> потока интерфейса, поэтому чат читает ту же культуру. Отдельного вызова «язык клиента»
    /// в Pilot SDK нет. Если клиент свою культуру не задаёт, это язык Windows: чат ведёт себя так же, как без хозяина.
    /// </summary>
    internal static class PilotLanguage
    {
        private static string _last;

        /// <summary>Последняя прочитанная культура: первое чтение происходит, пока чат ещё создаётся и писать в журнал нечем, поэтому хозяин пишет её после создания.</summary>
        public static string Last => _last;

        /// <summary>
        /// Название культуры интерфейса клиента («ru-RU», «en-US») или null, если прочитать не удалось.
        /// Читает культуру потока интерфейса, а не вызывающего: чат создаётся в потоке MEF, у которого своя культура по умолчанию.
        /// </summary>
        /// <param name="uiThread">Поток интерфейса клиента (поток его Dispatcher).</param>
        /// <param name="onChange">Вызывается с названием культуры, когда оно изменилось с прошлого раза (для журнала).</param>
        public static string Current(Thread uiThread, Action<string> onChange = null)
        {
            string name;
            try
            {
                name = (uiThread ?? Thread.CurrentThread).CurrentUICulture.Name;
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is CultureNotFoundException || ex is ThreadStateException)
            {
                return null;
            }
            if (!string.Equals(name, _last, StringComparison.Ordinal))
            {
                _last = name;
                onChange?.Invoke(name);
            }
            return name;
        }
    }
}
