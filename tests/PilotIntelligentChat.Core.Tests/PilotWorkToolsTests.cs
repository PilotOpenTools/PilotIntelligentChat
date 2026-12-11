using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>Задания, процессы, чаты, настройки, связи, подписи и итоговые права: проверка аргументов и передача шлюзу.</summary>
    public class PilotWorkToolsTests
    {
        private static readonly string[] WorkTools = { "find_tasks", "chat_list", "chat_read", "get_settings", "create_task", "create_workflow", "chat_send" };
        private static readonly string[] WorkWriteTools = { "create_task", "create_workflow", "chat_send" };

        private static (PilotTools tools, FakeGateway gateway, FakeConfirmations confirm) Create(WriteMode mode = WriteMode.ReadWrite, Func<string, bool> groupEnabled = null)
        {
            var gateway = new FakeGateway();
            var confirm = new FakeConfirmations();
            return (new PilotTools(gateway, confirm, new WriteModeSwitch(mode), groupEnabled: groupEnabled), gateway, confirm);
        }

        private static async Task<JObject> Ok(PilotTools tools, string name, JObject args)
        {
            var result = await tools.CallAsync(name, args, CancellationToken.None);
            Assert.False(result.IsError, result.Text);
            return JObject.Parse(result.Text);
        }

        private static async Task<string> Fail(PilotTools tools, string name, JObject args)
        {
            var result = await tools.CallAsync(name, args, CancellationToken.None);
            Assert.True(result.IsError, "ожидалась ошибка: " + result.Text);
            return result.Text;
        }

        private static string Id() => Guid.NewGuid().ToString();

        // ---- группа ----

        [Fact]
        public void Work_group_is_declared_off_by_default_and_holds_all_its_tools()
        {
            var declared = PilotToolGroups.Declared.Single(g => g.Id == PilotToolGroups.Work);
            Assert.False(declared.EnabledByDefault);

            var (tools, _, _) = Create();
            foreach (var name in WorkTools)
                Assert.Equal(PilotToolGroups.Work, tools.GroupOf(name));
            foreach (var name in WorkWriteTools)
                Assert.False(tools.AllTools.Single(t => t.Name == name).ReadOnly);
            Assert.True(tools.AllTools.Single(t => t.Name == "find_tasks").ReadOnly);
        }

        [Fact]
        public void Work_write_tools_are_hidden_in_read_only_mode_and_everything_hides_when_the_group_is_off()
        {
            var (readOnly, _, _) = Create(WriteMode.ReadOnly);
            Assert.DoesNotContain(readOnly.ListTools(), t => WorkWriteTools.Contains(t.Name));
            Assert.Contains(readOnly.ListTools(), t => t.Name == "chat_list");

            var (off, _, _) = Create(groupEnabled: id => id != PilotToolGroups.Work);
            Assert.DoesNotContain(off.ListTools(), t => WorkTools.Contains(t.Name));
        }

        [Fact]
        public async Task Disabled_work_group_tells_the_model_how_to_turn_it_on()
        {
            var (tools, gateway, _) = Create(groupEnabled: id => id != PilotToolGroups.Work);

            Assert.Contains("выключена", await Fail(tools, "chat_list", new JObject()));
            Assert.DoesNotContain(gateway.Calls, c => c.StartsWith("chats:"));
        }

        // ---- задания ----

        [Fact]
        public async Task Find_tasks_passes_filters_and_clamps_the_row_count()
        {
            var (tools, gateway, _) = Create(WriteMode.ReadOnly);
            var attached = Guid.NewGuid();

            using (DataSetScope.Enter(new DataSetStore()))
                await Ok(tools, "find_tasks", new JObject
                {
                    ["query"] = "акт", ["executor"] = "me", ["initiator"] = "ivanov", ["state"] = "В работе",
                    ["deadlineFrom"] = "2026-12-01", ["deadlineTo"] = "2026-12-31", ["attached"] = attached.ToString(), ["max"] = 99999,
                });

            var q = gateway.LastTaskQuery;
            Assert.Equal("акт", q.Text);
            Assert.Equal("me", q.Executor);
            Assert.Equal("ivanov", q.Initiator);
            Assert.Equal("В работе", q.State);
            Assert.Equal(attached, q.Attached);
            Assert.Equal(new DateTime(2026, 12, 1), q.DeadlineFrom.Value.Date);
            Assert.True(q.DeadlineTo.Value > new DateTime(2026, 12, 31));
            Assert.True(q.Max <= 500 && q.Max > 0);
        }

        [Fact]
        public async Task Find_tasks_rejects_a_bad_attachment_id()
        {
            var (tools, gateway, _) = Create(WriteMode.ReadOnly);

            Assert.Contains("не GUID", await Fail(tools, "find_tasks", new JObject { ["attached"] = "нет" }));
            Assert.Null(gateway.LastTaskQuery);
        }

        [Fact]
        public async Task Create_task_asks_once_and_hands_the_request_to_the_gateway()
        {
            var (tools, gateway, confirm) = Create();
            var doc = Guid.NewGuid();

            var body = await Ok(tools, "create_task", new JObject
            {
                ["type"] = "task_simple",
                ["attributes"] = new JObject { ["Name"] = "Проверить раздел АР", ["Description"] = "До пятницы" },
                ["executors"] = new JArray("Главный инженер", "petrov"),
                ["initiator"] = "ГИП",
                ["deadline"] = "2026-12-25",
                ["attachments"] = new JArray(doc.ToString(), doc.ToString()),
            });

            Assert.Single(confirm.Requests);
            Assert.True((bool)body["applied"]);
            var r = gateway.LastNewTask;
            Assert.Equal("task_simple", r.Type);
            Assert.Equal("Проверить раздел АР", r.Attributes["Name"]);
            Assert.Equal(new[] { "Главный инженер", "petrov" }, r.Executors);
            Assert.Equal("ГИП", r.Initiator);
            Assert.Equal(new[] { doc }, r.Attachments);
            Assert.Equal(new DateTime(2026, 12, 25), r.Deadline.Value.Date);
            Assert.Contains("apply:NewTaskRequest", gateway.Calls);
        }

        [Theory]
        [InlineData("{\"attributes\":{\"Name\":\"x\"}}", "исполнител")]
        [InlineData("{\"executors\":[\"a\"],\"deadline\":\"вчера\"}", "дата")]
        [InlineData("{\"executors\":[\"a\"],\"attachments\":[\"нет\"]}", "не GUID")]
        public async Task Create_task_rejects_unclear_requests_before_asking(string json, string expected)
        {
            var (tools, gateway, confirm) = Create();

            Assert.Contains(expected, await Fail(tools, "create_task", JObject.Parse(json)));
            Assert.Empty(confirm.Requests);
            Assert.DoesNotContain(gateway.Calls, c => c.StartsWith("plan_task"));
        }

        [Fact]
        public async Task Create_task_dry_run_shows_the_plan_without_a_card()
        {
            var (tools, gateway, confirm) = Create();

            var body = await Ok(tools, "create_task", new JObject { ["executors"] = new JArray("a"), ["dryRun"] = true });

            Assert.True((bool)body["dryRun"]);
            Assert.Empty(confirm.Requests);
            Assert.DoesNotContain(gateway.Calls, c => c.StartsWith("apply:"));
        }

        [Fact]
        public async Task Create_workflow_collects_types_stages_and_task_attributes()
        {
            var (tools, gateway, confirm) = Create();

            await Ok(tools, "create_workflow", new JObject
            {
                ["type"] = "workflow_simple",
                ["stageType"] = "stage_simple",
                ["taskType"] = "task_simple",
                ["attributes"] = new JObject { ["Name"] = "Согласование проекта" },
                ["stages"] = new JArray(
                    new JObject { ["executors"] = new JArray("ГИП"), ["attributes"] = new JObject { ["Name"] = "Проверить" } },
                    new JObject { ["executors"] = new JArray("Начальник отдела", "Юрист") }),
            });

            Assert.Single(confirm.Requests);
            var r = gateway.LastNewWorkflow;
            Assert.Equal("workflow_simple", r.Type);
            Assert.Equal("stage_simple", r.StageType);
            Assert.Equal("task_simple", r.TaskType);
            Assert.Equal("Согласование проекта", r.Attributes["Name"]);
            Assert.Equal(2, r.Stages.Count);
            Assert.Equal("Проверить", r.Stages[0].Attributes["Name"]);
            Assert.Equal(new[] { "Начальник отдела", "Юрист" }, r.Stages[1].Executors);
        }

        [Theory]
        [InlineData("{}", "стадии")]
        [InlineData("{\"stages\":[]}", "стадии")]
        [InlineData("{\"stages\":[{\"attributes\":{}}]}", "executors")]
        [InlineData("{\"stages\":[\"a\"]}", "объекты")]
        public async Task Create_workflow_rejects_unclear_stages(string json, string expected)
        {
            var (tools, gateway, confirm) = Create();

            Assert.Contains(expected, await Fail(tools, "create_workflow", JObject.Parse(json)));
            Assert.Empty(confirm.Requests);
            Assert.Null(gateway.LastNewWorkflow);
        }

        // ---- чаты ----

        [Fact]
        public async Task Chat_list_passes_filters_in_lower_case_and_validates_kind()
        {
            var (tools, gateway, _) = Create(WriteMode.ReadOnly);
            var obj = Guid.NewGuid();

            using (DataSetScope.Enter(new DataSetStore()))
                await Ok(tools, "chat_list", new JObject { ["query"] = "проект", ["kind"] = "Group", ["member"] = "ivanov", ["object"] = obj.ToString(), ["max"] = 1000 });

            var q = gateway.LastChatQuery;
            Assert.Equal("group", q.Kind);
            Assert.Equal("ivanov", q.Member);
            Assert.Equal(obj, q.Object);
            Assert.Equal(100, q.Max);

            Assert.Contains("kind", await Fail(tools, "chat_list", new JObject { ["kind"] = "канал" }));
            Assert.Contains("не GUID", await Fail(tools, "chat_list", new JObject { ["object"] = "нет" }));
        }

        [Fact]
        public async Task Chat_read_needs_a_chat_or_a_search_text()
        {
            var (tools, gateway, _) = Create(WriteMode.ReadOnly);

            Assert.Contains("chat", await Fail(tools, "chat_read", new JObject()));
            Assert.Contains("chat", await Fail(tools, "chat_read", new JObject { ["members"] = true }));
            Assert.Null(gateway.LastChatMessages);

            var chat = Guid.NewGuid();
            using (DataSetScope.Enter(new DataSetStore()))
            {
                await Ok(tools, "chat_read", new JObject { ["chat"] = chat.ToString(), ["max"] = 99999, ["from"] = "2026-12-01" });
                Assert.Equal(chat, gateway.LastChatMessages.ChatId);
                Assert.Equal(500, gateway.LastChatMessages.Max);
                Assert.Equal(new DateTime(2026, 12, 1), gateway.LastChatMessages.From.Value.Date);

                await Ok(tools, "chat_read", new JObject { ["query"] = "срок" });
                Assert.Null(gateway.LastChatMessages.ChatId);
                Assert.Equal("срок", gateway.LastChatMessages.Text);
            }
        }

        [Fact]
        public async Task Chat_send_writes_to_an_existing_chat_after_one_card()
        {
            var (tools, gateway, confirm) = Create();
            var chat = Guid.NewGuid();
            var reply = Guid.NewGuid();

            await Ok(tools, "chat_send", new JObject { ["chat"] = chat.ToString(), ["text"] = "Готово, смотрите акт", ["replyTo"] = reply.ToString() });

            Assert.Single(confirm.Requests);
            Assert.Equal(chat, gateway.LastChatSend.ChatId);
            Assert.Equal(reply, gateway.LastChatSend.ReplyTo);
            Assert.Equal("Готово, смотрите акт", gateway.LastChatSend.Text);
            Assert.Contains("apply:ChatSendRequest", gateway.Calls);
        }

        [Fact]
        public async Task Chat_send_can_edit_an_own_message_in_a_chat()
        {
            var (tools, gateway, confirm) = Create();
            var chat = Guid.NewGuid();
            var message = Guid.NewGuid();

            await Ok(tools, "chat_send", new JObject { ["chat"] = chat.ToString(), ["edit"] = message.ToString(), ["text"] = "Исправленный текст" });

            Assert.Single(confirm.Requests);
            Assert.Equal(message, gateway.LastChatSend.Edit);
            Assert.Equal("Исправленный текст", gateway.LastChatSend.Text);
        }

        [Fact]
        public async Task Chat_send_creates_a_new_chat_with_members_and_objects()
        {
            var (tools, gateway, _) = Create();
            var obj = Guid.NewGuid();

            await Ok(tools, "chat_send", new JObject
            {
                ["newName"] = "Обсуждение акта", ["kind"] = "Object", ["members"] = new JArray("ivanov", "petrov"),
                ["objects"] = new JArray(obj.ToString()), ["text"] = "Коллеги, посмотрите",
            });

            var r = gateway.LastChatSend;
            Assert.Null(r.ChatId);
            Assert.Equal("Обсуждение акта", r.NewName);
            Assert.Equal("object", r.NewKind);
            Assert.Equal(new[] { "ivanov", "petrov" }, r.Members);
            Assert.Equal(new[] { obj }, r.Objects);
        }

        [Theory]
        [InlineData("{\"text\":\"привет\"}", "chat")]
        [InlineData("{\"chat\":\"нет\",\"text\":\"x\"}", "не GUID")]
        [InlineData("{\"chat\":\"00000000-0000-0000-0000-000000000001\"}", "text")]
        [InlineData("{\"chat\":\"00000000-0000-0000-0000-000000000001\",\"text\":\"x\",\"newName\":\"y\"}", "вместе нельзя")]
        [InlineData("{\"newName\":\"y\",\"kind\":\"канал\"}", "kind")]
        [InlineData("{\"chat\":\"00000000-0000-0000-0000-000000000001\",\"text\":\"x\",\"replyTo\":\"нет\"}", "replyTo")]
        [InlineData("{\"text\":\"x\",\"edit\":\"00000000-0000-0000-0000-000000000002\"}", "укажи chat")]
        [InlineData("{\"chat\":\"00000000-0000-0000-0000-000000000001\",\"text\":\"x\",\"edit\":\"00000000-0000-0000-0000-000000000002\",\"replyTo\":\"00000000-0000-0000-0000-000000000003\"}", "вместе нельзя")]
        public async Task Chat_send_rejects_unclear_requests_before_asking(string json, string expected)
        {
            var (tools, gateway, confirm) = Create();

            Assert.Contains(expected, await Fail(tools, "chat_send", JObject.Parse(json)));
            Assert.Empty(confirm.Requests);
            Assert.Null(gateway.LastChatSend);
        }

        [Fact]
        public async Task Chat_send_refuses_very_long_messages()
        {
            var (tools, gateway, _) = Create();

            Assert.Contains("длиннее", await Fail(tools, "chat_send", new JObject { ["chat"] = Id(), ["text"] = new string('я', 4001) }));
            Assert.Null(gateway.LastChatSend);
        }

        // ---- настройки ----

        [Fact]
        public async Task Get_settings_reads_one_key_or_the_known_ones()
        {
            var (tools, gateway, _) = Create(WriteMode.ReadOnly);

            using (DataSetScope.Enter(new DataSetStore()))
            {
                await Ok(tools, "get_settings", new JObject { ["key"] = "Favorites" });
                Assert.Equal("Favorites", gateway.LastSettingsKey);
                await Ok(tools, "get_settings", new JObject());
                Assert.Null(gateway.LastSettingsKey);
            }
        }

        // ---- итоговые права ----

        [Fact]
        public async Task Get_access_with_who_asks_for_the_effective_access_of_that_unit()
        {
            var (tools, gateway, _) = Create(WriteMode.ReadOnly);
            var id = Guid.NewGuid();

            using (DataSetScope.Enter(new DataSetStore()))
                await Ok(tools, "get_access", new JObject { ["id"] = id.ToString(), ["who"] = "Главный инженер" });

            Assert.Equal("Главный инженер", gateway.LastWho);
            Assert.Contains("effective:" + id + ":Главный инженер", gateway.Calls);
        }
    }
}
