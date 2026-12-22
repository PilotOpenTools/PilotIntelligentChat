// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using Xunit;

namespace PilotIntelligentChat.Update.Tests
{
    public class UpdatePlannerTests
    {
        private static readonly Version V28 = new Version(2, 8, 1, 0);
        private static readonly Version V29 = new Version(2, 9, 0, 0);

        private static readonly InstallInfo Server = new InstallInfo { Kind = InstallKind.Server, Directory = "/p/Plugins/x", FileId = Modules.FileId };
        private static readonly InstallInfo Standalone = new InstallInfo { Kind = InstallKind.Standalone, Directory = "/u/Development/PilotIntelligentChat" };

        private static ReleaseCheck Release(string tag = "2.9.0.0", bool withDigest = true) =>
            new ReleaseCheck { Release = ReleaseParser.Parse(TestData.ReleaseJson(tag, withDigest: withDigest), TestData.Repo, "PilotIntelligentChat.zip"), FetchedUtc = new DateTime(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc) };

        private static PlanInput Input(InstallInfo install, Version running = null, ReleaseCheck release = null, ServerLookup server = null,
            Version disk = null, string folderProblem = null, Version skipped = null) =>
            new PlanInput { Install = install, Running = running ?? V28, Release = release ?? Release(), Server = server, DiskVersion = disk, FolderProblem = folderProblem, Skipped = skipped };

        private static UpdateStatus Plan(PlanInput input) => UpdatePlanner.Plan(input);

        // ---------- общие случаи ----------

        [Fact]
        public void Debug_build_is_never_updated()
        {
            var status = Plan(Input(new InstallInfo { Kind = InstallKind.DebugBuild, Directory = "/d" }));
            Assert.Equal(UpdateState.Managed, status.State);
            Assert.False(status.CanInstall);
        }

        [Fact]
        public void Unknown_location_is_never_updated_and_names_the_path()
        {
            var status = Plan(Input(new InstallInfo { Kind = InstallKind.Unknown, Directory = "/somewhere" }));
            Assert.Equal(UpdateState.Managed, status.State);
            Assert.Contains("/somewhere", status.Message);
        }

        [Fact]
        public void No_release_info_is_a_failed_check_with_the_reason()
        {
            var status = Plan(Input(Server, release: new ReleaseCheck { Error = "нет сети" }));
            Assert.Equal(UpdateState.CheckFailed, status.State);
            Assert.Contains("нет сети", status.Message);
        }

        [Fact]
        public void Same_version_is_up_to_date_even_when_written_with_three_numbers()
        {
            var status = Plan(Input(Server, running: new Version(2, 9, 0), release: Release("2.9.0.0")));
            Assert.Equal(UpdateState.UpToDate, status.State);
        }

        [Fact]
        public void Newer_dev_build_than_release_is_not_downgraded()
        {
            // запущена сборка 2.8.1.6 (так выглядела разработка до релиза 2.9.0.0), последний релиз 2.8.1.0
            var status = Plan(Input(Standalone, running: new Version(2, 8, 1, 6), release: Release("2.8.1.0")));
            Assert.Equal(UpdateState.UpToDate, status.State);
            Assert.Contains("новее", status.Message);
        }

        [Fact]
        public void Launcher_link_is_left_to_the_launcher()
        {
            var status = Plan(Input(new InstallInfo { Kind = InstallKind.Link, Directory = "/u/Development/PilotIntelligentChat" }));
            Assert.Equal(UpdateState.Managed, status.State);
            Assert.Contains("лаунчер", status.Message);
        }

        [Fact]
        public void Status_carries_release_running_version_and_kind()
        {
            var status = Plan(Input(Standalone, disk: V28));
            Assert.Equal("2.9.0.0", status.Latest.Tag);
            Assert.Equal(V28, status.Running);
            Assert.Equal(InstallKind.Standalone, status.Kind);
            Assert.Equal(new DateTime(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc), status.CheckedUtc);
        }

        // ---------- модуль на сервере: право обновлять ----------

        [Fact]
        public void Server_user_who_can_edit_may_install()
        {
            var status = Plan(Input(Server, server: Modules.Found("2.8.1")));
            Assert.Equal(UpdateState.Available, status.State);
            Assert.True(status.CanInstall);
            Assert.NotNull(status.Module);
        }

        [Fact]
        public void Server_user_without_edit_right_cannot_install_and_is_told_why()
        {
            var status = Plan(Input(Server, server: Modules.Found("2.8.1", canEdit: false)));
            Assert.Equal(UpdateState.NoRights, status.State);
            Assert.False(status.CanInstall);
            Assert.Contains("администратор", status.Message);
            Assert.Contains("нет права на изменение", status.Message);
        }

        [Fact]
        public void Server_user_without_access_to_the_extensions_folder_cannot_install()
        {
            var status = Plan(Input(Server, server: new ServerLookup { NoAccess = true, Problem = "у вас нет доступа к папке расширений" }));
            Assert.Equal(UpdateState.NoRights, status.State);
            Assert.False(status.CanInstall);
        }

        [Fact]
        public void Frozen_module_cannot_be_updated()
        {
            var status = Plan(Input(Server, server: Modules.Found("2.8.1", frozen: true)));
            Assert.Equal(UpdateState.NoRights, status.State);
            Assert.Contains("заморожен", status.Message);
        }

        [Fact]
        public void Module_in_recycle_bin_is_left_alone()
        {
            var status = Plan(Input(Server, server: Modules.Found("2.8.1", removed: true)));
            Assert.Equal(UpdateState.Managed, status.State);
            Assert.Contains("корзин", status.Message);
        }

        [Fact]
        public void Rights_are_checked_before_offering_even_when_the_release_has_no_checksum()
        {
            var status = Plan(Input(Server, release: Release(withDigest: false), server: Modules.Found("2.8.1", canEdit: false)));
            Assert.Equal(UpdateState.NoRights, status.State);
        }

        // ---------- модуль на сервере: уже обновили в БД ----------

        [Fact]
        public void Somebody_already_uploaded_the_release_version_so_we_only_ask_for_restart()
        {
            // запущена 2.8.1 (клиент работает со старым модулем до перезапуска), в БД уже 2.9.0
            var status = Plan(Input(Server, server: Modules.Found("2.9.0", fileId: Guid.NewGuid())));
            Assert.Equal(UpdateState.RestartRequired, status.State);
            Assert.False(status.CanInstall);
            Assert.Contains("перезапустите Pilot", status.Message);
        }

        [Fact]
        public void Database_version_written_with_four_numbers_counts_the_same()
        {
            var status = Plan(Input(Server, server: Modules.Found("2.9.0.0")));
            Assert.Equal(UpdateState.RestartRequired, status.State);
        }

        [Fact]
        public void Database_version_newer_than_release_is_not_overwritten()
        {
            var status = Plan(Input(Server, server: Modules.Found("3.0.0")));
            Assert.Equal(UpdateState.RestartRequired, status.State);
            Assert.False(status.CanInstall);
        }

        [Fact]
        public void Already_uploaded_wins_over_missing_edit_right()
        {
            // тому, у кого нет права, незачем объяснять «обратитесь к администратору», когда на сервере уже новая версия
            var status = Plan(Input(Server, server: Modules.Found("2.9.0", canEdit: false)));
            Assert.Equal(UpdateState.RestartRequired, status.State);
        }

        [Fact]
        public void Unreadable_database_version_with_a_different_file_means_somebody_replaced_it()
        {
            var status = Plan(Input(Server, server: Modules.Found(null, fileId: Guid.NewGuid())));
            Assert.Equal(UpdateState.RestartRequired, status.State);
        }

        [Fact]
        public void Unreadable_database_version_with_the_same_file_can_still_be_updated()
        {
            var status = Plan(Input(Server, server: Modules.Found(null)));
            Assert.Equal(UpdateState.Available, status.State);
        }

        [Fact]
        public void Older_database_version_than_running_still_offers_the_update()
        {
            // у пользователя запущен dev-билд 2.8.1.6, на сервере 2.8.0: релиз 2.9.0 новее обоих
            var status = Plan(Input(Server, running: new Version(2, 8, 1, 6), server: Modules.Found("2.8.0")));
            Assert.Equal(UpdateState.Available, status.State);
        }

        // ---------- модуль на сервере: чужая выкладка ----------

        [Theory]
        [InlineData("2.8.1 · release/2.8.1 @ 1a2b3c4d")]
        [InlineData("deploy @1a2b3c4d5e6f")]
        [InlineData("CI build @ 0123456789abcdef0123456789abcdef01234567")]
        public void Version_deployed_by_ci_is_not_replaced_from_github(string reason)
        {
            var status = Plan(Input(Server, server: Modules.Found("2.8.1", reason: reason)));
            Assert.Equal(UpdateState.Managed, status.State);
            Assert.Contains("CI", status.Message);
        }

        [Theory]
        [InlineData("2.8.1 · PilotOpenTools PilotOpenTools/PilotIntelligentChat 2.8.1.0 · из админки, Иванов @ 1a2b3c4d")]
        [InlineData("2.8.1 · pilotopentools PilotOpenTools/PilotIntelligentChat 2.8.1.0 · из PilotIntelligentChat, Петров")]
        [InlineData("Обновление вручную")]
        [InlineData("")]
        [InlineData(null)]
        public void Versions_from_our_channels_or_by_hand_are_updatable(string reason)
        {
            var status = Plan(Input(Server, server: Modules.Found("2.8.1", reason: reason)));
            Assert.Equal(UpdateState.Available, status.State);
        }

        [Theory]
        [InlineData("abc @ 1a2b3c4d", true)]
        [InlineData("abc @ 1a2b3c", false)]            // короче 7 символов
        [InlineData("email me@example.com", false)]     // не хеш коммита
        [InlineData("PilotOpenTools @ 1a2b3c4d", false)]
        [InlineData(null, false)]
        [InlineData("", false)]
        public void Ci_marker_detection(string reason, bool expected)
        {
            Assert.Equal(expected, UpdatePlanner.IsDeployedByCi(reason));
        }

        // ---------- модуль на сервере: не нашли, не прочитали ----------

        [Fact]
        public void Missing_lookup_is_not_an_install_offer()
        {
            var status = Plan(Input(Server, server: null));
            Assert.Equal(UpdateState.Managed, status.State);
            Assert.False(status.CanInstall);
        }

        [Fact]
        public void Module_not_found_is_explained()
        {
            var status = Plan(Input(Server, server: new ServerLookup { Problem = "на сервере 2 модуля PilotIntelligentChat" }));
            Assert.Equal(UpdateState.Managed, status.State);
            Assert.Contains("2 модуля", status.Message);
        }

        [Fact]
        public void Unreachable_server_is_a_failed_check_not_a_verdict_about_the_module()
        {
            var status = Plan(Input(Server, server: new ServerLookup { Unreachable = true, Problem = "таймаут" }));
            Assert.Equal(UpdateState.CheckFailed, status.State);
        }

        [Fact]
        public void Release_without_checksum_is_info_only_for_the_server_too()
        {
            var status = Plan(Input(Server, release: Release(withDigest: false), server: Modules.Found("2.8.1")));
            Assert.Equal(UpdateState.InfoOnly, status.State);
            Assert.False(status.CanInstall);
            Assert.Contains("контрольную сумму", status.Message);
        }

        // ---------- отдельная папка ----------

        [Fact]
        public void Standalone_with_writable_folder_may_install()
        {
            var status = Plan(Input(Standalone, disk: V28));
            Assert.Equal(UpdateState.Available, status.State);
        }

        [Fact]
        public void Standalone_where_newer_files_are_already_on_disk_needs_a_restart()
        {
            // два клиента Pilot на одном ПК: один уже заменил файлы
            var status = Plan(Input(Standalone, disk: V29));
            Assert.Equal(UpdateState.RestartRequired, status.State);
            Assert.False(status.CanInstall);
        }

        [Fact]
        public void Standalone_read_only_folder_is_no_rights()
        {
            var status = Plan(Input(Standalone, disk: V28, folderProblem: "Access to the path is denied."));
            Assert.Equal(UpdateState.NoRights, status.State);
            Assert.Contains("/u/Development/PilotIntelligentChat", status.Message);
        }

        [Fact]
        public void Standalone_without_checksum_is_info_only()
        {
            var status = Plan(Input(Standalone, release: Release(withDigest: false), disk: V28));
            Assert.Equal(UpdateState.InfoOnly, status.State);
        }

        [Fact]
        public void Standalone_unreadable_disk_version_still_allows_install()
        {
            var status = Plan(Input(Standalone, disk: null));
            Assert.Equal(UpdateState.Available, status.State);
        }

        // ---------- «пропустить версию» ----------

        [Fact]
        public void Skipped_version_is_marked_but_can_still_be_installed_by_hand()
        {
            var status = Plan(Input(Server, server: Modules.Found("2.8.1"), skipped: V29));
            Assert.Equal(UpdateState.Skipped, status.State);
            Assert.True(status.CanInstall);
        }

        [Fact]
        public void Skipping_an_older_version_does_not_hide_a_newer_one()
        {
            var status = Plan(Input(Server, server: Modules.Found("2.8.1"), skipped: new Version(2, 8, 5, 0)));
            Assert.Equal(UpdateState.Available, status.State);
        }

        [Fact]
        public void Skip_does_not_turn_a_restart_hint_into_something_else()
        {
            var status = Plan(Input(Server, server: Modules.Found("2.9.0"), skipped: V29));
            Assert.Equal(UpdateState.RestartRequired, status.State);
        }

        // ---------- причина снимка ----------

        [Fact]
        public void Reason_follows_the_admin_tool_format_and_carries_the_marker()
        {
            var reason = UpdatePlanner.BuildReason(V29, "2.9.0.0", TestData.Repo, "Иванов И.");
            Assert.Equal("2.9.0 · PilotOpenTools PilotOpenTools/PilotIntelligentChat 2.9.0.0 · из PilotIntelligentChat, Иванов И.", reason);
            Assert.False(UpdatePlanner.IsDeployedByCi(reason));
            Assert.Contains(UpdatePlanner.ReasonMarker, reason);
        }

        [Fact]
        public void Reason_without_person_has_no_dangling_comma()
        {
            Assert.EndsWith("из PilotIntelligentChat", UpdatePlanner.BuildReason(V29, "2.9.0.0", TestData.Repo, "  "));
            Assert.EndsWith("из PilotIntelligentChat", UpdatePlanner.BuildReason(V29, "2.9.0.0", TestData.Repo, null));
        }
    }
}
