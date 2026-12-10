using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;

namespace PilotChatMcp
{
    internal enum Decision
    {
        Approved,
        Rejected,
        Timeout,
        Cancelled,
    }

    internal sealed class ConfirmationItem
    {
        private readonly TaskCompletionSource<Decision> _tcs = new TaskCompletionSource<Decision>(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConfirmationItem(string text)
        {
            Text = text;
        }

        public string Text { get; }
        public Task<Decision> Task => _tcs.Task;
        public void Resolve(Decision decision) => _tcs.TrySetResult(decision);
    }

    internal sealed class Confirmations
    {
        private readonly Host _host;
        public readonly ObservableCollection<ConfirmationItem> Pending = new ObservableCollection<ConfirmationItem>();
        public int OpenViews;

        public Confirmations(Host host)
        {
            _host = host;
        }

        public async Task<Decision> RequestAsync(string text, TimeSpan timeout)
        {
            var item = new ConfirmationItem(text);
            await _host.Ui.InvokeAsync(() =>
            {
                Pending.Add(item);
                // Вкладку открываем сами, чтобы пользователь увидел запрос, даже если закрыл её.
                if (OpenViews == 0)
                    _host.Tabs.OpenTabPage("PilotChat MCP", new HostView(_host), true);
            }).Task.ConfigureAwait(false);

            var done = await System.Threading.Tasks.Task.WhenAny(item.Task, System.Threading.Tasks.Task.Delay(timeout)).ConfigureAwait(false);
            if (done != item.Task)
                item.Resolve(Decision.Timeout);
            await _host.Ui.InvokeAsync(() => Pending.Remove(item)).Task.ConfigureAwait(false);
            return await item.Task.ConfigureAwait(false);
        }

        public void CancelAll(string reason)
        {
            foreach (var item in Pending.ToArray())
                item.Resolve(Decision.Cancelled);
        }
    }

    // Вкладка модуля: запросы подтверждения сверху, журнал вызовов ниже. Разметка в коде, чтобы спайк обходился без XAML.
    internal sealed class HostView : DockPanel
    {
        private readonly Host _host;
        private readonly StackPanel _requests = new StackPanel { Margin = new Thickness(8) };

        public HostView(Host host)
        {
            _host = host;
            var title = new TextBlock
            {
                Text = "PilotChat MCP (спайк): журнал вызовов агента. Запись выполняется только после вашего подтверждения.",
                Margin = new Thickness(8, 8, 8, 0),
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            };
            SetDock(title, Dock.Top);
            SetDock(_requests, Dock.Top);
            var log = new ListBox { ItemsSource = host.Log.Lines, FontFamily = new FontFamily("Consolas"), FontSize = 11, Margin = new Thickness(8) };
            AutomationProperties.SetAutomationId(log, "PilotChatMcpLog");
            Children.Add(title);
            Children.Add(_requests);
            Children.Add(log);

            Loaded += (s, e) =>
            {
                _host.Confirmations.OpenViews++;
                _host.Confirmations.Pending.CollectionChanged += OnPendingChanged;
                Rebuild();
            };
            Unloaded += (s, e) =>
            {
                _host.Confirmations.OpenViews--;
                _host.Confirmations.Pending.CollectionChanged -= OnPendingChanged;
            };
        }

        private void OnPendingChanged(object sender, NotifyCollectionChangedEventArgs e) => Rebuild();

        private void Rebuild()
        {
            _requests.Children.Clear();
            foreach (var item in _host.Confirmations.Pending)
            {
                var approve = new Button { Content = "Подтвердить", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
                var reject = new Button { Content = "Отклонить", Padding = new Thickness(12, 4, 12, 4) };
                // AutomationId для UI-проверки инструментом PilotUITesting (Inspector click "id=...")
                AutomationProperties.SetAutomationId(approve, "PilotChatMcpApprove");
                AutomationProperties.SetAutomationId(reject, "PilotChatMcpReject");
                var current = item;
                approve.Click += (s, e) => current.Resolve(Decision.Approved);
                reject.Click += (s, e) => current.Resolve(Decision.Rejected);
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
                buttons.Children.Add(approve);
                buttons.Children.Add(reject);
                var body = new StackPanel();
                body.Children.Add(new TextBlock { Text = "Агент просит изменить данные:", FontWeight = FontWeights.SemiBold });
                body.Children.Add(new TextBlock { Text = item.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
                body.Children.Add(buttons);
                _requests.Children.Add(new Border
                {
                    Child = body,
                    BorderBrush = Brushes.DarkOrange,
                    BorderThickness = new Thickness(2),
                    Padding = new Thickness(8),
                    Margin = new Thickness(0, 0, 0, 8),
                });
            }
        }
    }
}
