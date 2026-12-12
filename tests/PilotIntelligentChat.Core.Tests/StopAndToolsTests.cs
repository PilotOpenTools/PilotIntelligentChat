using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Agent;
using PilotIntelligentChat.Core.Pilot;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>Модель отвечает бесконечно долго: ждёт отмены.</summary>
    internal sealed class HangingHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource<bool> _entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Entered => _entered.Task;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _entered.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return null;
        }
    }

    public class StopAndLoggingTests
    {
        private static BuiltInAgentSettings Settings() => new BuiltInAgentSettings { BaseUrl = "https://api.example.test/v1", ApiKey = "sk-secret-123456" };

        [Fact]
        public async Task Cancel_stops_a_pending_model_request_at_once()
        {
            var handler = new HangingHandler();
            var agent = new BuiltInAgentConnection(new HttpClient(handler), Settings(), "m", "СИСТЕМА",
                new PilotTools(new FakeGateway(), new FakeConfirmations(), new WriteModeSwitch()), new RecordingSink());
            await agent.StartAsync(CancellationToken.None);

            var turn = agent.PromptAsync("вопрос", CancellationToken.None);
            await handler.Entered;
            agent.Cancel();

            var finished = await Task.WhenAny(turn, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.Same(turn, finished);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => turn);
        }

        [Fact]
        public async Task Cancelled_turn_does_not_leave_half_a_turn_in_history()
        {
            var handler = new HangingHandler();
            var agent = new BuiltInAgentConnection(new HttpClient(handler), Settings(), "m", null,
                new PilotTools(new FakeGateway(), new FakeConfirmations(), new WriteModeSwitch()), new RecordingSink());
            await agent.StartAsync(CancellationToken.None);
            var turn = agent.PromptAsync("вопрос", CancellationToken.None);
            await handler.Entered;

            agent.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => turn);

            var history = agent.ExportHistory();
            Assert.Equal(2, history.Count);
            Assert.Equal("user", (string)history[0]["role"]);
            Assert.Equal("assistant", (string)history[1]["role"]);
        }

        [Fact]
        public async Task Current_write_mode_is_told_to_the_model_in_every_request()
        {
            var mode = new WriteModeSwitch();
            var handler = new FakeHandler((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("ок", "stop")));
            var agent = new BuiltInAgentConnection(new HttpClient(handler), Settings(), "m", "СИСТЕМА",
                new PilotTools(new FakeGateway(), new FakeConfirmations(), mode), new RecordingSink());
            await agent.StartAsync(CancellationToken.None);

            await agent.PromptAsync("первый", CancellationToken.None);
            mode.Set(WriteMode.ReadWrite);
            await agent.PromptAsync("второй", CancellationToken.None);

            var first = (string)JObject.Parse(handler.Bodies[0])["messages"][0]["content"];
            var second = (string)JObject.Parse(handler.Bodies[1])["messages"][0]["content"];
            Assert.StartsWith("СИСТЕМА", first);
            Assert.Contains("Read only", first);
            Assert.DoesNotContain("set_attribute", first);
            Assert.Contains("Writing is on now", second);
            Assert.Contains("set_attribute", second);
            Assert.Contains("create_object", second);
        }

        [Fact]
        public async Task Model_requests_and_tool_calls_are_logged_without_arguments_or_texts()
        {
            var log = new List<KeyValuePair<string, object>>();
            var handler = new FakeHandler((i, r, b) => i == 0
                ? FakeHandler.Sse(FakeHandler.ToolDelta(0, "c1", "search_objects", "{\"query\":\"секретное слово\"}"), FakeHandler.TextDelta("", "tool_calls"))
                : FakeHandler.Sse(
                    new { choices = new[] { new { delta = new { content = "ответ с секретом" }, finish_reason = "stop" } }, usage = new { prompt_tokens = 1200, completion_tokens = 30 } }));
            var agent = new BuiltInAgentConnection(new HttpClient(handler), Settings(), "m", "СИСТЕМА",
                new PilotTools(new FakeGateway(), new FakeConfirmations(), new WriteModeSwitch()), new RecordingSink(),
                (name, data) => { lock (log) log.Add(new KeyValuePair<string, object>(name, data)); });
            await agent.StartAsync(CancellationToken.None);

            await agent.PromptAsync("секретный вопрос", CancellationToken.None);

            var names = log.Select(e => e.Key).ToList();
            Assert.Equal(2, names.Count(n => n == "model-request"));
            Assert.Single(names, n => n == "tool-call");
            var text = string.Join("\n", log.Select(e => e.Key + " " + JToken.FromObject(e.Value ?? "").ToString(Newtonsoft.Json.Formatting.None)));
            Assert.Contains("\"tool\":\"search_objects\"", text);
            Assert.Contains("\"promptTokens\":1200", text);
            Assert.DoesNotContain("секрет", text);
            Assert.DoesNotContain("sk-secret", text);
        }

        [Fact]
        public async Task Posts_to_the_model_do_not_wait_for_100_continue()
        {
            var handler = new FakeHandler((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("ок", "stop")));
            await new OpenAiChatClient(new HttpClient(handler), Settings())
                .CompleteAsync("m", new List<JObject> { new JObject { ["role"] = "user", ["content"] = "hi" } }, new List<JObject>(), null, null, CancellationToken.None);

            Assert.Equal(false, handler.Requests[0].Headers.ExpectContinue);
        }
    }

    public class PilotSearchToolsTests
    {
        private static (PilotTools tools, FakeGateway gateway) Create()
        {
            var gateway = new FakeGateway();
            return (new PilotTools(gateway, new FakeConfirmations(), new WriteModeSwitch()), gateway);
        }

        [Fact]
        public async Task Search_by_type_alone_is_allowed()
        {
            var (tools, gateway) = Create();

            var result = await tools.CallAsync("search_objects", new JObject { ["type"] = "project" }, CancellationToken.None);

            Assert.False(result.IsError);
            Assert.Contains("search::project:100", gateway.Calls);
        }

        [Fact]
        public async Task Search_without_query_and_type_explains_what_to_pass()
        {
            var (tools, _) = Create();

            var result = await tools.CallAsync("search_objects", new JObject(), CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Contains("type", result.Text);
        }

        [Fact]
        public void Type_list_is_compact_and_filtered()
        {
            var types = Enumerable.Range(1, 200).Select(i => new TypeBrief { Name = "type_" + i, Title = "Тип номер " + i })
                .Concat(new[] { new TypeBrief { Name = "project", Title = "Проект" }, new TypeBrief { Name = "project_folder", Title = "Папка проектов" } })
                .ToArray();

            var filtered = JObject.Parse((string)PilotTools.CompactTypes(types, "ПРОЕКТ", 60));
            var unfiltered = JObject.Parse((string)PilotTools.CompactTypes(types, null, 60));

            Assert.Equal(202, (int)filtered["total"]);
            Assert.Equal(2, (int)filtered["matched"]);
            Assert.Equal("Проект", (string)filtered["types"]["project"]);
            Assert.Equal(60, ((JObject)unfiltered["types"]).Count);
            Assert.Contains("filter", (string)unfiltered["note"]);
            Assert.True(((string)PilotTools.CompactTypes(types, null, 60)).Length < 4000);
        }

        [Fact]
        public async Task List_types_tool_accepts_filter_and_max()
        {
            var (tools, _) = Create();

            var result = await tools.CallAsync("list_types", new JObject { ["filter"] = "проект", ["max"] = 5 }, CancellationToken.None);

            Assert.False(result.IsError);
            Assert.Contains("\"project\"", result.Text.Replace("Project", "project"));
        }
    }
}
