// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.Globalization;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace PilotIntelligentChat.Update
{
    /// <summary>
    /// Настройки и память обновлений в <c>%LocalAppData%\PilotIntelligentChat\update.xml</c>. Файл общий для всех клиентов Pilot на ПК
    /// (ICE, BIM, несколько баз): запись атомарная, а любая ошибка файла - не повод ронять клиент, поэтому значения
    /// остаются в памяти, а сбой записи только попадает в журнал.
    /// </summary>
    internal sealed class FileUpdateStore : IUpdateStore
    {
        private readonly string _path;
        private readonly IUpdateLog _log;
        private readonly object _sync = new object();
        private bool _autoCheck = true;
        private Version _skipped;
        private Version _notified;
        private DateTime? _next;
        private int _failures;

        /// <param name="path">null - только в памяти (отключённое обновление, тесты).</param>
        public FileUpdateStore(string path, IUpdateLog log)
        {
            _path = path;
            _log = log;
            Load();
        }

        public bool AutoCheck
        {
            get { lock (_sync) return _autoCheck; }
            set { lock (_sync) { _autoCheck = value; Save(); } }
        }

        public Version SkippedVersion
        {
            get { lock (_sync) return _skipped; }
            set { lock (_sync) { _skipped = value; Save(); } }
        }

        public Version NotifiedVersion
        {
            get { lock (_sync) return _notified; }
            set { lock (_sync) { _notified = value; Save(); } }
        }

        public DateTime? NextAutoCheckUtc
        {
            get { lock (_sync) return _next; }
            set { lock (_sync) { _next = value; Save(); } }
        }

        public int Failures
        {
            get { lock (_sync) return _failures; }
            set { lock (_sync) { _failures = Math.Max(0, value); Save(); } }
        }

        private void Load()
        {
            try
            {
                if (_path == null || !File.Exists(_path))
                    return;
                var root = XDocument.Parse(FileUtil.ReadAllTextShared(_path)).Root;
                if (root == null)
                    return;
                _autoCheck = (bool?)root.Element("AutoCheck") ?? true;
                _skipped = ReadVersion(root, "SkippedVersion");
                _notified = ReadVersion(root, "NotifiedVersion");
                var next = (string)root.Element("NextAutoCheckUtc");
                if (!string.IsNullOrEmpty(next) && DateTime.TryParse(next, CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed))
                    _next = parsed;
                _failures = (int?)root.Element("Failures") ?? 0;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is XmlException || ex is FormatException)
            {
                _log?.Warn("Не удалось прочитать настройки обновлений, действуют значения по умолчанию", ex);
            }
        }

        private static Version ReadVersion(XElement root, string name)
        {
            var text = (string)root.Element(name);
            return !string.IsNullOrWhiteSpace(text) && ModuleVersion.TryParse(text, out var version) ? version : null;
        }

        private void Save()
        {
            if (_path == null)
                return;
            try
            {
                var document = new XDocument(new XElement("PilotIntelligentChatUpdate",
                    new XElement("AutoCheck", _autoCheck),
                    new XElement("SkippedVersion", _skipped?.ToString() ?? ""),
                    new XElement("NotifiedVersion", _notified?.ToString() ?? ""),
                    new XElement("NextAutoCheckUtc", _next?.ToString("o", CultureInfo.InvariantCulture) ?? ""),
                    new XElement("Failures", _failures)));
                FileUtil.WriteAllTextAtomic(_path, document.ToString());
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _log?.Warn("Не удалось сохранить настройки обновлений", ex);
            }
        }
    }
}
