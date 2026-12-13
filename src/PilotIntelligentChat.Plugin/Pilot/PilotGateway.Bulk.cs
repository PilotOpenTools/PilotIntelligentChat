using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Ascon.Pilot.SDK;
using PilotIntelligentChat.Core.Pilot;
using NetIntelligentChat.Core.Localization;

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>
    /// Запись пачками. План собирается заранее и проверяет всё (типы значений, атрибуты, права), чтобы карточка показала точный итог;
    /// исполнение идёт кусками по <see cref="WriteChunk"/> объектов: один Apply на кусок и ожидание ответа сервера по каждому объекту.
    /// После первого отклонённого куска остальные не запускаются.
    /// </summary>
    internal sealed partial class PilotGateway
    {
        private const int WriteChunk = 40;
        private const int ProblemsShown = 10;
        private const int ExamplesShown = 5;

        private static readonly string[] ReportColumns = { "id", "name", "result", "message" };

        // ---- общее ----

        private sealed class ChunkResult
        {
            public string Result;
            public string Message;
        }

        private static string Quote(string name) => "«" + (string.IsNullOrEmpty(name) ? "без названия" : name) + "»";

        private static string Short(string text, int max = 40)
        {
            text = text ?? "";
            return text.Length <= max ? text : text.Substring(0, max) + "…";
        }

        private static string ShowValue(object value) => Short(Show(value), 30);

        private static bool SameValue(object a, object b)
        {
            var x = Normalize(a);
            var y = Normalize(b);
            if (x == null || y == null)
                return x == null && y == null;
            if (IsNumber(x) && IsNumber(y))
                return Math.Abs(Convert.ToDouble(x, CultureInfo.InvariantCulture) - Convert.ToDouble(y, CultureInfo.InvariantCulture)) < 1e-9;
            return Equals(x, y);
        }

        /// <summary>Папка, из которой объект ушёл в корзину (атрибут Delete_source; в SDK DELETE_SOURCE_PARENT); null, если её нет.</summary>
        private static Guid? DeleteSourceParent(IDataObject o)
        {
            if (!o.Attributes.TryGetValue(SystemAttributeNames.DELETE_SOURCE_PARENT, out var value))
                return null;
            if (value is Guid id && id != Guid.Empty)
                return id;
            if (value is string text && Guid.TryParse(text, out var parsed) && parsed != Guid.Empty)
                return parsed;
            return null;
        }

        private static bool InBin(IDataObject o) => o.ObjectStateInfo?.State == ObjectState.InRecycleBin;

        private static bool Gone(IDataObject o) => o.ObjectStateInfo?.State == ObjectState.DeletedPermanently;

        private static bool IsNumber(object value) => value is long || value is double || value is decimal || value is int;

        private static void RaiseProblems(List<string> problems, int total)
        {
            if (problems.Count == 0)
                return;
            throw new PilotToolException("Ничего не изменено: " + problems.Count + " из " + total + " с ошибкой. Первые: " +
                                         string.Join("; ", problems.Take(ProblemsShown)) + ". Исправь значения или передай skipInvalid=true, чтобы пропустить такие объекты.");
        }

        /// <summary>Ждёт, пока сервер ответит по каждому объекту куска: принято, отклонено или нет ответа за время.</summary>
        /// <param name="goneIsOk">
        /// true для изменений, после которых объект может пропасть из видимых пользователю (права, перенос): исчезновение считается успехом.
        /// false для создания и загрузки: у нового объекта «нет» значит «сервер ещё не прислал», ждём его появления.
        /// </param>
        private async Task<Dictionary<Guid, ChunkResult>> WaitSettledAsync(Guid[] ids, Func<IDataObject, bool> expected, TimeSpan? timeoutOverride = null, bool goneIsOk = false)
        {
            var results = new Dictionary<Guid, ChunkResult>();
            var pending = new HashSet<Guid>(ids);
            var timeout = timeoutOverride ?? TimeSpan.FromSeconds(30 + ids.Length * 0.5);
            await ObservableWait.RunAsync<IDataObject>(_ui, () => _repository.SubscribeObjects2(ids), o =>
            {
                if (o == null || !pending.Contains(o.Id))
                    return false;
                if (o.State == DataState.NonExistent)
                {
                    if (!goneIsOk)
                        return false;
                    results[o.Id] = new ChunkResult { Result = "ok", Message = "объект стал недоступен вам после изменения" };
                    pending.Remove(o.Id);
                    return pending.Count == 0;
                }
                if (o.State != DataState.Loaded || o.SynchronizationState == SynchronizationState.AwaitingForSynchronization)
                    return false;
                if (o.SynchronizationState == SynchronizationState.SynchronizationAborted)
                {
                    results[o.Id] = new ChunkResult { Result = "rejected", Message = "сервер отклонил изменение (клиент мог показать окно ошибки: нажми в нём «Удалить изменения», иначе чтение вернёт несохранённое значение)" };
                    pending.Remove(o.Id);
                    return pending.Count == 0;
                }
                if (!expected(o))
                    return false;
                results[o.Id] = new ChunkResult { Result = "ok" };
                pending.Remove(o.Id);
                return pending.Count == 0;
            }, timeout).ConfigureAwait(false);

            foreach (var id in pending)
                results[id] = new ChunkResult { Result = "unconfirmed", Message = "сервер не подтвердил за " + (int)timeout.TotalSeconds + " с; изменение в очереди отправки клиента" };
            return results;
        }

        private sealed class ReportItem
        {
            public Guid Key;
            public string ObjectId;
            public string Name;
        }

        private static List<ReportItem> ReportItems<T>(IEnumerable<T> items, Func<T, Guid> key, Func<T, string> name) =>
            items.Select(i => new ReportItem { Key = key(i), ObjectId = key(i).ToString(), Name = name(i) }).ToList();

        private static WriteOutcome BulkOutcome(List<ReportItem> items, Dictionary<Guid, ChunkResult> results, Stopwatch timer)
        {
            var report = new PilotTable { Columns = ReportColumns, Total = items.Count };
            var done = 0;
            var failed = 0;
            var anyRejected = false;
            foreach (var item in items)
            {
                results.TryGetValue(item.Key, out var result);
                result = result ?? new ChunkResult { Result = "skipped", Message = "не выполнено" };
                if (result.Result == "ok")
                    done++;
                else if (result.Result != "exists")
                {
                    failed++;
                    anyRejected |= result.Result == "rejected";
                }
                report.Rows.Add(new object[] { item.ObjectId, item.Name, result.Result, result.Message });
            }

            var status = failed == 0 ? WriteStatus.Synchronized : done == 0 ? (anyRejected ? WriteStatus.Rejected : WriteStatus.Unconfirmed) : WriteStatus.Partial;
            string message = null;
            if (failed > 0)
                message = failed + " из " + items.Count + " не приняты сервером. Принятые изменения остаются, остальное посмотри в отчёте";
            return new WriteOutcome { Status = status, Done = done, Failed = failed, Report = report, SettleMs = timer.ElapsedMilliseconds, Message = message };
        }

        private static IEnumerable<List<T>> Chunks<T>(IList<T> items, int size)
        {
            for (var offset = 0; offset < items.Count; offset += size)
                yield return items.Skip(offset).Take(size).ToList();
        }

        // ---- массовое изменение ----

        private sealed class BulkEditItem
        {
            public Guid Id;
            public string Name;
            public IDataObject Object;
            public readonly List<KeyValuePair<IAttribute, object>> Sets = new List<KeyValuePair<IAttribute, object>>();
            public string StateAttribute;
            public Guid? StateId;
            public Guid? MoveTo;
            public bool Delete;
            public bool Restore;
            public Guid RestoreParent;
            public bool? Secret;
            public bool? Lock;
            public bool? Freeze;
            public readonly List<int> AddSubscribers = new List<int>();
            public readonly List<int> RemoveSubscribers = new List<int>();
            public readonly List<string> Diff = new List<string>();
        }

        private sealed class BulkEditPlan
        {
            public readonly List<BulkEditItem> Items = new List<BulkEditItem>();
        }

        public async Task<WritePlan> PlanBulkEditAsync(BulkEditRequest request, CancellationToken cancellation)
        {
            RequireModifier();
            var loaded = await LoadManyAsync(request.Ids).ConfigureAwait(false);
            var lookups = await GetLookupsAsync().ConfigureAwait(false);
            IDataObject newParent = null;
            if (request.MoveTo != null)
                newParent = await LoadOneAsync(request.MoveTo.Value).ConfigureAwait(false);

            return await OnUi(() =>
            {
                var plan = new BulkEditPlan();
                var problems = new List<string>();
                var unchanged = 0;
                Guid? stateId = string.IsNullOrWhiteSpace(request.State) ? (Guid?)null : FindUserState(request.State);
                var subscribe = (request.Subscribe ?? new string[0]).Select(ResolvePersonId).Distinct().ToArray();
                var unsubscribe = (request.Unsubscribe ?? new string[0]).Select(ResolvePersonId).Distinct().ToArray();

                foreach (var id in request.Ids)
                {
                    if (!loaded.TryGetValue(id, out var o) || o.State != DataState.Loaded)
                    {
                        problems.Add(id + ": не загрузился (нет объекта, доступа или ответа сервера)");
                        continue;
                    }

                    var item = new BulkEditItem { Id = id, Name = o.DisplayName, Object = o };
                    var label = Quote(o.DisplayName);
                    var failed = false;

                    var values = new Dictionary<string, string>(request.Values ?? new Dictionary<string, string>(), StringComparer.Ordinal);
                    if (request.PerObject != null && request.PerObject.TryGetValue(id, out var own))
                        foreach (var pair in own)
                            values[pair.Key] = pair.Value;

                    foreach (var pair in values)
                    {
                        var attribute = o.Type?.Attributes.FirstOrDefault(a => a.Name == pair.Key)
                                        ?? o.Type?.Attributes.FirstOrDefault(a => string.Equals(a.Title, pair.Key, StringComparison.OrdinalIgnoreCase));
                        if (attribute == null)
                        {
                            problems.Add(label + ": у типа " + o.Type?.Name + " нет атрибута " + pair.Key);
                            failed = true;
                            break;
                        }
                        if (attribute.IsService)
                        {
                            problems.Add(label + ": атрибут " + attribute.Name + " служебный");
                            failed = true;
                            break;
                        }
                        object parsed;
                        try
                        {
                            parsed = Parse(attribute.Type, pair.Value, attribute.Name);
                        }
                        catch (PilotToolException ex)
                        {
                            problems.Add(label + ": " + ex.Message);
                            failed = true;
                            break;
                        }
                        o.Attributes.TryGetValue(attribute.Name, out var old);
                        if (SameValue(old, parsed))
                            continue;
                        item.Sets.Add(new KeyValuePair<IAttribute, object>(attribute, parsed));
                        item.Diff.Add(attribute.Title + ": " + ShowValue(old) + " → " + ShowValue(parsed));
                    }
                    if (failed)
                        continue;

                    if (stateId != null)
                    {
                        var stateAttribute = o.Type?.Attributes.FirstOrDefault(a => a.Type == AttributeType.UserState);
                        if (stateAttribute == null)
                        {
                            problems.Add(label + ": у типа " + o.Type?.Name + " нет состояний");
                            continue;
                        }
                        o.Attributes.TryGetValue(stateAttribute.Name, out var current);
                        if (!(current is Guid currentId && currentId == stateId.Value))
                        {
                            item.StateAttribute = stateAttribute.Name;
                            item.StateId = stateId;
                            item.Diff.Add("Состояние: " + (current is Guid g && lookups.States.TryGetValue(g, out var was) ? was : "не задано") + " → " + request.State.Trim());
                        }
                    }

                    // При возврате из корзины moveTo значит «вернуть в эту папку», отдельного перемещения не нужно.
                    if (newParent != null && !request.Restore && o.ParentId != newParent.Id)
                    {
                        item.MoveTo = newParent.Id;
                        item.Diff.Add("в папку " + Quote(newParent.DisplayName));
                    }
                    if (request.Delete && !InBin(o) && !Gone(o))
                    {
                        item.Delete = true;
                        item.Diff.Add("в корзину");
                    }
                    if (request.Restore)
                    {
                        if (!InBin(o))
                        {
                            problems.Add(label + ": не в корзине");
                            continue;
                        }
                        // У объекта в корзине ParentId пуст: прежняя папка записана в атрибуте Delete_source (так же возвращает клиент).
                        var restoreParent = newParent?.Id ?? DeleteSourceParent(o);
                        if (restoreParent == null)
                        {
                            problems.Add(label + ": прежняя папка неизвестна (нет атрибута Delete_source), передай moveTo с папкой, куда вернуть");
                            continue;
                        }
                        item.Restore = true;
                        item.RestoreParent = restoreParent.Value;
                        item.Diff.Add(newParent != null ? "из корзины в папку " + Quote(newParent.DisplayName) : "из корзины в прежнюю папку");
                    }
                    if (request.Secret != null && o.IsSecret != request.Secret.Value)
                    {
                        item.Secret = request.Secret;
                        item.Diff.Add(request.Secret.Value ? "сделать секретным" : "открыть права родителя");
                    }

                    var objectState = o.ObjectStateInfo?.State ?? ObjectState.Alive;
                    var isLocked = objectState == ObjectState.LockRequested || objectState == ObjectState.LockAccepted;
                    if (request.Lock == true && objectState == ObjectState.Alive)
                    {
                        item.Lock = true;
                        item.Diff.Add("заблокировать для правки");
                    }
                    else if (request.Lock == true && !isLocked)
                    {
                        problems.Add(label + ": блокировать можно только живой объект, сейчас " + objectState);
                        continue;
                    }
                    else if (request.Lock == false && isLocked)
                    {
                        item.Lock = false;
                        item.Diff.Add("снять блокировку");
                    }
                    if (request.Freeze == true && objectState == ObjectState.Alive)
                    {
                        item.Freeze = true;
                        item.Diff.Add("заморозить");
                    }
                    else if (request.Freeze == true && objectState != ObjectState.Frozen)
                    {
                        problems.Add(label + ": замораживать можно только живой объект, сейчас " + objectState);
                        continue;
                    }
                    else if (request.Freeze == false && objectState == ObjectState.Frozen)
                    {
                        item.Freeze = false;
                        item.Diff.Add("разморозить");
                    }
                    foreach (var person in subscribe.Where(p => !o.Subscribers.Contains(p)))
                    {
                        item.AddSubscribers.Add(person);
                        item.Diff.Add("подписать " + PersonName(person));
                    }
                    foreach (var person in unsubscribe.Where(p => o.Subscribers.Contains(p)))
                    {
                        item.RemoveSubscribers.Add(person);
                        item.Diff.Add("отписать " + PersonName(person));
                    }

                    if (item.Diff.Count == 0)
                    {
                        unchanged++;
                        continue;
                    }
                    plan.Items.Add(item);
                }

                if (!request.SkipInvalid)
                    RaiseProblems(problems, request.Ids.Length);
                if (plan.Items.Count == 0)
                    throw new PilotToolException(unchanged > 0 && problems.Count == 0
                        ? "Менять нечего: у всех " + unchanged + " объектов значения уже такие."
                        : "Менять нечего: все объекты пропущены. " + string.Join("; ", problems.Take(ProblemsShown)));

                var lines = new List<string>();
                var types = plan.Items.GroupBy(i => i.Object.Type?.Title ?? i.Object.Type?.Name).Select(g => g.Key + " ×" + g.Count());
                lines.Add("Объектов: " + plan.Items.Count + " (" + string.Join(", ", types.Take(4)) + ")" + (unchanged > 0 ? "; ещё " + unchanged + " уже в нужном виде" : ""));
                foreach (var item in plan.Items.Take(ExamplesShown))
                    lines.Add(Quote(Short(item.Name, 40)) + ": " + string.Join("; ", item.Diff));
                if (plan.Items.Count > ExamplesShown)
                    lines.Add("…и ещё " + (plan.Items.Count - ExamplesShown) + " по тому же правилу");
                if (problems.Count > 0)
                    lines.Add("Пропущено из-за ошибок: " + problems.Count + ". Первые: " + string.Join("; ", problems.Take(3)));

                return new WritePlan { Title = Loc.F("Change objects: {0}", plan.Items.Count), Lines = lines.ToArray(), State = plan };
            }).ConfigureAwait(false);
        }

        private async Task<WriteOutcome> ApplyBulkEditAsync(BulkEditPlan plan)
        {
            var timer = Stopwatch.StartNew();
            var results = new Dictionary<Guid, ChunkResult>();
            var stopped = false;
            foreach (var chunk in Chunks(plan.Items, WriteChunk))
            {
                if (stopped)
                {
                    foreach (var item in chunk)
                        results[item.Id] = new ChunkResult { Result = "skipped", Message = "не выполнено: остановлено после отклонения сервером" };
                    continue;
                }

                await OnUi(() =>
                {
                    Modify(m =>
                    {
                        foreach (var item in chunk)
                            EditItem(m, item);
                    });
                    return 0;
                }).ConfigureAwait(false);

                var byId = chunk.ToDictionary(i => i.Id);
                var settled = await WaitSettledAsync(chunk.Select(i => i.Id).ToArray(), o => byId.TryGetValue(o.Id, out var item) && Matches(o, item), goneIsOk: true).ConfigureAwait(false);
                foreach (var pair in settled)
                    results[pair.Key] = pair.Value;
                stopped = settled.Values.Any(r => r.Result == "rejected");
            }
            return BulkOutcome(ReportItems(plan.Items, i => i.Id, i => i.Name), results, timer);
        }

        private static void EditItem(IObjectModifier modifier, BulkEditItem item)
        {
            if (item.Restore)
                modifier.Restore(item.Id, item.RestoreParent);
            if (item.Sets.Count > 0 || item.StateId != null || item.Secret != null || item.Lock != null || item.AddSubscribers.Count > 0 || item.RemoveSubscribers.Count > 0)
            {
                var builder = modifier.EditById(item.Id);
                if (item.Lock == true)
                    builder.Lock();
                else if (item.Lock == false)
                    builder.Unlock();
                foreach (var person in item.AddSubscribers)
                    builder.AddSubscriber(person);
                foreach (var person in item.RemoveSubscribers)
                    builder.RemoveSubscriber(person);
                foreach (var pair in item.Sets)
                    SetValue(builder, pair.Key.Name, pair.Value);
                if (item.StateId != null)
                    builder.SetAttribute(item.StateAttribute, item.StateId.Value);
                if (item.Secret == true)
                    builder.MakeSecret();
                else if (item.Secret == false)
                    builder.MakePublic();
            }
            if (item.Freeze != null)
                modifier.ChangeState(item.Object, item.Freeze.Value ? ObjectState.Frozen : ObjectState.Alive);
            if (item.MoveTo != null)
                modifier.MoveById(item.Id, item.MoveTo.Value);
            if (item.Delete)
                modifier.DeleteById(item.Id);
        }

        /// <summary>Объект после ответа сервера выглядит так, как задумано (значения, состояние, папка, корзина, секретность).</summary>
        private static bool Matches(IDataObject o, BulkEditItem item)
        {
            foreach (var pair in item.Sets)
            {
                o.Attributes.TryGetValue(pair.Key.Name, out var now);
                if (!SameValue(now, pair.Value))
                    return false;
            }
            if (item.StateId != null && !(o.Attributes.TryGetValue(item.StateAttribute, out var state) && state is Guid id && id == item.StateId.Value))
                return false;
            if (item.MoveTo != null && o.ParentId != item.MoveTo.Value)
                return false;
            if (item.Delete && !InBin(o) && !Gone(o))
                return false;
            if (item.Restore && InBin(o))
                return false;
            if (item.Secret != null && o.IsSecret != item.Secret.Value)
                return false;
            var current = o.ObjectStateInfo?.State ?? ObjectState.Alive;
            if (item.Lock == true && current != ObjectState.LockRequested && current != ObjectState.LockAccepted)
                return false;
            if (item.Lock == false && (current == ObjectState.LockRequested || current == ObjectState.LockAccepted))
                return false;
            if (item.Freeze == true && current != ObjectState.Frozen)
                return false;
            if (item.Freeze == false && current == ObjectState.Frozen)
                return false;
            if (item.AddSubscribers.Any(p => !o.Subscribers.Contains(p)) || item.RemoveSubscribers.Any(p => o.Subscribers.Contains(p)))
                return false;
            return true;
        }

        // ---- массовое создание ----

        private sealed class CreateItem
        {
            public Guid NewId;
            public Guid ParentId;
            public string Label;
            public readonly List<KeyValuePair<IAttribute, object>> Attributes = new List<KeyValuePair<IAttribute, object>>();
        }

        private sealed class BulkCreatePlan
        {
            public string TypeName;
            public readonly List<CreateItem> Items = new List<CreateItem>();
        }

        public async Task<WritePlan> PlanBulkCreateAsync(BulkCreateRequest request, CancellationToken cancellation)
        {
            RequireModifier();
            var parentIds = request.Rows.Where(r => r.ParentId != null).Select(r => r.ParentId.Value).Distinct().ToList();
            var parents = await LoadManyAsync(parentIds).ConfigureAwait(false);

            return await OnUi(() =>
            {
                var type = FindType(request.TypeName);
                var plan = new BulkCreatePlan { TypeName = type.Name };
                var problems = new List<string>();
                var warnings = new List<string>();

                var row = 0;
                foreach (var source in request.Rows)
                {
                    row++;
                    var label = "строка " + row;
                    if (source.ParentId == null || !parents.TryGetValue(source.ParentId.Value, out var parent) || parent.State != DataState.Loaded)
                    {
                        problems.Add(label + ": родитель не найден или недоступен");
                        continue;
                    }
                    if (parent.Type != null && parent.Type.Children.Count > 0 && !parent.Type.Children.Contains(type.Id)
                        && !warnings.Contains(Quote(parent.Type.Title)))
                        warnings.Add(Quote(parent.Type.Title));

                    var item = new CreateItem { NewId = Guid.NewGuid(), ParentId = parent.Id };
                    var failed = false;
                    foreach (var pair in source.Attributes)
                    {
                        var attribute = type.Attributes.FirstOrDefault(a => a.Name == pair.Key)
                                        ?? type.Attributes.FirstOrDefault(a => string.Equals(a.Title, pair.Key, StringComparison.OrdinalIgnoreCase));
                        if (attribute == null)
                        {
                            problems.Add(label + ": у типа " + type.Name + " нет атрибута " + pair.Key);
                            failed = true;
                            break;
                        }
                        if (attribute.IsService)
                        {
                            problems.Add(label + ": атрибут " + attribute.Name + " служебный");
                            failed = true;
                            break;
                        }
                        try
                        {
                            item.Attributes.Add(new KeyValuePair<IAttribute, object>(attribute, Parse(attribute.Type, pair.Value, attribute.Name)));
                        }
                        catch (PilotToolException ex)
                        {
                            problems.Add(label + ": " + ex.Message);
                            failed = true;
                            break;
                        }
                    }
                    if (failed)
                        continue;

                    var missing = type.Attributes.Where(a => a.IsObligatory && !a.IsService && item.Attributes.All(x => x.Key.Name != a.Name))
                        .Select(a => a.Name).ToList();
                    if (missing.Count > 0)
                    {
                        problems.Add(label + ": не заданы обязательные атрибуты " + string.Join(", ", missing));
                        continue;
                    }
                    item.Label = Short(string.Join(", ", item.Attributes.Take(2).Select(a => Show(a.Value))), 50);
                    plan.Items.Add(item);
                }

                if (!request.SkipInvalid)
                    RaiseProblems(problems, request.Rows.Count);
                if (plan.Items.Count == 0)
                    throw new PilotToolException("Создавать нечего: все строки пропущены. " + string.Join("; ", problems.Take(ProblemsShown)));

                var lines = new List<string> { "Тип: " + type.Title + " (" + type.Name + ")", "Новых объектов: " + plan.Items.Count };
                foreach (var item in plan.Items.Take(ExamplesShown))
                    lines.Add(Quote(item.Label) + " в «" + Short(parents[item.ParentId].DisplayName, 30) + "»: " + string.Join("; ", item.Attributes.Take(4).Select(a => a.Key.Title + " = " + ShowValue(a.Value))));
                if (plan.Items.Count > ExamplesShown)
                    lines.Add("…и ещё " + (plan.Items.Count - ExamplesShown));
                var parentNames = plan.Items.Select(i => i.ParentId).Distinct().Count();
                if (parentNames > 1)
                    lines.Add("Папок-родителей: " + parentNames);
                if (warnings.Count > 0)
                    lines.Add("Внимание: тип не указан среди допустимых внутри " + string.Join(", ", warnings.Take(3)) + ", сервер может отказать");
                if (problems.Count > 0)
                    lines.Add("Пропущено из-за ошибок: " + problems.Count + ". Первые: " + string.Join("; ", problems.Take(3)));

                return new WritePlan { Title = Loc.F("Create objects: {0}", plan.Items.Count), Lines = lines.ToArray(), State = plan };
            }).ConfigureAwait(false);
        }

        private async Task<WriteOutcome> ApplyBulkCreateAsync(BulkCreatePlan plan)
        {
            var timer = Stopwatch.StartNew();
            var results = new Dictionary<Guid, ChunkResult>();
            var stopped = false;
            foreach (var chunk in Chunks(plan.Items, WriteChunk))
            {
                if (stopped)
                {
                    foreach (var item in chunk)
                        results[item.NewId] = new ChunkResult { Result = "skipped", Message = "не выполнено: остановлено после отклонения сервером" };
                    continue;
                }

                await OnUi(() =>
                {
                    var type = FindType(plan.TypeName);
                    Modify(m =>
                    {
                        foreach (var item in chunk)
                        {
                            var builder = m.CreateById(item.NewId, item.ParentId, type);
                            foreach (var pair in item.Attributes)
                                SetValue(builder, pair.Key.Name, pair.Value);
                        }
                    });
                    return 0;
                }).ConfigureAwait(false);

                var settled = await WaitSettledAsync(chunk.Select(i => i.NewId).ToArray(), o => true).ConfigureAwait(false);
                foreach (var pair in settled)
                    results[pair.Key] = pair.Value;
                stopped = settled.Values.Any(r => r.Result == "rejected");
            }
            return BulkOutcome(ReportItems(plan.Items, i => i.NewId, i => i.Label), results, timer);
        }

        // ---- права ----

        private sealed class AccessItem
        {
            public Guid Id;
            public string Name;
        }

        private sealed class ResolvedGrant
        {
            public int UnitId;
            public string Title;
            public AccessLevel Level;
            public AccessType Type;
            public AccessInheritance Inheritance;
            public DateTime Until;
        }

        private sealed class AccessPlan
        {
            public readonly List<AccessItem> Items = new List<AccessItem>();
            public readonly List<ResolvedGrant> Grants = new List<ResolvedGrant>();
            public readonly HashSet<int> RemoveUnits = new HashSet<int>();
            public bool RemoveAll;
        }

        public async Task<WritePlan> PlanEditAccessAsync(AccessRequest request, CancellationToken cancellation)
        {
            RequireModifier();
            var loaded = await LoadManyAsync(request.Ids).ConfigureAwait(false);

            return await OnUi(() =>
            {
                var plan = new AccessPlan { RemoveAll = request.RemoveAll };
                var isAdmin = _repository.GetCurrentPerson().IsAdmin;

                foreach (var grant in request.Add)
                {
                    var unitId = FindOrgUnitId(grant.Who);
                    if (!Enum.TryParse<AccessLevel>(grant.Level, true, out var level) || !Enum.IsDefined(typeof(AccessLevel), level) || level == AccessLevel.None)
                        throw new PilotToolException("Уровень доступа «" + grant.Level + "» неизвестен. Есть: " +
                                                     string.Join(", ", Enum.GetNames(typeof(AccessLevel)).Where(n => n != "None")) + ".");
                    var type = AccessType.Allow;
                    if (!string.IsNullOrWhiteSpace(grant.Type) && !Enum.TryParse(grant.Type, true, out type))
                        throw new PilotToolException("type: Allow или Deny.");
                    var inheritance = AccessInheritance.InheritUntilSecret;
                    if (!string.IsNullOrWhiteSpace(grant.Inheritance) && !Enum.TryParse(grant.Inheritance, true, out inheritance))
                        throw new PilotToolException("inheritance: None, InheritUntilSecret или InheritWholeSubtree.");
                    if (!isAdmin && (type == AccessType.Deny || inheritance == AccessInheritance.InheritWholeSubtree))
                        throw new PilotToolException("Запрет (Deny) и наследование на всё поддерево (InheritWholeSubtree) доступны только администратору Pilot.");
                    plan.Grants.Add(new ResolvedGrant
                    {
                        UnitId = unitId,
                        Title = _repository.GetOrganisationUnit(unitId)?.Title ?? "#" + unitId,
                        Level = level,
                        Type = type,
                        Inheritance = inheritance,
                        Until = grant.Until != null ? Utc(grant.Until.Value) : DateTime.MaxValue,
                    });
                }
                foreach (var who in request.Remove)
                    plan.RemoveUnits.Add(FindOrgUnitId(who));

                var problems = new List<string>();
                foreach (var id in request.Ids)
                {
                    if (!loaded.TryGetValue(id, out var o) || o.State != DataState.Loaded)
                    {
                        problems.Add(id + ": не загрузился");
                        continue;
                    }
                    plan.Items.Add(new AccessItem { Id = id, Name = o.DisplayName });
                }
                RaiseProblems(problems, request.Ids.Length);

                var lines = new List<string> { "Объектов: " + plan.Items.Count };
                foreach (var item in plan.Items.Take(3))
                    lines.Add(Quote(Short(item.Name, 50)));
                if (plan.Items.Count > 3)
                    lines.Add("…и ещё " + (plan.Items.Count - 3));
                if (plan.RemoveAll)
                    lines.Add("Убрать все собственные записи прав (наследованные остаются)");
                foreach (var unit in plan.RemoveUnits)
                    lines.Add("Убрать права: " + (_repository.GetOrganisationUnit(unit)?.Title ?? "#" + unit));
                foreach (var grant in plan.Grants)
                    lines.Add("Выдать: " + grant.Title + " — " + grant.Level + (grant.Type == AccessType.Deny ? " (запрет)" : "") + ", " + grant.Inheritance
                              + (grant.Until == DateTime.MaxValue ? "" : ", до " + grant.Until.ToString("yyyy-MM-dd")));
                return new WritePlan { Title = Loc.F("Change access rights: {0} objects", plan.Items.Count), Lines = lines.ToArray(), State = plan };
            }).ConfigureAwait(false);
        }

        private async Task<WriteOutcome> ApplyEditAccessAsync(AccessPlan plan)
        {
            var timer = Stopwatch.StartNew();
            var results = new Dictionary<Guid, ChunkResult>();
            var stopped = false;
            foreach (var chunk in Chunks(plan.Items, WriteChunk))
            {
                if (stopped)
                {
                    foreach (var item in chunk)
                        results[item.Id] = new ChunkResult { Result = "skipped", Message = "не выполнено: остановлено после отклонения сервером" };
                    continue;
                }

                await OnUi(() =>
                {
                    Modify(m =>
                    {
                        foreach (var item in chunk)
                        {
                            var builder = m.EditById(item.Id);
                            var id = item.Id;
                            if (plan.RemoveAll)
                                builder.RemoveAccessRecords(r => r.InheritanceSource == Guid.Empty || r.InheritanceSource == id);
                            else if (plan.RemoveUnits.Count > 0)
                                builder.RemoveAccessRecords(r => plan.RemoveUnits.Contains(r.OrgUnitId) && (r.InheritanceSource == Guid.Empty || r.InheritanceSource == id));
                            foreach (var grant in plan.Grants)
                                builder.AddAccessRecords2(grant.UnitId, grant.Level, grant.Until, grant.Inheritance, grant.Type);
                        }
                    });
                    return 0;
                }).ConfigureAwait(false);

                var settled = await WaitSettledAsync(chunk.Select(i => i.Id).ToArray(), o => AccessMatches(o, plan), goneIsOk: true).ConfigureAwait(false);
                foreach (var pair in settled)
                    results[pair.Key] = pair.Value;
                stopped = settled.Values.Any(r => r.Result == "rejected");
            }
            return BulkOutcome(ReportItems(plan.Items, i => i.Id, i => i.Name), results, timer);
        }

        /// <summary>Права объекта после ответа сервера такие, как задумано: выданные записи есть, убранные собственные записи исчезли.</summary>
        private static bool AccessMatches(IDataObject o, AccessPlan plan)
        {
            bool Own(IAccessRecord r) => r.InheritanceSource == Guid.Empty || r.InheritanceSource == o.Id;
            foreach (var grant in plan.Grants)
                if (!o.Access2.Any(r => r.OrgUnitId == grant.UnitId && r.Access.AccessLevel == grant.Level && r.Access.Type == grant.Type))
                    return false;
            if (plan.RemoveAll && plan.Grants.Count == 0 && o.Access2.Any(Own))
                return false;
            foreach (var unit in plan.RemoveUnits)
                if (plan.Grants.All(g => g.UnitId != unit) && o.Access2.Any(r => r.OrgUnitId == unit && Own(r)))
                    return false;
            return true;
        }
    }
}
