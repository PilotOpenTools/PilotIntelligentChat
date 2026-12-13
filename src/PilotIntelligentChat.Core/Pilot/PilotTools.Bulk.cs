using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Mcp;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>Запись пачками: одна карточка подтверждения на всё действие, отчёт по каждому объекту.</summary>
    public sealed partial class PilotTools
    {
        private const int MaxBulkObjects = 500;

        private IEnumerable<ToolEntry> BulkEntries(string g)
        {
            var edit = new JObject
            {
                ["values"] = new JObject { ["type"] = "object", ["description"] = "Атрибут: значение, одно для всех объектов", ["additionalProperties"] = new JObject { ["type"] = "string" } },
                ["fromColumns"] = new JObject { ["type"] = "object", ["description"] = "Атрибут: колонка набора со своим значением у каждого (пусто: не менять). Нужен set", ["additionalProperties"] = new JObject { ["type"] = "string" } },
                ["idColumn"] = Str("Колонка набора с id объектов, по умолчанию id"),
                ["state"] = Str("Новое состояние (get_workflow_states)"),
                ["moveTo"] = Str("GUID новой папки"),
                ["delete"] = Flag("Отправить в корзину"),
                ["restore"] = Flag("Вернуть из корзины в прежнюю папку (или в moveTo)"),
                ["secret"] = Flag("true: сделать секретными, false: открыть права родителя"),
                ["lock"] = Flag("true: заблокировать для правки, false: снять"),
                ["freeze"] = Flag("true: заморозить, false: разморозить"),
                ["subscribe"] = StrList("Подписать: логины, id или me"),
                ["unsubscribe"] = StrList("Отписать"),
                ["skipInvalid"] = Flag("Пропустить объекты с ошибкой в значении, остальные изменить"),
                ["dryRun"] = Flag("Только показать, что изменится, без карточки и записи"),
            };
            AddObjectSelectors(edit);
            yield return WriteTool(g, "bulk_edit",
                "Массово изменить до " + MaxBulkObjects + " объектов (ids или set): атрибуты (values или fromColumns), состояние, перенос, корзина, секретность, блокировка, заморозка, подписки. " +
                "Одна карточка на всё действие, отчёт по каждому объекту. Сначала dryRun.",
                Schema(edit), BulkEditAsync);

            var create = new JObject
            {
                ["type"] = Str("Имя типа из list_types"),
                ["parentId"] = Str("GUID родителя для всех"),
                ["parentColumn"] = Str("Колонка набора с GUID родителя у каждой строки"),
                ["set"] = Str("Набор: одна строка = один новый объект"),
                ["rows"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "object" }, ["description"] = "Вместо набора: список {атрибут: значение}, до " + MaxBulkObjects },
                ["values"] = new JObject { ["type"] = "object", ["description"] = "Атрибут: значение для всех новых объектов", ["additionalProperties"] = new JObject { ["type"] = "string" } },
                ["fromColumns"] = new JObject { ["type"] = "object", ["description"] = "Атрибут: колонка набора", ["additionalProperties"] = new JObject { ["type"] = "string" } },
                ["skipInvalid"] = Flag("Пропустить строки с ошибкой"),
                ["dryRun"] = Flag("Только показать, что будет создано"),
            };
            yield return WriteTool(g, "bulk_create",
                "Создать много объектов одного типа из набора (например загруженной таблицы Excel, set_load) или из списка rows. Одна карточка подтверждения, в ответе id созданных объектов.",
                Schema(create, "type"), BulkCreateAsync);

            var access = new JObject
            {
                ["add"] = new JObject
                {
                    ["type"] = "array",
                    ["description"] = "Выдать права: {who: название или id подразделения/должности, level: View, ViewEdit, ViewEditApprove, Full…, type: Allow|Deny, inheritance: None|InheritUntilSecret|InheritWholeSubtree, until: дата}",
                    ["items"] = new JObject { ["type"] = "object" },
                },
                ["remove"] = StrList("Убрать собственные записи прав этих подразделений и должностей"),
                ["removeAll"] = Flag("Убрать все собственные записи прав объектов (наследованные остаются)"),
                ["dryRun"] = Flag("Только показать, что изменится"),
            };
            AddObjectSelectors(access);
            yield return WriteTool(g, "edit_access",
                "Права на объекты пачкой (ids или set, до " + MaxBulkObjects + "): выдать, убрать, очистить собственные записи. Одна карточка подтверждения. Смотреть права: get_access.",
                Schema(access), EditAccessAsync);

            var links = new JObject
            {
                ["to"] = StrList("GUID объектов для связи с каждым исходным"),
                ["toColumn"] = Str("Вместо to: колонка набора с GUID второго объекта строки"),
                ["idColumn"] = Str("Колонка с id исходных, по умолчанию id"),
                ["type"] = Str("Custom (по умолчанию), SourceFiles, TaskAttachments…"),
                ["name"] = Str("Имя связи"),
                ["remove"] = Flag("Удалить связи пар (type, name сужают отбор)"),
                ["dryRun"] = Flag("Только показать, что изменится"),
            };
            AddObjectSelectors(links);
            yield return WriteTool(g, "edit_links",
                "Связи (двусторонние): создать или удалить. Исходные (ids или set) × to, либо построчно через toColumn. До " + MaxBulkObjects + " пар, одна карточка. Смотреть: get_relations.",
                Schema(links), EditLinksAsync);

            yield return WriteTool(g, "request_signatures",
                "Запросить подпись на файл актуальной версии документов (ids или set) у должности who (название или id), роль role; cancel=true отзывает неподписанные запросы (who, role сужают). Одна карточка. Смотреть: get_signatures.",
                Schema(new JObject
                {
                    ["ids"] = StrList("GUID документов"),
                    ["set"] = Str("Набор результатов (sN) с колонкой id"),
                    ["who"] = Str("Должность подписанта: название или id"),
                    ["role"] = Str("Роль: Согласующий, Утверждающий…"),
                    ["file"] = Str("Имя файла, по умолчанию первый"),
                    ["cancel"] = Flag("Отозвать неподписанные запросы"),
                    ["dryRun"] = Flag("Только показать, что будет"),
                }), RequestSignaturesAsync);
        }

        private async Task<McpToolResult> BulkEditAsync(JObject args, CancellationToken ct)
        {
            var ids = ObjectIds(args, MaxBulkObjects);
            var request = new BulkEditRequest
            {
                Ids = ids,
                Values = Attributes(args, "values"),
                State = Optional(args, "state"),
                Delete = Bool(args, "delete", false),
                Restore = Bool(args, "restore", false),
                SkipInvalid = Bool(args, "skipInvalid", false),
            };
            var moveTo = Optional(args, "moveTo");
            if (moveTo != null)
            {
                if (!Guid.TryParse(moveTo, out var parent))
                    throw new PilotToolException("Параметр moveTo не GUID");
                request.MoveTo = parent;
            }
            if (args["secret"] != null && args["secret"].Type != JTokenType.Null)
                request.Secret = Bool(args, "secret", false);
            if (args["lock"] != null && args["lock"].Type != JTokenType.Null)
                request.Lock = Bool(args, "lock", false);
            if (args["freeze"] != null && args["freeze"].Type != JTokenType.Null)
                request.Freeze = Bool(args, "freeze", false);
            request.Subscribe = Strings(args, "subscribe");
            request.Unsubscribe = Strings(args, "unsubscribe");

            var fromColumns = Attributes(args, "fromColumns");
            if (fromColumns.Count > 0)
                request.PerObject = ValuesFromSet(args, fromColumns);

            var changes = request.Values.Count > 0 || request.PerObject != null || request.State != null || request.MoveTo != null
                || request.Delete || request.Restore || request.Secret != null || request.Lock != null || request.Freeze != null
                || request.Subscribe.Length > 0 || request.Unsubscribe.Length > 0;
            if (!changes)
                throw new PilotToolException("Не задано, что менять: values, fromColumns, state, moveTo, delete, restore, secret, lock, freeze, subscribe или unsubscribe.");
            if (request.Delete && request.Restore)
                throw new PilotToolException("delete и restore вместе нельзя.");
            if ((request.Delete || request.Restore) && (request.Values.Count > 0 || request.PerObject != null || request.State != null || (request.MoveTo != null && !request.Restore)
                || request.Lock != null || request.Freeze != null || request.Subscribe.Length > 0 || request.Unsubscribe.Length > 0))
                throw new PilotToolException("delete и restore выполняй отдельным вызовом, без других изменений.");
            if (request.Lock != null && request.Freeze != null)
                throw new PilotToolException("lock и freeze вместе нельзя: замороженный объект сначала размораживают.");

            return await WriteAsync(() => _gateway.PlanBulkEditAsync(request, ct), "bulk_edit", ct, Bool(args, "dryRun", false)).ConfigureAwait(false);
        }

        private async Task<McpToolResult> BulkCreateAsync(JObject args, CancellationToken ct)
        {
            var request = new BulkCreateRequest { TypeName = Required(args, "type"), SkipInvalid = Bool(args, "skipInvalid", false) };
            var literal = Attributes(args, "values");
            var fromColumns = Attributes(args, "fromColumns");

            Guid? commonParent = null;
            var parentText = Optional(args, "parentId");
            if (parentText != null)
            {
                if (!Guid.TryParse(parentText, out var parentId))
                    throw new PilotToolException("Параметр parentId не GUID");
                commonParent = parentId;
            }
            var parentColumn = Optional(args, "parentColumn");

            var setId = Optional(args, "set");
            if (setId != null)
            {
                var store = DataSetScope.Current ?? throw new PilotToolException("Наборы результатов здесь недоступны: передай rows.");
                var set = store.Get(setId);
                var parentIndex = parentColumn == null ? -1 : set.ColumnIndex(parentColumn);
                var columnIndexes = fromColumns.ToDictionary(p => p.Key, p => set.ColumnIndex(p.Value));
                foreach (var row in set.Rows)
                {
                    var item = new BulkCreateRow { ParentId = commonParent };
                    foreach (var pair in literal)
                        item.Attributes[pair.Key] = pair.Value;
                    foreach (var pair in columnIndexes)
                    {
                        var text = Cells.Text(row[pair.Value]);
                        if (text.Length > 0)
                            item.Attributes[pair.Key] = text;
                    }
                    if (parentIndex >= 0)
                    {
                        var text = Cells.Text(row[parentIndex]);
                        if (text.Length > 0)
                        {
                            if (!Guid.TryParse(text, out var rowParent))
                                throw new PilotToolException("В колонке " + parentColumn + " не GUID: «" + text + "».");
                            item.ParentId = rowParent;
                        }
                    }
                    request.Rows.Add(item);
                }
            }
            else if (args["rows"] is JArray rows)
            {
                foreach (var token in rows)
                {
                    if (!(token is JObject values))
                        throw new PilotToolException("В rows нужны объекты {атрибут: значение}.");
                    var item = new BulkCreateRow { ParentId = commonParent };
                    foreach (var pair in literal)
                        item.Attributes[pair.Key] = pair.Value;
                    foreach (var property in values.Properties())
                        item.Attributes[property.Name] = property.Value.Type == JTokenType.String ? (string)property.Value : property.Value.ToString(Newtonsoft.Json.Formatting.None);
                    request.Rows.Add(item);
                }
            }
            else
            {
                throw new PilotToolException("Укажи, что создавать: set (набор, строка = объект) или rows.");
            }

            if (request.Rows.Count == 0)
                throw new PilotToolException("Нечего создавать: набор или rows пусты.");
            if (request.Rows.Count > MaxBulkObjects)
                throw new PilotToolException("За один вызов не больше " + MaxBulkObjects + " объектов, передано " + request.Rows.Count + ". Разбей набор (set_transform: limit и skip).");
            if (request.Rows.Any(r => r.ParentId == null))
                throw new PilotToolException("Не задан родитель: укажи parentId или parentColumn.");

            return await WriteAsync(() => _gateway.PlanBulkCreateAsync(request, ct), "bulk_create", ct, Bool(args, "dryRun", false)).ConfigureAwait(false);
        }

        private async Task<McpToolResult> EditAccessAsync(JObject args, CancellationToken ct)
        {
            var request = new AccessRequest
            {
                Ids = ObjectIds(args, MaxBulkObjects),
                Remove = Strings(args, "remove"),
                RemoveAll = Bool(args, "removeAll", false),
            };
            if (args["add"] is JArray add)
            {
                foreach (var token in add)
                {
                    if (!(token is JObject grant))
                        throw new PilotToolException("В add нужны объекты {who, level, type, inheritance, until}.");
                    request.Add.Add(new AccessGrant
                    {
                        Who = Required(grant, "who"),
                        Level = Required(grant, "level"),
                        Type = Optional(grant, "type"),
                        Inheritance = Optional(grant, "inheritance"),
                        Until = Date(grant, "until"),
                    });
                }
            }
            if (request.Add.Count == 0 && request.Remove.Length == 0 && !request.RemoveAll)
                throw new PilotToolException("Не задано, что менять: add, remove или removeAll.");

            return await WriteAsync(() => _gateway.PlanEditAccessAsync(request, ct), "edit_access", ct, Bool(args, "dryRun", false)).ConfigureAwait(false);
        }

        private async Task<McpToolResult> EditLinksAsync(JObject args, CancellationToken ct)
        {
            var sources = ObjectIds(args, MaxBulkObjects);
            var request = new LinksRequest { Type = Optional(args, "type"), Name = Optional(args, "name"), Remove = Bool(args, "remove", false) };
            var targets = Strings(args, "to");
            var toColumn = Optional(args, "toColumn");

            if (toColumn != null)
            {
                var setId = Optional(args, "set") ?? throw new PilotToolException("toColumn работает с набором: передай set.");
                var store = DataSetScope.Current ?? throw new PilotToolException("Наборы результатов здесь недоступны.");
                var set = store.Get(setId);
                var idIndex = set.ColumnIndex(Optional(args, "idColumn") ?? "id");
                var toIndex = set.ColumnIndex(toColumn);
                foreach (var row in set.Rows)
                {
                    if (!Guid.TryParse(Cells.Text(row[idIndex]), out var from))
                        continue;
                    var text = Cells.Text(row[toIndex]);
                    if (text.Length == 0)
                        continue;
                    if (!Guid.TryParse(text, out var to))
                        throw new PilotToolException("В колонке " + toColumn + " не GUID: «" + text + "».");
                    request.Pairs.Add(new LinkPair { From = from, To = to });
                }
            }
            else
            {
                if (targets.Length == 0)
                    throw new PilotToolException("Укажи, с чем связывать: to (GUID объектов) или toColumn (колонка набора).");
                foreach (var raw in targets)
                {
                    if (!Guid.TryParse(raw, out var to))
                        throw new PilotToolException("В to есть не GUID: «" + raw + "».");
                    foreach (var from in sources)
                        request.Pairs.Add(new LinkPair { From = from, To = to });
                }
            }

            request.Pairs = request.Pairs.Where(p => p.From != p.To).GroupBy(p => p.From + ">" + p.To).Select(g => g.First()).ToList();
            if (request.Pairs.Count == 0)
                throw new PilotToolException("Нет пар для связи: объект нельзя связать с самим собой, пустой набор пар.");
            if (request.Pairs.Count > MaxBulkObjects)
                throw new PilotToolException("За один вызов не больше " + MaxBulkObjects + " пар, получилось " + request.Pairs.Count + ". Разбей набор (set_transform: limit и skip).");
            return await WriteAsync(() => _gateway.PlanEditLinksAsync(request, ct), "edit_links", ct, Bool(args, "dryRun", false)).ConfigureAwait(false);
        }

        private async Task<McpToolResult> RequestSignaturesAsync(JObject args, CancellationToken ct)
        {
            var cancel = Bool(args, "cancel", false);
            var request = new SignatureRequestRequest
            {
                Ids = ObjectIds(args, MaxBulkObjects),
                Who = cancel ? Optional(args, "who") : Required(args, "who"),
                Role = cancel ? Optional(args, "role") : Required(args, "role"),
                File = Optional(args, "file"),
                Cancel = cancel,
            };
            return await WriteAsync(() => _gateway.PlanRequestSignaturesAsync(request, ct), "request_signatures", ct, Bool(args, "dryRun", false)).ConfigureAwait(false);
        }

        /// <summary>Значения атрибутов по строкам набора: id из колонки idColumn, значения из указанных колонок; пустая ячейка значит «не менять».</summary>
        private static IDictionary<Guid, IDictionary<string, string>> ValuesFromSet(JObject args, IDictionary<string, string> fromColumns)
        {
            var setId = Optional(args, "set") ?? throw new PilotToolException("fromColumns работает с набором: передай set.");
            var store = DataSetScope.Current ?? throw new PilotToolException("Наборы результатов здесь недоступны.");
            var set = store.Get(setId);
            var idIndex = set.ColumnIndex(Optional(args, "idColumn") ?? "id");
            var columns = fromColumns.ToDictionary(p => p.Key, p => set.ColumnIndex(p.Value));

            var result = new Dictionary<Guid, IDictionary<string, string>>();
            foreach (var row in set.Rows)
            {
                if (!Guid.TryParse(Cells.Text(row[idIndex]), out var id))
                    continue;
                if (!result.TryGetValue(id, out var values))
                    result[id] = values = new Dictionary<string, string>();
                foreach (var pair in columns)
                {
                    var text = Cells.Text(row[pair.Value]);
                    if (text.Length > 0)
                        values[pair.Key] = text;
                }
            }
            return result;
        }
    }
}
