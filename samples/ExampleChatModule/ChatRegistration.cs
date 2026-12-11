using System;
using System.IO;
using System.Runtime.CompilerServices;
using NetIntelligentChat.Core.Extensibility;

namespace ExampleChatModule
{
    /// <summary>
    /// Регистрация источника в чате, устойчивая к порядку загрузки модулей и к отсутствию модуля чата.
    /// Ссылка на типы чата разрешается, когда JIT компилирует метод, который их использует. Поэтому она вынесена в отдельный метод
    /// с NoInlining: если сборки чата ещё нет, исключение ловит <see cref="Register"/>, а не стартовый класс модуля.
    /// </summary>
    internal static class ChatRegistration
    {
        private const string ChatAssembly = "PilotIntelligentChat.ext2";
        private static readonly object Gate = new object();
        private static bool _done;

        public static void Register(Func<object> createSource)
        {
            // Сначала подписка, потом попытка: если чат загрузится между ними, регистрация всё равно произойдёт.
            AppDomain.CurrentDomain.AssemblyLoad += (s, e) =>
            {
                if (string.Equals(e.LoadedAssembly.GetName().Name, ChatAssembly, StringComparison.OrdinalIgnoreCase))
                    TryRegister(createSource);
            };
            TryRegister(createSource);
        }

        private static void TryRegister(Func<object> createSource)
        {
            lock (Gate)
            {
                if (_done)
                    return;
                try
                {
                    RegisterCore(createSource);
                    _done = true;
                }
                catch (Exception ex) when (ex is TypeLoadException || ex is FileNotFoundException || ex is FileLoadException)
                {
                    // Модуля чата нет (или он ещё не загружен): повторим, когда он появится в домене.
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RegisterCore(Func<object> createSource) => ChatToolSources.Register((IChatToolSource)createSource());
    }
}
