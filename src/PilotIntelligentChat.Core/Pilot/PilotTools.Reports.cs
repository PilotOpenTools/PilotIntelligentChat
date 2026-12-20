using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Mcp;
using PilotIntelligentChat.Core.Reports;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>Отчёты Pilot (.frx FastReport и .repx DevExpress): найти, открыть рабочую копию, прочитать по частям, править точечно, проверить без клиента, сохранить.</summary>
    public sealed partial class PilotTools
    {
        public const string ReportTypeName = "Report_6088AF81-061E-456E-9225-CF65B7B25368";

        /// <summary>Атрибут отчёта «Имена типов для построения отчёта»: системные имена типов через «;».</summary>
        public const string ReportSourceTypesAttribute = "Report_source_types_names_76e09b65-9785-40cc-986e-b35cd6c3a4fe";

        /// <summary>Корень отчётов (SystemObjectIds.ReportRootObjectId): отчёты для меню клиент берёт только из него. Поиск служебные объекты не видит, поэтому отчёты ищем обходом от корня.</summary>
        public static readonly Guid ReportRootId = new Guid("7DAB217D-6E06-4C2C-AB77-B5EC9361415D");
        private const long MaxReportBytes = 3L * 1024 * 1024;
        private const int ReportXmlChunk = 8000;
        private const int ReportXmlChunkMax = 14000;
        private const int ScriptLinesDefault = 200;
        private const int ScriptLinesMax = 400;
        private const int IssuesShown = 12;

        private IEnumerable<ToolEntry> ReportsEntries()
        {
            const string g = PilotToolGroups.Reports;

            yield return ReadTool(g, "find_reports",
                "Отчёты Pilot базы (.frx FastReport, .repx DevExpress): имя, папка, файлы, дата. samples=true: вместо базы встроенные образцы обоих форматов. Ответ набором sN.",
                Schema(new JObject
                {
                    ["name"] = Str("Часть имени отчёта"),
                    ["samples"] = Flag("Показать встроенные образцы, а не отчёты базы"),
                    ["max"] = Num("До 1000, по умолчанию 200"),
                }), FindReportsAsync);

            yield return ReadTool(g, "open_report",
                "Открыть отчёт в рабочую копию (draft, например r1) и показать его устройство: параметры, данные, полосы, скрипт. Источник: id из find_reports или sample (образец). Формат копии (frx, repx) виден в ответе и не меняется.",
                Schema(new JObject
                {
                    ["id"] = Str("GUID объекта-отчёта"),
                    ["sample"] = Str("Имя образца или его часть"),
                    ["file"] = Str("Имя файла отчёта, если у объекта их несколько"),
                }), OpenReportAsync);

            yield return ReadTool(g, "get_report",
                "Прочитать часть рабочей копии отчёта. part: outline (по умолчанию, устройство), script (C# с номерами строк; from, lines), element:Имя (XML одного элемента), xml (файл без скрипта кусками; offset, limit).",
                Schema(new JObject
                {
                    ["draft"] = Str("Рабочая копия из open_report, например r1"),
                    ["part"] = Str("outline, script, xml или element:Имя"),
                    ["from"] = Num("script: с какой строки, по умолчанию 1"),
                    ["lines"] = Num("script: сколько строк, до " + ScriptLinesMax),
                    ["offset"] = Num("xml: с какого символа"),
                    ["limit"] = Num("xml: сколько символов, до " + ReportXmlChunkMax),
                }, "draft"), GetReportAsync);

            var edit = new JObject
            {
                ["op"] = Str("replace (текст в XML), script_replace, script_set (скрипт как C#), set_attributes (по Name), element_replace, element_remove, element_insert, renumber (repx)"),
                ["find"] = Str("replace, script_replace: что заменить, дословно и единственное в тексте"),
                ["with"] = Str("replace, script_replace: чем заменить"),
                ["all"] = Flag("replace, script_replace: заменить все вхождения"),
                ["text"] = Str("script_set: весь новый скрипт"),
                ["name"] = Str("Name элемента для set_attributes, element_*; element_insert в frx: полоса или страница, куда вставить"),
                ["attributes"] = new JObject { ["type"] = "object", ["description"] = "set_attributes: имя атрибута → значение; null убирает атрибут" },
                ["xml"] = Str("element_replace, element_insert: один элемент с вложенными (repx: <Item .../> с Ref=\"new\"; frx: <TextObject Name=.../>)"),
                ["into"] = Str("element_insert, repx: список, по умолчанию Controls"),
                ["before"] = Str("element_insert: перед элементом с этим Name"),
                ["after"] = Str("element_insert: после элемента с этим Name"),
            };
            // Правка рабочей копии идёт в памяти беседы и в Pilot не пишет, поэтому patch_report виден и в режиме «только чтение».
            yield return ReadTool(g, "patch_report",
                "Точечные правки рабочей копии отчёта пачкой (до " + ReportPatch.MaxEdits + "), в Pilot не пишет. Файл целиком не присылай. В ответе проверка и отличия. undo=true отменяет последнюю правку.",
                Schema(new JObject
                {
                    ["draft"] = Str("Рабочая копия из open_report"),
                    ["edits"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "object", ["properties"] = edit, ["required"] = new JArray("op") }, ["description"] = "Правки по порядку; если одна не прошла, не применяется ни одна" },
                    ["undo"] = Flag("Отменить последнюю правку вместо edits"),
                }, "draft"), PatchReportAsync);

            yield return ReadTool(g, "validate_report",
                "Проверить рабочую копию отчёта без клиента: XML, структуру формата, уникальные имена, скрипт (C# 5 у frx, C# 4 у repx), обработчики, привязки к данным. Что отчёт откроется и покажет данные, проверить нельзя.",
                Schema(new JObject { ["draft"] = Str("Рабочая копия из open_report") }, "draft"), ValidateReportAsync);

            yield return WriteTool(g, "save_report",
                "Сохранить рабочую копию в Pilot. Без id: новый отчёт name в папке отчётов. С id: новая версия файла отчёта (прежняя в истории). Карточка с проверкой и отличиями; при ошибках проверки нужен force.",
                Schema(new JObject
                {
                    ["draft"] = Str("Рабочая копия из open_report"),
                    ["id"] = Str("GUID отчёта: записать новой версией"),
                    ["name"] = Str("Имя нового отчёта (без id)"),
                    ["parentId"] = Str("Папка в корне отчётов; по умолчанию сам корень"),
                    ["types"] = StrList("Имена типов для меню «Построить отчёт» (list_types). Не задано: у frx из параметра source_types_names, иначе не менять"),
                    ["force"] = Flag("Сохранить, несмотря на ошибки проверки"),
                    ["dryRun"] = Flag("Только показать карточку"),
                }, "draft"), SaveReportAsync);

            yield return ReadTool(g, "report_help",
                "Справка по отчётам: workflow (порядок, выбор формата), frx (FastReport), format/script/api (DevExpress .repx). Читай перед созданием отчёта.",
                Schema(new JObject { ["topic"] = Str(string.Join(", ", ReportHelp.Topics)) }), ReportHelpAsync);
        }

        // ---- список ----

        private static List<(ReportSample sample, JObject outline, string error)> _sampleOutlines;

        private static List<(ReportSample sample, JObject outline, string error)> SampleOutlines()
        {
            if (_sampleOutlines != null)
                return _sampleOutlines;
            var list = new List<(ReportSample, JObject, string)>();
            foreach (var sample in ReportSamples.Entries())
            {
                try
                {
                    list.Add((sample, sample.Format.Outline(ReportSamples.FindSample(sample.Name, sample.Format.Id, out _, out _)), null));
                }
                catch (Exception ex) when (ex is FormatException || ex is System.Xml.XmlException)
                {
                    list.Add((sample, null, ex.Message));
                }
            }
            return _sampleOutlines = list;
        }

        private static IEnumerable<string> BandKinds(JObject outline)
        {
            IEnumerable<string> Walk(JToken bands) => bands == null ? Enumerable.Empty<string>() : bands.SelectMany(b => new[] { (string)b["kind"] + (b["bands"] != null ? "+вложенные" : "") }.Concat(Walk(b["bands"])));
            return outline["pages"] != null ? outline["pages"].SelectMany(p => Walk(p["bands"])) : Walk(outline["bands"]);
        }

        private async Task<McpToolResult> FindReportsAsync(JObject args, CancellationToken ct)
        {
            var filter = Optional(args, "name");
            var max = Clamp(Int(args, "max", 200), 1, 1000);
            if (Bool(args, "samples", false))
            {
                var table = new PilotTable { Columns = new[] { "sample", "format", "parameters", "bands", "scriptLines" } };
                foreach (var (sample, outline, _) in SampleOutlines())
                {
                    if (filter != null && sample.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    table.Rows.Add(new object[]
                    {
                        sample.Name,
                        sample.Format.Id,
                        outline == null ? "" : string.Join(", ", ((JArray)outline["parameters"]).Select(p => (string)p["name"] + ":" + (string)p["type"])),
                        outline == null ? "" : string.Join(", ", BandKinds(outline)),
                        outline == null ? 0 : (int)outline["script"]["lines"],
                    });
                }
                table.Total = table.Rows.Count;
                table.Note = "Образец открывай через open_report sample=<имя>; устройство образца видно сразу в ответе";
                return TableResult(table, "Образцы отчётов");
            }

            // Поиск отчёты не видит (служебные объекты): обходим дерево от корня отчётов.
            PilotTable found;
            try
            {
                found = await _gateway.WalkTreeAsync(ReportRootId, 6, ReportTypeName, 1000,
                    new Projection { Fields = new[] { "id", "name", "path", "created", "creator", "modified", "files", "size" }, Attributes = new[] { ReportSourceTypesAttribute } }, ct).ConfigureAwait(false);
            }
            catch (PilotToolException ex) when (ex.Message.IndexOf("тип", StringComparison.OrdinalIgnoreCase) >= 0 || ex.Message.IndexOf("не существует", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                throw new PilotToolException("В этой базе нет корня или типа отчётов (" + ReportTypeName + "). Образцы формата: find_reports samples=true. " + ex.Message);
            }

            var nameColumn = Array.IndexOf(found.Columns, "name");
            var rows = found.Rows.Where(r => filter == null || (nameColumn >= 0 && Cells.Text(r[nameColumn]).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)).Take(max).ToList();
            // Колонка с типами-источниками называется системным именем атрибута с GUID: для модели переименована.
            var result = new PilotTable { Columns = found.Columns.Select(c => c == ReportSourceTypesAttribute ? "sourceTypes" : c).ToArray(), Total = found.Total, Note = found.Note };
            result.Rows.AddRange(rows);
            if (rows.Count == 0)
                result.Note = (result.Note == null ? "" : result.Note + ". ") + "Отчётов" + (filter == null ? "" : " с «" + filter + "» в имени") + " не найдено. Образцы формата: find_reports samples=true";
            return TableResult(result, "Отчёты");
        }

        // ---- открыть ----

        private async Task<McpToolResult> OpenReportAsync(JObject args, CancellationToken ct)
        {
            var drafts = ReportDrafts.Current ?? throw new PilotToolException("Рабочие копии отчётов здесь недоступны: нужна беседа чата.");
            var sample = Optional(args, "sample");
            var idText = Optional(args, "id");
            if ((sample == null) == (idText == null))
                throw new PilotToolException("Передай одно из двух: id отчёта (find_reports) или sample (образец, find_reports samples=true).");

            ReportDraft draft;
            if (sample != null)
            {
                var content = ReportSamples.FindSample(sample, null, out var resolvedSample, out var candidates);
                if (content == null)
                    throw new PilotToolException(candidates.Count == 0
                        ? "Образца «" + sample + "» нет. Список: find_reports samples=true."
                        : "Под «" + sample + "» подходит несколько образцов: " + string.Join("; ", candidates) + ". Назови точнее.");
                draft = drafts.Add(resolvedSample.Name, content);
                draft.Source = "sample";
                draft.SourceName = resolvedSample.Name;
                draft.FileName = resolvedSample.Name + resolvedSample.Format.Extension;
            }
            else
            {
                var id = GuidArg(args, "id");
                var files = await _gateway.GetFilesTableAsync(new[] { id }, false, ct).ConfigureAwait(false);
                int Column(string name) => Array.IndexOf(files.Columns, name);
                var nameColumn = Column("name");
                var fileColumn = Column("fileId");
                var objectColumn = Column("object");
                var modifiedColumn = Column("modified");
                var reportFiles = files.Rows.Where(r => ReportFormats.ByFileName(Cells.Text(r[nameColumn])) != null).ToList();
                var wanted = Optional(args, "file");
                if (wanted != null)
                    reportFiles = reportFiles.Where(r => string.Equals(Cells.Text(r[nameColumn]), wanted, StringComparison.OrdinalIgnoreCase)).ToList();
                if (reportFiles.Count == 0)
                    throw new PilotToolException("У объекта нет файла отчёта (.frx или .repx)" + (wanted == null ? "" : " с именем " + wanted) + (files.Rows.Count > 0 ? " (файлы: " + string.Join(", ", files.Rows.Select(r => Cells.Text(r[nameColumn]))) + ")" : "") + ". Это точно объект-отчёт? find_reports.");
                // клиент строит по расширению: если у объекта есть .frx, отчёт открывает FastReport, поэтому берём его первым
                var chosen = reportFiles.OrderBy(r => ReportFormats.ByFileName(Cells.Text(r[nameColumn])).Id == "frx" ? 0 : 1)
                    .ThenByDescending(r => modifiedColumn >= 0 ? Cells.Text(r[modifiedColumn]) : "").First();
                var fileId = Guid.Parse(Cells.Text(chosen[fileColumn]));
                var data = await _gateway.ReadFileAsync(id, fileId, MaxReportBytes, ct).ConfigureAwait(false);
                if (data.TooLarge || data.Bytes == null)
                    throw new PilotToolException("Файл отчёта больше " + MaxReportBytes / 1048576 + " МБ: " + data.Size + " байт. Так большие отчёты не правят.");
                draft = drafts.Add(objectColumn >= 0 ? Cells.Text(chosen[objectColumn]) : data.Name, (ReportFormats.ByFileName(Cells.Text(chosen[nameColumn])) ?? ReportFormats.Repx).Decode(data.Bytes));
                draft.Source = "object";
                draft.ObjectId = id;
                draft.FileId = fileId;
                draft.FileName = data.Name ?? Cells.Text(chosen[nameColumn]);
                draft.SourceName = draft.FileName;
                var details = await _gateway.GetObjectAsync(id, ct).ConfigureAwait(false);
                if (details.Attributes != null && details.Attributes.TryGetValue(ReportSourceTypesAttribute, out var types) && types != null)
                    draft.SourceTypes = Convert.ToString(types, CultureInfo.InvariantCulture);
            }
            return Describe(draft);
        }

        private static McpToolResult Describe(ReportDraft draft)
        {
            var answer = new JObject
            {
                ["draft"] = draft.Id,
                ["name"] = draft.Name,
                ["source"] = draft.Source == "sample" ? "образец" : "объект Pilot",
                ["file"] = draft.FileName,
                ["format"] = draft.Format.Id,
                ["chars"] = draft.Content.Length,
            };
            if (draft.ObjectId != null)
                answer["objectId"] = draft.ObjectId.ToString();
            if (!string.IsNullOrWhiteSpace(draft.SourceTypes))
                answer["sourceTypes"] = draft.SourceTypes;
            try
            {
                answer["outline"] = draft.Format.Outline(draft.Content);
            }
            catch (Exception ex) when (ex is FormatException || ex is System.Xml.XmlException)
            {
                answer["outlineError"] = "Устройство отчёта не разобрано: " + ex.Message;
            }
            var issues = draft.Format.Validate(draft.Content);
            answer["validation"] = Summary(issues);
            answer["next"] = "get_report draft=" + draft.Id + " part=script|element:Имя; правки patch_report; сохранение save_report. Справка: report_help.";
            return McpToolResult.Ok(answer.ToString(Newtonsoft.Json.Formatting.None));
        }

        private static JObject Summary(List<ReportIssue> issues)
        {
            var summary = new JObject
            {
                ["errors"] = issues.Count(i => i.IsError),
                ["warnings"] = issues.Count(i => !i.IsError),
            };
            if (issues.Count > 0)
            {
                summary["issues"] = new JArray(issues.OrderByDescending(i => i.IsError).Take(IssuesShown).Select(i => i.ToJson()));
                if (issues.Count > IssuesShown)
                    summary["more"] = issues.Count - IssuesShown;
            }
            return summary;
        }

        // ---- читать ----

        private static ReportDraft DraftOf(JObject args) =>
            (ReportDrafts.Current ?? throw new PilotToolException("Рабочие копии отчётов здесь недоступны: нужна беседа чата.")).Get(Required(args, "draft"));

        private Task<McpToolResult> GetReportAsync(JObject args, CancellationToken ct)
        {
            ReportDraft draft;
            try
            {
                draft = DraftOf(args);
                var part = (Optional(args, "part") ?? "outline").Trim();
                var answer = new JObject { ["draft"] = draft.Id, ["part"] = part, ["revision"] = draft.Revision };

                if (part.Equals("outline", StringComparison.OrdinalIgnoreCase))
                {
                    answer["outline"] = draft.Format.Outline(draft.Content);
                }
                else if (part.Equals("script", StringComparison.OrdinalIgnoreCase))
                {
                    var lines = draft.Format.GetScript(draft.Content).Replace("\r\n", "\n").Split('\n');
                    var from = Math.Max(1, Int(args, "from", 1));
                    var count = Clamp(Int(args, "lines", ScriptLinesDefault), 1, ScriptLinesMax);
                    var shown = lines.Skip(from - 1).Take(count).ToList();
                    answer["totalLines"] = lines.Length == 1 && lines[0].Length == 0 ? 0 : lines.Length;
                    answer["from"] = from;
                    answer["lines"] = new JArray(shown);
                    answer["nextFrom"] = from - 1 + shown.Count < lines.Length ? (JToken)(from + shown.Count) : JValue.CreateNull();
                    answer["script"] = string.Join("\n", shown.Select((l, i) => (from + i).ToString(CultureInfo.InvariantCulture).PadLeft(4) + "| " + l));
                    if (from - 1 + shown.Count < lines.Length)
                        answer["next"] = "Дальше: from=" + (from + shown.Count);
                }
                else if (part.Equals("xml", StringComparison.OrdinalIgnoreCase))
                {
                    var text = draft.Format.WithoutScript(draft.Content, "…скрипт: part=script…");
                    var offset = Math.Max(0, Int(args, "offset", 0));
                    var limit = Clamp(Int(args, "limit", ReportXmlChunk), 200, ReportXmlChunkMax);
                    answer["totalChars"] = text.Length;
                    answer["offset"] = offset;
                    answer["xml"] = offset >= text.Length ? "" : text.Substring(offset, Math.Min(limit, text.Length - offset));
                    answer["nextOffset"] = offset < text.Length - limit ? (JToken)(offset + limit) : JValue.CreateNull();
                    if (offset < text.Length - limit)
                        answer["next"] = "Дальше: offset=" + (offset + limit);
                }
                else if (part.StartsWith("element:", StringComparison.OrdinalIgnoreCase))
                {
                    var name = part.Substring("element:".Length).Trim();
                    var element = XmlSpans.FindByName(XmlSpans.Parse(draft.Content), name) ?? throw new PilotToolException("Элемента с Name=\"" + name + "\" нет. Имена: get_report part=outline.");
                    if (element.Parent == null)
                        throw new PilotToolException("Корень читай через part=outline, part=xml (файл без скрипта) и part=script.");
                    var xml = draft.Content.Substring(element.Start, element.End - element.Start);
                    if (xml.Length > ReportXmlChunkMax)
                    {
                        answer["truncated"] = true;
                        xml = xml.Substring(0, ReportXmlChunkMax) + "…";
                    }
                    answer["xml"] = xml;
                    answer["line"] = XmlSpans.LineOf(draft.Content, element.Start);
                }
                else
                    throw new PilotToolException("Неизвестная часть «" + part + "». Можно: outline, script, xml, element:Имя.");
                return Task.FromResult(McpToolResult.Ok(answer.ToString(Newtonsoft.Json.Formatting.None)));
            }
            catch (ReportEditException ex)
            {
                throw new PilotToolException(ex.Message);
            }
            catch (Exception ex) when (ex is FormatException || ex is System.Xml.XmlException)
            {
                throw new PilotToolException("Отчёт не разбирается как XML: " + ex.Message + " Чтобы увидеть проблемы: validate_report.");
            }
        }

        // ---- править и проверять ----

        private Task<McpToolResult> PatchReportAsync(JObject args, CancellationToken ct)
        {
            try
            {
                var draft = DraftOf(args);
                var log = new List<string>();
                if (Bool(args, "undo", false))
                {
                    if (!draft.Undo())
                        throw new PilotToolException("Отменять нечего: правок в этой копии не было.");
                    log.Add("последняя правка отменена");
                }
                else
                {
                    var before = draft.Content;
                    var changed = ReportPatch.Apply(draft.Format, before, args["edits"] as JArray, log);
                    if (changed == before)
                        log.Add("текст отчёта не изменился");
                    else
                        draft.Set(changed);
                }

                var issues = draft.Format.Validate(draft.Content);
                var diff = ReportDiff.Compare(draft.Format, draft.BaseContent, draft.Content);
                var answer = new JObject
                {
                    ["draft"] = draft.Id,
                    ["revision"] = draft.Revision,
                    ["chars"] = draft.Content.Length,
                    ["applied"] = new JArray(log),
                    ["changesSinceOpen"] = diff.Summary(),
                    ["validation"] = Summary(issues),
                };
                if (draft.CanUndo)
                    answer["canUndo"] = true;
                return Task.FromResult(McpToolResult.Ok(answer.ToString(Newtonsoft.Json.Formatting.None)));
            }
            catch (ReportEditException ex)
            {
                throw new PilotToolException(ex.Message);
            }
        }

        private Task<McpToolResult> ValidateReportAsync(JObject args, CancellationToken ct)
        {
            try
            {
                var draft = DraftOf(args);
                var issues = draft.Format.Validate(draft.Content);
                var answer = new JObject { ["draft"] = draft.Id, ["ok"] = issues.All(i => !i.IsError), ["validation"] = Summary(issues) };
                answer["note"] = "Проверена только запись отчёта; откроется ли он в клиенте и какие данные покажет, видно только там.";
                return Task.FromResult(McpToolResult.Ok(answer.ToString(Newtonsoft.Json.Formatting.None)));
            }
            catch (ReportEditException ex)
            {
                throw new PilotToolException(ex.Message);
            }
        }

        private Task<McpToolResult> ReportHelpAsync(JObject args, CancellationToken ct)
        {
            var text = ReportHelp.Get(Optional(args, "topic"));
            if (text == null)
                throw new PilotToolException("Нет темы «" + Optional(args, "topic") + "». Можно: " + string.Join(", ", ReportHelp.Topics) + ".");
            return Task.FromResult(McpToolResult.Ok(text));
        }

        // ---- сохранить ----

        private async Task<McpToolResult> SaveReportAsync(JObject args, CancellationToken ct)
        {
            ReportDraft draft;
            try
            {
                draft = DraftOf(args);
            }
            catch (ReportEditException ex)
            {
                throw new PilotToolException(ex.Message);
            }

            var issues = draft.Format.Validate(draft.Content);
            var errors = issues.Where(i => i.IsError).ToList();
            if (errors.Count > 0 && !Bool(args, "force", false))
                return McpToolResult.Error(new JObject
                {
                    ["saved"] = false,
                    ["reason"] = "Проверка нашла ошибки: " + errors.Count + ". Исправь через patch_report или повтори с force=true, если уверен.",
                    ["validation"] = Summary(issues),
                }.ToString(Newtonsoft.Json.Formatting.None));

            var request = new SaveReportRequest
            {
                NewObjectId = Guid.NewGuid(),
                Content = draft.Format.Encode(draft.Content),
                ParentId = Optional(args, "parentId") == null ? (Guid?)null : GuidArg(args, "parentId"),
            };
            var idText = Optional(args, "id");
            var summary = new List<string>();
            if (args["types"] != null && args["types"].Type != JTokenType.Null)
            {
                request.SourceTypes = Strings(args, "types");
                if (request.SourceTypes.Length == 0)
                    throw new PilotToolException("types пуст: перечисли системные имена типов (list_types) или не передавай параметр.");
            }
            if (idText != null)
            {
                request.ObjectId = GuidArg(args, "id");
                request.Name = draft.Name;
                request.FileName = draft.FileName;
                if (draft.ObjectId == request.ObjectId)
                    request.ExpectedFileId = draft.FileId;
                summary.Add("Новая версия файла существующего отчёта; прежняя остаётся в истории объекта");
            }
            else
            {
                var name = Optional(args, "name") ?? throw new PilotToolException("Для нового отчёта нужно name; чтобы перезаписать существующий, передай id.");
                request.Name = name;
                request.FileName = name.EndsWith(draft.Format.Extension, StringComparison.OrdinalIgnoreCase) ? name : name + draft.Format.Extension;
            }

            var typesFromFile = false;
            if (request.SourceTypes == null && idText == null && draft.Format.Id == "frx")
            {
                // «Добавить отчёт с диска» берёт типы из параметра source_types_names, так делаем и мы.
                var fromFile = FrxXml.SourceTypes(draft.Content);
                if (fromFile.Length > 0)
                {
                    request.SourceTypes = fromFile;
                    typesFromFile = true;
                }
            }
            if (request.SourceTypes != null)
                summary.Add("Типы для меню «Построить отчёт»: " + string.Join("; ", request.SourceTypes) + (typesFromFile ? " (из параметра source_types_names отчёта)" : ""));
            else if (idText == null)
                summary.Add("Типы для меню «Построить отчёт» не заданы: отчёт будет только в списке отчётов (параметр types)");

            var diff = ReportDiff.Compare(draft.Format, draft.BaseContent, draft.Content);
            summary.Add("Формат: " + draft.Format.Title);
            summary.Add("Размер: " + draft.Content.Length.ToString("N0", CultureInfo.GetCultureInfo("ru-RU")) + " символов");
            summary.Add("Проверка: ошибок " + errors.Count + ", предупреждений " + (issues.Count - errors.Count));
            foreach (var issue in errors.Take(3))
                summary.Add("  ошибка: " + issue.Message);
            if (draft.Source == "sample" || idText == null)
                summary.Add("Основа: " + (draft.Source == "sample" ? "образец «" + draft.SourceName + "»" : "объект Pilot"));
            summary.Add("Изменения с момента открытия: " + diff.Summary());
            summary.AddRange(diff.Preview.Take(6).Select(l => "  " + l));
            request.Summary = summary.ToArray();

            var result = await WriteAsync(() => _gateway.PlanSaveReportAsync(request, ct), "save_report", ct, Bool(args, "dryRun", false)).ConfigureAwait(false);
            if (!result.IsError && !Bool(args, "dryRun", false))
            {
                try
                {
                    var json = JObject.Parse(result.Text);
                    if ((bool?)json["applied"] == true)
                        draft.MarkSaved(request.ObjectId ?? request.NewObjectId, request.Name);
                }
                catch (Newtonsoft.Json.JsonException)
                {
                }
            }
            return result;
        }
    }
}
