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

        /// <summary>Чем закончилось ожидание с запасным путём: <see cref="Path"/> говорит, какая подписка отдала ответ.</summary>
        public sealed class FallbackResult
        {
            /// <summary>true: условие выполнено или поток завершился.</summary>
            public bool Done;

            /// <summary>
            /// «primary»: ответила основная подписка; «fallback»: запасная (основная молчала дольше <c>fallbackAfter</c>); «fallback-after-error»: основная бросила
            /// исключение; «timeout»: не ответила ни одна; «error»: ошибка у обеих.
            /// </summary>
            public string Path = "timeout";

            /// <summary>Сообщения об исключениях подписок (имя типа и текст), если они были.</summary>
            public string PrimaryError;
            public string FallbackError;
            public long Ms;
        }

        /// <summary>
        /// Ждёт ответ основной подписки; если она молчит дольше <paramref name="fallbackAfter"/> или бросила исключение, подписывается ещё и запасным способом
        /// (старый метод SDK) и ждёт того, кто ответит первым. Нужен клиентам, где «новый» метод подписки не отдаёт данные.
        /// Обе подписки передают значения одному обработчику под общей блокировкой.
        /// </summary>
        public static async Task<FallbackResult> RunWithFallbackAsync<T>(Dispatcher ui, Func<IObservable<T>> primary, Func<IObservable<T>> fallback,
            Func<T, bool> onNext, TimeSpan fallbackAfter, TimeSpan timeout)
        {
            var result = new FallbackResult();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var gate = new object();
            var finished = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var primaryFailed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var fallbackFailed = false;

            IObserver<T> Make(string path, bool isPrimary) => new Observer<T>(value =>
            {
                lock (gate)
                {
                    if (finished.Task.IsCompleted)
                        return false;
                    if (onNext(value))
                        finished.TrySetResult(path);
                    return false;
                }
            }, error =>
            {
                lock (gate)
                {
                    if (isPrimary)
                    {
                        result.PrimaryError = Describe(error);
                        primaryFailed.TrySetResult(true);
                    }
                    else
                    {
                        result.FallbackError = Describe(error);
                        fallbackFailed = true;
                    }
                    if (result.PrimaryError != null && (fallbackFailed || result.FallbackError != null))
                        finished.TrySetResult("error");
                }
            }, () =>
            {
                lock (gate)
                    finished.TrySetResult(path);
            });

            var subscriptions = new System.Collections.Generic.List<IDisposable>();
            async Task Subscribe(Func<IObservable<T>> source, string path, bool isPrimary)
            {
                try
                {
                    var subscription = await ui.InvokeAsync(() => source().Subscribe(Make(path, isPrimary))).Task.ConfigureAwait(false);
                    lock (gate)
                        subscriptions.Add(subscription);
                }
                catch (Exception ex) when (!(ex is TaskCanceledException))
                {
                    lock (gate)
                    {
                        if (isPrimary)
                        {
                            result.PrimaryError = Describe(ex);
                            primaryFailed.TrySetResult(true);
                        }
                        else
                        {
                            result.FallbackError = Describe(ex);
                            fallbackFailed = true;
                        }
                        if (result.PrimaryError != null && result.FallbackError != null)
                            finished.TrySetResult("error");
                    }
                }
            }

            try
            {
                await Subscribe(primary, "primary", true).ConfigureAwait(false);
                if (!finished.Task.IsCompleted)
                    await Task.WhenAny(finished.Task, primaryFailed.Task, Task.Delay(fallbackAfter)).ConfigureAwait(false);
                if (!finished.Task.IsCompleted)
                {
                    var afterError = primaryFailed.Task.IsCompleted;
                    await Subscribe(fallback, afterError ? "fallback-after-error" : "fallback", false).ConfigureAwait(false);
                    var remaining = timeout - clock.Elapsed;
                    if (!finished.Task.IsCompleted && remaining > TimeSpan.Zero)
                        await Task.WhenAny(finished.Task, Task.Delay(remaining)).ConfigureAwait(false);
                }
                if (finished.Task.IsCompleted)
                {
                    result.Path = finished.Task.Result;
                    result.Done = result.Path != "error";
                }
            }
            finally
            {
                result.Ms = clock.ElapsedMilliseconds;
                System.Collections.Generic.List<IDisposable> toDispose;
                lock (gate)
                    toDispose = new System.Collections.Generic.List<IDisposable>(subscriptions);
                foreach (var subscription in toDispose)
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
            return result;
        }

        private static string Describe(Exception error) => error == null ? "без описания" : error.GetType().Name + ": " + error.Message;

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
            private readonly Action<Exception> _onError;
            private readonly Action _onCompleted;
            private readonly TaskCompletionSource<bool> _tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public Observer(Func<T, bool> onNext, Action<Exception> onError = null, Action onCompleted = null)
            {
                _onNext = onNext;
                _onError = onError;
                _onCompleted = onCompleted;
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

            public void OnError(Exception error)
            {
                if (_onError != null)
                {
                    _onError(error);
                    return;
                }
                _tcs.TrySetException(new PilotToolException("Pilot SDK сообщил об ошибке: " + (error?.Message ?? "без описания")));
            }

            public void OnCompleted()
            {
                if (_onCompleted != null)
                {
                    _onCompleted();
                    return;
                }
                _tcs.TrySetResult(true);
            }
        }
    }
}
