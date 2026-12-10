using System;
using Ascon.Pilot.SDK;
using PilotIntelligentChat.Core.Pilot;

namespace PilotIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Тема клиента Pilot для режима чата «как в Pilot». Клиент сообщает её через <see cref="IPilotDialogService.Theme"/>:
    /// Jedi светлая, Sith тёмная. Windows тут ни при чём: у Pilot своя настройка оформления.
    /// </summary>
    internal static class PilotTheme
    {
        /// <summary>true тёмная, false светлая, null неизвестна (служба недоступна или тема с незнакомым именем).</summary>
        /// <param name="onChange">Вызывается с именем темы, когда оно изменилось с прошлого раза (для журнала).</param>
        public static bool? PrefersDark(IPilotDialogService dialogs, Action<string> onChange = null)
        {
            if (dialogs == null)
                return null;
            string name;
            try
            {
                name = dialogs.Theme.ToString();
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is NullReferenceException || ex is TypeLoadException || ex is System.IO.IOException)
            {
                return null;
            }
            if (!string.Equals(name, _last, StringComparison.Ordinal))
            {
                _last = name;
                onChange?.Invoke(name);
            }
            return PilotThemeNames.IsDark(name);
        }

        private static string _last;
    }
}
