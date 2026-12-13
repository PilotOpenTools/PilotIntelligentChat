using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>
    /// Настройки первого запуска чата в Pilot: общие значения чата, кроме режима при открытии. Чат внутри клиента открывается в режиме
    /// «С подтверждением»: инструменты записи (замечания на документы, атрибуты, задания) сразу доступны модели, а каждое изменение
    /// всё равно подтверждается карточкой. Применяется только пока у пользователя нет файла настроек; сохранённый выбор не трогается.
    /// </summary>
    public static class PilotDefaults
    {
        public static ChatSettings FirstRun() => new ChatSettings { DefaultWriteMode = WriteMode.ReadWrite };
    }
}
