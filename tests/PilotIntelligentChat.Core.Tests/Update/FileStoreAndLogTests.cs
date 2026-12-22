// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace PilotIntelligentChat.Update.Tests
{
    public class FileStoreAndLogTests
    {
        [Fact]
        public void Store_keeps_values_between_launches()
        {
            using (var dir = new TempDir())
            {
                var path = dir.Combine("data", "update.xml");
                var first = new FileUpdateStore(path, new NullLog())
                {
                    AutoCheck = false,
                    SkippedVersion = new Version(2, 9, 0, 0),
                    NotifiedVersion = new Version(2, 9, 1, 0),
                    NextAutoCheckUtc = new DateTime(2026, 12, 14, 8, 30, 0, DateTimeKind.Utc),
                    Failures = 3,
                };

                var second = new FileUpdateStore(path, new NullLog());
                Assert.False(second.AutoCheck);
                Assert.Equal(new Version(2, 9, 0, 0), second.SkippedVersion);
                Assert.Equal(new Version(2, 9, 1, 0), second.NotifiedVersion);
                Assert.Equal(new DateTime(2026, 12, 14, 8, 30, 0, DateTimeKind.Utc), second.NextAutoCheckUtc);
                Assert.Equal(3, second.Failures);
                Assert.Equal(DateTimeKind.Utc, second.NextAutoCheckUtc.Value.Kind);
            }
        }

        [Fact]
        public void Store_defaults_when_nothing_is_saved()
        {
            using (var dir = new TempDir())
            {
                var store = new FileUpdateStore(dir.Combine("update.xml"), new NullLog());
                Assert.True(store.AutoCheck);
                Assert.Null(store.SkippedVersion);
                Assert.Null(store.NotifiedVersion);
                Assert.Null(store.NextAutoCheckUtc);
                Assert.Equal(0, store.Failures);
            }
        }

        [Fact]
        public void Store_can_clear_nullable_values()
        {
            using (var dir = new TempDir())
            {
                var path = dir.Combine("update.xml");
                var store = new FileUpdateStore(path, new NullLog()) { SkippedVersion = new Version(2, 9, 0, 0), NextAutoCheckUtc = DateTime.UtcNow };
                store.SkippedVersion = null;
                store.NextAutoCheckUtc = null;

                var again = new FileUpdateStore(path, new NullLog());
                Assert.Null(again.SkippedVersion);
                Assert.Null(again.NextAutoCheckUtc);
            }
        }

        [Fact]
        public void Store_survives_a_broken_file_and_says_so()
        {
            using (var dir = new TempDir())
            {
                var path = dir.Combine("update.xml");
                File.WriteAllText(path, "<PilotIntelligentChatUpdate><AutoCheck>да нет</AutoCheck>");
                var log = new NullLog();
                var store = new FileUpdateStore(path, log);
                Assert.True(store.AutoCheck);
                Assert.Contains(log.Lines, l => l.StartsWith("WARN"));
            }
        }

        [Fact]
        public void Store_with_garbage_values_falls_back_to_defaults()
        {
            using (var dir = new TempDir())
            {
                var path = dir.Combine("update.xml");
                File.WriteAllText(path, "<PilotIntelligentChatUpdate><AutoCheck>true</AutoCheck><SkippedVersion>latest</SkippedVersion><NextAutoCheckUtc>завтра</NextAutoCheckUtc></PilotIntelligentChatUpdate>");
                var store = new FileUpdateStore(path, new NullLog());
                Assert.Null(store.SkippedVersion);
                Assert.Null(store.NextAutoCheckUtc);
            }
        }

        [Fact]
        public void Store_that_cannot_write_keeps_values_in_memory()
        {
            using (var dir = new TempDir())
            {
                var blocker = dir.Combine("blocker");
                File.WriteAllText(blocker, "x");
                var log = new NullLog();
                var store = new FileUpdateStore(Path.Combine(blocker, "update.xml"), log) { AutoCheck = false };
                Assert.False(store.AutoCheck);
                Assert.Contains(log.Lines, l => l.StartsWith("WARN"));
            }
        }

        [Fact]
        public void Store_without_path_lives_in_memory()
        {
            var store = new FileUpdateStore(null, new NullLog()) { Failures = 2 };
            Assert.Equal(2, store.Failures);
            store.Failures = -5;
            Assert.Equal(0, store.Failures);
        }

        [Fact]
        public void Store_write_leaves_no_temporary_files()
        {
            using (var dir = new TempDir())
            {
                var store = new FileUpdateStore(dir.Combine("update.xml"), new NullLog());
                for (var i = 0; i < 5; i++)
                    store.Failures = i;
                Assert.Equal(new[] { "update.xml" }, Directory.GetFiles(dir.Path).Select(Path.GetFileName).ToArray());
            }
        }

        [Fact]
        public void Log_appends_lines_with_level_and_exception()
        {
            using (var dir = new TempDir())
            {
                var path = dir.Combine("logs", "update.log");
                var log = new FileUpdateLog(path);
                log.Info("проверка");
                log.Warn("сбой", new IOException("диск"));

                var lines = File.ReadAllLines(path);
                Assert.Equal(2, lines.Length);
                Assert.Contains(" INFO проверка", lines[0]);
                Assert.Contains(" WARN сбой | IOException: диск", lines[1]);
            }
        }

        [Fact]
        public void Log_is_trimmed_and_never_grows_without_bound()
        {
            using (var dir = new TempDir())
            {
                var path = dir.Combine("update.log");
                var log = new FileUpdateLog(path);
                var line = new string('x', 1000);
                for (var i = 0; i < 400; i++)
                    log.Info(line);
                Assert.True(new FileInfo(path).Length < 300 * 1024);
            }
        }

        [Fact]
        public void Log_does_not_throw_when_it_cannot_write()
        {
            using (var dir = new TempDir())
            {
                var blocker = dir.Combine("blocker");
                File.WriteAllText(blocker, "x");
                new FileUpdateLog(Path.Combine(blocker, "update.log")).Info("тихо");
            }
        }
    }
}
