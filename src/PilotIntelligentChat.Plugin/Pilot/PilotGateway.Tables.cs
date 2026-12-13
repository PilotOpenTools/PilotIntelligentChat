using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Ascon.Pilot.SDK;
using Ascon.Pilot.SDK.Data;
using PilotIntelligentChat.Core.Pilot;

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>Чтение пачками: поиск с условиями, много объектов, дерево, люди, история, права, связи. Ответы таблицами.</summary>
    internal sealed partial class PilotGateway
    {
        private const int LoadChunk = 200;
        private const int MaxWalkVisited = 5000;
        private const int MaxAttributeColumns = 40;
        private const int MaxAncestors = 3000;
        private static readonly TimeSpan HistoryIdle = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan HistoryTotal = TimeSpan.FromSeconds(25);

        // ---- справочники для подписей ----

        private sealed class Lookups
        {
            public readonly Dictionary<Guid, string> States = new Dictionary<Guid, string>();
            public readonly Dictionary<int, string> Units = new Dictionary<int, string>();
        }

        private Task<Lookups> GetLookupsAsync() => OnUi(() =>
        {
            var lookups = new Lookups();
            try
            {
                foreach (var state in ObjectRepositoryExtensions.GetUserStates(_repository))
                    lookups.States[state.Id] = string.IsNullOrEmpty(state.Title) ? state.Name : state.Title;
            }
            catch (Exception ex)
            {
                _log?.Invoke("lookup-failed", new { what = "user-states", error = ex.GetType().Name });
            }
            try
            {
                foreach (var unit in _repository.GetOrganisationUnits())
                    lookups.Units[unit.Id] = unit.Title;
            }
            catch (Exception ex)
            {
                _log?.Invoke("lookup-failed", new { what = "org-units", error = ex.GetType().Name });
            }
            return lookups;
        });

        private string StateMachineTitle(IType type)
        {
            if (type.StateMachineId == Guid.Empty)
                return null;
            try
            {
                return ObjectRepositoryExtensions.GetUserStateMachines(_repository).FirstOrDefault(m => m.Id == type.StateMachineId)?.Title;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ---- загрузка пачками ----

        /// <summary>Загружает объекты кусками; что не пришло за время, в результат не попадает (вызывающий сообщает об этом в Note).</summary>
        private async Task<Dictionary<Guid, IDataObject>> LoadManyAsync(IList<Guid> ids)
        {
            var all = new Dictionary<Guid, IDataObject>();
            for (var offset = 0; offset < ids.Count; offset += LoadChunk)
            {
                var chunk = ids.Skip(offset).Take(LoadChunk).Distinct().ToArray();
                foreach (var pair in await LoadAsync(chunk).ConfigureAwait(false))
                    all[pair.Key] = pair.Value;
            }
            return all;
        }

        // ---- таблицы объектов ----

        private static string[] ResolveFields(Projection projection, bool withLevel)
        {
            var fields = (projection?.Fields != null && projection.Fields.Length > 0 ? projection.Fields : Projection.DefaultFields).ToList();
            if (withLevel && !fields.Contains("level"))
                fields.Insert(Math.Min(2, fields.Count), "level");
            if (!withLevel)
                fields.Remove("level");
            return fields.ToArray();
        }

        private static string ResolveAttributeName(string requested, IEnumerable<IDataObject> objects)
        {
            foreach (var o in objects)
                if (o.Attributes.ContainsKey(requested))
                    return requested;
            foreach (var o in objects)
            {
                var byTitle = o.Type?.Attributes.FirstOrDefault(a => string.Equals(a.Title, requested, StringComparison.OrdinalIgnoreCase));
                if (byTitle != null)
                    return byTitle.Name;
            }
            return requested;
        }

        private async Task<PilotTable> ToTableAsync(IList<Guid> ids, IDictionary<Guid, IDataObject> loaded, Projection projection,
            IDictionary<Guid, int> levels, List<string> notes)
        {
            var fields = ResolveFields(projection, levels != null);
            var lookups = await GetLookupsAsync().ConfigureAwait(false);
            IDictionary<Guid, IDataObject> ancestors = null;
            if (fields.Contains("path"))
                ancestors = await LoadAncestorsAsync(loaded).ConfigureAwait(false);

            return await OnUi(() =>
            {
                var present = ids.Where(loaded.ContainsKey).Select(id => loaded[id]).Where(o => o.State == DataState.Loaded).ToList();

                var requested = projection?.Attributes ?? new string[0];
                var attributeNames = new List<string>();
                if (requested.Contains("*"))
                {
                    foreach (var o in present)
                        foreach (var key in o.Attributes.Keys)
                            if (!attributeNames.Contains(key))
                                attributeNames.Add(key);
                    if (attributeNames.Count > MaxAttributeColumns)
                    {
                        notes?.Add("Атрибутов больше " + MaxAttributeColumns + ": показаны первые, нужные назови в attributes");
                        attributeNames = attributeNames.Take(MaxAttributeColumns).ToList();
                    }
                }
                else
                {
                    foreach (var name in requested.Take(MaxAttributeColumns))
                    {
                        var resolved = ResolveAttributeName(name, present);
                        if (!attributeNames.Contains(resolved))
                            attributeNames.Add(resolved);
                    }
                }

                var columns = new List<string>(fields);
                foreach (var name in attributeNames)
                    columns.Add(columns.Contains(name, StringComparer.OrdinalIgnoreCase) ? name + "_attr" : name);

                var table = new PilotTable { Columns = columns.ToArray(), Total = ids.Count };
                var emptyAttributes = new HashSet<string>(attributeNames);
                var missing = 0;
                foreach (var id in ids)
                {
                    var row = new object[columns.Count];
                    if (!loaded.TryGetValue(id, out var o) || o.State != DataState.Loaded)
                    {
                        missing++;
                        var idColumn = Array.IndexOf(fields, "id");
                        if (idColumn >= 0)
                            row[idColumn] = id.ToString();
                        table.Rows.Add(row);
                        continue;
                    }

                    for (var i = 0; i < fields.Length; i++)
                        row[i] = FieldCell(fields[i], o, lookups, ancestors, levels);
                    for (var i = 0; i < attributeNames.Count; i++)
                    {
                        if (!o.Attributes.TryGetValue(attributeNames[i], out var raw) || raw == null)
                            continue;
                        var definition = o.Type?.Attributes.FirstOrDefault(a => a.Name == attributeNames[i]);
                        var cell = AttributeCell(definition, raw, lookups);
                        row[fields.Length + i] = cell;
                        if (cell != null && !(cell is string text && text.Length == 0))
                            emptyAttributes.Remove(attributeNames[i]);
                    }
                    table.Rows.Add(row);
                }

                if (missing > 0)
                    notes?.Add(missing + " из " + ids.Count + " объектов не загрузились (не существуют, нет доступа или сервер не ответил): у них заполнен только id");
                if (!requested.Contains("*") && emptyAttributes.Count > 0 && present.Count > 0)
                    notes?.Add("Пустые у всех: " + string.Join(", ", emptyAttributes) + " (проверь имена через get_type)");
                if (notes != null && notes.Count > 0)
                    table.Note = string.Join(". ", notes);
                return table;
            }).ConfigureAwait(false);
        }

        private static object FieldCell(string field, IDataObject o, Lookups lookups, IDictionary<Guid, IDataObject> ancestors, IDictionary<Guid, int> levels)
        {
            switch (field)
            {
                case "id": return o.Id.ToString();
                case "name": return o.DisplayName;
                case "type": return o.Type?.Name;
                case "typeTitle": return o.Type?.Title;
                case "parentId": return o.ParentId == Guid.Empty ? null : o.ParentId.ToString();
                case "path": return PathOf(o, ancestors);
                case "created": return PilotTime.Iso(o.Created);
                case "creator": return o.Creator?.DisplayName;
                case "modified": return PilotTime.Iso(o.ModifiedDate);
                case "modifiedBy": return o.ModifiedBy?.DisplayName;
                case "state": return StateOf(o, lookups);
                case "children": return (long)o.Children.Count;
                case "files": return (long)o.Files.Count;
                case "size": return o.Files.Sum(f => f.Size);
                case "secret": return o.IsSecret;
                case "sync": return o.SynchronizationState.ToString();
                case "level": return levels != null && levels.TryGetValue(o.Id, out var level) ? (long)level : 0L;
                default: return null;
            }
        }

        private static string StateOf(IDataObject o, Lookups lookups)
        {
            var attribute = o.Type?.Attributes.FirstOrDefault(a => a.Type == AttributeType.UserState);
            if (attribute == null || !o.Attributes.TryGetValue(attribute.Name, out var raw) || !(raw is Guid id))
                return null;
            return lookups.States.TryGetValue(id, out var title) ? title : id.ToString();
        }

        private static string PathOf(IDataObject o, IDictionary<Guid, IDataObject> ancestors)
        {
            if (ancestors == null)
                return null;
            var names = new List<string>();
            var current = o;
            for (var depth = 0; depth < 40 && current.ParentId != Guid.Empty && current.ParentId != current.Id; depth++)
            {
                if (!ancestors.TryGetValue(current.ParentId, out var parent) || parent.State != DataState.Loaded)
                    break;
                if (parent.Id == SystemObjectIds.RootObjectId)
                    break;
                names.Add(parent.DisplayName);
                current = parent;
            }
            names.Reverse();
            return string.Join(" / ", names);
        }

        /// <summary>Подгружает предков всех объектов (для колонки path): уровень за уровнем, с общим пределом.</summary>
        private async Task<IDictionary<Guid, IDataObject>> LoadAncestorsAsync(IDictionary<Guid, IDataObject> loaded)
        {
            var known = new Dictionary<Guid, IDataObject>(loaded);
            var added = 0;
            for (var level = 0; level < 40 && added < MaxAncestors; level++)
            {
                var parents = await OnUi(() => known.Values.Where(o => o.State == DataState.Loaded).Select(o => o.ParentId)
                    .Where(p => p != Guid.Empty && !known.ContainsKey(p)).Distinct().ToArray()).ConfigureAwait(false);
                if (parents.Length == 0)
                    break;
                var fetched = await LoadManyAsync(parents.Take(MaxAncestors - added).ToArray()).ConfigureAwait(false);
                if (fetched.Count == 0)
                    break;
                foreach (var pair in fetched)
                    known[pair.Key] = pair.Value;
                added += fetched.Count;
            }
            return known;
        }

        private static object AttributeCell(IAttribute definition, object raw, Lookups lookups)
        {
            if (definition != null)
            {
                if (definition.Type == AttributeType.UserState && raw is Guid stateId)
                    return lookups.States.TryGetValue(stateId, out var stateTitle) ? stateTitle : stateId.ToString();
                if (definition.Type == AttributeType.OrgUnit)
                {
                    var unitId = raw is int i ? i : raw is long l ? (int)l : (int?)null;
                    if (unitId != null)
                        return lookups.Units.TryGetValue(unitId.Value, out var unit) ? unit : unitId.Value.ToString(CultureInfo.InvariantCulture);
                }
            }

            var normalized = Normalize(raw);
            if (normalized is object[] items)
                return string.Join("; ", items.Select(x => Convert.ToString(x, CultureInfo.InvariantCulture)));
            return normalized;
        }

        // ---- поиск ----

        public async Task<PilotTable> SearchTableAsync(ObjectQuery query, Projection projection, CancellationToken cancellation)
        {
            if (_search == null)
                throw new PilotToolException("Поиск недоступен в этом клиенте");

            var builder = await OnUi(() => BuildQuery(query)).ConfigureAwait(false);

            // Поиск сначала отвечает из локального кэша, затем сервером: ждём ответ сервера, иначе берём последний локальный.
            var timeout = TimeSpan.FromSeconds(SearchTimeout.TotalSeconds * (query.Max > 300 ? 2 : 1));
            var outcome = await RunSearchAsync(builder, timeout).ConfigureAwait(false);
            if (outcome.Empty)
                throw new PilotToolException(outcome.Finished
                    ? "Поиск завершился без результата"
                    : "Pilot не ответил на поиск за " + (int)timeout.TotalSeconds + " с (нет ответа даже из локального кэша клиента). Объекты можно найти иначе: get_client_context (что выбрано у пользователя), get_children и get_path от корня.", "search-timeout");

            var ids = outcome.Merge(query.Max, out var mergedTotal, out var fromCache).ToArray();
            var notes = new List<string>();
            if (outcome.Remote == null)
                notes.Add("Ответил только локальный кэш клиента (сервер не ответил вовремя): результат может быть неполным");
            else if (fromCache > 0)
                notes.Add("К ответу сервера добавлено из локального кэша клиента: " + fromCache + " (только что созданные или изменённые объекты, которые индекс сервера ещё не показывает)");
            var loaded = await LoadManyAsync(ids).ConfigureAwait(false);
            var table = await ToTableAsync(ids, loaded, projection, null, notes).ConfigureAwait(false);
            table.Total = mergedTotal;
            return table;
        }

        private sealed class SearchOutcome
        {
            public ISearchResult Remote;
            public ISearchResult Local;
            public bool Finished;

            /// <summary>Ничего не пришло ни с сервера, ни из кэша.</summary>
            public bool Empty => Remote == null && Local == null;

            /// <summary>
            /// Результат сервера, к которому добавлено то, что нашёл локальный кэш клиента и чего у сервера нет. Только что созданные или изменённые
            /// объекты клиент знает сразу, а индекс сервера их ещё не видит (иногда минутами): без объединения они пропадали из ответа.
            /// </summary>
            public List<Guid> Merge(int take, out long total, out int fromCache)
            {
                var merged = SearchMerge.Combine(Remote?.Result, Remote?.Total ?? 0, Local?.Result, Local?.Total ?? 0, take);
                total = merged.Total;
                fromCache = merged.FromCache;
                return merged.Ids;
            }
        }

        /// <summary>
        /// Поиск Search2 с запасным Search: если новый метод молчит дольше PilotTimeouts.SearchFallbackAfter или бросает исключение, рядом идёт старый.
        /// Какой путь ответил, пишется в журнал, когда он не основной.
        /// </summary>
        private async Task<SearchOutcome> RunSearchAsync(IQueryBuilder builder, TimeSpan timeout)
        {
            var outcome = new SearchOutcome();
#pragma warning disable CS0618 // Search в SDK 26.20 помечен устаревшим, но это единственный запасной путь, если Search2 не отвечает
            var result = await ObservableWait.RunWithFallbackAsync<ISearchResult>(_ui, () => _search.Search2(builder), () => _search.Search(builder), r =>
            {
                if (r == null)
                    return false;
                if (r.Kind == SearchResultKind.Remote)
                {
                    outcome.Remote = r;
                    return true;
                }
                outcome.Local = r;
                return false;
            }, PilotTimeouts.SearchFallbackAfter, timeout).ConfigureAwait(false);
#pragma warning restore CS0618
            outcome.Finished = result.Done;
            if (result.Path != "primary" || result.PrimaryError != null || result.Ms >= 3000)
                _log?.Invoke("pilot-search", new { path = result.Path, remote = outcome.Remote != null, local = outcome.Local != null, ms = result.Ms, primaryError = result.PrimaryError, fallbackError = result.FallbackError });
            return outcome;
        }

        private static DateTime Utc(DateTime value) => value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();

        private IQueryBuilder BuildQuery(ObjectQuery q)
        {
            var state = q.InRecycleBin ? ObjectState.InRecycleBin : ObjectState.Alive;
            var qb = _search.GetObjectQueryBuilder()
                .Must(ObjectFields.ObjectState.BeAnyOf(new[] { state }))
                .MaxResults(q.Max);

            if (!string.IsNullOrWhiteSpace(q.Text))
                qb = qb.Must(ObjectFields.AllText.Be(q.Text));
            IType type = null;
            if (!string.IsNullOrWhiteSpace(q.TypeName))
            {
                type = FindType(q.TypeName);
                qb = qb.Must(ObjectFields.TypeId.Be(type.Id));
            }
            if (q.UnderId != null)
                qb = qb.InContext(q.UnderId.Value);
            if (!string.IsNullOrWhiteSpace(q.Creator))
                qb = qb.Must(ObjectFields.CreatorId.Be(FindPerson(q.Creator).Id));
            if (!string.IsNullOrWhiteSpace(q.State))
                qb = qb.Must(ObjectFields.StateId.Be(FindUserState(q.State)));

            var floor = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var ceiling = DateTime.UtcNow.AddDays(2);
            if (q.CreatedFrom != null || q.CreatedTo != null)
                qb = qb.Must(ObjectFields.CreatedDate.BeInRange(q.CreatedFrom != null ? Utc(q.CreatedFrom.Value) : floor, q.CreatedTo != null ? Utc(q.CreatedTo.Value) : ceiling));
            if (q.ModifiedFrom != null || q.ModifiedTo != null)
                qb = qb.Must(ObjectFields.ModifiedDate.BeInRange(q.ModifiedFrom != null ? Utc(q.ModifiedFrom.Value) : floor, q.ModifiedTo != null ? Utc(q.ModifiedTo.Value) : ceiling));
            if (q.MinFileSize != null)
                qb = qb.Must(ObjectFields.AllFilesSizeInBytes.BeInRange(q.MinFileSize.Value, long.MaxValue));

            if (q.Attributes != null)
                foreach (var pair in q.Attributes)
                    qb = qb.Must(AttributeTerm(type, pair.Key, pair.Value));

            if (!string.IsNullOrWhiteSpace(q.SortBy))
            {
                var field = q.SortBy.ToLowerInvariant() == "created" ? (INamedField)ObjectFields.CreatedDate
                    : q.SortBy.ToLowerInvariant() == "modified" ? ObjectFields.ModifiedDate
                    : ObjectFields.AllFilesSizeInBytes;
                qb = qb.SortBy(field, q.Descending ? ListSortDirection.Descending : ListSortDirection.Ascending);
            }
            return qb;
        }

        private ISearchTerm AttributeTerm(IType type, string name, string value)
        {
            var attribute = type?.Attributes.FirstOrDefault(a => a.Name == name)
                            ?? type?.Attributes.FirstOrDefault(a => string.Equals(a.Title, name, StringComparison.OrdinalIgnoreCase));
            if (attribute == null)
                throw new PilotToolException("У типа " + type?.Name + " нет атрибута " + name + ". Посмотри get_type.");
            var inv = CultureInfo.InvariantCulture;
            try
            {
                switch (attribute.Type)
                {
                    case AttributeType.Integer:
                    case AttributeType.Numerator:
                        return AttributeFields.Integer(attribute.Name).Be(long.Parse(value, inv));
                    case AttributeType.Double:
                    case AttributeType.Decimal:
                        return AttributeFields.Double(attribute.Name).Be(double.Parse(value, inv));
                    case AttributeType.Boolean:
                        return AttributeFields.Bool(attribute.Name).Be(bool.Parse(value));
                    case AttributeType.DateTime:
                    {
                        var day = DateTime.Parse(value, inv, DateTimeStyles.RoundtripKind).Date;
                        return AttributeFields.DateTime(attribute.Name).BeInRange(Utc(day), Utc(day.AddDays(1)));
                    }
                    case AttributeType.UserState:
                        return AttributeFields.State(attribute.Name).Be(FindUserState(value));
                    case AttributeType.OrgUnit:
                        return AttributeFields.OrgUnit(attribute.Name).Be(FindOrgUnitId(value));
                    default:
                        return AttributeFields.String(attribute.Name).Be(value);
                }
            }
            catch (FormatException)
            {
                throw new PilotToolException("Значение «" + value + "» не подходит атрибуту " + attribute.Name + " (" + attribute.Type + ").");
            }
        }

        private IPerson FindPerson(string who)
        {
            var needle = who.Trim();
            var people = _repository.GetPeople().ToList();
            var exact = people.Where(p => string.Equals(p.Login, needle, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count == 0)
                exact = people.Where(p => string.Equals(p.DisplayName, needle, StringComparison.OrdinalIgnoreCase) || string.Equals(p.FullName, needle, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count == 0)
                exact = people.Where(p => (p.DisplayName ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0
                                          || (p.FullName ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0
                                          || (p.Login ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (exact.Count == 0)
                throw new PilotToolException("Сотрудник «" + who + "» не найден. Посмотри find_people.");
            if (exact.Count > 1)
                throw new PilotToolException("Под «" + who + "» подходят несколько сотрудников: " + string.Join("; ", exact.Take(6).Select(p => p.DisplayName + " (" + p.Login + ")")) + ". Укажи логин.");
            return exact[0];
        }

        private Guid FindUserState(string name)
        {
            var needle = name.Trim();
            var states = ObjectRepositoryExtensions.GetUserStates(_repository).Where(s => !s.IsDeleted).ToList();
            var matches = states.Where(s => string.Equals(s.Title, needle, StringComparison.OrdinalIgnoreCase) || string.Equals(s.Name, needle, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0)
                matches = states.Where(s => (s.Title ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (matches.Count == 0)
                throw new PilotToolException("Состояние «" + name + "» не найдено. Посмотри get_workflow_states.");
            if (matches.Select(s => s.Id).Distinct().Count() > 1)
                throw new PilotToolException("Под «" + name + "» подходят состояния: " + string.Join("; ", matches.Take(6).Select(s => s.Title)) + ". Назови точнее.");
            return matches[0].Id;
        }

        private int FindOrgUnitId(string name)
        {
            if (int.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
                return id;
            var needle = name.Trim();
            var units = _repository.GetOrganisationUnits().Where(u => !u.IsDeleted).ToList();
            var matches = units.Where(u => string.Equals(u.Title, needle, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0)
                matches = units.Where(u => (u.Title ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (matches.Count == 0)
                throw new PilotToolException("Подразделение или должность «" + name + "» не найдены. Посмотри find_org_units.");
            if (matches.Count > 1)
                throw new PilotToolException("Под «" + name + "» подходят: " + string.Join("; ", matches.Take(6).Select(u => u.Title + " (" + u.Id + ")")) + ". Укажи id.");
            return matches[0].Id;
        }

        // ---- много объектов, дерево ----

        public async Task<PilotTable> GetObjectsTableAsync(Guid[] ids, Projection projection, CancellationToken cancellation)
        {
            var distinct = ids.Distinct().ToArray();
            var loaded = await LoadManyAsync(distinct).ConfigureAwait(false);
            return await ToTableAsync(distinct, loaded, projection, null, new List<string>()).ConfigureAwait(false);
        }

        public async Task<PilotTable> WalkTreeAsync(Guid rootId, int maxDepth, string typeName, int max, Projection projection, CancellationToken cancellation)
        {
            if (rootId == Guid.Empty)
                rootId = SystemObjectIds.RootObjectId;
            var typeFilter = string.IsNullOrWhiteSpace(typeName) ? null : await OnUi(() => FindType(typeName).Name).ConfigureAwait(false);
            var root = await LoadOneAsync(rootId).ConfigureAwait(false);

            var all = new Dictionary<Guid, IDataObject> { [root.Id] = root };
            var levels = new Dictionary<Guid, int>();
            var result = new List<Guid>();
            var notes = new List<string>();
            var frontier = new List<IDataObject> { root };
            var visited = 0;
            var full = false;

            for (var level = 1; level <= maxDepth && frontier.Count > 0 && !full; level++)
            {
                var childIds = await OnUi(() => frontier.SelectMany(p => p.Children).Distinct().Where(id => !all.ContainsKey(id)).ToArray()).ConfigureAwait(false);
                if (childIds.Length == 0)
                    break;
                if (visited + childIds.Length > MaxWalkVisited)
                {
                    childIds = childIds.Take(Math.Max(0, MaxWalkVisited - visited)).ToArray();
                    notes.Add("Обход остановлен на " + MaxWalkVisited + " просмотренных объектах: начни с более глубокой папки (id)");
                    full = true;
                }

                var loaded = await LoadManyAsync(childIds).ConfigureAwait(false);
                var next = new List<IDataObject>();
                var levelNow = level;
                await OnUi(() =>
                {
                    foreach (var id in childIds)
                    {
                        if (!loaded.TryGetValue(id, out var o) || o.State != DataState.Loaded)
                            continue;
                        all[id] = o;
                        levels[id] = levelNow;
                        visited++;
                        if (typeFilter == null || o.Type?.Name == typeFilter)
                        {
                            if (result.Count < max)
                                result.Add(id);
                            else
                                full = true;
                        }
                        if (o.Children.Count > 0)
                            next.Add(o);
                    }
                    return 0;
                }).ConfigureAwait(false);
                if (loaded.Count < childIds.Length)
                    notes.Add("На уровне " + level + " загрузились " + loaded.Count + " из " + childIds.Length + " объектов");
                frontier = next;
            }
            if (result.Count >= max)
                notes.Add("Показаны первые " + max + " по обходу в ширину: подними max или начни глубже");

            var table = await ToTableAsync(result, all, projection, levels, notes).ConfigureAwait(false);
            table.Total = result.Count;
            return table;
        }

        // ---- люди и оргструктура ----

        public Task<PilotTable> FindPeopleAsync(string query, bool includeDeleted, int max, CancellationToken cancellation) => OnUi(() =>
        {
            var needle = (query ?? "").Trim();
            var people = _repository.GetPeople().Where(p => includeDeleted || !p.IsDeleted).ToList();
            var matched = people.Select(p => new { Person = p, Positions = PositionTitles(p) })
                .Where(x => needle.Length == 0
                            || (x.Person.Login ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0
                            || (x.Person.DisplayName ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0
                            || (x.Person.FullName ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0
                            || (x.Person.Comment ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0
                            || x.Positions.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(x => x.Person.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();

            var columns = includeDeleted
                ? new[] { "id", "login", "name", "positions", "admin", "deleted" }
                : new[] { "id", "login", "name", "positions", "admin" };
            var table = new PilotTable { Columns = columns, Total = matched.Count };
            foreach (var x in matched.Take(max))
            {
                var row = new List<object> { (long)x.Person.Id, x.Person.Login, x.Person.DisplayName, x.Positions, x.Person.IsAdmin };
                if (includeDeleted)
                    row.Add(x.Person.IsDeleted);
                table.Rows.Add(row.ToArray());
            }
            return table;
        });

        private string PositionTitles(IPerson person) =>
            string.Join("; ", person.Positions.OrderBy(p => p.Order)
                .Select(p => _repository.GetOrganisationUnit(p.Position)?.Title).Where(t => !string.IsNullOrEmpty(t)));

        public Task<PilotTable> FindOrgUnitsAsync(string query, string kind, int max, CancellationToken cancellation) => OnUi(() =>
        {
            var wanted = (kind ?? "any").Trim().ToLowerInvariant();
            if (wanted != "any" && wanted != "position" && wanted != "unit")
                throw new PilotToolException("kind: position, unit или any.");
            var needle = (query ?? "").Trim();
            return OrgUnitTable(u => (wanted == "any" || (wanted == "position") == u.IsPosition)
                                     && (needle.Length == 0 || (u.Title ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0), max);
        });

        /// <summary>Таблица подразделений и должностей: id, title, kind, parent, chief, people. Вызывать на UI-потоке клиента.</summary>
        private PilotTable OrgUnitTable(Func<IOrganisationUnit, bool> filter, int max)
        {
            var units = _repository.GetOrganisationUnits().Where(u => !u.IsDeleted).ToList();
            var parents = new Dictionary<int, int>();
            foreach (var unit in units)
                foreach (var child in unit.Children)
                    parents[child] = unit.Id;
            var holders = new Dictionary<int, List<string>>();
            foreach (var person in _repository.GetPeople().Where(p => !p.IsDeleted))
                foreach (var position in person.Positions)
                {
                    if (!holders.TryGetValue(position.Position, out var list))
                        holders[position.Position] = list = new List<string>();
                    list.Add(person.DisplayName);
                }
            var titles = units.ToDictionary(u => u.Id, u => u.Title);

            var matched = units.Where(filter).OrderBy(u => u.Title, StringComparer.CurrentCultureIgnoreCase).ToList();

            var table = new PilotTable { Columns = new[] { "id", "title", "kind", "parent", "chief", "people" }, Total = matched.Count };
            foreach (var unit in matched.Take(max))
            {
                holders.TryGetValue(unit.Id, out var people);
                var shown = people == null ? null : string.Join("; ", people.Take(8)) + (people.Count > 8 ? "; +" + (people.Count - 8) : "");
                table.Rows.Add(new object[]
                {
                    (long)unit.Id, unit.Title, unit.IsPosition ? "position" : "unit",
                    parents.TryGetValue(unit.Id, out var parent) && titles.TryGetValue(parent, out var parentTitle) ? parentTitle : null,
                    unit.IsChief, shown,
                });
            }
            return table;
        }

        // ---- состояния ----

        public Task<PilotTable> GetWorkflowAsync(string filter, string mode, CancellationToken cancellation) => OnUi(() =>
        {
            var needle = (filter ?? "").Trim();
            var transitions = string.Equals(mode, "transitions", StringComparison.OrdinalIgnoreCase);
            if (!transitions && !string.IsNullOrWhiteSpace(mode) && !string.Equals(mode, "states", StringComparison.OrdinalIgnoreCase))
                throw new PilotToolException("mode: states или transitions.");

            var states = ObjectRepositoryExtensions.GetUserStates(_repository).Where(s => !s.IsDeleted).ToDictionary(s => s.Id, s => s);
            var machines = ObjectRepositoryExtensions.GetUserStateMachines(_repository).ToList();
            string Title(Guid id) => states.TryGetValue(id, out var s) ? (string.IsNullOrEmpty(s.Title) ? s.Name : s.Title) : id.ToString();
            bool Hit(string text) => needle.Length == 0 || (text ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;

            if (transitions)
            {
                var table = new PilotTable { Columns = new[] { "machine", "from", "to", "name", "positions" } };
                foreach (var machine in machines)
                    foreach (var pair in machine.StateTransitions)
                        foreach (var transition in pair.Value ?? Enumerable.Empty<ITransition>())
                        {
                            var from = Title(pair.Key);
                            var to = Title(transition.StateTo);
                            if (!(Hit(machine.Title) || Hit(from) || Hit(to)))
                                continue;
                            table.Rows.Add(new object[] { machine.Title, from, to, transition.DisplayName, transition.AvailableForPositionsSource == null ? null : string.Join("; ", transition.AvailableForPositionsSource) });
                        }
                table.Total = table.Rows.Count;
                return table;
            }

            var usage = new Dictionary<Guid, List<string>>();
            foreach (var machine in machines)
            {
                var used = new HashSet<Guid>(machine.StateTransitions.Keys);
                foreach (var list in machine.StateTransitions.Values)
                    foreach (var transition in list ?? Enumerable.Empty<ITransition>())
                        used.Add(transition.StateTo);
                foreach (var id in used)
                {
                    if (!usage.TryGetValue(id, out var names))
                        usage[id] = names = new List<string>();
                    names.Add(machine.Title);
                }
            }
            var result = new PilotTable { Columns = new[] { "id", "name", "title", "machines" } };
            foreach (var state in states.Values.OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase))
            {
                usage.TryGetValue(state.Id, out var machineTitles);
                var machineText = machineTitles == null ? null : string.Join("; ", machineTitles);
                if (!(Hit(state.Title) || Hit(state.Name) || Hit(machineText)))
                    continue;
                result.Rows.Add(new object[] { state.Id.ToString(), state.Name, state.Title, machineText });
            }
            result.Total = result.Rows.Count;
            return result;
        });

        // ---- история, права, связи ----

        public async Task<PilotTable> GetHistoryAsync(Guid[] ids, int max, CancellationToken cancellation)
        {
            // GetHistoryItems принимает id записей истории, а не объектов (с id объектов сервер отвечает «HistoryItem ... does not exist»
            // и клиент показывает окно ошибки). Id записей есть у загруженного объекта.
            var loaded = await LoadAsync(ids).ConfigureAwait(false);
            var historyIds = await OnUi(() => loaded.Values.Where(o => o.State != DataState.NonExistent).SelectMany(o => o.HistoryItems()).Distinct().ToArray()).ConfigureAwait(false);
            var items = historyIds.Length == 0
                ? new List<IHistoryItem>()
                : await ObservableWait.CollectAsync<IHistoryItem>(_ui, () => _repository.GetHistoryItems(historyIds), HistoryIdle, HistoryTotal).ConfigureAwait(false);
            return await OnUi(() =>
            {
                var sorted = items.Where(i => i != null).OrderByDescending(i => i.Created).ToList();
                var table = new PilotTable { Columns = new[] { "date", "objectId", "object", "who", "reason" }, Total = sorted.Count };
                foreach (var item in sorted.Take(max))
                    table.Rows.Add(new object[]
                    {
                        PilotTime.Iso(item.Created), item.ObjectId.ToString(), item.Object?.DisplayName,
                        _repository.GetPerson(item.CreatorId)?.DisplayName, item.Reason,
                    });
                if (sorted.Count == 0)
                    table.Note = historyIds.Length == 0
                        ? "У объектов нет записей истории (запись появляется при изменениях, которые клиент помечает для истории)"
                        : "Сервер не ответил по записям истории за " + (int)HistoryTotal.TotalSeconds + " с";
                return table;
            }).ConfigureAwait(false);
        }

        public async Task<PilotTable> GetAccessAsync(Guid id, CancellationToken cancellation)
        {
            var obj = await LoadOneAsync(id).ConfigureAwait(false);
            return await OnUi(() =>
            {
                var table = new PilotTable { Columns = new[] { "who", "whoId", "kind", "level", "type", "inheritance", "inherited", "until", "inheritedFrom" } };
                string Who(int unitId, out string kind)
                {
                    var unit = _repository.GetOrganisationUnit(unitId);
                    kind = unit == null ? null : unit.IsPosition ? "position" : "unit";
                    return unit?.Title ?? "#" + unitId.ToString(CultureInfo.InvariantCulture);
                }

                object Until(DateTime value) => value.Year >= 3000 || value == default(DateTime) ? null : PilotTime.Iso(value);

                foreach (var record in obj.Access2)
                {
                    var who = Who(record.OrgUnitId, out var kind);
                    var access = record.Access;
                    table.Rows.Add(new object[]
                    {
                        who, (long)record.OrgUnitId, kind, access.AccessLevel.ToString(), access.Type.ToString(), access.Inheritance.ToString(),
                        access.IsInherited, Until(access.ValidThrough),
                        record.InheritanceSource == Guid.Empty || record.InheritanceSource == obj.Id ? null : record.InheritanceSource.ToString(),
                    });
                }
                table.Total = table.Rows.Count;
                if (obj.IsSecret)
                    table.Note = "Объект секретный: права из родителей не наследуются";
                return table;
            }).ConfigureAwait(false);
        }

        public async Task<PilotTable> GetRelationsAsync(Guid id, CancellationToken cancellation)
        {
            var obj = await LoadOneAsync(id).ConfigureAwait(false);
            var relations = await OnUi(() => obj.Relations.Select(r => new { r.Name, Kind = r.Type.ToString(), r.TargetId, Version = r.VersionId }).ToList()).ConfigureAwait(false);
            var targets = await LoadManyAsync(relations.Select(r => r.TargetId).Distinct().Take(200).ToList()).ConfigureAwait(false);
            return await OnUi(() =>
            {
                var table = new PilotTable { Columns = new[] { "name", "kind", "targetId", "target", "targetType", "version" }, Total = relations.Count };
                foreach (var r in relations)
                {
                    targets.TryGetValue(r.TargetId, out var target);
                    var found = target != null && target.State == DataState.Loaded;
                    table.Rows.Add(new object[]
                    {
                        r.Name, r.Kind, r.TargetId.ToString(), found ? target.DisplayName : null, found ? target.Type?.Name : null,
                        r.Version == default(DateTime) ? null : PilotTime.Iso(r.Version),
                    });
                }
                return table;
            }).ConfigureAwait(false);
        }
    }
}
