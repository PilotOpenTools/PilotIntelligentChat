using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Ascon.Pilot.SDK;
using PilotIntelligentChat.Core.Pilot;
using NetIntelligentChat.Core.Localization;

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>
    /// Файлы документов. Чтение идёт через <see cref="IFileProvider"/>: поток открывается в потоке интерфейса, читается в фоне
    /// (если поток фонового чтения не принимает, читаем кусками в потоке интерфейса с низким приоритетом, чтобы клиент не замирал).
    /// Загрузка в Pilot идёт через <c>AddFile(path)</c> кусками по объектам, подтверждение сервера ждём по составу файлов объекта.
    /// </summary>
    internal sealed partial class PilotGateway
    {
        private const int ReadBuffer = 1 << 20;
        private const int UploadChunkObjects = 20;
        private const long UploadChunkBytes = 64L * 1024 * 1024;

        private void RequireFiles()
        {
            if (_files == null)
                throw new PilotToolException("Доступ к файлам недоступен в этом клиенте (нет IFileProvider).");
        }

        private static string Hex(byte[] hash) => string.Concat(hash.Select(b => b.ToString("x2")));

        // ---- список файлов ----

        // Исходный файл документа («Добавить исходный файл» в клиенте) — дочерний объект типа File с именем в $Title и одним файлом в составе. Связей у него нет,
        // вкладка «ФАЙЛЫ» показывает именно такие дочерние объекты (проверено на клиенте 26.20), а состав самого документа она не показывает.
        private const string SourceFileType = SystemTypeNames.PROJECT_FILE;
        private const string SourceTitleAttribute = SystemAttributeNames.PROJECT_ITEM_NAME;

        // Тип дочернего объекта берём из TypesByChildren; если клиент его не назвал, смотрим сами объекты, но не больше этого числа на документ.
        private const int SourceProbeChildren = 50;
        private const int SourceMaxPerCall = 500;

        private sealed class SourceChild
        {
            public Guid ParentId;
            public IDataObject Object;
        }

        /// <summary>Исходные файлы документов: их дочерние объекты типа File (не в корзине). Вызывать вне потока интерфейса.</summary>
        private async Task<List<SourceChild>> LoadSourceChildrenAsync(IEnumerable<Guid> parentIds, IDictionary<Guid, IDataObject> loaded)
        {
            var typeId = await OnUi(() =>
            {
                var type = _repository.GetType(SourceFileType);
                return type == null || string.IsNullOrEmpty(type.Name) ? -1 : type.Id;
            }).ConfigureAwait(false);
            if (typeId < 0)
                return new List<SourceChild>();

            var parentOf = new Dictionary<Guid, Guid>();
            await OnUi(() =>
            {
                foreach (var id in parentIds)
                {
                    if (!loaded.TryGetValue(id, out var parent) || parent.State != DataState.Loaded)
                        continue;
                    var probed = 0;
                    foreach (var child in parent.Children)
                    {
                        if (parentOf.Count >= SourceMaxPerCall)
                            break;
                        if (parent.TypesByChildren != null && parent.TypesByChildren.TryGetValue(child, out var childType))
                        {
                            if (childType == typeId)
                                parentOf[child] = id;
                        }
                        else if (probed++ < SourceProbeChildren)
                            parentOf[child] = id;
                    }
                }
                return 0;
            }).ConfigureAwait(false);
            if (parentOf.Count == 0)
                return new List<SourceChild>();

            var children = await LoadManyAsync(parentOf.Keys.ToList()).ConfigureAwait(false);
            return await OnUi(() => parentOf
                .Where(pair => children.TryGetValue(pair.Key, out var c) && c.State == DataState.Loaded && c.Type != null && c.Type.Name == SourceFileType && !InBin(c) && !Gone(c))
                .Select(pair => new SourceChild { ParentId = pair.Value, Object = children[pair.Key] })
                .ToList()).ConfigureAwait(false);
        }

        public async Task<PilotTable> GetFilesTableAsync(Guid[] ids, bool includeSource, CancellationToken cancellation)
        {
            var loaded = await LoadManyAsync(ids).ConfigureAwait(false);
            RequireSomeLoaded(ids, loaded);
            var sources = includeSource ? await LoadSourceChildrenAsync(ids, loaded).ConfigureAwait(false) : new List<SourceChild>();
            return await OnUi(() =>
            {
                var table = new PilotTable { Columns = new[] { "objectId", "object", "fileId", "name", "size", "md5", "modified", "kind", "parentId" } };
                var missing = 0;
                foreach (var id in ids)
                {
                    if (!loaded.TryGetValue(id, out var o) || o.State != DataState.Loaded)
                    {
                        missing++;
                        continue;
                    }
                    foreach (var file in o.Files)
                        table.Rows.Add(new object[] { id.ToString(), o.DisplayName, file.Id.ToString(), file.Name, file.Size, file.Md5 ?? "", PilotTime.Iso(file.Modified), "file", null });
                    // Исходные файлы идут после файлов самого документа: без имени файл берётся первым из своих.
                    foreach (var source in sources.Where(s => s.ParentId == id))
                        foreach (var file in source.Object.Files)
                            table.Rows.Add(new object[]
                            {
                                source.Object.Id.ToString(), o.DisplayName + " (исходный файл)", file.Id.ToString(), file.Name, file.Size, file.Md5 ?? "", PilotTime.Iso(file.Modified), "source", id.ToString(),
                            });
                }
                table.Total = table.Rows.Count;
                if (missing > 0)
                    table.Note = "Не загрузились или недоступны: " + missing + " из " + ids.Length + " объектов.";
                return table;
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// Версии файлов объектов: действующая и прежние (снимки), у каждой время (UTC), автор, причина и файлы. Снимок в SDK живёт две минуты после выдачи,
        /// поэтому читаем его сразу на потоке клиента; сломавшийся снимок пропускаем с пометкой в примечании.
        /// </summary>
        public async Task<PilotTable> GetFileVersionsAsync(Guid[] ids, CancellationToken cancellation)
        {
            var loaded = await LoadManyAsync(ids).ConfigureAwait(false);
            RequireSomeLoaded(ids, loaded);
            return await OnUi(() =>
            {
                var table = new PilotTable { Columns = new[] { "objectId", "object", "version", "created", "by", "reason", "fileId", "name", "size", "md5" } };
                var missing = 0;
                var unreadable = 0;
                var hidden = 0;
                foreach (var id in ids)
                {
                    if (!loaded.TryGetValue(id, out var o) || o.State != DataState.Loaded)
                    {
                        missing++;
                        continue;
                    }

                    var snapshots = new List<KeyValuePair<string, IFilesSnapshot>>();
                    if (o.ActualFileSnapshot != null)
                        snapshots.Add(new KeyValuePair<string, IFilesSnapshot>("current", o.ActualFileSnapshot));
                    foreach (var previous in o.PreviousFileSnapshots ?? new System.Collections.ObjectModel.ReadOnlyCollection<IFilesSnapshot>(new IFilesSnapshot[0]))
                        snapshots.Add(new KeyValuePair<string, IFilesSnapshot>("previous", previous));

                    foreach (var pair in snapshots)
                    {
                        try
                        {
                            var snapshot = pair.Value;
                            var created = PilotTime.Iso(snapshot.Created);
                            var by = snapshot.CreatorId > 0 ? _repository.GetPerson(snapshot.CreatorId)?.DisplayName : null;
                            var reason = snapshot.Reason ?? "";
                            var files = snapshot.Files.ToList();
                            var service = files.RemoveAll(f => IsClientServiceFile(f.Name));
                            hidden += service;
                            if (files.Count == 0)
                                table.Rows.Add(new object[] { id.ToString(), o.DisplayName, pair.Key, created, by, reason, null, null, null, null });
                            foreach (var file in files)
                                table.Rows.Add(new object[] { id.ToString(), o.DisplayName, pair.Key, created, by, reason, file.Id.ToString(), file.Name, file.Size, file.Md5 ?? "" });
                        }
                        catch (Exception ex) when (!(ex is OperationCanceledException))
                        {
                            unreadable++;
                            _log?.Invoke("pilot-versions", new { objectId = id, error = ex.GetType().Name });
                        }
                    }
                }
                table.Total = table.Rows.Count;
                var notes = new List<string>();
                if (missing > 0)
                    notes.Add("Не загрузились или недоступны: " + missing + " из " + ids.Length + " объектов");
                if (unreadable > 0)
                    notes.Add("Не читаются версии: " + unreadable + " (клиент отдаёт снимок ненадолго, повтори вызов)");
                if (hidden > 0)
                    notes.Add("Служебных файлов клиента скрыто: " + hidden);
                table.Note = notes.Count == 0 ? null : string.Join(". ", notes);
                return table;
            }).ConfigureAwait(false);
        }

        /// <summary>Служебный файл самого клиента (в версиях у документа виден «PilotTextLabels», по живой проверке 0.3.1): в списке версий он только мешает.</summary>
        private static bool IsClientServiceFile(string name) =>
            !string.IsNullOrEmpty(name) && name.StartsWith("PilotTextLabels", StringComparison.OrdinalIgnoreCase);

        private async Task<IFile> FindFileAsync(Guid objectId, Guid fileId)
        {
            var obj = await LoadOneAsync(objectId).ConfigureAwait(false);
            var file = await OnUi(() => obj.Files.FirstOrDefault(f => f.Id == fileId)).ConfigureAwait(false);
            if (file == null)
                throw new PilotToolException("У объекта " + objectId + " нет файла " + fileId + ". Список файлов: get_files.");
            return file;
        }

        // ---- чтение файла ----

        /// <summary>Читает файл по кускам и отдаёт каждый кусок получателю. Возвращает число байт.</summary>
        private async Task<long> StreamFileAsync(IFile file, Func<byte[], int, Task> sink, CancellationToken cancellation)
        {
            RequireFiles();
            var stream = await OnUi(() => _files.OpenRead(file)).ConfigureAwait(false);
            try
            {
                var buffer = new byte[ReadBuffer];
                long total = 0;
                var onUi = false;
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int n;
                    if (!onUi)
                    {
                        try
                        {
                            n = await Task.Run(() => stream.Read(buffer, 0, buffer.Length)).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (!(ex is OperationCanceledException))
                        {
                            onUi = true;
                            _log?.Invoke("file-read-on-ui", new { error = ex.GetType().Name });
                            continue;
                        }
                    }
                    else
                    {
                        n = await _ui.InvokeAsync(() => stream.Read(buffer, 0, buffer.Length), DispatcherPriority.Background).Task.ConfigureAwait(false);
                    }

                    if (n <= 0)
                        break;
                    total += n;
                    await sink(buffer, n).ConfigureAwait(false);
                }
                return total;
            }
            catch (IOException ex)
            {
                throw new PilotToolException("Файл «" + file.Name + "» не прочитан: " + ex.Message);
            }
            finally
            {
                try
                {
                    stream.Dispose();
                }
                catch (Exception)
                {
                    // поток уже закрыт клиентом
                }
            }
        }

        public async Task<FileData> ReadFileAsync(Guid objectId, Guid fileId, long maxBytes, CancellationToken cancellation)
        {
            var file = await FindFileAsync(objectId, fileId).ConfigureAwait(false);
            var size = file.Size;
            if (size > maxBytes)
                return new FileData { Name = file.Name, Size = size, TooLarge = true };

            using (var memory = new MemoryStream((int)Math.Min(size, int.MaxValue)))
            {
                await StreamFileAsync(file, (buffer, count) =>
                {
                    memory.Write(buffer, 0, count);
                    return Task.FromResult(0);
                }, cancellation).ConfigureAwait(false);
                return new FileData { Name = file.Name, Size = memory.Length, Bytes = memory.ToArray() };
            }
        }

        public async Task<FileCopyResult> CopyFileToDiskAsync(Guid objectId, Guid fileId, string path, CancellationToken cancellation)
        {
            var file = await FindFileAsync(objectId, fileId).ConfigureAwait(false);
            var temporary = path + ".pilot-part";
            using (var md5 = MD5.Create())
            {
                long written;
                try
                {
                    using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, ReadBuffer, true))
                    {
                        written = await StreamFileAsync(file, async (buffer, count) =>
                        {
                            md5.TransformBlock(buffer, 0, count, null, 0);
                            await output.WriteAsync(buffer, 0, count, cancellation).ConfigureAwait(false);
                        }, cancellation).ConfigureAwait(false);
                    }
                    md5.TransformFinalBlock(new byte[0], 0, 0);
                    if (File.Exists(path))
                        File.Delete(path);
                    File.Move(temporary, path);
                }
                catch (Exception)
                {
                    try
                    {
                        if (File.Exists(temporary))
                            File.Delete(temporary);
                    }
                    catch (IOException)
                    {
                        // временный файл остался: не мешает, имя заканчивается на .pilot-part
                    }
                    throw;
                }
                return new FileCopyResult { Bytes = written, Md5 = Hex(md5.Hash) };
            }
        }

        // ---- загрузка файлов в Pilot ----

        // Версию файлов (CreateFileSnapshot) здесь НЕ создаём. Новый снимок в Pilot пустой: после него AddFile и RemoveFile работают с пустым набором, и все остальные
        // файлы объекта остаются только в прежней версии (живая проверка main e98739d: удаление одного из двух файлов оставило объект без файлов в действующей версии,
        // загрузка третьего оставила только новый). Загрузка и удаление правят действующий набор на месте, как в 0.3.1.

        private sealed class UploadEntry
        {
            public string Path;
            public string FileName;
            public long Size;
            public bool Skip;
            public HashSet<Guid> SameNameBefore = new HashSet<Guid>();
        }

        private sealed class UploadObject
        {
            public Guid Id;
            public string Name;

            public readonly List<UploadEntry> Files = new List<UploadEntry>();
        }

        private sealed class UploadPlan
        {
            public readonly List<UploadObject> Objects = new List<UploadObject>();
        }

        public async Task<WritePlan> PlanUploadFilesAsync(UploadRequest request, CancellationToken cancellation)
        {
            RequireModifier();
            if (request.AsSource)
                return await PlanUploadSourceAsync(request).ConfigureAwait(false);
            var ids = request.Items.Select(i => i.ObjectId).Distinct().ToArray();
            var loaded = await LoadManyAsync(ids).ConfigureAwait(false);

            return await OnUi(() =>
            {
                var plan = new UploadPlan();
                var problems = new List<string>();
                foreach (var id in ids)
                {
                    if (!loaded.TryGetValue(id, out var o) || o.State != DataState.Loaded)
                    {
                        problems.Add(id + ": не загрузился или недоступен");
                        continue;
                    }
                    if (o.Type == null || !o.Type.HasFiles)
                    {
                        problems.Add(Quote(Short(o.DisplayName, 40)) + ": у типа «" + o.Type?.Title + "» нет файлов, загружать некуда");
                        continue;
                    }

                    var target = new UploadObject { Id = id, Name = o.DisplayName };
                    foreach (var item in request.Items.Where(i => i.ObjectId == id))
                    {
                        var entry = new UploadEntry { Path = item.Path, FileName = item.FileName, Size = item.Size };
                        var same = o.Files.Where(f => string.Equals(f.Name, item.FileName, StringComparison.OrdinalIgnoreCase)).ToList();
                        foreach (var f in same)
                            entry.SameNameBefore.Add(f.Id);
                        entry.Skip = same.Count > 0 && !request.AddWhenExists;
                        target.Files.Add(entry);
                    }
                    plan.Objects.Add(target);
                }
                RaiseProblems(problems, ids.Length);

                var toSend = plan.Objects.SelectMany(o => o.Files).Where(f => !f.Skip).ToList();
                var skipped = plan.Objects.SelectMany(o => o.Files).Count(f => f.Skip);
                if (toSend.Count == 0)
                    // Это не ошибка: файлы уже на месте. Карточки нет, модель получает пояснение.
                    return new WritePlan
                    {
                        Title = Loc.F("Upload files to Pilot: {0}", 0),
                        Lines = new string[0],
                        State = plan,
                        NothingToDo = "Ничего не загружено: " + RuPlural.Count(skipped, "файл", "файла", "файлов") + " уже есть у объектов под тем же именем. addWhenExists=true загрузит ещё раз.",
                    };

                var lines = new List<string>
                {
                    "Объектов: " + plan.Objects.Count + ", файлов: " + toSend.Count + " (" + (toSend.Sum(f => f.Size) / 1048576.0).ToString("0.#") + " МБ)",
                };
                if (skipped > 0)
                    lines.Add("Пропущены, такое имя уже есть: " + skipped);
                foreach (var obj in plan.Objects.Where(p => p.Files.Any(f => !f.Skip)).Take(3))
                    lines.Add(Quote(Short(obj.Name, 40)) + ": " + string.Join(", ", obj.Files.Where(f => !f.Skip).Take(3).Select(f => f.FileName)));
                if (plan.Objects.Count > 3)
                    lines.Add("…и ещё " + (plan.Objects.Count - 3) + " объектов");
                return new WritePlan { Title = Loc.F("Upload files to Pilot: {0}", toSend.Count), Lines = lines.ToArray(), State = plan };
            }).ConfigureAwait(false);
        }

        private async Task<WriteOutcome> ApplyUploadAsync(UploadPlan plan)
        {
            var timer = Stopwatch.StartNew();
            var results = new Dictionary<Guid, ChunkResult>();

            foreach (var obj in plan.Objects.Where(o => o.Files.All(f => f.Skip)))
                results[obj.Id] = new ChunkResult { Result = "exists", Message = "такие файлы уже есть, пропущено" };

            var work = plan.Objects.Where(o => o.Files.Any(f => !f.Skip)).ToList();
            var stopped = false;
            foreach (var chunk in UploadChunks(work))
            {
                if (stopped)
                {
                    foreach (var obj in chunk)
                        results[obj.Id] = new ChunkResult { Result = "skipped", Message = "не выполнено: остановлено после отклонения сервером" };
                    continue;
                }

                var ready = new List<UploadObject>();
                foreach (var obj in chunk)
                {
                    var missing = obj.Files.Where(f => !f.Skip && !File.Exists(f.Path)).Select(f => f.FileName).ToList();
                    if (missing.Count > 0)
                        results[obj.Id] = new ChunkResult { Result = "failed", Message = "файла уже нет на диске: " + string.Join(", ", missing) };
                    else
                        ready.Add(obj);
                }
                if (ready.Count == 0)
                    continue;

                await OnUi(() =>
                {
                    Modify(m =>
                    {
                        foreach (var obj in ready)
                        {
                            var builder = m.EditById(obj.Id);
                            foreach (var file in obj.Files.Where(f => !f.Skip))
                                builder.AddFile(file.Path);
                        }
                    });
                    return 0;
                }).ConfigureAwait(false);

                var bytes = ready.Sum(o => o.Files.Where(f => !f.Skip).Sum(f => f.Size));
                var timeout = TimeSpan.FromSeconds(Math.Min(1200, 60 + bytes / 1048576.0 * 5));
                var expected = ready.ToDictionary(o => o.Id);
                var settled = await WaitSettledAsync(ready.Select(o => o.Id).ToArray(), o => UploadArrived(o, expected[o.Id]), timeout).ConfigureAwait(false);
                foreach (var pair in settled)
                {
                    var sent = expected[pair.Key].Files.Count(f => !f.Skip);
                    var skipped = expected[pair.Key].Files.Count(f => f.Skip);
                    if (pair.Value.Result == "ok" && string.IsNullOrEmpty(pair.Value.Message))
                        pair.Value.Message = "загружено " + sent + (skipped > 0 ? ", пропущено " + skipped : "");
                    results[pair.Key] = pair.Value;
                }
                stopped = settled.Values.Any(r => r.Result == "rejected");
            }
            return BulkOutcome(ReportItems(plan.Objects, o => o.Id, o => o.Name), results, timer);
        }

        // ---- загрузка исходных файлов документа ----

        private sealed class SourceUploadItem
        {
            public Guid NewId;
            public Guid ParentId;
            public string ParentName;
            public string Path;
            public string FileName;
            public long Size;
            public bool Skip;
        }

        private sealed class UploadSourcePlan
        {
            public readonly List<SourceUploadItem> Items = new List<SourceUploadItem>();
        }

        /// <summary>
        /// Исходный файл добавляется так же, как делает клиент: новый дочерний объект типа File документа, имя вкладки в $Title, файл в его составе.
        /// Связей не создаём: клиент их тоже не создаёт, а ручное добавление связи в этом клиенте бросает NotSupportedException.
        /// </summary>
        private async Task<WritePlan> PlanUploadSourceAsync(UploadRequest request)
        {
            var ids = request.Items.Select(i => i.ObjectId).Distinct().ToArray();
            var loaded = await LoadManyAsync(ids).ConfigureAwait(false);
            var existing = await LoadSourceChildrenAsync(ids, loaded).ConfigureAwait(false);

            return await OnUi(() =>
            {
                var type = _repository.GetType(SourceFileType);
                if (type == null || string.IsNullOrEmpty(type.Name))
                    throw new PilotToolException("В этой базе нет типа «" + SourceFileType + "»: исходные файлы добавить некуда. Загрузи без as=source.");

                var plan = new UploadSourcePlan();
                var problems = new List<string>();
                foreach (var id in ids)
                {
                    if (!loaded.TryGetValue(id, out var o) || o.State != DataState.Loaded)
                    {
                        problems.Add(id + ": не загрузился или недоступен");
                        continue;
                    }
                    if (o.Type != null && o.Type.Name == SourceFileType)
                    {
                        problems.Add(Quote(Short(o.DisplayName, 40)) + ": это сам исходный файл, их добавляют документу");
                        continue;
                    }

                    var have = existing.Where(s => s.ParentId == id).SelectMany(s => s.Object.Files).Select(f => f.Name).ToList();
                    foreach (var item in request.Items.Where(i => i.ObjectId == id))
                        plan.Items.Add(new SourceUploadItem
                        {
                            NewId = Guid.NewGuid(),
                            ParentId = id,
                            ParentName = o.DisplayName,
                            Path = item.Path,
                            FileName = item.FileName,
                            Size = item.Size,
                            Skip = !request.AddWhenExists && have.Any(n => string.Equals(n, item.FileName, StringComparison.OrdinalIgnoreCase)),
                        });
                }
                RaiseProblems(problems, ids.Length);

                var toSend = plan.Items.Where(i => !i.Skip).ToList();
                var skipped = plan.Items.Count - toSend.Count;
                if (toSend.Count == 0)
                    return new WritePlan
                    {
                        Title = Loc.F("Upload files to Pilot: {0}", 0),
                        Lines = new string[0],
                        State = plan,
                        NothingToDo = "Ничего не загружено: " + RuPlural.Count(skipped, "исходный файл", "исходных файла", "исходных файлов") + " с такими именами у документов уже есть. addWhenExists=true загрузит ещё раз.",
                    };

                var lines = new List<string>
                {
                    "Исходные файлы документов: " + toSend.Select(i => i.ParentId).Distinct().Count() + ", файлов: " + toSend.Count + " (" + (toSend.Sum(f => f.Size) / 1048576.0).ToString("0.#") + " МБ)",
                    "Каждый файл станет дочерним объектом типа «" + SourceFileType + "» документа, как при «Добавить исходный файл» в клиенте; виден на вкладке «ФАЙЛЫ».",
                };
                if (skipped > 0)
                    lines.Add("Пропущены, такое имя уже есть: " + skipped);
                foreach (var group in toSend.GroupBy(i => i.ParentId).Take(3))
                    lines.Add(Quote(Short(group.First().ParentName, 40)) + ": " + string.Join(", ", group.Take(3).Select(f => f.FileName)));
                return new WritePlan { Title = Loc.F("Upload files to Pilot: {0}", toSend.Count), Lines = lines.ToArray(), State = plan };
            }).ConfigureAwait(false);
        }

        private async Task<WriteOutcome> ApplyUploadSourceAsync(UploadSourcePlan plan)
        {
            var timer = Stopwatch.StartNew();
            var results = new Dictionary<Guid, ChunkResult>();
            foreach (var item in plan.Items.Where(i => i.Skip))
                results[item.NewId] = new ChunkResult { Result = "exists", Message = "такой исходный файл уже есть, пропущено" };

            var stopped = false;
            foreach (var chunk in SourceUploadChunks(plan.Items.Where(i => !i.Skip).ToList()))
            {
                if (stopped)
                {
                    foreach (var item in chunk)
                        results[item.NewId] = new ChunkResult { Result = "skipped", Message = "не выполнено: остановлено после отклонения сервером" };
                    continue;
                }

                var ready = new List<SourceUploadItem>();
                foreach (var item in chunk)
                {
                    if (File.Exists(item.Path))
                        ready.Add(item);
                    else
                        results[item.NewId] = new ChunkResult { Result = "failed", Message = "файла уже нет на диске: " + item.FileName };
                }
                if (ready.Count == 0)
                    continue;

                try
                {
                    await OnUi(() =>
                    {
                        Modify(m =>
                        {
                            var type = FindType(SourceFileType);
                            foreach (var item in ready)
                            {
                                var builder = m.CreateById(item.NewId, item.ParentId, type);
                                builder.SetAttribute(SourceTitleAttribute, item.FileName);
                                builder.AddFile(item.Path);
                            }
                        });
                        return 0;
                    }).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    foreach (var item in ready)
                        results[item.NewId] = new ChunkResult { Result = "rejected", Message = "не записан: " + ex.Message };
                    stopped = true;
                    continue;
                }

                var bytes = ready.Sum(i => i.Size);
                var timeout = TimeSpan.FromSeconds(Math.Min(1200, 60 + bytes / 1048576.0 * 5));
                var expected = ready.ToDictionary(i => i.NewId);
                var settled = await WaitSettledAsync(ready.Select(i => i.NewId).ToArray(),
                    o => o.Files.Any(f => string.Equals(f.Name, expected[o.Id].FileName, StringComparison.OrdinalIgnoreCase) && f.Size == expected[o.Id].Size), timeout).ConfigureAwait(false);
                foreach (var pair in settled)
                {
                    if (pair.Value.Result == "ok" && string.IsNullOrEmpty(pair.Value.Message))
                        pair.Value.Message = "добавлен исходный файл";
                    results[pair.Key] = pair.Value;
                }
                stopped = settled.Values.Any(r => r.Result == "rejected");
            }
            return BulkOutcome(ReportItems(plan.Items, i => i.NewId, i => i.ParentName + ": " + i.FileName), results, timer);
        }

        private static IEnumerable<List<SourceUploadItem>> SourceUploadChunks(List<SourceUploadItem> items)
        {
            var current = new List<SourceUploadItem>();
            long bytes = 0;
            foreach (var item in items)
            {
                if (current.Count > 0 && (current.Count >= UploadChunkObjects || bytes + item.Size > UploadChunkBytes))
                {
                    yield return current;
                    current = new List<SourceUploadItem>();
                    bytes = 0;
                }
                current.Add(item);
                bytes += item.Size;
            }
            if (current.Count > 0)
                yield return current;
        }

        // ---- убрать файлы ----

        private sealed class DeleteFilesObject
        {
            public Guid Id;
            public string Name;
            public readonly List<KeyValuePair<Guid, string>> Files = new List<KeyValuePair<Guid, string>>();
        }

        private sealed class DeleteFilesPlan
        {
            public readonly List<DeleteFilesObject> Objects = new List<DeleteFilesObject>();
        }

        public async Task<WritePlan> PlanDeleteFilesAsync(DeleteFilesRequest request, CancellationToken cancellation)
        {
            RequireModifier();
            var ids = request.Items.Select(i => i.ObjectId).Distinct().ToArray();
            var loaded = await LoadManyAsync(ids).ConfigureAwait(false);

            return await OnUi(() =>
            {
                var plan = new DeleteFilesPlan();
                var problems = new List<string>();
                var missingFiles = 0;
                var sourceObjects = 0;
                foreach (var id in ids)
                {
                    if (!loaded.TryGetValue(id, out var o) || o.State != DataState.Loaded)
                    {
                        problems.Add(id + ": не загрузился или недоступен");
                        continue;
                    }
                    if (o.Type != null && o.Type.Name == SourceFileType)
                    {
                        // Как клиент убирает исходный файл (корзина объекта или RemoveFile) и что при этом видно на вкладке «ФАЙЛЫ», на живом клиенте не проверено.
                        sourceObjects++;
                        continue;
                    }

                    var target = new DeleteFilesObject { Id = id, Name = o.DisplayName };
                    foreach (var item in request.Items.Where(i => i.ObjectId == id))
                    {
                        var file = o.Files.FirstOrDefault(f => f.Id == item.FileId);
                        if (file == null)
                            missingFiles++;
                        else
                            target.Files.Add(new KeyValuePair<Guid, string>(file.Id, file.Name));
                    }
                    if (target.Files.Count > 0)
                        plan.Objects.Add(target);
                }
                RaiseProblems(problems, ids.Length);
                if (plan.Objects.Count == 0 && sourceObjects > 0)
                    throw new PilotToolException("Исходные файлы документа (kind=source в get_files) чат пока не убирает: как это делает клиент, на живом клиенте не проверено. Убери их во вкладке «ФАЙЛЫ» клиента.");
                if (plan.Objects.Count == 0)
                    throw new PilotToolException("Удалять нечего: таких файлов у объектов уже нет (get_files покажет текущие; исходные файлы документа, kind=source, чат не убирает).");

                var count = plan.Objects.Sum(o => o.Files.Count);
                var lines = new List<string>
                {
                    "Убрать файлов: " + count + " у объектов: " + plan.Objects.Count + ". Сами объекты остаются.",
                    "Удаление необратимо: версия файлов не создаётся, убранный файл не останется в «Версиях» клиента.",
                };
                if (missingFiles > 0)
                    lines.Add("Не найдены у объекта, пропущены: " + missingFiles);
                if (sourceObjects > 0)
                    lines.Add("Исходные файлы документа (kind=source) чат не убирает, пропущено объектов: " + sourceObjects);
                foreach (var obj in plan.Objects.Take(ExamplesShown))
                    lines.Add(Quote(Short(obj.Name, 40)) + ": " + string.Join(", ", obj.Files.Take(3).Select(f => f.Value)) + (obj.Files.Count > 3 ? " и ещё " + (obj.Files.Count - 3) : ""));
                if (plan.Objects.Count > ExamplesShown)
                    lines.Add("…и ещё " + (plan.Objects.Count - ExamplesShown) + " объектов");
                return new WritePlan { Title = Loc.F("Remove files from Pilot: {0}", count), Lines = lines.ToArray(), State = plan };
            }).ConfigureAwait(false);
        }

        private async Task<WriteOutcome> ApplyDeleteFilesAsync(DeleteFilesPlan plan)
        {
            var timer = Stopwatch.StartNew();
            var results = new Dictionary<Guid, ChunkResult>();
            var stopped = false;
            foreach (var chunk in Chunks(plan.Objects, UploadChunkObjects))
            {
                if (stopped)
                {
                    foreach (var obj in chunk)
                        results[obj.Id] = new ChunkResult { Result = "skipped", Message = "не выполнено: остановлено после отклонения сервером" };
                    continue;
                }

                await OnUi(() =>
                {
                    Modify(m =>
                    {
                        foreach (var obj in chunk)
                        {
                            var builder = m.EditById(obj.Id);
                            foreach (var file in obj.Files)
                                builder.RemoveFile(file.Key);
                        }
                    });
                    return 0;
                }).ConfigureAwait(false);

                var expected = chunk.ToDictionary(o => o.Id);
                var settled = await WaitSettledAsync(chunk.Select(o => o.Id).ToArray(), o => expected[o.Id].Files.All(f => o.Files.All(x => x.Id != f.Key)), goneIsOk: true).ConfigureAwait(false);
                foreach (var pair in settled)
                {
                    if (pair.Value.Result == "ok" && string.IsNullOrEmpty(pair.Value.Message))
                        pair.Value.Message = "убрано файлов: " + expected[pair.Key].Files.Count;
                    results[pair.Key] = pair.Value;
                }
                stopped = settled.Values.Any(r => r.Result == "rejected");
            }
            return BulkOutcome(ReportItems(plan.Objects, o => o.Id, o => o.Name), results, timer);
        }

        /// <summary>Загруженные файлы появились у объекта: для каждого есть файл с тем же именем и размером, которого раньше не было.</summary>
        private static bool UploadArrived(IDataObject o, UploadObject expected) =>
            expected.Files.Where(f => !f.Skip).All(f => o.Files.Any(x =>
                string.Equals(x.Name, f.FileName, StringComparison.OrdinalIgnoreCase) && x.Size == f.Size && !f.SameNameBefore.Contains(x.Id)));

        private static IEnumerable<List<UploadObject>> UploadChunks(List<UploadObject> objects)
        {
            var current = new List<UploadObject>();
            long bytes = 0;
            foreach (var obj in objects)
            {
                var size = obj.Files.Where(f => !f.Skip).Sum(f => f.Size);
                if (current.Count > 0 && (current.Count >= UploadChunkObjects || bytes + size > UploadChunkBytes))
                {
                    yield return current;
                    current = new List<UploadObject>();
                    bytes = 0;
                }
                current.Add(obj);
                bytes += size;
            }
            if (current.Count > 0)
                yield return current;
        }
    }
}
