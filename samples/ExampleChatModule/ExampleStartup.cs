using System.ComponentModel.Composition;
using Ascon.Pilot.SDK;
using NetIntelligentChat.Core.Extensibility;

namespace ExampleChatModule
{
    /// <summary>
    /// Стартовый класс модуля: клиент создаёт его при запуске. Здесь модуль один раз публикует свой источник
    /// инструментов. Публикация идёт строками через данные домена приложения: она не зависит от порядка загрузки модулей, а если
    /// у пользователя нет модуля чата, просто никого не ждёт.
    /// </summary>
    [Export(typeof(IDataPlugin))]
    public sealed class ExampleStartup : IDataPlugin
    {
        public ExampleStartup()
        {
            ChatToolSources.Register(new ExampleToolSource());
        }
    }
}
