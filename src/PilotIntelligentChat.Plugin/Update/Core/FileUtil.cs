// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace PilotIntelligentChat.Update
{
    internal static class FileUtil
    {
        /// <summary>Запись через временный файл: параллельный клиент Pilot (общая папка LocalAppData) не прочитает половину файла.</summary>
        public static void WriteAllTextAtomic(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            try
            {
                // Файл общий для всех клиентов Pilot на ПК: пока соседний клиент (или антивирус) держит его открытым,
                // подмена не удаётся, поэтому пробуем несколько раз с короткой паузой.
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        if (File.Exists(path))
                            File.Replace(temp, path, null);
                        else
                            File.Move(temp, path);
                        return;
                    }
                    catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < ReplaceAttempts)
                    {
                        System.Threading.Thread.Sleep(ReplacePause);
                    }
                }
            }
            catch
            {
                try { File.Delete(temp); } catch (IOException ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); } catch (UnauthorizedAccessException ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
                throw;
            }
        }

        private const int ReplaceAttempts = 5;
        private const int ReplacePause = 80;

        /// <summary>Читает файл так, чтобы не мешать соседнему клиенту его подменить (FileShare.Delete).</summary>
        public static string ReadAllTextShared(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                return reader.ReadToEnd();
        }

        /// <summary>
        /// Путь в том регистре, в котором он лежит на диске (клиент Pilot подгружает модули по пути в верхнем регистре).
        /// Только для показа пользователю; если сопоставить не удалось, возвращается исходный путь.
        /// </summary>
        public static string WithDiskCase(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
                    return path;
                var full = Path.GetFullPath(path);
                var root = Path.GetPathRoot(full);
                var result = root;
                var rest = full.Substring(root.Length).Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                    StringSplitOptions.RemoveEmptyEntries);
                foreach (var part in rest)
                {
                    string real = null;
                    foreach (var entry in Directory.EnumerateFileSystemEntries(result, part))
                    {
                        var name = Path.GetFileName(entry);
                        if (string.Equals(name, part, StringComparison.OrdinalIgnoreCase))
                        {
                            real = name;
                            if (string.Equals(name, part, StringComparison.Ordinal))
                                break;
                        }
                    }
                    // Не нашлось по имени (например, короткое имя 8.3 вроде RUNNER~1) - оставляем звено как есть.
                    result = Path.Combine(result, real ?? part);
                }
                return Path.IsPathRooted(root) && root.Length > 1 && char.IsLetter(root[0]) && root[1] == ':'
                    ? char.ToUpperInvariant(root[0]) + result.Substring(1)
                    : result;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                return path;
            }
        }

        public static string Sha256Hex(byte[] data)
        {
            using (var sha = SHA256.Create())
                return ToHex(sha.ComputeHash(data));
        }

        public static string ToHex(byte[] bytes)
        {
            var text = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes)
                text.Append(b.ToString("x2"));
            return text.ToString();
        }
    }
}
