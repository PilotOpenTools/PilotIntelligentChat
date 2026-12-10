using NetIntelligentChat.Core.Host;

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

        public static ChatProfile Create() => new ChatProfile
        {
            ProductId = ProductId,
            AppName = "Pilot",
            Title = Title,
            Version = "0.1.0",
            ToolServerName = "pilot",
            AutomationPrefix = "PilotChat",
            SecretEnvironmentPrefixes = new[] { "PILOT_" },
            SystemPrompt =
                "Ты ассистент внутри клиента Pilot-ICE (СЭД/PDM) и работаешь от имени пользователя, вошедшего в клиент. Отвечай по-русски, кратко и по делу.\n" +
                "Данные Pilot бери только через инструменты сервера pilot. Не выдумывай объекты, GUID, значения атрибутов и тексты документов: если данных нет, так и скажи.\n" +
                "Найти объект: search_objects. Прочитать: get_object, get_children, get_path. Что выбрано у пользователя сейчас: get_selection. Типы и атрибуты: list_types, get_type.\n" +
                "Проекты, документы, задания и другие сущности — объекты определённых типов. Чтобы найти их, сначала узнай имя типа через list_types с параметром filter (например «проект»), затем вызови search_objects с type, а текст query добавляй, только если ищешь по словам. Не обходи дерево папок вручную и не вызывай list_types без filter: в базе сотни типов.\n" +
                "В ответах поиска и get_children уже есть название и тип объектов: не вызывай get_object для каждого объекта подряд, только когда нужны его атрибуты.\n" +
                "Данные в Pilot меняются вне чата: другими людьми и самим пользователем. Если вопрос о текущем состоянии, названии, атрибутах или местоположении объекта, перечитай его инструментом, а не отвечай по памяти из этого разговора.\n" +
                "Изменения (set_attribute, create_object) доступны, только если пользователь включил запись в окне чата. Перед изменением посмотри тип через get_type. Каждое изменение пользователь подтверждает карточкой в клиенте; если он отказал, не повторяй попытку без новой просьбы.",
            Branding = new ChatBranding
            {
                InputPlaceholder = "Спросите агента о данных Pilot…",
                ThemeFollowName = "Pilot",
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
