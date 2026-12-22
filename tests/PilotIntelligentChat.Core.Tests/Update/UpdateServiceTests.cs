// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace PilotIntelligentChat.Update.Tests
{
    /// <summary>Сценарии целиком: проверка и установка на поддельных GitHub, сервере Pilot и папке.</summary>
    public sealed class UpdateServiceTests : IDisposable
    {
        private static readonly Version V28 = new Version(2, 8, 1, 0);
        private static readonly DateTime T0 = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);

        private readonly TempDir _dir = new TempDir();
        private readonly Dictionary<string, byte[]> _zips = new Dictionary<string, byte[]>();
        private readonly string _moduleDir;
        private UpdateService _service;

        private string _latestTag = "2.9.0.0";
        private bool _apiDown;

        private FakeServer Server { get; } = new FakeServer();
        private MemoryStore Store { get; } = new MemoryStore();
        private NullLog Log { get; } = new NullLog();
        private FakeHandler Handler { get; set; }
        private DateTime Now { get; set; } = T0;

        /// <summary>Вызывается, когда клиент начал скачивать файл релиза: здесь «кто-то другой» успевает обновить модуль.</summary>
        private Action OnDownload { get; set; }

        public UpdateServiceTests()
        {
            _moduleDir = _dir.Combine("Development", "PilotIntelligentChat");
            Directory.CreateDirectory(_moduleDir);
        }

        public void Dispose() => _dir.Dispose();

        private byte[] ZipFor(string tag)
        {
            if (!_zips.TryGetValue(tag, out var zip))
                _zips[tag] = zip = TestData.ModuleZip(ModuleVersion.TryParse(tag, out var v) ? v : new Version(0, 0));
            return zip;
        }

        private UpdateService Create(InstallKind kind, Version running = null, string disabledReason = null, bool serverModules = true)
        {
            Handler = new FakeHandler(request =>
            {
                if (request.RequestUri.Host == "api.github.com")
                    return _apiDown
                        ? throw new HttpRequestException("нет сети")
                        : Http.Json(TestData.ReleaseJson(_latestTag, ZipFor(_latestTag)), etag: "\"e-" + _latestTag + "\"");
                if (request.RequestUri.AbsolutePath.Contains("/releases/download/"))
                {
                    OnDownload?.Invoke();
                    var tag = request.RequestUri.AbsolutePath.Split('/')[5];
                    return Http.Bytes(ZipFor(tag));
                }
                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
            });

            var http = new HttpClient(Handler);
            var releases = new GitHubReleaseClient(http, _dir.Combine("latest-release.xml"), TestData.Repo, "PilotIntelligentChat.zip", utcNow: () => Now);
            var install = kind == InstallKind.Server
                ? new InstallInfo { Kind = InstallKind.Server, Directory = _dir.Combine("Plugins", Modules.FileId.ToString()), FileId = Modules.FileId }
                : new InstallInfo { Kind = kind, Directory = _moduleDir };
            var env = new UpdateEnvironment
            {
                Running = running ?? V28,
                Install = install,
                WorkRoot = _dir.Combine("work"),
                DisabledReason = disabledReason,
            };
            return _service = new UpdateService(env, releases, new PackageDownloader(http), serverModules ? Server : null,
                new StandaloneInstaller(_moduleDir, env.WorkRoot), Store, Log, () => Now);
        }

        private int ApiCalls => Handler.Requests.Count(r => r.RequestUri.Host == "api.github.com");
        private int Downloads => Handler.Requests.Count(r => r.RequestUri.AbsolutePath.Contains("/releases/download/"));

        // =====================================================================
        // Проверка
        // =====================================================================

        [Fact]
        public async Task Check_server_user_with_right_gets_an_offer()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));

            var status = await service.CheckAsync(false);

            Assert.Equal(UpdateState.Available, status.State);
            Assert.Equal("2.9.0.0", status.Latest.Tag);
            Assert.Equal(1, Server.FindCalls);
        }

        [Fact]
        public async Task Check_does_not_touch_the_server_when_there_is_nothing_newer()
        {
            var service = Create(InstallKind.Server, running: new Version(2, 9, 0, 0));
            var status = await service.CheckAsync(false);
            Assert.Equal(UpdateState.UpToDate, status.State);
            Assert.Equal(0, Server.FindCalls);
        }

        [Fact]
        public async Task Check_user_without_right_is_told_to_ask_an_admin_and_nothing_is_uploaded()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found("2.8.1", canEdit: false));

            var status = await service.CheckAsync(false);
            Assert.Equal(UpdateState.NoRights, status.State);

            var after = await service.InstallAsync(null, null);
            Assert.Equal(UpdateState.NoRights, after.State);
            Assert.Empty(Server.Uploads);
            Assert.Equal(0, Downloads);
        }

        [Fact]
        public async Task Check_sees_that_somebody_already_updated_the_database()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found("2.9.0", fileId: Guid.NewGuid()));

            var status = await service.CheckAsync(false);

            Assert.Equal(UpdateState.RestartRequired, status.State);
            Assert.False(status.CanInstall);
            Assert.Equal(0, Downloads);
        }

        [Fact]
        public async Task Check_server_lookup_that_returns_nothing_is_not_an_offer()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(null); // FindAsync вернёт null
            var status = await service.CheckAsync(false);
            Assert.Equal(UpdateState.Managed, status.State);
        }

        [Fact]
        public async Task Check_without_object_modifier_cannot_install()
        {
            var service = Create(InstallKind.Server, serverModules: false);
            var status = await service.CheckAsync(false);
            Assert.Equal(UpdateState.Managed, status.State);
            Assert.Contains("IObjectModifier", status.Message);
        }

        [Fact]
        public async Task Check_exception_from_server_lookup_becomes_unreachable()
        {
            var service = Create(InstallKind.Server);
            var throwing = new ThrowingServer();
            var env = new UpdateEnvironment { Running = V28, Install = new InstallInfo { Kind = InstallKind.Server, FileId = Modules.FileId, Directory = "/x" }, WorkRoot = _dir.Combine("work") };
            var http = new HttpClient(Handler);
            var withThrowing = new UpdateService(env, new GitHubReleaseClient(http, _dir.Combine("c2.xml"), TestData.Repo, "PilotIntelligentChat.zip", utcNow: () => Now),
                new PackageDownloader(http), throwing, null, Store, Log, () => Now);

            var status = await withThrowing.CheckAsync(false);

            Assert.Equal(UpdateState.CheckFailed, status.State);
            Assert.Contains("сервер не ответил", status.Message);
        }

        private sealed class ThrowingServer : IServerModules
        {
            public string CurrentPersonName => "x";
            public Task<ServerLookup> FindAsync(Guid runningFileId, CancellationToken ct) => throw new TimeoutException("сервер не ответил");
            public Task<ServerModule> UploadAsync(ServerModule current, PackageInfo package, string reason, CancellationToken ct) => throw new InvalidOperationException();
        }

        [Fact]
        public async Task Check_debug_build_never_goes_to_the_network()
        {
            var service = Create(InstallKind.DebugBuild);
            var status = await service.CheckAsync(true);
            Assert.Equal(UpdateState.Managed, status.State);
            Assert.Empty(Handler.Requests);
        }

        [Fact]
        public async Task Check_policy_switch_wins_even_over_a_manual_check()
        {
            var service = Create(InstallKind.Standalone, disabledReason: "отключено переменной PILOTINTELLIGENTCHAT_UPDATE");
            var auto = await service.CheckAsync(false);
            var manual = await service.CheckAsync(true);
            Assert.Equal(UpdateState.Disabled, auto.State);
            Assert.Equal(UpdateState.Disabled, manual.State);
            Assert.Empty(Handler.Requests);
        }

        [Fact]
        public async Task Check_autocheck_off_stops_background_checks_but_not_manual_ones()
        {
            var service = Create(InstallKind.Standalone);
            Store.AutoCheck = false;

            var auto = await service.CheckAsync(false);
            Assert.Equal(UpdateState.Disabled, auto.State);
            Assert.Empty(Handler.Requests);

            var manual = await service.CheckAsync(true);
            Assert.NotEqual(UpdateState.Disabled, manual.State);
            Assert.Equal(1, ApiCalls);
        }

        [Fact]
        public async Task Check_manual_asks_github_even_when_the_cache_is_fresh_background_does_not()
        {
            var service = Create(InstallKind.Server, running: new Version(2, 9, 0, 0));
            await service.CheckAsync(false);
            await service.CheckAsync(false);
            Assert.Equal(1, ApiCalls);
            await service.CheckAsync(true);
            Assert.Equal(2, ApiCalls);
        }

        [Fact]
        public async Task Check_events_go_checking_then_result()
        {
            var service = Create(InstallKind.Server, running: new Version(2, 9, 0, 0));
            var states = new List<UpdateState>();
            service.StatusChanged += s => states.Add(s.State);
            await service.CheckAsync(false);
            Assert.Equal(new[] { UpdateState.Checking, UpdateState.UpToDate }, states);
        }

        [Fact]
        public async Task Check_handler_that_throws_does_not_break_the_service()
        {
            var service = Create(InstallKind.Server, running: new Version(2, 9, 0, 0));
            service.StatusChanged += s => throw new InvalidOperationException("окно закрыто");
            var status = await service.CheckAsync(false);
            Assert.Equal(UpdateState.UpToDate, status.State);
            Assert.Contains(Log.Lines, l => l.Contains("Обработчик состояния"));
        }

        // =====================================================================
        // Отложенные повторы после неудач
        // =====================================================================

        [Fact]
        public async Task Backoff_grows_after_failures_and_blocks_background_checks_only()
        {
            var service = Create(InstallKind.Standalone);
            _apiDown = true;

            var first = await service.CheckAsync(false);
            Assert.Equal(UpdateState.CheckFailed, first.State);
            Assert.Equal(1, Store.Failures);
            Assert.Equal(T0.AddHours(2), Store.NextAutoCheckUtc);

            // следующий запуск Pilot через час: пауза ещё идёт, запросов нет, счётчик не растёт
            Now = T0.AddHours(1);
            var calls = ApiCalls;
            await service.CheckAsync(false);
            Assert.Equal(calls, ApiCalls);
            Assert.Equal(1, Store.Failures);

            // вручную можно в любой момент; неудача продлевает паузу: 2 · 2^1 = 4 часа
            await service.CheckAsync(true);
            Assert.Equal(calls + 1, ApiCalls);
            Assert.Equal(2, Store.Failures);
            Assert.Equal(T0.AddHours(5), Store.NextAutoCheckUtc);

            // пауза прошла: фоновая проверка снова идёт, и пауза становится 8 часов
            Now = T0.AddHours(6);
            await service.CheckAsync(false);
            Assert.Equal(3, Store.Failures);
            Assert.Equal(Now.AddHours(8), Store.NextAutoCheckUtc);
        }

        [Fact]
        public async Task Backoff_is_capped_at_two_days()
        {
            var service = Create(InstallKind.Standalone);
            _apiDown = true;
            for (var i = 0; i < 10; i++)
            {
                Now = Now.AddDays(3);
                await service.CheckAsync(true);
            }
            Assert.Equal(Now.AddHours(48), Store.NextAutoCheckUtc);
        }

        [Fact]
        public async Task Backoff_resets_after_success()
        {
            var service = Create(InstallKind.Standalone);
            _apiDown = true;
            await service.CheckAsync(false);
            Assert.Equal(1, Store.Failures);

            _apiDown = false;
            Now = T0.AddHours(3);
            await service.CheckAsync(false);
            Assert.Equal(0, Store.Failures);
            Assert.Null(Store.NextAutoCheckUtc);
        }

        [Fact]
        public async Task Backoff_state_is_not_extended_by_a_check_that_made_no_request()
        {
            var service = Create(InstallKind.Standalone);
            _apiDown = true;
            await service.CheckAsync(false);
            var next = Store.NextAutoCheckUtc;
            Now = T0.AddMinutes(30);
            await service.CheckAsync(false);
            await service.CheckAsync(false);
            Assert.Equal(next, Store.NextAutoCheckUtc);
            Assert.Equal(1, Store.Failures);
        }

        // =====================================================================
        // Установка на сервер
        // =====================================================================

        [Fact]
        public async Task Install_server_uploads_the_release_file_unchanged_with_a_marked_reason()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found("2.8.1")); // проверка
            await service.CheckAsync(false);
            Server.Lookups.Enqueue(Modules.Found("2.8.1")); // повторное чтение перед скачиванием
            Server.Lookups.Enqueue(Modules.Found("2.8.1")); // повторное чтение перед записью

            var steps = new List<string>();
            var status = await service.InstallAsync(new SyncProgress<string>(steps.Add), null);

            Assert.Equal(UpdateState.RestartRequired, status.State);
            var upload = Assert.Single(Server.Uploads);
            Assert.Equal(ZipFor("2.9.0.0"), upload.Package.Zip);
            Assert.Equal("2.9.0 · PilotOpenTools PilotOpenTools/PilotIntelligentChat 2.9.0.0 · из PilotIntelligentChat, Иванов И.", upload.Reason);
            Assert.Equal(new Version(2, 9, 0, 0), Store.NotifiedVersion);
            Assert.Contains(steps, s => s.Contains("Ещё раз проверяю модуль на сервере"));
            Assert.Contains(steps, s => s.Contains("Загружаю новую версию на сервер"));
            Assert.Contains("перезапуска", status.Message);
        }

        private sealed class SyncProgress<T> : IProgress<T>
        {
            private readonly Action<T> _action;
            public SyncProgress(Action<T> action) => _action = action;
            public void Report(T value) => _action(value);
        }

        [Fact]
        public async Task Install_server_somebody_uploads_while_we_download_so_we_do_not_upload_again()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            await service.CheckAsync(false);

            Server.Lookups.Enqueue(Modules.Found("2.8.1"));                              // перед скачиванием: ещё старая
            OnDownload = () => Server.Lookups.Enqueue(Modules.Found("2.9.0", fileId: Guid.NewGuid())); // пока качаем, коллега загрузил

            var status = await service.InstallAsync(null, null);

            Assert.Equal(1, Downloads);
            Assert.Empty(Server.Uploads);
            Assert.Equal(UpdateState.RestartRequired, status.State);
            Assert.Contains("перезапустите Pilot", status.Message);
            Assert.Null(Store.NotifiedVersion);
        }

        [Fact]
        public async Task Install_server_somebody_uploaded_before_we_even_download_so_nothing_is_downloaded()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            await service.CheckAsync(false);

            // окно открыто давно: пока оно висело, коллега обновил
            Server.Lookups.Enqueue(Modules.Found("2.9.0", fileId: Guid.NewGuid()));
            var status = await service.InstallAsync(null, null);

            Assert.Equal(UpdateState.RestartRequired, status.State);
            Assert.Equal(0, Downloads);
            Assert.Empty(Server.Uploads);
        }

        [Fact]
        public async Task Install_server_right_is_revoked_between_check_and_install()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            await service.CheckAsync(false);

            Server.Lookups.Enqueue(Modules.Found("2.8.1", canEdit: false));
            var status = await service.InstallAsync(null, null);

            Assert.Equal(UpdateState.NoRights, status.State);
            Assert.Equal(0, Downloads);
            Assert.Empty(Server.Uploads);
        }

        [Fact]
        public async Task Install_server_module_is_frozen_while_we_download()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            await service.CheckAsync(false);

            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            OnDownload = () => Server.Lookups.Enqueue(Modules.Found("2.8.1", frozen: true));

            var status = await service.InstallAsync(null, null);
            Assert.Equal(UpdateState.NoRights, status.State);
            Assert.Empty(Server.Uploads);
        }

        [Fact]
        public async Task Install_server_ci_deploys_while_we_download()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            await service.CheckAsync(false);

            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            OnDownload = () => Server.Lookups.Enqueue(Modules.Found("2.8.2", reason: "2.8.2 · release/2.8.2 @ 1a2b3c4d"));

            var status = await service.InstallAsync(null, null);
            Assert.Equal(UpdateState.Managed, status.State);
            Assert.Empty(Server.Uploads);
        }

        [Fact]
        public async Task Install_server_upload_failure_is_reported_and_nothing_is_remembered()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            await service.CheckAsync(false);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            Server.OnUpload = () => throw new IOException("сервер отклонил изменение");

            var status = await service.InstallAsync(null, null);

            Assert.Equal(UpdateState.InstallFailed, status.State);
            Assert.Contains("сервер отклонил изменение", status.Message);
            Assert.Null(Store.NotifiedVersion);
            Assert.Contains(Log.Lines, l => l.StartsWith("WARN"));
        }

        [Fact]
        public async Task Install_server_wrong_checksum_is_refused_before_upload()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            await service.CheckAsync(false);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));

            // файл по ссылке подменили: тот же размер, другое содержимое
            var original = ZipFor("2.9.0.0");
            var tampered = (byte[])original.Clone();
            tampered[tampered.Length / 2] ^= 0xFF;
            OnDownload = () => _zips["2.9.0.0"] = tampered;
            // API уже отдал JSON с суммой настоящего файла (закэширован проверкой)
            var status = await service.InstallAsync(null, null);

            Assert.Equal(UpdateState.InstallFailed, status.State);
            Assert.Contains("Контрольная сумма", status.Message);
            Assert.Empty(Server.Uploads);
        }

        [Fact]
        public async Task Install_server_archive_with_another_version_than_the_tag_is_refused()
        {
            var service = Create(InstallKind.Server);
            // релиз 2.9.0.0 с настоящей версией сборки 2.8.5
            _zips["2.9.0.0"] = TestData.ModuleZip(new Version(2, 8, 5, 0));
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            await service.CheckAsync(false);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));

            var status = await service.InstallAsync(null, null);
            Assert.Equal(UpdateState.InstallFailed, status.State);
            Assert.Contains("обещает", status.Message);
            Assert.Empty(Server.Uploads);
        }

        [Fact]
        public async Task Install_server_rejects_a_release_that_was_not_confirmed()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            await service.CheckAsync(false);
            Assert.Equal("2.9.0.0", service.Status.Latest.Tag);

            _latestTag = "2.9.1.0";
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            await service.InstallAsync(null, null);

            Assert.Equal(UpdateState.InstallFailed, service.Status.State);
            Assert.Empty(Server.Uploads);
        }

        [Fact]
        public async Task Install_server_rejects_replaced_module_with_the_same_version()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found());
            await service.CheckAsync(false);
            var replacement = Modules.Found();
            replacement.Module.ObjectId = Guid.NewGuid();
            OnDownload = () => Server.Lookups.Enqueue(replacement);
            var result = await service.InstallAsync(null, null);
            Assert.Equal(UpdateState.InstallFailed, result.State);
            Assert.Empty(Server.Uploads);
        }

        [Fact]
        public async Task Install_server_two_clicks_at_once_upload_once()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            await service.CheckAsync(false);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));

            var first = service.InstallAsync(null, null);
            var second = service.InstallAsync(null, null);
            await Task.WhenAll(first, second);

            Assert.Single(Server.Uploads);
            Assert.Equal(UpdateState.RestartRequired, (await second).State);
        }

        [Fact]
        public async Task Install_when_nothing_to_install_does_nothing()
        {
            var service = Create(InstallKind.Server, running: new Version(2, 9, 0, 0));
            await service.CheckAsync(false);
            var calls = Handler.Requests.Count;
            var status = await service.InstallAsync(null, null);
            Assert.Equal(UpdateState.UpToDate, status.State);
            Assert.Equal(calls, Handler.Requests.Count);
        }

        [Fact]
        public async Task Install_cancel_restores_previous_state_and_leaves_no_trace()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            await service.CheckAsync(false);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            using (var cts = new CancellationTokenSource())
            {
                OnDownload = cts.Cancel;
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.InstallAsync(null, null, cts.Token));
            }

            Assert.Equal(UpdateState.Available, service.Status.State);
            Assert.Empty(Server.Uploads);
            Assert.Null(Store.NotifiedVersion);
        }

        [Fact]
        public async Task Install_progress_is_reported_during_download()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            await service.CheckAsync(false);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            var values = new List<double>();
            await service.InstallAsync(null, new SyncProgress<double>(values.Add));
            Assert.NotEmpty(values);
            Assert.Equal(1.0, values.Last(), 3);
        }

        // =====================================================================
        // «Пропустить версию»
        // =====================================================================

        [Fact]
        public async Task Skip_hides_the_prompt_but_install_by_hand_still_works()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            await service.CheckAsync(false);

            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            var skipped = await service.SkipLatestAsync();
            Assert.Equal(UpdateState.Skipped, skipped.State);
            Assert.Equal(new Version(2, 9, 0, 0), Store.SkippedVersion);
            Assert.True(skipped.CanInstall);

            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            var installed = await service.InstallAsync(null, null);
            Assert.Equal(UpdateState.RestartRequired, installed.State);
            Assert.Single(Server.Uploads);
        }

        [Fact]
        public async Task Skip_does_not_cover_the_next_release()
        {
            var service = Create(InstallKind.Server);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            await service.CheckAsync(false);
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            await service.SkipLatestAsync();

            _latestTag = "2.9.1.0";
            Server.Lookups.Enqueue(Modules.Found("2.8.1"));
            var status = await service.CheckAsync(true);
            Assert.Equal(UpdateState.Available, status.State);
        }

        // =====================================================================
        // Отдельная папка Development\PilotIntelligentChat
        // =====================================================================

        private void WriteInstalled(Version version)
        {
            File.WriteAllBytes(Path.Combine(_moduleDir, "PilotIntelligentChat.ext2.dll"), TestData.ModuleDll(version));
            File.WriteAllText(Path.Combine(_moduleDir, "Ascon.Pilot.SDK.dll"), "sdk-old");
        }

        [Fact]
        public async Task Standalone_install_replaces_files_and_asks_for_restart()
        {
            WriteInstalled(V28);
            var service = Create(InstallKind.Standalone);
            Assert.Equal(UpdateState.Available, (await service.CheckAsync(false)).State);

            var status = await service.InstallAsync(null, null);

            Assert.Equal(UpdateState.RestartRequired, status.State);
            Assert.Equal(0, ModuleVersion.Compare(StandaloneInstaller.InstalledVersion(_moduleDir), new Version(2, 9, 0, 0)));
            Assert.Equal(new Version(2, 9, 0, 0), Store.NotifiedVersion);
            Assert.Empty(Server.Uploads);

            // следующая проверка в том же запущенном клиенте: файлы уже новые, нужна только перезагрузка
            var again = await service.CheckAsync(true);
            Assert.Equal(UpdateState.RestartRequired, again.State);
        }

        [Fact]
        public async Task Standalone_another_pilot_replaced_the_files_while_we_download()
        {
            WriteInstalled(V28);
            var service = Create(InstallKind.Standalone);
            await service.CheckAsync(false);

            OnDownload = () => WriteInstalled(new Version(2, 9, 0, 0)); // второй клиент Pilot на этом ПК успел раньше

            var status = await service.InstallAsync(null, null);

            Assert.Equal(UpdateState.RestartRequired, status.State);
            Assert.Equal("sdk-old", File.ReadAllText(Path.Combine(_moduleDir, "Ascon.Pilot.SDK.dll"))); // наши файлы поверх не легли
            Assert.DoesNotContain(Directory.GetFiles(_moduleDir, "*", SearchOption.AllDirectories), f => f.EndsWith(StandaloneInstaller.BackupSuffix));
        }

        [Fact]
        public async Task Standalone_bad_archive_leaves_the_old_files_untouched()
        {
            WriteInstalled(V28);
            _zips["2.9.0.0"] = TestData.ModuleZip(new Version(2, 9, 0, 0), extra: new Dictionary<string, byte[]> { ["..\\evil.dll"] = new byte[] { 1 } });
            var service = Create(InstallKind.Standalone);
            await service.CheckAsync(false);

            var status = await service.InstallAsync(null, null);

            Assert.Equal(UpdateState.InstallFailed, status.State);
            Assert.Equal(0, ModuleVersion.Compare(StandaloneInstaller.InstalledVersion(_moduleDir), V28));
            Assert.False(File.Exists(_dir.Combine("Development", "evil.dll")));
        }

        [Fact]
        public async Task Standalone_leaves_backups_that_cleanup_removes_later()
        {
            WriteInstalled(V28);
            var service = Create(InstallKind.Standalone);
            await service.CheckAsync(false);
            await service.InstallAsync(null, null);
            Assert.True(File.Exists(Path.Combine(_moduleDir, "PilotIntelligentChat.ext2.dll" + StandaloneInstaller.BackupSuffix)));

            Assert.True(StandaloneInstaller.CleanUp(_moduleDir) >= 2);
            Assert.DoesNotContain(Directory.GetFiles(_moduleDir, "*", SearchOption.AllDirectories), f => f.EndsWith(StandaloneInstaller.BackupSuffix));
        }

        [Fact]
        public async Task Link_is_never_installed_over()
        {
            WriteInstalled(V28);
            var service = Create(InstallKind.Link);
            var status = await service.CheckAsync(false);
            Assert.Equal(UpdateState.Managed, status.State);
            var after = await service.InstallAsync(null, null);
            Assert.Equal(UpdateState.Managed, after.State);
            Assert.Equal(0, ModuleVersion.Compare(StandaloneInstaller.InstalledVersion(_moduleDir), V28));
            Assert.Equal(0, Downloads);
        }
    }
}
