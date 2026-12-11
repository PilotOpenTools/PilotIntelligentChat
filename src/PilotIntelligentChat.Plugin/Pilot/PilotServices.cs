using Ascon.Pilot.SDK;

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>
    /// Службы клиента для заданий, чатов и настроек. Каждая подключается необязательной (AllowDefault): если клиент её не отдаёт,
    /// остальной модуль работает, а инструмент отвечает, что службы нет.
    /// </summary>
    internal sealed class PilotServices
    {
        public ITaskModifier Tasks { get; set; }
        public IMessagesRepository Messages { get; set; }
        public IMessageBuilder MessageBuilder { get; set; }
        public IPersonalSettings Settings { get; set; }
    }
}
