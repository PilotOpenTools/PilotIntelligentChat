using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Chat;
using PilotIntelligentChat.Core.Pilot;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    public class OpenAiChatClientTests
    {
        private static BuiltInAgentSettings Settings() => new BuiltInAgentSettings { BaseUrl = "https://api.example.test/v1", ApiKey = "sk-secret-123456" };

        private static Task<ModelResponse> Ask(FakeHandler handler, BuiltInAgentSettings settings, Action<string> onText = null, CancellationToken ct = default) =>
            new OpenAiChatClient(new HttpClient(handler), settings).CompleteAsync("m", new List<JObject> { new JObject { ["role"] = "user", ["content"] = "hi" } },
                new List<JObject>(), onText, null, ct);

        [Theory]
        [InlineData("https://api.openai.com/v1", "https://api.openai.com/v1/chat/completions")]
        [InlineData("https://api.openai.com/v1/", "https://api.openai.com/v1/chat/completions")]
        [InlineData("http://localhost:11434/v1/chat/completions", "http://localhost:11434/v1/chat/completions")]
        public void Endpoint_is_built_from_base_url(string input, string expected) => Assert.Equal(expected, OpenAiChatClient.EndpointOf(input).ToString());

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("ftp://x")]
        [InlineData("not a url")]
        public void Bad_base_url_is_rejected_with_readable_error(string input) => Assert.Throws<AgentException>(() => OpenAiChatClient.EndpointOf(input));

        [Fact]
        public async Task Streamed_text_is_delivered_in_pieces_and_joined()
        {
            var handler = new FakeHandler((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("При"), FakeHandler.TextDelta("вет"), FakeHandler.TextDelta("", "stop")));
            var pieces = new List<string>();

            var response = await Ask(handler, Settings(), pieces.Add);

            Assert.Equal(new[] { "При", "вет" }, pieces);
            Assert.Equal("Привет", response.Content);
            Assert.Equal("stop", response.FinishReason);
            Assert.Empty(response.ToolCalls);
        }

        [Fact]
        public async Task Tool_call_arguments_streamed_in_fragments_are_reassembled()
        {
            var handler = new FakeHandler((i, r, b) => FakeHandler.Sse(
                FakeHandler.ToolDelta(0, "call_1", "search_objects", "{\"que"),
                FakeHandler.ToolDelta(0, null, null, "ry\":\"проект\"}"),
                FakeHandler.ToolDelta(1, "call_2", "whoami", "{}"),
                FakeHandler.TextDelta("", "tool_calls")));

            var response = await Ask(handler, Settings());

            Assert.Equal(2, response.ToolCalls.Count);
            Assert.Equal("call_1", response.ToolCalls[0].Id);
            Assert.Equal("search_objects", response.ToolCalls[0].Name);
            Assert.Equal("{\"query\":\"проект\"}", response.ToolCalls[0].Arguments);
            Assert.Equal("whoami", response.ToolCalls[1].Name);
        }

        [Fact]
        public async Task Reasoning_content_is_collected_separately()
        {
            var handler = new FakeHandler((i, r, b) => FakeHandler.Sse(
                new { choices = new[] { new { delta = new { reasoning_content = "думаю" }, finish_reason = (string)null } } },
                FakeHandler.TextDelta("ответ", "stop")));

            var response = await Ask(handler, Settings());

            Assert.Equal("думаю", response.Reasoning);
            Assert.Equal("ответ", response.Content);
        }

        [Fact]
        public async Task Server_that_ignores_streaming_is_read_as_plain_json()
        {
            var handler = new FakeHandler((i, r, b) => FakeHandler.Json(HttpStatusCode.OK,
                "{\"choices\":[{\"message\":{\"content\":\"целиком\",\"tool_calls\":[{\"id\":\"c\",\"function\":{\"name\":\"whoami\",\"arguments\":\"{}\"}}]},\"finish_reason\":\"tool_calls\"}]}"));
            var pieces = new List<string>();

            var response = await Ask(handler, Settings(), pieces.Add);

            Assert.Equal("целиком", response.Content);
            Assert.Equal(new[] { "целиком" }, pieces);
            Assert.Equal("whoami", response.ToolCalls.Single().Name);
        }

        [Fact]
        public async Task Request_carries_key_headers_model_and_tools()
        {
            var handler = new FakeHandler((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("ok", "stop")));
            var settings = Settings();
            settings.Headers.Add(new EnvVarSetting { Name = "api-key", Value = "azure-key-999999", Secret = true });
            settings.Temperature = 0.2;
            var client = new OpenAiChatClient(new HttpClient(handler), settings);
            var tools = new List<JObject> { new JObject { ["type"] = "function", ["function"] = new JObject { ["name"] = "whoami" } } };

            await client.CompleteAsync("gpt-x", new List<JObject> { new JObject { ["role"] = "user", ["content"] = "hi" } }, tools, null, null, CancellationToken.None);

            var request = handler.Requests.Single();
            Assert.Equal("Bearer", request.Headers.Authorization.Scheme);
            Assert.Equal("sk-secret-123456", request.Headers.Authorization.Parameter);
            Assert.Equal("azure-key-999999", request.Headers.GetValues("api-key").Single());
            var body = JObject.Parse(handler.Bodies.Single());
            Assert.Equal("gpt-x", (string)body["model"]);
            Assert.True((bool)body["stream"]);
            Assert.Equal(0.2, (double)body["temperature"]);
            Assert.Equal("whoami", (string)body["tools"][0]["function"]["name"]);
        }

        [Fact]
        public async Task No_key_means_no_authorization_header()
        {
            var handler = new FakeHandler((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("ok", "stop")));
            var settings = new BuiltInAgentSettings { BaseUrl = "http://localhost:11434/v1" };

            await Ask(handler, settings);

            Assert.Null(handler.Requests.Single().Headers.Authorization);
        }

        [Theory]
        [InlineData(401, "{\"error\":{\"message\":\"Invalid key\"}}", "Проверьте ключ API", "Invalid key")]
        [InlineData(404, "{\"error\":{\"message\":\"model not found\"}}", "адрес API и имя модели", "model not found")]
        [InlineData(429, "{\"error\":\"too many\"}", "лимит", "too many")]
        [InlineData(500, "upstream down", "стороне провайдера", "upstream down")]
        public async Task Http_errors_become_readable_messages_without_leaking_the_key(int status, string body, string hint, string detail)
        {
            var handler = new FakeHandler((i, r, b) => FakeHandler.Json((HttpStatusCode)status, body));

            var ex = await Assert.ThrowsAsync<AgentException>(() => Ask(handler, Settings()));

            Assert.Contains(hint, ex.Message);
            Assert.Contains(detail, ex.Message);
            Assert.Contains(status.ToString(), ex.Message);
            Assert.DoesNotContain("sk-secret", ex.Message);
        }

        [Fact]
        public async Task Error_inside_stream_is_reported()
        {
            var handler = new FakeHandler((i, r, b) => FakeHandler.Sse("{\"error\":{\"message\":\"overloaded\"}}"));

            var ex = await Assert.ThrowsAsync<AgentException>(() => Ask(handler, Settings()));

            Assert.Contains("overloaded", ex.Message);
        }

        [Fact]
        public async Task Network_failure_is_reported_without_key()
        {
            var handler = new FakeHandler((i, r, b) => throw new HttpRequestException("Нет такого хоста"));

            var ex = await Assert.ThrowsAsync<AgentException>(() => Ask(handler, Settings()));

            Assert.Contains("Не удалось подключиться", ex.Message);
            Assert.DoesNotContain("sk-secret", ex.Message);
        }

        [Fact]
        public async Task Cancellation_surfaces_as_OperationCanceled()
        {
            using (var cts = new CancellationTokenSource())
            {
                var handler = new FakeHandler((i, r, b) =>
                {
                    cts.Cancel();
                    throw new OperationCanceledException(cts.Token);
                });

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Ask(handler, Settings(), null, cts.Token));
            }
        }
    }

    public class BuiltInAgentConnectionTests
    {
        private static readonly Guid SomeId = Guid.Parse("33333333-3333-3333-3333-333333333333");

        private sealed class Rig
        {
            public FakeGateway Gateway = new FakeGateway();
            public FakeConfirmations Confirmations = new FakeConfirmations();
            public WriteModeSwitch Mode = new WriteModeSwitch();
            public RecordingSink Sink = new RecordingSink();
            public BuiltInAgentSettings Settings = new BuiltInAgentSettings { BaseUrl = "https://api.example.test/v1", ApiKey = "sk-secret-123456" };
            public BuiltInAgentConnection Agent;
            public FakeHandler Handler;

            public Rig(Func<int, HttpRequestMessage, string, HttpResponseMessage> script, string model = "m")
            {
                Handler = new FakeHandler(script);
                Agent = new BuiltInAgentConnection(new HttpClient(Handler), Settings, model, "СИСТЕМА", new PilotTools(Gateway, Confirmations, Mode), Sink, toolLabel: "pilot");
            }

            public JObject Body(int index) => JObject.Parse(Handler.Bodies[index]);
        }

        [Fact]
        public async Task Start_requires_model_and_address()
        {
            var rig = new Rig((i, r, b) => FakeHandler.Sse(), model: " ");
            var ex = await Assert.ThrowsAsync<AgentException>(() => rig.Agent.StartAsync(CancellationToken.None));
            Assert.Contains("модель", ex.Message);

            rig.Settings.BaseUrl = "";
            var rig2 = new Rig((i, r, b) => FakeHandler.Sse());
            rig2.Settings.BaseUrl = "";
            await Assert.ThrowsAsync<AgentException>(() => rig2.Agent.StartAsync(CancellationToken.None));
        }

        [Fact]
        public async Task Plain_answer_ends_the_turn_and_system_prompt_is_sent_first()
        {
            var rig = new Rig((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("Привет!", "stop")));
            await rig.Agent.StartAsync(CancellationToken.None);

            var stop = await rig.Agent.PromptAsync("здравствуй", CancellationToken.None);

            Assert.Equal("end_turn", stop);
            Assert.Equal("Привет!", rig.Sink.AllText);
            var messages = (JArray)rig.Body(0)["messages"];
            Assert.Equal("system", (string)messages[0]["role"]);
            Assert.StartsWith("СИСТЕМА", (string)messages[0]["content"]);
            Assert.Equal("user", (string)messages[1]["role"]);
            Assert.Equal("здравствуй", (string)messages[1]["content"]);
        }

        [Fact]
        public async Task Tool_loop_calls_pilot_tool_and_returns_result_to_model()
        {
            var rig = new Rig((i, r, b) => i == 0
                ? FakeHandler.Sse(FakeHandler.ToolDelta(0, "call_1", "whoami", "{}"), FakeHandler.TextDelta("", "tool_calls"))
                : FakeHandler.Sse(FakeHandler.TextDelta("Вы demo", "stop")));
            await rig.Agent.StartAsync(CancellationToken.None);

            var stop = await rig.Agent.PromptAsync("кто я", CancellationToken.None);

            Assert.Equal("end_turn", stop);
            Assert.Contains("whoami", rig.Gateway.Calls);
            Assert.Equal(2, rig.Handler.Bodies.Count);
            var second = (JArray)rig.Body(1)["messages"];
            var assistant = second.Single(m => (string)m["role"] == "assistant");
            Assert.Equal("call_1", (string)assistant["tool_calls"][0]["id"]);
            var tool = second.Single(m => (string)m["role"] == "tool");
            Assert.Equal("call_1", (string)tool["tool_call_id"]);
            Assert.Contains("\"login\":\"demo\"", (string)tool["content"]);
            Assert.Contains("tool:call_1:pilot: whoami:in_progress", rig.Sink.Events);
            Assert.Contains("tool:call_1:pilot: whoami:completed", rig.Sink.Events);
            Assert.Equal("Вы demo", rig.Sink.AllText);
        }

        [Fact]
        public async Task Tools_offered_to_model_follow_write_mode()
        {
            var rig = new Rig((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("ok", "stop")));
            await rig.Agent.StartAsync(CancellationToken.None);

            await rig.Agent.PromptAsync("один", CancellationToken.None);
            rig.Mode.Set(WriteMode.ReadWrite);
            await rig.Agent.PromptAsync("два", CancellationToken.None);

            var first = ((JArray)rig.Body(0)["tools"]).Select(t => (string)t["function"]["name"]).ToArray();
            var second = ((JArray)rig.Body(1)["tools"]).Select(t => (string)t["function"]["name"]).ToArray();
            Assert.DoesNotContain("set_attribute", first);
            Assert.Contains("set_attribute", second);
        }

        [Fact]
        public async Task Write_goes_through_confirmation_card_and_rejection_reaches_the_model()
        {
            var args = "{\"id\":\"" + SomeId + "\",\"attribute\":\"Code\",\"value\":\"B\"}";
            var rig = new Rig((i, r, b) => i == 0
                ? FakeHandler.Sse(FakeHandler.ToolDelta(0, "w1", "set_attribute", args), FakeHandler.TextDelta("", "tool_calls"))
                : FakeHandler.Sse(FakeHandler.TextDelta("Понял, не меняю", "stop")));
            rig.Mode.Set(WriteMode.ReadWrite);
            rig.Confirmations.Decision = ConfirmationDecision.Rejected;
            await rig.Agent.StartAsync(CancellationToken.None);

            await rig.Agent.PromptAsync("поменяй код", CancellationToken.None);

            Assert.Single(rig.Confirmations.Requests);
            Assert.DoesNotContain("apply:set", rig.Gateway.Calls);
            var tool = ((JArray)rig.Body(1)["messages"]).Single(m => (string)m["role"] == "tool");
            Assert.Contains("отклонил", (string)tool["content"]);
            Assert.Contains("tool:w1:pilot: set_attribute:declined", rig.Sink.Events);
        }

        [Fact]
        public async Task Write_call_without_enabled_mode_is_refused_even_if_model_invents_the_tool()
        {
            var rig = new Rig((i, r, b) => i == 0
                ? FakeHandler.Sse(FakeHandler.ToolDelta(0, "w1", "set_attribute", "{\"id\":\"" + SomeId + "\",\"attribute\":\"a\",\"value\":\"b\"}"), FakeHandler.TextDelta("", "tool_calls"))
                : FakeHandler.Sse(FakeHandler.TextDelta("ладно", "stop")));
            await rig.Agent.StartAsync(CancellationToken.None);

            await rig.Agent.PromptAsync("поменяй", CancellationToken.None);

            Assert.Empty(rig.Confirmations.Requests);
            Assert.DoesNotContain("apply:set", rig.Gateway.Calls);
            var tool = ((JArray)rig.Body(1)["messages"]).Single(m => (string)m["role"] == "tool");
            Assert.Contains("Запись выключена", (string)tool["content"]);
        }

        [Fact]
        public async Task Bad_json_arguments_are_reported_to_model()
        {
            var rig = new Rig((i, r, b) => i == 0
                ? FakeHandler.Sse(FakeHandler.ToolDelta(0, "c", "search_objects", "{oops"), FakeHandler.TextDelta("", "tool_calls"))
                : FakeHandler.Sse(FakeHandler.TextDelta("ok", "stop")));
            await rig.Agent.StartAsync(CancellationToken.None);

            await rig.Agent.PromptAsync("найди", CancellationToken.None);

            var tool = ((JArray)rig.Body(1)["messages"]).Single(m => (string)m["role"] == "tool");
            Assert.Contains("не являются корректным JSON", (string)tool["content"]);
            Assert.DoesNotContain(rig.Gateway.Calls, c => c.StartsWith("search:"));
        }

        [Fact]
        public async Task Round_limit_stops_a_looping_model()
        {
            var rig = new Rig((i, r, b) => FakeHandler.Sse(FakeHandler.ToolDelta(0, "c" + i, "whoami", "{}"), FakeHandler.TextDelta("", "tool_calls")));
            rig.Settings.MaxToolRounds = 3;
            await rig.Agent.StartAsync(CancellationToken.None);

            var stop = await rig.Agent.PromptAsync("зациклись", CancellationToken.None);

            Assert.Equal("max_turn_requests", stop);
            Assert.Equal(3, rig.Handler.Bodies.Count);
            Assert.Single(rig.Sink.Notices);
        }

        [Fact]
        public async Task Huge_tool_result_is_truncated_before_it_reaches_the_model()
        {
            var rig = new Rig((i, r, b) => i == 0
                ? FakeHandler.Sse(FakeHandler.ToolDelta(0, "c", "get_object", "{\"id\":\"" + SomeId + "\"}"), FakeHandler.TextDelta("", "tool_calls"))
                : FakeHandler.Sse(FakeHandler.TextDelta("ok", "stop")));
            rig.Gateway.BigAttributeChars = 100000;
            await rig.Agent.StartAsync(CancellationToken.None);

            await rig.Agent.PromptAsync("дай объект", CancellationToken.None);

            var tool = ((JArray)rig.Body(1)["messages"]).Single(m => (string)m["role"] == "tool");
            Assert.True(((string)tool["content"]).Length < 41000);
            Assert.Contains("обрезан", (string)tool["content"]);
        }

        [Fact]
        public async Task History_is_kept_between_turns()
        {
            var rig = new Rig((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("a" + i, "stop")));
            await rig.Agent.StartAsync(CancellationToken.None);

            await rig.Agent.PromptAsync("первый", CancellationToken.None);
            await rig.Agent.PromptAsync("второй", CancellationToken.None);

            var roles = ((JArray)rig.Body(1)["messages"]).Select(m => (string)m["role"]).ToArray();
            Assert.Equal(new[] { "system", "user", "assistant", "user" }, roles);
        }

        [Fact]
        public async Task Old_turns_are_dropped_when_context_limit_is_exceeded_but_latest_stays()
        {
            var rig = new Rig((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("ответ", "stop")));
            rig.Settings.ContextLimitChars = 20000; // нижний предел, меньше не принимается
            await rig.Agent.StartAsync(CancellationToken.None);
            var big = new string('x', 9000);

            await rig.Agent.PromptAsync("первый " + big, CancellationToken.None);
            await rig.Agent.PromptAsync("второй " + big, CancellationToken.None);
            await rig.Agent.PromptAsync("третий " + big, CancellationToken.None);

            var last = ((JArray)rig.Body(2)["messages"]).Select(m => (string)m["content"]).ToArray();
            Assert.DoesNotContain(last, c => c != null && c.StartsWith("первый"));
            Assert.Contains(last, c => c != null && c.StartsWith("третий"));
        }

        [Fact]
        public async Task Cancelled_turn_is_rolled_back_so_next_request_stays_valid()
        {
            using (var cts = new CancellationTokenSource())
            {
                var rig = new Rig((i, r, b) =>
                {
                    if (i == 0)
                    {
                        cts.Cancel();
                        throw new OperationCanceledException(cts.Token);
                    }
                    return FakeHandler.Sse(FakeHandler.TextDelta("ok", "stop"));
                });
                await rig.Agent.StartAsync(CancellationToken.None);

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Agent.PromptAsync("долгий вопрос", cts.Token));
                await rig.Agent.PromptAsync("новый", CancellationToken.None);

                var roles = ((JArray)rig.Body(1)["messages"]).Select(m => (string)m["role"]).ToArray();
                Assert.Equal(new[] { "system", "user", "assistant", "user" }, roles);
            }
        }

        [Fact]
        public async Task Provider_error_rolls_back_and_is_not_fatal()
        {
            var rig = new Rig((i, r, b) => i == 0
                ? FakeHandler.Json(HttpStatusCode.Unauthorized, "{\"error\":{\"message\":\"bad key\"}}")
                : FakeHandler.Sse(FakeHandler.TextDelta("ok", "stop")));
            await rig.Agent.StartAsync(CancellationToken.None);

            var ex = await Assert.ThrowsAsync<AgentException>(() => rig.Agent.PromptAsync("раз", CancellationToken.None));
            await rig.Agent.PromptAsync("два", CancellationToken.None);

            Assert.False(ex.Fatal);
            var roles = ((JArray)rig.Body(1)["messages"]).Select(m => (string)m["role"]).ToArray();
            Assert.Equal(new[] { "system", "user" }, roles);
        }

        [Fact]
        public async Task Reasoning_is_sent_back_only_when_provider_returned_it()
        {
            var rig = new Rig((i, r, b) => i == 0
                ? FakeHandler.Sse(
                    new { choices = new[] { new { delta = new { reasoning_content = "размышляю" }, finish_reason = (string)null } } },
                    FakeHandler.ToolDelta(0, "c", "whoami", "{}"), FakeHandler.TextDelta("", "tool_calls"))
                : FakeHandler.Sse(FakeHandler.TextDelta("ok", "stop")));
            await rig.Agent.StartAsync(CancellationToken.None);

            await rig.Agent.PromptAsync("кто я", CancellationToken.None);

            var assistant = ((JArray)rig.Body(1)["messages"]).Single(m => (string)m["role"] == "assistant");
            Assert.Equal("размышляю", (string)assistant["reasoning_content"]);
            Assert.Contains("размышляю", rig.Sink.Thoughts.ToString());
        }
    }
}
