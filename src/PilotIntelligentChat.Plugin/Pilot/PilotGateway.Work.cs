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
using NetIntelligentChat.Core.Localization;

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
                return new WritePlan { Title = request.Remove ? Loc.F("Remove links: {0}", plan.Items.Count) : Loc.F("Link objects: {0}", plan.Items.Count), Lines = lines.ToArray(), State = plan };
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

        // IFile.Signatures помечен в SDK устаревшим (рекомендуют SignatureRequests), но только он показывает запрошенные подписи по должности и роли: проверено на клиенте 26.20.
#pragma warning disable CS0618
        private static bool HasSignatureRequest(IFile file, int positionId, string role) =>
            file.Signatures.Any(s => s.PositionId == positionId && string.Equals(s.Role, role, StringComparison.OrdinalIgnoreCase));
#pragma warning restore CS0618

        private sealed class SignatureItem
        {
            public Guid Id;
            public string Name;
            public string FileName;
            public Guid FileId;

            /// <summary>Отзыв: запросы, которые убираем у файла (id подписей).</summary>
            public readonly List<Guid> SignatureIds = new List<Guid>();
            public readonly List<string> Labels = new List<string>();
        }

        private sealed class SignaturePlan
        {
            public readonly List<SignatureItem> Items = new List<SignatureItem>();
            public int PositionId;
            public string Role;
            public bool Cancel;
        }

        /// <summary>Подпись уже поставлена (в запросе есть значение подписи): такой запрос отзывать нельзя.</summary>
#pragma warning disable CS0618
        private static bool IsSigned(ISignature signature) => !string.IsNullOrEmpty(signature.Sign);
#pragma warning restore CS0618

        /// <summary>Запросы подписи и подписи на файлах актуальной версии: по строке на запрос.</summary>
        public async Task<PilotTable> GetSignaturesAsync(Guid[] ids, CancellationToken cancellation)
        {
            var loaded = await LoadManyAsync(ids).ConfigureAwait(false);
            RequireSomeLoaded(ids, loaded);
            return await OnUi(() =>
            {
                var table = new PilotTable { Columns = new[] { "objectId", "object", "fileId", "file", "signatureId", "position", "role", "requestedSigner", "signed" } };
                var missing = 0;
                var withoutFiles = 0;
                foreach (var id in ids)
                {
                    if (!loaded.TryGetValue(id, out var o) || o.State != DataState.Loaded)
                    {
                        missing++;
                        continue;
                    }
                    var files = o.ActualFileSnapshot?.Files;
                    if (files == null || files.Count == 0)
                    {
                        withoutFiles++;
                        continue;
                    }
                    foreach (var file in files)
#pragma warning disable CS0618
                        foreach (var signature in file.Signatures)
                            table.Rows.Add(new object[]
                            {
                                id.ToString(), o.DisplayName, file.Id.ToString(), file.Name, signature.Id.ToString(), PositionLabel(signature.PositionId),
                                signature.Role, signature.RequestedSigner, IsSigned(signature),
                            });
#pragma warning restore CS0618
                }
                table.Total = table.Rows.Count;
                var notes = new List<string>();
                if (missing > 0)
                    notes.Add("Не загрузились или недоступны: " + missing + " из " + ids.Length + " объектов");
                if (withoutFiles > 0)
                    notes.Add("Без файлов: " + withoutFiles);
                if (table.Rows.Count == 0 && missing == 0)
                    notes.Add("Запросов подписи на файлах актуальной версии нет");
                table.Note = notes.Count == 0 ? null : string.Join(". ", notes);
                return table;
            }).ConfigureAwait(false);
        }

        public async Task<WritePlan> PlanRequestSignaturesAsync(SignatureRequestRequest request, CancellationToken cancellation)
        {
            RequireModifier();
            var loaded = await LoadManyAsync(request.Ids).ConfigureAwait(false);
            if (request.Cancel)
                return await PlanCancelSignaturesAsync(request, loaded).ConfigureAwait(false);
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
                    if (HasSignatureRequest(file, plan.PositionId, plan.Role))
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
                return new WritePlan { Title = Loc.F("Request signatures: {0}", plan.Items.Count), Lines = lines.ToArray(), State = plan };
            }).ConfigureAwait(false);
        }

        /// <summary>Отзыв неподписанных запросов: отбор по должности, роли и файлу; поставленные подписи не трогаем.</summary>
        private Task<WritePlan> PlanCancelSignaturesAsync(SignatureRequestRequest request, Dictionary<Guid, IDataObject> loaded) => OnUi(() =>
        {
            var plan = new SignaturePlan { Cancel = true };
            int? position = string.IsNullOrWhiteSpace(request.Who) ? (int?)null : ResolvePositionId(request.Who);
            var role = string.IsNullOrWhiteSpace(request.Role) ? null : request.Role.Trim();
            var problems = new List<string>();
            var signed = 0;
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
                foreach (var file in files.Where(f => string.IsNullOrWhiteSpace(request.File) || string.Equals(f.Name, request.File.Trim(), StringComparison.OrdinalIgnoreCase)))
                {
                    var item = new SignatureItem { Id = id, Name = o.DisplayName, FileName = file.Name, FileId = file.Id };
#pragma warning disable CS0618
                    foreach (var signature in file.Signatures)
                    {
                        if (position != null && signature.PositionId != position.Value)
                            continue;
                        if (role != null && !string.Equals(signature.Role, role, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (IsSigned(signature))
                        {
                            signed++;
                            continue;
                        }
                        item.SignatureIds.Add(signature.Id);
                        item.Labels.Add(PositionLabel(signature.PositionId) + ", " + signature.Role);
                    }
#pragma warning restore CS0618
                    if (item.SignatureIds.Count > 0)
                        plan.Items.Add(item);
                }
            }
            RaiseProblems(problems, request.Ids.Length);
            if (plan.Items.Count == 0)
                throw new PilotToolException("Отзывать нечего: подходящих неподписанных запросов нет" + (signed > 0 ? " (уже подписано: " + signed + ", подписи не снимаются)" : "") + ". Что запрошено: get_signatures.");

            var total = plan.Items.Sum(i => i.SignatureIds.Count);
            var lines = new List<string> { "Отозвать неподписанные запросы подписи: " + total + " у документов: " + plan.Items.Select(i => i.Id).Distinct().Count() };
            if (signed > 0)
                lines.Add("Уже подписанные не трогаются: " + signed);
            foreach (var item in plan.Items.Take(ExamplesShown))
                lines.Add(Quote(Short(item.Name, 40)) + ": файл " + item.FileName + ", " + string.Join("; ", item.Labels.Take(3)) + (item.Labels.Count > 3 ? " и ещё " + (item.Labels.Count - 3) : ""));
            if (plan.Items.Count > ExamplesShown)
                lines.Add("…и ещё " + (plan.Items.Count - ExamplesShown));
            return new WritePlan { Title = Loc.F("Cancel signature requests: {0}", total), Lines = lines.ToArray(), State = plan };
        });

        private async Task<WriteOutcome> ApplyCancelSignaturesAsync(SignaturePlan plan)
        {
            var timer = Stopwatch.StartNew();
            var results = new Dictionary<Guid, ChunkResult>();
            var stopped = false;
            // Документ может встретиться дважды (по строке на файл): собираем запросы по объекту.
            var byObject = plan.Items.GroupBy(i => i.Id).Select(g => new { Id = g.Key, Name = g.First().Name, Items = g.ToList() }).ToList();
            foreach (var chunk in Chunks(byObject, WriteChunk))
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
                        foreach (var obj in chunk)
                        {
                            var builder = m.EditById(obj.Id);
                            foreach (var item in obj.Items)
                            {
                                var fileId = item.FileId;
                                var remove = new HashSet<Guid>(item.SignatureIds);
                                builder.SetSignatures(f => f.Id == fileId).Remove(s => remove.Contains(s.Id));
                            }
                        }
                    });
                    return 0;
                }).ConfigureAwait(false);

                var gone = chunk.ToDictionary(o => o.Id, o => new HashSet<Guid>(o.Items.SelectMany(i => i.SignatureIds)));
                var settled = await WaitSettledAsync(chunk.Select(o => o.Id).ToArray(), o =>
                {
                    var files = o.ActualFileSnapshot?.Files;
                    if (files == null)
                        return false;
#pragma warning disable CS0618
                    return !files.Any(f => f.Signatures.Any(s => gone[o.Id].Contains(s.Id)));
#pragma warning restore CS0618
                }).ConfigureAwait(false);
                foreach (var pair in settled)
                {
                    if (pair.Value.Result == "ok" && string.IsNullOrEmpty(pair.Value.Message))
                        pair.Value.Message = "отозвано запросов: " + gone[pair.Key].Count;
                    results[pair.Key] = pair.Value;
                }
                stopped = settled.Values.Any(r => r.Result == "rejected");
            }
            return BulkOutcome(ReportItems(byObject, o => o.Id, o => o.Name), results, timer);
        }

        private async Task<WriteOutcome> ApplyRequestSignaturesAsync(SignaturePlan plan)
        {
            if (plan.Cancel)
                return await ApplyCancelSignaturesAsync(plan).ConfigureAwait(false);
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
                                  && HasSignatureRequest(f, plan.PositionId, plan.Role))).ConfigureAwait(false);
                foreach (var pair in settled)
                    results[pair.Key] = pair.Value;
                stopped = settled.Values.Any(r => r.Result == "rejected");
            }
            return BulkOutcome(ReportItems(plan.Items, i => i.Id, i => i.Name), results, timer);
        }

        // ---- задания и процессы ----
        // Новая модель Pilot: задание это объект типа task_* без родителя (атрибуты initiator, executor, state, deadlineDate, вложения связью TaskAttachments),
        // процесс это workflow_*, в нём стадии stage_* (атрибут order), в стадиях задания task_*. Старый SDK-путь через ITaskModifier клиент 26.20 отвечает «Use next task instead».

        private static bool IsOfFamily(IType type, string prefix) =>
            type != null && !type.IsDeleted && !string.IsNullOrEmpty(type.Name) && type.Name.StartsWith(prefix, StringComparison.Ordinal);

        private IType PickType(string requested, string prefix, string what)
        {
            if (!string.IsNullOrWhiteSpace(requested))
            {
                var type = FindType(requested);
                if (!IsOfFamily(type, prefix))
                    throw new PilotToolException("Тип «" + type.Name + "» не годится для " + what + ": имя должно начинаться с «" + prefix + "». Типы: list_types filter=" + prefix);
                return type;
            }
            var all = _repository.GetTypes().Where(t => IsOfFamily(t, prefix)).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
            if (all.Count == 1)
                return all[0];
            if (all.Count == 0)
                throw new PilotToolException("В базе нет типов «" + prefix + "…» для " + what + ".");
            throw new PilotToolException("В базе несколько типов для " + what + ": " + string.Join(", ", all.Take(8).Select(t => t.Name + " «" + t.Title + "»")) + ". Укажи type.");
        }

        private static readonly string[] SystemTaskNames =
        {
            SystemTaskAttributes.INITIATOR_POSITION, SystemTaskAttributes.RESPONSIBLE_POSITION, SystemTaskAttributes.EXECUTOR_POSITION, SystemTaskAttributes.DATE_OF_ASSIGNMENT,
            SystemTaskAttributes.DEADLINE_DATE, SystemTaskAttributes.DATE_OF_COMPLETION, SystemTaskAttributes.DATE_OF_REVOCATION, SystemTaskAttributes.STATE,
            SystemTaskAttributes.STAGE_ORDER, SystemTaskAttributes.AUTO_COMPLETE_PARENT, SystemTaskAttributes.ATTACHMENTS,
        };

        /// <summary>Атрибуты типа из аргументов: проверка имён и значений; обязательные несистемные атрибуты должны быть заданы.</summary>
        private List<KeyValuePair<IAttribute, object>> ParseTypeAttributes(IType type, IDictionary<string, string> values, bool requireObligatory)
        {
            var result = new List<KeyValuePair<IAttribute, object>>();
            foreach (var pair in values ?? new Dictionary<string, string>())
            {
                var attr = type.Attributes.FirstOrDefault(a => a.Name == pair.Key)
                           ?? throw new PilotToolException("У типа " + type.Name + " нет атрибута " + pair.Key + ". Посмотри get_type.");
                if (attr.IsService || SystemTaskNames.Contains(attr.Name))
                    throw new PilotToolException("Атрибут " + pair.Key + " служебный: исполнитель, инициатор, срок и состояние задаются отдельными параметрами.");
                result.Add(new KeyValuePair<IAttribute, object>(attr, Parse(attr.Type, pair.Value, pair.Key)));
            }
            if (requireObligatory)
            {
                var missing = type.Attributes.Where(a => a.IsObligatory && !a.IsService && !SystemTaskNames.Contains(a.Name) && result.All(r => r.Key.Name != a.Name)).ToList();
                if (missing.Count > 0)
                    throw new PilotToolException("У типа " + type.Name + " не заданы обязательные атрибуты: " + string.Join(", ", missing.Take(6).Select(a => a.Name + " («" + a.Title + "»)")) + ". Передай их в attributes.");
            }
            return result;
        }

        private static string AttributeLines(List<KeyValuePair<IAttribute, object>> attributes) =>
            string.Join("; ", attributes.Take(4).Select(a => a.Key.Title + ": " + Short(Show(a.Value), 40))) + (attributes.Count > 4 ? " …" : "");

        private static void SetTaskStart(IObjectBuilder builder, int initiator)
        {
            builder.SetAttribute(SystemTaskAttributes.STATE, SystemStates.TASK_NONE_STATE_ID);
            builder.SetAttribute(SystemTaskAttributes.INITIATOR_POSITION, new[] { initiator });
        }

        private async Task<Dictionary<Guid, IDataObject>> RequireLoadedAsync(Guid[] ids, string what)
        {
            var loaded = await LoadManyAsync(ids).ConfigureAwait(false);
            var missing = ids.Where(a => !loaded.TryGetValue(a, out var o) || o.State != DataState.Loaded).ToList();
            if (missing.Count > 0)
                throw new PilotToolException(what + " не найдены или недоступны: " + string.Join(", ", missing.Take(5)));
            return loaded;
        }

        public async Task<PilotTable> FindTasksAsync(TaskQuery query, CancellationToken cancellation)
        {
            var ids = new List<Guid>();
            string note = null;
            long total;
            HashSet<Guid> recent = null;
            if (query.Attached != null)
            {
                var doc = await LoadOneAsync(query.Attached.Value).ConfigureAwait(false);
                ids = await OnUi(() => doc.Relations.Where(r => r.Type == ObjectRelationType.TaskAttachments).Select(r => r.TargetId).Distinct().ToList()).ConfigureAwait(false);
                total = ids.Count;
            }
            else
            {
                if (_search == null)
                    throw new PilotToolException("Поиск недоступен в этом клиенте");
                var raw = Math.Min(Math.Max(query.Max, 200), 500);
                var builder = await OnUi(() =>
                {
                    var typeIds = _repository.GetTypes().Where(t => IsOfFamily(t, SystemTypeNames.TASK_PREFIX)).Select(t => t.Id).ToArray();
                    if (typeIds.Length == 0)
                        throw new PilotToolException("В базе нет типов заданий (task_*)");
                    var qb = _search.GetObjectQueryBuilder()
                        .Must(ObjectFields.ObjectState.BeAnyOf(new[] { ObjectState.Alive }))
                        .Must(ObjectFields.TypeId.BeAnyOf(typeIds))
                        .MaxResults(raw);
                    if (!string.IsNullOrWhiteSpace(query.Text))
                        qb = qb.Must(ObjectFields.AllText.Be(query.Text));
                    if (query.CreatedFrom != null || query.CreatedTo != null)
                        qb = qb.Must(ObjectFields.CreatedDate.BeInRange(query.CreatedFrom != null ? Utc(query.CreatedFrom.Value) : new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                            query.CreatedTo != null ? Utc(query.CreatedTo.Value) : DateTime.UtcNow.AddDays(2)));
                    return qb;
                }).ConfigureAwait(false);

                var outcome = await RunSearchAsync(builder, SearchTimeout).ConfigureAwait(false);
                if (outcome.Empty)
                    throw new PilotToolException("Pilot не ответил на поиск заданий за " + (int)SearchTimeout.TotalSeconds + " с", "search-timeout");
                ids = outcome.Merge(raw, out total, out var fromCache);
                if (outcome.Remote == null)
                    note = "Ответил только локальный кэш клиента: список может быть неполным";
                else if (fromCache > 0)
                    note = "К ответу сервера добавлено из локального кэша клиента: " + fromCache + " (только что созданные задания, которые индекс сервера ещё не показывает)";
                if (outcome.Remote != null)
                    _recentTasks.Forget(outcome.Remote.Result);
                var pending = _recentTasks.Missing(ids);
                if (pending.Count > 0)
                {
                    ids.AddRange(pending);
                    recent = new HashSet<Guid>(pending);
                }
                note = (note == null ? "" : note + ". ") + "Служебные объекты: задания объекта находятся через attached, новое задание по id из ответа create_task";
            }

            var loaded = await LoadManyAsync(ids.ToArray()).ConfigureAwait(false);
            var lookups = await GetLookupsAsync().ConfigureAwait(false);
            return await OnUi(() =>
            {
                Func<IPerson, bool> executor = query.Executor != null ? PersonFilter(query.Executor) : null;
                Func<IPerson, bool> initiator = query.Initiator != null ? PersonFilter(query.Initiator) : null;
                Guid? state = string.IsNullOrWhiteSpace(query.State) ? (Guid?)null : FindUserState(query.State);

                bool Holds(IDataObject o, string attribute, Func<IPerson, bool> who)
                {
                    if (!o.Attributes.TryGetValue(attribute, out var value) || !(value is int[] positions))
                        return false;
                    return _repository.GetPeople().Any(p => who(p) && p.Positions.Any(x => positions.Contains(x.Position)));
                }

                string Positions(IDataObject o, string attribute) =>
                    o.Attributes.TryGetValue(attribute, out var value) && value is int[] positions ? string.Join(", ", positions.Select(PositionLabel)) : null;

                var table = new PilotTable { Columns = new[] { "id", "type", "name", "state", "initiator", "executor", "created", "deadline", "attachments", "parent" } };
                var recentRows = 0;
                foreach (var id in ids)
                {
                    if (!loaded.TryGetValue(id, out var o) || o.State != DataState.Loaded || !IsOfFamily(o.Type, SystemTypeNames.TASK_PREFIX))
                        continue;
                    // Созданные чатом задания подмешаны без запроса к серверу, поэтому условия запроса проверяем здесь сами.
                    if (recent != null && recent.Contains(id) && !MatchesRecent(o, query))
                        continue;
                    if (executor != null && !Holds(o, SystemTaskAttributes.EXECUTOR_POSITION, executor))
                        continue;
                    if (initiator != null && !Holds(o, SystemTaskAttributes.INITIATOR_POSITION, initiator))
                        continue;
                    o.Attributes.TryGetValue(SystemTaskAttributes.STATE, out var stateValue);
                    if (state != null && !(stateValue is Guid sid && sid == state.Value))
                        continue;
                    DateTime? deadline = o.Attributes.TryGetValue(SystemTaskAttributes.DEADLINE_DATE, out var d) && d is DateTime dt && dt.Year < 9000 ? dt.ToLocalTime() : (DateTime?)null;
                    if (query.DeadlineFrom != null && (deadline == null || deadline < query.DeadlineFrom.Value))
                        continue;
                    if (query.DeadlineTo != null && (deadline == null || deadline >= query.DeadlineTo.Value))
                        continue;
                    var stateText = stateValue is Guid g ? (lookups.States.TryGetValue(g, out var title) ? title : g == SystemStates.TASK_NONE_STATE_ID ? "не назначено" : g == SystemStates.TASK_REVOKED_STATE_ID ? "отозвано" : g.ToString().Substring(0, 8)) : null;
                    table.Rows.Add(new object[]
                    {
                        o.Id.ToString(), o.Type.Name, o.DisplayName, stateText, Positions(o, SystemTaskAttributes.INITIATOR_POSITION), Positions(o, SystemTaskAttributes.EXECUTOR_POSITION),
                        PilotTime.Iso(o.Created), PilotTime.Iso(deadline), (long)o.Relations.Count(r => r.Type == ObjectRelationType.TaskAttachments), o.ParentId == Guid.Empty ? null : o.ParentId.ToString(),
                    });
                    if (recent != null && recent.Contains(id))
                        recentRows++;
                    if (table.Rows.Count >= query.Max)
                        break;
                }
                // Подмешанные задания входят в ответ и в «найдено» только если прошли условия запроса.
                total += recentRows;
                if (recentRows > 0)
                    note = (note == null ? "" : note + ". ") + "Добавлено созданных в этом чате заданий, которых индекс сервера ещё не показывает: " + recentRows + " (сервер видит новое задание через минуту-две)";
                table.Total = executor != null || initiator != null || state != null || query.DeadlineFrom != null || query.DeadlineTo != null ? table.Rows.Count : total;
                table.Note = note;
                return table;
            }).ConfigureAwait(false);
        }

        /// <summary>Условия поиска заданий (текст в названии, дата создания, корзина) для задания, подмешанного из списка созданных чатом.</summary>
        private static bool MatchesRecent(IDataObject o, TaskQuery query)
        {
            if (InBin(o))
                return false;
            if (!string.IsNullOrWhiteSpace(query.Text) && (o.DisplayName ?? "").IndexOf(query.Text.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            if (query.CreatedFrom != null && o.Created < Utc(query.CreatedFrom.Value))
                return false;
            if (query.CreatedTo != null && o.Created > Utc(query.CreatedTo.Value))
                return false;
            return true;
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

        private sealed class TaskItem
        {
            public Guid Id = Guid.NewGuid();
            public int Executor;
            public string Label;
        }

        private sealed class TaskPlan
        {
            public string TypeName;
            public int Initiator;
            public DateTime? Deadline;
            public Guid[] Attachments;
            public List<KeyValuePair<IAttribute, object>> Attributes;
            public readonly List<TaskItem> Items = new List<TaskItem>();
        }

        public async Task<WritePlan> PlanCreateTasksAsync(NewTaskRequest request, CancellationToken cancellation)
        {
            RequireModifier();
            var attachments = request.Attachments ?? new Guid[0];
            var loaded = await RequireLoadedAsync(attachments, "Вложения").ConfigureAwait(false);
            return await OnUi(() =>
            {
                var type = PickType(request.Type, SystemTypeNames.TASK_PREFIX, "заданий");
                var plan = new TaskPlan
                {
                    TypeName = type.Name,
                    Initiator = string.IsNullOrWhiteSpace(request.Initiator) ? MainPosition(_repository.GetCurrentPerson()) : ResolvePositionId(request.Initiator),
                    Attachments = attachments,
                    Attributes = ParseTypeAttributes(type, request.Attributes, true),
                };
                if (request.Deadline != null)
                {
                    var deadline = request.Deadline.Value;
                    if (deadline.TimeOfDay == TimeSpan.Zero)
                        deadline = deadline.Date.AddHours(23).AddMinutes(59).AddSeconds(59);
                    plan.Deadline = Utc(deadline);
                }
                foreach (var position in request.Executors.Select(ResolvePositionId).Distinct())
                    plan.Items.Add(new TaskItem { Executor = position, Label = type.Title + " → " + PositionLabel(position) });

                var lines = new List<string>
                {
                    "Задание «" + type.Title + "» (" + type.Name + "), по одному каждому: " + string.Join(", ", plan.Items.Select(i => PositionLabel(i.Executor))),
                    "Инициатор: " + PositionLabel(plan.Initiator),
                    "Срок: " + (plan.Deadline == null ? "не задан" : plan.Deadline.Value.ToLocalTime().ToString("g", CultureInfo.GetCultureInfo("ru-RU"))),
                };
                if (plan.Attributes.Count > 0)
                    lines.Add(AttributeLines(plan.Attributes));
                if (attachments.Length > 0)
                    lines.Add("Вложения: " + string.Join("; ", attachments.Take(4).Select(a => Quote(Short(loaded[a].DisplayName, 30)))) + (attachments.Length > 4 ? " и ещё " + (attachments.Length - 4) : ""));
                return new WritePlan { Title = Loc.F("Create a task: {0}", plan.Items.Count), Lines = lines.ToArray(), State = plan };
            }).ConfigureAwait(false);
        }

        private async Task<WriteOutcome> ApplyCreateTasksAsync(TaskPlan plan)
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
                    var type = FindType(plan.TypeName);
                    Modify(m =>
                    {
                        foreach (var item in chunk)
                        {
                            var builder = m.CreateById(item.Id, Guid.Empty, type);
                            SetTaskStart(builder, plan.Initiator);
                            builder.SetAttribute(SystemTaskAttributes.EXECUTOR_POSITION, new[] { item.Executor });
                            if (plan.Deadline != null)
                                builder.SetAttribute(SystemTaskAttributes.DEADLINE_DATE, plan.Deadline.Value);
                            foreach (var pair in plan.Attributes)
                                SetValue(builder, pair.Key.Name, pair.Value);
                        }
                    });
                    return 0;
                }).ConfigureAwait(false);

                var settled = await WaitSettledAsync(chunk.Select(i => i.Id).ToArray(), o => true).ConfigureAwait(false);
                if (plan.Attachments.Length > 0)
                {
                    var created = chunk.Where(i => settled.TryGetValue(i.Id, out var r) && r.Result == "ok").Select(i => i.Id).ToArray();
                    await AttachAsync(created, plan.Attachments, settled).ConfigureAwait(false);
                }
                foreach (var pair in settled)
                {
                    results[pair.Key] = pair.Value;
                    if (pair.Value.Result == "ok" || pair.Value.Result == "unconfirmed")
                        _recentTasks.Add(pair.Key);
                }
                stopped = settled.Values.Any(r => r.Result == "rejected");
            }
            return BulkOutcome(ReportItems(plan.Items, i => i.Id, i => i.Label), results, timer);
        }

        /// <summary>Вложения задания или процесса: связь TaskAttachments с обеих сторон (как делает клиент), ждём ответа сервера; сбой помечает результат задания.</summary>
        private async Task AttachAsync(Guid[] owners, Guid[] attachments, Dictionary<Guid, ChunkResult> results)
        {
            if (owners.Length == 0)
                return;
            try
            {
                await OnUi(() =>
                {
                    Modify(m =>
                    {
                        foreach (var owner in owners)
                            foreach (var attachment in attachments)
                            {
                                var id = Guid.NewGuid();
                                m.CreateLink(
                                    new Relation { Id = id, TargetId = owner, Type = ObjectRelationType.TaskAttachments, Name = "" },
                                    new Relation { Id = id, TargetId = attachment, Type = ObjectRelationType.TaskAttachments, Name = "" });
                            }
                    });
                    return 0;
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                foreach (var owner in owners)
                    results[owner] = new ChunkResult { Result = "rejected", Message = "создано, но вложения не привязаны: " + ex.Message };
                return;
            }
            var settled = await WaitSettledAsync(owners, o => attachments.All(a => o.Relations.Any(r => r.TargetId == a && r.Type == ObjectRelationType.TaskAttachments))).ConfigureAwait(false);
            foreach (var pair in settled.Where(p => p.Value.Result != "ok"))
                results[pair.Key] = new ChunkResult { Result = pair.Value.Result, Message = "создано, но вложения не привязаны" + (pair.Value.Message == null ? "" : ": " + pair.Value.Message) };
        }

        private sealed class StagePlan
        {
            public Guid Id = Guid.NewGuid();
            public List<TaskItem> Tasks = new List<TaskItem>();
            public List<KeyValuePair<IAttribute, object>> Attributes;
        }

        private sealed class WorkflowPlan
        {
            public Guid Id = Guid.NewGuid();
            public string TypeName, StageTypeName, TaskTypeName;
            public int Initiator;
            public Guid[] Attachments;
            public List<KeyValuePair<IAttribute, object>> Attributes;
            public readonly List<StagePlan> Stages = new List<StagePlan>();
        }

        public async Task<WritePlan> PlanCreateWorkflowAsync(NewWorkflowRequest request, CancellationToken cancellation)
        {
            RequireModifier();
            var attachments = request.Attachments ?? new Guid[0];
            var loaded = await RequireLoadedAsync(attachments, "Вложения").ConfigureAwait(false);
            return await OnUi(() =>
            {
                var type = PickType(request.Type, SystemTypeNames.WORKFLOW_PREFIX, "процессов");
                var stageType = PickType(request.StageType, SystemTypeNames.STAGE_PREFIX, "стадий");
                var taskType = PickType(request.TaskType, SystemTypeNames.TASK_PREFIX, "заданий");
                var plan = new WorkflowPlan
                {
                    TypeName = type.Name, StageTypeName = stageType.Name, TaskTypeName = taskType.Name,
                    Initiator = string.IsNullOrWhiteSpace(request.Initiator) ? MainPosition(_repository.GetCurrentPerson()) : ResolvePositionId(request.Initiator),
                    Attachments = attachments,
                    Attributes = ParseTypeAttributes(type, request.Attributes, true),
                };
                foreach (var stage in request.Stages)
                {
                    var item = new StagePlan { Attributes = ParseTypeAttributes(taskType, stage.Attributes, true) };
                    foreach (var position in stage.Executors.Select(ResolvePositionId).Distinct())
                        item.Tasks.Add(new TaskItem { Executor = position, Label = "стадия " + (plan.Stages.Count + 1) + " → " + PositionLabel(position) });
                    plan.Stages.Add(item);
                }
                var lines = new List<string> { "Процесс «" + type.Title + "» (" + type.Name + "), стадий: " + plan.Stages.Count + ", заданий: " + plan.Stages.Sum(s => s.Tasks.Count), "Инициатор: " + PositionLabel(plan.Initiator) };
                if (plan.Attributes.Count > 0)
                    lines.Add(AttributeLines(plan.Attributes));
                for (var i = 0; i < plan.Stages.Count && i < 6; i++)
                    lines.Add((i + 1) + ". " + string.Join(", ", plan.Stages[i].Tasks.Select(t => PositionLabel(t.Executor))));
                if (attachments.Length > 0)
                    lines.Add("Вложения: " + string.Join("; ", attachments.Take(4).Select(a => Quote(Short(loaded[a].DisplayName, 30)))));
                return new WritePlan { Title = Loc.T("Create a workflow"), Lines = lines.ToArray(), State = plan };
            }).ConfigureAwait(false);
        }

        private async Task<WriteOutcome> ApplyCreateWorkflowAsync(WorkflowPlan plan)
        {
            var timer = Stopwatch.StartNew();
            await OnUi(() =>
            {
                var type = FindType(plan.TypeName);
                var stageType = FindType(plan.StageTypeName);
                var taskType = FindType(plan.TaskTypeName);
                Modify(m =>
                {
                    var workflow = m.CreateById(plan.Id, Guid.Empty, type);
                    SetTaskStart(workflow, plan.Initiator);
                    foreach (var pair in plan.Attributes)
                        SetValue(workflow, pair.Key.Name, pair.Value);
                    var order = 0;
                    foreach (var stage in plan.Stages)
                    {
                        var builder = m.CreateById(stage.Id, plan.Id, stageType);
                        builder.SetAttribute(SystemTaskAttributes.STAGE_ORDER, ++order);
                        builder.SetAttribute(SystemTaskAttributes.STATE, SystemStates.TASK_NONE_STATE_ID);
                        builder.SetAttribute(SystemTaskAttributes.AUTO_COMPLETE_PARENT, 1);
                        foreach (var task in stage.Tasks)
                        {
                            var tb = m.CreateById(task.Id, stage.Id, taskType);
                            SetTaskStart(tb, plan.Initiator);
                            tb.SetAttribute(SystemTaskAttributes.EXECUTOR_POSITION, new[] { task.Executor });
                            tb.SetAttribute(SystemTaskAttributes.AUTO_COMPLETE_PARENT, 1);
                            foreach (var pair in stage.Attributes)
                                SetValue(tb, pair.Key.Name, pair.Value);
                        }
                    }
                });
                return 0;
            }).ConfigureAwait(false);

            var items = new List<KeyValuePair<Guid, string>> { new KeyValuePair<Guid, string>(plan.Id, "процесс") };
            items.AddRange(plan.Stages.SelectMany(s => s.Tasks).Select(t => new KeyValuePair<Guid, string>(t.Id, t.Label)));
            var settled = await WaitSettledAsync(items.Select(i => i.Key).ToArray(), o => true, TimeSpan.FromSeconds(30 + items.Count)).ConfigureAwait(false);
            if (plan.Attachments.Length > 0 && settled.TryGetValue(plan.Id, out var root) && root.Result == "ok")
                await AttachAsync(new[] { plan.Id }, plan.Attachments, settled).ConfigureAwait(false);
            return BulkOutcome(ReportItems(items, i => i.Key, i => i.Value), settled, timer);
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
                    // Чат объекта живёт под id самого объекта: клиент не всегда перечисляет эту связь.
                    if (objects.Count == 0 && chat.Type == ChatKind.ObjectRelated)
                        objects.Add(chat.Id.ToString());
                    table.Rows.Add(new object[]
                    {
                        chat.Id.ToString(), name, ChatKindName(chat.Type), list == null ? null : MembersText(list, me),
                        last == null ? null : Short(CurrentText(last, out _), 80), last == null ? null : PilotTime.Iso(last.ServerDateUtc ?? last.ClientDateUtc),
                        (long)info.UnreadMessagesNumber, objects.Count == 0 ? null : string.Join(", ", objects), PilotTime.Iso(chat.CreationDateUtc),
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

        /// <summary>Текст сообщения с учётом правок: клиент складывает правки (EditTextMessage) в RelatedMessages исходного сообщения, отдельной строкой они не приходят.</summary>
        private static string CurrentText(IChatMessage m, out bool edited)
        {
            edited = false;
            try
            {
                var edit = (m.RelatedMessages ?? new List<IChatMessage>()).Where(r => r.Type == MessageType.EditTextMessage)
                    .OrderBy(r => r.ServerDateUtc ?? r.ClientDateUtc).LastOrDefault();
                if (edit != null)
                {
                    edited = true;
                    return MessageText(edit);
                }
            }
            catch (Exception)
            {
                // правки не прочитались: показываем исходный текст
            }
            return MessageText(m);
        }

        private static bool IsTextual(IChatMessage m) =>
            m.Type == MessageType.TextMessage || m.Type == MessageType.MessageAnswer || m.Type == MessageType.EditTextMessage;

        public async Task<PilotTable> GetChatMessagesAsync(ChatMessagesQuery query, CancellationToken cancellation)
        {
            RequireChats();
            if (query.Members)
            {
                var existing = await UiCallAsync(() => _extra.Messages.LoadChatAsync(query.ChatId.Value), "чат").ConfigureAwait(false);
                if (existing == null || existing.Id == Guid.Empty)
                    throw new PilotToolException("Чат " + query.ChatId + " не найден или нет доступа. Список: chat_list.");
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
                    .Select(p => { var text = CurrentText(p.Value, out var wasEdited); return new { p.Key, Message = p.Value, Text = text, Edited = wasEdited }; })
                    .Where(x => needle == null || x.Text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderByDescending(x => x.Message.ServerDateUtc ?? x.Message.ClientDateUtc)
                    .ToList();
                var table = new PilotTable { Columns = new[] { "id", "chatId", "chat", "at", "author", "type", "text", "edited", "replyTo", "attachments" }, Total = found.Count, Note = note };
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
                        m.Id.ToString(), m.ChatId.ToString(), x.Key, PilotTime.Iso(m.ServerDateUtc ?? m.ClientDateUtc), PersonLabel(m.CreatorId), m.Type.ToString(),
                        Short(x.Text, 2000), x.Edited ? (object)true : null, m.RelatedMessageId?.ToString(), attachments.Count == 0 ? null : string.Join(", ", attachments),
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

            /// <summary>Ответ на сообщение: если клиент не принимает ответ, отправляется FallbackText с цитатой.</summary>
            public Guid? ReplyTo;
            public string FallbackText;

            /// <summary>Правка своего сообщения: новый текст в Text.</summary>
            public Guid? Edit;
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
                if (request.ReplyTo != null || request.Edit != null)
                {
                    var wanted = (request.ReplyTo ?? request.Edit).Value;
                    var recent = await UiCallAsync(() => _extra.Messages.LoadMessagesAsync(chat.Id, Epoch, DateTime.UtcNow.AddDays(1), MaxChatMessages), "сообщения чата").ConfigureAwait(false);
                    var target = recent.FirstOrDefault(m => m.Id == wanted);
                    if (target == null)
                        throw new PilotToolException("Сообщение не найдено среди последних " + MaxChatMessages + " сообщений чата.");
                    var author = await OnUi(() => PersonLabel(target.CreatorId)).ConfigureAwait(false);
                    var targetText = Short(MessageText(target).Replace("\r", " ").Replace("\n", " "), 200);
                    if (request.Edit != null)
                    {
                        var me = await OnUi(() => _repository.GetCurrentPerson().Id).ConfigureAwait(false);
                        if (target.CreatorId != me || !IsTextual(target))
                            throw new PilotToolException("Править можно только своё текстовое сообщение; это сообщение написал " + author + ".");
                        plan.Edit = wanted;
                        lines.Add("Заменить текст сообщения «" + Short(targetText, 80) + "»");
                    }
                    else
                    {
                        plan.ReplyTo = wanted;
                        plan.FallbackText = "> " + author + ": " + targetText + "\n" + request.Text;
                        lines.Add("Ответ на сообщение " + author + ": «" + Short(targetText, 80) + "»");
                    }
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
            return new WritePlan { Title = plan.IsNew ? Loc.T("Create a chat") : Loc.T("Send a message"), Lines = lines.ToArray(), State = plan };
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
            var note = "";
            if (plan.Edit != null)
            {
                await UiCallAsync(() => _extra.Messages.SendMessageAsync(new RelatedChatMessage(builder.CreateMessage(MessageType.TextMessage, plan.ChatId).AddText(plan.Text).Message, MessageType.EditTextMessage, plan.Edit.Value)), "правка сообщения").ConfigureAwait(false);
                note = "Текст сообщения заменён";
            }
            else if (plan.ReplyTo != null)
            {
                try
                {
                    await UiCallAsync(() => _extra.Messages.SendMessageAsync(new RelatedChatMessage(builder.CreateMessage(MessageType.TextMessage, plan.ChatId).AddText(plan.Text).Message, MessageType.MessageAnswer, plan.ReplyTo.Value)), "ответ").ConfigureAwait(false);
                    note = "Ответ отправлен";
                }
                catch (Exception ex) when (!(ex is PilotToolException))
                {
                    _log?.Invoke("chat-reply-fallback", new { error = ex.GetType().Name });
                    await UiCallAsync(() => _extra.Messages.SendMessageAsync(builder.CreateMessage(MessageType.TextMessage, plan.ChatId).AddText(plan.FallbackText).Message), "сообщение").ConfigureAwait(false);
                    note = "Клиент не принял ответ-ветку, отправлено обычное сообщение с цитатой";
                }
            }
            else if (!string.IsNullOrWhiteSpace(plan.Text))
            {
                await UiCallAsync(() => _extra.Messages.SendMessageAsync(builder.CreateMessage(MessageType.TextMessage, plan.ChatId).AddText(plan.Text).Message), "сообщение").ConfigureAwait(false);
            }

            return new WriteOutcome
            {
                Status = WriteStatus.Synchronized,
                ObjectId = plan.ChatId,
                SettleMs = timer.ElapsedMilliseconds,
                Message = plan.IsNew ? "Чат создан, id " + plan.ChatId : (note.Length > 0 ? note + ": чат " : "Сообщение отправлено в чат ") + plan.ChatId,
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
