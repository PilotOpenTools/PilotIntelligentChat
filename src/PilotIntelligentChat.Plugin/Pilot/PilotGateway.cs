using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Ascon.Pilot.SDK;
using PilotIntelligentChat.Core.Pilot;
using NetIntelligentChat.Core.Localization;

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>
    /// Доступ к данным Pilot через Ascon.Pilot.SDK от имени пользователя, вошедшего в клиент: отдельного входа, пароля и второй сессии нет.
    /// Все вызовы SDK идут через UI-поток клиента (объекты SDK привязаны к его Dispatcher; из фоновых потоков часть вызовов падает).
    /// Ответы сервера ждём подписками SubscribeObjects2/Search2 с таймаутами.
    /// </summary>
    internal sealed partial class PilotGateway : IPilotGateway
    {
        private static readonly TimeSpan LoadTimeout = PilotTimeouts.Load;
        private static readonly TimeSpan SearchTimeout = PilotTimeouts.Search;
        private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(30);

        private readonly IObjectsRepository _repository;
        private readonly ISearchService _search;
        private readonly IObjectModifier _modifier;
        private readonly ITabServiceProvider _tabs;
        private readonly IFileProvider _files;
        private readonly IPilotDialogService _dialogs;
        private readonly IClientInfo _clientInfo;
        private readonly Dispatcher _ui;
        private readonly SelectionState _selection;
        private readonly Action<string, object> _log;
        private readonly PilotServices _extra;
        private readonly RecentIds _recentTasks = new RecentIds(TimeSpan.FromMinutes(30));

        public PilotGateway(IObjectsRepository repository, ISearchService search, IObjectModifier modifier, ITabServiceProvider tabs,
            Dispatcher ui, SelectionState selection, Action<string, object> log,
            IFileProvider files = null, IPilotDialogService dialogs = null, IClientInfo clientInfo = null, PilotServices extra = null)
        {
            _extra = extra ?? new PilotServices();
            _files = files;
            _dialogs = dialogs;
            _clientInfo = clientInfo;
            _repository = repository;
            _search = search;
            _modifier = modifier;
            _tabs = tabs;
            _ui = ui;
            _selection = selection;
            _log = log;
        }

        // ---- чтение ----

        public Task<PilotUser> GetCurrentUserAsync(CancellationToken cancellation) => OnUi(() =>
        {
            var person = _repository.GetCurrentPerson();
            return new PilotUser
            {
                Login = person.Login,
                Name = person.DisplayName,
                IsAdmin = person.IsAdmin,
                Positions = person.Positions.Select(p => _repository.GetOrganisationUnit(p.Position)?.Title).Where(t => t != null).ToArray(),
                DatabaseId = _repository.GetDatabaseId(),
                RootId = SystemObjectIds.RootObjectId,
            };
        });

        public async Task<ObjectDetails> GetObjectAsync(Guid id, CancellationToken cancellation)
        {
            var obj = await LoadOneAsync(id).ConfigureAwait(false);
            return await OnUi(() => Describe(obj)).ConfigureAwait(false);
        }

        public async Task<ChildrenOutcome> GetChildrenAsync(Guid id, int max, CancellationToken cancellation)
        {
            var parent = await LoadOneAsync(id).ConfigureAwait(false);
            var ids = parent.Children.Take(max).ToArray();
            var loaded = await LoadAsync(ids).ConfigureAwait(false);
            var items = await OnUi(() => ids.Where(loaded.ContainsKey).Select(child => Brief(loaded[child])).ToArray()).ConfigureAwait(false);
            return new ChildrenOutcome { Total = parent.Children.Count, Items = items };
        }

        private static bool IsSystemRoot(Guid id) =>
            id == SystemObjectIds.RootObjectId || id == SystemObjectIds.TaskRootObjectId || id == SystemObjectIds.ReportRootObjectId
            || id == SystemObjectIds.ExtensionRootObjectId || id == SystemObjectIds.TaskTemplateRootObjectId || id == SystemObjectIds.DocumentTemplateRootId;

        public async Task<ObjectBrief[]> GetPathAsync(Guid id, CancellationToken cancellation)
        {
            var chain = new List<ObjectBrief>();
            for (var level = 0; level < 40 && id != Guid.Empty; level++)
            {
                var obj = await LoadOneAsync(id).ConfigureAwait(false);
                // Служебные корни (скрытый корень, корни заданий и отчётов) без названия: «<Нет атрибутов для отображения>» в пути только мешает.
                if (level > 0 && IsSystemRoot(obj.Id))
                    break;
                chain.Add(await OnUi(() => Brief(obj)).ConfigureAwait(false));
                if (obj.ParentId == obj.Id)
                    break;
                id = obj.ParentId;
            }
            chain.Reverse();
            return chain.ToArray();
        }

        public Task<TypeInfo> GetTypeAsync(string name, CancellationToken cancellation) => OnUi(() =>
        {
            var type = FindType(name);
            return new TypeInfo
            {
                Name = type.Name,
                Title = type.Title,
                StateMachine = StateMachineTitle(type),
                Attributes = type.Attributes.OrderBy(a => a.DisplaySortOrder)
                    .Select(a => new AttributeInfo { Name = a.Name, Title = a.Title, Type = a.Type.ToString(), Obligatory = a.IsObligatory, Service = a.IsService })
                    .ToArray(),
            };
        });

        public Task<TypeBrief[]> ListTypesAsync(CancellationToken cancellation) => OnUi(() =>
            _repository.GetTypes().Where(t => !string.IsNullOrEmpty(t.Name)).OrderBy(t => t.Name)
                .Select(t => new TypeBrief { Name = t.Name, Title = t.Title }).ToArray());

        // ---- запись ----

        private sealed class SetPlan
        {
            public Guid Id;
            public string Attribute;
            public AttributeType Type;
            public object Value;
        }

        private sealed class CreatePlan
        {
            public Guid NewId;
            public Guid ParentId;
            public string TypeName;
            public List<KeyValuePair<IAttribute, object>> Attributes = new List<KeyValuePair<IAttribute, object>>();
        }

        public async Task<WritePlan> PlanSetAttributeAsync(Guid id, string attribute, string value, CancellationToken cancellation)
        {
            RequireModifier();
            var obj = await LoadOneAsync(id).ConfigureAwait(false);
            return await OnUi(() =>
            {
                var attr = obj.Type.Attributes.FirstOrDefault(a => a.Name == attribute)
                           ?? throw new PilotToolException("У типа " + obj.Type.Name + " нет атрибута " + attribute + ". Посмотри get_type.");
                if (attr.IsService)
                    throw new PilotToolException("Атрибут " + attribute + " служебный: менять его нельзя.");
                obj.Attributes.TryGetValue(attribute, out var old);
                var parsed = Parse(attr.Type, value, attribute);
                return new WritePlan
                {
                    Title = Loc.T("Change an attribute"),
                    Lines = new[]
                    {
                        Loc.F("Object: “{0}”", obj.DisplayName),
                        Loc.F("Attribute: {0} ({1})", attr.Title, attr.Name),
                        Loc.F("Before: {0}", Show(old)),
                        Loc.F("After: {0}", Show(parsed)),
                    },
                    State = new SetPlan { Id = id, Attribute = attribute, Type = attr.Type, Value = parsed },
                };
            }).ConfigureAwait(false);
        }

        public async Task<WritePlan> PlanCreateObjectAsync(Guid parentId, string typeName, IDictionary<string, string> attributes, CancellationToken cancellation)
        {
            RequireModifier();
            var parent = await LoadOneAsync(parentId).ConfigureAwait(false);
            return await OnUi(() =>
            {
                var type = FindType(typeName);
                var plan = new CreatePlan { NewId = Guid.NewGuid(), ParentId = parentId, TypeName = type.Name };
                var lines = new List<string> { Loc.F("Type: {0} ({1})", type.Title, type.Name), Loc.F("Inside: “{0}”", parent.DisplayName) };
                foreach (var pair in attributes)
                {
                    var attr = type.Attributes.FirstOrDefault(a => a.Name == pair.Key)
                               ?? throw new PilotToolException("У типа " + type.Name + " нет атрибута " + pair.Key + ". Посмотри get_type.");
                    if (attr.IsService)
                        throw new PilotToolException("Атрибут " + pair.Key + " служебный: задавать его нельзя.");
                    var parsed = Parse(attr.Type, pair.Value, pair.Key);
                    plan.Attributes.Add(new KeyValuePair<IAttribute, object>(attr, parsed));
                    lines.Add(attr.Title + " (" + attr.Name + "): " + Show(parsed));
                }
                return new WritePlan { Title = Loc.T("Create an object"), Lines = lines.ToArray(), State = plan };
            }).ConfigureAwait(false);
        }

        public async Task<WriteOutcome> ApplyAsync(WritePlan plan, CancellationToken cancellation)
        {
            RequireModifier();
            switch (plan.State)
            {
                case SetPlan set:
                    return await ApplySetAsync(set).ConfigureAwait(false);
                case CreatePlan create:
                    return await ApplyCreateAsync(create).ConfigureAwait(false);
                case BulkEditPlan bulkEdit:
                    return await ApplyBulkEditAsync(bulkEdit).ConfigureAwait(false);
                case BulkCreatePlan bulkCreate:
                    return await ApplyBulkCreateAsync(bulkCreate).ConfigureAwait(false);
                case AccessPlan access:
                    return await ApplyEditAccessAsync(access).ConfigureAwait(false);
                case UploadPlan upload:
                    return await ApplyUploadAsync(upload).ConfigureAwait(false);
                case UploadSourcePlan uploadSource:
                    return await ApplyUploadSourceAsync(uploadSource).ConfigureAwait(false);
                case DeleteFilesPlan deleteFiles:
                    return await ApplyDeleteFilesAsync(deleteFiles).ConfigureAwait(false);
                case ReportPlan report:
                    return await ApplySaveReportAsync(report).ConfigureAwait(false);
                case RemarkPlan remarks:
                    return await ApplyAddRemarksAsync(remarks).ConfigureAwait(false);
                case LinksPlan links:
                    return await ApplyEditLinksAsync(links).ConfigureAwait(false);
                case SignaturePlan signatures:
                    return await ApplyRequestSignaturesAsync(signatures).ConfigureAwait(false);
                case TaskPlan tasks:
                    return await ApplyCreateTasksAsync(tasks).ConfigureAwait(false);
                case WorkflowPlan workflow:
                    return await ApplyCreateWorkflowAsync(workflow).ConfigureAwait(false);
                case ChatPlan chat:
                    return await ApplyChatSendAsync(chat).ConfigureAwait(false);
                default:
                    throw new PilotToolException("Неизвестный план записи");
            }
        }

        private async Task<WriteOutcome> ApplySetAsync(SetPlan plan)
        {
            await OnUi(() =>
            {
                Modify(m => SetValue(m.EditById(plan.Id), plan.Attribute, plan.Value));
                return 0;
            }).ConfigureAwait(false);

            // Apply() возвращается до ответа сервера: ждём, пока объект перестанет быть «ожидает синхронизации».
            var timer = Stopwatch.StartNew();
            IDataObject settled = null;
            await ObservableWait.RunAsync<IDataObject>(_ui, () => _repository.SubscribeObjects2(new[] { plan.Id }), o =>
            {
                if (o == null || o.Id != plan.Id || o.State != DataState.Loaded || o.SynchronizationState == SynchronizationState.AwaitingForSynchronization)
                    return false;
                o.Attributes.TryGetValue(plan.Attribute, out var now);
                var done = o.SynchronizationState == SynchronizationState.SynchronizationAborted || Equals(Normalize(now), Normalize(plan.Value));
                if (done)
                    settled = o;
                return done;
            }, SettleTimeout).ConfigureAwait(false);
            return Outcome(settled, plan.Id, timer.ElapsedMilliseconds);
        }

        private async Task<WriteOutcome> ApplyCreateAsync(CreatePlan plan)
        {
            await OnUi(() =>
            {
                var type = FindType(plan.TypeName);
                Modify(m =>
                {
                    var builder = m.CreateById(plan.NewId, plan.ParentId, type);
                    foreach (var pair in plan.Attributes)
                        SetValue(builder, pair.Key.Name, pair.Value);
                });
                return 0;
            }).ConfigureAwait(false);

            var timer = Stopwatch.StartNew();
            IDataObject settled = null;
            await ObservableWait.RunAsync<IDataObject>(_ui, () => _repository.SubscribeObjects2(new[] { plan.NewId }), o =>
            {
                if (o == null || o.Id != plan.NewId || o.State != DataState.Loaded || o.SynchronizationState == SynchronizationState.AwaitingForSynchronization)
                    return false;
                settled = o;
                return true;
            }, SettleTimeout).ConfigureAwait(false);
            return Outcome(settled, plan.NewId, timer.ElapsedMilliseconds);
        }

        private static WriteOutcome Outcome(IDataObject settled, Guid id, long ms)
        {
            if (settled == null)
                return new WriteOutcome
                {
                    Status = WriteStatus.Unconfirmed,
                    ObjectId = id,
                    SettleMs = ms,
                    Message = "Сервер не подтвердил запись за " + (int)SettleTimeout.TotalSeconds + " с; изменение в очереди отправки клиента.",
                };
            if (settled.SynchronizationState == SynchronizationState.SynchronizationAborted)
                return new WriteOutcome
                {
                    Status = WriteStatus.Rejected,
                    ObjectId = id,
                    SettleMs = ms,
                    Message = "Сервер Pilot отклонил изменение. Оно осталось в очереди отправки клиента.",
                };
            return new WriteOutcome { Status = WriteStatus.Synchronized, ObjectId = id, SettleMs = ms };
        }

        /// <summary>Очищает накопленное в IObjectModifier, добавляет правку, применяет и снова очищает: чужие правки в очереди не задеваем.</summary>
        private void Modify(Action<IObjectModifier> edit)
        {
            _modifier.Clear();
            try
            {
                edit(_modifier);
                _modifier.Apply();
            }
            finally
            {
                _modifier.Clear();
            }
        }

        private static void SetValue(IObjectBuilder builder, string name, object value)
        {
            switch (value)
            {
                case string s: builder.SetAttribute(name, s); break;
                case long l: builder.SetAttribute(name, l); break;
                case double d: builder.SetAttribute(name, d); break;
                case decimal m: builder.SetAttribute(name, m); break;
                case DateTime dt: builder.SetAttribute(name, dt); break;
                case int[] units: builder.SetAttribute(name, units); break;
                case string[] texts: builder.SetAttribute(name, texts); break;
                case Guid id: builder.SetAttribute(name, id); break;
                default: throw new PilotToolException("Этот тип значения модуль не записывает");
            }
        }

        private void RequireModifier()
        {
            if (_modifier == null)
                throw new PilotToolException("Запись недоступна в этом клиенте (нет IObjectModifier)");
        }

        // ---- загрузка объектов ----

        private IType FindType(string name)
        {
            // GetType для неизвестного имени возвращает пустой тип (Name = ""), а не null.
            var type = _repository.GetType(name);
            if (type != null && !string.IsNullOrEmpty(type.Name))
                return type;

            // Модель часто называет тип по заголовку («Проект») или в другом регистре: ищем и так.
            var wanted = (name ?? "").Trim();
            var byTitle = _repository.GetTypes().FirstOrDefault(t => !string.IsNullOrEmpty(t.Name)
                && (string.Equals(t.Name, wanted, StringComparison.OrdinalIgnoreCase) || string.Equals(t.Title, wanted, StringComparison.OrdinalIgnoreCase)));
            if (byTitle != null)
                return byTitle;
            throw new PilotToolException("Тип не найден: " + name + ". Найди имя через list_types с параметром filter.");
        }

        private async Task<IDataObject> LoadOneAsync(Guid id)
        {
            var loaded = await LoadAsync(new[] { id }).ConfigureAwait(false);
            if (!loaded.TryGetValue(id, out var obj))
                throw new PilotToolException(LoadTimeoutMessage(new[] { id }), "load-timeout");
            if (obj.State == DataState.NonExistent)
                throw new PilotToolException("Объект " + id + " не существует или к нему нет доступа", "not-found");
            return obj;
        }

        /// <summary>Объекты, которые клиент не отдал за время ожидания, называются таймаутом: это не «нет такого объекта» и не «пусто».</summary>
        private static string LoadTimeoutMessage(IList<Guid> ids) =>
            "Pilot не отдал " + (ids.Count == 1 ? "объект " + ids[0] : ids.Count + " объектов (первый " + ids[0] + ")") + " за " + (int)LoadTimeout.TotalSeconds +
            " с: клиент не ответил (занят, нет связи с сервером или такого объекта нет). GUID нельзя придумывать: бери из search_objects, get_children или get_client_context.";

        /// <summary>
        /// Если ни один из запрошенных объектов не загрузился, это ошибка с причиной (таймаут или «нет доступа»), а не пустой ответ: иначе модель
        /// решает, что у объекта нет файлов или замечаний. Если загрузился хотя бы один, пропуски называет Note ответа.
        /// </summary>
        private static void RequireSomeLoaded(IList<Guid> ids, IDictionary<Guid, IDataObject> loaded)
        {
            if (ids.Count == 0 || ids.Any(id => loaded.TryGetValue(id, out var o) && o.State == DataState.Loaded))
                return;
            var silent = ids.Where(id => !loaded.ContainsKey(id)).ToList();
            if (silent.Count > 0)
                throw new PilotToolException(LoadTimeoutMessage(silent), "load-timeout");
            throw new PilotToolException(ids.Count == 1 ? "Объект " + ids[0] + " не существует или к нему нет доступа" : "Ни один из " + ids.Count + " объектов не существует или нет доступа", "not-found");
        }

        private async Task<Dictionary<Guid, IDataObject>> LoadAsync(Guid[] ids)
        {
            var found = new Dictionary<Guid, IDataObject>();
            if (ids.Length == 0)
                return found;
            var pending = new HashSet<Guid>(ids);

            // Основной путь SubscribeObjects2; если он молчит дольше PilotTimeouts.LoadFallbackAfter или бросает исключение, рядом подписывается старый SubscribeObjects
            // (в SDK 26.20 он помечен устаревшим, но клиент его поддерживает, и PilotLookUp грузит им объекты).
#pragma warning disable CS0618
            var result = await ObservableWait.RunWithFallbackAsync<IDataObject>(_ui, () => _repository.SubscribeObjects2(ids), () => _repository.SubscribeObjects(ids), o =>
            {
                if (o == null || (o.State != DataState.Loaded && o.State != DataState.NonExistent))
                    return false;
                if (pending.Remove(o.Id))
                    found[o.Id] = o;
                return pending.Count == 0;
            }, PilotTimeouts.LoadFallbackAfter, LoadTimeout).ConfigureAwait(false);
#pragma warning restore CS0618

            // В журнал попадает всё необычное: запасной путь, ошибка подписки, таймаут или медленный ответ. Быстрый обычный ответ не пишется.
            if (result.Path != "primary" || result.PrimaryError != null || result.Ms >= 1000)
                _log?.Invoke("pilot-load", new { path = result.Path, wanted = ids.Length, got = found.Count, ms = result.Ms, primaryError = result.PrimaryError, fallbackError = result.FallbackError });
            return found;
        }

        private Task<T> OnUi<T>(Func<T> func) => _ui.InvokeAsync(func).Task;

        // ---- представление ----

        /// <summary>
        /// Название объекта. У объектов без атрибутов для отображения (стадии процесса, служебные папки) клиент отдаёт заглушку вида
        /// «&lt;Нет атрибутов для отображения&gt;» на языке клиента: вместо неё называем объект его типом.
        /// </summary>
        private static string NameOf(IDataObject o)
        {
            var name = o.DisplayName;
            var placeholder = !string.IsNullOrEmpty(name) && name.Length > 2 && name[0] == '<' && name[name.Length - 1] == '>';
            return placeholder && !string.IsNullOrEmpty(o.Type?.Title) ? o.Type.Title : name;
        }

        private static ObjectBrief Brief(IDataObject o) =>
            o.State == DataState.NonExistent
                ? new ObjectBrief { Id = o.Id, Missing = true }
                : new ObjectBrief
                {
                    Id = o.Id, Name = NameOf(o), Type = o.Type?.Name, TypeTitle = o.Type?.Title,
                    Children = o.Children.Count, Files = o.Files.Count,
                };

        private ObjectDetails Describe(IDataObject o) => new ObjectDetails
        {
            Id = o.Id,
            Name = NameOf(o),
            Type = o.Type?.Name,
            TypeTitle = o.Type?.Title,
            ParentId = o.ParentId,
            Children = o.Children.Count,
            Created = PilotTime.Iso(o.Created),
            Creator = o.Creator?.DisplayName,
            Modified = PilotTime.Iso(o.ModifiedDate),
            ModifiedBy = o.ModifiedBy?.DisplayName,
            State = o.ObjectStateInfo?.State.ToString(),
            LockedBy = o.ObjectStateInfo != null && (o.ObjectStateInfo.State == ObjectState.LockRequested || o.ObjectStateInfo.State == ObjectState.LockAccepted) ? PersonLabel(o.ObjectStateInfo.PersonId) : null,
            Subscribers = o.Subscribers != null && o.Subscribers.Count > 0 ? SubscriberNames(o.Subscribers) : null,
            Sync = o.SynchronizationState.ToString(),
            Attributes = o.Attributes.ToDictionary(kv => kv.Key, kv => Normalize(kv.Value)),
            Files = o.Files.Select(f => new FileInfoDto { Name = f.Name, Size = f.Size, Md5 = f.Md5 }).ToArray(),
        };

        private static object Parse(AttributeType type, string raw, string attribute)
        {
            var inv = CultureInfo.InvariantCulture;
            try
            {
                switch (type)
                {
                    case AttributeType.String: return raw;
                    case AttributeType.Integer: return long.Parse(raw, inv);
                    case AttributeType.Double: return double.Parse(raw, inv);
                    case AttributeType.Decimal: return decimal.Parse(raw, inv);
                    case AttributeType.DateTime: return DateTime.Parse(raw, inv, DateTimeStyles.RoundtripKind);
                    default: throw new PilotToolException("Атрибут " + attribute + " типа " + type + " модуль не меняет: поддержаны строки, числа и даты.");
                }
            }
            catch (FormatException)
            {
                throw new PilotToolException("Значение «" + raw + "» не подходит атрибуту " + attribute + " (" + type + "). Числа и даты — в инвариантном формате.");
            }
            catch (OverflowException)
            {
                throw new PilotToolException("Значение «" + raw + "» слишком велико для атрибута " + attribute);
            }
        }

        private static object Normalize(object value)
        {
            switch (value)
            {
                case null: return null;
                case DateTime dt: return dt.ToString("s");
                case int i: return (long)i;
                case string _:
                case long _:
                case double _:
                case decimal _:
                case bool _:
                    return value;
                case System.Collections.IEnumerable e: return e.Cast<object>().Select(Normalize).ToArray();
                default: return value.ToString();
            }
        }

        private static string Show(object value) => value == null ? "(пусто)" : Convert.ToString(Normalize(value), CultureInfo.InvariantCulture);
    }
}
