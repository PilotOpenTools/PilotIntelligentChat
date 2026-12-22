// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Xunit;

namespace PilotIntelligentChat.Update.Tests
{
    public class FileUtilTests
    {
        private static bool OnWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        [Fact]
        public void Atomic_write_replaces_the_file_and_leaves_no_temporary_files()
        {
            using (var dir = new TempDir())
            {
                var path = dir.Combine("update.xml");
                FileUtil.WriteAllTextAtomic(path, "one");
                FileUtil.WriteAllTextAtomic(path, "two");

                Assert.Equal("two", File.ReadAllText(path));
                Assert.Single(Directory.GetFiles(dir.Path));
            }
        }

        [Fact]
        public void Atomic_write_waits_for_a_neighbour_client_that_still_reads_the_file()
        {
            using (var dir = new TempDir())
            {
                var path = dir.Combine("update.xml");
                File.WriteAllText(path, "old");

                // На Windows читатель без FileShare.Delete не даёт подменить файл: запись должна дождаться, а не упасть.
                var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var release = new Thread(() => { Thread.Sleep(120); reader.Dispose(); });
                release.Start();

                FileUtil.WriteAllTextAtomic(path, "new");
                release.Join();

                Assert.Equal("new", File.ReadAllText(path));
                Assert.Single(Directory.GetFiles(dir.Path));
            }
        }

        [Fact]
        public void Atomic_write_gives_up_and_cleans_up_when_the_file_stays_locked()
        {
            if (!OnWindows)
                return; // на Unix блокировок на подмену нет

            using (var dir = new TempDir())
            {
                var path = dir.Combine("update.xml");
                File.WriteAllText(path, "old");

                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Assert.ThrowsAny<IOException>(() => FileUtil.WriteAllTextAtomic(path, "new"));
                }

                Assert.Equal("old", File.ReadAllText(path));
                Assert.Single(Directory.GetFiles(dir.Path));
            }
        }

        [Fact]
        public void Shared_read_does_not_block_a_neighbour_that_replaces_the_file()
        {
            using (var dir = new TempDir())
            {
                var path = dir.Combine("update.xml");
                File.WriteAllText(path, "text", new UTF8Encoding(false));

                Assert.Equal("text", FileUtil.ReadAllTextShared(path));

                // Читатель закрыт, и всё же проверим, что файл читается и пока его держит писатель.
                using (var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    Assert.Equal("text", FileUtil.ReadAllTextShared(path));
            }
        }

        [Fact]
        public void Disk_case_leaves_missing_relative_and_empty_paths_alone()
        {
            using (var dir = new TempDir())
            {
                var missing = dir.Combine("Нет", "такой");
                Assert.Equal(missing, FileUtil.WithDiskCase(missing));
                Assert.Equal("relative" + Path.DirectorySeparatorChar + "path", FileUtil.WithDiskCase("relative" + Path.DirectorySeparatorChar + "path"));
                Assert.Null(FileUtil.WithDiskCase(null));
                Assert.Equal("", FileUtil.WithDiskCase(""));
            }
        }

        [Fact]
        public void Disk_case_keeps_the_case_of_an_existing_path()
        {
            using (var dir = new TempDir())
            {
                var folder = dir.Combine("MixedCase", "Inner");
                Directory.CreateDirectory(folder);

                Assert.Equal(folder, FileUtil.WithDiskCase(folder));
            }
        }

        [Fact]
        public void Disk_case_restores_the_case_that_a_loader_wrote_in_capitals()
        {
            if (!OnWindows)
                return; // на Unix регистр значим, другого регистра существующего пути не бывает

            using (var dir = new TempDir())
            {
                var folder = dir.Combine("MixedCase", "Inner");
                Directory.CreateDirectory(folder);

                var shouted = dir.Combine("MIXEDCASE", "INNER");

                Assert.Equal(folder, FileUtil.WithDiskCase(shouted));
            }
        }

        [Fact]
        public void Unwritable_folder_message_is_short_and_has_no_path_twice()
        {
            using (var dir = new TempDir())
            {
                var missing = dir.Combine("missing");
                Assert.False(StandaloneInstaller.IsWritable(missing, out var problem));
                Assert.DoesNotContain(".pic-write-", problem);
                Assert.DoesNotContain(missing, problem);
            }
        }
    }
}
