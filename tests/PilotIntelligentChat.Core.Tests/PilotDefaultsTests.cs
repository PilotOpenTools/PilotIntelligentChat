using System.IO;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>Режим при открытии чата в Pilot: «С подтверждением» для нового пользователя, сохранённый выбор не трогается.</summary>
    public sealed class PilotDefaultsTests
    {
        [Fact]
        public void New_user_starts_in_the_mode_with_confirmation()
        {
            using (var dir = new TempDirectory())
            {
                var store = new ChatSettingsStore(Path.Combine(dir.Path, "settings.json"), new Base64Protector(), PilotDefaults.FirstRun);

                var settings = store.Load();

                Assert.Equal(WriteMode.ReadWrite, settings.DefaultWriteMode);
                Assert.False(settings.AllowUnattendedWrites);
            }
        }

        [Fact]
        public void Saved_choice_of_read_only_is_kept()
        {
            using (var dir = new TempDirectory())
            {
                var path = Path.Combine(dir.Path, "settings.json");
                var chosen = new ChatSettings { DefaultWriteMode = WriteMode.ReadOnly };
                new ChatSettingsStore(path, new Base64Protector()).Save(chosen);

                var settings = new ChatSettingsStore(path, new Base64Protector(), PilotDefaults.FirstRun).Load();

                Assert.Equal(WriteMode.ReadOnly, settings.DefaultWriteMode);
            }
        }

        [Fact]
        public void Everything_but_the_mode_stays_as_in_the_common_chat()
        {
            var pilot = PilotDefaults.FirstRun();
            var common = new ChatSettings();

            Assert.Equal(common.Theme, pilot.Theme);
            Assert.Equal(common.Language, pilot.Language);
            Assert.Equal(common.SaveHistory, pilot.SaveHistory);
            Assert.Equal(common.AllowUnattendedWrites, pilot.AllowUnattendedWrites);
        }
    }
}
