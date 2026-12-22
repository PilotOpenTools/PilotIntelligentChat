// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using Xunit;

namespace PilotIntelligentChat.Update.Tests
{
    public class ModuleVersionTests
    {
        [Theory]
        [InlineData("2.8.1.0", "2.8.1")]
        [InlineData("2.8.1", "2.8.1")]
        [InlineData("v2.8.1.0", "2.8.1")]
        [InlineData("V2.8.1.6", "2.8.1.6")]
        [InlineData(" 2.8 ", "2.8.0")]
        public void Parses_tags_and_displays_without_zero_revision(string text, string expected)
        {
            Assert.True(ModuleVersion.TryParse(text, out var version));
            Assert.Equal(expected, ModuleVersion.Display(version));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("latest")]
        [InlineData("2.9.0-beta")]
        [InlineData("2")]
        [InlineData("1.2.3.4.5")]
        public void Rejects_what_is_not_a_version(string text)
        {
            Assert.False(ModuleVersion.TryParse(text, out var version));
            Assert.Null(version);
        }

        [Fact]
        public void Three_and_four_part_versions_are_equal()
        {
            // в .NET new Version(2,8,1) < new Version(2,8,1,0): без Normalize запущенный 2.8.1.0 "обновился" бы до релиза 2.8.1
            Assert.True(new Version(2, 8, 1) < new Version(2, 8, 1, 0));
            Assert.Equal(0, ModuleVersion.Compare(new Version(2, 8, 1), new Version(2, 8, 1, 0)));
            Assert.Equal(0, ModuleVersion.Compare(new Version(2, 8), new Version(2, 8, 0, 0)));
        }

        [Fact]
        public void Compares_by_every_part()
        {
            Assert.True(ModuleVersion.Compare(new Version(2, 8, 1, 6), new Version(2, 8, 1, 0)) > 0);
            Assert.True(ModuleVersion.Compare(new Version(2, 8, 1, 0), new Version(2, 9, 0, 0)) < 0);
            Assert.True(ModuleVersion.Compare(new Version(2, 10, 0, 0), new Version(2, 9, 0, 0)) > 0);
        }

        [Theory]
        [InlineData("Версия 2.8.1 - Размер 3,3 МБ", "2.8.1")]
        [InlineData("версия 2.8.1.0 - Размер 93 КБ", "2.8.1")]
        [InlineData("Версии 1.4 – 9 КБ", "1.4.0")]
        [InlineData("Версия 2.8.1.6", "2.8.1.6")]
        public void Reads_version_from_additional(string additional, string expected)
        {
            Assert.True(ModuleVersion.TryFromAdditional(additional, out var version));
            Assert.Equal(expected, ModuleVersion.Display(version));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("Размер 3,3 МБ")]
        [InlineData("Версия неизвестна")]
        public void No_version_in_additional(string additional)
        {
            Assert.False(ModuleVersion.TryFromAdditional(additional, out var version));
            Assert.Null(version);
        }

        [Fact]
        public void Builds_additional_like_admin_tools_and_reads_it_back()
        {
            var text = ModuleVersion.BuildAdditional(new Version(2, 9, 0, 0), 3_460_000);
            Assert.Equal("Версия 2.9.0 - Размер 3,3 МБ", text);
            Assert.True(ModuleVersion.TryFromAdditional(text, out var back));
            Assert.Equal(0, ModuleVersion.Compare(back, new Version(2, 9, 0, 0)));
        }

        [Theory]
        [InlineData(1, "1 КБ")]
        [InlineData(95_000, "93 КБ")]
        [InlineData(1_048_576, "1 МБ")]
        [InlineData(1_887_437, "1,8 МБ")]
        public void Formats_size_with_comma_whatever_the_culture(long bytes, string expected)
        {
            var before = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("en-US");
                Assert.Equal(expected, ModuleVersion.FormatSize(bytes));
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
                Assert.Equal(expected, ModuleVersion.FormatSize(bytes));
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = before;
            }
        }
    }
}
