using System.Collections.Generic;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>
    /// Русские тексты, которые Pilot передаёт общему чату: подписи окна (профиль), группы инструментов, карточки подтверждения записи.
    /// Ключ — английский оригинал ровно так, как он написан в коде (<c>Loc.T("…")</c>, <c>Loc.F("…")</c>, <c>Loc.K("…")</c>) или в профиле, значение — перевод.
    /// Таблица регистрируется в общем чате при создании профиля (<c>Loc.Register</c>); тест следит, чтобы она не расходилась с кодом.
    /// </summary>
    public static class PilotRussian
    {
        public static readonly IReadOnlyDictionary<string, string> Entries = new Dictionary<string, string>
        {
            // профиль и приветствие
            ["Ask the agent about your Pilot data…"] = "Спросите агента о данных Pilot…",
            ["How can I help in Pilot?"] = "Чем помочь в Pilot?",
            ["The agent works under your account and sees only what is available to you: it finds objects, reads attributes and structure, and sees what is selected in the explorer."] =
                "Агент работает от вашей учётной записи и видит только то, что доступно вам: ищет объекты, читает атрибуты и структуру, видит выбранное в обозревателе.",
            ["Database"] = "База",
            ["Pilot database"] = "база Pilot",
            ["The agent sees Pilot data on behalf of the signed-in user."] = "Агент видит данные Pilot от имени вошедшего пользователя.",
            ["Writing is on: the agent can change attributes and create objects in Pilot and, if file access is on, write files. Every change is confirmed with a card."] =
                "Запись включена: агент сможет менять атрибуты и создавать объекты в Pilot, а при доступе к файлам и писать файлы. Каждое изменение подтверждается карточкой.",
            ["Any write in Pilot happens only after your confirmation."] = "Любая запись в Pilot выполняется только после вашего подтверждения.",
            ["Pilot databases where the chat is allowed (names separated by commas; empty: any database)"] = "Базы Pilot, где чат разрешён (имена через запятую; пусто: любая база)",
            ["Built-in agent (inside Pilot, no external programs)"] = "Встроенный агент (внутри Pilot, без внешних программ)",
            ["The chat is disabled for database “{0}”. Allowed databases: {1}"] = "Чат отключён для базы «{0}». Разрешённые базы: {1}",
            ["Who am I in Pilot?"] = "Кто я в Pilot?",
            ["Account, positions and database"] = "Учётная запись, должности и база",
            ["Find documents"] = "Найти документы",
            ["Search by text and by object type"] = "Поиск по тексту и по типу объекта",
            ["Find documents about "] = "Найди документы про ",
            ["Database structure"] = "Структура базы",
            ["Which object types exist and how they differ"] = "Какие типы объектов есть и чем они отличаются",
            ["Show the main object types in the database and what they are for"] = "Покажи основные типы объектов в базе и их назначение",
            ["Selected now"] = "Выбранное сейчас",
            ["What is open in the Pilot explorer"] = "Что открыто в обозревателе Pilot",
            ["What is selected in the explorer?"] = "Что выбрано в обозревателе?",

            // карточки подтверждения записи
            ["Change an attribute"] = "Изменить атрибут",
            ["Object: “{0}”"] = "Объект: «{0}»",
            ["Attribute: {0} ({1})"] = "Атрибут: {0} ({1})",
            ["Before: {0}"] = "Было: {0}",
            ["After: {0}"] = "Станет: {0}",
            ["Create an object"] = "Создать объект",
            ["Type: {0} ({1})"] = "Тип: {0} ({1})",
            ["Inside: “{0}”"] = "Внутри: «{0}»",
            ["Change objects: {0}"] = "Изменить объекты: {0}",
            ["Create objects: {0}"] = "Создать объекты: {0}",
            ["Change access rights: {0} objects"] = "Изменить права: {0} объектов",
            ["Upload files to Pilot: {0}"] = "Загрузить файлы в Pilot: {0}",
            ["Remove files from Pilot: {0}"] = "Убрать файлы из Pilot: {0}",
            ["Download files from Pilot to the computer"] = "Скачать файлы из Pilot на компьютер",
            ["Draw remarks: {0}"] = "Нарисовать замечания: {0}",
            ["Remove links: {0}"] = "Удалить связи: {0}",
            ["Link objects: {0}"] = "Связать объекты: {0}",
            ["Request signatures: {0}"] = "Запросить подписи: {0}",
            ["Cancel signature requests: {0}"] = "Отозвать запросы подписи: {0}",
            ["Create a task: {0}"] = "Создать задание: {0}",
            ["Create a workflow"] = "Создать процесс",
            ["Create a chat"] = "Создать чат",
            ["Send a message"] = "Отправить сообщение",
            ["Save the report as a new version"] = "Сохранить отчёт новой версией",
            ["Create a report"] = "Создать отчёт",

            // группы инструментов (вкладка «Доступ» настроек)
            ["Read Pilot data: search, structure, history, access rights"] = "Читать данные Pilot: поиск, структура, история, права",
            ["Search with conditions, tree traversal, people and positions, history and access rights of objects, comparison. Read only."] =
                "Поиск с условиями, обход дерева, люди и должности, история и права объектов, сравнение. Только чтение.",
            ["Document files: duplicates, text, tables, download and upload"] = "Файлы документов: дубли, текст, таблицы, скачать и загрузить",
            ["Document texts and tables go to the model of the chosen provider. Download and upload work only in the folders allowed below in the “Files” section; uploading to Pilot is confirmed with a card."] =
                "Тексты документов и таблицы уходят модели выбранного провайдера. Скачивание и загрузка работают только в папках, разрешённых ниже в разделе «Файлы»; загрузка в Pilot подтверждается карточкой.",
            ["Pages and remarks: page images, reading and drawing remarks"] = "Страницы и замечания: картинки страниц, чтение и рисование замечаний",
            ["Only a model that supports images sees the page picture; the page goes to the model's provider. Drawing remarks is available in a write mode and is confirmed with a card."] =
                "Картинку страницы видит только модель с поддержкой изображений; страница уходит провайдеру модели. Рисование замечаний доступно в режиме записи и подтверждается карточкой.",
            ["Pilot reports: read, edit, validate and save .repx templates"] = "Отчёты Pilot: читать, править, проверять и сохранять шаблоны .repx",
            ["Report templates (code and layout) go to the model of the chosen provider. Saving a report to Pilot is available in a write mode and is confirmed with a card showing the check and the differences; the previous file version stays in the history."] =
                "Шаблоны отчётов (код и вёрстка) уходят модели выбранного провайдера. Сохранение отчёта в Pilot доступно в режиме записи и подтверждается карточкой с проверкой и отличиями; предыдущая версия файла остаётся в истории.",
            ["Pilot client: what is selected and open, pickers, navigation, notifications"] = "Клиент Pilot: выбранное и открытое, окна выбора, переходы, уведомления",
            ["The chat sees what is selected in the explorer and which document is open, and can open a picker for objects or org units, show an object in the explorer, or open the standard card or access rights. Only the user changes data, with the buttons of those windows."] =
                "Чат видит, что выбрано в обозревателе и какой документ открыт, может открыть окно выбора объектов или подразделений, показать объект в обозревателе, открыть штатную карточку или права. Сами данные меняет только пользователь кнопками этих окон.",
            ["Change Pilot data: attributes, new objects, access rights, links, signatures"] = "Менять данные Pilot: атрибуты, новые объекты, права, связи, подписи",
            ["Write tools are visible only when “Ask first” or “No confirmations” is chosen under the input box. In “Ask first” every change is confirmed with a card; in “No confirmations” there are no cards, except for bulk edits, access rights, signatures, tasks, messages and file deletion."] =
                "Инструменты записи видны, только когда под полем ввода выбран режим «С подтверждением» или «Без подтверждений». В режиме «С подтверждением» каждое изменение подтверждается карточкой; в режиме «Без подтверждений» карточек нет, кроме массовых правок, прав, подписей, заданий, сообщений и удаления файлов.",
            ["Tasks, chats and Pilot settings"] = "Задания, чаты и настройки Pilot",
            ["Searching and creating tasks and workflows, reading chats and sending messages on your behalf, client settings. Correspondence and settings are personal and go to the model of the chosen provider, so the group is off by default. Sending and creating are confirmed with a card."] =
                "Поиск и создание заданий и процессов, чтение чатов и отправка сообщений от вашего имени, настройки клиента. Переписка и настройки личные и уходят модели выбранного провайдера, поэтому группа выключена по умолчанию. Отправка и создание подтверждаются карточкой.",
        };
    }
}
