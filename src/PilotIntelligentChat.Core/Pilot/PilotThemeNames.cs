using System;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>Имена тем клиента Pilot (<c>Ascon.Pilot.Themes.ThemeNames</c>): Jedi светлая, Sith тёмная.</summary>
    public static class PilotThemeNames
    {
        /// <summary>true тёмная, false светлая, null неизвестное имя.</summary>
        public static bool? IsDark(string name)
        {
            if (string.Equals(name, "Sith", StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(name, "Jedi", StringComparison.OrdinalIgnoreCase))
                return false;
            return null;
        }
    }
}
