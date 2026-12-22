// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace PilotIntelligentChat.Update
{
    /// <summary>
    /// Обновление файлов модуля в папке <c>Development\PilotIntelligentChat</c> пользователя. Клиент Pilot держит загруженные dll
    /// открытыми: Windows не даёт их перезаписать или удалить, но даёт переименовать. Поэтому каждый занятый файл
    /// переименовывается в <c>*.pic-old</c>, на его место ложится новый, а <c>*.pic-old</c> убираются при следующем
    /// запуске. Любая ошибка в середине откатывает уже сделанное. Распаковка идёт не в Development (Pilot загрузил
    /// бы второй модуль из соседней папки), а в рабочую папку вне неё.
    /// </summary>
    internal sealed class StandaloneInstaller
    {
        public const string BackupSuffix = ".pic-old";

        private readonly string _target;
        private readonly string _workRoot;

        public StandaloneInstaller(string targetDir, string workRoot)
        {
            _target = targetDir;
            _workRoot = workRoot;
        }

        /// <summary>В папку можно записывать (проверяется созданием и удалением файла).</summary>
        public static bool IsWritable(string directory, out string problem)
        {
            problem = null;
            var probe = Path.Combine(directory, ".pic-write-" + Guid.NewGuid().ToString("N"));
            try
            {
                EnsurePlainDirectory(directory);
                using (File.Open(probe, FileMode.CreateNew, FileAccess.Write)) { }
                File.Delete(probe);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Текст исключения содержит полный путь и имя временного файла, а путь сообщение и так назовёт само.
                problem = ex is UnauthorizedAccessException
                    ? "доступ запрещён"
                    : ex.Message.Replace(probe, "проверочный файл").Replace(directory, "папку").Trim();
                return false;
            }
        }

        /// <summary>Версия сборки, лежащей сейчас в папке (то, что запустится после перезапуска Pilot); null - не прочитать.</summary>
        public static Version InstalledVersion(string directory)
        {
            try
            {
                var path = Path.Combine(directory, PackageInspector.MainAssembly);
                return File.Exists(path)
                    ? ModuleVersion.Normalize(System.Reflection.AssemblyName.GetAssemblyName(path).Version)
                    : null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is BadImageFormatException)
            {
                return null;
            }
        }

        /// <summary>Распаковывает проверенный zip и подменяет файлы. Возвращает число заменённых файлов.</summary>
        public int Apply(byte[] zip, string fileName)
        {
            if (!Directory.Exists(_target))
                throw new DirectoryNotFoundException($"Папки модуля нет: {_target}");

            EnsurePlainDirectory(_target);
            CleanUp(_target);
            var staging = Path.Combine(_workRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                var fresh = Extract(zip, fileName, staging);
                return Swap(fresh, staging);
            }
            finally
            {
                TryDeleteTree(staging);
            }
        }

        private static List<string> Extract(byte[] zip, string fileName, string staging)
        {
            var extracted = new List<string>();
            using (var archive = new ZipArchive(new MemoryStream(zip, writable: false), ZipArchiveMode.Read))
            {
                foreach (var file in PackageInspector.ListFiles(archive, fileName))
                {
                    var relative = file.Path.Replace('/', Path.DirectorySeparatorChar);
                    var destination = Path.GetFullPath(Path.Combine(staging, relative));
                    if (!destination.StartsWith(Path.GetFullPath(staging) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Запись {file.Path} выходит за папку распаковки.");
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    PackageInspector.CopyBounded(file.Entry, destination);
                    extracted.Add(relative);
                }
            }
            return extracted;
        }

        private int Swap(List<string> relativePaths, string staging)
        {
            var movedAside = new List<KeyValuePair<string, string>>(); // файл -> его копия *.pic-old
            var placed = new List<string>();
            try
            {
                foreach (var relative in relativePaths)
                {
                    var destination = Path.Combine(_target, relative);
                    var parent = Path.GetDirectoryName(destination);
                    EnsurePlainDirectory(parent);
                    Directory.CreateDirectory(parent);
                    if (File.Exists(destination))
                    {
                        var backup = FreeBackupName(destination);
                        File.Move(destination, backup);
                        movedAside.Add(new KeyValuePair<string, string>(destination, backup));
                    }

                    File.Move(Path.Combine(staging, relative), destination);
                    placed.Add(destination);
                }

                return movedAside.Count;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                try { Rollback(placed, movedAside); }
                catch (Exception failure)
                {
                    throw new IOException("Не удалось полностью восстановить папку модуля. Сохраните файлы .pic-old для восстановления.",
                        new AggregateException(ex, failure));
                }
                throw new IOException($"Не удалось заменить файлы модуля в {_target}: {ex.Message} Прежняя версия возвращена на место.", ex);
            }
        }

        private static void Rollback(List<string> placed, List<KeyValuePair<string, string>> movedAside)
        {
            var failures = new List<Exception>();
            foreach (var path in Enumerable.Reverse(placed))
                try { File.Delete(path); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { failures.Add(ex); }
            foreach (var pair in Enumerable.Reverse(movedAside))
                try { File.Move(pair.Value, pair.Key); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { failures.Add(ex); }
            if (failures.Count != 0) throw new AggregateException(failures);
        }

        private static void EnsurePlainDirectory(string directory)
        {
            for (var dir = new DirectoryInfo(directory); dir != null; dir = dir.Parent)
                if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Путь модуля содержит ссылку. Используйте PilotLauncher.");
        }

        private static IEnumerable<string> Backups(string directory)
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) yield break;
            foreach (var file in Directory.EnumerateFiles(directory, "*" + BackupSuffix + "*")) yield return file;
            foreach (var child in Directory.EnumerateDirectories(directory))
                foreach (var file in Backups(child)) yield return file;
        }

        /// <summary>Свободное имя для копии: прошлая копия могла остаться занятой (клиент ещё не перезапускали).</summary>
        private static string FreeBackupName(string path)
        {
            var candidate = path + BackupSuffix;
            for (var n = 2; File.Exists(candidate); n++)
            {
                try
                {
                    File.Delete(candidate);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    candidate = path + BackupSuffix + n;
                }
            }
            return candidate;
        }

        /// <summary>Убирает копии, оставшиеся от прошлого обновления. Занятые файлы остаются до следующего запуска.</summary>
        public static int CleanUp(string directory)
        {
            var removed = 0;
            try
            {
                foreach (var path in Backups(directory).ToList())
                {
                    var name = Path.GetFileName(path);
                    var at = name.LastIndexOf(BackupSuffix, StringComparison.Ordinal);
                    var tail = at < 0 ? null : name.Substring(at + BackupSuffix.Length);
                    if (tail == null || (tail.Length > 0 && !tail.All(char.IsDigit)))
                        continue;
                    try
                    {
                        File.Delete(path);
                        removed++;
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is DirectoryNotFoundException) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
            return removed;
        }

        private static void TryDeleteTree(string path)
        {
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
        }
    }
}
