using Ascon.Pilot.SDK;

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>
    /// Службы клиента для чатов и настроек. Каждая подключается необязательной (AllowDefault): если клиент её не отдаёт,
    /// остальной модуль работает, а инструмент отвечает, что службы нет.
    /// </summary>
    internal sealed class PilotServices
    {
        public IMessagesRepository Messages { get; set; }
        public IMessageBuilder MessageBuilder { get; set; }
        public IPilotServiceProvider Services { get; set; }
        public IPersonalSettings Settings { get; set; }
    }
}
