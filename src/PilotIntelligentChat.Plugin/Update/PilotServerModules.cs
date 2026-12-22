// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using Ascon.Pilot.SDK;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using IDataObject = Ascon.Pilot.SDK.IDataObject;

namespace PilotIntelligentChat.Update
{
    /// <summary>
    /// Модули на сервере Pilot через SDK клиента. Клиентский модуль - объект типа Extension в папке расширений
    /// (<see cref="SystemObjectIds.ExtensionRootObjectId"/>) с zip в файлах; версия лежит текстом в атрибуте
    /// «Дополнительно» («Версия 2.8.1 - Размер 3,3 МБ»). Обновление - новый снимок файлов того же объекта: старый zip остаётся
    /// в истории версий, права на объект не меняются. Так же обновляет модули админка PilotProAdmin.
    /// </summary>
    internal sealed class PilotServerModules : IServerModules
    {
        private const string ExtensionTypeName = "Extension";
        private const string ExtensionFolderTypeName = "Extension_folder";
        private const string NamePrefix = "Extension_name";
        private const string AdditionalPrefix = "Extension_additional";

        // полные имена атрибутов, как их пишет админка: на случай, когда у объекта атрибут ещё пуст и в типе его не найти
        private const string AdditionalFallback = "Extension_additional 9A428222-2031-4F5E-A367-C5BAA18DFCA5";

        private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromSeconds(60);
        private const int MaxObjects = 3000;
        private const int MaxDepth = 8;

        private readonly IObjectsRepository _repository;
        private readonly IObjectModifier _modifier;
        private readonly Func<bool?> _isOnline;
        private readonly IUpdateLog _log;

        public PilotServerModules(IObjectsRepository repository, IObjectModifier modifier, Func<bool?> isOnline, IUpdateLog log = null)
        {
            _repository = repository;
            _modifier = modifier;
            _isOnline = isOnline;
            _log = log;
        }

        public string CurrentPersonName
        {
            get
            {
                try
                {
                    return UiThread.Run(() => _repository.GetCurrentPerson()?.DisplayName).GetAwaiter().GetResult();
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    return null;
                }
            }
        }

        public async Task<ServerLookup> FindAsync(Guid runningFileId, CancellationToken ct)
        {
            if (_isOnline?.Invoke() != true)
                return new ServerLookup { Unreachable = true, Problem = "клиент Pilot не подключён к серверу" };

            var root = await LoadAsync(new[] { SystemObjectIds.ExtensionRootObjectId }, ct).ConfigureAwait(false);
            if (root.TimedOut)
                return new ServerLookup { Unreachable = true, Problem = "сервер не ответил на запрос папки расширений" };
            if (!root.Items.TryGetValue(SystemObjectIds.ExtensionRootObjectId, out var rootRaw))
                return new ServerLookup { Problem = "у вас нет доступа к папке расширений с модулями", NoAccess = true };

            var candidates = new List<Raw>();
            var seen = new HashSet<Guid> { rootRaw.Id };
            var level = rootRaw.Children.ToList();
            for (var depth = 0; depth < MaxDepth && level.Count > 0 && seen.Count < MaxObjects; depth++)
            {
                var batch = await LoadAsync(level.Where(seen.Add).ToList(), ct).ConfigureAwait(false);
                if (batch.TimedOut)
                    return new ServerLookup { Unreachable = true, Problem = "сервер не ответил на запрос объектов папки расширений" };

                level = new List<Guid>();
                foreach (var raw in batch.Items.Values)
                {
                    if (raw.TypeName == ExtensionFolderTypeName)
                        level.AddRange(raw.Children);
                    else if (raw.TypeName == ExtensionTypeName)
                        candidates.Add(raw);
                }
            }

            // точное совпадение: Id запущенной папки - Id файла в одном из снимков объекта (клиент называет папку Plugins\{id файла})
            // Название не идентифицирует объект. Обновляем только по файлу реально загруженного модуля.
            if (runningFileId == Guid.Empty || level.Count != 0)
                return new ServerLookup { Problem = "не удалось однозначно проверить папку расширений" };
            var matches = candidates.Where(c => c.AllFileIds.Contains(runningFileId)).ToList();
            if (matches.Count == 0)
                return new ServerLookup { Problem = "в папке расширений не найден объект этого модуля" };
            if (matches.Count > 1)
                return new ServerLookup { Problem = $"в папке расширений {matches.Count} объекта подходят под этот модуль, какой из них обновлять - неясно" };

            return new ServerLookup { Module = await ToModuleAsync(matches[0]).ConfigureAwait(false) };
        }

        private Task<ServerModule> ToModuleAsync(Raw raw) => UiThread.Run(() =>
        {
            var module = new ServerModule
            {
                ObjectId = raw.Id,
                Name = raw.Name,
                Additional = raw.Additional,
                AdditionalAttribute = raw.AdditionalKey,
                CurrentFileId = raw.CurrentFileId,
                CurrentFileName = raw.CurrentFileName,
                SnapshotCreatedUtc = raw.SnapshotCreatedUtc,
                LastReason = raw.LastReason,
                IsRemoved = raw.IsRemoved,
                IsFrozen = raw.IsFrozen,
            };
            if (ModuleVersion.TryFromAdditional(raw.Additional, out var version))
                module.DbVersion = version;

            var person = _repository.GetCurrentPerson();
            if (person == null)
            {
                module.CannotEditWhy = "не удалось определить текущего пользователя";
            }
            else if (person.IsAdmin)
            {
                module.CanEdit = true;
            }
            else
            {
                var access = _repository.GetCurrentAccess(raw.Id, person.Id);
                module.CanEdit = (access & AccessLevel.Edit) == AccessLevel.Edit;
                if (!module.CanEdit)
                    module.CannotEditWhy = "у вас такого права нет";
                _log?.Info($"Права на объект модуля {raw.Id}: {access}");
            }
            _log?.Info($"Объект модуля {raw.Id} «{raw.Name}»: версия в базе {(module.DbVersion != null ? ModuleVersion.Display(module.DbVersion) : "не прочитана")}, " +
                       $"файл {raw.CurrentFileId}, администратор: {person?.IsAdmin}, можно менять: {module.CanEdit}, заморожен: {module.IsFrozen}, в корзине: {module.IsRemoved}.");
            return module;
        });

        public async Task<ServerModule> UploadAsync(ServerModule current, PackageInfo package, string reason, CancellationToken ct)
        {
            // без связи Pilot принял бы изменение «на потом» и отправил его позже, когда на сервере уже может быть другая версия
            if (_isOnline?.Invoke() != true)
                throw new InvalidOperationException("клиент Pilot не подключён к серверу: изменение модуля не отправляется");

            var additional = ModuleVersion.BuildAdditional(package.Version, package.Zip.LongLength);
            var fileName = string.IsNullOrWhiteSpace(current.CurrentFileName) ? "PilotIntelligentChat.zip" : current.CurrentFileName;
            using (var stream = new MemoryStream(package.Zip, writable: false))
            {
                await UiThread.Run<object>(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    if (_isOnline?.Invoke() != true)
                        throw new InvalidOperationException("Нет подтверждения связи с сервером Pilot.");
                    var builder = _modifier.EditById(current.ObjectId);
                    builder.SetAttribute(current.AdditionalAttribute ?? AdditionalFallback, additional);
                    builder.CreateFileSnapshot(reason);
                    var now = DateTime.UtcNow;
                    builder.AddFile(fileName, stream, now, now, now);
                    _modifier.Apply();
                    return null;
                }).ConfigureAwait(false);

                return await ConfirmAsync(current, reason, ct).ConfigureAwait(false);
            }
        }

        /// <summary>Ждёт, пока сервер примет изменение: файл в актуальном снимке другой и объект синхронизирован.</summary>
        private async Task<ServerModule> ConfirmAsync(ServerModule before, string reason, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<Raw>(TaskCreationOptions.RunContinuationsAsynchronously);
            var observer = new Observer(obj =>
            {
                if (obj.State != DataState.Loaded)
                    return;
                var raw = Raw.From(obj);
                if (obj.SynchronizationState == SynchronizationState.SynchronizationAborted)
                    tcs.TrySetException(new InvalidOperationException(
                        "сервер отклонил изменение модуля. Pilot оставил правку локально: нажмите в Pilot «Удалить изменения» (или отмените правку объекта) и обратитесь к администратору"));
                else if (obj.SynchronizationState == SynchronizationState.Synchronized &&
                         raw.CurrentFileId != before.CurrentFileId && string.Equals(raw.LastReason, reason, StringComparison.Ordinal))
                    tcs.TrySetResult(raw);
            }, error => tcs.TrySetException(error));

            IDisposable subscription = null;
            await UiThread.Run<object>(() =>
            {
                subscription = _repository.SubscribeObjects2(new[] { before.ObjectId }).Subscribe(observer);
                return null;
            }).ConfigureAwait(false);

            try
            {
                var finished = await Task.WhenAny(tcs.Task, Task.Delay(ConfirmTimeout, ct)).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (finished != tcs.Task)
                    throw new TimeoutException($"Сервер не подтвердил изменение за {(int)ConfirmTimeout.TotalSeconds} с. Проверьте версию модуля в Pilot-myAdmin или повторите проверку обновлений.");
                return await ToModuleAsync(await tcs.Task.ConfigureAwait(false)).ConfigureAwait(false);
            }
            finally
            {
                await UiThread.Run<object>(() =>
                {
                    subscription?.Dispose();
                    return null;
                }).ConfigureAwait(false);
            }
        }

        // ---------- чтение объектов ----------

        /// <summary>Поля объекта, скопированные сразу: контейнеры SDK (в том числе IFile и IFilesSnapshot) живут две минуты.</summary>
        private sealed class Raw
        {
            public Guid Id;
            public string TypeName;
            public string Name;
            public string Additional;
            public string AdditionalKey;
            public List<Guid> Children = new List<Guid>();
            public HashSet<Guid> AllFileIds = new HashSet<Guid>();
            public Guid CurrentFileId;
            public string CurrentFileName;
            public DateTime? SnapshotCreatedUtc;
            public string LastReason;
            public bool IsRemoved;
            public bool IsFrozen;

            public static Raw From(IDataObject obj)
            {
                var raw = new Raw { Id = obj.Id, TypeName = obj.Type?.Name };
                raw.Children.AddRange(obj.Children ?? Enumerable.Empty<Guid>());
                raw.Name = Attribute(obj, NamePrefix) ?? obj.DisplayName;
                raw.Additional = Attribute(obj, AdditionalPrefix);
                raw.AdditionalKey = (obj.Attributes?.Keys.FirstOrDefault(k => k.StartsWith(AdditionalPrefix, StringComparison.OrdinalIgnoreCase)))
                                    ?? obj.Type?.Attributes?.Select(a => a.Name).FirstOrDefault(n => n.StartsWith(AdditionalPrefix, StringComparison.OrdinalIgnoreCase));

                var state = obj.ObjectStateInfo?.State;
                raw.IsRemoved = state == ObjectState.InRecycleBin || state == ObjectState.DeletedPermanently;
                raw.IsFrozen = state == ObjectState.Frozen;

                if (raw.TypeName == ExtensionTypeName)
                {
                    var actual = obj.ActualFileSnapshot;
                    var files = (obj.Files ?? Enumerable.Empty<IFile>()).ToList();
                    var current = files.FirstOrDefault();
                    if (current != null)
                    {
                        raw.CurrentFileId = current.Id;
                        raw.CurrentFileName = current.Name;
                        raw.AllFileIds.Add(current.Id);
                    }
                    if (actual != null)
                    {
                        raw.LastReason = actual.Reason;
                        raw.SnapshotCreatedUtc = actual.Created.Kind == DateTimeKind.Local ? actual.Created.ToUniversalTime() : actual.Created;
                        foreach (var file in actual.Files ?? Enumerable.Empty<IFile>())
                            raw.AllFileIds.Add(file.Id);
                    }
                    foreach (var snapshot in obj.PreviousFileSnapshots ?? Enumerable.Empty<IFilesSnapshot>())
                        foreach (var file in snapshot.Files ?? Enumerable.Empty<IFile>())
                            raw.AllFileIds.Add(file.Id);
                }
                return raw;
            }

            // Имя атрибута в базе - «Extension_name 53522556-…», ищем по префиксу.
            private static string Attribute(IDataObject obj, string prefix)
            {
                foreach (var pair in obj.Attributes ?? new Dictionary<string, object>())
                    if (pair.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && pair.Value is string text && !string.IsNullOrWhiteSpace(text))
                        return text.Trim();
                return null;
            }
        }

        private sealed class Loaded
        {
            public Dictionary<Guid, Raw> Items = new Dictionary<Guid, Raw>();
            public bool TimedOut;
        }

        /// <summary>Одна подписка на пачку объектов: ждём ответа на каждый (объект или «не существует»), не дольше таймаута.</summary>
        private async Task<Loaded> LoadAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        {
            var result = new Loaded();
            if (ids.Count == 0)
                return result;

            var answered = new HashSet<Guid>();
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var observer = new Observer(obj =>
            {
                if (obj.State != DataState.Loaded && obj.State != DataState.NonExistent)
                    return;
                lock (result)
                {
                    if (obj.State == DataState.Loaded)
                        result.Items[obj.Id] = Raw.From(obj);
                    answered.Add(obj.Id);
                    if (answered.Count >= ids.Count)
                        tcs.TrySetResult(true);
                }
            }, error => tcs.TrySetException(error));

            IDisposable subscription = null;
            await UiThread.Run<object>(() =>
            {
                subscription = _repository.SubscribeObjects2(ids.ToArray()).Subscribe(observer);
                return null;
            }).ConfigureAwait(false);

            try
            {
                var finished = await Task.WhenAny(tcs.Task, Task.Delay(LoadTimeout, ct)).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (finished != tcs.Task)
                    result.TimedOut = true;
                else
                    await tcs.Task.ConfigureAwait(false);
            }
            finally
            {
                await UiThread.Run<object>(() =>
                {
                    subscription?.Dispose();
                    return null;
                }).ConfigureAwait(false);
            }

            lock (result)
                return result;
        }

        private sealed class Observer : IObserver<IDataObject>
        {
            private readonly Action<IDataObject> _next;
            private readonly Action<Exception> _error;

            public Observer(Action<IDataObject> next, Action<Exception> error)
            {
                _next = next;
                _error = error;
            }

            public void OnNext(IDataObject value)
            {
                try
                {
                    if (value != null)
                        _next(value);
                }
                catch (Exception ex)
                {
                    _error(ex);
                }
            }

            public void OnError(Exception error) => _error(error);

            public void OnCompleted()
            {
            }
        }
    }

    /// <summary>SDK клиента рассчитан на вызовы из его потока интерфейса: подписки, изменения и чтение текущего пользователя идут через него.</summary>
    internal static class UiThread
    {
        public static Task<T> Run<T>(Func<T> action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
                return Task.FromResult(action());
            return dispatcher.InvokeAsync(action, DispatcherPriority.Normal).Task;
        }
    }
}
