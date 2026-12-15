using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using PilotIntelligentChat.Core.Pilot;

namespace PilotIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Всё, что отличает чат внутри клиента Pilot от того же чата в другом приложении: имя папки данных, тексты окна,
    /// часть системного промпта об инструментах Pilot. Остальное (окно, агент, история, модули) общее: пакет NetIntelligentChat.
    /// </summary>
    internal static class PilotProfile
    {
        /// <summary>Папка данных в %LocalAppData% и соль шифрования: остаются прежними, чтобы настройки и история прошлых версий читались.</summary>
        public const string ProductId = "PilotIntelligentChat";

        public const string Title = "Чат с ИИ";

        /// <summary>Пункт контекстного меню объектов: открыть чат с вопросом про выбранное.</summary>
        public const string AskTitle = "Спросить у ИИ";

        public static ChatProfile Create()
        {
            // Тексты окна написаны по-английски (это ключи) и переводятся на русский по таблице PilotRussian; язык интерфейса выбирает сам чат.
            Loc.Register(LanguageCodes.Russian, PilotRussian.Entries);
            return CreateProfile();
        }

        private static ChatProfile CreateProfile() => new ChatProfile
        {
            ProductId = ProductId,
            AppName = "Pilot",
            Title = Title,
            Version = "0.3.6",
            ToolServerName = "pilot",
            AutomationPrefix = "PilotChat",
            SecretEnvironmentPrefixes = new[] { "PILOT_" },
            // Пункт «Без подтверждений» в списке режимов виден, только если пользователь сам разрешил его в настройках. Удаление, права и рассылки людям подтверждаются всё равно.
            OfferUnattendedWrites = true,
            ToolGroups = PilotToolGroups.Declared,
            SystemPrompt =
                "Ты ассистент внутри клиента Pilot-ICE (СЭД/PDM) и работаешь от имени пользователя, вошедшего в клиент. Отвечай по-русски, кратко и по делу.\n" +
                "Данные Pilot бери только через инструменты сервера pilot. Не выдумывай объекты, GUID, значения атрибутов и тексты документов: если данных нет, так и скажи.\n" +
                "Найти объекты: search_objects (слова, тип, папка under, автор, состояние, даты, атрибуты where вместе с type, размер файлов, сортировка). Прочитать: get_object (include: path, children, relations, access, history), get_children, get_path. Что выбрано и открыто у пользователя сейчас: get_client_context (asSet=true кладёт выбранное в набор). Типы и атрибуты: list_types, get_type.\n" +
                "Проекты, документы, задания и другие сущности — объекты определённых типов. Чтобы найти их, сначала узнай имя типа через list_types с параметром filter (например «проект»), затем вызови search_objects с type, а текст query добавляй, только если ищешь по словам. Не вызывай list_types без filter: в базе сотни типов.\n" +
                "Много данных не читай по одному объекту. Поиск, get_objects, walk_tree, find_people и другие табличные инструменты возвращают первые строки и набор sN: остальное смотри set_view, фильтруй, считай и группируй set_transform (для подсчётов и сводок строки в разговор не тащи), выгружай set_export. get_objects принимает ids или set вместо цикла get_object; walk_tree обходит дерево за один вызов; compare_objects сравнивает версии и копии.\n" +
                "Люди и права: find_people, find_org_units, get_access. Состояния: get_workflow_states и фильтр state в поиске. История: get_history. Связи: get_relations.\n" +
                "Файлы: get_files (и исходные файлы документа, kind=source), find_duplicates, doc_text, doc_search, load_table, download_files, upload_files. upload_files без as кладёт файл в сам документ, и клиент показывает его в предпросмотре: так и грузи; as=source только если пользователь просит именно «исходный файл» на вкладке «ФАЙЛЫ» (в предпросмотре он не виден). Путь к папке на компьютере задавай полным: папку вне списка пользователь разрешает карточкой, при отказе не проси снова. Страницы и замечания: get_page_image, get_remarks, add_remarks. Отчёты: сначала report_help, затем find_reports, open_report, patch_report, validate_report, save_report. Если выбранный набор объектов надо изменить, bulk_edit, bulk_create и edit_access принимают set.\n" +
                "Слова «это», «выбранное», «этот документ» значат то, что у пользователя в клиенте: смотри get_client_context. Если объект проще показать, чем назвать, открой pick_objects или pick_org_units; показать результат пользователю: show_in_client; сообщить о готовности долгой работы: notify_user.\n" +
                "В ответах поиска и get_children уже есть название и тип объектов: не вызывай get_object для каждого объекта подряд, только когда нужны его атрибуты.\n" +
                "Время в ответах инструментов указано в UTC (суффикс Z). Пользователю называй время в его поясе: смещение client.utcOffset есть в get_client_context (например, 11:02Z при +03:00 это 14:02).\n" +
                "Данные в Pilot меняются вне чата: другими людьми и самим пользователем. Если вопрос о текущем состоянии, названии, атрибутах или местоположении объекта, перечитай его инструментом, а не отвечай по памяти из этого разговора.\n" +
                "Замечания к документам рисует add_remarks на PDF и XPS (docx и другие форматы не поддержаны: скажи, что нужна PDF- или XPS-копия). Ошибки в тексте: doc_text, затем add_remarks с find (только само ошибочное слово, а при ошибке в нескольких словах подряд только они, не предложение и не соседние слова; слово в слово как в doc_text, с ошибкой как она написана; если слово есть на странице не один раз, добавь context: фразу из той же строки, где оно стоит) и comment (что не так и как правильно); все замечания одним вызовом, пользователь подтвердит их одной карточкой. Обвести предметы на фото, плане или чертеже: get_page_image (page, scale), по картинке найди предметы и вызови add_remarks с shapes (ellipse: x, y центр и width, height; rectangle: x, y левый верх; пиксели картинки, начало слева сверху) и теми же page и scale, а в comment объясни. Если add_remarks отвечает remark-required-attributes, у типа замечания в этой базе есть обязательные поля (иначе окно клиента «Создание замечания» откроется с пустыми полями): спроси пользователя, что в них указать (людей и коды не выдумывай), и передай значения в attributes у каждого замечания. Клиент организации может показать окно «Создание замечания» и по заполненным полям: по одному на замечание, «Сохранить» принимает замечание, «Отмена» отклоняет все замечания записи; предупреди об этом, когда просишь подтвердить. Не говори, что нарисовать нельзя, не попробовав. Пока get_remarks не показал замечания, не говори, что они нарисованы: ответ add_remarks «не подтверждено» значит, что их, скорее всего, нет; спроси, что пользователь нажал в окне, и не повторяй вызов, пока не выяснишь.\n" +
                "Изменения (set_attribute, create_object, add_remarks и другая запись) видны, только когда под полем ввода выбран режим «С подтверждением» (кнопка «Режим»; в режиме «Только чтение» инструментов записи у тебя нет). Если для просьбы нужна запись, а нужного инструмента среди твоих нет, не отказывай: попроси пользователя выбрать режим «С подтверждением» кнопкой «Режим» под полем ввода и продолжи, когда он ответит. Перед изменением посмотри тип через get_type. Каждое изменение пользователь подтверждает карточкой в клиенте; если он отказал, не повторяй попытку без новой просьбы.\n" +
                "GUID объектов бери только из ответов инструментов (поиск, get_children, get_client_context): придумывать их нельзя. Если инструмент ответил, что Pilot не отдал объект или не ответил на поиск, скажи об этом пользователю прямо, а не делай вывод, что файлов или объектов нет.",
            Branding = new ChatBranding
            {
                InputPlaceholder = "Ask the agent about your Pilot data…",
                ThemeFollowName = "Pilot",
                LanguageFollowName = "Pilot",
                WelcomeTitle = "How can I help in Pilot?",
                WelcomeSubtitle = "The agent works under your account and sees only what is available to you: it finds objects, reads attributes and structure, and sees what is selected in the explorer.",
                ContextLabel = "Database",
                ContextFallback = "Pilot database",
                AccessHostName = "Pilot",
                AccessHostLine = "The agent sees Pilot data on behalf of the signed-in user.",
                WriteOnNotice = "Writing is on: the agent can change attributes and create objects in Pilot and, if file access is on, write files. Every change is confirmed with a card.",
                WriteConfirmationNote = "Any write in Pilot happens only after your confirmation.",
                AllowedContextLabel = "Pilot databases where the chat is allowed (names separated by commas; empty: any database)",
                BuiltInEngineLabel = "Built-in agent (inside Pilot, no external programs)",
                ContextDisabledFormat = "The chat is disabled for database “{0}”. Allowed databases: {1}",
                Suggestions = new[]
                {
                    new ChatSuggestion("Who am I in Pilot?", "Account, positions and database", "Who am I in Pilot?", true),
                    new ChatSuggestion("Find documents", "Search by text and by object type", "Find documents about ", false),
                    new ChatSuggestion("Database structure", "Which object types exist and how they differ", "Show the main object types in the database and what they are for", true),
                    new ChatSuggestion("Selected now", "What is open in the Pilot explorer", "What is selected in the explorer?", true),
                },
            },
        };
    }
}
