using System;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>
    /// Когда модуль должен собрать чат заново. Клиент Pilot при смене базы или при повторном входе уничтожает старое подключение и создаёт расширения
    /// заново с новыми службами (хранилище объектов, поиск, вкладки). Чат, собранный на старых службах, продолжает отвечать на лёгкие вызовы
    /// (кто я, что выбрано), а любая загрузка объекта или поиск молча висят до таймаута. Решение вынесено сюда без зависимостей от SDK, чтобы его проверял тест на Linux.
    /// </summary>
    public static class HostRestart
    {
        /// <summary>Службы клиента заменены другим подключением той же базы (повторный вход, переподключение).</summary>
        public const string RepositoryReplaced = "repository-replaced";

        /// <summary>Клиент подключён к другой базе или серверу.</summary>
        public const string DatabaseChanged = "database-changed";

        /// <summary>Строка подключения для сравнения: сервер и база без пароля и регистра.</summary>
        public static string ConnectionKey(string host, string database) => ((host ?? "").Trim() + "/" + (database ?? "").Trim()).ToLowerInvariant();

        /// <summary>
        /// Причина пересоздать чат (<see cref="RepositoryReplaced"/> или <see cref="DatabaseChanged"/>) или null: оставить текущий.
        /// Хранилище объектов узнаётся по ссылке: новое подключение даёт новый экземпляр даже к той же базе.
        /// </summary>
        public static string Reason(object currentRepository, string currentConnection, object newRepository, string newConnection)
        {
            if (newRepository == null)
                return null;
            var sameConnection = string.Equals(currentConnection ?? "", newConnection ?? "", StringComparison.Ordinal);
            if (!ReferenceEquals(currentRepository, newRepository))
                return sameConnection ? RepositoryReplaced : DatabaseChanged;
            return sameConnection ? null : DatabaseChanged;
        }
    }
}
