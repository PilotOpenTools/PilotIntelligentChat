using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Tools;

namespace PilotIntelligentChat.Core.Pilot
{
    public sealed partial class PilotTools
    {
        private const int MaxSearchRows = 2000;
        private const int MaxObjectsPerCall = 500;

        private IEnumerable<ToolEntry> ReadEntries()
        {
            const string g = PilotToolGroups.Read;

            yield return ReadTool(g, "whoami",
                "Текущий пользователь Pilot, должности, databaseId (база) и rootId (корень для get_children).",
                Schema(new JObject()),
                async (args, ct) => McpToolResult.Ok(await _gateway.GetCurrentUserAsync(ct).ConfigureAwait(false)));

            yield return ReadTool(g, "search_objects",
                "Поиск Pilot по одному или нескольким условиям. До 2000 объектов в наборе sN для set_view, set_transform, set_export, get_objects.",
                SearchSchema(), SearchObjectsAsync);

            yield return ReadTool(g, "get_object",
                "Карточка: type, parentId, children (число детей), атрибуты, файлы (md5), состояние, блокировка, подписчики.",
                Schema(new JObject { ["id"] = Str("GUID объекта"), ["include"] = StrList("path, children (список до 50), relations, access, history") }, "id"),
                GetObjectAsync);

            var many = new JObject();
            AddObjectSelectors(many);
            AddProjection(many);
            yield return ReadTool(g, "get_objects",
                "До " + MaxObjectsPerCall + " объектов по ids или набору. Выбери fields и attributes. Вместо цикла get_object.",
                Schema(many), GetObjectsAsync);

            yield return ReadTool(g, "get_children", "Прямые дети в items: id, name, type, typeTitle, children и files (числа). Для глубокого обхода используй walk_tree.",
                Schema(new JObject { ["id"] = Str(), ["max"] = Num("До 200, по умолчанию 50") }, "id"),
                async (args, ct) => McpToolResult.Ok(await _gateway.GetChildrenAsync(GuidArg(args, "id"), Clamp(Int(args, "max", 50), 1, 200), ct).ConfigureAwait(false)));

            var walk = new JObject
            {
                ["id"] = Str("Откуда начать, по умолчанию корень базы"),
                ["depth"] = Num("Сколько уровней вниз, 1-8, по умолчанию 2"),
                ["type"] = Str("Оставить только объекты этого типа (обход идёт через все)"),
                ["max"] = Num("До " + MaxSearchRows + ", по умолчанию 500"),
            };
            AddProjection(walk);
            yield return ReadTool(g, "walk_tree",
                "Потомки до глубины depth обходом в ширину. Набор sN с колонкой level.",
                Schema(walk), WalkTreeAsync);

            yield return ReadTool(g, "get_path", "Путь объекта от корня базы: названия и id предков.",
                Schema(new JObject { ["id"] = Str() }, "id"),
                async (args, ct) => McpToolResult.Ok(await _gateway.GetPathAsync(GuidArg(args, "id"), ct).ConfigureAwait(false)));

            yield return ReadTool(g, "get_type", "Атрибуты типа объекта: имя, заголовок, тип значения, схема состояний. Нужен перед set_attribute, create_object и фильтром where.",
                Schema(new JObject { ["name"] = Str("Имя типа") }, "name"),
                async (args, ct) => McpToolResult.Ok(await _gateway.GetTypeAsync(Required(args, "name"), ct).ConfigureAwait(false)));

            yield return ReadTool(g, "get_type_schema",
                "По GUID объекта: attributes[{name,title,type,obligatory,service}]. По имени типа: get_type({name}).",
                Schema(new JObject { ["id"] = Str("GUID объекта") }, "id"),
                async (args, ct) =>
                {
                    if (!Guid.TryParse(Required(args, "id"), out var id) || id == Guid.Empty)
                        throw new PilotToolException("Укажи GUID объекта в id. Для имени типа вызови get_type({name}).");
                    var obj = await _gateway.GetObjectAsync(id, ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(obj.Type))
                        throw new PilotToolException("У объекта нет доступного типа.");
                    return McpToolResult.Ok(await _gateway.GetTypeAsync(obj.Type, ct).ConfigureAwait(false));
                });

            yield return ReadTool(g, "list_types",
                "Типы по части имени или заголовка (filter). Возвращает словарь types.",
                Schema(new JObject { ["filter"] = Str("Часть имени или заголовка типа"), ["max"] = Num("До 300, по умолчанию 60") }),
                async (args, ct) => McpToolResult.Ok(CompactTypes(await _gateway.ListTypesAsync(ct).ConfigureAwait(false), (string)args["filter"], Clamp(Int(args, "max", 60), 1, 300))));

            yield return ReadTool(g, "find_people",
                "Сотрудники: id, логин, имя, должности. Поиск по части логина, имени, должности или комментария. Id нужен для фильтра creator и для прав.",
                Schema(new JObject { ["query"] = Str("Часть логина, имени или должности; пусто: все"), ["deleted"] = Flag("Включить удалённых"), ["max"] = Num("До 1000, по умолчанию 200") }),
                async (args, ct) => TableResult(await _gateway.FindPeopleAsync(Optional(args, "query"), Bool(args, "deleted", false), Clamp(Int(args, "max", 200), 1, 1000), ct).ConfigureAwait(false), "Сотрудники"));

            yield return ReadTool(g, "find_org_units",
                "Подразделения и должности: название, вид, родитель, руководитель, кто занимает должность. kind: position, unit или any.",
                Schema(new JObject { ["query"] = Str("Часть названия"), ["kind"] = Str("position, unit или any (по умолчанию)"), ["max"] = Num("До 1000, по умолчанию 200") }),
                async (args, ct) => TableResult(await _gateway.FindOrgUnitsAsync(Optional(args, "query"), Optional(args, "kind"), Clamp(Int(args, "max", 200), 1, 1000), ct).ConfigureAwait(false), "Оргструктура"));

            yield return ReadTool(g, "get_workflow_states",
                "Состояния объектов (workflow) и схемы переходов. mode: states (по умолчанию) или transitions (из какого состояния в какое, у кого право).",
                Schema(new JObject { ["filter"] = Str("Часть названия состояния или схемы"), ["mode"] = Str("states или transitions") }),
                async (args, ct) => TableResult(await _gateway.GetWorkflowAsync(Optional(args, "filter"), Optional(args, "mode"), ct).ConfigureAwait(false), "Состояния"));

            var history = new JObject { ["max"] = Num("До 1000, по умолчанию 100") };
            AddObjectSelectors(history);
            history["id"] = Str("GUID объекта");
            yield return ReadTool(g, "get_history",
                "История изменений объектов: когда, кто, что сделано. Один объект или до 50 сразу (ids или set). Новые записи первыми. Версии файлов: get_files versions=true.",
                Schema(history), GetHistoryAsync);

            yield return ReadTool(g, "get_access",
                "Права на объект: кому какой уровень доступа, разрешено или запрещено, наследование, срок. Объект может быть секретным. who: итоговый уровень пользователя или должности (логин, имя, id) с учётом наследования.",
                Schema(new JObject { ["id"] = Str("GUID объекта"), ["who"] = Str("Пользователь или должность; пусто: записи прав") }, "id"),
                async (args, ct) =>
                {
                    var who = Optional(args, "who");
                    return who != null
                        ? TableResult(await _gateway.GetEffectiveAccessAsync(GuidArg(args, "id"), who, ct).ConfigureAwait(false), "Итоговые права", 50)
                        : TableResult(await _gateway.GetAccessAsync(GuidArg(args, "id"), ct).ConfigureAwait(false), "Права", 50);
                });

            yield return ReadTool(g, "get_relations",
                "Связи объекта с другими объектами: имя связи, вид, цель (с названием). Нужен для вопросов «на что ссылается» и «что приложено».",
                Schema(new JObject { ["id"] = Str("GUID объекта") }, "id"),
                async (args, ct) => TableResult(await _gateway.GetRelationsAsync(GuidArg(args, "id"), ct).ConfigureAwait(false), "Связи", 50));

            var compare = new JObject();
            AddObjectSelectors(compare);
            yield return ReadTool(g, "compare_objects",
                "Сравнить 2-10 объектов по всем атрибутам: какие различаются (с их значениями) и сколько совпало. Для проверки версий, дублей, шаблонных копий.",
                Schema(compare), CompareObjectsAsync);
        }

        private IEnumerable<ToolEntry> EditEntries()
        {
            const string g = PilotToolGroups.Edit;

            yield return WriteTool(g, "set_attribute",
                "Изменить атрибут объекта (строка, число, дата). Выполняется только после подтверждения пользователем в окне клиента; ответ приходит после решения сервера.",
                Schema(new JObject { ["id"] = Str(), ["attribute"] = Str("Имя атрибута из get_type"), ["value"] = Str("Новое значение; числа и даты в инвариантном формате") }, "id", "attribute", "value"),
                (args, ct) => WriteAsync(() => _gateway.PlanSetAttributeAsync(GuidArg(args, "id"), Required(args, "attribute"), Value(args), ct), "set_attribute", ct));

            yield return WriteTool(g, "create_object",
                "Создать объект заданного типа внутри родителя. Выполняется только после подтверждения пользователем в окне клиента.",
                Schema(new JObject
                {
                    ["parentId"] = Str("GUID родителя"),
                    ["type"] = Str("Имя типа из list_types"),
                    ["attributes"] = new JObject { ["type"] = "object", ["description"] = "Значения атрибутов: имя из get_type и значение", ["additionalProperties"] = new JObject { ["type"] = "string" } },
                }, "parentId", "type"),
                (args, ct) => WriteAsync(() => _gateway.PlanCreateObjectAsync(GuidArg(args, "parentId"), Required(args, "type"), Attributes(args), ct), "create_object", ct));

            foreach (var entry in BulkEntries(g))
                yield return entry;
        }

        // ---- поиск и пачки ----

        private static JObject SearchSchema()
        {
            var properties = new JObject
            {
                ["query"] = Str("Слова из названия и атрибутов"),
                ["type"] = Str("Имя или заголовок типа из list_types"),
                ["under"] = Str("GUID папки или проекта: искать только внутри"),
                ["creator"] = Str("Логин или имя автора (find_people)"),
                ["state"] = Str("Название состояния (get_workflow_states)"),
                ["createdFrom"] = Str("Создан не раньше, 2026-12-31"),
                ["createdTo"] = Str("Создан не позже (день включительно)"),
                ["modifiedFrom"] = Str("Изменён не раньше"),
                ["modifiedTo"] = Str("Изменён не позже"),
                ["where"] = new JObject { ["type"] = "object", ["description"] = "Атрибут = значение: имена из get_type, нужен type", ["additionalProperties"] = new JObject { ["type"] = "string" } },
                ["minSize"] = Num("Общий размер файлов объекта не меньше, байт"),
                ["sort"] = Str("created, modified или size"),
                ["desc"] = Flag("Сначала новые или большие"),
                ["deleted"] = Flag("Искать в корзине"),
                ["max"] = Num("До " + MaxSearchRows + ", по умолчанию 100"),
            };
            AddProjection(properties);
            return Schema(properties);
        }

        private async Task<McpToolResult> SearchObjectsAsync(JObject args, CancellationToken ct)
        {
            var query = new ObjectQuery
            {
                Text = Optional(args, "query"),
                TypeName = Optional(args, "type"),
                Creator = Optional(args, "creator"),
                State = Optional(args, "state"),
                CreatedFrom = Date(args, "createdFrom"),
                CreatedTo = Date(args, "createdTo", true),
                ModifiedFrom = Date(args, "modifiedFrom"),
                ModifiedTo = Date(args, "modifiedTo", true),
                Attributes = Attributes(args, "where"),
                SortBy = Optional(args, "sort"),
                Descending = Bool(args, "desc", false),
                InRecycleBin = Bool(args, "deleted", false),
                Max = Clamp(Int(args, "max", 100), 1, MaxSearchRows),
            };
            var under = Optional(args, "under");
            if (under != null)
            {
                if (!Guid.TryParse(under, out var underId))
                    throw new PilotToolException("Параметр under не GUID");
                query.UnderId = underId;
            }
            if (args["minSize"] != null && args["minSize"].Type != JTokenType.Null)
                query.MinFileSize = Math.Max(0, (long)args["minSize"]);
            if (query.SortBy != null && !new[] { "created", "modified", "size" }.Contains(query.SortBy.ToLowerInvariant()))
                throw new PilotToolException("sort: created, modified или size.");

            var hasCondition = query.Text != null || query.TypeName != null || query.UnderId != null || query.Creator != null || query.State != null
                || query.CreatedFrom != null || query.CreatedTo != null || query.ModifiedFrom != null || query.ModifiedTo != null
                || query.Attributes.Count > 0 || query.MinFileSize != null;
            if (!hasCondition)
                throw new PilotToolException("Укажи хотя бы одно условие: query (слова), type (имя типа из list_types), under, creator, state, даты, where или minSize.");
            if (query.Attributes.Count > 0 && query.TypeName == null)
                throw new PilotToolException("Для where нужен type: имена атрибутов берутся из типа (get_type).");

            var table = await _gateway.SearchTableAsync(query, ProjectionOf(args), ct).ConfigureAwait(false);
            return TableResult(table, "Поиск: " + Describe(query));
        }

        private static string Describe(ObjectQuery q)
        {
            var parts = new List<string>();
            if (q.Text != null) parts.Add("«" + q.Text + "»");
            if (q.TypeName != null) parts.Add(q.TypeName);
            if (q.Creator != null) parts.Add("автор " + q.Creator);
            if (q.State != null) parts.Add("состояние " + q.State);
            return parts.Count == 0 ? "по условиям" : string.Join(", ", parts);
        }

        private async Task<McpToolResult> GetObjectsAsync(JObject args, CancellationToken ct)
        {
            var ids = ObjectIds(args, MaxObjectsPerCall);
            var table = await _gateway.GetObjectsTableAsync(ids, ProjectionOf(args), ct).ConfigureAwait(false);
            return TableResult(table, "Объекты (" + ids.Length + ")");
        }

        private async Task<McpToolResult> WalkTreeAsync(JObject args, CancellationToken ct)
        {
            var rootText = Optional(args, "id");
            var root = Guid.Empty;
            if (rootText != null && !Guid.TryParse(rootText, out root))
                throw new PilotToolException("Параметр id не GUID");
            var depth = Clamp(Int(args, "depth", 2), 1, 8);
            var max = Clamp(Int(args, "max", 500), 1, MaxSearchRows);
            var table = await _gateway.WalkTreeAsync(root, depth, Optional(args, "type"), max, ProjectionOf(args), ct).ConfigureAwait(false);
            return TableResult(table, "Дерево до глубины " + depth);
        }

        private async Task<McpToolResult> GetHistoryAsync(JObject args, CancellationToken ct)
        {
            var ids = ObjectIds(args, 50);
            var table = await _gateway.GetHistoryAsync(ids, Clamp(Int(args, "max", 100), 1, 1000), ct).ConfigureAwait(false);
            return TableResult(table, "История (" + RuPlural.Count(ids.Length, "объект", "объекта", "объектов") + ")", 30);
        }

        private async Task<McpToolResult> GetObjectAsync(JObject args, CancellationToken ct)
        {
            var id = GuidArg(args, "id");
            var sections = Strings(args, "include").Select(s => s.ToLowerInvariant()).Distinct().ToArray();
            var known = new[] { "path", "children", "relations", "access", "history" };
            var unknown = sections.FirstOrDefault(s => !known.Contains(s));
            if (unknown != null)
                throw new PilotToolException("include: «" + unknown + "» неизвестно. Можно: " + string.Join(", ", known) + ".");

            var details = await _gateway.GetObjectAsync(id, ct).ConfigureAwait(false);
            var result = JObject.Parse(ToolJson.Serialize(details));
            foreach (var section in sections)
            {
                switch (section)
                {
                    case "path":
                        result["path"] = JArray.Parse(ToolJson.Serialize(await _gateway.GetPathAsync(id, ct).ConfigureAwait(false)));
                        break;
                    case "children":
                        result["childrenList"] = JObject.Parse(ToolJson.Serialize(await _gateway.GetChildrenAsync(id, 50, ct).ConfigureAwait(false)));
                        break;
                    case "relations":
                        result["relations"] = Page(await _gateway.GetRelationsAsync(id, ct).ConfigureAwait(false));
                        break;
                    case "access":
                        result["access"] = Page(await _gateway.GetAccessAsync(id, ct).ConfigureAwait(false));
                        break;
                    case "history":
                        result["history"] = Page(await _gateway.GetHistoryAsync(new[] { id }, 20, ct).ConfigureAwait(false));
                        break;
                }
            }
            return McpToolResult.Ok(result.ToString(Newtonsoft.Json.Formatting.None));
        }

        private static JObject Page(PilotTable table)
        {
            var page = DataSetPublisher.Page(null, table.Columns, table.Rows, 0, table.Rows.Count);
            if (!string.IsNullOrEmpty(table.Note))
                page["note"] = table.Note;
            return page;
        }

        // ---- сравнение ----

        private async Task<McpToolResult> CompareObjectsAsync(JObject args, CancellationToken ct)
        {
            var ids = ObjectIds(args, 10);
            if (ids.Length < 2)
                throw new PilotToolException("Для сравнения нужно хотя бы два объекта.");
            var baseFields = new[] { "id", "name", "type" };
            var table = await _gateway.GetObjectsTableAsync(ids, new Projection { Fields = baseFields, Attributes = new[] { "*" } }, ct).ConfigureAwait(false);

            var rows = table.Rows.Where(r => r[1] != null || r[2] != null).ToList();
            if (rows.Count < 2)
                throw new PilotToolException("Загрузились меньше двух объектов: остальные не существуют или недоступны.");

            var objects = new JArray(rows.Select(r => new JObject { ["id"] = Cells.Text(r[0]), ["name"] = Cells.Text(r[1]), ["type"] = Cells.Text(r[2]) }));
            var differences = new JObject();
            var same = new List<string>();
            for (var column = baseFields.Length; column < table.Columns.Length; column++)
            {
                var values = rows.Select(r => Cells.Text(r[column])).ToList();
                if (values.All(v => v.Length == 0))
                    continue;
                if (values.Distinct(StringComparer.Ordinal).Count() == 1)
                {
                    same.Add(table.Columns[column]);
                    continue;
                }
                var byObject = new JObject();
                for (var i = 0; i < rows.Count; i++)
                    byObject[Cells.Text(rows[i][0])] = values[i];
                differences[table.Columns[column]] = byObject;
            }

            var answer = new JObject
            {
                ["objects"] = objects,
                ["different"] = differences.Count,
                ["same"] = same.Count,
                ["differences"] = differences,
            };
            if (rows.Select(r => Cells.Text(r[2])).Distinct().Count() > 1)
                answer["note"] = "Объекты разных типов: сравнены атрибуты с одинаковыми именами, остальные считаются отсутствующими.";
            if (table.Rows.Count > rows.Count)
                answer["missing"] = table.Rows.Count - rows.Count;
            if (!string.IsNullOrEmpty(table.Note))
                answer["tableNote"] = table.Note;
            return McpToolResult.Ok(answer.ToString(Newtonsoft.Json.Formatting.None));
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
    }
}
