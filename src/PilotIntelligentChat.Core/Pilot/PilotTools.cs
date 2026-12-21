using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Tools;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>
    /// Инструменты Pilot для агента. Данные берутся у <see cref="IPilotGateway"/>, запись идёт только через карточку подтверждения.
    /// Инструменты разбиты на группы (<see cref="PilotToolGroups"/>): пользователь включает и выключает их флажками в настройках,
    /// выключенная группа не попадает в список инструментов модели и не вызывается.
    /// </summary>
    public sealed partial class PilotTools : IMcpToolProvider, IToolCatalog
    {
        public const string ReadOnlyRefusal = WriteModeSwitch.ReadOnlyRefusal;

        private static readonly TimeSpan DefaultConfirmTimeout = TimeSpan.FromMinutes(2);

        private readonly IPilotGateway _gateway;
        private readonly IConfirmationService _confirmations;
        private readonly WriteModeSwitch _mode;
        private readonly TimeSpan _confirmTimeout;
        private readonly Action<string, object> _log;
        private readonly Func<string, bool> _groupEnabled;
        private readonly Func<FolderPolicy> _filePolicy;
        private readonly IReadOnlyList<ToolEntry> _entries;
        private readonly IReadOnlyList<McpToolDefinition> _all;

        public PilotTools(IPilotGateway gateway, IConfirmationService confirmations, WriteModeSwitch mode,
            Action<string, object> log = null, TimeSpan? confirmTimeout = null, Func<string, bool> groupEnabled = null,
            Func<FolderPolicy> filePolicy = null)
        {
            _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
            _confirmations = confirmations ?? throw new ArgumentNullException(nameof(confirmations));
            _mode = mode ?? throw new ArgumentNullException(nameof(mode));
            _log = log;
            _confirmTimeout = confirmTimeout ?? DefaultConfirmTimeout;
            _groupEnabled = groupEnabled ?? (id => true);
            _filePolicy = filePolicy ?? (() => null);

            var entries = new List<ToolEntry>();
            entries.AddRange(ReadEntries());
            entries.AddRange(FilesEntries());
            entries.AddRange(RemarksEntries());
            entries.AddRange(ReportsEntries());
            entries.AddRange(ClientEntries());
            entries.AddRange(EditEntries());
            entries.AddRange(WorkEntries());
            _entries = entries;
            _all = entries.Select(e => e.Definition).ToList();
            _mode.Changed += (s, e) => ToolsChanged?.Invoke(this, EventArgs.Empty);
        }

        public event EventHandler ToolsChanged;

        internal ToolSet CreateScriptSetTools(DataSetStore store) =>
            DataSetTools.Create(store, null, _mode, _confirmations, _log);

        /// <summary>Все инструменты, в том числе скрытые в режиме «только чтение» и выключенными группами. Нужен документации и тестам.</summary>
        public IReadOnlyList<McpToolDefinition> AllTools => _all;

        /// <summary>Группа каждого инструмента: по ней настройки и тесты находят, что включено.</summary>
        public string GroupOf(string toolName) => _entries.FirstOrDefault(e => e.Definition.Name == toolName)?.Group;

        public IReadOnlyList<McpToolDefinition> ListTools() =>
            _entries.Where(e => _groupEnabled(e.Group) && (e.Definition.ReadOnly || _mode.Mode == WriteMode.ReadWrite))
                .Select(e => e.Definition).ToList();

        public async Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            var entry = _entries.FirstOrDefault(e => e.Definition.Name == name);
            if (entry == null)
                return McpToolResult.Error("Неизвестный инструмент: " + name);
            if (!_groupEnabled(entry.Group))
                return McpToolResult.Error("Группа инструментов «" + PilotToolGroups.TitleOf(entry.Group) + "» выключена в настройках чата (вкладка «Доступ»). Скажи об этом пользователю.");
            if (!entry.Definition.ReadOnly && _mode.Mode == WriteMode.ReadOnly)
            {
                _log?.Invoke("write-refused", new { tool = name, reason = "read-only" });
                return McpToolResult.Error(ReadOnlyRefusal);
            }

            try
            {
                return await entry.Handler(arguments ?? new JObject(), cancellation).ConfigureAwait(false);
            }
            catch (PilotToolException ex)
            {
                LogToolError(name, ex.Code ?? "refused", ex.Message);
                return McpToolResult.Error(ex.Message);
            }
            catch (ToolFailure ex)
            {
                LogToolError(name, ex.Declined ? "declined" : "tool-failure", ex.Message);
                return ex.Declined ? McpToolResult.Refused(ex.Message) : McpToolResult.Error(ex.Message);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException) && LogToolError(name, ex.GetType().Name, ex.Message))
            {
                throw; // фильтр только пишет в журнал, исключение уходит выше как раньше
            }
        }

        private const int LoggedErrorChars = 200;

        /// <summary>
        /// Причина отказа инструмента в журнал чата: имя инструмента, короткий код и первые знаки текста ошибки. Текст ошибки пишет сам модуль
        /// (без аргументов вызова и без данных объектов), поэтому он безопасен для журнала; общий журнал хранит только «error: true» без причины.
        /// Возвращает false, чтобы годиться в фильтр исключения.
        /// </summary>
        private bool LogToolError(string tool, string code, string message)
        {
            var text = (message ?? "").Replace("\r", " ").Replace("\n", " ");
            _log?.Invoke("tool-error", new { tool, code, message = text.Length > LoggedErrorChars ? text.Substring(0, LoggedErrorChars) + "…" : text });
            return false;
        }

        private sealed class ToolEntry
        {
            public McpToolDefinition Definition;
            public string Group;
            public Func<JObject, CancellationToken, Task<McpToolResult>> Handler;
        }

        private static ToolEntry ReadTool(string group, string name, string description, JObject schema, Func<JObject, CancellationToken, Task<McpToolResult>> handler) =>
            new ToolEntry { Group = group, Definition = new McpToolDefinition(name, description, schema, true), Handler = handler };

        private static ToolEntry WriteTool(string group, string name, string description, JObject schema, Func<JObject, CancellationToken, Task<McpToolResult>> handler) =>
            new ToolEntry { Group = group, Definition = new McpToolDefinition(name, description, schema, false), Handler = handler };

        /// <summary>
        /// Инструменты, чья карточка не отключается режимом «Без подтверждений»: bulk_edit (в нём есть удаление), edit_access (права доступа),
        /// delete_files, а также всё, что уходит другим людям: сообщения чата, запросы подписей, задания и процессы.
        /// </summary>
        private static readonly HashSet<string> AlwaysConfirmed = new HashSet<string>(StringComparer.Ordinal)
        {
            "bulk_edit", "edit_access", "delete_files", "chat_send", "request_signatures", "create_task", "create_workflow",
        };

        /// <summary>Значение «decision» в журнале: Approved только если пользователь сам подтвердил карточку, AutoApproved в режиме «Без подтверждений».</summary>
        public static string ConfirmationLabel(ConfirmationDecision decision, bool withoutCard) =>
            decision == ConfirmationDecision.Approved && withoutCard ? "AutoApproved" : decision.ToString();

        /// <summary>true: карточка этого инструмента показывается даже в режиме «Без подтверждений».</summary>
        public static bool AlwaysAsksConfirmation(string tool) => AlwaysConfirmed.Contains(tool);

        /// <summary>План → карточка подтверждения в клиенте → исполнение → ожидание ответа сервера.</summary>
        private async Task<McpToolResult> WriteAsync(Func<Task<WritePlan>> plan, string tool, CancellationToken ct, bool dryRun = false)
        {
            var prepared = await plan().ConfigureAwait(false);
            if (dryRun)
                return McpToolResult.Ok(new { dryRun = true, title = prepared.Title, willShowUser = prepared.Lines, hint = "Ничего не изменено. Повтори вызов без dryRun, чтобы пользователь увидел карточку и подтвердил." });

            if (prepared.NothingToDo != null)
                return McpToolResult.Ok(new { applied = false, nothingToDo = true, message = prepared.NothingToDo });

            // В режиме «Без подтверждений» обычные изменения идут без карточки, а опасные (удаление, права, рассылки людям) подтверждаются всегда.
            var request = new ConfirmationRequest { Title = prepared.Title, Lines = prepared.Lines };
            var withoutCard = !AlwaysConfirmed.Contains(tool) && _mode.AutoApprove;
            var decision = AlwaysConfirmed.Contains(tool)
                ? await _confirmations.RequestAsync(request, _confirmTimeout, ct).ConfigureAwait(false)
                : await _mode.ConfirmWriteAsync(_confirmations, request, _confirmTimeout, ct, _log, tool).ConfigureAwait(false);
            // Разрешение без карточки («Без подтверждений») в журнале отличается от нажатия «Подтвердить» пользователем.
            _log?.Invoke("confirmation", new { tool, decision = ConfirmationLabel(decision, withoutCard) });

            switch (decision)
            {
                case ConfirmationDecision.Rejected:
                    return McpToolResult.Refused("Пользователь отклонил изменение в окне клиента Pilot. Не повторяй запрос без новой просьбы пользователя.");
                case ConfirmationDecision.TimedOut:
                    return McpToolResult.Refused("Пользователь не ответил на запрос подтверждения за " + _confirmTimeout.TotalMinutes.ToString("0.#") + " мин. Изменение не выполнено.");
                case ConfirmationDecision.Cancelled:
                    return McpToolResult.Refused("Подтверждение отменено (клиент Pilot закрывается или чат остановлен). Изменение не выполнено.");
            }

            // Пока карточка висела, пользователь мог вернуть режим «только чтение».
            if (_mode.Mode == WriteMode.ReadOnly)
                return McpToolResult.Error(ReadOnlyRefusal + " Изменение не выполнено.");

            var outcome = await _gateway.ApplyAsync(prepared, ct).ConfigureAwait(false);
            if (outcome.Report != null)
                return BulkResult(outcome);
            switch (outcome.Status)
            {
                case WriteStatus.Synchronized:
                    return McpToolResult.Ok(new { applied = true, objectId = outcome.ObjectId, message = outcome.Message, settleMs = outcome.SettleMs });
                case WriteStatus.Rejected:
                    return McpToolResult.Error(outcome.Message ?? "Сервер Pilot отклонил изменение. Оно осталось в очереди отправки клиента.");
                default:
                    return McpToolResult.Ok(new { applied = (bool?)null, objectId = outcome.ObjectId, message = outcome.Message ?? "Сервер не подтвердил запись вовремя; изменение в очереди отправки клиента." });
            }
        }

        /// <summary>Итог пачки: сколько принято и сколько нет, подробный отчёт набором (для проверки и выгрузки).</summary>
        private static McpToolResult BulkResult(WriteOutcome outcome)
        {
            var failedRows = outcome.Report.Rows.Where(r => Cells.Text(r[2]) != "ok").Take(15).ToList();
            var answer = new JObject
            {
                ["applied"] = outcome.Status == WriteStatus.Synchronized ? (JToken)true : outcome.Status == WriteStatus.Rejected ? false : JValue.CreateNull(),
                ["done"] = outcome.Done,
                ["failed"] = outcome.Failed,
            };
            if (!string.IsNullOrEmpty(outcome.Message))
                answer["message"] = outcome.Message;
            if (failedRows.Count > 0)
                answer["problems"] = DataSetPublisher.Page(null, outcome.Report.Columns, failedRows, 0, outcome.Failed);
            if (outcome.Report.Rows.Count > 0)
                answer["report"] = DataSetPublisher.Publish(outcome.Report.Columns, outcome.Report.Rows, "Отчёт о записи", 5);
            var json = answer.ToString(Newtonsoft.Json.Formatting.None);
            return outcome.Status == WriteStatus.Rejected ? McpToolResult.Error(json) : McpToolResult.Ok(json);
        }

        // ---- разбор аргументов ----

        private static string Value(JObject args)
        {
            var token = args["value"];
            if (token == null || token.Type == JTokenType.Null)
                throw new PilotToolException("Не задан параметр value");
            return token.Type == JTokenType.String ? (string)token : token.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static IDictionary<string, string> Attributes(JObject args, string name = "attributes")
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (args[name] is JObject attributes)
            {
                foreach (var property in attributes.Properties())
                    result[property.Name] = property.Value.Type == JTokenType.String ? (string)property.Value : property.Value.ToString(Newtonsoft.Json.Formatting.None);
            }
            return result;
        }

        private static string Required(JObject args, string name)
        {
            var value = (string)args[name];
            if (string.IsNullOrWhiteSpace(value))
                throw new PilotToolException("Не задан параметр " + name);
            return value;
        }

        private static string Optional(JObject args, string name)
        {
            var token = args[name];
            if (token == null || token.Type == JTokenType.Null)
                return null;
            var text = token.Type == JTokenType.String ? (string)token : token.ToString(Newtonsoft.Json.Formatting.None);
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }

        private static Guid GuidArg(JObject args, string name)
        {
            if (!Guid.TryParse(Required(args, name), out var id))
                throw new PilotToolException("Параметр " + name + " не GUID");
            return id;
        }

        private static int Int(JObject args, string name, int fallback)
        {
            var token = args[name];
            if (token == null)
                return fallback;
            if (token.Type == JTokenType.Integer)
                return (int)token;
            return int.TryParse((string)token, out var parsed) ? parsed : fallback;
        }

        private static bool Bool(JObject args, string name, bool fallback)
        {
            var token = args[name];
            if (token == null || token.Type == JTokenType.Null)
                return fallback;
            if (token.Type == JTokenType.Boolean)
                return (bool)token;
            return bool.TryParse((string)token, out var parsed) ? parsed : fallback;
        }

        private static int Clamp(int value, int min, int max) => Math.Max(min, Math.Min(max, value));

        /// <summary>Список строк: массив JSON или одна строка через запятую или точку с запятой.</summary>
        private static string[] Strings(JObject args, string name)
        {
            var token = args[name];
            if (token == null || token.Type == JTokenType.Null)
                return new string[0];
            IEnumerable<string> raw = token is JArray array
                ? array.Select(t => t.Type == JTokenType.String ? (string)t : t.ToString(Newtonsoft.Json.Formatting.None))
                : new[] { token.Type == JTokenType.String ? (string)token : token.ToString(Newtonsoft.Json.Formatting.None) }
                    .SelectMany(v => v.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            return raw.Select(v => (v ?? "").Trim()).Where(v => v.Length > 0).ToArray();
        }

        /// <summary>Дата или дата со временем в ISO. Дата без времени в верхней границе включает весь этот день.</summary>
        private static DateTime? Date(JObject args, string name, bool endOfDay = false)
        {
            var raw = Optional(args, name);
            if (raw == null)
                return null;
            if (!DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
                throw new PilotToolException("Параметр " + name + ": «" + raw + "» не дата. Нужен формат 2026-12-31 или 2026-12-31T18:00.");
            return endOfDay && raw.IndexOf(':') < 0 ? parsed.Date.AddDays(1) : parsed;
        }

        /// <summary>
        /// Объекты из аргументов: ids (массив или строка), id или набор результатов set (колонка idColumn, по умолчанию id).
        /// Одинаковые id отбрасываются, порядок сохраняется.
        /// </summary>
        private static Guid[] ObjectIds(JObject args, int max, bool required = true)
        {
            var found = new List<Guid>();
            foreach (var raw in Strings(args, "ids"))
            {
                if (!Guid.TryParse(raw, out var id))
                    throw new PilotToolException("В ids есть не GUID: «" + raw + "».");
                found.Add(id);
            }
            var single = Optional(args, "id");
            if (single != null)
            {
                if (!Guid.TryParse(single, out var id))
                    throw new PilotToolException("Параметр id не GUID");
                found.Add(id);
            }

            var setId = Optional(args, "set");
            if (setId != null)
            {
                var store = DataSetScope.Current ?? throw new PilotToolException("Наборы результатов здесь недоступны: передай ids.");
                var set = store.Get(setId);
                var column = Optional(args, "idColumn") ?? "id";
                var index = set.ColumnIndex(column);
                foreach (var row in set.Rows)
                {
                    var text = Cells.Text(row[index]);
                    if (Guid.TryParse(text, out var id))
                        found.Add(id);
                }
            }

            var distinct = found.Distinct().ToArray();
            if (distinct.Length == 0 && required)
                throw new PilotToolException("Укажи объекты: ids, id или set (набор с колонкой id).");
            if (distinct.Length > max)
                throw new PilotToolException("За один вызов не больше " + max + " объектов, передано " + distinct.Length + ". Разбей на части (set_transform: limit и skip).");
            return distinct;
        }

        private static Projection ProjectionOf(JObject args, params string[] defaultFields)
        {
            var fields = Strings(args, "fields");
            var known = Projection.KnownFields;
            var resolved = new List<string>();
            foreach (var field in fields)
            {
                var match = known.FirstOrDefault(k => string.Equals(k, field, StringComparison.OrdinalIgnoreCase));
                if (match == null)
                    throw new PilotToolException("Нет поля «" + field + "». Доступны: " + string.Join(", ", known) + ". Атрибуты типа задавай в параметре attributes.");
                if (!resolved.Contains(match))
                    resolved.Add(match);
            }
            return new Projection
            {
                Fields = resolved.Count > 0 ? resolved.ToArray() : (defaultFields.Length > 0 ? defaultFields : null),
                Attributes = Strings(args, "attributes"),
            };
        }

        /// <summary>
        /// Таблица шлюза → ответ инструмента: первые строки в ответе, всё остальное набором результатов (set_view, set_transform, set_export).
        /// </summary>
        private static McpToolResult TableResult(PilotTable table, string title, int previewRows = DataSetPublisher.DefaultPreviewRows)
        {
            var notes = new List<string>();
            if (!string.IsNullOrEmpty(table.Note))
                notes.Add(table.Note);
            if (table.Total > table.Rows.Count)
                notes.Add("Сервер нашёл " + table.Total + ", в наборе " + table.Rows.Count + ": сузь условия или подними max");
            var json = DataSetPublisher.Publish(table.Columns, table.Rows, title, previewRows, notes.Count == 0 ? null : string.Join(". ", notes));
            if (table.Total > table.Rows.Count)
                json["sourceTotal"] = table.Total;
            return McpToolResult.Ok(json.ToString(Newtonsoft.Json.Formatting.None));
        }

        private static JObject Schema(JObject properties, params string[] required)
        {
            var schema = new JObject { ["type"] = "object", ["properties"] = properties };
            if (required.Length > 0)
                schema["required"] = new JArray(required);
            return schema;
        }

        private static JObject Str(string description = null)
        {
            var property = new JObject { ["type"] = "string" };
            if (description != null)
                property["description"] = description;
            return property;
        }

        private static JObject Num(string description) => new JObject { ["type"] = "integer", ["description"] = description };

        private static JObject Flag(string description) => new JObject { ["type"] = "boolean", ["description"] = description };

        private static JObject StrList(string description) =>
            new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "string" }, ["description"] = description };

        /// <summary>Общие параметры «какие объекты»: ids, id или набор.</summary>
        private static void AddObjectSelectors(JObject properties)
        {
            properties["ids"] = StrList("GUID объектов");
            properties["set"] = Str("Набор результатов (sN): объекты из его колонки id");
        }

        /// <summary>Общие параметры «какие колонки».</summary>
        private static void AddProjection(JObject properties)
        {
            properties["fields"] = StrList("Поля: " + string.Join(", ", Projection.KnownFields) + ". По умолчанию: " + string.Join(", ", Projection.DefaultFields));
            properties["attributes"] = StrList("Атрибуты колонками: имена из get_type; «*» все");
        }
    }
}
