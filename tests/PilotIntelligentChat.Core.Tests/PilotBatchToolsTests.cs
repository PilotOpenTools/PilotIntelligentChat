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
    public class PilotBatchToolsTests
    {
        private static readonly string[] ObjectColumns = { "id", "name", "type", "created", "creator", "modified" };

        private static (PilotTools tools, FakeGateway gateway) Create(Func<string, bool> groupEnabled = null, WriteMode mode = WriteMode.ReadOnly)
        {
            var gateway = new FakeGateway();
            var tools = new PilotTools(gateway, new FakeConfirmations(), new WriteModeSwitch(mode), groupEnabled: groupEnabled);
            return (tools, gateway);
        }

        private static PilotTable ManyObjects(int count)
        {
            var table = new PilotTable { Columns = ObjectColumns, Total = count };
            for (var i = 0; i < count; i++)
                table.Rows.Add(new object[] { Guid.NewGuid().ToString(), "Документ " + i, "Document", "2026-01-01T00:00:00", "Демо", null });
            return table;
        }

        [Fact]
        public async Task Search_returns_a_preview_and_keeps_all_rows_in_a_set()
        {
            var (tools, gateway) = Create();
            gateway.Tables["search"] = () => ManyObjects(60);
            var store = new DataSetStore();

            McpResultJson json;
            using (DataSetScope.Enter(store))
                json = await Call(tools, "search_objects", new JObject { ["type"] = "Document" });

            Assert.Equal("s1", (string)json.Body["set"]);
            Assert.Equal(60, (int)json.Body["total"]);
            Assert.Equal(25, json.Body["rows"].Count());
            Assert.Equal(60, store.Get("s1").Rows.Count);
            Assert.Contains("set_transform", (string)json.Body["note"]);
        }

        [Fact]
        public async Task Search_reports_when_the_server_found_more_than_it_returned()
        {
            var (tools, gateway) = Create();
            gateway.Tables["search"] = () =>
            {
                var table = ManyObjects(10);
                table.Total = 5000;
                return table;
            };

            using (DataSetScope.Enter(new DataSetStore()))
            {
                var json = await Call(tools, "search_objects", new JObject { ["query"] = "x" });
                Assert.Contains("Сервер нашёл 5000", (string)json.Body["note"]);
            }
        }

        [Fact]
        public async Task Search_passes_every_condition_to_the_gateway()
        {
            var (tools, gateway) = Create();

            await tools.CallAsync("search_objects", new JObject
            {
                ["query"] = "договор",
                ["type"] = "Contract",
                ["under"] = "33333333-3333-3333-3333-333333333333",
                ["creator"] = "ivanov",
                ["state"] = "Согласовано",
                ["createdFrom"] = "2026-01-01",
                ["createdTo"] = "2026-03-31",
                ["modifiedFrom"] = "2026-06-01T10:00",
                ["where"] = new JObject { ["Code"] = "A-1" },
                ["minSize"] = 1048576,
                ["sort"] = "Modified",
                ["desc"] = true,
                ["fields"] = new JArray("id", "path"),
                ["attributes"] = "Code, Status",
            }, CancellationToken.None);

            var q = gateway.LastQuery;
            Assert.Equal("договор", q.Text);
            Assert.Equal("Contract", q.TypeName);
            Assert.Equal(Guid.Parse("33333333-3333-3333-3333-333333333333"), q.UnderId);
            Assert.Equal("ivanov", q.Creator);
            Assert.Equal("Согласовано", q.State);
            Assert.Equal(new DateTime(2026, 1, 1), q.CreatedFrom);
            Assert.Equal(new DateTime(2026, 4, 1), q.CreatedTo);
            Assert.Equal(new DateTime(2026, 6, 1, 10, 0, 0), q.ModifiedFrom);
            Assert.Equal("A-1", q.Attributes["Code"]);
            Assert.Equal(1048576L, q.MinFileSize);
            Assert.True(q.Descending);
            Assert.Equal(new[] { "id", "path" }, gateway.LastProjection.Fields);
            Assert.Equal(new[] { "Code", "Status" }, gateway.LastProjection.Attributes);
        }

        [Theory]
        [InlineData("{\"where\":{\"Code\":\"1\"}}", "нужен type")]
        [InlineData("{\"query\":\"x\",\"createdFrom\":\"вчера\"}", "не дата")]
        [InlineData("{\"query\":\"x\",\"sort\":\"name\"}", "created, modified или size")]
        [InlineData("{\"query\":\"x\",\"under\":\"abc\"}", "не GUID")]
        [InlineData("{\"query\":\"x\",\"fields\":[\"nope\"]}", "Нет поля")]
        public async Task Bad_search_arguments_explain_themselves(string json, string expected)
        {
            var (tools, gateway) = Create();

            var result = await tools.CallAsync("search_objects", JObject.Parse(json), CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Contains(expected, result.Text);
            Assert.Empty(gateway.Calls);
        }

        [Fact]
        public async Task Get_objects_takes_ids_from_a_set_column()
        {
            var (tools, gateway) = Create();
            var good = Guid.NewGuid();
            var store = new DataSetStore();
            var set = store.Add(new[] { "doc", "name" }, new[]
            {
                new object[] { good.ToString(), "a" },
                new object[] { "не guid", "b" },
                new object[] { good.ToString(), "дубль" },
            }, "t", out _);

            using (DataSetScope.Enter(store))
                await tools.CallAsync("get_objects", new JObject { ["set"] = set.Id, ["idColumn"] = "doc", ["attributes"] = new JArray("*") }, CancellationToken.None);

            Assert.Equal(new[] { good }, gateway.LastIds);
            Assert.Equal(new[] { "*" }, gateway.LastProjection.Attributes);
        }

        [Fact]
        public async Task Get_objects_with_a_missing_set_says_what_sets_exist()
        {
            var (tools, _) = Create();

            using (DataSetScope.Enter(new DataSetStore()))
            {
                var result = await tools.CallAsync("get_objects", new JObject { ["set"] = "s7" }, CancellationToken.None);
                Assert.True(result.IsError);
                Assert.Contains("s7", result.Text);
            }
        }

        [Fact]
        public async Task Get_objects_refuses_more_than_the_per_call_limit()
        {
            var (tools, gateway) = Create();
            var ids = new JArray(Enumerable.Range(0, 501).Select(i => (object)Guid.NewGuid().ToString()).ToArray());

            var result = await tools.CallAsync("get_objects", new JObject { ["ids"] = ids }, CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Contains("не больше 500", result.Text);
            Assert.Empty(gateway.Calls);
        }

        [Fact]
        public async Task Walk_tree_clamps_depth_and_defaults_to_the_database_root()
        {
            var (tools, gateway) = Create();

            await tools.CallAsync("walk_tree", new JObject { ["depth"] = 99, ["max"] = 99999, ["type"] = "Folder" }, CancellationToken.None);

            Assert.Contains("walk:" + Guid.Empty + ":8:Folder:2000", gateway.Calls);
        }

        [Fact]
        public async Task People_and_org_units_are_published_as_sets()
        {
            var (tools, gateway) = Create();
            gateway.Tables["people"] = () => FakeGateway.Table(new[] { "id", "login", "name" }, new object[] { 1L, "ivanov", "Иванов" });
            var store = new DataSetStore();

            using (DataSetScope.Enter(store))
            {
                var people = await Call(tools, "find_people", new JObject { ["query"] = "иван" });
                var units = await Call(tools, "find_org_units", new JObject { ["kind"] = "position" });

                Assert.Equal("s1", (string)people.Body["set"]);
                Assert.Equal("s2", (string)units.Body["set"]);
            }
            Assert.Contains("people:иван:200", gateway.Calls);
            Assert.Contains("units::position", gateway.Calls);
        }

        [Fact]
        public async Task History_accepts_several_objects_from_a_set()
        {
            var (tools, gateway) = Create();
            var store = new DataSetStore();
            var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
            var set = store.Add(new[] { "id" }, ids.Select(i => new object[] { i.ToString() }), "t", out _);

            using (DataSetScope.Enter(store))
                await tools.CallAsync("get_history", new JObject { ["set"] = set.Id, ["max"] = 5000 }, CancellationToken.None);

            Assert.Equal(ids, gateway.LastIds);
            Assert.Contains("history:3:1000", gateway.Calls);
        }

        [Fact]
        public async Task Get_object_include_adds_sections_to_one_answer()
        {
            var (tools, gateway) = Create();
            gateway.Tables["access"] = () => FakeGateway.Table(new[] { "who", "level" }, new object[] { "Бухгалтеры", "ViewEdit" });
            gateway.Tables["relations"] = () => FakeGateway.Table(new[] { "name", "target" }, new object[] { "Приложение", "Чертёж" });

            var json = await Call(tools, "get_object", new JObject { ["id"] = Guid.NewGuid().ToString(), ["include"] = "access, relations" });

            Assert.Equal("Бухгалтеры", (string)json.Body["access"]["rows"][0][0]);
            Assert.Equal("Чертёж", (string)json.Body["relations"]["rows"][0][1]);
            Assert.Null(json.Body["history"]);
        }

        [Fact]
        public async Task Get_object_rejects_an_unknown_section()
        {
            var (tools, _) = Create();

            var result = await tools.CallAsync("get_object", new JObject { ["id"] = Guid.NewGuid().ToString(), ["include"] = "everything" }, CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Contains("path, children, relations, access, history", result.Text);
        }

        [Fact]
        public async Task Compare_objects_shows_only_what_differs()
        {
            var (tools, gateway) = Create();
            var a = Guid.NewGuid().ToString();
            var b = Guid.NewGuid().ToString();
            gateway.Tables["objects"] = () => FakeGateway.Table(new[] { "id", "name", "type", "Code", "Status", "Owner", "Empty" },
                new object[] { a, "Версия 1", "Document", "A-1", "Черновик", "Иванов", null },
                new object[] { b, "Версия 2", "Document", "A-1", "Согласовано", "Иванов", null });

            var json = await Call(tools, "compare_objects", new JObject { ["ids"] = new JArray(a, b) });

            Assert.Equal(1, (int)json.Body["different"]);
            Assert.Equal(2, (int)json.Body["same"]);
            Assert.Equal("Черновик", (string)json.Body["differences"]["Status"][a]);
            Assert.Equal("Согласовано", (string)json.Body["differences"]["Status"][b]);
            Assert.Null(json.Body["differences"]["Code"]);
        }

        [Fact]
        public async Task Compare_objects_needs_two_objects()
        {
            var (tools, _) = Create();

            var result = await tools.CallAsync("compare_objects", new JObject { ["ids"] = new JArray(Guid.NewGuid().ToString()) }, CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Contains("два объекта", result.Text);
        }

        [Fact]
        public async Task A_switched_off_group_disappears_from_the_list_and_cannot_be_called()
        {
            var (tools, gateway) = Create(groupEnabled: id => id != PilotToolGroups.Read, mode: WriteMode.ReadWrite);

            var names = tools.ListTools().Select(t => t.Name).ToArray();
            var result = await tools.CallAsync("search_objects", new JObject { ["query"] = "x" }, CancellationToken.None);

            Assert.DoesNotContain("search_objects", names);
            Assert.Contains("set_attribute", names);
            Assert.True(result.IsError);
            Assert.Contains("выключена", result.Text);
            Assert.Empty(gateway.Calls);
        }

        [Fact]
        public void Every_tool_belongs_to_a_declared_group()
        {
            var (tools, _) = Create();

            Assert.All(tools.AllTools, t => Assert.Contains(PilotToolGroups.Declared, g => g.Id == tools.GroupOf(t.Name)));
            Assert.Equal(PilotToolGroups.Edit, tools.GroupOf("set_attribute"));
            Assert.Equal(PilotToolGroups.Read, tools.GroupOf("compare_objects"));
        }

        [Fact]
        public void Pilot_read_tools_never_claim_to_change_data()
        {
            var (tools, _) = Create();

            var readGroup = tools.AllTools.Where(t => tools.GroupOf(t.Name) == PilotToolGroups.Read);

            Assert.All(readGroup, t => Assert.True(t.ReadOnly, t.Name));
        }

        private sealed class McpResultJson
        {
            public JObject Body;
        }

        private static async Task<McpResultJson> Call(PilotTools tools, string name, JObject args)
        {
            var result = await tools.CallAsync(name, args, CancellationToken.None);
            Assert.False(result.IsError, result.Text);
            return new McpResultJson { Body = JObject.Parse(result.Text) };
        }
    }
}
