using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using PilotIntelligentChat.Core.Pilot;

namespace PilotIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Всё, что отличает чат внутри клиента Pilot от того же чата в другом приложении: имя папки данных, тексты окна,
    /// часть системного промпта об инструментах Pilot. Остальное (окно, агент, история, модули) общее: подмодуль NetIntelligentChat.
    /// </summary>
    internal static class PilotProfile
    {
        /// <summary>Папка данных в %LocalAppData% и соль шифрования: остаются прежними, чтобы настройки и история прошлых версий читались.</summary>
        public const string ProductId = "PilotIntelligentChat";

        public const string Title = "Чат с ИИ";

        public static ChatProfile Create()
        {
            // Тексты окна, которые Pilot передаёт чату, переводятся по его таблице; язык интерфейса выбирает сам чат.
            Loc.Register(LanguageCodes.English, PilotEnglish.Entries);
            return CreateProfile();
        }

        private static ChatProfile CreateProfile() => new ChatProfile
        {
            ProductId = ProductId,
            AppName = "Pilot",
            Title = Title,
            Version = "0.1.0",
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
                "Файлы: get_files, find_duplicates, doc_text, doc_search, load_table, download_files. Страницы и замечания: get_page_image, get_remarks. Отчёты: сначала report_help, затем find_reports, open_report, patch_report, validate_report, save_report. Если выбранный набор объектов надо изменить, bulk_edit, bulk_create и edit_access принимают set.\n" +
                "Слова «это», «выбранное», «этот документ» значат то, что у пользователя в клиенте: смотри get_client_context. Если объект проще показать, чем назвать, открой pick_objects или pick_org_units; показать результат пользователю: show_in_client; сообщить о готовности долгой работы: notify_user.\n" +
                "В ответах поиска и get_children уже есть название и тип объектов: не вызывай get_object для каждого объекта подряд, только когда нужны его атрибуты.\n" +
                "Данные в Pilot меняются вне чата: другими людьми и самим пользователем. Если вопрос о текущем состоянии, названии, атрибутах или местоположении объекта, перечитай его инструментом, а не отвечай по памяти из этого разговора.\n" +
                "Изменения (set_attribute, create_object) доступны, только если пользователь включил запись в окне чата. Перед изменением посмотри тип через get_type. Каждое изменение пользователь подтверждает карточкой в клиенте; если он отказал, не повторяй попытку без новой просьбы.",
            Branding = new ChatBranding
            {
                InputPlaceholder = "Спросите агента о данных Pilot…",
                ThemeFollowName = "Pilot",
                LanguageFollowName = "Pilot",
                WelcomeTitle = "Чем помочь в Pilot?",
                WelcomeSubtitle = "Агент работает от вашей учётной записи и видит только то, что доступно вам: ищет объекты, читает атрибуты и структуру, видит выбранное в обозревателе.",
                ContextLabel = "База",
                ContextFallback = "база Pilot",
                AccessHostName = "Pilot",
                AccessHostLine = "Агент видит данные Pilot от имени вошедшего пользователя.",
                WriteOnNotice = "Запись включена: агент сможет менять атрибуты и создавать объекты в Pilot, а при доступе к файлам и писать файлы. Каждое изменение подтверждается карточкой.",
                WriteConfirmationNote = "Любая запись в Pilot выполняется только после вашего подтверждения.",
                AllowedContextLabel = "Базы Pilot, где чат разрешён (имена через запятую; пусто: любая база)",
                BuiltInEngineLabel = "Встроенный агент (внутри Pilot, без внешних программ)",
                ContextDisabledFormat = "Чат отключён для базы «{0}». Разрешённые базы: {1}",
                Suggestions = new[]
                {
                    new ChatSuggestion("Кто я в Pilot?", "Учётная запись, должности и база", "Кто я в Pilot?", true),
                    new ChatSuggestion("Найти документы", "Поиск по тексту и по типу объекта", "Найди документы про ", false),
                    new ChatSuggestion("Структура базы", "Какие типы объектов есть и чем они отличаются", "Покажи основные типы объектов в базе и их назначение", true),
                    new ChatSuggestion("Выбранное сейчас", "Что открыто в обозревателе Pilot", "Что выбрано в обозревателе?", true),
                },
            },
        };
    }
}
