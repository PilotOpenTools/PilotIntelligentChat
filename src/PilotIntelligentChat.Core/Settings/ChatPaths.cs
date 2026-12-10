using System.IO;

namespace PilotIntelligentChat.Core.Settings
{
    /// <summary>Каталоги чата в профиле пользователя. Всё, что чат пишет на диск, лежит здесь; в базу Pilot и каталог клиента он не пишет.</summary>
    public sealed class ChatPaths
    {
        public ChatPaths(string root)
        {
            Root = root;
        }

        public static ChatPaths ForLocalAppData(string localAppData) => new ChatPaths(Path.Combine(localAppData, "PilotIntelligentChat"));

        public string Root { get; }
        public string SettingsFile => Path.Combine(Root, "settings.json");
        public string Logs => Path.Combine(Root, "logs");

        /// <summary>Пустая рабочая папка агента: он не должен видеть файлы пользователя.</summary>
        public string Workspace => Path.Combine(Root, "workspace");

        public string EngineRoot(string engineId) => Path.Combine(Root, "engines", engineId);

        public void EnsureCreated()
        {
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(Logs);
            Directory.CreateDirectory(Workspace);
        }
    }
}
