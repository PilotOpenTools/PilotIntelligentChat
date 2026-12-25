using System;
using System.Linq;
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
    public class PilotToolsTests
    {
        private static readonly Guid SomeId = Guid.Parse("22222222-2222-2222-2222-222222222222");

        private static (PilotTools tools, FakeGateway gateway, FakeConfirmations confirm, WriteModeSwitch mode) Create(WriteMode initial = WriteMode.ReadOnly)
        {
            var gateway = new FakeGateway();
            var confirm = new FakeConfirmations();
            var mode = new WriteModeSwitch(initial);
            return (new PilotTools(gateway, confirm, mode), gateway, confirm, mode);
        }

        [Fact]
        public void Read_only_mode_hides_write_tools()
        {
            var (tools, _, _, _) = Create();

            var names = tools.ListTools().Select(t => t.Name).ToArray();

            Assert.DoesNotContain("set_attribute", names);
            Assert.DoesNotContain("create_object", names);
            Assert.Contains("search_objects", names);
            Assert.All(tools.ListTools(), t => Assert.True(t.ReadOnly));
        }

        [Fact]
        public void Read_write_mode_lists_all_tools_and_marks_write_ones_destructive()
        {
            var (tools, _, _, _) = Create(WriteMode.ReadWrite);

            var all = tools.ListTools();
            var set = all.Single(t => t.Name == "set_attribute").ToJson();

            Assert.Equal(tools.AllTools.Count, all.Count);
            Assert.False((bool)set["annotations"]["readOnlyHint"]);
            Assert.True((bool)set["annotations"]["destructiveHint"]);
        }

        [Fact]
        public void Switching_mode_raises_ToolsChanged()
        {
            var (tools, _, _, mode) = Create();
            var raised = 0;
            tools.ToolsChanged += (s, e) => raised++;

            mode.Set(WriteMode.ReadWrite);
            mode.Set(WriteMode.ReadWrite); // то же значение: событие не нужно
            mode.Set(WriteMode.ReadOnly);

            Assert.Equal(2, raised);
        }

        [Fact]
        public async Task Write_call_is_refused_in_read_only_mode_without_touching_gateway()
        {
            var (tools, gateway, confirm, _) = Create();

            var result = await tools.CallAsync("set_attribute", new JObject { ["id"] = SomeId, ["attribute"] = "Code", ["value"] = "B" }, CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Contains("Writing is off", result.Text);
            Assert.Empty(gateway.Calls);
            Assert.Empty(confirm.Requests);
        }

        [Fact]
        public async Task Approved_write_is_applied_and_reported()
        {
            var (tools, gateway, confirm, _) = Create(WriteMode.ReadWrite);

            var result = await tools.CallAsync("set_attribute", new JObject { ["id"] = SomeId, ["attribute"] = "Code", ["value"] = "B" }, CancellationToken.None);

            Assert.False(result.IsError);
            Assert.Contains("\"applied\":true", result.Text);
            Assert.Single(confirm.Requests);
            Assert.Equal("Изменить атрибут", confirm.Requests[0].Title);
            Assert.Equal(new[] { "plan_set:" + SomeId + ":Code:B", "apply:set" }, gateway.Calls.ToArray());
        }

        [Theory]
        [InlineData(ConfirmationDecision.Rejected, "отклонил")]
        [InlineData(ConfirmationDecision.TimedOut, "не ответил")]
        [InlineData(ConfirmationDecision.Cancelled, "отменено")]
        public async Task Write_is_not_applied_unless_user_approved(ConfirmationDecision decision, string expectedText)
        {
            var (tools, gateway, confirm, _) = Create(WriteMode.ReadWrite);
            confirm.Decision = decision;

            var result = await tools.CallAsync("set_attribute", new JObject { ["id"] = SomeId, ["attribute"] = "Code", ["value"] = "B" }, CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Contains(expectedText, result.Text);
            Assert.DoesNotContain("apply:set", gateway.Calls);
        }

        [Fact]
        public async Task Mode_switched_back_while_card_is_open_prevents_the_write()
        {
            var (tools, gateway, confirm, mode) = Create(WriteMode.ReadWrite);
            confirm.OnRequest = _ => mode.Set(WriteMode.ReadOnly);

            var result = await tools.CallAsync("set_attribute", new JObject { ["id"] = SomeId, ["attribute"] = "Code", ["value"] = "B" }, CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Contains("Изменение не выполнено", result.Text);
            Assert.DoesNotContain("apply:set", gateway.Calls);
        }

        [Fact]
        public async Task Rejected_by_server_is_reported_as_error()
        {
            var (tools, gateway, _, _) = Create(WriteMode.ReadWrite);
            gateway.Outcome = new WriteOutcome { Status = WriteStatus.Rejected, Message = "Нет прав" };

            var result = await tools.CallAsync("create_object", new JObject { ["parentId"] = SomeId, ["type"] = "Project" }, CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Equal("Нет прав", result.Text);
        }

        [Fact]
        public async Task Unconfirmed_write_is_not_claimed_as_applied()
        {
            var (tools, gateway, _, _) = Create(WriteMode.ReadWrite);
            gateway.Outcome = new WriteOutcome { Status = WriteStatus.Unconfirmed };

            var result = await tools.CallAsync("set_attribute", new JObject { ["id"] = SomeId, ["attribute"] = "Code", ["value"] = "B" }, CancellationToken.None);

            Assert.False(result.IsError);
            Assert.DoesNotContain("\"applied\":true", result.Text);
            Assert.Contains("в очереди", result.Text);
        }

        [Fact]
        public async Task Gateway_error_text_reaches_the_model_as_tool_error()
        {
            var (tools, gateway, _, _) = Create();
            gateway.ThrowNotFound = true;

            var result = await tools.CallAsync("get_object", new JObject { ["id"] = SomeId }, CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Equal("Объект не найден или нет доступа", result.Text);
        }

        [Theory]
        [InlineData("get_object", "{}", "Не задан параметр id")]
        [InlineData("get_object", "{\"id\":\"not-a-guid\"}", "не GUID")]
        [InlineData("search_objects", "{}", "Укажи хотя бы одно условие")]
        [InlineData("nope", "{}", "Неизвестный инструмент")]
        public async Task Bad_arguments_give_readable_errors(string tool, string json, string expected)
        {
            var (tools, _, _, _) = Create(WriteMode.ReadWrite);

            var result = await tools.CallAsync(tool, JObject.Parse(json), CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Contains(expected, result.Text);
        }

        [Fact]
        public async Task Search_limit_is_clamped()
        {
            var (tools, gateway, _, _) = Create();

            await tools.CallAsync("search_objects", new JObject { ["query"] = "x", ["max"] = 5000 }, CancellationToken.None);

            Assert.Contains("search:x::2000", gateway.Calls);
        }

        [Fact]
        public void Tool_descriptions_stay_small_enough_for_model_context()
        {
            // Каждый вызов модели несёт описания всех видимых инструментов. Размер считаем по группам: пользователь включает только нужные,
            // поэтому у каждой группы свой предел, общий предел включённых по умолчанию групп показывает цену обычной работы,
            // а предел «всё» — цену включённых вообще всех групп.
            var (readOnly, _, _, _) = Create(WriteMode.ReadOnly);
            var (readWrite, _, _, _) = Create(WriteMode.ReadWrite);
            var groups = new[] { PilotToolGroups.Read, PilotToolGroups.Edit, PilotToolGroups.Files, PilotToolGroups.Remarks, PilotToolGroups.Reports, PilotToolGroups.Client, PilotToolGroups.Work };
            var defaults = PilotToolGroups.Declared.Where(g => g.EnabledByDefault).Select(g => g.Id).ToHashSet();

            // Служебное поле _meta читает программа агента, в запрос к модели оно не попадает.
            static int Length(McpToolDefinition tool)
            {
                var json = tool.ToJson();
                json.Remove("_meta");
                return json.ToString(Newtonsoft.Json.Formatting.None).Length;
            }

            int Size(PilotTools tools, Func<string, bool> inGroup = null) =>
                tools.ListTools().Where(t => inGroup == null || inGroup(tools.GroupOf(t.Name))).Sum(Length);

            var read = Size(readOnly, defaults.Contains);
            var usual = Size(readWrite, defaults.Contains);
            var all = Size(readWrite);
            var biggest = string.Join(", ", readWrite.ListTools().Select(t => new { t.Name, Size = Length(t) }).OrderByDescending(t => t.Size).Take(12).Select(t => t.Name + "=" + t.Size));
            var breakdown = "самые крупные: " + biggest + "; " + string.Join(", ", groups.Select(g => g + "=" + Size(readWrite, x => x == g)));

            Assert.True(read < 22600, "Описание инструментов чтения (группы по умолчанию) выросло до " + read + " символов: это токены каждого запроса. По группам: " + breakdown);
            // 36000: add_remarks рисует и на PDF (параметр file), get_files читает версии файлов (versions), появился get_signatures и отзыв запросов подписи (cancel).
            Assert.True(usual < 36000, "Описание инструментов включённых по умолчанию групп выросло до " + usual + " символов: это токены каждого запроса. По группам: " + breakdown);
            Assert.True(all < 43000, "Описание всех инструментов выросло до " + all + " символов: это токены каждого запроса. По группам: " + breakdown);
            foreach (var group in groups)
            {
                var limit = group == PilotToolGroups.Read ? 10000 : group == PilotToolGroups.Edit || group == PilotToolGroups.Work ? 8000 : 7000;
                Assert.True(Size(readWrite, x => x == group) < limit, "Группа «" + group + "» стала слишком большой: " + Size(readWrite, x => x == group) + " символов. По группам: " + breakdown);
            }
        }
    }

    public class McpServerTests
    {
        private static McpServer Server(out PilotTools tools, WriteMode mode = WriteMode.ReadOnly)
        {
            tools = new PilotTools(new FakeGateway(), new FakeConfirmations(), new WriteModeSwitch(mode));
            return new McpServer(tools, "pilot-chat", "1.0", "инструкции");
        }

        [Fact]
        public async Task Initialize_returns_capabilities_and_echoes_protocol_version()
        {
            var server = Server(out _);

            var reply = await server.HandleAsync(JsonRpc.Request(1, "initialize", new JObject { ["protocolVersion"] = "2024-11-05" }), CancellationToken.None);

            Assert.Equal("2024-11-05", (string)reply["result"]["protocolVersion"]);
            Assert.True((bool)reply["result"]["capabilities"]["tools"]["listChanged"]);
            Assert.Equal("pilot-chat", (string)reply["result"]["serverInfo"]["name"]);
        }

        [Fact]
        public async Task Notifications_get_no_reply()
        {
            var server = Server(out _);

            var reply = await server.HandleAsync(JsonRpc.Notification("notifications/initialized"), CancellationToken.None);

            Assert.Null(reply);
        }

        [Fact]
        public async Task ToolsList_follows_write_mode()
        {
            var server = Server(out _);
            var before = await server.HandleAsync(JsonRpc.Request(1, "tools/list"), CancellationToken.None);

            Assert.DoesNotContain(before["result"]["tools"], t => (string)t["name"] == "set_attribute");

            var writable = Server(out _, WriteMode.ReadWrite);
            var after = await writable.HandleAsync(JsonRpc.Request(2, "tools/list"), CancellationToken.None);
            Assert.Contains(after["result"]["tools"], t => (string)t["name"] == "set_attribute");
        }

        [Fact]
        public async Task ToolsCall_returns_text_content()
        {
            var server = Server(out _);

            var reply = await server.HandleAsync(JsonRpc.Request(3, "tools/call", new JObject { ["name"] = "whoami", ["arguments"] = new JObject() }), CancellationToken.None);

            var text = (string)reply["result"]["content"][0]["text"];
            Assert.Contains("\"login\":\"demo\"", text);
            Assert.Null(reply["result"]["isError"]);
        }

        [Fact]
        public async Task Unknown_method_is_protocol_error()
        {
            var server = Server(out _);

            var reply = await server.HandleAsync(JsonRpc.Request(4, "resources/list"), CancellationToken.None);

            Assert.Equal(RpcCodes.MethodNotFound, (int)reply["error"]["code"]);
        }

        [Fact]
        public async Task ToolsCall_without_name_is_invalid_params()
        {
            var server = Server(out _);

            var reply = await server.HandleAsync(JsonRpc.Request(5, "tools/call", new JObject()), CancellationToken.None);

            Assert.Equal(RpcCodes.InvalidParams, (int)reply["error"]["code"]);
        }

        [Fact]
        public async Task Tool_exception_becomes_error_result_not_protocol_error()
        {
            var server = new McpServer(new ThrowingProvider(), "x", "1", null);

            var reply = await server.HandleAsync(JsonRpc.Request(6, "tools/call", new JObject { ["name"] = "boom" }), CancellationToken.None);

            Assert.Null(reply["error"]);
            Assert.True((bool)reply["result"]["isError"]);
            Assert.Contains("взрыв", (string)reply["result"]["content"][0]["text"]);
        }

        private sealed class ThrowingProvider : IMcpToolProvider
        {
            public event EventHandler ToolsChanged { add { } remove { } }

            public System.Collections.Generic.IReadOnlyList<McpToolDefinition> ListTools() => new McpToolDefinition[0];

            public Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation) => throw new InvalidOperationException("взрыв");
        }
    }
}
