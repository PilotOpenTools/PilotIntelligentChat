using System.ComponentModel.Composition;
using Ascon.Pilot.SDK;

namespace ExampleChatModule
{
    /// <summary>
    /// Стартовый класс модуля: клиент создаёт его при запуске и передаёт сервисы SDK. Здесь модуль один раз регистрирует свой источник
    /// инструментов в чате. Если у пользователя нет модуля чата, регистрация молча пропускается, остальное в модуле работает.
    /// </summary>
    [Export(typeof(IDataPlugin))]
    public sealed class ExampleStartup : IDataPlugin
    {
        [ImportingConstructor]
        public ExampleStartup(IObjectsRepository repository)
        {
            ChatRegistration.Register(() => new ExampleToolSource(repository));
        }
    }
}
