using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using PilotIntelligentChat.Core.Mcp;

namespace PilotIntelligentChat.Core.Pilot
{
    public enum WriteMode
    {
        /// <summary>Агент только читает. Инструменты записи не показываются модели и отвечают отказом.</summary>
        ReadOnly,

        /// <summary>Запись разрешена, но каждое изменение подтверждает пользователь карточкой в клиенте.</summary>
        ReadWrite,
    }

    /// <summary>Переключатель режима записи, общий для окна чата и инструментов.</summary>
    public sealed class WriteModeSwitch
    {
        private int _mode;

        public WriteModeSwitch(WriteMode initial = WriteMode.ReadOnly)
        {
            _mode = (int)initial;
        }

        public WriteMode Mode => (WriteMode)Volatile.Read(ref _mode);

        public event EventHandler Changed;

        public void Set(WriteMode mode)
        {
            if (Interlocked.Exchange(ref _mode, (int)mode) != (int)mode)
                Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Инструменты Pilot для агента. Данные берутся у <see cref="IPilotGateway"/>, запись идёт только через карточку подтверждения.</summary>
    public sealed class PilotTools : IMcpToolProvider
    {
        public const string ReadOnlyRefusal =
            "Запись выключена: чат работает в режиме «Только чтение». Не пытайся изменить данные. " +
            "Если изменение нужно, попроси пользователя включить запись переключателем в окне чата.";

        private static readonly TimeSpan DefaultConfirmTimeout = TimeSpan.FromMinutes(2);

        private readonly IPilotGateway _gateway;
        private readonly IConfirmationService _confirmations;
        private readonly WriteModeSwitch _mode;
        private readonly TimeSpan _confirmTimeout;
        private readonly Action<string, object> _log;
        private readonly IReadOnlyList<McpToolDefinition> _all;

        public PilotTools(IPilotGateway gateway, IConfirmationService confirmations, WriteModeSwitch mode,
            Action<string, object> log = null, TimeSpan? confirmTimeout = null)
        {
            _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
            _confirmations = confirmations ?? throw new ArgumentNullException(nameof(confirmations));
            _mode = mode ?? throw new ArgumentNullException(nameof(mode));
            _log = log;
            _confirmTimeout = confirmTimeout ?? DefaultConfirmTimeout;
            _all = BuildDefinitions();
            _mode.Changed += (s, e) => ToolsChanged?.Invoke(this, EventArgs.Empty);
        }

        public event EventHandler ToolsChanged;

        /// <summary>Все инструменты, в том числе скрытые в режиме «только чтение». Нужен документации и тестам.</summary>
        public IReadOnlyList<McpToolDefinition> AllTools => _all;

        public IReadOnlyList<McpToolDefinition> ListTools() =>
            _mode.Mode == WriteMode.ReadWrite ? _all : _all.Where(t => t.ReadOnly).ToList();

        public async Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            var definition = _all.FirstOrDefault(t => t.Name == name);
            if (definition == null)
                return McpToolResult.Error("Неизвестный инструмент: " + name);
            if (!definition.ReadOnly && _mode.Mode == WriteMode.ReadOnly)
            {
                _log?.Invoke("write-refused", new { tool = name, reason = "read-only" });
                return McpToolResult.Error(ReadOnlyRefusal);
            }

            try
            {
                return await DispatchAsync(name, arguments ?? new JObject(), cancellation).ConfigureAwait(false);
            }
            catch (PilotToolException ex)
            {
                return McpToolResult.Error(ex.Message);
            }
        }

        private async Task<McpToolResult> DispatchAsync(string name, JObject args, CancellationToken ct)
        {
            switch (name)
            {
                case "whoami":
                    return McpToolResult.Ok(await _gateway.GetCurrentUserAsync(ct).ConfigureAwait(false));
                case "search_objects":
                {
                    var query = ((string)args["query"] ?? "").Trim();
                    var type = ((string)args["type"] ?? "").Trim();
                    if (query.Length == 0 && type.Length == 0)
                        throw new PilotToolException("Укажи query (слова для поиска) или type (имя типа из list_types), лучше оба.");
                    return McpToolResult.Ok(await _gateway.SearchAsync(query, type, Clamp(Int(args, "max", 20), 1, 50), ct).ConfigureAwait(false));
                }
                case "get_object":
                    return McpToolResult.Ok(await _gateway.GetObjectAsync(GuidArg(args, "id"), ct).ConfigureAwait(false));
                case "get_children":
                    return McpToolResult.Ok(await _gateway.GetChildrenAsync(GuidArg(args, "id"), Clamp(Int(args, "max", 50), 1, 200), ct).ConfigureAwait(false));
                case "get_path":
                    return McpToolResult.Ok(await _gateway.GetPathAsync(GuidArg(args, "id"), ct).ConfigureAwait(false));
                case "get_selection":
                    return McpToolResult.Ok(await _gateway.GetSelectionAsync(ct).ConfigureAwait(false));
                case "get_type":
                    return McpToolResult.Ok(await _gateway.GetTypeAsync(Required(args, "name"), ct).ConfigureAwait(false));
                case "list_types":
                    return McpToolResult.Ok(CompactTypes(await _gateway.ListTypesAsync(ct).ConfigureAwait(false), (string)args["filter"], Clamp(Int(args, "max", 60), 1, 300)));
                case "set_attribute":
                    return await WriteAsync(
                        () => _gateway.PlanSetAttributeAsync(GuidArg(args, "id"), Required(args, "attribute"), Value(args), ct),
                        name, ct).ConfigureAwait(false);
                case "create_object":
                    return await WriteAsync(
                        () => _gateway.PlanCreateObjectAsync(GuidArg(args, "parentId"), Required(args, "type"), Attributes(args), ct),
                        name, ct).ConfigureAwait(false);
                default:
                    return McpToolResult.Error("Неизвестный инструмент: " + name);
            }
        }

        /// <summary>План → карточка подтверждения в клиенте → исполнение → ожидание ответа сервера.</summary>
        private async Task<McpToolResult> WriteAsync(Func<Task<WritePlan>> plan, string tool, CancellationToken ct)
        {
            var prepared = await plan().ConfigureAwait(false);
            var decision = await _confirmations.RequestAsync(
                new ConfirmationRequest { Title = prepared.Title, Lines = prepared.Lines }, _confirmTimeout, ct).ConfigureAwait(false);
            _log?.Invoke("confirmation", new { tool, decision = decision.ToString() });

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

        /// <summary>
        /// Список типов целиком занимает десятки тысяч знаков и повторяется в каждом запросе модели, поэтому он сжат до «имя: заголовок»
        /// и режется по фильтру (часть имени или заголовка) и по числу.
        /// </summary>
        public static object CompactTypes(IReadOnlyList<TypeBrief> types, string filter, int max)
        {
            var all = (types ?? new TypeBrief[0]).Where(t => !string.IsNullOrEmpty(t?.Name)).ToList();
            var needle = (filter ?? "").Trim();
            var matched = needle.Length == 0
                ? all
                : all.Where(t => t.Name.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0
                                 || (t.Title ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            var shown = new JObject();
            foreach (var type in matched.Take(max))
                shown[type.Name] = type.Title ?? "";
            var result = new JObject { ["total"] = all.Count, ["matched"] = matched.Count, ["types"] = shown };
            if (matched.Count > max)
                result["note"] = "Показаны первые " + max + " из " + matched.Count + ". Сузь запрос параметром filter.";
            else if (needle.Length == 0 && all.Count > 0)
                result["note"] = "Чтобы найти нужный тип, передай filter (часть имени или заголовка, например «проект»).";
            return result.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static string Value(JObject args)
        {
            var token = args["value"];
            if (token == null || token.Type == JTokenType.Null)
                throw new PilotToolException("Не задан параметр value");
            return token.Type == JTokenType.String ? (string)token : token.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static IDictionary<string, string> Attributes(JObject args)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (args["attributes"] is JObject attributes)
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

        private static int Clamp(int value, int min, int max) => Math.Max(min, Math.Min(max, value));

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

        private static IReadOnlyList<McpToolDefinition> BuildDefinitions() => new[]
        {
            new McpToolDefinition("whoami", "Текущий пользователь клиента Pilot: логин, имя, должности, databaseId (id базы, не объекта) и rootId (корневой объект дерева, с него начинай get_children).", Schema(new JObject()), true),
            new McpToolDefinition("search_objects",
                "Поиск объектов Pilot по словам из названия и атрибутов и/или по типу. Чтобы получить все объекты типа (например все проекты), передай только type без query. Возвращает id, название, имя и заголовок типа.",
                Schema(new JObject { ["query"] = Str("Слова для поиска; можно опустить, если задан type"), ["type"] = Str("Имя или заголовок типа из list_types, необязательно"), ["max"] = Num("До 50, по умолчанию 20") }), true),
            new McpToolDefinition("get_object", "Объект по id: тип, атрибуты, родитель, число дочерних, файлы, состояние.",
                Schema(new JObject { ["id"] = Str("GUID объекта") }, "id"), true),
            new McpToolDefinition("get_children", "Дочерние объекты: id, название, имя и заголовок типа.",
                Schema(new JObject { ["id"] = Str(), ["max"] = Num("До 200, по умолчанию 50") }, "id"), true),
            new McpToolDefinition("get_path", "Путь объекта от корня базы: названия и id предков.",
                Schema(new JObject { ["id"] = Str() }, "id"), true),
            new McpToolDefinition("get_selection", "Объекты, выбранные пользователем в обозревателе документов, и активная вкладка клиента.", Schema(new JObject()), true),
            new McpToolDefinition("get_type", "Атрибуты типа объекта: имя, заголовок, тип значения. Нужен перед set_attribute и create_object.",
                Schema(new JObject { ["name"] = Str("Имя типа") }, "name"), true),
            new McpToolDefinition("list_types",
                "Типы объектов базы в виде «имя: заголовок». Типов много, поэтому ищи нужный по части имени или заголовка через filter (например «проект», «задани», «документ»).",
                Schema(new JObject { ["filter"] = Str("Часть имени или заголовка типа"), ["max"] = Num("До 300, по умолчанию 60") }), true),
            new McpToolDefinition("set_attribute",
                "Изменить атрибут объекта (строка, число, дата). Выполняется только после подтверждения пользователем в окне клиента; ответ приходит после решения сервера.",
                Schema(new JObject { ["id"] = Str(), ["attribute"] = Str("Имя атрибута из get_type"), ["value"] = Str("Новое значение; числа и даты в инвариантном формате") }, "id", "attribute", "value"), false),
            new McpToolDefinition("create_object",
                "Создать объект заданного типа внутри родителя. Выполняется только после подтверждения пользователем в окне клиента.",
                Schema(new JObject
                {
                    ["parentId"] = Str("GUID родителя"),
                    ["type"] = Str("Имя типа из list_types"),
                    ["attributes"] = new JObject { ["type"] = "object", ["description"] = "Значения атрибутов: имя из get_type и значение", ["additionalProperties"] = new JObject { ["type"] = "string" } },
                }, "parentId", "type"), false),
        };
    }
}
