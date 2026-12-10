using System;
using System.IO;

namespace PilotIntelligentChat.Plugin.Hosting
{
    internal static class ModulePaths
    {
        /// <summary>Папка, из которой клиент загрузил модуль. Location бывает пустым при загрузке из памяти, тогда берём CodeBase.</summary>
        public static string Directory()
        {
            var assembly = typeof(ModulePaths).Assembly;
            try
            {
                if (!string.IsNullOrEmpty(assembly.Location))
                    return Path.GetDirectoryName(assembly.Location);
            }
            catch (NotSupportedException)
            {
            }
            try
            {
                return Path.GetDirectoryName(new Uri(assembly.CodeBase).LocalPath);
            }
            catch (Exception ex) when (ex is UriFormatException || ex is NotSupportedException)
            {
                return AppDomain.CurrentDomain.BaseDirectory;
            }
        }

        /// <summary>Мост для внешних движков лежит в подпапке bridge, при ручной раскладке допускаем рядом с модулем.</summary>
        public static string Bridge()
        {
            var directory = Directory();
            var inSubfolder = Path.Combine(directory, "bridge", "pilot-chat-bridge.exe");
            return File.Exists(inSubfolder) ? inSubfolder : Path.Combine(directory, "pilot-chat-bridge.exe");
        }
    }
}
