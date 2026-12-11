using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Ascon.Pilot.SDK;
using Ascon.Pilot.SDK.Data;
using PilotIntelligentChat.Core.Pilot;

// Старая модель заданий (ITaskModifier, ITaskObject, TaskFields…) помечена в SDK 26.20 как устаревшая без замены в публичном SDK,
// поэтому предупреждения об устаревании здесь отключены сознательно; сервис подключается с AllowDefault, при его отсутствии будет понятная ошибка.
#pragma warning disable CS0612, CS0618

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>
    /// Связи, подписи, итоговые права, задания, процессы, чаты и настройки. Все вызовы SDK идут через UI-поток клиента;
    /// запись планируется заранее (проверка и карточка), исполняется кусками и ждёт ответа сервера, как остальные пачечные записи.
    /// </summary>
    internal sealed partial class PilotGateway
    {
        private static readonly DateTime Epoch = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private const int MaxChatsLoaded = 100;
        private const int MessagesPerChatInSearch = 200;
        private const int SearchedChats = 30;
        private const int MaxChatMessages = 500;

        // ---- люди и должности ----

        private string PersonLabel(int id)
        {
            try
            {
                var person = _repository.GetPerson(id);
                return string.IsNullOrEmpty(person?.DisplayName) ? "#" + id.ToString(CultureInfo.InvariantCulture) : person.DisplayName;
            }
            catch (Exception)
            {
                return "#" + id.ToString(CultureInfo.InvariantCulture);
            }
        }

        private string PersonName(int id) => PersonLabel(id);

        private string[] SubscriberNames(IEnumerable<int> ids)
        {
            var all = ids.ToList();
            var names = all.Take(20).Select(PersonLabel).ToList();
            if (all.Count > 20)
                names.Add("…и ещё " + (all.Count - 20));
            return names.ToArray();
        }

        private IPerson TryPerson(int id)
        {
            try
            {
                var person = _repository.GetPerson(id);
                return person != null && !string.IsNullOrEmpty(person.Login) ? person : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private IOrganisationUnit TryUnit(int id)
        {
            try
            {
                return _repository.GetOrganisationUnit(id);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Пользователь: «me», id или логин и имя. Нужен для подписчиков, исполнителей и участников чатов.</summary>
        private int ResolvePersonId(string who)
        {
            var needle = (who ?? "").Trim();
            if (needle.Equals("me", StringComparison.OrdinalIgnoreCase) || needle.Equals("я", StringComparison.OrdinalIgnoreCase))
                return _repository.GetCurrentPerson().Id;
            if (int.TryParse(needle, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
            {
                var found = TryPerson(id);
                if (found != null)
                    return found.Id;
            }
            return FindPerson(needle).Id;
        }

        /// <summary>Должность: «me» (основная должность пользователя), id должности, название должности, пользователь (его основная должность).</summary>
        private int ResolvePositionId(string who)
        {
            var needle = (who ?? "").Trim();
            if (needle.Equals("me", StringComparison.OrdinalIgnoreCase) || needle.Equals("я", StringComparison.OrdinalIgnoreCase))
                return MainPosition(_repository.GetCurrentPerson());

            var positions = _repository.GetOrganisationUnits().Where(u => u.IsPosition && !u.IsDeleted).ToList();
            if (int.TryParse(needle, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
            {
                var unit = TryUnit(id);
                if (unit != null && unit.IsPosition)
                    return unit.Id;
                var person = TryPerson(id);
                if (person != null)
                    return MainPosition(person);
            }

            var exact = positions.Where(u => string.Equals(u.Title, needle, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count == 1)
                return exact[0].Id;
            if (exact.Count > 1)
                throw new PilotToolException("Должностей «" + who + "» несколько: " + string.Join("; ", exact.Take(6).Select(u => u.Title + " (" + u.Id + ")")) + ". Укажи id.");

            try
            {
                return MainPosition(FindPerson(needle));
            }
            catch (PilotToolException) when (positions.Any(u => (u.Title ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                var like = positions.Where(u => (u.Title ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (like.Count == 1)
                    return like[0].Id;
                throw new PilotToolException("Под «" + who + "» подходят должности: " + string.Join("; ", like.Take(6).Select(u => u.Title + " (" + u.Id + ")")) + ". Укажи id.");
            }
        }

        private static int MainPosition(IPerson person)
        {
            var position = person.MainPosition ?? person.Positions.FirstOrDefault();
            if (position == null)
                throw new PilotToolException("У сотрудника «" + person.DisplayName + "» нет должности: укажи должность (find_org_units).");
            return position.Position;
        }

        private string PositionLabel(int positionId) => TryUnit(positionId)?.Title ?? "#" + positionId.ToString(CultureInfo.InvariantCulture);

        // ---- итоговые права ----

        public async Task<PilotTable> GetEffectiveAccessAsync(Guid id, string who, CancellationToken cancellation)
        {
            await LoadOneAsync(id).ConfigureAwait(false);
            var targets = await OnUi(() =>
            {
                var needle = (who ?? "").Trim();
                var list = new List<KeyValuePair<int, string>>();
                var person = needle.Equals("me", StringComparison.OrdinalIgnoreCase) ? _repository.GetCurrentPerson() : null;
                if (person == null && int.TryParse(needle, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                {
                    var unit = TryUnit(number);
                    if (unit != null && unit.IsPosition)
                        list.Add(new KeyValuePair<int, string>(unit.Id, unit.Title));
                    else
                        person = TryPerson(number);
                }
                if (list.Count == 0 && person == null)
                {
                    var byTitle = _repository.GetOrganisationUnits().Where(u => u.IsPosition && !u.IsDeleted
                                                                              && string.Equals(u.Title, needle, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (byTitle.Count > 0)
                        list.AddRange(byTitle.Select(u => new KeyValuePair<int, string>(u.Id, u.Title)));
                    else
                        person = FindPerson(needle);
                }
                if (person != null)
                    list.AddRange(person.Positions.Select(p => new KeyValuePair<int, string>(p.Position, PositionLabel(p.Position) + " (" + person.DisplayName + ")")));
                if (list.Count == 0)
                    throw new PilotToolException("У «" + who + "» нет должностей: проверять нечего. Укажи должность или пользователя (find_org_units, find_people).");
                return list;
            }).ConfigureAwait(false);

            var table = new PilotTable { Columns = new[] { "position", "positionId", "level" } };
            foreach (var target in targets)
            {
                var level = await UiCallAsync(() => _repository.GetPositionAccessAsync(id, target.Key), "права " + target.Value).ConfigureAwait(false);
                table.Rows.Add(new object[] { target.Value, (long)target.Key, level.ToString() });
            }
            table.Total = table.Rows.Count;
            table.Note = "Итоговый уровень с учётом наследования и секретности; у пользователя с несколькими должностями права по каждой отдельно";
            return table;
        }

        /// <summary>Вызов SDK, возвращающий Task: стартует на UI-потоке, ждёт без блокировки, с таймаутом.</summary>
        private async Task<T> UiCallAsync<T>(Func<Task<T>> call, string what)
        {
            var task = await OnUi(call).ConfigureAwait(false);
            var limit = TimeSpan.FromSeconds(30);
            var done = await Task.WhenAny(task, Task.Delay(limit)).ConfigureAwait(false);
            if (done != task)
                throw new PilotToolException("Pilot не ответил за " + (int)limit.TotalSeconds + " с: " + what);
            return await task.ConfigureAwait(false);
        }

        private async Task UiCallAsync(Func<Task> call, string what)
        {
            var task = await OnUi(call).ConfigureAwait(false);
            var limit = TimeSpan.FromSeconds(30);
            var done = await Task.WhenAny(task, Task.Delay(limit)).ConfigureAwait(false);
            if (done != task)
                throw new PilotToolException("Pilot не ответил за " + (int)limit.TotalSeconds + " с: " + what);
            await task.ConfigureAwait(false);
        }

        // ---- связи ----

        private sealed class LinkItem
        {
            public Guid Key = Guid.NewGuid();
            public Guid From;
            public Guid To;
            public string Label;
            public ObjectRelationType Type;
            public string Name;
            public bool Remove;

            /// <summary>Удаление: id связей на исходном объекте, которые снимаем.</summary>
            public readonly List<IRelation> Relations = new List<IRelation>();

            /// <summary>Удаление: объект-источник, как его видел план (для RemoveLink).</summary>
            public IDataObject FromObject;
        }

        private sealed class LinksPlan
        {
            public readonly List<LinkItem> Items = new List<LinkItem>();
        }

        private static ObjectRelationType ParseLinkType(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return ObjectRelationType.Custom;
            var allowed = new[] { ObjectRelationType.Custom, ObjectRelationType.SourceFiles, ObjectRelationType.TaskAttachments, ObjectRelationType.TaskInitiatorAttachments, ObjectRelationType.MessageAttachments };
            var match = allowed.Cast<ObjectRelationType?>().FirstOrDefault(t => string.Equals(t.ToString(), text.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match == null)
                throw new PilotToolException("Тип связи «" + text + "» неизвестен. Можно: " + string.Join(", ", allowed) + ".");
            return match.Value;
        }

        public async Task<WritePlan> PlanEditLinksAsync(LinksRequest request, CancellationToken cancellation)
        {
            RequireModifier();
            var type = ParseLinkType(request.Type);
            var ids = request.Pairs.SelectMany(p => new[] { p.From, p.To }).Distinct().ToList();
            var loaded = await LoadManyAsync(ids).ConfigureAwait(false);

            return await OnUi(() =>
            {
                var plan = new LinksPlan();
                var problems = new List<string>();
                var unchanged = 0;
                foreach (var pair in request.Pairs)
                {
                    if (!loaded.TryGetValue(pair.From, out var from) || from.State != DataState.Loaded)
                    {
                        problems.Add(pair.From + ": не загрузился");
                        continue;
                    }
                    if (!loaded.TryGetValue(pair.To, out var to) || to.State != DataState.Loaded)
                    {
                        problems.Add(pair.To + ": не загрузился");
                        continue;
                    }

                    var label = Short(from.DisplayName, 28) + " ↔ " + Short(to.DisplayName, 28);
                    var existing = from.Relations.Where(r => r.TargetId == pair.To).ToList();
                    if (request.Remove)
                    {
                        var selected = existing.Where(r => (string.IsNullOrWhiteSpace(request.Type) || r.Type == type)
                                                           && (string.IsNullOrEmpty(request.Name) || string.Equals(r.Name ?? "", request.Name, StringComparison.Ordinal))).ToList();
                        if (selected.Count == 0)
                        {
                            unchanged++;
                            continue;
                        }
                        var item = new LinkItem { From = pair.From, To = pair.To, Label = label, Remove = true, Type = type, Name = request.Name, FromObject = from };
                        item.Relations.AddRange(selected);
                        plan.Items.Add(item);
                    }
                    else
                    {
                        if (existing.Any(r => r.Type == type && string.Equals(r.Name ?? "", request.Name ?? "", StringComparison.Ordinal)))
                        {
                            unchanged++;
                            continue;
                        }
                        plan.Items.Add(new LinkItem { From = pair.From, To = pair.To, Label = label, Type = type, Name = request.Name });
                    }
                }

                RaiseProblems(problems, request.Pairs.Count);
                if (plan.Items.Count == 0)
                    throw new PilotToolException(request.Remove ? "Удалять нечего: таких связей нет." : "Связывать нечего: все " + unchanged + " пар уже связаны.");

                var lines = new List<string>
                {
                    (request.Remove ? "Удалить связи: " : "Создать связи (двусторонние, тип " + type + (string.IsNullOrEmpty(request.Name) ? "" : ", имя «" + request.Name + "»") + "): ") + plan.Items.Count
                        + (unchanged > 0 ? "; ещё " + unchanged + " пар без изменений" : ""),
                };
                foreach (var item in plan.Items.Take(ExamplesShown))
                    lines.Add(item.Label);
                if (plan.Items.Count > ExamplesShown)
                    lines.Add("…и ещё " + (plan.Items.Count - ExamplesShown));
                return new WritePlan { Title = (request.Remove ? "Удалить связи: " : "Связать объекты: ") + plan.Items.Count, Lines = lines.ToArray(), State = plan };
            }).ConfigureAwait(false);
        }

        private async Task<WriteOutcome> ApplyEditLinksAsync(LinksPlan plan)
        {
            var timer = Stopwatch.StartNew();
            var results = new Dictionary<Guid, ChunkResult>();
            var stopped = false;
            foreach (var chunk in Chunks(plan.Items, WriteChunk))
            {
                if (stopped)
                {
                    foreach (var item in chunk)
                        results[item.Key] = new ChunkResult { Result = "skipped", Message = "не выполнено: остановлено после отклонения сервером" };
                    continue;
                }

                var objects = await OnUi(() =>
                {
                    Modify(m =>
                    {
                        foreach (var item in chunk)
                        {
                            if (item.Remove)
                            {
                                foreach (var relation in item.Relations)
                                    m.RemoveLink(item.FromObject, relation);
                            }
                            else
                            {
                                // Двусторонняя связь с общим id: объект From получает связь на To, объект To получает связь на From.
                                var id = Guid.NewGuid();
                                m.CreateLink(
                                    new Relation { Id = id, TargetId = item.From, Type = item.Type, Name = item.Name ?? "" },
                                    new Relation { Id = id, TargetId = item.To, Type = item.Type, Name = item.Name ?? "" });
                            }
                        }
                    });
                    return 0;
                }).ConfigureAwait(false);

                var touched = chunk.SelectMany(i => new[] { i.From, i.To }).Distinct().ToArray();
                var settled = await WaitSettledAsync(touched, o => LinksDone(o, chunk), goneIsOk: true).ConfigureAwait(false);
                foreach (var item in chunk)
                {
                    var a = settled.TryGetValue(item.From, out var first) ? first : new ChunkResult { Result = "unconfirmed", Message = "нет ответа сервера" };
                    var b = settled.TryGetValue(item.To, out var second) ? second : new ChunkResult { Result = "unconfirmed", Message = "нет ответа сервера" };
                    results[item.Key] = a.Result != "ok" ? a : b;
                }
                stopped = results.Values.Any(r => r.Result == "rejected");
            }
            return BulkOutcome(ReportItems(plan.Items, i => i.Key, i => i.Label), results, timer);
        }

        private static bool LinksDone(IDataObject o, List<LinkItem> chunk)
        {
            foreach (var item in chunk)
            {
                if (item.From != o.Id && item.To != o.Id)
                    continue;
                var other = item.From == o.Id ? item.To : item.From;
                if (item.Remove)
                {
                    if (o.Relations.Any(r => r.TargetId == other && item.Relations.Any(x => x.Id == r.Id)))
                        return false;
                }
                else if (!o.Relations.Any(r => r.TargetId == other && r.Type == item.Type && string.Equals(r.Name ?? "", item.Name ?? "", StringComparison.Ordinal)))
                {
                    return false;
                }
            }
            return true;
        }

        // ---- запросы подписи ----

        private sealed class SignatureItem
        {
            public Guid Id;
            public string Name;
            public string FileName;
            public Guid FileId;
        }

        private sealed class SignaturePlan
        {
            public readonly List<SignatureItem> Items = new List<SignatureItem>();
            public int PositionId;
            public string Role;
        }

        public async Task<WritePlan> PlanRequestSignaturesAsync(SignatureRequestRequest request, CancellationToken cancellation)
        {
            RequireModifier();
            var loaded = await LoadManyAsync(request.Ids).ConfigureAwait(false);
            return await OnUi(() =>
            {
                var plan = new SignaturePlan { PositionId = ResolvePositionId(request.Who), Role = request.Role.Trim() };
                var problems = new List<string>();
                foreach (var id in request.Ids)
                {
                    if (!loaded.TryGetValue(id, out var o) || o.State != DataState.Loaded)
                    {
                        problems.Add(id + ": не загрузился (нет объекта, доступа или ответа сервера)");
                        continue;
                    }
                    var files = o.ActualFileSnapshot?.Files;
                    if (files == null || files.Count == 0)
                    {
                        problems.Add(Quote(o.DisplayName) + ": нет файлов");
                        continue;
                    }
                    var file = string.IsNullOrWhiteSpace(request.File)
                        ? files[0]
                        : files.FirstOrDefault(f => string.Equals(f.Name, request.File.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (file == null)
                    {
                        problems.Add(Quote(o.DisplayName) + ": нет файла «" + request.File + "» (есть: " + string.Join(", ", files.Take(5).Select(f => f.Name)) + ")");
                        continue;
                    }
                    if (file.Signatures.Any(s => s.PositionId == plan.PositionId && string.Equals(s.Role, plan.Role, StringComparison.OrdinalIgnoreCase)))
                    {
                        problems.Add(Quote(o.DisplayName) + ": запрос этой должности и роли уже есть");
                        continue;
                    }
                    plan.Items.Add(new SignatureItem { Id = id, Name = o.DisplayName, FileName = file.Name, FileId = file.Id });
                }
                RaiseProblems(problems, request.Ids.Length);

                var lines = new List<string> { "Запросить подпись у должности «" + PositionLabel(plan.PositionId) + "», роль «" + plan.Role + "»: документов " + plan.Items.Count };
                foreach (var item in plan.Items.Take(ExamplesShown))
                    lines.Add(Quote(Short(item.Name, 40)) + ": файл " + item.FileName);
                if (plan.Items.Count > ExamplesShown)
                    lines.Add("…и ещё " + (plan.Items.Count - ExamplesShown));
                return new WritePlan { Title = "Запросить подписи: " + plan.Items.Count, Lines = lines.ToArray(), State = plan };
            }).ConfigureAwait(false);
        }

        private async Task<WriteOutcome> ApplyRequestSignaturesAsync(SignaturePlan plan)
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
                            var fileId = item.FileId;
                            m.EditById(item.Id).SetSignatures(f => f.Id == fileId)
                                .Add(Guid.NewGuid())
                                .WithPositionId(plan.PositionId)
                                .WithRole(plan.Role)
                                .WithObjectId(item.Id);
                        }
                    });
                    return 0;
                }).ConfigureAwait(false);

                var byId = chunk.ToDictionary(i => i.Id);
                var settled = await WaitSettledAsync(chunk.Select(i => i.Id).ToArray(), o =>
                    byId.TryGetValue(o.Id, out var item) && (o.ActualFileSnapshot?.Files ?? new System.Collections.ObjectModel.ReadOnlyCollection<IFile>(new List<IFile>()))
                        .Any(f => string.Equals(f.Name, item.FileName, StringComparison.OrdinalIgnoreCase)
                                  && f.Signatures.Any(s => s.PositionId == plan.PositionId && string.Equals(s.Role, plan.Role, StringComparison.OrdinalIgnoreCase)))).ConfigureAwait(false);
                foreach (var pair in settled)
                    results[pair.Key] = pair.Value;
                stopped = settled.Values.Any(r => r.Result == "rejected");
            }
            return BulkOutcome(ReportItems(plan.Items, i => i.Id, i => i.Name), results, timer);
        }

        // ---- задания ----

        private async Task<Dictionary<Guid, ITaskObject>> LoadTasksAsync(Guid[] ids)
        {
            var found = new Dictionary<Guid, ITaskObject>();
            if (ids.Length == 0)
                return found;
            var pending = new HashSet<Guid>(ids);
            await ObservableWait.RunAsync<ITaskObject>(_ui, () => _repository.SubscribeTasks(ids), t =>
            {
                if (t == null || (t.DataState != DataState.Loaded && t.DataState != DataState.NonExistent))
                    return false;
                if (pending.Remove(t.Id))
                    found[t.Id] = t;
                return pending.Count == 0;
            }, LoadTimeout).ConfigureAwait(false);
            return found;
        }

        public async Task<PilotTable> FindTasksAsync(TaskQuery query, CancellationToken cancellation)
        {
            if (_search == null)
                throw new PilotToolException("Поиск недоступен в этом клиенте");

            var filtered = query.Executor != null || query.Initiator != null || query.State != null || query.DeadlineFrom != null || query.DeadlineTo != null || query.Attached != null;
            var raw = filtered ? Math.Max(query.Max, 500) : query.Max;
            var builder = await OnUi(() =>
            {
                var qb = _search.GetTaskQueryBuilder().MaxResults(raw);
                if (!string.IsNullOrWhiteSpace(query.Text))
                    qb = qb.Must(TaskFields.AllText.Be(query.Text));
                if (!string.IsNullOrWhiteSpace(query.Tag))
                    qb = qb.Must(TaskFields.Tag.Be(query.Tag));
                if (query.CreatedFrom != null || query.CreatedTo != null)
                    qb = qb.Must(TaskFields.CreatedDate.BeInRange(query.CreatedFrom != null ? Utc(query.CreatedFrom.Value) : new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                        query.CreatedTo != null ? Utc(query.CreatedTo.Value) : DateTime.UtcNow.AddDays(2)));
                return qb;
            }).ConfigureAwait(false);

            ISearchResult remote = null, local = null;
            await ObservableWait.RunAsync<ISearchResult>(_ui, () => _search.Search2(builder), r =>
            {
                if (r == null)
                    return false;
                if (r.Kind == SearchResultKind.Remote)
                {
                    remote = r;
                    return true;
                }
                local = r;
                return false;
            }, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            var chosen = remote ?? local;
            if (chosen == null)
                throw new PilotToolException("Pilot не ответил на поиск заданий");

            var ids = chosen.Result.Take(raw).ToArray();
            var tasks = await LoadTasksAsync(ids).ConfigureAwait(false);

            return await OnUi(() =>
            {
                Func<IPerson, bool> executor = null, initiator = null;
                if (query.Executor != null)
                    executor = PersonFilter(query.Executor);
                if (query.Initiator != null)
                    initiator = PersonFilter(query.Initiator);
                State? state = null;
                if (query.State != null)
                {
                    if (!Enum.TryParse(query.State.Trim(), true, out State parsed) || parsed == State.None)
                        throw new PilotToolException("state: Assigned, InProgress, OnValidation, Completed или Revoked.");
                    state = parsed;
                }

                var table = new PilotTable
                {
                    Columns = new[] { "id", "title", "state", "kind", "initiator", "executor", "created", "deadline", "completed", "attachments", "chatId", "tags" },
                };
                foreach (var id in ids)
                {
                    if (!tasks.TryGetValue(id, out var t) || t.DataState != DataState.Loaded)
                        continue;
                    if (executor != null && (t.Executor == null || !executor(t.Executor)))
                        continue;
                    if (initiator != null && (t.Initiator == null || !initiator(t.Initiator)))
                        continue;
                    if (state != null && t.State != state.Value)
                        continue;
                    if (query.DeadlineFrom != null && t.DeadlineDate < query.DeadlineFrom.Value)
                        continue;
                    if (query.DeadlineTo != null && t.DeadlineDate >= query.DeadlineTo.Value)
                        continue;
                    if (query.Attached != null && !t.InitiatorAttachments.Contains(query.Attached.Value) && !t.ExecutorAttachments.Contains(query.Attached.Value))
                        continue;
                    table.Rows.Add(new object[]
                    {
                        t.Id.ToString(), t.DisplayTitle ?? t.Title, t.State.ToString(), t.Kind.ToString(), t.Initiator?.DisplayName, t.Executor?.DisplayName,
                        t.Created.ToString("s"), t.DeadlineDate == default(DateTime) ? null : t.DeadlineDate.ToString("s"),
                        t.DateOfCompletion?.ToString("s"), (long)(t.InitiatorAttachments.Count + t.ExecutorAttachments.Count),
                        t.ChatId == Guid.Empty ? null : t.ChatId.ToString(), t.Tags == null || t.Tags.Count == 0 ? null : string.Join(", ", t.Tags),
                    });
                    if (table.Rows.Count >= query.Max)
                        break;
                }
                table.Total = filtered ? table.Rows.Count : chosen.Total;
                if (chosen.Kind == SearchResultKind.Local)
                    table.Note = "Ответил только локальный кэш клиента: список может быть неполным";
                else if (filtered && ids.Length >= raw)
                    table.Note = "Фильтры применены к первым " + raw + " заданиям, найденным сервером: сузь условия (слова, даты создания)";
                return table;
            }).ConfigureAwait(false);
        }

        /// <summary>Человек по «me», id, логину или имени; название должности тоже подходит (занимающий её).</summary>
        private Func<IPerson, bool> PersonFilter(string who)
        {
            var needle = who.Trim();
            try
            {
                var id = ResolvePersonId(needle);
                return p => p.Id == id;
            }
            catch (PilotToolException)
            {
                var positions = _repository.GetOrganisationUnits().Where(u => u.IsPosition && !u.IsDeleted
                                                                              && (u.Title ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0).Select(u => u.Id).ToList();
                if (positions.Count == 0)
                    throw;
                return p => p.Positions.Any(x => positions.Contains(x.Position));
            }
        }

        private static TaskKind ParseTaskKind(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return TaskKind.Task;
            if (!Enum.TryParse(text.Trim(), true, out TaskKind kind))
                throw new PilotToolException("kind: Task, Agreement или Acquaintance.");
            return kind;
        }

        private void RequireTasks()
        {
            if (_extra.Tasks == null)
                throw new PilotToolException("Создание заданий недоступно в этом клиенте (нет ITaskModifier)");
        }

        private sealed class TaskPlan
        {
            public string Title;
            public string Description;
            public int[] Executors;
            public DateTime Deadline;
            public Guid[] Attachments;
            public TaskKind Kind;
            public int[] Auditors;
            public string[] Tags;
        }

        public async Task<WritePlan> PlanCreateTasksAsync(NewTaskRequest request, CancellationToken cancellation)
        {
            RequireTasks();
            var attachments = request.Attachments ?? new Guid[0];
            var loaded = await LoadManyAsync(attachments).ConfigureAwait(false);
            return await OnUi(() =>
            {
                var executors = request.Executors.Select(ResolvePositionId).Distinct().ToArray();
                var missing = attachments.Where(a => !loaded.TryGetValue(a, out var o) || o.State != DataState.Loaded).ToList();
                if (missing.Count > 0)
                    throw new PilotToolException("Вложения не найдены или недоступны: " + string.Join(", ", missing.Take(5)));
                var deadline = request.Deadline ?? DateTime.Today.AddDays(7);
                if (deadline.TimeOfDay == TimeSpan.Zero)
                    deadline = deadline.Date.AddHours(23).AddMinutes(59);
                var plan = new TaskPlan
                {
                    Title = request.Title.Trim(),
                    Description = request.Description ?? "",
                    Executors = executors,
                    Deadline = deadline,
                    Attachments = attachments,
                    Kind = ParseTaskKind(request.Kind),
                    Auditors = (request.Auditors ?? new string[0]).Select(ResolvePositionId).Distinct().ToArray(),
                    Tags = request.Tags ?? new string[0],
                };
                var lines = new List<string>
                {
                    "Задание «" + Short(plan.Title, 60) + "» (" + plan.Kind + "), по одному каждому: " + string.Join(", ", executors.Select(PositionLabel)),
                    "Срок: " + plan.Deadline.ToString("g", CultureInfo.GetCultureInfo("ru-RU")) + (request.Deadline == null ? " (не задан: неделя от сегодня)" : ""),
                };
                if (attachments.Length > 0)
                    lines.Add("Вложения: " + string.Join("; ", attachments.Take(4).Select(a => Quote(Short(loaded[a].DisplayName, 30)))) + (attachments.Length > 4 ? " и ещё " + (attachments.Length - 4) : ""));
                if (plan.Auditors.Length > 0)
                    lines.Add("Контролируют: " + string.Join(", ", plan.Auditors.Select(PositionLabel)));
                return new WritePlan { Title = "Создать задание: " + executors.Length, Lines = lines.ToArray(), State = plan };
            }).ConfigureAwait(false);
        }

        private async Task<WriteOutcome> ApplyCreateTasksAsync(TaskPlan plan)
        {
            var timer = Stopwatch.StartNew();
            var created = await OnUi(() =>
            {
                var builders = _extra.Tasks.NewTask(plan.Title, plan.Description, plan.Executors, plan.Deadline, plan.Attachments).ToList();
                foreach (var b in builders)
                {
                    if (plan.Kind != TaskKind.Task)
                        b.SetKind(plan.Kind);
                    if (plan.Auditors.Length > 0)
                        b.SetAuditors(plan.Auditors);
                    if (plan.Tags.Length > 0)
                        b.SetTags(plan.Tags);
                }
                _extra.Tasks.Apply();
                return builders.Select(b => new KeyValuePair<Guid, string>(b.TaskObject.Id, plan.Title + " → " + (b.TaskObject.Executor?.DisplayName ?? "исполнитель"))).ToList();
            }).ConfigureAwait(false);
            return await SettleTasksAsync(created, timer).ConfigureAwait(false);
        }

        private async Task<WriteOutcome> SettleTasksAsync(List<KeyValuePair<Guid, string>> created, Stopwatch timer)
        {
            var results = new Dictionary<Guid, ChunkResult>();
            var pending = new HashSet<Guid>(created.Select(c => c.Key));
            var timeout = TimeSpan.FromSeconds(30 + created.Count);
            await ObservableWait.RunAsync<ITaskObject>(_ui, () => _repository.SubscribeTasks(created.Select(c => c.Key).ToArray()), t =>
            {
                if (t == null || !pending.Contains(t.Id) || t.DataState != DataState.Loaded || t.SynchronizationState == SynchronizationState.AwaitingForSynchronization)
                    return false;
                results[t.Id] = t.SynchronizationState == SynchronizationState.SynchronizationAborted
                    ? new ChunkResult { Result = "rejected", Message = "сервер отклонил задание (в клиенте нажми «Удалить изменения»)" }
                    : new ChunkResult { Result = "ok" };
                pending.Remove(t.Id);
                return pending.Count == 0;
            }, timeout).ConfigureAwait(false);
            foreach (var id in pending)
                results[id] = new ChunkResult { Result = "unconfirmed", Message = "сервер не подтвердил за " + (int)timeout.TotalSeconds + " с; задание в очереди отправки клиента" };
            return BulkOutcome(ReportItems(created, c => c.Key, c => c.Value), results, timer);
        }

        private sealed class WorkflowPlan
        {
            public string Title;
            public string Description;
            public Guid[] Attachments;
            public List<KeyValuePair<TaskKind, int[]>> Stages = new List<KeyValuePair<TaskKind, int[]>>();
        }

        public async Task<WritePlan> PlanCreateWorkflowAsync(NewWorkflowRequest request, CancellationToken cancellation)
        {
            RequireTasks();
            var attachments = request.Attachments ?? new Guid[0];
            var loaded = await LoadManyAsync(attachments).ConfigureAwait(false);
            return await OnUi(() =>
            {
                var missing = attachments.Where(a => !loaded.TryGetValue(a, out var o) || o.State != DataState.Loaded).ToList();
                if (missing.Count > 0)
                    throw new PilotToolException("Вложения не найдены или недоступны: " + string.Join(", ", missing.Take(5)));
                var plan = new WorkflowPlan { Title = request.Title.Trim(), Description = request.Description ?? "", Attachments = attachments };
                foreach (var stage in request.Stages)
                    plan.Stages.Add(new KeyValuePair<TaskKind, int[]>(ParseTaskKind(stage.Kind), stage.Executors.Select(ResolvePositionId).Distinct().ToArray()));
                var lines = new List<string> { "Процесс «" + Short(plan.Title, 60) + "», стадий: " + plan.Stages.Count };
                for (var i = 0; i < plan.Stages.Count && i < 6; i++)
                    lines.Add((i + 1) + ". " + plan.Stages[i].Key + ": " + string.Join(", ", plan.Stages[i].Value.Select(PositionLabel)));
                if (attachments.Length > 0)
                    lines.Add("Вложения: " + string.Join("; ", attachments.Take(4).Select(a => Quote(Short(loaded[a].DisplayName, 30)))));
                return new WritePlan { Title = "Создать процесс", Lines = lines.ToArray(), State = plan };
            }).ConfigureAwait(false);
        }

        private async Task<WriteOutcome> ApplyCreateWorkflowAsync(WorkflowPlan plan)
        {
            var timer = Stopwatch.StartNew();
            var created = await OnUi(() =>
            {
                var tasks = _extra.Tasks;
                var workflow = tasks.NewWorkflow().SetTitle(plan.Title).SetDescription(plan.Description);
                if (plan.Attachments.Length > 0)
                    workflow.SetInitiatorAttachments(plan.Attachments);
                var ids = new List<KeyValuePair<Guid, string>>();
                for (var i = 0; i < plan.Stages.Count; i++)
                {
                    var stage = tasks.NewStage(workflow.WorkflowObject).SetStageOrder(i + 1);
                    foreach (var position in plan.Stages[i].Value)
                    {
                        var task = plan.Stages[i].Key == TaskKind.Agreement
                            ? tasks.NewAgreementTask(workflow.WorkflowObject, stage.StageObject, position)
                            : tasks.NewTask(workflow.WorkflowObject, stage.StageObject, position);
                        if (plan.Stages[i].Key == TaskKind.Acquaintance)
                            task.SetKind(TaskKind.Acquaintance);
                        ids.Add(new KeyValuePair<Guid, string>(task.TaskObject.Id, plan.Title + ", стадия " + (i + 1) + " → " + PositionLabel(position)));
                    }
                }
                tasks.Apply();
                return ids;
            }).ConfigureAwait(false);
            return await SettleTasksAsync(created, timer).ConfigureAwait(false);
        }

        // ---- чаты ----

        private void RequireChats()
        {
            if (_extra.Messages == null)
                throw new PilotToolException("Чаты недоступны в этом клиенте (нет IMessagesRepository)");
        }

        private static string ChatKindName(ChatKind kind)
        {
            switch (kind)
            {
                case ChatKind.Personal: return "personal";
                case ChatKind.ObjectRelated: return "object";
                default: return "group";
            }
        }

        private async Task<IReadOnlyList<IChatInfo>> LoadChatInfosAsync(int count, bool skipObjectRelated)
        {
            RequireChats();
            var list = await UiCallAsync(() => _extra.Messages.LoadChatsAsync(DateTime.UtcNow.AddDays(1), count, skipObjectRelated), "список чатов").ConfigureAwait(false);
            return list;
        }

        private async Task<Dictionary<Guid, IReadOnlyList<IChatMember>>> LoadMembersAsync(IEnumerable<Guid> chatIds)
        {
            var result = new Dictionary<Guid, IReadOnlyList<IChatMember>>();
            foreach (var chatId in chatIds)
            {
                try
                {
                    result[chatId] = await UiCallAsync(() => _extra.Messages.LoadChatMembersAsync(chatId, Epoch), "участники чата").ConfigureAwait(false);
                }
                catch (PilotToolException)
                {
                    result[chatId] = new List<IChatMember>();
                }
            }
            return result;
        }

        private string MembersText(IEnumerable<IChatMember> members, int me)
        {
            var names = members.Where(m => !m.IsDeleted && !m.IsViewerOnly).Select(m => m.PersonId == me ? PersonLabel(m.PersonId) + " (вы)" : PersonLabel(m.PersonId)).ToList();
            return names.Count <= 6 ? string.Join(", ", names) : string.Join(", ", names.Take(6)) + " и ещё " + (names.Count - 6);
        }

        public async Task<PilotTable> GetChatsAsync(ChatQuery query, CancellationToken cancellation)
        {
            var infos = await LoadChatInfosAsync(MaxChatsLoaded, false).ConfigureAwait(false);
            var wanted = infos.Where(i => i.Chat != null).ToList();
            if (!string.IsNullOrEmpty(query.Kind))
                wanted = wanted.Where(i => ChatKindName(i.Chat.Type) == query.Kind).ToList();
            if (query.Object != null)
                wanted = wanted.Where(i => i.Chat.Id == query.Object.Value || (i.Relations ?? new List<IChatRelation>()).Any(r => r.ObjectId == query.Object.Value && !r.IsDeleted)).ToList();
            if (!string.IsNullOrWhiteSpace(query.Text))
                wanted = wanted.Where(i => (i.Chat.Name ?? "").IndexOf(query.Text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0
                                           || (i.Chat.Description ?? "").IndexOf(query.Text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0).ToList();

            var me = await OnUi(() => _repository.GetCurrentPerson().Id).ConfigureAwait(false);
            int? memberId = null;
            if (!string.IsNullOrWhiteSpace(query.Member))
                memberId = await OnUi(() => ResolvePersonId(query.Member)).ConfigureAwait(false);

            // Участников грузим для личных чатов (название у них хранит id собеседника), при фильтре по участнику и для итоговых 30 строк.
            var members = await LoadMembersAsync(wanted.Where(i => memberId != null || i.Chat.Type == ChatKind.Personal || wanted.IndexOf(i) < query.Max).Select(i => i.Chat.Id).Take(MaxChatsLoaded)).ConfigureAwait(false);
            if (memberId != null)
                wanted = wanted.Where(i => members.TryGetValue(i.Chat.Id, out var list) && list.Any(m => m.PersonId == memberId.Value && !m.IsDeleted)).ToList();

            var total = wanted.Count;
            return await OnUi(() =>
            {
                var table = new PilotTable { Columns = new[] { "id", "name", "kind", "members", "lastMessage", "lastAt", "unread", "objects", "created" }, Total = total };
                foreach (var info in wanted.Take(query.Max))
                {
                    var chat = info.Chat;
                    members.TryGetValue(chat.Id, out var list);
                    var name = chat.Name;
                    if (chat.Type == ChatKind.Personal && list != null)
                    {
                        var other = list.FirstOrDefault(m => m.PersonId != me && !m.IsDeleted);
                        name = other != null ? "Личный чат: " + PersonLabel(other.PersonId) : name;
                    }
                    var last = info.LastMessage;
                    var objects = (info.Relations ?? new List<IChatRelation>()).Where(r => !r.IsDeleted).Select(r => r.ObjectId.ToString()).Take(3).ToList();
                    table.Rows.Add(new object[]
                    {
                        chat.Id.ToString(), name, ChatKindName(chat.Type), list == null ? null : MembersText(list, me),
                        last == null ? null : Short(MessageText(last), 80), last == null ? null : (last.ServerDateUtc ?? last.ClientDateUtc).ToLocalTime().ToString("s"),
                        (long)info.UnreadMessagesNumber, objects.Count == 0 ? null : string.Join(", ", objects), chat.CreationDateUtc.ToLocalTime().ToString("s"),
                    });
                }
                if (infos.Count >= MaxChatsLoaded)
                    table.Note = "Клиент отдал последние " + MaxChatsLoaded + " чатов: более старые не показаны";
                return table;
            }).ConfigureAwait(false);
        }

        private static string MessageText(IChatMessage message)
        {
            try
            {
                switch (message.Type)
                {
                    case MessageType.TextMessage:
                    case MessageType.MessageAnswer:
                    case MessageType.EditTextMessage:
                        return message.GetData<ITextMessageData>()?.Text ?? "";
                    case MessageType.ChatCreation: return "(чат создан)";
                    case MessageType.ChatMembers: return "(изменены участники)";
                    case MessageType.ChatRelation: return "(привязан объект)";
                    case MessageType.ChatChanged: return "(чат изменён)";
                    default: return "(" + message.Type + ")";
                }
            }
            catch (Exception)
            {
                return "(" + message.Type + ")";
            }
        }

        private static bool IsTextual(IChatMessage m) =>
            m.Type == MessageType.TextMessage || m.Type == MessageType.MessageAnswer || m.Type == MessageType.EditTextMessage;

        public async Task<PilotTable> GetChatMessagesAsync(ChatMessagesQuery query, CancellationToken cancellation)
        {
            RequireChats();
            if (query.Members)
            {
                var members = await LoadMembersAsync(new[] { query.ChatId.Value }).ConfigureAwait(false);
                return await OnUi(() =>
                {
                    var table = new PilotTable { Columns = new[] { "personId", "name", "admin", "notifiable", "removed", "viewerOnly" } };
                    foreach (var m in members[query.ChatId.Value])
                        table.Rows.Add(new object[] { (long)m.PersonId, PersonLabel(m.PersonId), m.IsAdmin, m.IsNotifiable, m.IsDeleted, m.IsViewerOnly });
                    table.Total = table.Rows.Count;
                    return table;
                }).ConfigureAwait(false);
            }

            var from = query.From != null ? Utc(query.From.Value) : Epoch;
            var to = query.To != null ? Utc(query.To.Value) : DateTime.UtcNow.AddDays(1);
            var rows = new List<KeyValuePair<string, IChatMessage>>();
            string note = null;
            if (query.ChatId != null)
            {
                var chat = await UiCallAsync(() => _extra.Messages.LoadChatAsync(query.ChatId.Value), "чат").ConfigureAwait(false);
                var messages = await UiCallAsync(() => _extra.Messages.LoadMessagesAsync(query.ChatId.Value, from, to, MaxChatMessages), "сообщения чата").ConfigureAwait(false);
                rows.AddRange(messages.Select(m => new KeyValuePair<string, IChatMessage>(chat?.Name, m)));
            }
            else
            {
                var infos = (await LoadChatInfosAsync(SearchedChats, false).ConfigureAwait(false)).Where(i => i.Chat != null).ToList();
                foreach (var info in infos)
                {
                    var chatId = info.Chat.Id;
                    var messages = await UiCallAsync(() => _extra.Messages.LoadMessagesAsync(chatId, from, to, MessagesPerChatInSearch), "сообщения чата").ConfigureAwait(false);
                    rows.AddRange(messages.Select(m => new KeyValuePair<string, IChatMessage>(info.Chat.Name, m)));
                }
                note = "Поиск по последним " + infos.Count + " чатам, до " + MessagesPerChatInSearch + " сообщений в каждом: более старые не просмотрены";
            }

            return await OnUi(() =>
            {
                var needle = query.Text?.Trim();
                var found = rows.Where(p => IsTextual(p.Value))
                    .Select(p => new { p.Key, Message = p.Value, Text = MessageText(p.Value) })
                    .Where(x => needle == null || x.Text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderByDescending(x => x.Message.ServerDateUtc ?? x.Message.ClientDateUtc)
                    .ToList();
                var table = new PilotTable { Columns = new[] { "id", "chatId", "chat", "at", "author", "type", "text", "replyTo", "attachments" }, Total = found.Count, Note = note };
                foreach (var x in found.Take(query.Max))
                {
                    var m = x.Message;
                    var attachments = new List<string>();
                    try
                    {
                        if (IsTextual(m))
                            attachments = (m.GetData<ITextMessageData>()?.Attachments ?? new List<IChatRelation>()).Where(r => !r.IsDeleted).Select(r => r.ObjectId.ToString()).ToList();
                    }
                    catch (Exception)
                    {
                        attachments = new List<string>();
                    }
                    table.Rows.Add(new object[]
                    {
                        m.Id.ToString(), m.ChatId.ToString(), x.Key, (m.ServerDateUtc ?? m.ClientDateUtc).ToLocalTime().ToString("s"), PersonLabel(m.CreatorId), m.Type.ToString(),
                        Short(x.Text, 2000), m.RelatedMessageId?.ToString(), attachments.Count == 0 ? null : string.Join(", ", attachments),
                    });
                }
                return table;
            }).ConfigureAwait(false);
        }

        private sealed class ChatPlan
        {
            public Guid ChatId;
            public bool IsNew;
            public string Name;
            public string Description;
            public ChatKind Kind;
            public int[] Members = new int[0];
            public Guid[] Objects = new Guid[0];
            public string Text;
        }

        public async Task<WritePlan> PlanChatSendAsync(ChatSendRequest request, CancellationToken cancellation)
        {
            RequireChats();
            if (_extra.MessageBuilder == null)
                throw new PilotToolException("Отправка сообщений недоступна в этом клиенте (нет IMessageBuilder)");

            var plan = new ChatPlan { Text = request.Text };
            var lines = new List<string>();
            if (request.ChatId != null)
            {
                var chat = await UiCallAsync(() => _extra.Messages.LoadChatAsync(request.ChatId.Value), "чат").ConfigureAwait(false);
                if (chat == null || chat.Id == Guid.Empty)
                    throw new PilotToolException("Чат " + request.ChatId + " не найден или нет доступа. Список: chat_list.");
                plan.ChatId = chat.Id;
                lines.Add("Чат «" + Short(chat.Name, 50) + "» (" + ChatKindName(chat.Type) + ")");
                if (request.ReplyTo != null)
                {
                    var recent = await UiCallAsync(() => _extra.Messages.LoadMessagesAsync(chat.Id, Epoch, DateTime.UtcNow.AddDays(1), MessagesPerChatInSearch), "сообщения чата").ConfigureAwait(false);
                    var quoted = recent.FirstOrDefault(m => m.Id == request.ReplyTo.Value);
                    if (quoted == null)
                        throw new PilotToolException("Сообщение для цитаты не найдено среди последних " + MessagesPerChatInSearch + " сообщений чата.");
                    var author = await OnUi(() => PersonLabel(quoted.CreatorId)).ConfigureAwait(false);
                    plan.Text = "> " + author + ": " + Short(MessageText(quoted).Replace("\r", " ").Replace("\n", " "), 200) + "\n" + request.Text;
                }
            }
            else
            {
                plan.IsNew = true;
                plan.Kind = request.NewKind == "personal" ? ChatKind.Personal : request.NewKind == "object" ? ChatKind.ObjectRelated : ChatKind.Group;
                plan.Description = request.NewDescription;
                plan.Objects = request.Objects ?? new Guid[0];
                var people = await OnUi(() => request.Members.Select(ResolvePersonId).Distinct().ToArray()).ConfigureAwait(false);
                var me = await OnUi(() => _repository.GetCurrentPerson().Id).ConfigureAwait(false);
                plan.Members = people.Where(p => p != me).ToArray();
                if (plan.Kind == ChatKind.Personal)
                {
                    if (plan.Members.Length != 1)
                        throw new PilotToolException("Личный чат: укажи ровно одного собеседника в members.");
                    plan.Name = plan.Members[0].ToString(CultureInfo.InvariantCulture);
                    plan.ChatId = Guid.NewGuid();
                }
                else if (plan.Kind == ChatKind.ObjectRelated)
                {
                    if (plan.Objects.Length != 1)
                        throw new PilotToolException("Чат объекта: укажи ровно один объект в objects.");
                    plan.Name = request.NewName ?? "Чат объекта";
                    plan.ChatId = plan.Objects[0];
                }
                else
                {
                    plan.Name = request.NewName;
                    plan.ChatId = Guid.NewGuid();
                }
                if (plan.Objects.Length > 0)
                {
                    var found = await LoadManyAsync(plan.Objects).ConfigureAwait(false);
                    var missing = plan.Objects.Where(o => !found.TryGetValue(o, out var obj) || obj.State != DataState.Loaded).ToList();
                    if (missing.Count > 0)
                        throw new PilotToolException("Объекты не найдены или недоступны: " + string.Join(", ", missing.Take(5)));
                }
                lines.Add("Новый чат «" + Short(plan.Kind == ChatKind.Personal ? "личный" : plan.Name, 50) + "» (" + ChatKindName(plan.Kind) + ")");
                if (plan.Members.Length > 0)
                    lines.Add("Участники: " + string.Join(", ", await OnUi(() => plan.Members.Select(PersonLabel).ToArray()).ConfigureAwait(false)));
                if (plan.Objects.Length > 0)
                    lines.Add("Связан с объектами: " + plan.Objects.Length);
            }
            if (!string.IsNullOrWhiteSpace(plan.Text))
                lines.Add("Сообщение от вашего имени: «" + Short(plan.Text.Replace("\n", " "), 160) + "»");
            else if (!plan.IsNew)
                throw new PilotToolException("Не задан text.");
            return new WritePlan { Title = plan.IsNew ? "Создать чат" : "Отправить сообщение", Lines = lines.ToArray(), State = plan };
        }

        private async Task<WriteOutcome> ApplyChatSendAsync(ChatPlan plan)
        {
            var timer = Stopwatch.StartNew();
            var builder = _extra.MessageBuilder;
            if (plan.IsNew)
            {
                await UiCallAsync(() => _extra.Messages.SendMessageAsync(builder.CreateMessage(MessageType.ChatCreation, plan.ChatId).AddChatCreationData(plan.Name, plan.Description ?? "", plan.Kind).Message), "создание чата").ConfigureAwait(false);
                if (plan.Members.Length > 0)
                {
                    await UiCallAsync(() =>
                    {
                        var members = builder.CreateMessage(MessageType.ChatMembers, plan.ChatId);
                        foreach (var person in plan.Members)
                            members.AddChatMemberData(person, true, false);
                        return _extra.Messages.SendMessageAsync(members.Message);
                    }, "участники чата").ConfigureAwait(false);
                }
                foreach (var obj in plan.Objects)
                {
                    var objectId = obj;
                    if (plan.Kind == ChatKind.ObjectRelated && objectId == plan.ChatId)
                        continue;
                    await UiCallAsync(() => _extra.Messages.SendMessageAsync(builder.CreateMessage(MessageType.ChatRelation, plan.ChatId).AddChatRelation(ChatRelationType.Relation, objectId).Message), "привязка объекта").ConfigureAwait(false);
                }
            }
            if (!string.IsNullOrWhiteSpace(plan.Text))
                await UiCallAsync(() => _extra.Messages.SendMessageAsync(builder.CreateMessage(MessageType.TextMessage, plan.ChatId).AddText(plan.Text).Message), "сообщение").ConfigureAwait(false);

            return new WriteOutcome
            {
                Status = WriteStatus.Synchronized,
                ObjectId = plan.ChatId,
                SettleMs = timer.ElapsedMilliseconds,
                Message = plan.IsNew ? "Чат создан, id " + plan.ChatId : "Сообщение отправлено в чат " + plan.ChatId,
            };
        }

        // ---- настройки ----

        public Task<PilotTable> GetSettingsAsync(string key, CancellationToken cancellation) => OnUi(() =>
        {
            if (_extra.Settings == null)
                throw new PilotToolException("Настройки недоступны в этом клиенте (нет IPersonalSettings)");

            var keys = new List<string>();
            if (!string.IsNullOrWhiteSpace(key))
            {
                keys.Add(key.Trim());
            }
            else
            {
                foreach (var property in typeof(SystemSettingsKeys).GetProperties(BindingFlags.Public | BindingFlags.Static).Where(p => p.PropertyType == typeof(string)))
                {
                    var value = property.GetValue(null) as string;
                    if (!string.IsNullOrEmpty(value))
                        keys.Add(value);
                }
            }

            var limit = string.IsNullOrWhiteSpace(key) ? 300 : 4000;
            var table = new PilotTable { Columns = new[] { "key", "scope", "value" } };
            foreach (var k in keys.Distinct())
            {
                string personal = null;
                try
                {
                    personal = _extra.Settings.GetPersonalSettingValue(k);
                }
                catch (Exception ex)
                {
                    _log?.Invoke("settings-read-failed", new { key = k, error = ex.GetType().Name });
                }
                if (!string.IsNullOrEmpty(personal))
                    table.Rows.Add(new object[] { k, "personal", Short(personal, limit) });
                try
                {
                    var common = _extra.Settings.GetCommonSettingValue(k);
                    if (common != null)
                        foreach (var value in common.Where(v => !string.IsNullOrEmpty(v)))
                            table.Rows.Add(new object[] { k, "common", Short(value, limit) });
                }
                catch (Exception ex)
                {
                    _log?.Invoke("settings-read-failed", new { key = k, error = ex.GetType().Name });
                }
            }
            table.Total = table.Rows.Count;
            if (table.Rows.Count == 0)
                table.Note = string.IsNullOrWhiteSpace(key) ? "У известных ключей клиента значений нет" : "По ключу «" + key + "» значений нет";
            return table;
        });
    }
}
