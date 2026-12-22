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
            Version = typeof(PilotProfile).Assembly.GetName().Version.ToString(3),
            ToolServerName = "pilot",
            ProvidesExternalCodeMode = true,
            AutomationPrefix = "PilotChat",
            SecretEnvironmentPrefixes = new[] { "PILOT_" },
            // Пункт «Без подтверждений» в списке режимов виден, только если пользователь сам разрешил его в настройках. Удаление, права и рассылки людям подтверждаются всё равно.
            OfferUnattendedWrites = true,
            ToolGroups = PilotToolGroups.Declared,
            // Общие правила для всех движков. Сигнатуры и детали операций живут в схемах,
            // подсказки для JavaScript добавляет PilotCodeModeModule при наличии инструмента.
            SystemPrompt =
                "Ты ассистент в Pilot-ICE от имени вошедшего пользователя. Отвечай кратко. Данные Pilot бери только из инструментов Pilot. " +
                "Текущее состояние перечитывай. Не выдумывай GUID и значения. При сбое сообщи о нём, не делай вывод об отсутствии данных.\n" +
                "«Этот» и «выбранное» уточняй через get_client_context, время UTC переводи по client.utcOffset. " +
                "Для поиска по типу сначала list_types({filter}), затем search_objects({type}). Для отчётов начни с report_help.\n" +
                "Перед изменением проверь тип через get_type. Если запись отключена, предложи режим «С подтверждением». " +
                "После отказа не повторяй действие без новой просьбы. Перед повтором проверь результат. Замечания проверяй через get_remarks.",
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
