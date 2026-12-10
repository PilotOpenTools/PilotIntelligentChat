using System;
using System.Threading.Tasks;
using System.Windows.Threading;
using PilotIntelligentChat.Core.Pilot;

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>Ожидание ответа Pilot SDK, который приходит через IObservable. Подписка и отписка идут в UI-потоке клиента.</summary>
    internal static class ObservableWait
    {
        /// <returns>true: условие выполнено или поток завершился; false: таймаут.</returns>
        public static async Task<bool> RunAsync<T>(Dispatcher ui, Func<IObservable<T>> source, Func<T, bool> onNext, TimeSpan timeout)
        {
            var observer = new Observer<T>(onNext);
            var subscription = await ui.InvokeAsync(() => source().Subscribe(observer)).Task.ConfigureAwait(false);
            try
            {
                var done = await Task.WhenAny(observer.Completion, Task.Delay(timeout)).ConfigureAwait(false);
                if (done != observer.Completion)
                    return false;
                await observer.Completion.ConfigureAwait(false);
                return true;
            }
            finally
            {
                try
                {
                    await ui.InvokeAsync(subscription.Dispose).Task.ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is TaskCanceledException || ex is InvalidOperationException)
                {
                    // Клиент закрывается: диспетчер уже остановлен, подписка исчезнет вместе с ним.
                }
            }
        }

        /// <summary>
        /// Собирает всё, что пришло по подписке: до завершения потока, до паузы <paramref name="idle"/> без новых элементов
        /// (пустая история объекта тоже даёт паузу) или до общего таймаута. Нужен потокам, которые не сообщают, что закончили.
        /// </summary>
        public static async Task<System.Collections.Generic.List<T>> CollectAsync<T>(Dispatcher ui, Func<IObservable<T>> source, TimeSpan idle, TimeSpan total)
        {
            var items = new System.Collections.Generic.List<T>();
            var lastItem = System.Diagnostics.Stopwatch.StartNew();
            var observer = new Observer<T>(item =>
            {
                lock (items)
                    items.Add(item);
                lastItem.Restart();
                return false;
            });
            var subscription = await ui.InvokeAsync(() => source().Subscribe(observer)).Task.ConfigureAwait(false);
            try
            {
                var overall = System.Diagnostics.Stopwatch.StartNew();
                while (!observer.Completion.IsCompleted && overall.Elapsed < total && lastItem.Elapsed < idle)
                    await Task.WhenAny(observer.Completion, Task.Delay(100)).ConfigureAwait(false);
                if (observer.Completion.IsFaulted)
                    await observer.Completion.ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    await ui.InvokeAsync(subscription.Dispose).Task.ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is TaskCanceledException || ex is InvalidOperationException)
                {
                    // Клиент закрывается: диспетчер уже остановлен.
                }
            }
            lock (items)
                return new System.Collections.Generic.List<T>(items);
        }

        private sealed class Observer<T> : IObserver<T>
        {
            private readonly object _gate = new object();
            private readonly Func<T, bool> _onNext;
            private readonly TaskCompletionSource<bool> _tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public Observer(Func<T, bool> onNext)
            {
                _onNext = onNext;
            }

            public Task Completion => _tcs.Task;

            public void OnNext(T value)
            {
                lock (_gate)
                {
                    if (_tcs.Task.IsCompleted)
                        return;
                    try
                    {
                        if (_onNext(value))
                            _tcs.TrySetResult(true);
                    }
                    catch (Exception ex)
                    {
                        _tcs.TrySetException(ex);
                    }
                }
            }

            public void OnError(Exception error) =>
                _tcs.TrySetException(new PilotToolException("Pilot SDK сообщил об ошибке: " + (error?.Message ?? "без описания")));

            public void OnCompleted() => _tcs.TrySetResult(true);
        }
    }
}
