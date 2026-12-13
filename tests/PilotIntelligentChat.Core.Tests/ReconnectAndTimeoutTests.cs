using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>Переподключение клиента (чат на службах старого подключения ничего не грузит), настройка ожиданий и журнал отказов инструментов.</summary>
    public sealed class ReconnectAndTimeoutTests
    {
        // ---- пересоздание чата ----

        [Fact]
        public void The_same_repository_and_database_keep_the_chat()
        {
            var repository = new object();
            var key = HostRestart.ConnectionKey("localhost", "tn_2");

            Assert.Null(HostRestart.Reason(repository, key, repository, key));
        }

        [Fact]
        public void A_new_repository_of_the_same_database_restarts_the_chat()
        {
            // база tn_2 → другая база → снова tn_2 в том же процессе: службы новые, строка подключения прежняя
            var key = HostRestart.ConnectionKey("localhost", "tn_2");

            Assert.Equal(HostRestart.RepositoryReplaced, HostRestart.Reason(new object(), key, new object(), key));
        }

        [Fact]
        public void Another_database_restarts_the_chat_and_says_so()
        {
            var repository = new object();

            Assert.Equal(HostRestart.DatabaseChanged, HostRestart.Reason(repository, HostRestart.ConnectionKey("localhost", "tn_2"), new object(), HostRestart.ConnectionKey("localhost", "pilot-ice_ru")));
            Assert.Equal(HostRestart.DatabaseChanged, HostRestart.Reason(repository, HostRestart.ConnectionKey("a", "db"), repository, HostRestart.ConnectionKey("b", "db")));
        }

        [Fact]
        public void A_missing_new_repository_never_restarts()
        {
            Assert.Null(HostRestart.Reason(new object(), "a/b", null, "c/d"));
        }

        [Fact]
        public void The_connection_key_ignores_case_and_spaces_and_has_no_password()
        {
            Assert.Equal(HostRestart.ConnectionKey("LocalHost ", " TN_2"), HostRestart.ConnectionKey("localhost", "tn_2"));
            Assert.Equal("/", HostRestart.ConnectionKey(null, null));
        }

        // ---- ожидания ----

        [Theory]
        [InlineData(null, 30, 30)]
        [InlineData("", 30, 30)]
        [InlineData("не число", 30, 30)]
        [InlineData("45", 30, 45)]
        [InlineData(" 90.4 ", 30, 90)]
        [InlineData("1", 30, 5)]
        [InlineData("100000", 60, 600)]
        [InlineData("NaN", 60, 60)]
        public void Timeout_text_is_parsed_into_seconds_with_bounds(string text, int fallback, int expected)
        {
            Assert.Equal(TimeSpan.FromSeconds(expected), PilotTimeouts.Parse(text, fallback));
        }

        [Fact]
        public void Defaults_are_longer_than_the_old_fifteen_and_twenty_seconds()
        {
            Assert.True(PilotTimeouts.DefaultLoadSeconds >= 30);
            Assert.True(PilotTimeouts.DefaultSearchSeconds >= 60);
            Assert.True(PilotTimeouts.LoadFallbackAfter < PilotTimeouts.Load);
            Assert.True(PilotTimeouts.SearchFallbackAfter < PilotTimeouts.Search);
        }

        // ---- журнал отказов ----

        private static (PilotTools tools, FakeGateway gateway, List<(string name, object data)> log) Create()
        {
            var gateway = new FakeGateway();
            var log = new List<(string, object)>();
            var tools = new PilotTools(gateway, new FakeConfirmations(), new WriteModeSwitch(WriteMode.ReadWrite), (name, data) => log.Add((name, data)));
            return (tools, gateway, log);
        }

        private static JObject Json(object data) => JObject.FromObject(data);

        [Fact]
        public async Task A_refusal_is_logged_with_its_code_and_the_first_200_characters()
        {
            var (tools, gateway, log) = Create();
            gateway.ThrowInstead = new PilotToolException("Pilot не отдал объект " + new string('я', 400), "load-timeout");

            var result = await tools.CallAsync("get_object", new JObject { ["id"] = Guid.NewGuid().ToString() }, CancellationToken.None);

            Assert.True(result.IsError);
            var entry = Assert.Single(log, l => l.name == "tool-error");
            var json = Json(entry.data);
            Assert.Equal("get_object", (string)json["tool"]);
            Assert.Equal("load-timeout", (string)json["code"]);
            var message = (string)json["message"];
            Assert.StartsWith("Pilot не отдал объект", message);
            Assert.Equal(201, message.Length); // 200 знаков и многоточие
            Assert.EndsWith("…", message);
        }

        [Fact]
        public async Task A_refusal_without_a_code_is_logged_as_refused_and_arguments_are_not_logged()
        {
            var (tools, gateway, log) = Create();
            gateway.ThrowNotFound = true;
            var id = Guid.NewGuid();

            await tools.CallAsync("get_object", new JObject { ["id"] = id.ToString() }, CancellationToken.None);

            var entry = Assert.Single(log, l => l.name == "tool-error");
            var json = Json(entry.data);
            Assert.Equal("refused", (string)json["code"]);
            Assert.DoesNotContain(id.ToString(), json.ToString());
        }

        [Fact]
        public async Task A_successful_call_writes_no_error_event()
        {
            var (tools, _, log) = Create();

            await tools.CallAsync("get_object", new JObject { ["id"] = Guid.NewGuid().ToString() }, CancellationToken.None);

            Assert.DoesNotContain(log, l => l.name == "tool-error");
        }
    }
}
