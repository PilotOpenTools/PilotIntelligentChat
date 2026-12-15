using System.Collections.Generic;
using System.Linq;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>
    /// Живой отказ: в базе tn_2 у doc_issue обязательны «Содержание замечания» и «ГИП». Клиент Pilot после Apply открыл окно «Создание замечания»
    /// и ждал человека, а модуль 32 с ждал сервер и ответил «в очереди отправки клиента». Теперь обязательные поля ищутся до карточки подтверждения.
    /// </summary>
    public sealed class RemarkFieldsTests
    {
        private static AttributeInfo Field(string name, string title, string type, bool obligatory = false, bool service = false) =>
            new AttributeInfo { Name = name, Title = title, Type = type, Obligatory = obligatory, Service = service };

        private static List<AttributeInfo> Tn2Type() => new List<AttributeInfo>
        {
            Field("markups", "Markups", "ByteArray", true, true),
            Field("markups_version", "Markups version", "Array", true, true),
            Field("text", "Issue text", "String"),
            Field("content", "Содержание замечания", "ElementBook", true),
            Field("errorCode", "Код ошибки", "ElementBook"),
            Field("gip", "ГИП (Ответственный за устранение замечания)", "OrgUnit", true),
            Field("deadline", "Deadline", "DateTime"),
        };

        [Fact]
        public void Required_fields_the_call_does_not_give_are_missing()
        {
            var missing = RemarkFields.Missing(Tn2Type(), new string[0]);

            Assert.Equal(new[] { "content", "gip" }, missing.Select(m => m.Name).ToArray());
        }

        [Fact]
        public void Given_fields_are_not_missing()
        {
            var missing = RemarkFields.Missing(Tn2Type(), new[] { "content" });

            Assert.Equal("gip", Assert.Single(missing).Name);
            Assert.Empty(RemarkFields.Missing(Tn2Type(), new[] { "content", "gip" }));
        }

        [Fact]
        public void The_modules_own_service_automatic_and_optional_attributes_never_count()
        {
            var type = new List<AttributeInfo>
            {
                Field("markups", "Markups", "ByteArray", true),
                Field("text", "Текст", "String", true),
                Field("number", "Номер", "Numerator", true),
                Field("inherited", "Из родителя", "Inherited", true),
                Field("flag", "Флаг", "Boolean", true),
                Field("service", "Служебное", "String", true, true),
                Field("optional", "Не обязательно", "String"),
            };

            Assert.Empty(RemarkFields.Missing(type, new string[0]));
        }

        [Fact]
        public void A_type_without_required_fields_asks_for_nothing()
        {
            var plain = new List<AttributeInfo> { Field("text", "Текст", "String"), Field("markups", "Markups", "ByteArray", false, true) };

            Assert.Empty(RemarkFields.Missing(plain, new string[0]));
        }

        [Fact]
        public void A_field_is_found_by_name_first_then_by_title_ignoring_case()
        {
            var type = Tn2Type();

            Assert.Equal("gip", RemarkFields.Find(type, "gip").Name);
            Assert.Equal("content", RemarkFields.Find(type, "содержание ЗАМЕЧАНИЯ").Name);
            Assert.Null(RemarkFields.Find(type, "нет такого"));
        }

        [Fact]
        public void The_modules_own_attributes_are_recognised()
        {
            Assert.True(RemarkFields.IsOwn("text"));
            Assert.True(RemarkFields.IsOwn("markups"));
            Assert.False(RemarkFields.IsOwn("gip"));
        }

        [Fact]
        public void Only_value_types_the_module_can_write_are_settable()
        {
            foreach (var type in new[] { "String", "ElementBook", "Integer", "Double", "Decimal", "DateTime", "OrgUnit", "UserState", "Array" })
                Assert.True(RemarkFields.CanSet(type), type);
            foreach (var type in new[] { "Numerator", "Inherited", "Boolean", "ByteArray" })
                Assert.False(RemarkFields.CanSet(type), type);
        }

        [Fact]
        public void The_message_names_the_fields_says_why_nothing_was_sent_and_tells_to_ask_the_user()
        {
            var missing = RemarkFields.Missing(Tn2Type(), new string[0]);

            var message = RemarkFields.MissingMessage("doc_issue", missing, 5, 5);

            Assert.Contains("doc_issue", message);
            Assert.Contains("content («Содержание замечания»", message);
            Assert.Contains("gip («ГИП (Ответственный за устранение замечания)», должность, подразделение или сотрудник", message);
            Assert.Contains("Создание замечания", message);
            Assert.Contains("ничего не отправлено", message);
            Assert.Contains("Спроси пользователя", message);
            Assert.Contains("attributes", message);
            Assert.Contains("5 из 5", message);
        }
    }
}
