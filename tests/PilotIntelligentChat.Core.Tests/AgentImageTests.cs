using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>Картинки из результатов инструментов: как они доходят до модели, сколько их остаётся в контексте и что будет, если модель их не понимает.</summary>
    public class AgentImageTests
    {
        private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4 };

        private sealed class PictureTools : IMcpToolProvider
        {
            public int Calls;

            public event EventHandler ToolsChanged
            {
                add { }
                remove { }
            }

            public IReadOnlyList<McpToolDefinition> ListTools() =>
                new[] { new McpToolDefinition("page", "Страница", new JObject { ["type"] = "object", ["properties"] = new JObject() }, true) };

            public Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
            {
                Calls++;
                return Task.FromResult(McpToolResult.OkWithImages("{\"page\":" + Calls + "}", new[] { new ToolImage("image/png", Png, "страница " + Calls) }));
            }
        }

        private static (BuiltInAgentConnection agent, FakeHandler handler, RecordingSink sink, PictureTools tools) Create(Func<int, HttpRequestMessage, string, HttpResponseMessage> script)
        {
            var handler = new FakeHandler(script);
            var sink = new RecordingSink();
            var tools = new PictureTools();
            var settings = new BuiltInAgentSettings { BaseUrl = "https://api.example.test/v1", ApiKey = "sk-secret-123456" };
            return (new BuiltInAgentConnection(new HttpClient(handler), settings, "m", "СИСТЕМА", tools, sink, toolLabel: "pilot"), handler, sink, tools);
        }

        private static HttpResponseMessage CallPage(int n) =>
            FakeHandler.Sse(FakeHandler.ToolDelta(0, "call_" + n, "page", "{}"), FakeHandler.TextDelta("", "tool_calls"));

        private static IEnumerable<JObject> Parts(string body) =>
            JObject.Parse(body)["messages"].Where(m => m["content"] is JArray).SelectMany(m => ((JArray)m["content"]).OfType<JObject>());

        [Fact]
        public async Task Tool_images_follow_the_tool_message_as_image_parts_without_private_fields()
        {
            var (agent, handler, _, _) = Create((i, r, b) => i == 0 ? CallPage(1) : FakeHandler.Sse(FakeHandler.TextDelta("вижу", "stop")));
            await agent.StartAsync(CancellationToken.None);

            await agent.PromptAsync("покажи страницу", CancellationToken.None);

            var messages = (JArray)JObject.Parse(handler.Bodies[1])["messages"];
            var toolIndex = messages.ToList().FindIndex(m => (string)m["role"] == "tool");
            var picture = messages[toolIndex + 1];
            Assert.Equal("user", (string)picture["role"]);
            Assert.Null(picture["_img"]);
            var parts = (JArray)picture["content"];
            Assert.Equal("text", (string)parts[0]["type"]);
            Assert.Contains("страница 1", (string)parts[0]["text"]);
            Assert.Equal("image_url", (string)parts[1]["type"]);
            Assert.Equal("data:image/png;base64," + Convert.ToBase64String(Png), (string)parts[1]["image_url"]["url"]);
            Assert.Contains("passed in the next message", (string)messages[toolIndex]["content"]);
        }

        [Fact]
        public async Task Only_the_latest_two_image_messages_stay_in_the_context()
        {
            var (agent, handler, _, _) = Create((i, r, b) => i < 3 ? CallPage(i + 1) : FakeHandler.Sse(FakeHandler.TextDelta("готово", "stop")));
            await agent.StartAsync(CancellationToken.None);

            await agent.PromptAsync("три страницы", CancellationToken.None);

            var last = handler.Bodies[3];
            Assert.Equal(2, Parts(last).Count(p => (string)p["type"] == "image_url"));
            Assert.Contains("image removed from the context", last);
        }

        [Fact]
        public async Task Exported_history_has_no_image_data()
        {
            var (agent, _, _, _) = Create((i, r, b) => i == 0 ? CallPage(1) : FakeHandler.Sse(FakeHandler.TextDelta("ок", "stop")));
            await agent.StartAsync(CancellationToken.None);
            await agent.PromptAsync("покажи", CancellationToken.None);

            var exported = agent.ExportHistory().ToString(Newtonsoft.Json.Formatting.None);

            Assert.DoesNotContain("base64", exported);
            Assert.Contains("image removed from the context", exported);
        }

        [Fact]
        public async Task A_restored_history_does_not_count_image_stubs_as_user_turns()
        {
            var (agent, handler, _, _) = Create((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("ок", "stop")));
            await agent.StartAsync(CancellationToken.None);
            agent.RestoreHistory(new JArray(
                new JObject { ["role"] = "user", ["content"] = "раньше" },
                new JObject { ["role"] = "user", ["content"] = "[image removed from the context; request it with the tool again if you need it]", ["_img"] = true }));

            await agent.PromptAsync("дальше", CancellationToken.None);

            var messages = (JArray)JObject.Parse(handler.Bodies[0])["messages"];
            Assert.All(messages, m => Assert.Null(m["_img"]));
            Assert.Equal(4, messages.Count);
        }

        [Fact]
        public async Task A_model_that_rejects_images_gets_one_retry_without_them_and_a_notice()
        {
            var (agent, handler, sink, tools) = Create((i, r, b) =>
            {
                if (i == 0 || i == 3)
                    return CallPage(i == 0 ? 1 : 2);
                return b.Contains("image_url")
                    ? FakeHandler.Json(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"image input is not supported\"}}")
                    : FakeHandler.Sse(FakeHandler.TextDelta("без картинки", "stop"));
            });
            await agent.StartAsync(CancellationToken.None);

            var stop = await agent.PromptAsync("покажи", CancellationToken.None);

            Assert.Equal("end_turn", stop);
            Assert.Contains(sink.Notices, n => n.Contains("did not accept the image"));
            Assert.DoesNotContain("image_url", handler.Bodies[2]);
            Assert.Equal("без картинки", sink.AllText);

            // Дальше в этом чате картинки не отправляются, а модель узнаёт об этом из текста результата.
            await agent.PromptAsync("ещё раз", CancellationToken.None);
            Assert.Equal(2, tools.Calls);
            Assert.DoesNotContain("image_url", handler.Bodies[4]);
            Assert.Contains("this model does not accept them", handler.Bodies[4]);
        }

        [Fact]
        public async Task Other_provider_errors_are_not_mistaken_for_missing_vision()
        {
            var (agent, _, sink, _) = Create((i, r, b) => i == 0 ? CallPage(1) : FakeHandler.Json(HttpStatusCode.TooManyRequests, "{\"error\":{\"message\":\"slow down\"}}"));
            await agent.StartAsync(CancellationToken.None);

            await Assert.ThrowsAsync<AgentException>(() => agent.PromptAsync("покажи", CancellationToken.None));

            Assert.DoesNotContain(sink.Notices, n => n.Contains("did not accept the image"));
        }

        [Fact]
        public void Mcp_result_with_images_is_serialized_as_image_content()
        {
            var json = McpToolResult.OkWithImages("описание", new[] { new ToolImage("image/png", Png) }).ToJson();

            var content = (JArray)json["content"];
            Assert.Equal(2, content.Count);
            Assert.Equal("image", (string)content[1]["type"]);
            Assert.Equal("image/png", (string)content[1]["mimeType"]);
            Assert.Equal(Convert.ToBase64String(Png), (string)content[1]["data"]);
        }
    }
}
