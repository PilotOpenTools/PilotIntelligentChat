using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    public class PilotThemeTests
    {
        [Theory]
        [InlineData("Sith", true)]
        [InlineData("sith", true)]
        [InlineData("Jedi", false)]
        [InlineData("JEDI", false)]
        public void Pilot_theme_names_map_to_dark_and_light(string name, bool dark)
        {
            Assert.Equal(dark, PilotThemeNames.IsDark(name));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("Droid")]
        public void Unknown_theme_names_leave_the_choice_to_windows(string name)
        {
            Assert.Null(PilotThemeNames.IsDark(name));
        }
    }
}
