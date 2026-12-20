using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Tools;
using PilotIntelligentChat.Core.Documents;
using NetIntelligentChat.Core.Localization;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>Файлы документов Pilot: список, дубли по контрольной сумме, текст и таблицы, скачивание и загрузка пачкой.</summary>
    public sealed partial class PilotTools
    {
        private const int MaxFileObjects = 500;
        private const int MaxDownloadFiles = 300;
        private const long MaxDownloadBytes = 2L * 1024 * 1024 * 1024;
        private const long MaxDocumentBytes = 40L * 1024 * 1024;
        private const long MaxSearchFileBytes = 25L * 1024 * 1024;
        private const int MaxSearchFiles = 150;
        private const int MaxUploadFiles = 200;
        private const long MaxUploadBytes = 2L * 1024 * 1024 * 1024;
        private const int MaxDeleteFiles = 500;
        private static readonly TimeSpan SearchBudget = TimeSpan.FromMinutes(6);
        private static readonly TimeSpan DownloadBudget = TimeSpan.FromMinutes(15);

        private IEnumerable<ToolEntry> FilesEntries()
        {
            const string g = PilotToolGroups.Files;

            var list = new JObject
            {
                ["name"] = Str("Имя файла: маска (*.pdf, чертеж*) или часть; несколько через запятую"),
                ["max"] = Num("До 5000, по умолчанию 1000"),
                ["versions"] = Flag("С версиями файлов (version, created, by, reason)"),
            };
            AddObjectSelectors(list);
            yield return ReadTool(g, "get_files",
                "Файлы многих объектов таблицей (до " + MaxFileObjects + " объектов): имя, размер, md5, дата, с исходными (kind=source). Набор sN. Содержимого не читает.",
                Schema(list), GetFilesAsync);

            var signs = new JObject();
            AddObjectSelectors(signs);
            yield return ReadTool(g, "get_signatures",
                "Запросы подписи и подписи на файлах документов (ids или set): файл, должность, роль, подписано ли. Набор sN.",
                Schema(signs), GetSignaturesAsync);

            var dup = new JObject
            {
                ["by"] = Str("md5 (по умолчанию, одинаковое содержимое), name (одинаковое имя) или sizeName"),
                ["name"] = Str("Только файлы с такими именами (маска)"),
            };
            AddObjectSelectors(dup);
            yield return ReadTool(g, "find_duplicates",
                "Дубликаты файлов среди объектов (ids или set): строки групп, keep=false у лишних копий; их убирает set_transform и delete_files.",
                Schema(dup), FindDuplicatesAsync);

            yield return ReadTool(g, "doc_text",
                "Текст файла объекта Pilot (txt, csv, json, xml, html, docx, pptx, xlsx, xps, pdf; у скана текста нет: get_page_image). page: страница, лист или слайд; длинный текст читай через offset.",
                Schema(new JObject
                {
                    ["id"] = Str("GUID объекта с файлом"),
                    ["file"] = Str("Имя файла или его часть, если файлов несколько"),
                    ["page"] = Num("Номер страницы, листа или слайда, с 1"),
                    ["offset"] = Num("С какого знака продолжить"),
                    ["maxChars"] = Num("До 60000, по умолчанию 20000"),
                }, "id"), DocTextAsync);

            var search = new JObject
            {
                ["text"] = Str("Слова или фраза (без учёта регистра)"),
                ["regex"] = Str("Регулярное выражение вместо text"),
                ["name"] = Str("Только файлы с такими именами (маска)"),
                ["context"] = Num("Знаков вокруг найденного, по умолчанию 80"),
                ["maxMatches"] = Num("До 1000, по умолчанию 200"),
            };
            AddObjectSelectors(search);
            yield return ReadTool(g, "doc_search",
                "Поиск текста внутри файлов многих документов (до 100 объектов, " + MaxSearchFiles + " файлов, " + SearchBudget.TotalMinutes + " мин): объект, файл, страница, фрагмент. Ответ набором sN. По названиям и атрибутам: search_objects.",
                Schema(search), DocSearchAsync);

            yield return ReadTool(g, "load_table",
                "Загрузить таблицу из файла объекта (xlsx, csv, json) в набор результатов без записи на диск. Дальше set_view, set_transform, bulk_edit, bulk_create.",
                Schema(new JObject
                {
                    ["id"] = Str("GUID объекта с файлом"),
                    ["file"] = Str("Имя файла или его часть"),
                    ["maxRows"] = Num("До 20000, по умолчанию 5000"),
                }, "id"), LoadTableAsync);

            var download = new JObject
            {
                ["folder"] = Str("Полный путь папки на компьютере"),
                ["name"] = Str("Только файлы с такими именами (маска)"),
                ["layout"] = Str("byObject: подпапка на объект (по умолчанию) или flat: все в одну папку"),
                ["overwrite"] = Flag("Перезаписать существующие (по умолчанию пропустить)"),
                ["dryRun"] = Flag("Только показать, что будет записано"),
            };
            AddObjectSelectors(download);
            yield return WriteTool(g, "download_files",
                "Скачать файлы объектов (до " + MaxFileObjects + " объектов, " + MaxDownloadFiles + " файлов) в разрешённую папку на компьютере. Одна карточка, в ответе путь, размер и md5 по каждому файлу.",
                Schema(download, "folder"), DownloadFilesAsync);

            var upload = new JObject
            {
                ["id"] = Str("GUID объекта, в который загрузить файлы"),
                ["files"] = StrList("Полные пути файлов на компьютере"),
                ["set"] = Str("Вместо id и files: набор, где одна строка = один файл"),
                ["idColumn"] = Str("Колонка набора с GUID объекта, по умолчанию id"),
                ["pathColumn"] = Str("Колонка набора с путём файла, по умолчанию path"),
                ["addWhenExists"] = Flag("Файл с таким именем уже есть: добавить ещё (по умолчанию пропустить)"),
                ["as"] = Str("file (по умолчанию): в предпросмотре клиента; source: «исходный файл» на вкладке «ФАЙЛЫ», только по просьбе"),
                ["dryRun"] = Flag("Только показать, что будет загружено"),
            };
            yield return WriteTool(g, "upload_files",
                "Загрузить файлы с компьютера в объекты Pilot (до " + MaxUploadFiles + " файлов). Папка вне списка: решает пользователь. Одна карточка, отчёт по каждому файлу.",
                Schema(upload), UploadFilesAsync);

            var delete = new JObject
            {
                ["id"] = Str("GUID объекта (вместе с fileIds)"),
                ["fileIds"] = StrList("GUID файлов объекта id (get_files)"),
                ["ids"] = StrList("GUID объектов (вместе с name)"),
                ["name"] = Str("Маска имени: убрать у объектов ids все файлы с такими именами (* = все)"),
                ["set"] = Str("Набор get_files или find_duplicates, строка = файл (колонки objectId, fileId)"),
                ["dryRun"] = Flag("Только показать, что будет убрано"),
            };
            yield return WriteTool(g, "delete_files",
                "Убрать файлы из объектов Pilot (до " + MaxDeleteFiles + "): по fileIds, маске name или строкам набора. Объект остаётся. Одна карточка подтверждения.",
                Schema(delete), DeleteFilesAsync);
        }

        // ---- список файлов и дубли ----

        private sealed class FileRow
        {
            public Guid ObjectId;
            public string ObjectName;
            public Guid FileId;
            public string Name;
            public long Size;
            public string Md5;
            public string Modified;

            /// <summary>file: файл самого объекта; source: исходный файл документа (дочерний объект типа File, ObjectId = этот объект).</summary>
            public string Kind;

            public string ParentId;
        }

        private static List<FileRow> FileRows(PilotTable table)
        {
            var rows = new List<FileRow>();
            foreach (var row in table.Rows)
            {
                if (!Guid.TryParse(Cells.Text(row[0]), out var objectId) || !Guid.TryParse(Cells.Text(row[2]), out var fileId))
                    continue;
                rows.Add(new FileRow
                {
                    ObjectId = objectId,
                    ObjectName = Cells.Text(row[1]),
                    FileId = fileId,
                    Name = Cells.Text(row[3]),
                    Size = Cells.TryNumber(row[4], out var size) ? (long)size : 0,
                    Md5 = Cells.Text(row[5]),
                    Modified = Cells.Text(row[6]),
                    Kind = row.Length > 7 && Cells.Text(row[7]) == SourceKind ? SourceKind : "file",
                    ParentId = row.Length > 8 ? Cells.Text(row[8]) : "",
                });
            }
            return rows;
        }

        /// <summary>Маска имени: «*.pdf», «чертеж*» или часть имени; несколько через запятую или точку с запятой.</summary>
        private static Func<string, bool> NameFilter(JObject args, string parameter = "name")
        {
            var patterns = Strings(args, parameter);
            if (patterns.Length == 0)
                return name => true;
            var matchers = patterns.Select(p =>
            {
                if (p.IndexOfAny(new[] { '*', '?' }) < 0)
                    return new Func<string, bool>(n => (n ?? "").IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0);
                var regex = new Regex("^" + Regex.Escape(p).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                return n => regex.IsMatch(n ?? "");
            }).ToList();
            return name => matchers.Any(m => m(name));
        }

        private const string SourceKind = "source";

        /// <summary>includeSource: с исходными файлами документов (kind=source). Дубли и удаление по маске их не трогают.</summary>
        private async Task<List<FileRow>> FilesOfAsync(JObject args, int maxObjects, bool includeSource, CancellationToken ct)
        {
            var ids = ObjectIds(args, maxObjects);
            var table = await _gateway.GetFilesTableAsync(ids, includeSource, ct).ConfigureAwait(false);
            var accept = NameFilter(args);
            return FileRows(table).Where(f => accept(f.Name)).ToList();
        }

        private static PilotTable FilesTable(IEnumerable<FileRow> files, string note = null)
        {
            var table = new PilotTable { Columns = new[] { "objectId", "object", "fileId", "name", "size", "md5", "modified", "kind", "parentId" }, Note = note };
            foreach (var f in files)
                table.Rows.Add(new object[] { f.ObjectId.ToString(), f.ObjectName, f.FileId.ToString(), f.Name, f.Size, f.Md5, f.Modified, f.Kind, f.ParentId.Length == 0 ? null : f.ParentId });
            table.Total = table.Rows.Count;
            return table;
        }

        private async Task<McpToolResult> GetFilesAsync(JObject args, CancellationToken ct)
        {
            if (Bool(args, "versions", false))
                return await GetFileVersionsAsync(args, ct).ConfigureAwait(false);
            var files = await FilesOfAsync(args, MaxFileObjects, true, ct).ConfigureAwait(false);
            var max = Clamp(Int(args, "max", 1000), 1, 5000);
            var table = FilesTable(files.Take(max), files.Count > max ? "Файлов " + files.Count + ", показаны первые " + max + ": сузь name" : null);
            return TableResult(table, "Файлы (" + files.Count + ")");
        }

        /// <summary>Версии файлов: у каждой время, автор и причина (изменения через чат пишут «ИИ-чат: …»). get_history показывает записи истории, а не версии файлов.</summary>
        private async Task<McpToolResult> GetFileVersionsAsync(JObject args, CancellationToken ct)
        {
            var table = await _gateway.GetFileVersionsAsync(ObjectIds(args, MaxFileObjects), ct).ConfigureAwait(false);
            var accept = NameFilter(args);
            var rows = table.Rows.Where(r => r[7] == null || accept(Cells.Text(r[7]))).ToList();
            var max = Clamp(Int(args, "max", 1000), 1, 5000);
            var shown = new PilotTable { Columns = table.Columns, Note = rows.Count > max ? "Строк " + rows.Count + ", показаны первые " + max + ": сузь name" : table.Note };
            foreach (var row in rows.Take(max))
                shown.Rows.Add(row);
            shown.Total = rows.Count;
            return TableResult(shown, "Версии файлов (" + rows.Count + ")");
        }

        private async Task<McpToolResult> GetSignaturesAsync(JObject args, CancellationToken ct)
        {
            var table = await _gateway.GetSignaturesAsync(ObjectIds(args, MaxFileObjects), ct).ConfigureAwait(false);
            return TableResult(table, "Подписи (" + table.Rows.Count + ")");
        }

        private async Task<McpToolResult> FindDuplicatesAsync(JObject args, CancellationToken ct)
        {
            var by = (Optional(args, "by") ?? "md5").ToLowerInvariant();
            if (by != "md5" && by != "name" && by != "sizename")
                throw new PilotToolException("by: md5, name или sizeName.");
            var files = await FilesOfAsync(args, MaxFileObjects, false, ct).ConfigureAwait(false);

            string Key(FileRow f) => by == "md5" ? f.Md5 : by == "name" ? (f.Name ?? "").ToLowerInvariant() : (f.Name ?? "").ToLowerInvariant() + "|" + f.Size;
            var groups = files.Where(f => by != "md5" || f.Md5.Length > 0).GroupBy(Key).Where(grp => grp.Count() > 1).OrderByDescending(grp => grp.Count()).ToList();

            var table = new PilotTable { Columns = new[] { "group", "keep", "objectId", "object", "fileId", "name", "size", "md5", "modified" } };
            long wasted = 0;
            var number = 0;
            foreach (var grp in groups)
            {
                number++;
                var first = true;
                foreach (var f in grp.OrderBy(x => x.Modified, StringComparer.Ordinal))
                {
                    table.Rows.Add(new object[] { (long)number, first, f.ObjectId.ToString(), f.ObjectName, f.FileId.ToString(), f.Name, f.Size, f.Md5, f.Modified });
                    if (!first)
                        wasted += f.Size;
                    first = false;
                }
            }
            table.Total = table.Rows.Count;
            table.Note = "Групп дублей: " + groups.Count + ", лишних копий: " + (table.Rows.Count - groups.Count) + ", лишнего места: " + Megabytes(wasted) +
                         ". Проверено файлов: " + files.Count + ". keep=true: самая ранняя копия в группе";
            return TableResult(table, "Дубли файлов (" + by + ")");
        }

        private static string Megabytes(long bytes) => (bytes / 1048576.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " МБ";

        // ---- чтение документов ----

        private async Task<FileRow> PickFileAsync(JObject args, bool readableOnly, CancellationToken ct)
        {
            var objectId = GuidArg(args, "id");
            var files = FileRows(await _gateway.GetFilesTableAsync(new[] { objectId }, true, ct).ConfigureAwait(false));
            if (files.Count == 0)
                throw new PilotToolException("У объекта нет файлов.");

            var wanted = Optional(args, "file");
            FileRow picked;
            if (wanted != null)
            {
                picked = (Guid.TryParse(wanted, out var fileId) ? files.FirstOrDefault(f => f.FileId == fileId) : null)
                         ?? files.FirstOrDefault(f => string.Equals(f.Name, wanted, StringComparison.OrdinalIgnoreCase))
                         ?? files.FirstOrDefault(f => (f.Name ?? "").IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0);
                if (picked == null)
                    throw new PilotToolException("Файл «" + wanted + "» не найден. Есть: " + string.Join(", ", files.Take(20).Select(f => f.Name)) + ".");
            }
            else
            {
                picked = readableOnly ? files.FirstOrDefault(f => DocumentReader.CanRead(f.Name)) : files[0];
                if (picked == null)
                {
                    var pdf = DocumentReader.PdfReader == null && files.Any(f => DocumentReader.ExtensionOf(f.Name) == "pdf")
                        ? " Текст из PDF в этой сборке не извлекается: скачай файл (download_files) или попроси XPS-копию."
                        : "";
                    throw new PilotToolException("Среди файлов объекта нет читаемых (" + DocumentReader.SupportedList + "): " + string.Join(", ", files.Take(20).Select(f => f.Name)) + "." + pdf);
                }
            }
            return picked;
        }

        private async Task<DocumentContent> ReadDocumentAsync(FileRow file, long maxBytes, CancellationToken ct)
        {
            var data = await _gateway.ReadFileAsync(file.ObjectId, file.FileId, maxBytes, ct).ConfigureAwait(false);
            if (data.TooLarge)
                throw new PilotToolException("Файл «" + file.Name + "» слишком большой для чтения в чате (" + Megabytes(data.Size) + ", лимит " + Megabytes(maxBytes) + "). Скачай его: download_files.");
            try
            {
                return DocumentReader.Read(file.Name, data.Bytes);
            }
            catch (InvalidDataException ex)
            {
                throw new PilotToolException("«" + file.Name + "»: " + ex.Message);
            }
        }

        private async Task<McpToolResult> DocTextAsync(JObject args, CancellationToken ct)
        {
            var file = await PickFileAsync(args, true, ct).ConfigureAwait(false);
            if (!DocumentReader.CanRead(file.Name))
                throw new PilotToolException("Формат файла «" + file.Name + "» не поддержан. Можно: " + DocumentReader.SupportedList + ".");
            var content = await ReadDocumentAsync(file, MaxDocumentBytes, ct).ConfigureAwait(false);

            var maxChars = Clamp(Int(args, "maxChars", 20000), 100, 60000);
            var offset = Math.Max(0, Int(args, "offset", 0));
            var page = Int(args, "page", 0);
            if (page > content.Pages.Count)
                throw new PilotToolException("В файле страниц: " + content.Pages.Count + ", запрошена " + page + ".");

            string text;
            if (page > 0)
                text = content.Pages[page - 1];
            else if (content.Pages.Count == 1)
                text = content.Pages[0];
            else
                text = string.Join("", content.Pages.Select((p, i) => (i == 0 ? "" : "\n\n") + "--- страница " + (i + 1) + " ---\n" + p));

            var total = text.Length;
            var slice = offset >= total ? "" : text.Substring(offset, Math.Min(maxChars, total - offset));
            var answer = new JObject
            {
                ["file"] = file.Name,
                ["kind"] = content.Kind,
                ["pages"] = content.Pages.Count,
                ["chars"] = total,
                ["text"] = slice,
            };
            if (page > 0)
                answer["page"] = page;
            if (offset > 0)
                answer["offset"] = offset;
            answer["nextOffset"] = offset + slice.Length < total ? (JToken)(offset + slice.Length) : JValue.CreateNull();
            if (offset + slice.Length < total)
                answer["next"] = "Дальше: offset=" + (offset + slice.Length);
            if (!string.IsNullOrEmpty(content.Note))
                answer["note"] = content.Note;
            if (total == 0)
                answer["note"] = "Текста нет: возможно, это скан или картинка.";
            return McpToolResult.Ok(answer.ToString(Newtonsoft.Json.Formatting.None));
        }

        private async Task<McpToolResult> LoadTableAsync(JObject args, CancellationToken ct)
        {
            var file = await PickFileAsync(args, false, ct).ConfigureAwait(false);
            var format = DocumentReader.ExtensionOf(file.Name);
            if (!DataFormats.ReadFormats.Contains(format))
                throw new PilotToolException("Таблицу можно загрузить из " + string.Join(", ", DataFormats.ReadFormats) + ", а файл «" + file.Name + "» другого формата.");

            var data = await _gateway.ReadFileAsync(file.ObjectId, file.FileId, MaxDocumentBytes, ct).ConfigureAwait(false);
            if (data.TooLarge)
                throw new PilotToolException("Файл «" + file.Name + "» слишком большой (" + Megabytes(data.Size) + "). Скачай его (download_files) и загрузи через set_load.");
            var maxRows = Clamp(Int(args, "maxRows", 5000), 1, DataSetStore.MaxRowsPerSet);
            DataFormats.Loaded loaded;
            try
            {
                loaded = DataFormats.Read(data.Bytes, format, null, maxRows);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is FormatException || ex is Newtonsoft.Json.JsonException)
            {
                throw new PilotToolException("«" + file.Name + "» не читается как " + format + ": " + ex.Message);
            }

            var note = loaded.Rows.Count >= maxRows ? "Прочитаны первые " + maxRows + " строк" : null;
            var table = new PilotTable { Columns = loaded.Columns, Note = note, Total = loaded.Rows.Count };
            table.Rows.AddRange(loaded.Rows);
            return TableResult(table, file.Name);
        }

        private async Task<McpToolResult> DocSearchAsync(JObject args, CancellationToken ct)
        {
            var text = Optional(args, "text");
            var pattern = Optional(args, "regex");
            if (text == null && pattern == null)
                throw new PilotToolException("Укажи text (слова) или regex.");
            Regex regex;
            try
            {
                regex = new Regex(pattern ?? Regex.Escape(text), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
            }
            catch (ArgumentException ex)
            {
                throw new PilotToolException("Регулярное выражение не разобрано: " + ex.Message);
            }

            var context = Clamp(Int(args, "context", 80), 20, 400);
            var maxMatches = Clamp(Int(args, "maxMatches", 200), 1, 1000);
            var all = await FilesOfAsync(args, 100, true, ct).ConfigureAwait(false);
            var candidates = all.Where(f => DocumentReader.CanRead(f.Name)).ToList();
            var skippedFormat = all.Count - candidates.Count;

            var table = new PilotTable { Columns = new[] { "objectId", "object", "file", "page", "snippet" } };
            var timer = Stopwatch.StartNew();
            var notes = new List<string>();
            var read = 0;
            var failed = 0;
            var tooBig = 0;
            foreach (var file in candidates.Take(MaxSearchFiles))
            {
                ct.ThrowIfCancellationRequested();
                if (timer.Elapsed > SearchBudget)
                {
                    notes.Add("Время поиска вышло (" + SearchBudget.TotalMinutes + " мин): прочитано " + read + " файлов, сузь выбор объектов");
                    break;
                }
                if (table.Rows.Count >= maxMatches)
                    break;

                FileData data;
                try
                {
                    data = await _gateway.ReadFileAsync(file.ObjectId, file.FileId, MaxSearchFileBytes, ct).ConfigureAwait(false);
                }
                catch (PilotToolException)
                {
                    failed++;
                    continue;
                }
                if (data.TooLarge)
                {
                    tooBig++;
                    continue;
                }

                DocumentContent content;
                try
                {
                    content = DocumentReader.Read(file.Name, data.Bytes);
                }
                catch (InvalidDataException)
                {
                    failed++;
                    continue;
                }
                read++;

                var perFile = 0;
                for (var page = 0; page < content.Pages.Count && perFile < 20 && table.Rows.Count < maxMatches; page++)
                {
                    foreach (Match match in regex.Matches(content.Pages[page]))
                    {
                        table.Rows.Add(new object[] { file.ObjectId.ToString(), file.ObjectName, file.Name, (long)(page + 1), Snippet(content.Pages[page], match, context) });
                        if (++perFile >= 20 || table.Rows.Count >= maxMatches)
                            break;
                    }
                }
            }

            if (candidates.Count > MaxSearchFiles)
                notes.Add("Файлов " + candidates.Count + ", прочитаны первые " + MaxSearchFiles + ": разбей выбор объектов");
            if (skippedFormat > 0)
                notes.Add("Пропущено файлов неподдержанных форматов: " + skippedFormat + " (можно: " + DocumentReader.SupportedList + ")");
            if (tooBig > 0)
                notes.Add("Больше " + Megabytes(MaxSearchFileBytes) + ": " + tooBig);
            if (failed > 0)
                notes.Add("Не прочитались: " + failed);
            notes.Add("Прочитано файлов: " + read);
            table.Note = string.Join(". ", notes);
            table.Total = table.Rows.Count;
            return TableResult(table, "Поиск в файлах: " + (text ?? pattern));
        }

        private static string Snippet(string text, Match match, int context)
        {
            var start = Math.Max(0, match.Index - context);
            var end = Math.Min(text.Length, match.Index + match.Length + context);
            var snippet = Regex.Replace(text.Substring(start, end - start), "\\s+", " ").Trim();
            return (start > 0 ? "…" : "") + snippet + (end < text.Length ? "…" : "");
        }

        // ---- скачать ----

        private FolderPolicy RequireFiles() =>
            _filePolicy() ?? throw new PilotToolException("Доступ к файлам компьютера выключен в настройках чата. Попроси пользователя включить «Разрешить агенту работать с файлами на этом компьютере» (Доступ → Файлы). Когда он включён, а папки в списке нет, просто вызови инструмент с полным путём: пользователь получит карточку и сам решит, разрешить ли папку.");

        private static string SafeName(string name, int max = 80)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var cleaned = new string((name ?? "").Select(c => invalid.Contains(c) || c < 32 ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
            if (cleaned.Length == 0)
                cleaned = "файл";
            if (cleaned.Length > max)
            {
                var extension = Path.GetExtension(cleaned);
                cleaned = cleaned.Substring(0, Math.Max(1, max - extension.Length)) + (extension.Length <= 12 ? extension : "");
            }
            var reserved = new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "LPT1", "LPT2", "LPT3" };
            if (reserved.Contains(Path.GetFileNameWithoutExtension(cleaned).ToUpperInvariant()))
                cleaned = "_" + cleaned;
            return cleaned;
        }

        private async Task<McpToolResult> DownloadFilesAsync(JObject args, CancellationToken ct)
        {
            var policy = RequireFiles();
            // Папка вне списка: пользователь получает карточку «Разрешить для этого чата / Всегда / Отказать», при отказе ToolFailure с Declined.
            var baseDir = await policy.AuthorizeAsync(Required(args, "folder"), true, ct, pathIsFolder: true).ConfigureAwait(false);
            var layout = (Optional(args, "layout") ?? "byObject").ToLowerInvariant();
            if (layout != "byobject" && layout != "flat")
                throw new PilotToolException("layout: byObject или flat.");
            var overwrite = Bool(args, "overwrite", false);

            var files = await FilesOfAsync(args, MaxFileObjects, true, ct).ConfigureAwait(false);
            if (files.Count == 0)
                throw new PilotToolException("Файлов для скачивания нет: у объектов нет файлов или имя не подошло под фильтр name.");
            if (files.Count > MaxDownloadFiles)
                throw new PilotToolException("Файлов " + files.Count + ", за один вызов не больше " + MaxDownloadFiles + ". Сузь name или объекты.");
            var totalSize = files.Sum(f => f.Size);
            if (totalSize > MaxDownloadBytes)
                throw new PilotToolException("Общий размер " + Megabytes(totalSize) + " больше лимита " + Megabytes(MaxDownloadBytes) + " за вызов.");

            // Пути: подпапка на объект (имя объекта и начало id, чтобы одноимённые не слились), повторы имён получают номер.
            var planned = new List<Tuple<FileRow, string, string>>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                var directory = layout == "flat" ? baseDir : Path.Combine(baseDir, SafeName(file.ObjectName, 60) + " [" + file.ObjectId.ToString("N").Substring(0, 6) + "]");
                var name = SafeName(file.Name);
                var path = Path.Combine(directory, name);
                for (var n = 2; used.Contains(path); n++)
                    path = Path.Combine(directory, Path.GetFileNameWithoutExtension(name) + " (" + n + ")" + Path.GetExtension(name));
                used.Add(path);
                var checkedPath = policy.Authorize(path, true);
                planned.Add(Tuple.Create(file, checkedPath, File.Exists(checkedPath) ? (overwrite ? "overwrite" : "exists") : "new"));
            }

            var toWrite = planned.Where(p => p.Item3 != "exists").ToList();
            var lines = new List<string>
            {
                "Папка: " + baseDir,
                "Файлов: " + toWrite.Count + " (" + Megabytes(toWrite.Sum(p => p.Item1.Size)) + ")",
            };
            if (planned.Count != toWrite.Count)
                lines.Add("Уже есть на диске, будут пропущены: " + (planned.Count - toWrite.Count));
            if (toWrite.Any(p => p.Item3 == "overwrite"))
                lines.Add("Будут перезаписаны: " + toWrite.Count(p => p.Item3 == "overwrite"));
            foreach (var p in toWrite.Take(5))
                lines.Add(p.Item2.Substring(Math.Min(baseDir.Length, p.Item2.Length)).TrimStart(Path.DirectorySeparatorChar));
            if (toWrite.Count > 5)
                lines.Add("…и ещё " + (toWrite.Count - 5));
            if (toWrite.Count == 0)
                throw new PilotToolException("Все " + planned.Count + " файлов уже есть в папке. Добавь overwrite=true, чтобы перезаписать.");

            if (Bool(args, "dryRun", false))
                return McpToolResult.Ok(new { dryRun = true, title = "Скачать файлы из Pilot", willShowUser = lines, hint = "Ничего не записано. Повтори вызов без dryRun, чтобы пользователь подтвердил." });

            var decision = await _confirmations.RequestAsync(new ConfirmationRequest { Title = Loc.T("Download files from Pilot to the computer"), Lines = lines.ToArray() }, _confirmTimeout, ct).ConfigureAwait(false);
            _log?.Invoke("confirmation", new { tool = "download_files", decision = decision.ToString() });
            if (decision != ConfirmationDecision.Approved)
                return McpToolResult.Refused("Пользователь не подтвердил скачивание (" + decision + "). Файлы не записаны.");
            if (_mode.Mode == WriteMode.ReadOnly)
                return McpToolResult.Error(ReadOnlyRefusal + " Файлы не записаны.");

            var report = new PilotTable { Columns = new[] { "objectId", "object", "file", "path", "size", "result", "message" } };
            var timer = Stopwatch.StartNew();
            var done = 0;
            var failed = 0;
            foreach (var item in planned)
            {
                var file = item.Item1;
                if (item.Item3 == "exists")
                {
                    report.Rows.Add(new object[] { file.ObjectId.ToString(), file.ObjectName, file.Name, item.Item2, file.Size, "skipped", "файл уже есть" });
                    continue;
                }
                if (timer.Elapsed > DownloadBudget)
                {
                    report.Rows.Add(new object[] { file.ObjectId.ToString(), file.ObjectName, file.Name, item.Item2, file.Size, "skipped", "время вышло, повтори вызов" });
                    failed++;
                    continue;
                }

                ct.ThrowIfCancellationRequested();
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(item.Item2));
                    var copied = await _gateway.CopyFileToDiskAsync(file.ObjectId, file.FileId, item.Item2, ct).ConfigureAwait(false);
                    var verified = FileHash.Same(file.Md5, copied.Md5);
                    report.Rows.Add(new object[] { file.ObjectId.ToString(), file.ObjectName, file.Name, item.Item2, copied.Bytes, verified ? "ok" : "md5-mismatch", verified ? null : "контрольная сумма не совпала: файл мог измениться во время скачивания" });
                    if (verified)
                        done++;
                    else
                        failed++;
                }
                catch (Exception ex) when (ex is PilotToolException || ex is IOException || ex is UnauthorizedAccessException)
                {
                    failed++;
                    report.Rows.Add(new object[] { file.ObjectId.ToString(), file.ObjectName, file.Name, item.Item2, file.Size, "error", ex.Message });
                }
            }

            var outcome = new WriteOutcome
            {
                Done = done,
                Failed = failed,
                Report = report,
                Status = failed == 0 ? WriteStatus.Synchronized : done == 0 ? WriteStatus.Rejected : WriteStatus.Partial,
                Message = failed == 0 ? null : failed + " файлов не скачаны, смотри отчёт",
            };
            _log?.Invoke("download-finished", new { done, failed, ms = timer.ElapsedMilliseconds });
            return BulkResult(outcome);
        }

        // ---- загрузить ----

        private async Task<McpToolResult> UploadFilesAsync(JObject args, CancellationToken ct)
        {
            var policy = RequireFiles();
            var asValue = (Optional(args, "as") ?? "file").Trim().ToLowerInvariant();
            if (asValue != "file" && asValue != SourceKind)
                throw new PilotToolException("as: file или source.");
            var request = new UploadRequest { AddWhenExists = Bool(args, "addWhenExists", false), AsSource = asValue == SourceKind };

            var setId = Optional(args, "set");
            if (setId != null)
            {
                var store = DataSetScope.Current ?? throw new PilotToolException("Наборы результатов здесь недоступны.");
                var set = store.Get(setId);
                var idIndex = set.ColumnIndex(Optional(args, "idColumn") ?? "id");
                var pathIndex = set.ColumnIndex(Optional(args, "pathColumn") ?? "path");
                foreach (var row in set.Rows)
                {
                    if (!Guid.TryParse(Cells.Text(row[idIndex]), out var objectId))
                        throw new PilotToolException("В колонке с id объекта не GUID: «" + Cells.Text(row[idIndex]) + "».");
                    request.Items.Add(new UploadItem { ObjectId = objectId, Path = Cells.Text(row[pathIndex]) });
                }
            }
            else
            {
                var objectId = GuidArg(args, "id");
                foreach (var path in Strings(args, "files"))
                    request.Items.Add(new UploadItem { ObjectId = objectId, Path = path });
            }

            if (request.Items.Count == 0)
                throw new PilotToolException("Не заданы файлы: укажи id и files или set с колонками id и path.");
            if (request.Items.Count > MaxUploadFiles)
                throw new PilotToolException("Файлов " + request.Items.Count + ", за один вызов не больше " + MaxUploadFiles + ".");

            foreach (var item in request.Items)
            {
                item.Path = await policy.AuthorizeAsync(item.Path, false, ct).ConfigureAwait(false);
                var info = new FileInfo(item.Path);
                if (!info.Exists)
                    throw new PilotToolException("Файла нет: " + item.Path);
                item.FileName = info.Name;
                item.Size = info.Length;
            }
            if (request.Items.Sum(i => i.Size) > MaxUploadBytes)
                throw new PilotToolException("Общий размер больше " + Megabytes(MaxUploadBytes) + " за вызов.");

            return await WriteAsync(() => _gateway.PlanUploadFilesAsync(request, ct), "upload_files", ct, Bool(args, "dryRun", false)).ConfigureAwait(false);
        }

        // ---- убрать файлы ----

        private async Task<McpToolResult> DeleteFilesAsync(JObject args, CancellationToken ct)
        {
            var request = new DeleteFilesRequest();
            var seen = new HashSet<string>();
            void Add(Guid objectId, Guid fileId)
            {
                if (seen.Add(objectId + "|" + fileId))
                    request.Items.Add(new DeleteFileItem { ObjectId = objectId, FileId = fileId });
            }

            var fileIds = Strings(args, "fileIds");
            if (Optional(args, "name") != null)
            {
                foreach (var file in await FilesOfAsync(args, MaxFileObjects, false, ct).ConfigureAwait(false))
                    Add(file.ObjectId, file.FileId);
                if (request.Items.Count == 0)
                {
                    var sources = (await FilesOfAsync(args, MaxFileObjects, true, ct).ConfigureAwait(false)).Where(file => file.Kind == SourceKind).ToList();
                    if (sources.Count > 0)
                        throw new PilotToolException("По маске «" + Optional(args, "name") + "» нашлись только исходные файлы документа (kind=source): " + string.Join(", ", sources.Take(5).Select(file => file.Name)) +
                                                     ". Чат их не убирает, убери во вкладке «ФАЙЛЫ» клиента.");
                    throw new PilotToolException("По маске «" + Optional(args, "name") + "» у этих объектов файлов нет.");
                }
            }
            else if (Optional(args, "set") != null)
            {
                var store = DataSetScope.Current ?? throw new PilotToolException("Наборы результатов здесь недоступны.");
                var set = store.Get(Optional(args, "set"));
                var objectIndex = set.ColumnIndex(Optional(args, "idColumn") ?? "objectId");
                var fileIndex = set.ColumnIndex(Optional(args, "fileColumn") ?? "fileId");
                foreach (var row in set.Rows)
                {
                    if (!Guid.TryParse(Cells.Text(row[objectIndex]), out var objectId) || !Guid.TryParse(Cells.Text(row[fileIndex]), out var fileId))
                        throw new PilotToolException("В колонках набора с объектом и файлом должны быть GUID: «" + Cells.Text(row[objectIndex]) + "», «" + Cells.Text(row[fileIndex]) + "».");
                    Add(objectId, fileId);
                }
            }
            else if (fileIds.Length > 0)
            {
                var objectId = GuidArg(args, "id");
                foreach (var raw in fileIds)
                {
                    if (!Guid.TryParse(raw, out var fileId))
                        throw new PilotToolException("В fileIds есть не GUID: «" + raw + "».");
                    Add(objectId, fileId);
                }
            }
            else
            {
                throw new PilotToolException("Не заданы файлы: укажи id и fileIds, либо ids и name, либо set со строками файлов (get_files).");
            }

            if (request.Items.Count == 0)
                throw new PilotToolException("Нет файлов для удаления.");
            if (request.Items.Count > MaxDeleteFiles)
                throw new PilotToolException("Файлов " + request.Items.Count + ", за один вызов не больше " + MaxDeleteFiles + ". Разбей на части (set_transform: limit и skip).");

            return await WriteAsync(() => _gateway.PlanDeleteFilesAsync(request, ct), "delete_files", ct, Bool(args, "dryRun", false)).ConfigureAwait(false);
        }
    }
}
