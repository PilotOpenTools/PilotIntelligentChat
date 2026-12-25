using System;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Modules;
using NetIntelligentChat.Core.Tools;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>
    /// Выполняет код чужих модулей на потоке клиента Pilot (<c>HostCalls.RunAsync</c>, <c>ReadPilot</c>, <c>WritePilot</c>): объекты SDK привязаны к нему.
    /// Код модуля получает <c>object[] { IObjectsRepository }</c>. Отмены в Pilot нет, поэтому чат не откатывает то, что модуль успел изменить.
    /// </summary>
    public sealed class PilotModuleCalls : IHostCallExecutor
    {
        private readonly Func<Func<object>, CancellationToken, Task<object>> _onClientThread;
        private readonly Func<bool> _isClientThread;
        private readonly object[] _state;

        /// <param name="onClientThread">Ставит работу в очередь потока клиента. Токен отменяет её, только пока она ждёт.</param>
        /// <param name="isClientThread">Вызывающий код уже на потоке клиента.</param>
        /// <param name="repository"><c>IObjectsRepository</c> подключения, на котором собран чат.</param>
        public PilotModuleCalls(Func<Func<object>, CancellationToken, Task<object>> onClientThread, Func<bool> isClientThread, object repository)
        {
            _onClientThread = onClientThread ?? throw new ArgumentNullException(nameof(onClientThread));
            _isClientThread = isClientThread ?? throw new ArgumentNullException(nameof(isClientThread));
            _state = new[] { repository };
        }

        public async Task<object> RunAsync(HostCall call, Func<object, object> action, string options, CancellationToken cancellation)
        {
            if (options != null)
                throw new ToolFailure("Чат не знает параметр «" + options + "». Обновите PilotIntelligentChat.");
            // Вложенный вызов с потока клиента: очередь ждала бы саму себя.
            if (_isClientThread())
                return Finished(action(_state));
            return await _onClientThread(() => Finished(action(_state)), cancellation).ConfigureAwait(false);
        }

        // Task ушёл бы модели вместо результата, а его продолжение работало бы уже после ответа.
        private static object Finished(object result) => result is Task
            ? throw new InvalidOperationException("Работа на потоке клиента вернула Task. Она должна закончиться до возврата: ожидание вынесите за пределы HostCalls.RunAsync.")
            : result;
    }
}
