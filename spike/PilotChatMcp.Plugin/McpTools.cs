using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Ascon.Pilot.SDK;
using Newtonsoft.Json.Linq;

namespace PilotChatMcp
{
    internal sealed class McpTools
    {
        public sealed class CallStats
        {
            public long UiMs;
            public long WaitMs;
        }

        public sealed class Outcome
        {
            public object Payload;
            public CallStats Stats;
        }

        private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromMinutes(2);

        public static readonly JArray Definitions = JArray.Parse(@"[
 {""name"":""whoami"",""description"":""Текущий пользователь клиента Pilot: логин, имя, должности, id базы."",
  ""inputSchema"":{""type"":""object"",""properties"":{}},""annotations"":{""readOnlyHint"":true}},
 {""name"":""search_objects"",""description"":""Полнотекстовый поиск объектов Pilot по словам из названия и атрибутов. Возвращает id, название и тип."",
  ""inputSchema"":{""type"":""object"",""properties"":{""query"":{""type"":""string"",""description"":""Слова для поиска""},""type"":{""type"":""string"",""description"":""Имя типа, необязательно""},""max"":{""type"":""integer"",""description"":""До 50, по умолчанию 20""}},""required"":[""query""]},
  ""annotations"":{""readOnlyHint"":true}},
 {""name"":""get_object"",""description"":""Объект по id: тип, атрибуты, родитель, число дочерних, файлы, состояние."",
  ""inputSchema"":{""type"":""object"",""properties"":{""id"":{""type"":""string"",""description"":""GUID объекта""}},""required"":[""id""]},""annotations"":{""readOnlyHint"":true}},
 {""name"":""get_children"",""description"":""Дочерние объекты: id, название, тип."",
  ""inputSchema"":{""type"":""object"",""properties"":{""id"":{""type"":""string""},""max"":{""type"":""integer"",""description"":""До 200, по умолчанию 50""}},""required"":[""id""]},""annotations"":{""readOnlyHint"":true}},
 {""name"":""get_path"",""description"":""Путь объекта от корня базы: названия и id предков."",
  ""inputSchema"":{""type"":""object"",""properties"":{""id"":{""type"":""string""}},""required"":[""id""]},""annotations"":{""readOnlyHint"":true}},
 {""name"":""get_selection"",""description"":""Объекты, выбранные пользователем в обозревателе документов, и активная вкладка клиента."",
  ""inputSchema"":{""type"":""object"",""properties"":{}},""annotations"":{""readOnlyHint"":true}},
 {""name"":""get_type"",""description"":""Атрибуты типа объекта: имя, заголовок, тип значения. Нужен перед set_attribute."",
  ""inputSchema"":{""type"":""object"",""properties"":{""name"":{""type"":""string"",""description"":""Имя типа""}},""required"":[""name""]},""annotations"":{""readOnlyHint"":true}},
 {""name"":""set_attribute"",""description"":""Изменить атрибут объекта (строка, число, дата). Выполняется только после подтверждения пользователем в окне клиента; ответ приходит после решения сервера."",
  ""inputSchema"":{""type"":""object"",""properties"":{""id"":{""type"":""string""},""attribute"":{""type"":""string"",""description"":""Имя атрибута из get_type""},""value"":{""type"":""string"",""description"":""Новое значение; числа и даты в инвариантном формате""}},""required"":[""id"",""attribute"",""value""]},
  ""annotations"":{""destructiveHint"":true}}
]");

        private readonly Host _host;

        public McpTools(Host host)
        {
            _host = host;
        }

        private IObjectsRepository Repo => _host.Repository;

        public async Task<Outcome> CallAsync(string name, JObject args)
        {
            var stats = new CallStats();
            object payload;
            switch (name)
            {
                case "whoami": payload = await WhoAmI(stats); break;
                case "search_objects": payload = await SearchObjects(args, stats); break;
                case "get_object": payload = await GetObject(args, stats); break;
                case "get_children": payload = await GetChildren(args, stats); break;
                case "get_path": payload = await GetPath(args, stats); break;
                case "get_selection": payload = await GetSelection(stats); break;
                case "get_type": payload = await GetTypeInfo(args, stats); break;
                case "set_attribute": payload = await SetAttribute(args, stats); break;
                default: throw new ToolException("Неизвестный инструмент: " + name);
            }
            return new Outcome { Payload = payload, Stats = stats };
        }

        // Все обращения к SDK идут через UI-поток клиента: объекты SDK привязаны к его Dispatcher.
        private async Task<T> Ui<T>(Func<T> func, CallStats stats)
        {
            var sw = Stopwatch.StartNew();
            var result = await _host.Ui.InvokeAsync(func).Task.ConfigureAwait(false);
            if (stats != null)
                stats.UiMs += sw.ElapsedMilliseconds;
            return result;
        }

        private Task<object> WhoAmI(CallStats stats) => Ui<object>(() =>
        {
            var p = Repo.GetCurrentPerson();
            return new
            {
                id = p.Id,
                login = p.Login,
                name = p.DisplayName,
                isAdmin = p.IsAdmin,
                positions = p.Positions.Select(x => Repo.GetOrganisationUnit(x.Position)?.Title).Where(t => t != null).ToArray(),
                databaseId = Repo.GetDatabaseId(),
            };
        }, stats);

        private async Task<object> SearchObjects(JObject args, CallStats stats)
        {
            if (_host.Search == null)
                throw new ToolException("ISearchService недоступен в этом клиенте");
            var query = Required(args, "query");
            var max = Clamp(Int(args, "max", 20), 1, 50);
            var typeName = (string)args["type"];

            var builder = await Ui(() =>
            {
                var qb = _host.Search.GetObjectQueryBuilder()
                    .Must(ObjectFields.AllText.Be(query))
                    .Must(ObjectFields.ObjectState.BeAnyOf(new[] { ObjectState.Alive }))
                    .MaxResults(max);
                if (!string.IsNullOrWhiteSpace(typeName))
                {
                    var type = FindType(typeName);
                    qb = qb.Must(ObjectFields.TypeId.Be(type.Id));
                }
                return qb;
            }, stats);

            var sw = Stopwatch.StartNew();
            ISearchResult remote = null, local = null;
            var finished = await ObservableWait.RunAsync<ISearchResult>(_host.Ui, () => _host.Search.Search2(builder), r =>
            {
                if (r == null) return false;
                if (r.Kind == SearchResultKind.Remote) { remote = r; return true; }
                local = r;
                return false;
            }, SearchTimeout);
            stats.WaitMs += sw.ElapsedMilliseconds;
            var chosen = remote ?? local;
            if (chosen == null)
                throw new ToolException(finished ? "Поиск завершился без результата" : $"Pilot не ответил на поиск за {SearchTimeout.TotalSeconds} с");

            var ids = chosen.Result.Take(max).ToArray();
            var loaded = await LoadAsync(ids, stats);
            var items = await Ui(() => ids.Where(loaded.ContainsKey).Select(id => Brief(loaded[id])).ToArray(), stats);
            return new { total = chosen.Total, kind = chosen.Kind.ToString(), items };
        }

        private async Task<object> GetObject(JObject args, CallStats stats)
        {
            var obj = await LoadOneAsync(Guid(args, "id"), stats);
            return await Ui(() => Describe(obj), stats);
        }

        private async Task<object> GetChildren(JObject args, CallStats stats)
        {
            var parent = await LoadOneAsync(Guid(args, "id"), stats);
            var max = Clamp(Int(args, "max", 50), 1, 200);
            var ids = parent.Children.Take(max).ToArray();
            var loaded = await LoadAsync(ids, stats);
            var items = await Ui(() => ids.Where(loaded.ContainsKey).Select(id => Brief(loaded[id])).ToArray(), stats);
            return new { total = parent.Children.Count, items };
        }

        private async Task<object> GetPath(JObject args, CallStats stats)
        {
            var chain = new List<object>();
            var id = Guid(args, "id");
            for (var level = 0; level < 40 && id != System.Guid.Empty; level++)
            {
                var obj = await LoadOneAsync(id, stats);
                chain.Add(await Ui(() => Brief(obj), stats));
                if (obj.ParentId == obj.Id)
                    break;
                id = obj.ParentId;
            }
            chain.Reverse();
            return chain;
        }

        private async Task<object> GetSelection(CallStats stats)
        {
            var activeTab = await Ui(() => _host.Tabs.GetActiveTabPageTitle(), stats);
            return new { activeTab, selection = _host.Selection.Snapshot() };
        }

        private Task<object> GetTypeInfo(JObject args, CallStats stats)
        {
            var name = Required(args, "name");
            return Ui<object>(() =>
            {
                var type = FindType(name);
                return new
                {
                    name = type.Name,
                    title = type.Title,
                    attributes = type.Attributes.OrderBy(a => a.DisplaySortOrder)
                        .Select(a => new { name = a.Name, title = a.Title, type = a.Type.ToString(), obligatory = a.IsObligatory, service = a.IsService }).ToArray(),
                };
            }, stats);
        }

        private async Task<object> SetAttribute(JObject args, CallStats stats)
        {
            if (_host.Modifier == null)
                throw new ToolException("IObjectModifier недоступен в этом клиенте");
            var id = Guid(args, "id");
            var attrName = Required(args, "attribute");
            var raw = (string)args["value"] ?? throw new ToolException("Не задан value");

            var obj = await LoadOneAsync(id, stats);
            var plan = await Ui(() =>
            {
                var attr = obj.Type.Attributes.FirstOrDefault(a => a.Name == attrName)
                           ?? throw new ToolException($"У типа {obj.Type.Name} нет атрибута {attrName}");
                obj.Attributes.TryGetValue(attrName, out var old);
                return new { attr.Name, attr.Title, attr.Type, Old = old, Object = obj.DisplayName, Value = Parse(attr.Type, raw) };
            }, stats);

            var question = $"Изменить «{plan.Title}» ({plan.Name}) у объекта «{plan.Object}»\nбыло: {Show(plan.Old)}\nстанет: {Show(plan.Value)}";
            var swConfirm = Stopwatch.StartNew();
            var decision = await _host.Confirmations.RequestAsync(question, ConfirmTimeout);
            var confirmMs = swConfirm.ElapsedMilliseconds;
            _host.Log.Write("confirmation", new { id, attribute = attrName, decision = decision.ToString(), ms = confirmMs });
            switch (decision)
            {
                case Decision.Rejected: throw new ToolException("Пользователь отклонил изменение в окне клиента Pilot. Не повторяй запрос без новой просьбы пользователя.");
                case Decision.Timeout: throw new ToolException($"Пользователь не ответил на запрос подтверждения за {ConfirmTimeout.TotalMinutes} мин. Изменение не выполнено.");
                case Decision.Cancelled: throw new ToolException("Клиент Pilot закрывается, изменение не выполнено.");
            }

            var swApply = Stopwatch.StartNew();
            await Ui(() =>
            {
                var m = _host.Modifier;
                m.Clear();
                try
                {
                    var b = m.EditById(id);
                    switch (plan.Value)
                    {
                        case string s: b.SetAttribute(plan.Name, s); break;
                        case long l: b.SetAttribute(plan.Name, l); break;
                        case double d: b.SetAttribute(plan.Name, d); break;
                        case decimal dec: b.SetAttribute(plan.Name, dec); break;
                        case DateTime dt: b.SetAttribute(plan.Name, dt); break;
                        default: throw new ToolException("Тип значения не поддержан спайком");
                    }
                    m.Apply();
                }
                finally
                {
                    m.Clear();
                }
                return 0;
            }, stats);
            var applyMs = swApply.ElapsedMilliseconds;

            // Apply() возвращается до ответа сервера: ждём, пока объект перестанет быть «ожидает синхронизации».
            var trace = new List<object>();
            IDataObject settled = null;
            var swSettle = Stopwatch.StartNew();
            await ObservableWait.RunAsync<IDataObject>(_host.Ui, () => Repo.SubscribeObjects2(new[] { id }), o =>
            {
                if (o == null || o.Id != id) return false;
                o.Attributes.TryGetValue(plan.Name, out var now);
                trace.Add(new { ms = swSettle.ElapsedMilliseconds, state = o.State.ToString(), sync = o.SynchronizationState.ToString(), value = Show(now) });
                var done = o.State == DataState.Loaded && o.SynchronizationState != SynchronizationState.AwaitingForSynchronization
                           && (o.SynchronizationState == SynchronizationState.SynchronizationAborted || Equals(Normalize(now), Normalize(plan.Value)));
                if (done) settled = o;
                return done;
            }, SettleTimeout);
            stats.WaitMs += swSettle.ElapsedMilliseconds;

            if (settled == null)
                return new { applied = (bool?)null, message = $"Сервер не подтвердил запись за {SettleTimeout.TotalSeconds} с; изменение в очереди отправки клиента", confirmMs, applyMs, trace };
            if (settled.SynchronizationState == SynchronizationState.SynchronizationAborted)
                throw new ToolException("Сервер Pilot отклонил изменение (SynchronizationAborted). Изменение осталось в очереди отправки клиента.");
            return new { applied = true, attribute = plan.Name, value = Show(plan.Value), confirmMs, applyMs, settleMs = swSettle.ElapsedMilliseconds, trace };
        }

        // Только для стенда спайка (метод канала spike/create_test_object, агенту не виден): создаёт тестовый объект
        // для проверки записи. Тоже требует подтверждения во вкладке модуля.
        // Только для стенда спайка (метод канала spike/delete_test_object): удаляет в корзину тестовый объект спайка.
        // Отказывает, если это не «PilotChat spike test…» без дочерних объектов, созданный текущим пользователем. Требует подтверждения.
        public async Task<object> DeleteTestObjectAsync(JObject args)
        {
            var stats = new CallStats();
            var id = Guid(args, "id");
            var obj = await LoadOneAsync(id, stats);
            var me = await Ui(() => Repo.GetCurrentPerson(), stats);
            if (!obj.DisplayName.StartsWith("PilotChat spike test", StringComparison.Ordinal) || obj.Children.Count != 0 || obj.Creator == null || obj.Creator.Id != me.Id)
                throw new ToolException($"Объект {id} не тестовый объект спайка: удалять отказываюсь");
            var decision = await _host.Confirmations.RequestAsync($"Удалить в корзину тестовый объект «{obj.DisplayName}» ({id})", ConfirmTimeout);
            _host.Log.Write("confirmation", new { delete = id, decision = decision.ToString() });
            if (decision != Decision.Approved)
                throw new ToolException("Удаление не подтверждено: " + decision);
            await Ui(() =>
            {
                var m = _host.Modifier;
                m.Clear();
                try
                {
                    m.DeleteById(id);
                    m.Apply();
                }
                finally
                {
                    m.Clear();
                }
                return 0;
            }, stats);
            var trace = new List<object>();
            var sw = Stopwatch.StartNew();
            IDataObject settled = null;
            await ObservableWait.RunAsync<IDataObject>(_host.Ui, () => Repo.SubscribeObjects2(new[] { id }), o =>
            {
                if (o == null || o.Id != id) return false;
                trace.Add(new { ms = sw.ElapsedMilliseconds, state = o.State.ToString(), sync = o.SynchronizationState.ToString(), objectState = o.ObjectStateInfo?.State.ToString() });
                var done = o.SynchronizationState != SynchronizationState.AwaitingForSynchronization && o.ObjectStateInfo?.State == ObjectState.InRecycleBin;
                if (done) settled = o;
                return done;
            }, SettleTimeout);
            return new { id, objectState = settled?.ObjectStateInfo?.State.ToString() ?? "timeout", settleMs = sw.ElapsedMilliseconds, trace };
        }

        public async Task<object> CreateTestObjectAsync(JObject args)
        {
            var stats = new CallStats();
            var parentId = Guid(args, "parentId");
            var typeName = Required(args, "typeName");
            var attrName = Required(args, "attribute");
            var value = Required(args, "value");
            var parent = await LoadOneAsync(parentId, stats);
            var type = await Ui(() => FindType(typeName), stats);
            var question = $"Создать тестовый объект типа «{type.Title}» ({type.Name}) с {attrName} = «{value}» внутри «{parent.DisplayName}»";
            var decision = await _host.Confirmations.RequestAsync(question, ConfirmTimeout);
            _host.Log.Write("confirmation", new { create = typeName, decision = decision.ToString() });
            if (decision != Decision.Approved)
                throw new ToolException("Создание не подтверждено: " + decision);

            var id = System.Guid.NewGuid();
            await Ui(() =>
            {
                var m = _host.Modifier;
                m.Clear();
                try
                {
                    m.CreateById(id, parentId, type).SetAttribute(attrName, value);
                    m.Apply();
                }
                finally
                {
                    m.Clear();
                }
                return 0;
            }, stats);

            var trace = new List<object>();
            var sw = Stopwatch.StartNew();
            IDataObject settled = null;
            await ObservableWait.RunAsync<IDataObject>(_host.Ui, () => Repo.SubscribeObjects2(new[] { id }), o =>
            {
                if (o == null || o.Id != id) return false;
                trace.Add(new { ms = sw.ElapsedMilliseconds, state = o.State.ToString(), sync = o.SynchronizationState.ToString() });
                var done = o.State == DataState.Loaded && o.SynchronizationState != SynchronizationState.AwaitingForSynchronization;
                if (done) settled = o;
                return done;
            }, SettleTimeout);
            return new { id, sync = settled?.SynchronizationState.ToString() ?? "timeout", settleMs = sw.ElapsedMilliseconds, trace };
        }

        // IObjectsRepository.GetType для неизвестного имени возвращает пустой тип (Name = ""), а не null.
        private IType FindType(string name)
        {
            var type = Repo.GetType(name);
            if (type == null || string.IsNullOrEmpty(type.Name))
                throw new ToolException("Тип не найден: " + name);
            return type;
        }

        private async Task<IDataObject> LoadOneAsync(Guid id, CallStats stats)
        {
            var loaded = await LoadAsync(new[] { id }, stats);
            if (!loaded.TryGetValue(id, out var obj))
                throw new ToolException($"Объект {id} не загрузился за {LoadTimeout.TotalSeconds} с");
            if (obj.State == DataState.NonExistent)
                throw new ToolException($"Объект {id} не существует или нет доступа");
            return obj;
        }

        private async Task<Dictionary<Guid, IDataObject>> LoadAsync(Guid[] ids, CallStats stats)
        {
            var found = new Dictionary<Guid, IDataObject>();
            if (ids.Length == 0)
                return found;
            var pending = new HashSet<Guid>(ids);
            var sw = Stopwatch.StartNew();
            await ObservableWait.RunAsync<IDataObject>(_host.Ui, () => Repo.SubscribeObjects2(ids), o =>
            {
                if (o == null || (o.State != DataState.Loaded && o.State != DataState.NonExistent)) return false;
                if (pending.Remove(o.Id)) found[o.Id] = o;
                return pending.Count == 0;
            }, LoadTimeout);
            stats.WaitMs += sw.ElapsedMilliseconds;
            return found;
        }

        private static object Brief(IDataObject o) =>
            o.State == DataState.NonExistent
                ? (object)new { id = o.Id, missing = true }
                : new { id = o.Id, name = o.DisplayName, type = o.Type?.Name };

        private static object Describe(IDataObject o) => new
        {
            id = o.Id,
            name = o.DisplayName,
            type = o.Type?.Name,
            typeTitle = o.Type?.Title,
            parentId = o.ParentId,
            children = o.Children.Count,
            created = o.Created.ToString("s"),
            creator = o.Creator?.DisplayName,
            modified = o.ModifiedDate?.ToString("s"),
            modifiedBy = o.ModifiedBy?.DisplayName,
            state = o.ObjectStateInfo?.State.ToString(),
            sync = o.SynchronizationState.ToString(),
            attributes = o.Attributes.ToDictionary(kv => kv.Key, kv => Normalize(kv.Value)),
            files = o.Files.Select(f => new { name = f.Name, size = f.Size }).ToArray(),
        };

        private static object Parse(AttributeType type, string raw)
        {
            var inv = CultureInfo.InvariantCulture;
            switch (type)
            {
                case AttributeType.String: return raw;
                case AttributeType.Integer: return long.Parse(raw, inv);
                case AttributeType.Double: return double.Parse(raw, inv);
                case AttributeType.Decimal: return decimal.Parse(raw, inv);
                case AttributeType.DateTime: return DateTime.Parse(raw, inv, DateTimeStyles.RoundtripKind);
                default: throw new ToolException($"Атрибуты типа {type} спайк не меняет");
            }
        }

        private static object Normalize(object value)
        {
            switch (value)
            {
                case null: return null;
                case DateTime dt: return dt.ToString("s");
                case int i: return (long)i;
                case string _: case long _: case double _: case decimal _: case bool _: return value;
                case System.Collections.IEnumerable e: return e.Cast<object>().Select(Normalize).ToArray();
                default: return value.ToString();
            }
        }

        private static string Show(object value) => value == null ? "(пусто)" : Convert.ToString(Normalize(value), CultureInfo.InvariantCulture);

        private static string Required(JObject args, string name)
        {
            var value = (string)args[name];
            if (string.IsNullOrWhiteSpace(value))
                throw new ToolException("Не задан параметр " + name);
            return value;
        }

        private static Guid Guid(JObject args, string name)
        {
            if (!System.Guid.TryParse(Required(args, name), out var id))
                throw new ToolException($"Параметр {name} не GUID");
            return id;
        }

        private static int Int(JObject args, string name, int fallback) =>
            args[name] != null && args[name].Type == JTokenType.Integer ? (int)args[name] : fallback;

        private static int Clamp(int v, int min, int max) => Math.Max(min, Math.Min(max, v));
    }
}
