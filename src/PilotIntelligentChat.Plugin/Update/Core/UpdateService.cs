// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.Threading;
using System.Threading.Tasks;

namespace PilotIntelligentChat.Update
{
    /// <summary>Что известно о запущенном модуле и куда ему писать рабочие файлы.</summary>
    internal sealed class UpdateEnvironment
    {
        public const string Repo = "PilotOpenTools/PilotIntelligentChat";
        public const string AssetName = "PilotIntelligentChat.zip";

        public Version Running { get; set; }
        public InstallInfo Install { get; set; }

        /// <summary>Рабочая папка: временные файлы чтения zip и распаковка (вне папки Development, чтобы Pilot не загрузил лишний модуль).</summary>
        public string WorkRoot { get; set; }

        /// <summary>Не null - обновление выключено политикой (например, переменной окружения), настройкой пользователя не включается.</summary>
        public string DisabledReason { get; set; }
    }

    /// <summary>
    /// Проверка и установка обновлений PilotIntelligentChat. Порядок всегда один: узнать релиз, сверить с тем, что запущено,
    /// и с тем, что уже лежит на сервере или в папке, и только потом - скачать, проверить файл, записать. Перед записью
    /// сервер или папка читаются ещё раз: пока шла загрузка, обновить мог кто-то другой.
    /// </summary>
    internal sealed class UpdateService
    {
        private readonly UpdateEnvironment _env;
        private readonly GitHubReleaseClient _releases;
        private readonly PackageDownloader _downloader;
        private readonly IServerModules _server;
        private readonly StandaloneInstaller _standalone;
        private readonly IUpdateStore _store;
        private readonly IUpdateLog _log;
        private readonly Func<DateTime> _utcNow;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private UpdateStatus _status;

        public UpdateService(UpdateEnvironment env, GitHubReleaseClient releases, PackageDownloader downloader,
            IServerModules server, StandaloneInstaller standalone, IUpdateStore store, IUpdateLog log, Func<DateTime> utcNow = null)
        {
            _env = env;
            _releases = releases;
            _downloader = downloader;
            _server = server;
            _standalone = standalone;
            _store = store;
            _log = log;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _status = UpdateStatus.Of(UpdateState.NotChecked, "Проверка ещё не выполнялась.", env.Running, env.Install);
        }

        public UpdateStatus Status => Volatile.Read(ref _status);

        public Version Running => _env.Running;

        public InstallInfo Install => _env.Install;

        public event Action<UpdateStatus> StatusChanged;

        public IUpdateStore Settings => _store;

        public async Task<UpdateStatus> CheckAsync(bool manual, CancellationToken ct = default(CancellationToken))
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (Status.State == UpdateState.Installing)
                    return Status;
                return await CheckCoreAsync(manual, ct).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<UpdateStatus> CheckCoreAsync(bool manual, CancellationToken ct)
        {
            if (_env.DisabledReason != null)
                return Set(UpdateStatus.Of(UpdateState.Disabled, _env.DisabledReason, _env.Running, _env.Install));
            if (!manual && !_store.AutoCheck)
                return Set(UpdateStatus.Of(UpdateState.Disabled, "Проверка при запуске выключена в настройках. Проверить вручную можно в окне обновлений.", _env.Running, _env.Install));

            var input = new PlanInput { Running = _env.Running, Install = _env.Install, Skipped = _store.SkippedVersion };
            if (_env.Install.Kind == InstallKind.DebugBuild || _env.Install.Kind == InstallKind.Unknown)
                return Set(UpdatePlanner.Plan(input));

            Set(UpdateStatus.Of(UpdateState.Checking, "Проверяю обновления…", _env.Running, _env.Install));
            try
            {
                var allowNetwork = manual || !_store.NextAutoCheckUtc.HasValue || _store.NextAutoCheckUtc.Value <= _utcNow();
                input.Release = await _releases.GetLatestAsync(manual, ct, allowNetwork).ConfigureAwait(false);
                if (allowNetwork)
                    RememberOutcome(input.Release);

                if (input.Release.Release != null && ModuleVersion.Compare(input.Release.Release.Version, _env.Running) > 0)
                    await GatherAsync(input, ct).ConfigureAwait(false);

                var status = UpdatePlanner.Plan(input);
                _log.Info($"Проверка обновлений: {status.State}, запущена {ModuleVersion.Display(_env.Running)}, на GitHub " +
                          (status.Latest != null ? status.Latest.Tag : "нет данных") + ", способ установки " + _env.Install.Kind +
                          (input.Release.Error != null ? ", GitHub: " + input.Release.Error : "") + ".");
                return Set(status);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.Warn("Проверка обновлений не удалась", ex);
                return Set(UpdateStatus.Of(UpdateState.CheckFailed, "Проверка обновлений не удалась: " + ex.Message, _env.Running, _env.Install));
            }
        }

        /// <summary>Читает то, что зависит от способа установки: объект модуля на сервере или файлы в папке.</summary>
        private async Task GatherAsync(PlanInput input, CancellationToken ct)
        {
            if (_env.Install.Kind == InstallKind.Server)
            {
                if (_server == null)
                {
                    input.Server = new ServerLookup { Problem = "клиент не предоставил модулю доступ к изменению объектов (IObjectModifier)" };
                    return;
                }

                try
                {
                    input.Server = await _server.FindAsync(_env.Install.FileId, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
                {
                    _log.Warn("Не удалось прочитать модуль на сервере", ex);
                    input.Server = new ServerLookup { Unreachable = true, Problem = ex.Message };
                }
            }
            else if (_env.Install.Kind == InstallKind.Standalone)
            {
                input.DiskVersion = StandaloneInstaller.InstalledVersion(_env.Install.Directory);
                if (!StandaloneInstaller.IsWritable(_env.Install.Directory, out var problem))
                    input.FolderProblem = problem;
            }
        }

        private void RememberOutcome(ReleaseCheck check)
        {
            try
            {
                if (check.Error != null && !check.FromWebPage)
                {
                    _store.Failures++;
                    var hours = Math.Min(48, 2 * Math.Pow(2, Math.Min(_store.Failures - 1, 5)));
                    _store.NextAutoCheckUtc = _utcNow().AddHours(hours);
                }
                else
                {
                    _store.Failures = 0;
                    _store.NextAutoCheckUtc = null;
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                _log.Warn("Не удалось сохранить состояние проверки обновлений", ex);
            }
        }

        /// <summary>Скачивает, проверяет и устанавливает версию из текущего состояния (<see cref="UpdateStatus.CanInstall"/>).</summary>
        public async Task<UpdateStatus> InstallAsync(IProgress<string> step, IProgress<double> download, CancellationToken ct = default(CancellationToken))
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            var before = Status;
            try
            {
                if (!before.CanInstall)
                    return before;

                Set(UpdateStatus.Of(UpdateState.Installing, "Устанавливаю обновление…", _env.Running, _env.Install));
                step?.Report("Спрашиваю GitHub о последней версии…");
                var first = await PlanFreshAsync(ct).ConfigureAwait(false);
                if (first.State != UpdateState.Available)
                    return Set(first);

                if (_env.Install.Kind == InstallKind.Standalone && StandaloneInstaller.InstalledVersion(_env.Install.Directory) != Running)
                    throw new InvalidOperationException("Установленная сборка изменилась. Перезапустите клиент.");
                if (!SameOffer(before, first))
                    throw new InvalidOperationException("Релиз или объект модуля изменился. Повторите проверку и подтверждение.");
                var release = first.Latest;
                step?.Report($"Скачиваю {release.AssetName} ({ModuleVersion.FormatSize(release.AssetSize)})…");
                var zip = await _downloader.DownloadAsync(release, download, ct).ConfigureAwait(false);

                step?.Report("Проверяю файл…");
                var package = PackageInspector.Inspect(zip, release.AssetName, release.Version, _env.WorkRoot);
                _log.Info($"Файл {release.AssetName} {release.Tag} проверен: sha256 {package.Sha256}, записей {package.Entries}.");

                // пока шла загрузка, модуль на сервере или в папке мог обновить кто-то другой
                step?.Report(_env.Install.Kind == InstallKind.Server ? "Ещё раз проверяю модуль на сервере…" : "Ещё раз проверяю папку модуля…");
                var last = await PlanFreshAsync(ct, release).ConfigureAwait(false);
                if (last.State != UpdateState.Available)
                    return Set(last);

                ct.ThrowIfCancellationRequested();
                if (!SameOffer(before, last))
                    throw new InvalidOperationException("Объект модуля изменился во время загрузки. Проверьте обновления ещё раз.");

                string done;
                if (_env.Install.Kind == InstallKind.Server)
                {
                    var reason = UpdatePlanner.BuildReason(package.Version, release.Tag, UpdateEnvironment.Repo, _server.CurrentPersonName);
                    step?.Report("Загружаю новую версию на сервер…");
                    await _server.UploadAsync(last.Module, package, reason, ct).ConfigureAwait(false);
                    done = $"Версия {ModuleVersion.Display(package.Version)} загружена на сервер. Остальные пользователи получат её при следующем запуске Pilot, " +
                           "у вас она включится после перезапуска. Прежняя версия осталась в истории версий модуля.";
                    _log.Info($"На сервер загружена версия {package.Version}.");
                }
                else
                {
                    step?.Report("Заменяю файлы модуля…");
                    if (StandaloneInstaller.InstalledVersion(_env.Install.Directory) != Running)
                        throw new InvalidOperationException("Установленная сборка изменилась во время загрузки.");
                    var replaced = _standalone.Apply(package.Zip, release.AssetName);
                    done = $"Версия {ModuleVersion.Display(package.Version)} установлена в папку модуля (заменено файлов: {replaced}). Она включится после перезапуска Pilot.";
                    _log.Info($"В папку {_env.Install.Directory} установлена версия {package.Version}, заменено файлов: {replaced}.");
                }

                _store.NotifiedVersion = package.Version;
                var result = UpdateStatus.Of(UpdateState.RestartRequired, done, _env.Running, _env.Install);
                result.Latest = release;
                result.Module = last.Module;
                return Set(result);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Set(before);
                throw;
            }
            catch (Exception ex)
            {
                _log.Warn("Установка обновления не удалась", ex);
                var failed = UpdateStatus.Of(UpdateState.InstallFailed, "Не удалось обновить: " + ex.Message, _env.Running, _env.Install);
                failed.Latest = before.Latest;
                return Set(failed);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Решение по свежим данным: GitHub (если не задан <paramref name="release"/>), модуль на сервере или папка заново.</summary>
        private async Task<UpdateStatus> PlanFreshAsync(CancellationToken ct, ReleaseInfo release = null)
        {
            // «Пропустить» не мешает нажатию «Обновить»
            var input = new PlanInput { Running = _env.Running, Install = _env.Install };
            input.Release = release != null
                ? new ReleaseCheck { Release = release, FetchedUtc = _utcNow() }
                : await _releases.GetLatestAsync(true, ct).ConfigureAwait(false);
            if (input.Release.Release != null && ModuleVersion.Compare(input.Release.Release.Version, _env.Running) > 0)
                await GatherAsync(input, ct).ConfigureAwait(false);
            return UpdatePlanner.Plan(input);
        }

        /// <summary>«Пропустить эту версию»: больше не предлагать именно её (следующая будет предложена).</summary>
        public Task<UpdateStatus> SkipLatestAsync(CancellationToken ct = default(CancellationToken))
        {
            var latest = Status.Latest;
            if (latest != null)
                _store.SkippedVersion = latest.Version;
            return CheckAsync(false, ct);
        }

        internal static bool SameOffer(UpdateStatus a, UpdateStatus b) =>
            a.Latest != null && b.Latest != null && a.Kind == b.Kind &&
            a.Latest.Tag == b.Latest.Tag && a.Latest.Sha256 == b.Latest.Sha256 &&
            a.Latest.AssetSize == b.Latest.AssetSize && a.Latest.AssetUrl == b.Latest.AssetUrl &&
            a.Module?.ObjectId == b.Module?.ObjectId && a.Module?.CurrentFileId == b.Module?.CurrentFileId &&
            a.Module?.DbVersion == b.Module?.DbVersion && a.Module?.SnapshotCreatedUtc == b.Module?.SnapshotCreatedUtc;

        private UpdateStatus Set(UpdateStatus status)
        {
            Interlocked.Exchange(ref _status, status);
            try
            {
                StatusChanged?.Invoke(status);
            }
            catch (Exception ex)
            {
                _log.Warn("Обработчик состояния обновления упал", ex);
            }
            return status;
        }
    }
}
