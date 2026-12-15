using System;
using System.Collections.Generic;
using System.Linq;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>
    /// Обязательные поля типа замечания. В базах с настроенным типом замечания (например, «Содержание замечания», «ГИП») окно клиента
    /// «Создание замечания», если модуль организации его показывает, открывается с пустыми обязательными полями и «Сохранить» в нём недоступна:
    /// человеку пришлось бы заполнять их руками по каждому замечанию. Поэтому поля проверяются до карточки подтверждения и до записи,
    /// а окно приходит с заполненными полями (само окно чат не создаёт и обойти не может).
    /// </summary>
    public static class RemarkFields
    {
        /// <summary>Атрибуты, которые модуль ставит сам: разметка, её версия, текст замечания.</summary>
        private static readonly HashSet<string> Own = new HashSet<string>(StringComparer.Ordinal) { "markups", "markups_version", "text", "annotation" };

        /// <summary>Типы значений, которые сервер или клиент заполняют сами или которые не обязательно задавать (нумератор, наследуемое, логическое, двоичное).</summary>
        private static readonly HashSet<string> Automatic = new HashSet<string>(StringComparer.Ordinal) { "Numerator", "Inherited", "Boolean", "ByteArray" };

        /// <summary>Атрибут, который модуль ставит сам (разметка, текст): через attributes его не передают.</summary>
        public static bool IsOwn(string name) => Own.Contains(name ?? "");

        /// <summary>Атрибут типа по имени, а если такого имени нет, по заголовку (без учёта регистра).</summary>
        public static AttributeInfo Find(IEnumerable<AttributeInfo> attributes, string key)
        {
            var list = attributes as IList<AttributeInfo> ?? attributes.ToList();
            return list.FirstOrDefault(a => string.Equals(a.Name, key, StringComparison.Ordinal))
                   ?? list.FirstOrDefault(a => string.Equals(a.Title, key, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Поля, которые тип требует и которых нет среди заданных (<paramref name="given"/>: системные имена атрибутов).</summary>
        public static List<AttributeInfo> Missing(IEnumerable<AttributeInfo> attributes, IEnumerable<string> given)
        {
            var have = new HashSet<string>(given, StringComparer.Ordinal);
            return attributes
                .Where(a => a.Obligatory && !a.Service && !Own.Contains(a.Name) && !Automatic.Contains(a.Type ?? "") && !have.Contains(a.Name))
                .ToList();
        }

        /// <summary>Как задавать значение поля данного типа.</summary>
        public static string Hint(string type)
        {
            switch (type)
            {
                case "OrgUnit": return "должность, подразделение или сотрудник по имени (find_org_units, find_people), несколько через «;»";
                case "UserState": return "название состояния (get_workflow_states)";
                case "DateTime": return "дата ГГГГ-ММ-ДД";
                case "Integer": return "целое число";
                case "Double":
                case "Decimal": return "число";
                case "Array": return "значения через «;»";
                case "ElementBook": return "текст, как в справочнике клиента";
                default: return "текст";
            }
        }

        /// <summary>Типы, значение которых модуль умеет записать в замечание.</summary>
        public static bool CanSet(string type) => type == "String" || type == "ElementBook" || type == "Integer" || type == "Double" || type == "Decimal"
                                                  || type == "DateTime" || type == "OrgUnit" || type == "UserState" || type == "Array";

        /// <summary>Ошибка для модели: что за поля, зачем они, что делать. <paramref name="affected"/> замечаний вызова из <paramref name="total"/> без них.</summary>
        public static string MissingMessage(string typeName, IList<AttributeInfo> missing, int affected, int total)
        {
            var fields = string.Join("; ", missing.Take(8).Select(a => a.Name + " («" + a.Title + "», " + Hint(a.Type) + ")"));
            return "У типа замечания " + typeName + " в этой базе есть обязательные поля, которых нет в вызове: " + fields + ". У типа они обязательные: если в клиенте стоит модуль организации с окном «Создание замечания», оно откроется с пустыми полями (кнопка «Сохранить» там недоступна), и человеку пришлось бы заполнять их руками по каждому замечанию, " +
                   "поэтому ничего не отправлено (замечаний без полей: " + affected + " из " + total + "). Спроси пользователя, что указать, и не выдумывай людей, коды и сроки. " +
                   "Потом передай значения в attributes у каждого замечания в items (имя или заголовок поля → значение). Если поле по смыслу совпадает с текстом замечания (например, «Содержание замечания»), подставь тот же текст.";
        }
    }
}
