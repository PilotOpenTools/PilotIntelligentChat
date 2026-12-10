namespace PilotIntelligentChat.Plugin.Ui
{
    /// <summary>
    /// Идентификаторы UI Automation: по ним окно чата находят автотесты (PilotUITesting Inspector: <c>click id=PilotChatSend</c>).
    /// Менять их значит ломать тесты, поэтому они вынесены в одно место.
    /// </summary>
    public static class UiIds
    {
        public const string MenuOpen = "PilotChatOpen";
        public const string Input = "PilotChatInput";
        public const string Send = "PilotChatSend";
        public const string Stop = "PilotChatStop";
        public const string NewChat = "PilotChatNew";
        public const string Settings = "PilotChatSettings";
        public const string Mode = "PilotChatMode";
        public const string Transcript = "PilotChatTranscript";
        public const string Status = "PilotChatStatus";
        public const string Approve = "PilotChatApprove";
        public const string Reject = "PilotChatReject";
        public const string PermissionPrefix = "PilotChatPermission";
        public const string AssistantMessage = "PilotChatAssistant";
        public const string UserMessage = "PilotChatUser";
        public const string ErrorMessage = "PilotChatError";
        public const string Sidebar = "PilotChatSidebar";
        public const string ChatList = "PilotChatList";
        public const string Provider = "PilotChatProvider";
        public const string Model = "PilotChatModel";
        public const string ModelSearch = "PilotChatModelSearch";
        public const string ModelItem = "PilotChatModelItem";
        public const string RefreshModels = "PilotChatRefreshModels";
        public const string ModeRead = "PilotChatModeRead";
        public const string ModeWrite = "PilotChatModeWrite";
        public const string Access = "PilotChatAccess";
        public const string ThemeToggle = "PilotChatTheme";
        public const string ChatSearch = "PilotChatSearch";
        public const string ChatTitle = "PilotChatTitle";
        public const string Suggestion = "PilotChatSuggestion";
        public const string SettingsTheme = "PilotChatSettingsTheme";
        public const string CopyAnswer = "PilotChatCopy";
        public const string SettingsTabs = "PilotChatSettingsTabs";
        public const string SettingsProvider = "PilotChatSettingsProvider";
        public const string SettingsFilesEnabled = "PilotChatSettingsFilesEnabled";
        public const string SettingsFolders = "PilotChatSettingsFolders";
        public const string SettingsWebEnabled = "PilotChatSettingsWebEnabled";
        public const string SettingsWebHosts = "PilotChatSettingsWebHosts";
        public const string SettingsMcpServers = "PilotChatSettingsMcpServers";
        public const string SettingsProviderName = "PilotChatSettingsProviderName";
        public const string SettingsAddProvider = "PilotChatSettingsAddProvider";
        public const string SettingsRemoveProvider = "PilotChatSettingsRemoveProvider";
        public const string SettingsFetchModels = "PilotChatSettingsFetchModels";
        public const string SettingsMaxReadKb = "PilotChatSettingsMaxReadKb";
        public const string SettingsAddServer = "PilotChatSettingsAddServer";
        public const string SettingsRemoveServer = "PilotChatSettingsRemoveServer";
        public const string SettingsServerName = "PilotChatSettingsServerName";
        public const string SettingsServerUrl = "PilotChatSettingsServerUrl";
        public const string SettingsServerCommand = "PilotChatSettingsServerCommand";
        public const string SettingsAllowLocalMcp = "PilotChatSettingsAllowLocalMcp";
        public const string SettingsSaveHistory = "PilotChatSettingsSaveHistory";
        public const string SettingsMaxChats = "PilotChatSettingsMaxChats";
        public const string SettingsEngine = "PilotChatSettingsEngine";
        public const string SettingsBaseUrl = "PilotChatSettingsBaseUrl";
        public const string SettingsModel = "PilotChatSettingsModel";
        public const string SettingsApiKey = "PilotChatSettingsApiKey";
        public const string SettingsTest = "PilotChatSettingsTest";
        public const string SettingsSave = "PilotChatSettingsSave";
        public const string SettingsCancel = "PilotChatSettingsCancel";
    }
}
