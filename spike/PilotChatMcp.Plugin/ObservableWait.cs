using System;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace PilotChatMcp
{
    internal static class ObservableWait
    {
        // Подписка и отписка на UI-потоке. true - условие выполнено или поток завершился, false - таймаут.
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
                await ui.InvokeAsync(subscription.Dispose).Task.ConfigureAwait(false);
            }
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
                    if (_tcs.Task.IsCompleted) return;
                    try
                    {
                        if (_onNext(value)) _tcs.TrySetResult(true);
                    }
                    catch (Exception ex)
                    {
                        _tcs.TrySetException(ex);
                    }
                }
            }

            public void OnError(Exception error) =>
                _tcs.TrySetException(new ToolException("Pilot SDK сообщил об ошибке: " + (error?.Message ?? "без описания")));

            public void OnCompleted() => _tcs.TrySetResult(true);
        }
    }
}
