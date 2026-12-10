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

        /// <summary>История чатов (зашифрованные файлы).</summary>
        public string Chats => Path.Combine(Root, "chats");

        /// <summary>Файлы .md и .txt с правилами для агента: добавляются к системному промпту.</summary>
        public string Instructions => Path.Combine(Root, "instructions");

        /// <summary>Команды чата: файл commands\имя.md становится командой «/имя».</summary>
        public string Commands => Path.Combine(Root, "commands");

        /// <summary>Папки, закрытые для файловых инструментов агента, даже если пользователь разрешил родительскую папку: здесь настройки и история.</summary>
        public string[] Protected => new[] { Root };

        public string EngineRoot(string engineId) => Path.Combine(Root, "engines", engineId);

        public void EnsureCreated()
        {
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(Logs);
            Directory.CreateDirectory(Workspace);
            Directory.CreateDirectory(Instructions);
            Directory.CreateDirectory(Commands);
        }
    }
}
