using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using NetIntelligentChat.Core.Data;

namespace PilotIntelligentChat.Core.Reports
{
    /// <summary>
    /// Рабочая копия отчёта в памяти беседы. Модель правит копию точечными операциями и сохраняет в Pilot одним действием:
    /// файл на 20-30 тысяч символов не гоняется туда-сюда, а сохранение подтверждается карточкой с проверкой и отличиями.
    /// </summary>
    public sealed class ReportDraft
    {
        private readonly List<string> _history = new List<string>();

        public ReportDraft(string id, string name, string content)
        {
            Id = id;
            Name = name;
            Content = content;
            BaseContent = content;
            Format = ReportFormats.Detect(content);
        }

        /// <summary>Формат файла: DevExpress (.repx) или FastReport (.frx). Определяется по тексту при открытии и не меняется.</summary>
        public IReportFormat Format { get; }

        public string Id { get; }

        /// <summary>Имя отчёта: объект в Pilot, образец или имя нового.</summary>
        public string Name { get; set; }

        /// <summary>Имя файла отчёта (.repx или .frx); для отчёта из Pilot оно же при сохранении (новая версия файла).</summary>
        public string FileName { get; set; }

        public string Content { get; private set; }

        /// <summary>Значение атрибута «Имена типов для построения отчёта» отчёта из Pilot на момент открытия.</summary>
        public string SourceTypes { get; set; }

        /// <summary>Что было при открытии: с этим считаются отличия.</summary>
        public string BaseContent { get; private set; }

        /// <summary>Откуда взят: object, sample.</summary>
        public string Source { get; set; }

        public string SourceName { get; set; }

        /// <summary>Объект отчёта в Pilot, из которого открыта копия.</summary>
        public Guid? ObjectId { get; set; }

        /// <summary>Файл отчёта объекта на момент открытия: при сохранении сверяется, не изменил ли его кто-то ещё.</summary>
        public Guid? FileId { get; set; }

        public int Revision { get; private set; }
        public bool CanUndo => _history.Count > 0;

        public void Set(string content)
        {
            _history.Add(Content);
            if (_history.Count > 10)
                _history.RemoveAt(0);
            Content = content;
            Revision++;
        }

        public bool Undo()
        {
            if (_history.Count == 0)
                return false;
            Content = _history[_history.Count - 1];
            _history.RemoveAt(_history.Count - 1);
            Revision++;
            return true;
        }

        /// <summary>После успешного сохранения отличия считаются от сохранённого.</summary>
        public void MarkSaved(Guid objectId, string name)
        {
            BaseContent = Content;
            ObjectId = objectId;
            FileId = null;
            Name = name;
            Source = "object";
        }
    }

    public sealed class ReportDrafts
    {
        public const int MaxDrafts = 8;
        private static readonly ConditionalWeakTable<DataSetStore, ReportDrafts> Table = new ConditionalWeakTable<DataSetStore, ReportDrafts>();
        private readonly List<ReportDraft> _drafts = new List<ReportDraft>();
        private int _counter;

        /// <summary>Рабочие копии текущей беседы; без беседы (внешний движок, тесты без области) null.</summary>
        public static ReportDrafts Current => DataSetScope.Current == null ? null : Table.GetOrCreateValue(DataSetScope.Current);

        public ReportDraft Add(string name, string content)
        {
            lock (_drafts)
            {
                if (_drafts.Count >= MaxDrafts)
                    _drafts.RemoveAt(0);
                var draft = new ReportDraft("r" + (++_counter).ToString(CultureInfo.InvariantCulture), name, content);
                _drafts.Add(draft);
                return draft;
            }
        }

        public ReportDraft Get(string id)
        {
            lock (_drafts)
            {
                var draft = _drafts.FirstOrDefault(d => string.Equals(d.Id, (id ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
                if (draft == null)
                    throw new ReportEditException("Рабочей копии «" + id + "» нет" + (_drafts.Count == 0 ? ": сначала open_report." : ". Есть: " + string.Join(", ", _drafts.Select(d => d.Id + " (" + d.Name + ")")) + "."));
                return draft;
            }
        }

        public IReadOnlyList<ReportDraft> All()
        {
            lock (_drafts)
                return _drafts.ToList();
        }
    }

    /// <summary>Отличия двух текстов отчёта для карточки подтверждения: XML и скрипт считаются отдельно, потому что скрипт в XML лежит одной длинной строкой.</summary>
    public sealed class ReportDiff
    {
        public int XmlAdded { get; private set; }
        public int XmlRemoved { get; private set; }
        public int ScriptAdded { get; private set; }
        public int ScriptRemoved { get; private set; }
        public List<string> Preview { get; } = new List<string>();
        public bool Any => XmlAdded + XmlRemoved + ScriptAdded + ScriptRemoved > 0;

        public static ReportDiff Compare(string before, string after) => Compare(ReportFormats.Detect(after), before, after);

        public static ReportDiff Compare(IReportFormat format, string before, string after)
        {
            var diff = new ReportDiff();
            string Script(string text)
            {
                try
                {
                    return format.GetScript(text).Replace("\r\n", "\n");
                }
                catch (FormatException)
                {
                    return "";
                }
            }

            Lines(format.WithoutScript(before), format.WithoutScript(after), "XML", out var xmlAdded, out var xmlRemoved, diff.Preview);
            Lines(Script(before), Script(after), "скрипт", out var scriptAdded, out var scriptRemoved, diff.Preview);
            diff.XmlAdded = xmlAdded;
            diff.XmlRemoved = xmlRemoved;
            diff.ScriptAdded = scriptAdded;
            diff.ScriptRemoved = scriptRemoved;
            return diff;
        }

        private static void Lines(string before, string after, string label, out int added, out int removed, List<string> preview)
        {
            var left = Split(before);
            var right = Split(after);
            var counts = new Dictionary<string, int>();
            foreach (var line in left)
                counts[line] = counts.TryGetValue(line, out var n) ? n + 1 : 1;
            var addedLines = new List<string>();
            foreach (var line in right)
            {
                if (counts.TryGetValue(line, out var n) && n > 0)
                    counts[line] = n - 1;
                else
                    addedLines.Add(line);
            }
            var removedLines = counts.SelectMany(p => Enumerable.Repeat(p.Key, p.Value)).ToList();
            added = addedLines.Count;
            removed = removedLines.Count;
            foreach (var line in removedLines.Take(3))
                preview.Add("−" + label + ": " + Short(line));
            foreach (var line in addedLines.Take(3))
                preview.Add("+" + label + ": " + Short(line));
        }

        private static List<string> Split(string text) =>
            text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

        private static string Short(string line) => line.Length <= 100 ? line : line.Substring(0, 100) + "…";

        public string Summary()
        {
            var parts = new List<string>();
            if (XmlAdded + XmlRemoved > 0)
                parts.Add("XML: +" + XmlAdded + " −" + XmlRemoved + " строк");
            if (ScriptAdded + ScriptRemoved > 0)
                parts.Add("скрипт: +" + ScriptAdded + " −" + ScriptRemoved + " строк");
            return parts.Count == 0 ? "без изменений" : string.Join("; ", parts);
        }
    }
}
