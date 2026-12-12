using System;
using System.Linq;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    public class AskPromptTests
    {
        private static SelectedObject[] Items(params string[] names) => names.Select(n => new SelectedObject { Id = Guid.NewGuid(), Name = n }).ToArray();

        [Fact]
        public void One_object_is_named_and_the_text_waits_for_the_question()
        {
            Assert.Equal("Про выбранный объект «Проекты 2014»: ", AskPrompt.Build(Items("Проекты 2014"), 1));
        }

        [Fact]
        public void Few_objects_are_listed()
        {
            Assert.Equal("Про выбранные объекты «А», «Б»: ", AskPrompt.Build(Items("А", "Б"), 2));
            Assert.Equal("Про выбранные объекты «А», «Б», «В»: ", AskPrompt.Build(Items("А", "Б", "В"), 3));
        }

        [Fact]
        public void Many_objects_are_counted_not_listed()
        {
            Assert.Equal("Про выбранные объекты («А», «Б», «В» и ещё 7): ", AskPrompt.Build(Items("А", "Б", "В", "Г"), 10));
        }

        [Fact]
        public void Total_larger_than_the_list_counts_the_rest()
        {
            Assert.Equal("Про выбранные объекты («А», «Б», «В» и ещё 197): ", AskPrompt.Build(Items("А", "Б", "В"), 200));
        }

        [Fact]
        public void Nothing_selected_gives_no_text()
        {
            Assert.Equal(string.Empty, AskPrompt.Build(Items(), 0));
            Assert.Equal(string.Empty, AskPrompt.Build(null, 0));
        }

        [Fact]
        public void Objects_without_names_are_still_counted()
        {
            Assert.Equal("Про выбранный объект: ", AskPrompt.Build(Items(""), 1));
            Assert.Equal("Про выбранные объекты (5): ", AskPrompt.Build(Items("", ""), 5));
        }

        [Fact]
        public void Long_names_are_clipped_and_line_breaks_removed()
        {
            var text = AskPrompt.Build(Items(new string('я', 100) + "\r\nхвост"), 1);
            Assert.DoesNotContain("\n", text);
            Assert.Equal("Про выбранный объект «" + new string('я', AskPrompt.MaxNameLength - 1) + "…»: ", text);
        }
    }
}
