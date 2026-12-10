using System.Collections.Generic;
using System.Linq;
using NetIntelligentChat.Core.Host;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>Группы инструментов Pilot: каждая включается своим флажком в настройках чата (вкладка «Доступ»).</summary>
    public static class PilotToolGroups
    {
        /// <summary>Поиск и чтение объектов, структура, люди, история, права, связи, сравнение.</summary>
        public const string Read = "read";

        /// <summary>Изменение и создание объектов (только когда включён режим записи, каждое изменение по карточке).</summary>
        public const string Edit = "edit";

        /// <summary>Файлы документов: список, дубли, текст, таблицы, скачать и загрузить пачкой.</summary>
        public const string Files = "files";

        /// <summary>Страницы документов картинками и замечания к ним: читать, искать, рисовать (рисование только в режиме записи, по карточке).</summary>
        public const string Remarks = "remarks";

        public static IReadOnlyList<ChatToolGroup> Declared { get; } = new[]
        {
            new ChatToolGroup(Read, "Читать данные Pilot: поиск, структура, история, права",
                "Поиск с условиями, обход дерева, люди и должности, история и права объектов, сравнение. Только чтение.", true),
            new ChatToolGroup(Files, "Файлы документов: дубли, текст, таблицы, скачать и загрузить",
                "Тексты документов и таблицы уходят модели выбранного провайдера. Скачивание и загрузка работают только в папках, разрешённых ниже в разделе «Файлы»; загрузка в Pilot подтверждается карточкой.", true),
            new ChatToolGroup(Remarks, "Страницы и замечания: картинки страниц, чтение и рисование замечаний",
                "Картинку страницы видит только модель с поддержкой изображений; страница уходит провайдеру модели. Рисование замечаний доступно в режиме записи и подтверждается карточкой.", true),
            new ChatToolGroup(Edit, "Менять данные Pilot: атрибуты и новые объекты",
                "Инструменты записи видны, только когда режим «Запись» включён под полем ввода. Каждое изменение подтверждается карточкой.", true),
        };

        public static string TitleOf(string id) => Declared.FirstOrDefault(g => g.Id == id)?.Title ?? id;
    }
}
