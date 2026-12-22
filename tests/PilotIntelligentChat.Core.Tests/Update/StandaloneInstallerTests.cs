// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace PilotIntelligentChat.Update.Tests
{
    public class StandaloneInstallerTests
    {
        private static readonly Version V28 = new Version(2, 8, 1, 0);
        private static readonly Version V29 = new Version(2, 9, 0, 0);

        private static string Text(string path) => File.ReadAllText(path, Encoding.UTF8);

        private static (TempDir Dir, string Module, string Work, StandaloneInstaller Installer) Setup(Version installed)
        {
            var dir = new TempDir();
            var module = dir.Combine("Development", "PilotIntelligentChat");
            Directory.CreateDirectory(module);
            File.WriteAllBytes(Path.Combine(module, "PilotIntelligentChat.ext2.dll"), TestData.ModuleDll(installed));
            File.WriteAllText(Path.Combine(module, "Ascon.Pilot.SDK.dll"), "sdk-" + installed);
            var work = dir.Combine("work");
            return (dir, module, work, new StandaloneInstaller(module, work));
        }

        [Fact]
        public void Replaces_files_keeps_old_ones_aside_and_leaves_extra_files_alone()
        {
            var (dir, module, work, installer) = Setup(V28);
            using (dir)
            {
                File.WriteAllText(Path.Combine(module, "user-notes.txt"), "мои заметки");
                var zip = TestData.ModuleZip(V29);

                var replaced = installer.Apply(zip, "PilotIntelligentChat.zip");

                Assert.Equal(2, replaced); // dll модуля и Ascon.Pilot.SDK.dll уже были
                Assert.Equal(0, ModuleVersion.Compare(StandaloneInstaller.InstalledVersion(module), V29));
                Assert.Equal("sdk-" + V29, Text(Path.Combine(module, "Ascon.Pilot.SDK.dll")));
                Assert.Equal("native", Text(Path.Combine(module, "x64", "SQLite.Interop.dll")));
                Assert.Equal("мои заметки", Text(Path.Combine(module, "user-notes.txt")));
                Assert.Equal("sdk-" + V28, Text(Path.Combine(module, "Ascon.Pilot.SDK.dll" + StandaloneInstaller.BackupSuffix)));
                Assert.True(File.Exists(Path.Combine(module, "PilotIntelligentChat.ext2.dll" + StandaloneInstaller.BackupSuffix)));
            }
        }

        [Fact]
        public void Unpacks_outside_the_module_folder_and_removes_staging()
        {
            var (dir, module, work, installer) = Setup(V28);
            using (dir)
            {
                installer.Apply(TestData.ModuleZip(V29), "PilotIntelligentChat.zip");
                // распаковка в Development дала бы Pilot второй модуль; рабочая папка после установки пуста
                Assert.Empty(Directory.GetDirectories(work));
                Assert.Equal(new[] { module }, Directory.GetDirectories(dir.Combine("Development")));
            }
        }

        [Fact]
        public void Backslash_entries_land_in_real_subfolders()
        {
            var (dir, module, _, installer) = Setup(V28);
            using (dir)
            {
                installer.Apply(TestData.ModuleZip(V29), "PilotIntelligentChat.zip");
                Assert.True(File.Exists(Path.Combine(module, "x64", "SQLite.Interop.dll")));
                Assert.DoesNotContain(Directory.GetFiles(module), f => Path.GetFileName(f).Contains("\\"));
            }
        }

        [Fact]
        public void Second_update_before_restart_works_even_when_the_first_backups_are_still_in_use()
        {
            var (dir, module, _, installer) = Setup(V28);
            using (dir)
            {
                installer.Apply(TestData.ModuleZip(V29), "PilotIntelligentChat.zip");

                // клиент ещё не перезапускали: копия *.pic-old занята загруженной сборкой - имитируем открытым файлом
                var locked = Path.Combine(module, "PilotIntelligentChat.ext2.dll" + StandaloneInstaller.BackupSuffix);
                using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var third = new Version(2, 9, 1, 0);
                    installer.Apply(TestData.ModuleZip(third), "PilotIntelligentChat.zip");
                    Assert.Equal(0, ModuleVersion.Compare(StandaloneInstaller.InstalledVersion(module), third));

                    // в Windows занятый файл не удалить, поэтому новая копия получает следующее имя; в Linux занятый файл удаляется
                    if (OperatingSystem.IsWindows())
                        Assert.True(File.Exists(locked + "2"));
                }
            }
        }

        [Fact]
        public void Failure_in_the_middle_rolls_everything_back()
        {
            var (dir, module, _, installer) = Setup(V28);
            using (dir)
            {
                // «x64» - файл, а в архиве x64 - папка: вторая операция упадёт после того, как dll уже заменены
                File.WriteAllText(Path.Combine(module, "x64"), "я файл, а не папка");
                var before = new Dictionary<string, string>();
                foreach (var file in Directory.GetFiles(module))
                    before[Path.GetFileName(file)] = Convert.ToBase64String(File.ReadAllBytes(file));

                var ex = Assert.Throws<IOException>(() => installer.Apply(TestData.ModuleZip(V29), "PilotIntelligentChat.zip"));
                Assert.Contains("Прежняя версия возвращена", ex.Message);

                var after = Directory.GetFiles(module).ToDictionary(f => Path.GetFileName(f), f => Convert.ToBase64String(File.ReadAllBytes(f)));
                Assert.Equal(before.OrderBy(p => p.Key), after.OrderBy(p => p.Key));
                Assert.Equal(0, ModuleVersion.Compare(StandaloneInstaller.InstalledVersion(module), V28));
            }
        }

        [Fact]
        public void Dangerous_archive_is_refused_before_any_file_is_touched()
        {
            var (dir, module, _, installer) = Setup(V28);
            using (dir)
            {
                var zip = TestData.ModuleZip(V29, extra: new Dictionary<string, byte[]> { ["..\\..\\evil.dll"] = new byte[] { 1 } });
                Assert.Throws<InvalidDataException>(() => installer.Apply(zip, "PilotIntelligentChat.zip"));
                Assert.Equal(0, ModuleVersion.Compare(StandaloneInstaller.InstalledVersion(module), V28));
                Assert.False(File.Exists(dir.Combine("evil.dll")));
                Assert.DoesNotContain(Directory.GetFiles(module), f => f.EndsWith(StandaloneInstaller.BackupSuffix));
            }
        }

        [Fact]
        public void Missing_module_folder_is_an_error()
        {
            using (var dir = new TempDir())
            {
                var installer = new StandaloneInstaller(dir.Combine("nope"), dir.Combine("work"));
                Assert.Throws<DirectoryNotFoundException>(() => installer.Apply(TestData.ModuleZip(V29), "PilotIntelligentChat.zip"));
            }
        }

        [Fact]
        public void CleanUp_removes_only_own_backups()
        {
            using (var dir = new TempDir())
            {
                var sub = dir.Combine("x64");
                Directory.CreateDirectory(sub);
                var mine = new[]
                {
                    dir.Combine("a.dll.pic-old"), dir.Combine("a.dll.pic-old2"), Path.Combine(sub, "b.dll.pic-old"),
                };
                var others = new[]
                {
                    dir.Combine("a.dll"), dir.Combine("notes.pic-oldest"), dir.Combine("x.pic-old.txt"), dir.Combine("keep.old"),
                };
                foreach (var path in mine.Concat(others))
                    File.WriteAllText(path, "x");

                Assert.Equal(3, StandaloneInstaller.CleanUp(dir.Path));
                Assert.All(mine, p => Assert.False(File.Exists(p)));
                Assert.All(others, p => Assert.True(File.Exists(p), p));
            }
        }

        [Fact]
        public void CleanUp_on_a_missing_folder_is_harmless()
        {
            Assert.Equal(0, StandaloneInstaller.CleanUp(Path.Combine(Path.GetTempPath(), "plu-no-such-" + Guid.NewGuid().ToString("N"))));
        }

        [Fact]
        public void Installed_version_is_read_from_disk_not_from_the_loaded_module()
        {
            var (dir, module, _, _) = Setup(V29);
            using (dir)
            {
                Assert.Equal(0, ModuleVersion.Compare(StandaloneInstaller.InstalledVersion(module), V29));
            }
        }

        [Fact]
        public void Installed_version_is_null_when_unreadable()
        {
            using (var dir = new TempDir())
            {
                Assert.Null(StandaloneInstaller.InstalledVersion(dir.Path));
                File.WriteAllText(dir.Combine("PilotIntelligentChat.ext2.dll"), "не сборка");
                Assert.Null(StandaloneInstaller.InstalledVersion(dir.Path));
            }
        }

        [Fact]
        public void IsWritable_detects_a_folder_that_can_be_written_and_one_that_cannot()
        {
            using (var dir = new TempDir())
            {
                Assert.True(StandaloneInstaller.IsWritable(dir.Path, out var problem));
                Assert.Null(problem);
                Assert.Empty(Directory.GetFiles(dir.Path));

                Assert.False(StandaloneInstaller.IsWritable(dir.Combine("missing"), out problem));
                Assert.NotNull(problem);
            }
        }
    }
}
