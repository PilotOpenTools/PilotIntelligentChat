using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Rpc;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    public class ChatSessionBuiltInTests
    {
        [Fact]
        public async Task Built_in_agent_works_through_the_same_session_and_reports_provider_errors()
        {
            var sink = new RecordingSink();
            var gateway = new FakeGateway();
            var tools = new PilotTools(gateway, new FakeConfirmations(), new WriteModeSwitch());
            var handler = new FakeHandler((i, r, b) => i == 0
                ? FakeHandler.Json(System.Net.HttpStatusCode.Unauthorized, "{\"error\":{\"message\":\"bad key\"}}")
                : FakeHandler.Sse(FakeHandler.TextDelta("привет", "stop")));
            var agent = new NetIntelligentChat.Core.Agent.BuiltInAgentConnection(new System.Net.Http.HttpClient(handler),
                new NetIntelligentChat.Core.Settings.BuiltInAgentSettings { BaseUrl = "https://x.test/v1", ApiKey = "k-123456" }, "m", "СИСТЕМА", tools, sink);
            using (var session = new ChatSession(agent, sink))
            {
                await session.SendAsync("раз");
                Assert.Equal(ChatState.Ready, session.State); // ошибка провайдера не роняет чат
                Assert.Contains("bad key", sink.Errors.Single());

                await session.SendAsync("два");
                Assert.Equal("привет", sink.AllText);
                Assert.Equal(new[] { "end_turn" }, sink.Finished.ToArray());
            }
        }

        [Fact]
        public async Task Missing_model_is_reported_before_any_network_call()
        {
            var sink = new RecordingSink();
            var handler = new FakeHandler((i, r, b) => throw new InvalidOperationException("сети быть не должно"));
            var agent = new NetIntelligentChat.Core.Agent.BuiltInAgentConnection(new System.Net.Http.HttpClient(handler),
                new NetIntelligentChat.Core.Settings.BuiltInAgentSettings { BaseUrl = "https://x.test/v1" }, "", "С",
                new PilotTools(new FakeGateway(), new FakeConfirmations(), new WriteModeSwitch()), sink);
            using (var session = new ChatSession(agent, sink))
            {
                await session.SendAsync("привет");

                Assert.Equal(ChatState.Failed, session.State);
                Assert.Contains("model", sink.Errors.Single());
                Assert.Empty(handler.Bodies);
            }
        }
    }
}
