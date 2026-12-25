using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Modules;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using Newtonsoft.Json.Linq;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>Инструменты чужих модулей Pilot: что видят внешние агенты чата и как код модуля попадает на поток клиента.</summary>
    [Collection("Pilot Code Mode")]
    public sealed class PilotModuleToolsTests : IDisposable
    {
        private readonly FakeGateway _gateway = new FakeGateway();
        private readonly FakeConfirmations _cards = new FakeConfirmations();
        private readonly WriteModeSwitch _mode = new WriteModeSwitch(WriteMode.ReadOnly);
        private readonly ChatSettings _settings = new ChatSettings();
        private readonly ClientThread _client = new ClientThread();
        private readonly object _repository = new object();
        private readonly Module _module = new Module();
        private readonly ConnectedTools _connected;
        private readonly PilotTools _pilot;
        private readonly PilotExternalTools _external;

        public PilotModuleToolsTests()
        {
            var registry = new ChatToolSourceRegistry();
            registry.Register(_module);
            _settings.ToolGroups[ChatSettings.ToolSourceKey(_module.Id)] = true;
            _connected = new ConnectedTools(registry, () => _settings, _mode, _cards, null,
                new PilotModuleCalls(_client.InvokeAsync, () => _client.IsCurrent, _repository), TimeSpan.FromSeconds(20));
            _connected.Refresh();
            _pilot = new PilotTools(_gateway, _cards, _mode);
            _external = new PilotExternalTools(_pilot).With(_connected);
        }

        public void Dispose() => _client.Dispose();

        private Task<McpToolResult> Call(string name, JObject args = null) => _external.CallAsync(name, args ?? new JObject(), CancellationToken.None);

        private Task<McpToolResult> Script(string code) => Call("execute", new JObject { ["code"] = code });

        [Fact]
        public async Task Agents_reach_module_tools_directly_and_from_a_script()
        {
            var names = _external.ListTools().Select(t => t.Name).ToArray();
            Assert.Contains("crm_state", names);
            Assert.DoesNotContain("crm_save", names);
            Assert.Equal(new[] { "search", "execute" }, names.Skip(names.Length - 2));
            Assert.Equal(names.Length, names.Distinct().Count());
            Assert.Contains("crm_save", _external.AllTools.Select(t => t.Name));

            Assert.Equal("ok", (await Call("crm_state")).Text);
            var both = await Script("return (await tools.whoami({})).login + ' ' + await tools.crm_state({});");
            Assert.False(both.IsError, both.Text);
            Assert.Equal("demo ok", both.Text);
        }

        [Fact]
        public async Task Module_writes_follow_the_access_mode_and_the_card()
        {
            var hidden = await Call("crm_save");
            Assert.True(hidden.IsError);
            Assert.Equal(WriteModeSwitch.ReadOnlyRefusal, hidden.Text);
            Assert.Empty(_cards.Requests);

            _mode.Set(WriteMode.ReadWrite);
            _cards.Decision = ConfirmationDecision.Rejected;
            Assert.True((await Call("crm_save")).IsDeclined);
            Assert.Equal(0, _module.Saved);

            _cards.Decision = ConfirmationDecision.Approved;
            Assert.False((await Call("crm_save")).IsError);
            Assert.Equal(1, _module.Saved);
            Assert.All(_cards.Requests, r => Assert.Contains("CRM", r.Title));
        }

        [Fact]
        public async Task Switched_off_module_loses_its_tools_at_once()
        {
            _settings.ToolGroups[ChatSettings.ToolSourceKey(_module.Id)] = false;

            Assert.DoesNotContain("crm_state", _external.ListTools().Select(t => t.Name));
            Assert.True((await Call("crm_state")).IsError);
        }

        [Fact]
        public void External_mcp_does_not_get_module_tools() =>
            Assert.DoesNotContain(new PilotExternalTools(_pilot).AllTools, t => t.Name.StartsWith("crm_", StringComparison.Ordinal));

        [Fact]
        public void Mode_change_is_reported_for_both_sets_and_can_be_unsubscribed()
        {
            var changes = 0;
            EventHandler count = (s, e) => changes++;
            _external.ToolsChanged += count;
            _mode.Set(WriteMode.ReadWrite);
            Assert.True(changes > 0);
            _external.ToolsChanged -= count;
            changes = 0;
            _mode.Set(WriteMode.ReadOnly);
            Assert.Equal(0, changes);
        }

        [Fact]
        public void Steps_are_labelled_by_what_the_script_does()
        {
            Assert.EndsWith(": get_object, crm_state", _external.Describe("execute",
                new JObject { ["code"] = "const o = await tools.get_object({id:'1'}); return tools.crm_state({});" }));
            Assert.EndsWith(": remarks", _external.Describe("search", new JObject { ["code"] = "async () => search('remarks')" }));
            Assert.Contains("CRM", _external.Describe("crm_state", new JObject()));
            Assert.Null(_external.Describe("whoami", new JObject()));
        }

        [Fact]
        public async Task Module_code_runs_on_the_client_thread_with_the_repository()
        {
            var answer = await Call("crm_client");

            Assert.False(answer.IsError, answer.Text);
            Assert.Equal(_client.Id, _module.RanOn);
            Assert.Same(_repository, Assert.Single(_module.State));
        }

        [Fact]
        public async Task Nested_call_runs_at_once() => Assert.Equal("inner", (await Call("crm_nested")).Text);

        [Fact]
        public async Task Card_is_prepared_on_the_client_thread_before_the_user_agrees()
        {
            _mode.Set(WriteMode.ReadWrite);
            _cards.Decision = ConfirmationDecision.Rejected;

            Assert.True((await Call("crm_client_write")).IsDeclined);

            Assert.Equal(_client.Id.ToString(), Assert.Single(Assert.Single(_cards.Requests).Lines));
            Assert.Equal(0, _module.Saved);
        }

        [Theory]
        [InlineData("crm_option", "PilotIntelligentChat")]
        [InlineData("crm_task", "HostCalls.RunAsync")]
        [InlineData("crm_failure", "нет связи")]
        public async Task Mistakes_and_failures_reach_the_model_as_text(string tool, string expected)
        {
            var answer = await Call(tool);

            Assert.True(answer.IsError);
            Assert.Contains(expected, answer.Text);
        }

        [Fact]
        public async Task Stop_withdraws_work_that_still_waits_for_the_client()
        {
            using var busy = new ManualResetEventSlim();
            using var stop = new CancellationTokenSource();
            var blocker = _client.InvokeAsync(() => { busy.Wait(); return null; }, CancellationToken.None);

            var call = _external.CallAsync("crm_client", new JObject(), stop.Token);
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
            busy.Set();
            await blocker;
            await _client.InvokeAsync(() => null, CancellationToken.None);

            Assert.Equal(0, _module.RanOn);
        }

        private sealed class Module : IChatToolSource
        {
            public int Saved { get; private set; }
            public int RanOn { get; private set; }
            public object[] State { get; private set; }

            public string Id => "crm";
            public string Title => "CRM";
            public string Description => "Модуль для проверки.";

            public void DescribeTools(IChatToolBuilder tools)
            {
                var none = ToolArgs.Schema(new JObject());
                Func<JObject, CancellationToken, Task<object>> save = (args, ct) => { Saved++; return Task.FromResult<object>("saved"); };
                tools
                    .Read("state", "Состояние", none, (args, ct) => Task.FromResult<object>("ok"))
                    .Write("save", "Сохранить", none, args => new ConfirmationRequest { Title = "сохранить", Lines = new[] { "x" } }, save)
                    .Read("client", "На потоке клиента", none, (args, ct) => HostCalls.RunAsync(state =>
                    {
                        RanOn = Environment.CurrentManagedThreadId;
                        State = (object[])state;
                        return "ok";
                    }, ct))
                    .Read("nested", "Вложенный вызов", none, (args, ct) => HostCalls.RunAsync(outer =>
                        HostCalls.RunAsync(inner => "inner", ct).GetAwaiter().GetResult(), ct))
                    .Write("client_write", "Карточка с потока клиента", none, async (args, ct) => (ConfirmationRequest)await HostCalls.RunAsync(state =>
                        new ConfirmationRequest { Title = "записать", Lines = new[] { Environment.CurrentManagedThreadId.ToString() } }, ct), save)
                    .Read("option", "Неизвестный параметр", none, (args, ct) => HostCalls.RunAsync(state => null, ct, "no-such-option"))
                    .Read("task", "Возвращает Task", none, (args, ct) => HostCalls.RunAsync(state => Task.Delay(1), ct))
                    .Read("failure", "Ошибка", none, (args, ct) => HostCalls.RunAsync(state => throw new ToolFailure("нет связи"), ct));
            }
        }

        /// <summary>Очередь одного потока вместо Dispatcher клиента.</summary>
        private sealed class ClientThread : IDisposable
        {
            private readonly BlockingCollection<Action> _queue = new BlockingCollection<Action>();
            private readonly Thread _thread;

            public ClientThread()
            {
                _thread = new Thread(() =>
                {
                    foreach (var work in _queue.GetConsumingEnumerable())
                        work();
                }) { IsBackground = true };
                _thread.Start();
            }

            public int Id => _thread.ManagedThreadId;

            public bool IsCurrent => Thread.CurrentThread == _thread;

            public Task<object> InvokeAsync(Func<object> work, CancellationToken cancellation)
            {
                var task = new Task<object>(work, cancellation);
                _queue.Add(() =>
                {
                    if (!task.IsCanceled)
                        task.RunSynchronously();
                });
                return task;
            }

            public void Dispose() => _queue.CompleteAdding();
        }
    }
}
