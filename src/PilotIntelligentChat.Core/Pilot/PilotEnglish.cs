using System.Collections.Generic;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>
    /// Английские тексты, которые Pilot передаёт общему чату: подписи окна (профиль), карточки подтверждения записи.
    /// Ключ — русский оригинал ровно так, как он написан в коде (<c>Loc.T("…")</c> и <c>Loc.F("…")</c>) или в профиле, значение — перевод.
    /// Таблица регистрируется в общем чате при создании профиля (<c>Loc.Register</c>); тест следит, чтобы она не расходилась с кодом.
    /// </summary>
    public static class PilotEnglish
    {
        public static readonly IReadOnlyDictionary<string, string> Entries = new Dictionary<string, string>
        {
            // профиль и приветствие
            ["Спросите агента о данных Pilot…"] = "Ask the agent about your Pilot data…",
            ["Чем помочь в Pilot?"] = "How can I help in Pilot?",
            ["Агент работает от вашей учётной записи и видит только то, что доступно вам: ищет объекты, читает атрибуты и структуру, видит выбранное в обозревателе."] =
                "The agent works under your account and sees only what is available to you: it finds objects, reads attributes and structure, and sees what is selected in the explorer.",
            ["База"] = "Database",
            ["база Pilot"] = "Pilot database",
            ["Агент видит данные Pilot от имени вошедшего пользователя."] = "The agent sees Pilot data on behalf of the signed-in user.",
            ["Запись включена: агент сможет менять атрибуты и создавать объекты в Pilot, а при доступе к файлам и писать файлы. Каждое изменение подтверждается карточкой."] =
                "Writing is on: the agent can change attributes and create objects in Pilot and, if file access is on, write files. Every change is confirmed with a card.",
            ["Любая запись в Pilot выполняется только после вашего подтверждения."] = "Any write in Pilot happens only after your confirmation.",
            ["Базы Pilot, где чат разрешён (имена через запятую; пусто: любая база)"] = "Pilot databases where the chat is allowed (names separated by commas; empty: any database)",
            ["Встроенный агент (внутри Pilot, без внешних программ)"] = "Built-in agent (inside Pilot, no external programs)",
            ["Чат отключён для базы «{0}». Разрешённые базы: {1}"] = "The chat is disabled for database “{0}”. Allowed databases: {1}",
            ["Кто я в Pilot?"] = "Who am I in Pilot?",
            ["Учётная запись, должности и база"] = "Account, positions and database",
            ["Найти документы"] = "Find documents",
            ["Поиск по тексту и по типу объекта"] = "Search by text and by object type",
            ["Найди документы про "] = "Find documents about ",
            ["Структура базы"] = "Database structure",
            ["Какие типы объектов есть и чем они отличаются"] = "Which object types exist and how they differ",
            ["Покажи основные типы объектов в базе и их назначение"] = "Show the main object types in the database and what they are for",
            ["Выбранное сейчас"] = "Selected now",
            ["Что открыто в обозревателе Pilot"] = "What is open in the Pilot explorer",
            ["Что выбрано в обозревателе?"] = "What is selected in the explorer?",

            // карточки подтверждения записи
            ["Изменить атрибут"] = "Change an attribute",
            ["Объект: «{0}»"] = "Object: “{0}”",
            ["Атрибут: {0} ({1})"] = "Attribute: {0} ({1})",
            ["Было: {0}"] = "Before: {0}",
            ["Станет: {0}"] = "After: {0}",
            ["Создать объект"] = "Create an object",
            ["Тип: {0} ({1})"] = "Type: {0} ({1})",
            ["Внутри: «{0}»"] = "Inside: “{0}”",
            ["Изменить объекты: {0}"] = "Change objects: {0}",
            ["Создать объекты: {0}"] = "Create objects: {0}",
            ["Изменить права: {0} объектов"] = "Change access rights: {0} objects",
            ["Загрузить файлы в Pilot: {0}"] = "Upload files to Pilot: {0}",
            ["Убрать файлы из Pilot: {0}"] = "Remove files from Pilot: {0}",
            ["Скачать файлы из Pilot на компьютер"] = "Download files from Pilot to the computer",
            ["Нарисовать замечания: {0}"] = "Draw remarks: {0}",
            ["Удалить связи: {0}"] = "Remove links: {0}",
            ["Связать объекты: {0}"] = "Link objects: {0}",
            ["Запросить подписи: {0}"] = "Request signatures: {0}",
            ["Создать задание: {0}"] = "Create a task: {0}",
            ["Создать процесс"] = "Create a workflow",
            ["Создать чат"] = "Create a chat",
            ["Отправить сообщение"] = "Send a message",
            ["Сохранить отчёт новой версией"] = "Save the report as a new version",
            ["Создать отчёт"] = "Create a report",

            // группы инструментов (вкладка «Доступ» настроек)
            ["Читать данные Pilot: поиск, структура, история, права"] = "Read Pilot data: search, structure, history, access rights",
            ["Поиск с условиями, обход дерева, люди и должности, история и права объектов, сравнение. Только чтение."] =
                "Search with conditions, tree traversal, people and positions, history and access rights of objects, comparison. Read only.",
            ["Файлы документов: дубли, текст, таблицы, скачать и загрузить"] = "Document files: duplicates, text, tables, download and upload",
            ["Тексты документов и таблицы уходят модели выбранного провайдера. Скачивание и загрузка работают только в папках, разрешённых ниже в разделе «Файлы»; загрузка в Pilot подтверждается карточкой."] =
                "Document texts and tables go to the model of the chosen provider. Download and upload work only in the folders allowed below in the “Files” section; uploading to Pilot is confirmed with a card.",
            ["Страницы и замечания: картинки страниц, чтение и рисование замечаний"] = "Pages and remarks: page images, reading and drawing remarks",
            ["Картинку страницы видит только модель с поддержкой изображений; страница уходит провайдеру модели. Рисование замечаний доступно в режиме записи и подтверждается карточкой."] =
                "Only a model that supports images sees the page picture; the page goes to the model's provider. Drawing remarks is available in a write mode and is confirmed with a card.",
            ["Отчёты Pilot: читать, править, проверять и сохранять шаблоны .repx"] = "Pilot reports: read, edit, validate and save .repx templates",
            ["Шаблоны отчётов (код и вёрстка) уходят модели выбранного провайдера. Сохранение отчёта в Pilot доступно в режиме записи и подтверждается карточкой с проверкой и отличиями; предыдущая версия файла остаётся в истории."] =
                "Report templates (code and layout) go to the model of the chosen provider. Saving a report to Pilot is available in a write mode and is confirmed with a card showing the check and the differences; the previous file version stays in the history.",
            ["Клиент Pilot: выбранное и открытое, окна выбора, переходы, уведомления"] = "Pilot client: what is selected and open, pickers, navigation, notifications",
            ["Чат видит, что выбрано в обозревателе и какой документ открыт, может открыть окно выбора объектов или подразделений, показать объект в обозревателе, открыть штатную карточку или права. Сами данные меняет только пользователь кнопками этих окон."] =
                "The chat sees what is selected in the explorer and which document is open, and can open a picker for objects or org units, show an object in the explorer, or open the standard card or access rights. Only the user changes data, with the buttons of those windows.",
            ["Менять данные Pilot: атрибуты, новые объекты, права, связи, подписи"] = "Change Pilot data: attributes, new objects, access rights, links, signatures",
            ["Инструменты записи видны, только когда под полем ввода выбран режим «С подтверждением» или «Без подтверждений». В режиме «С подтверждением» каждое изменение подтверждается карточкой; в режиме «Без подтверждений» карточек нет, кроме массовых правок, прав, подписей, заданий, сообщений и удаления файлов."] =
                "Write tools are visible only when “Ask first” or “No confirmations” is chosen under the input box. In “Ask first” every change is confirmed with a card; in “No confirmations” there are no cards, except for bulk edits, access rights, signatures, tasks, messages and file deletion.",
            ["Задания, чаты и настройки Pilot"] = "Tasks, chats and Pilot settings",
            ["Поиск и создание заданий и процессов, чтение чатов и отправка сообщений от вашего имени, настройки клиента. Переписка и настройки личные и уходят модели выбранного провайдера, поэтому группа выключена по умолчанию. Отправка и создание подтверждаются карточкой."] =
                "Searching and creating tasks and workflows, reading chats and sending messages on your behalf, client settings. Correspondence and settings are personal and go to the model of the chosen provider, so the group is off by default. Sending and creating are confirmed with a card.",
        };
    }
}
