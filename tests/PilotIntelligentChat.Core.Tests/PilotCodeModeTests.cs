using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Tools;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Settings;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    // Jint counts allocations on the executing thread. During sleep or waitFor another
    // xUnit collection can reuse that thread and consume the script's memory budget.
    [CollectionDefinition("Pilot Code Mode", DisableParallelization = true)]
    public sealed class PilotCodeModeCollection { }

    [Collection("Pilot Code Mode")]
    public class PilotCodeModeTests : IDisposable
    {
        private readonly FakeGateway _gateway = new FakeGateway();
        private readonly FakeConfirmations _cards = new FakeConfirmations();
        private readonly WriteModeSwitch _mode = new WriteModeSwitch(WriteMode.ReadOnly);
        private readonly CodeModeToolProvider _session;
        private readonly PilotTools _pilot;

        public PilotCodeModeTests()
        {
            _pilot = new PilotTools(_gateway, _cards, _mode, groupEnabled: group => group != PilotToolGroups.Work);
            var sets = new DataSetStore();
            var providers = new List<IMcpToolProvider> { new PilotExternalTools(_pilot), DataSetTools.Create(sets, null, _mode, _cards, null) };
            new PilotCodeModeModule().ContributeTools(new ToolModuleContext { Providers = providers, DataSets = sets });
            _session = new CompositeToolProvider(providers, dataSets: sets)
                .UseCodeMode(PilotCodeModeModule.Options());
        }

        public void Dispose() => _session.Dispose();

        private Task<McpToolResult> Call(string name, string code) =>
            _session.CallAsync(name, new JObject { ["code"] = code }, CancellationToken.None);

        [Fact]
        public void Profile_reports_the_loaded_assembly_version()
        {
            var expected = typeof(Plugin.Hosting.PilotProfile).Assembly.GetName().Version.ToString(3);
            Assert.Equal(expected, Plugin.Hosting.PilotProfile.Create().Version);
        }

        [Fact]
        public async Task External_gateway_keeps_direct_tools_and_isolates_scripts()
        {
            var external = new PilotExternalTools(_pilot);
            var names = external.ListTools().Select(t => t.Name).ToArray();
            Assert.Equal(_pilot.ListTools().Select(t => t.Name).Concat(new[] { "search", "execute" }), names);
            Assert.Equal(names.Length, names.Distinct().Count());
            Assert.True(external.ListTools().Single(t => t.Name == "execute").ReadOnly);
            var direct = await external.CallAsync("whoami", new JObject(), CancellationToken.None);
            Assert.Equal("demo", (string)JObject.Parse(direct.Text)["login"]);
            var hidden = _pilot.AllTools.First(t => _pilot.GroupOf(t.Name) == PilotToolGroups.Work);
            var lookup = await external.CallAsync("search", new JObject
            {
                ["code"] = $"describe(['{hidden.Name}','set_attribute','execute','set_load'])",
            }, CancellationToken.None);
            Assert.Equal("[null,null,null,null]", lookup.Text);

            _gateway.Tables["objects"] = () => FakeGateway.Table(new[] { "children" }, new object[] { 7L });
            var answer = await external.CallAsync("execute", new JObject
            {
                ["code"] = @"await sleep(5);
                    const p = await waitFor(() => tools.get_objects({ids:['22222222-2222-2222-2222-222222222222']}));
                    return (await tools.set_view({set:p.set})).items[0].children;"
            }, CancellationToken.None);
            Assert.False(answer.IsError, answer.Text);
            Assert.Equal("7", answer.Text);
            var expired = await external.CallAsync("execute", new JObject
            {
                ["code"] = "tools.set_view({set:'s1'})"
            }, CancellationToken.None);
            Assert.True(expired.IsError);
            _mode.Set(WriteMode.ReadWrite);
            Assert.False(external.ListTools().Single(t => t.Name == "execute").ReadOnly);
            Assert.Empty(_cards.Requests);
        }

        [Fact]
        public async Task Prompt_keeps_access_rules_and_loads_remark_details_only_when_visible()
        {
            var profile = Plugin.Hosting.PilotProfile.Create();
            Assert.True(profile.ProvidesExternalCodeMode);
            Assert.True(profile.SystemPrompt.Length < 1000);
            Assert.Contains("После отказа", profile.SystemPrompt);
            Assert.DoesNotContain("add_remarks", profile.SystemPrompt);
            var notes = _session.PromptNotes();
            Assert.Contains("get_type({name:obj.type})", notes);
            Assert.Contains("get_type_schema({id:obj.id})", notes);
            Assert.DoesNotContain("add_remarks", notes);

            _mode.Set(WriteMode.ReadWrite);
            Assert.Contains("describe('add_remarks')", _session.PromptNotes());
            var schema = await Call("search", "async () => describe('add_remarks')");
            Assert.False(schema.IsError, schema.Text);
            Assert.Contains("remark-required-attributes", schema.Text);
            Assert.Contains("get_remarks", schema.Text);

            _mode.Set(WriteMode.ReadOnly);
            Assert.Equal(notes, _session.PromptNotes());
        }

        [Fact]
        public async Task Discovery_returns_arguments_and_only_visible_schemas()
        {
            var result = await Call("search",
                "async () => [search('GetObject', 1)[0], describe(['get_object','get_type','set_attribute'])]");
            Assert.False(result.IsError, result.Text);
            var rows = JArray.Parse(result.Text);
            Assert.Equal("get_object", (string)rows[0]["name"]);
            Assert.Contains("id: string", (string)rows[0]["args"]);
            Assert.Contains("include?", (string)rows[0]["args"]);
            Assert.Equal("id", (string)rows[1][0]["inputSchema"]["required"][0]);
            Assert.Equal("name", (string)rows[1][1]["inputSchema"]["required"][0]);
            Assert.Equal(JTokenType.Null, rows[1][2].Type);
        }

        [Fact]
        public async Task Catalog_lookup_and_field_aliases_work_in_a_statement_body()
        {
            _gateway.Tables["objects"] = () => FakeGateway.Table(new[] { "children" },
                new object[] { 0L }, new object[] { 7L });
            var result = await Call("execute", @"
                let found = await tools.search({query:'set_transform',limit:1});
                const defs = await tools.describe(['set_transform','set_view']);
                const same = await tools.call('describe',{names:['set_transform']});
                if (defs[0].name !== same[0].name || defs[1].name !== 'set_view') throw Error('schema');
                var p = await tools.get_objects({ids:['22222222-2222-2222-2222-222222222222']});
                const t = await tools.set_transform({set:p.set,steps:[
                    {where:[{field:'children',op:'gt',value:0}]},
                    {group:{by:[],aggs:[{op:'sum',field:'children',as:'total'},{op:'count'}]}}]});
                return [found[0].name,t.items[0].total,t.items[0].count];");
            Assert.False(result.IsError, result.Text);
            Assert.Equal("[\"set_transform\",7,1]", result.Text);
            Assert.Contains("describe('set_transform')", _session.PromptNotes());
            Assert.Single(_gateway.Calls);
        }

        [Fact]
        public async Task Basic_card_exposes_child_count_without_loading_the_list()
        {
            var id = Guid.NewGuid();
            var result = await Call("execute", $"async () => tools.get_object({{id:'{id}'}})");
            Assert.False(result.IsError, result.Text);
            var card = JObject.Parse(result.Text);
            Assert.Equal(0, (int)card["children"]);
            Assert.Null(card["childrenList"]);
            Assert.Equal(new[] { "get_object:" + id }, _gateway.Calls);
        }

        [Fact]
        public async Task Model_receives_two_schemas_and_only_the_returned_field()
        {
            var args = new JObject { ["code"] = "async () => { await sleep(1); return (await waitFor(() => tools.whoami({}))).login; }" };
            var handler = new FakeHandler((i, request, body) => i == 0
                ? FakeHandler.Sse(FakeHandler.ToolDelta(0, "call_1", "execute", args.ToString()), FakeHandler.TextDelta("", "tool_calls"))
                : FakeHandler.Sse(FakeHandler.TextDelta("demo", "stop")));
            using var http = new HttpClient(handler);
            var settings = new BuiltInAgentSettings { BaseUrl = "https://api.example.test/v1", ApiKey = "test" };
            using var agent = new BuiltInAgentConnection(http, settings, "m", "Pilot", _session, new RecordingSink(), toolLabel: "pilot");
            await agent.StartAsync(CancellationToken.None);
            await agent.PromptAsync("Мой логин", CancellationToken.None);

            Assert.Equal(2, handler.Bodies.Count);
            var second = JObject.Parse(handler.Bodies[1]);
            Assert.Equal(new[] { "search", "execute" }, second["tools"].Select(t => (string)t["function"]["name"]));
            var answer = second["messages"].Single(m => (string)m["role"] == "tool");
            Assert.Equal("demo", (string)answer["content"]);
        }

        [Fact]
        public async Task Discovery_uses_current_access_and_only_two_schemas_go_to_the_model()
        {
            var tools = _session.ListTools();
            Assert.Equal(new[] { "search", "execute" }, tools.Select(t => t.Name));
            Assert.All(tools, t => Assert.True(t.ReadOnly));
            Assert.True(tools.Sum(t => t.ToJson().ToString().Length) * 4 < _pilot.ListTools().Sum(t => t.ToJson().ToString().Length));
            Assert.Contains("Code Mode", _session.PromptNotes());
            var hidden = _pilot.AllTools.First(t => _pilot.GroupOf(t.Name) == PilotToolGroups.Work);
            var result = await Call("search", $"async () => [describe('{hidden.Name}'), describe('set_attribute'), describe('whoami').name]");
            Assert.Equal("[null,null,\"whoami\"]", result.Text);
            Assert.True((await Call("search", "async () => tools.whoami({})")).IsError);
            Assert.True((await Call("execute", "async () => tools.set_attribute({})")).IsError);
            Assert.Empty(_gateway.Calls);
            Assert.Empty(_cards.Requests);
        }

        [Fact]
        public async Task One_script_can_use_Pilot_and_the_conversation_sets()
        {
            var result = await Call("execute", @"async () => {
                const found = await tools.search_objects({type:'Project'});
                const page = await tools.set_view({set:found.set, columns:['name']});
                return page.rows;
            }");
            Assert.False(result.IsError, result.Text);
            Assert.Contains("Проект", result.Text);
            Assert.DoesNotContain("2026-01-01", result.Text);
            Assert.Single(_gateway.Calls);
        }

        [Fact]
        public async Task Named_rows_use_full_typed_values_and_page_through_the_conversation_set()
        {
            var text = new string('я', 500);
            _gateway.Tables["objects"] = () => FakeGateway.Table(new[] { "Code", "n", "b", "empty", "created" },
                Enumerable.Range(0, 28).Select(i => new object[] { text, i, false, null, "2026-01-01T01:00:00+03:00" }).ToArray());
            var result = await Call("execute", @"async () => {
                const p = await tools.get_objects({ids:['22222222-2222-2222-2222-222222222222']});
                const r = p.items[0];
                const q = await tools.set_view({set:p.set, offset:p.nextOffset, columns:['n','Code']});
                const end = await tools.set_view({set:p.set, offset:p.total});
                return [p.status, p.count, p.total, p.nextOffset, r.Code.length, r.n, r.b,
                        r.empty === null, r.created === '2026-01-01T01:00:00+03:00',
                        q.count, q.items[0].n, q.items[2].Code.length, Object.keys(q.items[0]), q.nextOffset,
                        end.count, end.nextOffset];
            }");
            Assert.False(result.IsError, result.Text);
            Assert.Equal("[\"ok\",25,28,25,500,0,false,true,true,3,25,500,[\"n\",\"Code\"],null,0,null]", result.Text);
        }

        [Fact]
        public async Task Large_cells_allow_narrowing_and_never_silently_lose_a_row()
        {
            _gateway.Tables["search"] = () => FakeGateway.Table(new[] { "n", "long" },
                new object[] { 1L, new string('a', 130000) }, new object[] { 2L, new string('b', 130000) },
                new object[] { 3L, new string('c', 260000) });
            var result = await Call("execute", @"async () => {
                const a = await tools.search_objects({type:'Project'});
                const b = await tools.set_view({set:a.set,offset:a.nextOffset});
                const c = await tools.set_view({set:a.set,offset:b.nextOffset,columns:['n']});
                return [a.count,a.items[0].n,b.count,b.items[0].n,c.items[0].n,c.nextOffset];
            }");
            Assert.False(result.IsError, result.Text);
            Assert.Equal("[1,1,1,2,3,null]", result.Text);
            var failed = await Call("execute", "async () => tools.set_view({set:'s1',offset:2})");
            Assert.True(failed.IsError);
            Assert.Contains("columns", failed.Text);
        }

        [Fact]
        public async Task Schema_help_and_path_are_structured_and_the_direct_contract_is_preserved()
        {
            var result = await Call("execute", @"async () => {
                const id = '22222222-2222-2222-2222-222222222222';
                const s = await tools.get_type_schema({id});
                const path = await tools.get_path({id});
                const h = await tools.report_help({});
                return [s.name, s.attributes, path.count, path.items, h.text.length > 0];
            }");
            Assert.False(result.IsError, result.Text);
            Assert.Equal("[\"Project\",[],0,[],true]", result.Text);
            Assert.Contains("get_type_schema", _session.PromptNotes());
            var invalid = await Call("execute", "async () => tools.get_type_schema({id:'Project'})");
            Assert.True(invalid.IsError);
            Assert.Contains("get_type({name})", invalid.Text);
            Assert.Single(_gateway.Calls);
            var direct = await _pilot.CallAsync("report_help", new JObject(), CancellationToken.None);
            Assert.Contains("КАК РАБОТАТЬ", direct.Text);
            Assert.False(direct.Text.StartsWith("{", StringComparison.Ordinal));
            _gateway.ThrowNotFound = true;
            Assert.True((await Call("execute", "async () => tools.get_type_schema({id:'22222222-2222-2222-2222-222222222222'})")).IsError);
        }

        [Fact]
        public async Task Transform_returns_named_rows_and_invalid_columns_remain_errors()
        {
            var result = await Call("execute", @"async () => {
                const s = await tools.search_objects({type:'Project'});
                const t = await tools.set_transform({set:s.set, steps:[{select:['type']}]});
                return [t.items[0].type, t.count, t.nextOffset];
            }");
            Assert.False(result.IsError, result.Text);
            Assert.Equal("[\"Project\",1,null]", result.Text);
            Assert.True((await Call("execute", "async () => tools.set_view({set:'s1',columns:['missing']})")).IsError);
        }

        [Fact]
        public void Auto_storage_only_compresses_complete_groups_and_supports_scans()
        {
            var sets = new DataSetStore();
            new PilotCodeModeModule("auto").ContributeTools(new ToolModuleContext
                { Providers = new List<IMcpToolProvider>(), DataSets = sets });
            var columns = new[] { "id", "other" };
            var rows = Enumerable.Range(0, 1024).Select(i => new object[] { i, "unused" }).ToList();
            Assert.Null(sets.PageFactory(columns, rows.Take(1023).ToList()));
            var scan = Assert.IsAssignableFrom<IDataSetScan>(sets.PageFactory(columns, rows));
            Assert.Equal(1023, Assert.Single(scan.Scan(new[] { "id" }).Last()));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Set_pages_and_aggregates_match_with_both_backends(bool parquet)
        {
            var sets = new DataSetStore();
            var providers = new List<IMcpToolProvider> { _pilot, DataSetTools.Create(sets, null, _mode, _cards, null) };
            new PilotCodeModeModule(parquet).ContributeTools(new ToolModuleContext { Providers = providers, DataSets = sets });
            Assert.Equal(parquet, sets.PageFactory != null);
            using var tools = new CompositeToolProvider(providers, dataSets: sets).UseCodeMode();
            _gateway.Tables["search"] = () => FakeGateway.Table(new[] { "Code", "children", "flag", "missing" },
                Enumerable.Range(0, 2050).Select(i => new object[] { new string('я', 300), (long)i, false, null }).ToArray());
            var result = await tools.CallAsync("execute", new JObject { ["code"] = @"async () => {
                const p = await tools.search_objects({type:'Project'});
                const q = await tools.set_view({set:p.set,offset:1023,limit:2,columns:['children','Code']});
                const t = await tools.set_transform({set:p.set,steps:[{group:{by:['flag'],aggs:[{op:'sum',column:'children',as:'total'}]}}]});
                return [p.total,p.items[0].missing===null,q.items[1].Code.length,q.items[1].children,q.nextOffset,
                        t.items[0].flag,t.items[0].total];
            }" }, CancellationToken.None);
            Assert.False(result.IsError, result.Text);
            var row = JArray.Parse(result.Text);
            Assert.Equal(2050, (int)row[0]);
            Assert.True((bool)row[1]);
            Assert.Equal(300, (int)row[2]);
            Assert.Equal(1024, (int)row[3]);
            Assert.Equal(1025, (int)row[4]);
            Assert.False((bool)row[5]);
            Assert.Equal(2049L * 2050 / 2, (long)row[6]);
        }

        [Fact]
        public async Task Body_without_arrow_can_aggregate_named_columns()
        {
            _gateway.Tables["objects"] = () => FakeGateway.Table(new[] { "children" },
                new object[] { 5L }, new object[] { 9L });
            var result = await Call("execute",
                "const p = await tools.get_objects({ids:['22222222-2222-2222-2222-222222222222']}); return p.items.reduce((n,r)=>n+r.children,0);");
            Assert.False(result.IsError, result.Text);
            Assert.Equal("14", result.Text);
            Assert.Single(_gateway.Calls);
        }

        [Theory]
        [InlineData(ConfirmationDecision.Approved, false, false)]
        [InlineData(ConfirmationDecision.Rejected, true, false)]
        [InlineData(ConfirmationDecision.Approved, false, true)]
        [InlineData(ConfirmationDecision.Rejected, true, true)]
        public async Task Writes_still_go_through_the_confirmation_card(ConfirmationDecision decision, bool refused, bool external)
        {
            _mode.Set(WriteMode.ReadWrite);
            _cards.Decision = decision;
            IMcpToolProvider provider = external ? new PilotExternalTools(_pilot) : _session;
            Assert.False(provider.ListTools().Single(t => t.Name == "execute").ReadOnly);
            var result = await provider.CallAsync("execute", new JObject
            {
                ["code"] = "await sleep(5); return tools.set_attribute({id:'22222222-2222-2222-2222-222222222222',attribute:'Code',value:'B'});"
            }, CancellationToken.None);
            Assert.Single(_cards.Requests);
            Assert.Equal(refused, result.IsError);
            Assert.Equal(refused, result.IsDeclined);
            Assert.Equal(!refused, _gateway.Calls.Contains("apply:set"));
        }
    }
}
