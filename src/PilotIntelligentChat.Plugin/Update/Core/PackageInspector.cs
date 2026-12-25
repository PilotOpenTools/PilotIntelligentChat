// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;

namespace PilotIntelligentChat.Update
{
    /// <summary>Проверенный zip модуля. <see cref="Zip"/> - ровно те байты, что скачаны (на сервер уходит файл релиза без пересборки).</summary>
    internal sealed class PackageInfo
    {
        public byte[] Zip { get; set; }
        public string Sha256 { get; set; }
        public Version Version { get; set; }
        public string Product { get; set; }
        public string FileName { get; set; }
        public int Entries { get; set; }
        public long UnpackedBytes { get; set; }
    }

    /// <summary>
    /// Проверка zip модуля до установки: что это именно PilotIntelligentChat нужной версии и архив безопасен для распаковки.
    /// Сборка не загружается в процесс: версия и продукт читаются из файла.
    /// </summary>
    internal static class PackageInspector
    {
        public const string MainAssembly = "PilotIntelligentChat.ext2.dll";
        public const string MainAssemblyName = "PilotIntelligentChat.ext2";
        public const string ProductName = "PilotIntelligentChat";
        public const int MaxEntries = 500;
        public const long MaxEntryBytes = 128L * 1024 * 1024;
        public const long MaxUnpackedBytes = 256L * 1024 * 1024;

        private static readonly string[] ReservedNames =
            { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
              "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

        /// <param name="expected">Версия, которую обещает релиз; null - не сверять.</param>
        /// <param name="tempDir">Куда на время положить главную сборку для чтения версии.</param>
        public static PackageInfo Inspect(byte[] zip, string fileName, Version expected, string tempDir)
        {
            if (zip == null || zip.Length == 0)
                throw new InvalidDataException($"Файл {fileName} пуст.");
            if (zip.LongLength > ReleaseParser.MaxAssetBytes)
                throw new InvalidDataException($"Файл {fileName} больше {ModuleVersion.FormatSize(ReleaseParser.MaxAssetBytes)}.");

            ZipArchive archive;
            try
            {
                archive = new ZipArchive(new MemoryStream(zip, writable: false), ZipArchiveMode.Read);
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException($"{fileName} - не zip-архив: {ex.Message}", ex);
            }

            using (archive)
            {
                var files = ListFiles(archive, fileName);
                var main = files.FirstOrDefault(f => string.Equals(f.Path, MainAssembly, StringComparison.OrdinalIgnoreCase));
                if (main.Entry == null)
                    throw new InvalidDataException($"В корне архива {fileName} нет {MainAssembly}: это не модуль PilotIntelligentChat.");
                if (files.Any(f => f.Path.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException($"В архиве {fileName} лежат файлы .pdb: такие релизы не публикуются.");

                var info = new PackageInfo
                {
                    Zip = zip,
                    Sha256 = FileUtil.Sha256Hex(zip),
                    FileName = fileName,
                    Entries = files.Count,
                    UnpackedBytes = files.Sum(f => f.Entry.Length),
                };
                ReadMainAssembly(main.Entry, tempDir, info);

                if (info.Product != null && !string.Equals(info.Product, ProductName, StringComparison.Ordinal))
                    throw new InvalidDataException($"{MainAssembly} в архиве {fileName} принадлежит продукту «{info.Product}», а не {ProductName}.");
                if (expected != null && ModuleVersion.Compare(info.Version, expected) != 0)
                    throw new InvalidDataException($"В архиве {fileName} сборка версии {ModuleVersion.Display(info.Version)}, а релиз обещает {ModuleVersion.Display(expected)}.");
                foreach (var dependency in new[] { "PilotIntelligentChat.Jint.dll", "PilotIntelligentChat.Acornima.dll", "bridge/nic-bridge.exe",
                    "bridge/nic-bridge.exe.config", "bridge/Newtonsoft.Json.dll" })
                    if (!files.Any(item => string.Equals(item.Path, dependency, StringComparison.OrdinalIgnoreCase) && item.Entry.Length > 0))
                        throw new InvalidDataException($"В архиве нет обязательного файла {dependency}.");
                return info;
            }
        }

        /// <summary>Записи-файлы архива с проверенными относительными путями (записи-папки пропускаются).</summary>
        internal static List<(ZipArchiveEntry Entry, string Path)> ListFiles(ZipArchive archive, string fileName)
        {
            if (archive.Entries.Count > MaxEntries)
                throw new InvalidDataException($"В архиве {fileName} больше {MaxEntries} записей.");

            var result = new List<(ZipArchiveEntry, string)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (var entry in archive.Entries)
            {
                var path = SafeRelativePath(entry.FullName);
                if (path == null)
                    continue;
                if (!seen.Add(path))
                    throw new InvalidDataException($"В архиве {fileName} две записи с одним именем: {path}.");
                if (entry.Length > MaxEntryBytes)
                    throw new InvalidDataException($"Запись {path} в архиве {fileName} распаковывается больше чем в {ModuleVersion.FormatSize(MaxEntryBytes)}.");
                total += entry.Length;
                if (total > MaxUnpackedBytes)
                    throw new InvalidDataException($"Архив {fileName} распаковывается больше чем в {ModuleVersion.FormatSize(MaxUnpackedBytes)}.");
                result.Add((entry, path));
            }
            return result;
        }

        /// <summary>
        /// Относительный путь записи с «/» вместо «\» (PowerShell 5.1 пишет в zip обратные слэши); null для записи-папки.
        /// Выход из папки назначения (<c>..</c>, абсолютный путь, диск, имена устройств Windows) - ошибка.
        /// </summary>
        internal static string SafeRelativePath(string entryName)
        {
            var name = (entryName ?? "").Replace('\\', '/');
            if (name.Length == 0)
                throw new InvalidDataException("В архиве запись без имени.");
            if (name.EndsWith("/", StringComparison.Ordinal))
                return null;

            var parts = name.Split('/');
            foreach (var part in parts)
            {
                if (part.Length == 0 || part == "." || part == ".." || part.IndexOf(':') >= 0 ||
                    part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal) ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.IndexOfAny(new[] { '*', '?', '"', '<', '>', '|' }) >= 0)
                    throw new InvalidDataException($"Недопустимое имя записи в архиве: {entryName}");
                var stem = part.Split('.')[0].ToUpperInvariant();
                if (ReservedNames.Contains(stem))
                    throw new InvalidDataException($"Недопустимое имя записи в архиве: {entryName}");
            }
            return string.Join("/", parts);
        }

        private static void ReadMainAssembly(ZipArchiveEntry entry, string tempDir, PackageInfo info)
        {
            Directory.CreateDirectory(tempDir);
            var path = System.IO.Path.Combine(tempDir, Guid.NewGuid().ToString("N") + ".dll");
            try
            {
                CopyBounded(entry, path);
                AssemblyName name;
                try
                {
                    name = AssemblyName.GetAssemblyName(path);
                }
                catch (BadImageFormatException ex)
                {
                    throw new InvalidDataException($"{MainAssembly} не .NET-сборка: {ex.Message}", ex);
                }

                if (!string.Equals(name.Name, MainAssemblyName, StringComparison.Ordinal))
                    throw new InvalidDataException($"{MainAssembly} содержит сборку {name.Name}, а не {MainAssemblyName}.");
                if (name.Version == null)
                    throw new InvalidDataException($"У сборки в {MainAssembly} нет версии.");
                info.Version = ModuleVersion.Normalize(name.Version);

                var product = FileVersionInfo.GetVersionInfo(path).ProductName;
                info.Product = string.IsNullOrWhiteSpace(product) ? null : product.Trim();
            }
            finally
            {
                try { File.Delete(path); } catch (IOException ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); } catch (UnauthorizedAccessException ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
            }
        }

        /// <summary>Копирует запись на диск, не веря заявленному в архиве размеру: лишние байты обрывают распаковку.</summary>
        internal static void CopyBounded(ZipArchiveEntry entry, string path)
        {
            using (var source = entry.Open())
            using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                long written = 0;
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    written += read;
                    if (written > MaxEntryBytes || written > entry.Length)
                        throw new InvalidDataException($"Запись {entry.FullName} длиннее, чем заявлено в архиве.");
                    target.Write(buffer, 0, read);
                }
            }
        }
    }
}
