// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.IO;

namespace PilotIntelligentChat.Update
{
    internal enum InstallKind
    {
        /// <summary>Откуда загружен модуль, понять нельзя (тест-хост, своя папка): не обновляем.</summary>
        Unknown,

        /// <summary>
        /// Модуль с сервера Pilot: клиент скачал его при старте в <c>...\Databases\{база}\{версия клиента}\Plugins\{id файла}</c>.
        /// Обновить его можно только на сервере.
        /// </summary>
        Server,

        /// <summary>Папка <c>Development\PilotIntelligentChat</c> пользователя: обновляются файлы в ней.</summary>
        Standalone,

        /// <summary>Папка в <c>Development</c> - ссылка (junction/symlink): так ставит PilotLauncher, одна копия на все версии Pilot.</summary>
        Link,

        /// <summary>Отладочная сборка (Debug): её копирует в Development сама сборка проекта, перезаписывать нельзя.</summary>
        DebugBuild,
    }

    internal sealed class InstallInfo
    {
        public InstallKind Kind { get; set; }

        /// <summary>Папка, из которой загружен модуль.</summary>
        public string Directory { get; set; }

        /// <summary>Для <see cref="InstallKind.Server"/>: Id файла модуля на сервере (имя папки в Plugins).</summary>
        public Guid FileId { get; set; }
    }

    /// <summary>Как установлен запущенный модуль - по пути, откуда клиент загрузил сборку.</summary>
    internal static class InstallLocator
    {
        /// <param name="assemblyLocation"><c>Assembly.Location</c> модуля.</param>
        /// <param name="isDebugBuild">Сборка собрана с отключённой оптимизацией (<c>DebuggableAttribute</c>).</param>
        /// <param name="isReparsePoint">Папка - ссылка (junction, symlink).</param>
        public static InstallInfo Classify(string assemblyLocation, bool isDebugBuild, Func<string, bool> isReparsePoint)
        {
            var info = new InstallInfo { Kind = InstallKind.Unknown };
            if (string.IsNullOrWhiteSpace(assemblyLocation))
                return info;

            var directory = Path.GetDirectoryName(assemblyLocation);
            info.Directory = directory;
            if (string.IsNullOrEmpty(directory))
                return info;

            if (isDebugBuild)
            {
                info.Kind = InstallKind.DebugBuild;
                return info;
            }

            var name = Path.GetFileName(directory);
            var parent = Path.GetDirectoryName(directory);
            if (Guid.TryParse(name, out var fileId) && parent != null &&
                string.Equals(Path.GetFileName(parent), "Plugins", StringComparison.OrdinalIgnoreCase))
            {
                info.Kind = InstallKind.Server;
                info.FileId = fileId;
                return info;
            }

            // ...\Development\PilotIntelligentChat\PilotIntelligentChat.ext2.dll: Pilot ищет *.ext2.dll в любой вложенной папке Development
            var linked = false;
            var cursor = directory;
            for (var depth = 0; depth < 3 && cursor != null; depth++)
            {
                linked |= isReparsePoint != null && isReparsePoint(cursor);
                var up = Path.GetDirectoryName(cursor);
                if (up != null && string.Equals(Path.GetFileName(up), "Development", StringComparison.OrdinalIgnoreCase))
                {
                    info.Kind = linked || (isReparsePoint != null && isReparsePoint(up)) ? InstallKind.Link : InstallKind.Standalone;
                    break;
                }
                cursor = up;
            }

            return info;
        }
    }
}
