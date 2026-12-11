using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    public sealed class PilotClientToolsTests
    {
        private static readonly string[] ClientTools = { "get_client_context", "pick_objects", "pick_org_units", "show_in_client", "open_dialog", "notify_user" };

        private static (PilotTools tools, FakeGateway gateway) Create(WriteMode mode = WriteMode.ReadWrite, Func<string, bool> groupEnabled = null)
        {
            var gateway = new FakeGateway();
            return (new PilotTools(gateway, new FakeConfirmations(), new WriteModeSwitch(mode), groupEnabled: groupEnabled), gateway);
        }

        private static async Task<McpToolResult> Run(PilotTools tools, string name, JObject args, DataSetStore store = null)
        {
            using (DataSetScope.Enter(store ?? new DataSetStore()))
                return await tools.CallAsync(name, args, CancellationToken.None);
        }

        private static async Task<JObject> Call(PilotTools tools, string name, JObject args, DataSetStore store = null)
        {
            var result = await Run(tools, name, args, store);
            Assert.False(result.IsError, result.Text);
            return JObject.Parse(result.Text);
        }

        private static async Task<string> Fail(PilotTools tools, string name, JObject args)
        {
            var result = await Run(tools, name, args);
            Assert.True(result.IsError, result.Text);
            return result.Text;
        }

        private static JObject Args(params (string, object)[] pairs)
        {
            var args = new JObject();
            foreach (var (key, value) in pairs)
                args[key] = value == null ? JValue.CreateNull() : JToken.FromObject(value);
            return args;
        }

        private static SelectedObject Item(string name) => new SelectedObject { Id = Guid.NewGuid(), Name = name, Type = "Document" };

        // ---- группа ----

        [Fact]
        public async Task Client_tools_are_in_their_own_group_and_work_in_read_only_mode()
        {
            var (readOnly, _) = Create(WriteMode.ReadOnly);

            foreach (var name in ClientTools)
            {
                Assert.Equal(PilotToolGroups.Client, readOnly.GroupOf(name));
                Assert.Contains(readOnly.ListTools(), t => t.Name == name && t.ReadOnly);
            }

            var (off, _) = Create(groupEnabled: id => id != PilotToolGroups.Client);
            Assert.DoesNotContain(off.ListTools(), t => ClientTools.Contains(t.Name));
            Assert.Contains("выключена", await Fail(off, "get_client_context", Args()));
        }

        // ---- что выбрано ----

        [Fact]
        public async Task Context_reports_selection_open_document_and_tabs_without_the_id_list()
        {
            var (tools, gateway) = Create();
            var doc = Guid.NewGuid();
            var selected = new[] { Item("Договор"), Item("Акт") };
            gateway.Selection = new SelectionInfo
            {
                ActiveTab = "Документы",
                Tabs = new[] { "Документы", "Чат с ИИ" },
                Selected = selected,
                SelectedTotal = 2,
                AllSelectedIds = selected.Select(s => s.Id).ToArray(),
                IsContext = false,
                Source = "панель инструментов",
                CapturedAt = "10:15:00",
                Document = new OpenDocumentInfo { Id = doc, Name = "Чертёж", Type = "Document", Loaded = true, CapturedAt = "10:14:00" },
                Client = new ClientBrief { Kind = "IceEnterprise", Theme = "Jedi", Database = "pilot-ice_ru", Server = "localhost" },
            };

            var json = await Call(tools, "get_client_context", Args());

            Assert.Equal("Документы", (string)json["activeTab"]);
            Assert.Equal(2, ((JArray)json["selected"]).Count);
            Assert.Equal(2, (int)json["selectedTotal"]);
            Assert.False((bool)json["isContext"]);
            Assert.Equal(doc.ToString(), (string)json["document"]["id"]);
            Assert.True((bool)json["document"]["loaded"]);
            Assert.Equal("pilot-ice_ru", (string)json["client"]["database"]);
            Assert.Equal(2, ((JArray)json["tabs"]).Count);
            Assert.Null(json["allSelectedIds"]);
            Assert.Null(json["selectedTasks"]);
        }

        [Fact]
        public async Task Context_can_put_the_selection_into_a_result_set()
        {
            var (tools, gateway) = Create();
            var selected = new[] { Item("А"), Item("Б"), Item("В") };
            gateway.Selection = new SelectionInfo { Selected = selected, SelectedTotal = 3, AllSelectedIds = selected.Select(s => s.Id).ToArray() };
            gateway.Tables["objects"] = () => FakeGateway.Table(new[] { "id", "name" }, selected.Select(s => new object[] { s.Id.ToString(), s.Name }).ToArray());
            var store = new DataSetStore();

            var json = await Call(tools, "get_client_context", Args(("asSet", true)), store);

            Assert.Equal(selected.Select(s => s.Id).ToArray(), gateway.LastIds);
            var set = (string)json["selectedSet"]["set"];
            Assert.Equal(3, store.Get(set).Rows.Count);
        }

        [Fact]
        public async Task Context_as_set_with_nothing_selected_creates_no_set()
        {
            var (tools, gateway) = Create();
            var store = new DataSetStore();

            var json = await Call(tools, "get_client_context", Args(("asSet", true)), store);

            Assert.Null(json["selectedSet"]);
            Assert.Contains("ничего не выбрано", (string)json["note"]);
            Assert.DoesNotContain("get_objects:0", gateway.Calls);
        }

        [Fact]
        public async Task Context_as_set_refuses_a_selection_larger_than_one_call_can_read()
        {
            var (tools, gateway) = Create();
            gateway.Selection = new SelectionInfo { Selected = new SelectedObject[0], SelectedTotal = 600, AllSelectedIds = Enumerable.Range(0, 600).Select(_ => Guid.NewGuid()).ToArray() };

            Assert.Contains("не больше 500", await Fail(tools, "get_client_context", Args(("asSet", true))));
        }

        // ---- окна выбора ----

        [Fact]
        public async Task Pick_objects_passes_the_options_and_publishes_the_choice_as_a_set()
        {
            var (tools, gateway) = Create();
            var folder = Guid.NewGuid();
            var picked = new[] { Guid.NewGuid(), Guid.NewGuid() };
            gateway.PickedObjects = picked;
            var store = new DataSetStore();

            var json = await Call(tools, "pick_objects", Args(("caption", "Выберите чертежи"), ("okButton", "Взять"), ("info", "Отметьте листы"), ("multi", false), ("types", new[] { "Document", "Folder" }), ("startIn", folder.ToString())), store);

            Assert.Equal("Выберите чертежи", gateway.LastPickObjects.Caption);
            Assert.Equal("Взять", gateway.LastPickObjects.OkButton);
            Assert.Equal("Отметьте листы", gateway.LastPickObjects.Info);
            Assert.False(gateway.LastPickObjects.Multi);
            Assert.Equal(new[] { "Document", "Folder" }, gateway.LastPickObjects.Types);
            Assert.Equal(folder, gateway.LastPickObjects.StartIn);
            Assert.Equal(picked, gateway.LastIds);
            Assert.NotNull(store.Get((string)json["set"]));
        }

        [Fact]
        public async Task Pick_objects_defaults_to_multiple_choice_and_reports_a_closed_window()
        {
            var (tools, gateway) = Create();

            var json = await Call(tools, "pick_objects", Args());

            Assert.True(gateway.LastPickObjects.Multi);
            Assert.Null(gateway.LastPickObjects.StartIn);
            Assert.True((bool)json["cancelled"]);
            Assert.DoesNotContain(gateway.Calls, c => c.StartsWith("get_objects"));
        }

        [Fact]
        public async Task Pick_objects_rejects_a_bad_start_folder()
        {
            var (tools, gateway) = Create();

            Assert.Contains("startIn", await Fail(tools, "pick_objects", Args(("startIn", "не гуид"))));
            Assert.DoesNotContain("pick_objects", gateway.Calls);
        }

        [Fact]
        public async Task Pick_org_units_validates_the_kind_and_publishes_the_choice()
        {
            var (tools, gateway) = Create();

            Assert.Contains("position, unit или any", await Fail(tools, "pick_org_units", Args(("kind", "отдел"))));

            gateway.PickedOrgUnits = FakeGateway.Table(new[] { "id", "title", "kind" }, new object[] { 7L, "Главный инженер", "position" });
            var json = await Call(tools, "pick_org_units", Args(("kind", "Position"), ("multi", false), ("caption", "Кто согласует")));

            Assert.Equal("position", gateway.LastPickOrgUnits.Kind);
            Assert.False(gateway.LastPickOrgUnits.Multi);
            Assert.Equal("Кто согласует", gateway.LastPickOrgUnits.Caption);
            Assert.Contains("Главный инженер", json.ToString());

            gateway.PickedOrgUnits = new PilotTable { Columns = new[] { "id" } };
            Assert.True((bool)(await Call(tools, "pick_org_units", Args()))["cancelled"]);
        }

        // ---- переходы ----

        [Fact]
        public async Task Show_in_client_needs_exactly_one_target()
        {
            var (tools, gateway) = Create();

            Assert.Contains("ровно одно", await Fail(tools, "show_in_client", Args()));
            Assert.Contains("ровно одно", await Fail(tools, "show_in_client", Args(("id", Guid.NewGuid().ToString()), ("tab", "docs"))));
            Assert.DoesNotContain("show_in_client", gateway.Calls);
        }

        [Fact]
        public async Task Show_in_client_opens_an_object_in_a_chosen_version_and_tab()
        {
            var (tools, gateway) = Create();
            var id = Guid.NewGuid();

            var json = await Call(tools, "show_in_client", Args(("id", id.ToString()), ("version", "2026-12-01T10:30:00"), ("newTab", true)));

            Assert.True((bool)json["shown"]);
            Assert.Equal(id, gateway.LastShow.ObjectId);
            Assert.Equal(new DateTime(2026, 12, 1, 10, 30, 0), gateway.LastShow.Version);
            Assert.True(gateway.LastShow.NewTab);
            Assert.Contains("не дата", await Fail(tools, "show_in_client", Args(("id", id.ToString()), ("version", "вчера"))));
        }

        [Fact]
        public async Task Show_in_client_checks_standard_tabs_and_activates_open_ones()
        {
            var (tools, gateway) = Create();

            Assert.Contains("docs, reports", await Fail(tools, "show_in_client", Args(("tab", "почта"))));

            await Call(tools, "show_in_client", Args(("tab", "Reports")));
            Assert.Equal("reports", gateway.LastShow.Tab);

            await Call(tools, "show_in_client", Args(("activateTab", "Чат с ИИ")));
            Assert.Equal("Чат с ИИ", gateway.LastShow.ActivateTab);
        }

        // ---- штатные окна ----

        [Fact]
        public async Task Open_dialog_requires_the_arguments_of_its_kind()
        {
            var (tools, gateway) = Create();
            var id = Guid.NewGuid().ToString();

            Assert.Contains("kind", await Fail(tools, "open_dialog", Args(("kind", "удалить"))));
            Assert.Contains("id", await Fail(tools, "open_dialog", Args(("kind", "edit"))));
            Assert.Contains("id", await Fail(tools, "open_dialog", Args(("kind", "task"))));
            Assert.Contains("parent", await Fail(tools, "open_dialog", Args(("kind", "create"), ("type", "Project"))));
            Assert.Contains("type", await Fail(tools, "open_dialog", Args(("kind", "create"), ("parent", id))));
            Assert.Contains("Укажи объекты", await Fail(tools, "open_dialog", Args(("kind", "sharing"))));
            Assert.DoesNotContain(gateway.Calls, c => c.StartsWith("open_dialog"));
        }

        [Fact]
        public async Task Open_dialog_passes_each_kind_to_the_client()
        {
            var (tools, gateway) = Create();
            var id = Guid.NewGuid();
            var parent = Guid.NewGuid();

            await Call(tools, "open_dialog", Args(("kind", "edit"), ("id", id.ToString()), ("preview", true)));
            Assert.Equal(new[] { id }, gateway.LastDialog.Ids);
            Assert.True(gateway.LastDialog.Preview);

            await Call(tools, "open_dialog", Args(("kind", "task"), ("id", id.ToString()), ("readOnly", true)));
            Assert.True(gateway.LastDialog.ReadOnly);

            await Call(tools, "open_dialog", Args(("kind", "create"), ("parent", parent.ToString()), ("type", "Project")));
            Assert.Equal(parent, gateway.LastDialog.ParentId);
            Assert.Equal("Project", gateway.LastDialog.TypeName);

            var many = new[] { Guid.NewGuid(), Guid.NewGuid() };
            var json = await Call(tools, "open_dialog", Args(("kind", "SHARING"), ("ids", many.Select(m => m.ToString()).ToArray())));
            Assert.True((bool)json["opened"]);
            Assert.Equal(many, gateway.LastDialog.Ids);
        }

        [Fact]
        public async Task Open_dialog_sharing_takes_objects_from_a_result_set_up_to_the_limit()
        {
            var (tools, gateway) = Create();
            var store = new DataSetStore();
            var set = store.Add(new[] { "id" }, Enumerable.Range(0, 3).Select(_ => new object[] { Guid.NewGuid().ToString() }), "Тест", out _);

            await Call(tools, "open_dialog", Args(("kind", "sharing"), ("set", set.Id)), store);
            Assert.Equal(3, gateway.LastDialog.Ids.Length);

            var big = store.Add(new[] { "id" }, Enumerable.Range(0, 250).Select(_ => new object[] { Guid.NewGuid().ToString() }), "Много", out _);
            var failure = await Run(tools, "open_dialog", Args(("kind", "sharing"), ("set", big.Id)), store);
            Assert.True(failure.IsError);
            Assert.Contains("не больше 200", failure.Text);
        }

        // ---- уведомления ----

        [Fact]
        public async Task Notify_checks_its_arguments_and_shows_the_balloon()
        {
            var (tools, gateway) = Create();

            Assert.Contains("message", await Fail(tools, "notify_user", Args()));
            Assert.Contains("сократи", await Fail(tools, "notify_user", Args(("message", new string('я', 301)))));
            Assert.Contains("info, warning или error", await Fail(tools, "notify_user", Args(("message", "готово"), ("icon", "fatal"))));

            var json = await Call(tools, "notify_user", Args(("message", " Загрузка завершена "), ("title", "Чат"), ("icon", "Warning")));

            Assert.True((bool)json["notified"]);
            Assert.Equal(new[] { "Чат", "Загрузка завершена", "warning" }, gateway.LastNotify);
        }
    }
}
