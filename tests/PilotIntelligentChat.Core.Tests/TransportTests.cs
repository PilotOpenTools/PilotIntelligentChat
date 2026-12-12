using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using PilotIntelligentChat.Core.Pilot;
using NetIntelligentChat.Core.Rpc;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    public class SessionSecretsTests
    {
        [Fact]
        public void Issued_secret_validates_until_revoked()
        {
            var secrets = new SessionSecrets();

            var secret = secrets.Issue();

            Assert.Equal(64, secret.Length);
            Assert.True(secrets.Validate(secret));
            Assert.Equal(1, secrets.Count);
            secrets.Revoke(secret);
            Assert.False(secrets.Validate(secret));
            Assert.Equal(0, secrets.Count);
        }

        [Fact]
        public void Secrets_are_unique_and_independent()
        {
            var secrets = new SessionSecrets();
            var a = secrets.Issue();
            var b = secrets.Issue();

            secrets.Revoke(a);

            Assert.NotEqual(a, b);
            Assert.False(secrets.Validate(a));
            Assert.True(secrets.Validate(b));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("short")]
        [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
        public void Garbage_never_validates(string presented)
        {
            var secrets = new SessionSecrets();
            secrets.Issue();

            Assert.False(secrets.Validate(presented));
        }
    }

    public class PipeHandshakeTests
    {
        [Fact]
        public async Task Valid_secret_is_accepted_and_both_sides_agree()
        {
            var secrets = new SessionSecrets();
            var secret = secrets.Issue();
            using (var pair = new DuplexPair())
            {
                var server = PipeHandshake.ServerAsync(pair.ReaderB, pair.WriterB, secrets, TimeSpan.FromSeconds(5));
                var client = PipeHandshake.ClientAsync(pair.ReaderA, pair.WriterA, secret);

                Assert.True(await server);
                Assert.True(await client);
            }
        }

        [Fact]
        public async Task Wrong_secret_is_rejected_on_both_sides()
        {
            var secrets = new SessionSecrets();
            secrets.Issue();
            using (var pair = new DuplexPair())
            {
                var server = PipeHandshake.ServerAsync(pair.ReaderB, pair.WriterB, secrets, TimeSpan.FromSeconds(5));
                var client = PipeHandshake.ClientAsync(pair.ReaderA, pair.WriterA, new string('a', 64));

                Assert.False(await server);
                Assert.False(await client);
            }
        }

        [Fact]
        public async Task Silent_peer_times_out_and_is_rejected()
        {
            using (var pair = new DuplexPair())
            {
                var accepted = await PipeHandshake.ServerAsync(pair.ReaderB, pair.WriterB, new SessionSecrets(), TimeSpan.FromMilliseconds(200));

                Assert.False(accepted);
            }
        }

        [Fact]
        public async Task Oversized_or_malformed_hello_is_rejected()
        {
            var secrets = new SessionSecrets();
            var secret = secrets.Issue();
            using (var pair = new DuplexPair())
            {
                pair.WriterA.WriteLine("{\"secret\":\"" + secret + "\",\"pad\":\"" + new string('x', 600) + "\"}");
                Assert.False(await PipeHandshake.ServerAsync(pair.ReaderB, pair.WriterB, secrets, TimeSpan.FromSeconds(5)));
            }
            using (var pair = new DuplexPair())
            {
                pair.WriterA.WriteLine("hello there");
                Assert.False(await PipeHandshake.ServerAsync(pair.ReaderB, pair.WriterB, secrets, TimeSpan.FromSeconds(5)));
            }
        }
    }

    public class McpSessionTests
    {
        [Fact]
        public async Task Authenticated_bridge_can_list_and_call_tools_end_to_end()
        {
            var secrets = new SessionSecrets();
            var secret = secrets.Issue();
            var tools = new PilotTools(new FakeGateway(), new FakeConfirmations(), new WriteModeSwitch());
            var server = new McpServer(tools, "pilot-chat", "1", null);
            using (var pair = new DuplexPair())
            using (var stop = new CancellationTokenSource())
            {
                var host = McpSession.RunAsync(pair.ReaderB, pair.WriterB, server, tools, secrets, null, stop.Token);
                Assert.True(await PipeHandshake.ClientAsync(pair.ReaderA, pair.WriterA, secret));
                using (var agent = new JsonRpcPeer(pair.ReaderA, pair.WriterA))
                {
                    agent.Start();
                    await agent.SendRequestAsync("initialize", new JObject { ["protocolVersion"] = "2025-06-18" });
                    var list = await agent.SendRequestAsync("tools/list");
                    var call = await agent.SendRequestAsync("tools/call", new JObject { ["name"] = "whoami" });

                    Assert.Contains(list["tools"], t => (string)t["name"] == "whoami");
                    Assert.Contains("demo", (string)call["content"][0]["text"]);
                }
                pair.WriterA.Dispose();
                await Task.WhenAny(host, Task.Delay(5000));
            }
        }

        [Fact]
        public async Task Unauthenticated_peer_gets_no_tools()
        {
            var tools = new PilotTools(new FakeGateway(), new FakeConfirmations(), new WriteModeSwitch());
            var server = new McpServer(tools, "pilot-chat", "1", null);
            var log = new List<string>();
            using (var pair = new DuplexPair())
            {
                var host = McpSession.RunAsync(pair.ReaderB, pair.WriterB, server, tools, new SessionSecrets(), (kind, data) => log.Add(kind), CancellationToken.None);
                Assert.False(await PipeHandshake.ClientAsync(pair.ReaderA, pair.WriterA, new string('b', 64)));

                await host;

                Assert.Equal(new[] { "session-rejected" }, log.ToArray());
            }
        }

        [Fact]
        public async Task Switching_mode_sends_list_changed_to_an_initialized_bridge()
        {
            var secrets = new SessionSecrets();
            var secret = secrets.Issue();
            var mode = new WriteModeSwitch();
            var tools = new PilotTools(new FakeGateway(), new FakeConfirmations(), mode);
            var server = new McpServer(tools, "pilot-chat", "1", null);
            using (var pair = new DuplexPair())
            using (var stop = new CancellationTokenSource())
            {
                var host = McpSession.RunAsync(pair.ReaderB, pair.WriterB, server, tools, secrets, null, stop.Token);
                await PipeHandshake.ClientAsync(pair.ReaderA, pair.WriterA, secret);
                var changes = 0;
                using (var agent = new JsonRpcPeer(pair.ReaderA, pair.WriterA))
                {
                    agent.OnNotification = (method, p) =>
                    {
                        if (method == "notifications/tools/list_changed")
                            Interlocked.Increment(ref changes);
                    };
                    agent.Start();
                    await agent.SendRequestAsync("initialize", new JObject());

                    mode.Set(WriteMode.ReadWrite);

                    Assert.True(Wait.Until(() => Volatile.Read(ref changes) == 1));
                }
                stop.Cancel();
                pair.WriterA.Dispose();
                await Task.WhenAny(host, Task.Delay(5000));
            }
        }
    }

    public class BridgeRelayTests
    {
        private static JObject Line(TextReader reader) => JObject.Parse(reader.ReadLine());

        [Fact]
        public async Task Messages_flow_both_ways_through_the_relay()
        {
            using (var agent = new DuplexPair()) // A — наш тест как агент, B — вход моста со стороны агента
            using (var pilot = new DuplexPair()) // A — мост, B — тест как модуль Pilot
            {
                var relay = new BridgeRelay(agent.ReaderB, agent.WriterB, pilot.ReaderA, pilot.WriterA);
                var run = Task.Run(relay.RunAsync);

                agent.WriterA.WriteLine(JsonRpc.Request(1, "tools/list").ToString(Newtonsoft.Json.Formatting.None));
                var seenByPilot = await Task.Run(() => Line(pilot.ReaderB));
                pilot.WriterB.WriteLine(JsonRpc.Result(seenByPilot["id"], new JObject { ["tools"] = new JArray() }).ToString(Newtonsoft.Json.Formatting.None));
                var seenByAgent = await Task.Run(() => Line(agent.ReaderA));

                Assert.Equal("tools/list", (string)seenByPilot["method"]);
                Assert.Equal(1, (int)seenByAgent["id"]);
                Assert.NotNull(seenByAgent["result"]);

                agent.WriterA.Dispose();
                await Task.WhenAny(run, Task.Delay(5000));
            }
        }

        [Fact]
        public async Task Pending_requests_get_closed_error_when_pilot_goes_away()
        {
            using (var agent = new DuplexPair())
            using (var pilot = new DuplexPair())
            {
                var relay = new BridgeRelay(agent.ReaderB, agent.WriterB, pilot.ReaderA, pilot.WriterA);
                var run = Task.Run(relay.RunAsync);

                agent.WriterA.WriteLine(JsonRpc.Request(7, "tools/call", new JObject { ["name"] = "whoami" }).ToString(Newtonsoft.Json.Formatting.None));
                await Task.Run(() => pilot.ReaderB.ReadLine()); // модуль получил запрос и не ответил
                pilot.WriterB.Dispose(); // клиент закрылся

                var error = await Task.Run(() => Line(agent.ReaderA));

                Assert.Equal(7, (int)error["id"]);
                Assert.Equal(RpcCodes.HostClosed, (int)error["error"]["code"]);
                Assert.Contains("The application is closed", (string)error["error"]["message"]);
                Assert.True(relay.HostLost);

                agent.WriterA.Dispose();
                await Task.WhenAny(run, Task.Delay(5000));
            }
        }

        [Fact]
        public async Task Requests_after_pilot_is_gone_get_the_same_error_and_relay_stays_alive()
        {
            using (var agent = new DuplexPair())
            using (var pilot = new DuplexPair())
            {
                var relay = new BridgeRelay(agent.ReaderB, agent.WriterB, pilot.ReaderA, pilot.WriterA);
                var run = Task.Run(relay.RunAsync);
                pilot.WriterB.Dispose();
                Assert.True(Wait.Until(() => relay.HostLost));

                agent.WriterA.WriteLine(JsonRpc.Request(9, "tools/list").ToString(Newtonsoft.Json.Formatting.None));
                agent.WriterA.WriteLine(JsonRpc.Notification("notifications/initialized").ToString(Newtonsoft.Json.Formatting.None));
                agent.WriterA.WriteLine(JsonRpc.Request(10, "ping").ToString(Newtonsoft.Json.Formatting.None));
                var first = await Task.Run(() => Line(agent.ReaderA));
                var second = await Task.Run(() => Line(agent.ReaderA));

                Assert.Equal(9, (int)first["id"]);
                Assert.Equal(RpcCodes.HostClosed, (int)first["error"]["code"]);
                Assert.Equal(10, (int)second["id"]); // уведомление ответа не получило
                Assert.False(run.IsCompleted);

                agent.WriterA.Dispose();
                await Task.WhenAny(run, Task.Delay(5000));
            }
        }
    }
}
