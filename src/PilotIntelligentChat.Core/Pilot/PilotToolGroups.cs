using System.Collections.Generic;
using System.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;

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

        /// <summary>Отчёты Pilot (.repx): найти и разобрать, править точечно, проверить без клиента, сохранить; образцы и справка.</summary>
        public const string Reports = "reports";

        /// <summary>Контекст клиента: что выбрано и открыто у пользователя, окна выбора, переходы, уведомления. Данные не меняют.</summary>
        public const string Client = "client";

        /// <summary>Задания и процессы, чаты Pilot, настройки клиента. По умолчанию выключена: чаты и настройки личные.</summary>
        public const string Work = "work";

        public static IReadOnlyList<ChatToolGroup> Declared { get; } = new[]
        {
            new ChatToolGroup(Read, Loc.K("Read Pilot data: search, structure, history, access rights"),
                Loc.K("Search with conditions, tree traversal, people and positions, history and access rights of objects, comparison. Read only."), true),
            new ChatToolGroup(Files, Loc.K("Document files: duplicates, text, tables, download and upload"),
                Loc.K("Document texts and tables go to the model of the chosen provider. Download and upload work only in the folders allowed below in the “Files” section; uploading to Pilot is confirmed with a card."), true),
            new ChatToolGroup(Remarks, Loc.K("Pages and remarks: page images, reading and drawing remarks"),
                Loc.K("Only a model that supports images sees the page picture; the page goes to the model's provider. Drawing remarks is available in a write mode and is confirmed with a card."), true),
            new ChatToolGroup(Reports, Loc.K("Pilot reports: read, edit, validate and save .repx templates"),
                Loc.K("Report templates (code and layout) go to the model of the chosen provider. Saving a report to Pilot is available in a write mode and is confirmed with a card showing the check and the differences; the previous file version stays in the history."), true),
            new ChatToolGroup(Client, Loc.K("Pilot client: what is selected and open, pickers, navigation, notifications"),
                Loc.K("The chat sees what is selected in the explorer and which document is open, and can open a picker for objects or org units, show an object in the explorer, or open the standard card or access rights. Only the user changes data, with the buttons of those windows."), true),
            new ChatToolGroup(Edit, Loc.K("Change Pilot data: attributes, new objects, access rights, links, signatures"),
                Loc.K("Write tools are visible only when “Ask first” or “No confirmations” is chosen under the input box. In “Ask first” every change is confirmed with a card; in “No confirmations” there are no cards, except for bulk edits, access rights, signatures, tasks, messages and file deletion."), true),
            new ChatToolGroup(Work, Loc.K("Tasks, chats and Pilot settings"),
                Loc.K("Searching and creating tasks and workflows, reading chats and sending messages on your behalf, client settings. Correspondence and settings are personal and go to the model of the chosen provider, so the group is off by default. Sending and creating are confirmed with a card."), false),
        };

        public static string TitleOf(string id) => Declared.FirstOrDefault(g => g.Id == id)?.Title ?? id;
    }
}
