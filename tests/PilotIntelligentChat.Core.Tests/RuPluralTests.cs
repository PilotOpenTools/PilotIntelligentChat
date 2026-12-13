using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    public sealed class RuPluralTests
    {
        [Theory]
        [InlineData(0, "файлов")]
        [InlineData(1, "файл")]
        [InlineData(2, "файла")]
        [InlineData(4, "файла")]
        [InlineData(5, "файлов")]
        [InlineData(11, "файлов")]
        [InlineData(12, "файлов")]
        [InlineData(14, "файлов")]
        [InlineData(21, "файл")]
        [InlineData(22, "файла")]
        [InlineData(25, "файлов")]
        [InlineData(101, "файл")]
        [InlineData(111, "файлов")]
        public void The_form_follows_the_russian_rule(long count, string expected)
        {
            Assert.Equal(expected, RuPlural.Form(count, "файл", "файла", "файлов"));
        }

        [Fact]
        public void Count_puts_the_number_before_the_word()
        {
            Assert.Equal("1 объект", RuPlural.Count(1, "объект", "объекта", "объектов"));
            Assert.Equal("3 объекта", RuPlural.Count(3, "объект", "объекта", "объектов"));
        }
    }
}
