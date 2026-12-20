using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using PilotIntelligentChat.Core.Pilot;
using PilotIntelligentChat.Core.Reports;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    public sealed class PilotReportToolsTests
    {
        private readonly DataSetStore _store = new DataSetStore();
        private readonly Guid _report = Guid.NewGuid();

        private static string Chat() => ReportSamples.Find("Отчет о чатах по проекту", out _, out _);

        private (PilotTools tools, FakeGateway gateway, FakeConfirmations confirm) Create(WriteMode mode = WriteMode.ReadWrite, Func<string, bool> groupEnabled = null)
        {
            var gateway = new FakeGateway();
            var confirm = new FakeConfirmations();
            return (new PilotTools(gateway, confirm, new WriteModeSwitch(mode), groupEnabled: groupEnabled), gateway, confirm);
        }

        private async Task<McpToolResult> Run(PilotTools tools, string name, JObject args)
        {
            using (DataSetScope.Enter(_store))
                return await tools.CallAsync(name, args, CancellationToken.None);
        }

        private async Task<JObject> Call(PilotTools tools, string name, JObject args)
        {
            var result = await Run(tools, name, args);
            Assert.False(result.IsError, result.Text);
            return JObject.Parse(result.Text);
        }

        private async Task<string> Fail(PilotTools tools, string name, JObject args)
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

        private async Task<string> OpenSample(PilotTools tools, string sample = "Отчет о чатах по проекту") =>
            (string)(await Call(tools, "open_report", Args(("sample", sample))))["draft"];

        // ---- группа ----

        [Fact]
        public async Task Report_tools_belong_to_the_reports_group_and_follow_its_switch()
        {
            var (tools, _, _) = Create(groupEnabled: id => id != PilotToolGroups.Reports);

            foreach (var name in new[] { "find_reports", "open_report", "get_report", "patch_report", "validate_report", "save_report", "report_help" })
                Assert.Equal(PilotToolGroups.Reports, tools.GroupOf(name));
            Assert.DoesNotContain(tools.ListTools(), t => t.Name == "open_report");
            Assert.Contains("выключена", await Fail(tools, "report_help", Args()));
        }

        [Fact]
        public void Only_saving_is_hidden_in_read_only_mode_because_the_rest_works_in_memory()
        {
            var (tools, _, _) = Create(WriteMode.ReadOnly);

            var names = tools.ListTools().Select(t => t.Name).ToList();

            foreach (var name in new[] { "find_reports", "open_report", "get_report", "patch_report", "validate_report", "report_help" })
                Assert.Contains(name, names);
            Assert.DoesNotContain("save_report", names);
        }

        // ---- найти ----

        [Fact]
        public async Task Samples_are_listed_with_their_parameters_and_bands()
        {
            var (tools, _, _) = Create();

            var json = await Call(tools, "find_reports", Args(("samples", true)));

            var set = _store.Get((string)json["set"]);
            Assert.Equal(15, set.Rows.Count(r => Cells.Text(r[1]) == "repx"));
            Assert.Equal(3, set.Rows.Count(r => Cells.Text(r[1]) == "frx"));
            Assert.Contains(set.Rows, r => Cells.Text(r[0]) == "Отчет о чатах по проекту" && Cells.Text(r[1]) == "repx" && Cells.Text(r[2]).Contains("Project:RObject"));
        }

        [Fact]
        public async Task Samples_can_be_filtered_by_name()
        {
            var (tools, _, _) = Create();

            var json = await Call(tools, "find_reports", Args(("samples", true), ("name", "[BIM]")));

            Assert.Equal(5, _store.Get((string)json["set"]).Rows.Count);
        }

        [Fact]
        public async Task Reports_of_the_database_are_walked_from_the_report_root_and_filtered_by_name()
        {
            var (tools, gateway, _) = Create();
            gateway.Tables["walk"] = () => FakeGateway.Table(new[] { "id", "name", "path", "created", "creator", "modified", "files", "size" },
                new object[] { _report.ToString(), "Отчёт по проектам", "Отчёты", "2026-01-01", "Демо", null, 1, 100 },
                new object[] { Guid.NewGuid().ToString(), "Другое", "Отчёты", "2026-01-01", "Демо", null, 1, 100 });

            var json = await Call(tools, "find_reports", Args(("name", "проект")));

            Assert.Equal(PilotTools.ReportRootId, gateway.LastWalkRoot);
            Assert.Equal(PilotTools.ReportTypeName, gateway.LastWalkType);
            Assert.Contains(PilotTools.ReportSourceTypesAttribute, gateway.LastProjection.Attributes);
            Assert.Single(_store.Get((string)json["set"]).Rows);
        }

        [Fact]
        public async Task A_database_without_the_report_type_points_to_the_samples()
        {
            var (tools, gateway, _) = Create();
            gateway.Tables["walk"] = () => throw new PilotToolException("Тип не найден: Report_6088");

            var text = await Fail(tools, "find_reports", Args());

            Assert.Contains("samples=true", text);
        }

        // ---- открыть ----

        [Fact]
        public async Task Opening_a_sample_gives_a_draft_with_the_outline_and_validation()
        {
            var (tools, _, _) = Create();

            var json = await Call(tools, "open_report", Args(("sample", "чатах")));

            Assert.Equal("r1", (string)json["draft"]);
            Assert.Equal("Отчет о чатах по проекту", (string)json["name"]);
            Assert.Equal("образец", (string)json["source"]);
            Assert.Equal("PilotReport", (string)json["outline"]["name"]);
            Assert.Equal(0, (int)json["validation"]["errors"]);
            Assert.Contains("report_help", (string)json["next"]);
        }

        [Fact]
        public async Task Drafts_are_numbered_and_kept_per_conversation()
        {
            var (tools, _, _) = Create();

            await OpenSample(tools);
            var second = await OpenSample(tools, "Отчет по замороженным элементам");

            Assert.Equal("r2", second);
            using (DataSetScope.Enter(new DataSetStore()))
            {
                var other = await tools.CallAsync("get_report", Args(("draft", "r1")), CancellationToken.None);
                Assert.True(other.IsError, other.Text);
                Assert.Contains("Рабочей копии", other.Text);
            }
        }

        [Fact]
        public async Task Opening_needs_exactly_one_source_and_a_clear_sample_name()
        {
            var (tools, _, _) = Create();

            Assert.Contains("одно из двух", await Fail(tools, "open_report", Args()));
            Assert.Contains("одно из двух", await Fail(tools, "open_report", Args(("sample", "чатах"), ("id", _report.ToString()))));
            Assert.Contains("Образца «нет такого»", await Fail(tools, "open_report", Args(("sample", "нет такого"))));
            var ambiguous = await Fail(tools, "open_report", Args(("sample", "[BIM]")));
            Assert.Contains("несколько образцов", ambiguous);
            Assert.Contains("Матрица пересечений", ambiguous);
        }

        [Fact]
        public async Task Opening_by_id_reads_the_repx_file_of_the_object()
        {
            var (tools, gateway, _) = Create();
            var file = gateway.AddFile(_report, "Мой отчёт", "report.repx", Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(Chat())).ToArray());
            gateway.AddFile(_report, "Мой отчёт", "картинка.png", new byte[] { 1 });

            var json = await Call(tools, "open_report", Args(("id", _report.ToString())));

            Assert.Equal("Мой отчёт", (string)json["name"]);
            Assert.Equal("report.repx", (string)json["file"]);
            Assert.Equal(_report.ToString(), (string)json["objectId"]);
            Assert.Equal("PilotReport", (string)json["outline"]["name"]);
            Assert.Equal(Chat().Length, (int)json["chars"]);
            Assert.NotEqual(Guid.Empty, file.FileId);
            Assert.Null(json["sourceTypes"]);
        }

        [Fact]
        public async Task Opening_by_id_shows_the_types_the_report_is_offered_for()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_report, "Мой отчёт", "report.repx", Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(Chat())).ToArray());
            gateway.ObjectAttributes[PilotTools.ReportSourceTypesAttribute] = "ecm_doc; document";

            var json = await Call(tools, "open_report", Args(("id", _report.ToString())));

            Assert.Equal("ecm_doc; document", (string)json["sourceTypes"]);
        }

        [Fact]
        public async Task Opening_an_object_without_a_repx_file_lists_what_it_has()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_report, "Документ", "план.pdf", new byte[] { 1 });

            var text = await Fail(tools, "open_report", Args(("id", _report.ToString())));

            Assert.Contains("нет файла отчёта", text);
            Assert.Contains("план.pdf", text);
        }

        [Fact]
        public async Task A_report_that_is_too_large_is_refused()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_report, "Огромный", "big.repx", new byte[4 * 1024 * 1024]);

            Assert.Contains("больше 3 МБ", await Fail(tools, "open_report", Args(("id", _report.ToString()))));
        }

        // ---- читать ----

        [Fact]
        public async Task Get_report_returns_the_outline_by_default()
        {
            var (tools, _, _) = Create();
            var draft = await OpenSample(tools);

            var json = await Call(tools, "get_report", Args(("draft", draft)));

            Assert.Equal("outline", (string)json["part"]);
            Assert.NotNull(json["outline"]["bands"]);
        }

        [Fact]
        public async Task Get_report_script_is_numbered_and_paged()
        {
            var (tools, _, _) = Create();
            var draft = await OpenSample(tools);

            var first = await Call(tools, "get_report", Args(("draft", draft), ("part", "script"), ("lines", 10)));
            var next = await Call(tools, "get_report", Args(("draft", draft), ("part", "script"), ("from", 11), ("lines", 5)));

            Assert.StartsWith("   1| using Ascon.Pilot.ProjectionsRepository;", (string)first["script"]);
            Assert.Equal(10, ((string)first["script"]).Split('\n').Length);
            Assert.Contains("from=11", (string)first["next"]);
            Assert.Equal(11, (int)first["nextFrom"]);
            Assert.Equal(10, first["lines"].Count());
            Assert.Equal("using Ascon.Pilot.ProjectionsRepository;", (string)first["lines"][0]);
            Assert.StartsWith("  11| ", (string)next["script"]);
            Assert.True((int)first["totalLines"] > 50);
        }

        [Fact]
        public async Task Get_report_xml_hides_the_script_and_is_chunked()
        {
            var (tools, _, _) = Create();
            var draft = await OpenSample(tools);

            var first = await Call(tools, "get_report", Args(("draft", draft), ("part", "xml"), ("limit", 1500)));
            var second = await Call(tools, "get_report", Args(("draft", draft), ("part", "xml"), ("offset", 1500), ("limit", 1500)));

            Assert.Contains("…скрипт: part=script…", (string)first["xml"]);
            Assert.DoesNotContain("using Ascon", (string)first["xml"]);
            Assert.Equal(1500, ((string)first["xml"]).Length);
            Assert.Contains("offset=1500", (string)first["next"]);
            Assert.Equal(1500, (int)first["nextOffset"]);
            Assert.NotEqual((string)first["xml"], (string)second["xml"]);
        }

        [Fact]
        public async Task Get_report_element_returns_the_xml_of_one_named_element()
        {
            var (tools, _, _) = Create();
            var draft = await OpenSample(tools);

            var json = await Call(tools, "get_report", Args(("draft", draft), ("part", "element:label2")));

            Assert.StartsWith("<Item1 Ref=", (string)json["xml"]);
            Assert.Contains("Name=\"label2\"", (string)json["xml"]);
            Assert.Contains("Элемента с Name=\"нет\"", await Fail(tools, "get_report", Args(("draft", draft), ("part", "element:нет"))));
            Assert.Contains("Корень", await Fail(tools, "get_report", Args(("draft", draft), ("part", "element:PilotReport"))));
            Assert.Contains("Неизвестная часть", await Fail(tools, "get_report", Args(("draft", draft), ("part", "что-то"))));
        }

        [Fact]
        public async Task An_unknown_draft_lists_the_existing_ones()
        {
            var (tools, _, _) = Create();
            await OpenSample(tools);

            var text = await Fail(tools, "get_report", Args(("draft", "r9")));

            Assert.Contains("r1", text);
        }

        // ---- править ----

        [Fact]
        public async Task Patch_report_applies_edits_and_returns_validation_and_the_difference()
        {
            var (tools, _, _) = Create();
            var draft = await OpenSample(tools);

            var json = await Call(tools, "patch_report", Args(("draft", draft), ("edits", new JArray(
                JObject.FromObject(new { op = "script_replace", find = "Проект не выбран", with = "Выбери проект" }),
                JObject.FromObject(new { op = "set_attributes", name = "label2", attributes = new { Text = "[Name]" } })))));

            Assert.Equal(2, ((JArray)json["applied"]).Count);
            Assert.Equal(0, (int)json["validation"]["errors"]);
            Assert.Contains("скрипт: +1 −1", (string)json["changesSinceOpen"]);
            Assert.Contains("XML: +1 −1", (string)json["changesSinceOpen"]);
            Assert.True((bool)json["canUndo"]);
            var script = await Call(tools, "get_report", Args(("draft", draft), ("part", "script"), ("lines", 400)));
            Assert.Contains("Выбери проект", (string)script["script"]);
        }

        [Fact]
        public async Task Patch_report_keeps_a_broken_edit_visible_and_undo_brings_the_text_back()
        {
            var (tools, _, _) = Create();
            var draft = await OpenSample(tools);

            var broken = await Call(tools, "patch_report", Args(("draft", draft), ("edits", new JArray(JObject.FromObject(new { op = "script_replace", find = "var project =", with = "var project = a?.b;//" })))));
            Assert.True((int)broken["validation"]["errors"] > 0);
            var undone = await Call(tools, "patch_report", Args(("draft", draft), ("undo", true)));

            Assert.Equal(0, (int)undone["validation"]["errors"]);
            Assert.Equal("без изменений", (string)undone["changesSinceOpen"]);
            Assert.Contains("Отменять нечего", await Fail(tools, "patch_report", Args(("draft", draft), ("undo", true))));
        }

        [Fact]
        public async Task Patch_report_that_fails_changes_nothing_and_says_why()
        {
            var (tools, _, _) = Create();
            var draft = await OpenSample(tools);

            var text = await Fail(tools, "patch_report", Args(("draft", draft), ("edits", new JArray(
                JObject.FromObject(new { op = "replace", find = "Name=\"label2\"", with = "Name=\"x\"" }),
                JObject.FromObject(new { op = "replace", find = "такого нет", with = "x" })))));

            Assert.Contains("Правка 2", text);
            var after = await Call(tools, "get_report", Args(("draft", draft), ("part", "element:label2")));
            Assert.Contains("Name=\"label2\"", (string)after["xml"]);
        }

        [Fact]
        public async Task Patch_report_works_in_read_only_mode_because_it_writes_nothing_to_pilot()
        {
            var (tools, gateway, _) = Create(WriteMode.ReadOnly);
            var draft = await OpenSample(tools);

            await Call(tools, "patch_report", Args(("draft", draft), ("edits", new JArray(JObject.FromObject(new { op = "renumber" })))));

            Assert.DoesNotContain(gateway.Calls, c => c.StartsWith("plan_save"));
        }

        [Fact]
        public async Task Validate_report_says_ok_or_lists_the_errors()
        {
            var (tools, _, _) = Create();
            var draft = await OpenSample(tools);

            var ok = await Call(tools, "validate_report", Args(("draft", draft)));
            await Call(tools, "patch_report", Args(("draft", draft), ("edits", new JArray(JObject.FromObject(new { op = "replace", find = "Key=\"DataEditorExtension\"", with = "Key=\"Other\"" })))));
            var broken = await Call(tools, "validate_report", Args(("draft", draft)));

            Assert.True((bool)ok["ok"]);
            Assert.False((bool)broken["ok"]);
            Assert.Contains("DataEditorExtension", broken["validation"]["issues"][0]["message"].ToString());
        }

        // ---- справка ----

        [Fact]
        public async Task Help_has_all_topics_and_refuses_others()
        {
            var (tools, _, _) = Create();

            foreach (var topic in ReportHelp.Topics)
            {
                var result = await Run(tools, "report_help", Args(("topic", topic)));
                Assert.False(result.IsError, topic);
                Assert.True(result.Text.Length > 500, topic);
            }
            Assert.Contains("КАК РАБОТАТЬ", (await Run(tools, "report_help", Args())).Text);
            Assert.Contains("Можно: workflow, frx, frx_script, frx_api, format, script, api", await Fail(tools, "report_help", Args(("topic", "магия"))));
        }

        // ---- сохранить ----

        [Fact]
        public async Task Saving_a_new_report_sends_one_request_behind_one_card()
        {
            var (tools, gateway, confirm) = Create();
            var draft = await OpenSample(tools);

            var json = await Call(tools, "save_report", Args(("draft", draft), ("name", "Мои чаты")));

            Assert.True((bool)json["applied"]);
            Assert.Single(confirm.Requests);
            var request = gateway.LastSaveReport;
            Assert.Null(request.ObjectId);
            Assert.NotEqual(Guid.Empty, request.NewObjectId);
            Assert.Equal("Мои чаты", request.Name);
            Assert.Equal("Мои чаты.repx", request.FileName);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, request.Content.Take(3).ToArray());
            Assert.Contains(request.Summary, l => l.StartsWith("Проверка: ошибок 0"));
            Assert.Contains(request.Summary, l => l.Contains("образец «Отчет о чатах по проекту»"));
            Assert.Contains(confirm.Requests[0].Lines, l => l.StartsWith("Отчёт: Мои чаты"));
        }

        [Fact]
        public async Task A_new_report_without_types_warns_that_it_will_not_be_in_the_build_menu()
        {
            var (tools, gateway, confirm) = Create();
            var draft = await OpenSample(tools);

            await Call(tools, "save_report", Args(("draft", draft), ("name", "Без типов")));

            Assert.Null(gateway.LastSaveReport.SourceTypes);
            Assert.Contains(confirm.Requests[0].Lines, l => l.Contains("не заданы") && l.Contains("types"));
        }

        [Fact]
        public async Task Types_for_the_build_menu_go_into_the_request_and_the_card()
        {
            var (tools, gateway, confirm) = Create();
            var draft = await OpenSample(tools);

            await Call(tools, "save_report", Args(("draft", draft), ("name", "С типами"), ("types", new[] { "ecm_doc", "document" })));

            Assert.Equal(new[] { "ecm_doc", "document" }, gateway.LastSaveReport.SourceTypes);
            Assert.Contains(confirm.Requests[0].Lines, l => l == "Типы для меню «Построить отчёт»: ecm_doc; document");
            Assert.DoesNotContain(confirm.Requests[0].Lines, l => l.Contains("не заданы"));
        }

        [Fact]
        public async Task An_empty_types_list_is_refused_instead_of_silently_clearing_the_field()
        {
            var (tools, gateway, _) = Create();
            var draft = await OpenSample(tools);

            Assert.Contains("types пуст", await Fail(tools, "save_report", Args(("draft", draft), ("name", "X"), ("types", new string[0]))));
            Assert.Null(gateway.LastSaveReport);
        }

        [Fact]
        public async Task Saving_over_an_existing_report_carries_the_object_and_the_file_it_was_opened_from()
        {
            var (tools, gateway, _) = Create();
            var file = gateway.AddFile(_report, "Мой отчёт", "report.repx", Encoding.UTF8.GetBytes(Chat()));
            var draft = (string)(await Call(tools, "open_report", Args(("id", _report.ToString()))))["draft"];
            await Call(tools, "patch_report", Args(("draft", draft), ("edits", new JArray(JObject.FromObject(new { op = "set_attributes", name = "label2", attributes = new { Text = "[Name]" } })))));

            await Call(tools, "save_report", Args(("draft", draft), ("id", _report.ToString())));

            var request = gateway.LastSaveReport;
            Assert.Equal(_report, request.ObjectId);
            Assert.Equal(file.FileId, request.ExpectedFileId);
            Assert.Equal("report.repx", request.FileName);
            Assert.Contains(request.Summary, l => l.StartsWith("Изменения с момента открытия: XML: +1 −1"));
        }

        [Fact]
        public async Task A_report_with_errors_is_not_saved_without_force()
        {
            var (tools, gateway, confirm) = Create();
            var draft = await OpenSample(tools);
            await Call(tools, "patch_report", Args(("draft", draft), ("edits", new JArray(JObject.FromObject(new { op = "replace", find = "Key=\"DataEditorExtension\"", with = "Key=\"Other\"" })))));

            var text = await Fail(tools, "save_report", Args(("draft", draft), ("name", "Сломанный")));

            Assert.Contains("DataEditorExtension", text);
            Assert.Contains("force=true", text);
            Assert.Empty(confirm.Requests);
            Assert.Null(gateway.LastSaveReport);

            await Call(tools, "save_report", Args(("draft", draft), ("name", "Сломанный"), ("force", true)));
            Assert.Contains(gateway.LastSaveReport.Summary, l => l.Contains("ошибка:"));
        }

        [Fact]
        public async Task Saving_needs_a_name_or_an_id_and_dry_run_asks_nobody()
        {
            var (tools, _, confirm) = Create();
            var draft = await OpenSample(tools);

            Assert.Contains("нужно name", await Fail(tools, "save_report", Args(("draft", draft))));
            var dry = await Call(tools, "save_report", Args(("draft", draft), ("name", "Тест"), ("dryRun", true)));

            Assert.True((bool)dry["dryRun"]);
            Assert.Empty(confirm.Requests);
        }

        [Fact]
        public async Task A_declined_card_saves_nothing_and_the_draft_stays_unsaved()
        {
            var (tools, gateway, confirm) = Create();
            var draft = await OpenSample(tools);
            confirm.Decision = ConfirmationDecision.Rejected;

            var result = await Run(tools, "save_report", Args(("draft", draft), ("name", "Тест")));

            Assert.True(result.IsError);
            Assert.True(result.IsDeclined);
            Assert.DoesNotContain(gateway.Calls, c => c.StartsWith("apply"));
        }

        [Fact]
        public async Task After_saving_the_differences_are_counted_from_the_saved_text()
        {
            var (tools, _, _) = Create();
            var draft = await OpenSample(tools);
            await Call(tools, "patch_report", Args(("draft", draft), ("edits", new JArray(JObject.FromObject(new { op = "set_attributes", name = "label2", attributes = new { Text = "[Name]" } })))));
            await Call(tools, "save_report", Args(("draft", draft), ("name", "Сохранён")));

            var json = await Call(tools, "patch_report", Args(("draft", draft), ("edits", new JArray(JObject.FromObject(new { op = "renumber" })))));

            Assert.Equal("без изменений", (string)json["changesSinceOpen"]);
        }
    }
}
