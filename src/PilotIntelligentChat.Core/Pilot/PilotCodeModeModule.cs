using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Tools;
using NetIntelligentChat.Parquet;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>Формат ответов в скриптах встроенного агента, ACP и внешнего MCP.</summary>
    public sealed class PilotCodeModeModule : IToolModule
    {
        private readonly string _storage;

        public PilotCodeModeModule() : this(Environment.GetEnvironmentVariable("PILOT_PARQUET")) { }

        public PilotCodeModeModule(bool parquet) : this(parquet ? "true" : "false") { }

        public PilotCodeModeModule(string storage) => _storage = storage;

        public static CodeModeOptions Options() => new CodeModeOptions { MaxToolCalls = 32, MaxResultChars = 16000 };

        public string Id => "pilot-code-mode";

        public void ContributeTools(ToolModuleContext context)
        {
            if (context.DataSets != null && ParquetTable.ShouldStore(_storage, int.MaxValue))
                context.DataSets.PageFactory = (columns, rows) => ParquetTable.ShouldStore(_storage, rows.Count)
                    ? new ParquetPages(columns, rows) : null;

            for (var i = 0; i < context.Providers.Count; i++)
            {
                var provider = context.Providers[i];
                // Во встроенном сеансе оборачивается весь каталог один раз.
                if (provider is PilotExternalTools external)
                    provider = external.Tools;
                if (provider is PilotTools || provider is ToolSet sets && sets.AllTools.Any(t => t.Name == "set_view"))
                    context.Providers[i] = new StructuredTools(provider, context.DataSets);
            }
        }

        // Сжатый буфер принадлежит одной беседе. На диск данные клиента не выгружаются.
        private sealed class ParquetPages : IDataSetPages, IDataSetScan
        {
            private readonly byte[] _buffer;

            public ParquetPages(string[] columns, IReadOnlyList<object[]> rows)
            {
                using var stream = new MemoryStream();
                ParquetTable.Write(stream, columns, rows);
                _buffer = stream.ToArray();
            }

            public IEnumerable<object[]> Scan(string[] columns)
            {
                using var stream = new MemoryStream(_buffer, writable: false);
                foreach (var row in ParquetTable.Scan(stream, columns)) yield return row;
            }

            public List<object[]> Read(int offset, int limit, string[] columns)
            {
                using var stream = new MemoryStream(_buffer, writable: false);
                return ParquetTable.Read(stream, offset, limit, columns).Rows;
            }
        }

        private sealed class StructuredTools : IMcpToolProvider, IToolDescriber, IPromptNoteSource
        {
            private static readonly int MaxChars = new CodeModeOptions().MaxToolResultChars;
            private readonly IMcpToolProvider _source;
            private readonly DataSetStore _sets;

            public StructuredTools(IMcpToolProvider source, DataSetStore sets)
            {
                _source = source;
                _sets = sets;
            }

            public event EventHandler ToolsChanged
            {
                add => _source.ToolsChanged += value;
                remove => _source.ToolsChanged -= value;
            }

            public IReadOnlyList<McpToolDefinition> ListTools() => _source.ListTools();

            public string Describe(string toolName, JObject arguments) =>
                (_source as IToolDescriber)?.Describe(toolName, arguments);

            public string PromptNotes()
            {
                var tools = ListTools();
                if (_source is ToolSet && tools.Any(t => t.Name == "set_transform"))
                    return "describe('set_transform') для полной схемы. Пример steps: [{where:[{column:'children',op:'gt',value:0}]}," +
                        "{group:{by:[],aggs:[{op:'count'},{op:'sum',column:'children',as:'total'}]}}]. После group в items только ключи и агрегаты.";
                if (!(_source is PilotTools)) return null;

                var notes = new List<string>();
                if (tools.Any(t => t.Name == "get_type_schema"))
                    notes.Add("Считай в одном execute, верни итог. get_object({id}) → type, parentId, children (число), files (массив). " +
                        "get_type({name:obj.type}) или get_type_schema({id:obj.id}) по GUID → attributes[{type,obligatory,service}].");
                if (tools.Any(t => t.Name == "get_objects"))
                    notes.Add("get_objects({ids,fields:['id','type','children','files']}) и get_children({id,max:200}) → p.items, children и files числовые. " +
                        "Пока p.nextOffset!=null, p=await tools.set_view({set:p.set,offset:p.nextOffset,limit:200}). Между execute сохраняется set, не переменные.");
                if (tools.Any(t => t.Name == "add_remarks"))
                    notes.Add("Для замечаний изучи describe('add_remarks'). При «не подтверждено» уточни решение пользователя в окне создания, не повторяй вызов.");
                return string.Join("\n", notes);
            }

            public async Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
            {
                var result = await _source.CallAsync(name, arguments, cancellation).ConfigureAwait(false);
                if (result.IsError) return result;

                try
                {
                    var answer = ReadAnswer(name, result.Text);
                    answer["status"] = "ok";
                    if (name == "get_object")
                    {
                        answer["childrenCount"] = answer["children"];
                        answer["filesCount"] = (answer["files"] as JArray)?.Count ?? 0;
                    }
                    if (name == "list_types" && answer["types"] is JObject types)
                        answer["items"] = new JArray(types.Properties().Select(p => new JObject { ["name"] = p.Name, ["title"] = p.Value }));
                    if (answer["items"] is JArray list)
                        answer["count"] = list.Count;

                    AddRecords(answer, name);
                    foreach (var key in new[] { "relations", "history", "access", "selectedSet", "report", "problems" })
                        if (answer[key] is JObject page)
                            AddRecords(page, name);

                    var json = answer.ToString(Formatting.None);
                    return result.Images.Count == 0 ? McpToolResult.Ok(json) : McpToolResult.OkWithImages(json, result.Images);
                }
                catch (ToolFailure ex)
                {
                    return McpToolResult.Error(ex.Message);
                }
                catch (JsonException)
                {
                    return McpToolResult.Error("Некорректный ответ " + name + ". Перед повтором проверь выполненные операции.");
                }
            }

            private static JObject ReadAnswer(string name, string text)
            {
                if (name == "report_help")
                    return new JObject { ["text"] = text };
                // ISO-строки и смещения времени должны пережить повторную сериализацию без преобразований.
                using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
                if (name == "get_path")
                    return new JObject { ["items"] = JArray.Load(reader) };
                return JObject.Load(reader);
            }

            private void AddRecords(JObject page, string name)
            {
                if (!(page["columns"] is JArray columns) || !(page["rows"] is JArray rows))
                    return;

                var names = columns.Values<string>().ToArray();
                if (names.Distinct(StringComparer.Ordinal).Count() != names.Length)
                    throw new ToolFailure("Повторяющиеся имена колонок. Выбери уникальные поля.");
                var offset = (int?)page["offset"] ?? 0;
                var id = (string)page["set"];
                var set = id == null ? null : _sets?.Get(id);
                var data = set?.ReadPage(offset, rows.Count, names);
                var items = new JArray();
                // В rows длинные строки обрезаны для показа. Для расчётов берём исходные ячейки набора.
                var remaining = MaxChars;
                foreach (JArray row in rows)
                {
                    var record = new JObject();
                    for (var i = 0; i < names.Length; i++)
                        record[names[i]] = data == null ? row[i] : new JValue(data[items.Count][i]);
                    remaining -= record.ToString(Formatting.None).Length + 1;
                    if (remaining < 0 && set != null) break;
                    items.Add(record);
                }
                // Проверяем фактическую длину всей страницы с метаданными и совместимым представлением rows.
                page["items"] = items;
                page["offset"] = offset;
                while (true)
                {
                    if (items.Count == 0 && rows.Count > 0 && name == "set_view")
                        throw new ToolFailure("Страница слишком велика. Выбери меньше columns.");
                    if (items.Count < rows.Count)
                        page["rows"] = new JArray(rows.Take(items.Count));
                    page["count"] = items.Count;
                    var more = set != null && offset + items.Count < set.RowCount;
                    page["nextOffset"] = more ? (JToken)(offset + items.Count) : JValue.CreateNull();
                    if (more) page["next"] = offset + items.Count;
                    if (set == null || items.Count == 0 || page.ToString(Formatting.None).Length <= MaxChars)
                        break;
                    var keep = items.Count / 2;
                    while (items.Count > keep) items.RemoveAt(items.Count - 1);
                }
            }
        }
    }
}
