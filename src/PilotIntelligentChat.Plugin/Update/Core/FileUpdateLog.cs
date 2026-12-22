// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.IO;
using System.Text;

namespace PilotIntelligentChat.Update
{
    /// <summary>
    /// Журнал обновлений <c>%LocalAppData%\PilotIntelligentChat\update.log</c>: что проверялось, что выбрано, чем кончилось.
    /// Пароли, токены и данные базы сюда не попадают. Файл не растёт больше ~256 КБ.
    /// </summary>
    internal sealed class FileUpdateLog : IUpdateLog
    {
        private const long MaxBytes = 256 * 1024;
        private readonly string _path;
        private readonly object _sync = new object();

        public FileUpdateLog(string path) => _path = path;

        public void Info(string message) => Write("INFO", message, null);

        public void Warn(string message, Exception exception = null) => Write("WARN", message, exception);

        private void Write(string level, string message, Exception exception)
        {
            try
            {
                lock (_sync)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_path));
                    if (File.Exists(_path) && new FileInfo(_path).Length > MaxBytes)
                        Trim();
                    var text = new StringBuilder()
                        .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append(' ').Append(level).Append(' ').Append(message);
                    if (exception != null)
                        text.Append(" | ").Append(exception.GetType().Name).Append(": ").Append(exception.Message);
                    text.AppendLine();
                    File.AppendAllText(_path, text.ToString(), new UTF8Encoding(false));
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
        }

        private void Trim()
        {
            var lines = File.ReadAllLines(_path);
            var keep = new string[lines.Length / 2];
            Array.Copy(lines, lines.Length - keep.Length, keep, 0, keep.Length);
            File.WriteAllLines(_path, keep, new UTF8Encoding(false));
        }
    }
}
