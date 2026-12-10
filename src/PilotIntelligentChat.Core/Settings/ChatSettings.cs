using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using PilotIntelligentChat.Core.Pilot;

namespace PilotIntelligentChat.Core.Settings
{
    /// <summary>Идентификаторы встроенных профилей движка.</summary>
    public static class EngineIds
    {
        /// <summary>Встроенный агент: работает внутри процесса клиента, внешних программ не запускает. Движок по умолчанию.</summary>
        public const string BuiltIn = "builtin";

        public const string OpenCode = "opencode";
        public const string Goose = "goose";

        /// <summary>Любой ACP-движок: пользователь сам указывает команду запуска.</summary>
        public const string Custom = "custom";
    }

    /// <summary>Именованное значение: переменная окружения внешнего движка (DEEPSEEK_API_KEY и т.п.) или HTTP-заголовок встроенного агента.</summary>
    public sealed class EnvVarSetting
    {
        public string Name { get; set; }
        public string Value { get; set; }

        /// <summary>Секрет хранится на диске в защищённом виде (DPAPI) и не показывается в окне настроек.</summary>
        public bool Secret { get; set; }
    }

    /// <summary>Подключение встроенного агента к модели по OpenAI-совместимому API (chat/completions).</summary>
    public sealed class BuiltInAgentSettings
    {
        /// <summary>Адрес API без /chat/completions, например https://api.openai.com/v1 или http://localhost:11434/v1.</summary>
        public string BaseUrl { get; set; }

        /// <summary>Ключ API. На диске хранится в защищённом виде (DPAPI), в журнал не попадает.</summary>
        public string ApiKey { get; set; }

        /// <summary>Дополнительные заголовки запроса (api-key для Azure OpenAI, заголовки шлюза компании).</summary>
        public List<EnvVarSetting> Headers { get; set; } = new List<EnvVarSetting>();

        /// <summary>Ожидание ответа: до заголовков ответа и между фрагментами потока.</summary>
        public int TimeoutSeconds { get; set; } = 120;

        /// <summary>Сколько раундов «модель → инструменты» допустимо в одном ответе.</summary>
        public int MaxToolRounds { get; set; } = 15;

        /// <summary>Предел истории беседы в символах (около трети — токены). При превышении старые ходы вычищаются.</summary>
        public int ContextLimitChars { get; set; } = 240000;

        public double? Temperature { get; set; }
    }

    /// <summary>Настройки чата пользователя Windows. Хранятся вне базы Pilot, в %LocalAppData%\PilotIntelligentChat.</summary>
    public sealed class ChatSettings
    {
        public string EngineId { get; set; } = EngineIds.BuiltIn;

        public BuiltInAgentSettings BuiltIn { get; set; } = new BuiltInAgentSettings();

        /// <summary>Путь к исполняемому файлу движка. Пусто: искать в PATH и привычных местах.</summary>
        public string ExecutablePath { get; set; }

        /// <summary>Дополнительные аргументы запуска. Для «Свой движок» это вся команда после пути, например «acp --stdio».</summary>
        public string ExtraArguments { get; set; }

        /// <summary>Модель, если движок поддерживает выбор по ACP. Пусто: модель по умолчанию из настроек движка.</summary>
        public string ModelId { get; set; }

        /// <summary>Режим записи при открытии чата. По умолчанию «Только чтение».</summary>
        public WriteMode DefaultWriteMode { get; set; } = WriteMode.ReadOnly;

        /// <summary>
        /// Двойное подтверждение: перед каждым вызовом инструмента спрашивать разрешение ещё и у движка (в окне чата).
        /// Выключено: разрешения движка подтверждаются автоматически, а запись подтверждает только карточка в клиенте Pilot.
        /// </summary>
        public bool AskAgentPermissions { get; set; }

        /// <summary>Дополнительные инструкции для агента, добавляются к системному промпту (терминология компании и т.п.).</summary>
        public string ExtraInstructions { get; set; }

        /// <summary>
        /// JSON, который накладывается поверх конфигурации OpenCode, сгенерированной модулем (слияние объектов, массивы заменяются).
        /// Нужен для своих провайдеров и адресов шлюза: {"providers":{"my":{"settings":{"baseURL":"https://..."}}}}.
        /// </summary>
        public string OpenCodeConfigOverride { get; set; }

        public List<EnvVarSetting> Environment { get; set; } = new List<EnvVarSetting>();

        /// <summary>
        /// Базы Pilot, в которых чат разрешён: имена через запятую или точку с запятой. Пусто: любая база.
        /// Нужно, чтобы чат нельзя было случайно открыть в рабочей базе, пока он проверяется на демо-данных.
        /// </summary>
        public string AllowedDatabases { get; set; }

        public bool IsDatabaseAllowed(string database)
        {
            if (string.IsNullOrWhiteSpace(AllowedDatabases))
                return true;
            var allowed = AllowedDatabases.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).Select(d => d.Trim());
            return allowed.Any(d => string.Equals(d, database ?? "", StringComparison.OrdinalIgnoreCase));
        }

        public ChatSettings Clone() => JsonConvert.DeserializeObject<ChatSettings>(JsonConvert.SerializeObject(this));
    }

    /// <summary>Защита секретов на диске. В модуле клиента — DPAPI текущего пользователя Windows.</summary>
    public interface ISecretProtector
    {
        string Protect(string plain);
        string Unprotect(string protectedValue);
    }

    /// <summary>Для тестов и систем без DPAPI: хранит значение как есть. В боевом коде не используется.</summary>
    public sealed class PlainSecretProtector : ISecretProtector
    {
        public string Protect(string plain) => plain;
        public string Unprotect(string protectedValue) => protectedValue;
    }

    /// <summary>Чтение и запись settings.json. Запись атомарная, битый файл откладывается в сторону и заменяется настройками по умолчанию.</summary>
    public sealed class ChatSettingsStore
    {
        private const string SecretPrefix = "protected:";

        private readonly string _path;
        private readonly ISecretProtector _protector;

        public ChatSettingsStore(string path, ISecretProtector protector)
        {
            _path = path;
            _protector = protector;
        }

        public string Path => _path;

        public ChatSettings Load()
        {
            if (!File.Exists(_path))
                return new ChatSettings();
            try
            {
                var settings = JsonConvert.DeserializeObject<ChatSettings>(File.ReadAllText(_path)) ?? new ChatSettings();
                settings.Environment = settings.Environment ?? new List<EnvVarSetting>();
                settings.BuiltIn = settings.BuiltIn ?? new BuiltInAgentSettings();
                settings.BuiltIn.Headers = settings.BuiltIn.Headers ?? new List<EnvVarSetting>();
                foreach (var item in settings.Environment.Concat(settings.BuiltIn.Headers).Where(e => e.Secret && e.Value != null))
                    item.Value = Reveal(item.Value);
                settings.BuiltIn.ApiKey = Reveal(settings.BuiltIn.ApiKey);
                return settings;
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException)
            {
                try
                {
                    File.Move(_path, _path + ".bad-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
                }
                catch (IOException)
                {
                    // Не получилось отложить файл: перезапишем при следующем сохранении.
                }
                return new ChatSettings();
            }
        }

        public void Save(ChatSettings settings)
        {
            var copy = settings.Clone();
            foreach (var item in copy.Environment.Concat(copy.BuiltIn.Headers).Where(e => e.Secret && !string.IsNullOrEmpty(e.Value)))
                item.Value = Conceal(item.Value);
            copy.BuiltIn.ApiKey = Conceal(copy.BuiltIn.ApiKey);

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path));
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonConvert.SerializeObject(copy, Formatting.Indented));
            if (File.Exists(_path))
                File.Replace(temp, _path, null);
            else
                File.Move(temp, _path);
        }

        private string Conceal(string value) => string.IsNullOrEmpty(value) ? value : SecretPrefix + _protector.Protect(value);

        private string Reveal(string value) =>
            value != null && value.StartsWith(SecretPrefix, StringComparison.Ordinal) ? SafeUnprotect(value.Substring(SecretPrefix.Length)) : value;

        private string SafeUnprotect(string value)
        {
            try
            {
                return _protector.Unprotect(value);
            }
            catch (Exception)
            {
                // Файл настроек скопирован на другой компьютер или в другую учётную запись: секрет не расшифровать, пользователь введёт заново.
                return null;
            }
        }
    }
}
