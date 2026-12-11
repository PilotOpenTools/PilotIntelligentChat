using System;
using System.Collections.Generic;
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
    /// <summary>Отчёты FastReport (.frx): разбор, правки, проверка и работа через инструменты.</summary>
    public sealed class ReportFrxTests
    {
        /// <summary>Небольшой собственный отчёт в том виде, как его пишет клиент Pilot 26.20: скрипт, источник данных, итог, четыре полосы.</summary>
        internal const string Objects = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Report ScriptLanguage=""CSharp"" StartReportEvent=""_StartReport"" ReportInfo.Description=""Список объектов"">
  <ScriptText>using System;
using System.Threading;
using Ascon.Pilot.ReportCommon;

namespace FastReport
{
  public class ReportScript
  {
    private System.Data.DataTable _table;

    private void _StartReport(object sender, EventArgs e)
    {
      _table = new System.Data.DataTable(""Objects"");
      _table.Columns.Add(""Title"", typeof(string));
      _table.Columns.Add(""Size"", typeof(long));
      var accessKey = (string)Report.GetParameterValue(ReportConstants.ACCESS_KEY_PARAM_NAME);
      var connectionId = (string)Report.GetParameterValue(ReportConstants.CONNECTION_ID_PARAM_NAME);
      ReportContainerKeeper.BuildReportData(accessKey, connectionId, BuildReportData);
      Report.RegisterData(_table, ""Objects"");
      Report.GetDataSource(""Objects"").Enabled = true;
      Data1.DataSource = Report.GetDataSource(""Objects"");
    }

    private void BuildReportData(IReportContainer container, IReportProgressListener progress, CancellationToken cancel)
    {
      _table.Rows.Add(""Документ"", 10L);
    }
  }
}
</ScriptText>
  <Dictionary>
    <Parameter Name=""source_types_names"" DataType=""System.String"" AsString=""ecm_doc; document""/>
    <TableDataSource Name=""Objects"" ReferenceName=""Objects"" DataType=""System.Int32"" Enabled=""true"">
      <Column Name=""Title"" DataType=""System.String""/>
      <Column Name=""Size"" DataType=""System.Int64""/>
    </TableDataSource>
    <Total Name=""TotalSize"" Expression=""[Objects.Size]"" Evaluator=""Data1""/>
  </Dictionary>
  <ReportPage Name=""Page1"" Watermark.Font=""Arial, 60pt"">
    <ReportTitleBand Name=""ReportTitle1"" Width=""718.2"" Height=""37.8"">
      <TextObject Name=""Text1"" Width=""718.2"" Height=""28.35"" Text=""Объекты"" Font=""Arial, 14pt, style=Bold""/>
    </ReportTitleBand>
    <PageHeaderBand Name=""PageHeader1"" Top=""41.8"" Width=""718.2"" Height=""28.35"">
      <TextObject Name=""Text2"" Width=""500"" Height=""28.35"" Text=""Название""/>
      <TextObject Name=""Text3"" Left=""500"" Width=""218.2"" Height=""28.35"" Text=""Размер""/>
    </PageHeaderBand>
    <DataBand Name=""Data1"" Top=""74.15"" Width=""718.2"" Height=""21"" DataSource=""Objects"">
      <TextObject Name=""Text4"" Width=""500"" Height=""21"" Text=""[Objects.Title]""/>
      <TextObject Name=""Text5"" Left=""500"" Width=""218.2"" Height=""21"" Text=""[Objects.Size]""/>
    </DataBand>
    <PageFooterBand Name=""PageFooter1"" Top=""99.15"" Width=""718.2"" Height=""21"">
      <TextObject Name=""Text6"" Width=""718.2"" Height=""21"" Text=""Страница [Page#] из [TotalPages#]""/>
    </PageFooterBand>
  </ReportPage>
</Report>";

        private static JArray Edits(params object[] edits) => JArray.FromObject(edits);

        // ---- форматы ----

        [Fact]
        public void The_format_is_chosen_by_file_extension_and_by_content()
        {
            Assert.Same(ReportFormats.Frx, ReportFormats.ByFileName("Отчёт.FRX"));
            Assert.Same(ReportFormats.Repx, ReportFormats.ByFileName("a.repx"));
            Assert.Null(ReportFormats.ByFileName("a.pdf"));
            Assert.Same(ReportFormats.Frx, ReportFormats.Detect(Objects));
            Assert.Same(ReportFormats.Repx, ReportFormats.Detect(ReportSamples.Find("Отчет о чатах по проекту", out _, out _)));
        }

        // ---- скрипт ----

        [Fact]
        public void The_script_is_read_as_plain_csharp_and_written_back_with_escaping()
        {
            var script = ReportFormats.Frx.GetScript(Objects);
            Assert.Contains("namespace FastReport", script);
            Assert.Contains("class ReportScript", script);
            Assert.DoesNotContain("&lt;", script);

            var changed = ReportFormats.Frx.SetScript(Objects, script.Replace("_table.Columns.Add(\"Size\", typeof(long));", "if (1 < 2 && 3 > 2) _table.Columns.Add(\"Size\", typeof(long));"));

            Assert.Contains("if (1 &lt; 2 &amp;&amp; 3 &gt; 2)", changed);
            Assert.Contains("1 < 2 && 3 > 2", ReportFormats.Frx.GetScript(changed));
            Assert.Equal(ReportFormats.Frx.WithoutScript(Objects), ReportFormats.Frx.WithoutScript(changed));
        }

        [Fact]
        public void A_report_without_a_script_element_gets_one()
        {
            var bare = "<Report ScriptLanguage=\"CSharp\"><ReportPage Name=\"Page1\"/></Report>";

            var withScript = ReportFormats.Frx.SetScript(bare, "class A { }");

            Assert.Equal("class A { }", ReportFormats.Frx.GetScript(withScript));
            Assert.Contains("<ReportPage Name=\"Page1\"/>", withScript);
        }

        // ---- устройство ----

        [Fact]
        public void The_outline_names_parameters_data_bands_and_script_facts()
        {
            var outline = ReportFormats.Frx.Outline(Objects);

            Assert.Equal("frx", (string)outline["format"]);
            Assert.Equal("_StartReport", (string)outline["startReportEvent"]);
            Assert.Equal("ecm_doc; document", (string)outline["sourceTypes"]);
            var source = (JObject)outline["dataSources"].Single();
            Assert.Equal("Objects", (string)source["name"]);
            Assert.Contains(source["columns"], c => (string)c == "Size:Int64");
            Assert.Equal("TotalSize", (string)outline["totals"][0]["name"]);
            var bands = (JArray)outline["pages"][0]["bands"];
            Assert.Equal(4, bands.Count);
            Assert.Contains("Data1", bands.ToString());
            Assert.True((bool)outline["script"]["usesReportContainer"]);
            Assert.Contains("Objects", outline["script"]["registerData"].Select(t => (string)t));
        }

        // ---- встроенные образцы ----

        [Fact]
        public void Every_embedded_frx_sample_passes_validation_and_has_an_outline()
        {
            var samples = ReportSamples.Entries().Where(e => e.Format.Id == "frx").ToList();

            Assert.Equal(3, samples.Count);
            foreach (var sample in samples)
            {
                var text = ReportSamples.FindSample(sample.Name, "frx", out _, out _);
                Assert.Empty(ReportFormats.Frx.Validate(text));
                var outline = ReportFormats.Frx.Outline(text);
                Assert.True((bool)outline["script"]["usesReportContainer"], sample.Name);
                Assert.Equal("ecm_doc", (string)outline["sourceTypes"]);
                Assert.NotEmpty(outline["pages"][0]["bands"]);
            }
        }

        [Fact]
        public void The_landscape_sample_reports_a_landscape_page_and_the_grouped_one_has_group_bands()
        {
            var flat = ReportFormats.Frx.Outline(ReportSamples.FindSample("Список выбранных объектов", "frx", out _, out _));
            var grouped = ReportFormats.Frx.Outline(ReportSamples.FindSample("Состав выбранных объектов", "frx", out _, out _));
            var dialog = ReportFormats.Frx.Outline(ReportSamples.FindSample("Отчёт с диалогом выбора", "frx", out _, out _));

            Assert.True((bool)flat["pages"][0]["landscape"]);
            Assert.Null(dialog["pages"][0]["landscape"]);
            Assert.Contains("GroupHeaderBand", grouped["pages"][0]["bands"].ToString());
            Assert.Contains("GroupFooterBand", grouped["pages"][0]["bands"].ToString());
            Assert.Contains(grouped["totals"], t => (string)t["name"] == "GroupCount");
        }

        // ---- проверка ----

        [Fact]
        public void A_well_formed_report_passes_validation_without_errors_and_warnings()
        {
            var issues = ReportFormats.Frx.Validate(Objects);

            Assert.Empty(issues);
        }

        [Fact]
        public void Csharp6_syntax_in_the_script_is_an_error()
        {
            var bad = ReportFormats.Frx.SetScript(Objects, ReportFormats.Frx.GetScript(Objects).Replace("var accessKey = ", "var name = $\"Объекты {1}\";\n      var accessKey = "));

            var issues = ReportFormats.Frx.Validate(bad);

            Assert.Contains(issues, i => i.IsError && i.Code.StartsWith("script-", StringComparison.Ordinal));
            Assert.Contains(issues, i => i.Message.Contains("C# 6"));
        }

        [Fact]
        public void Async_methods_are_allowed_in_the_script_because_csharp5_has_them()
        {
            var script = ReportFormats.Frx.GetScript(Objects).Replace("private void BuildReportData", "private async System.Threading.Tasks.Task Later() { await System.Threading.Tasks.Task.Delay(1); }\n    private void BuildReportData");

            var issues = ReportFormats.Frx.Validate(ReportFormats.Frx.SetScript(Objects, script));

            Assert.DoesNotContain(issues, i => i.IsError);
        }

        [Fact]
        public void A_script_without_the_report_class_and_a_missing_handler_are_errors()
        {
            var noClass = ReportFormats.Frx.SetScript(Objects, "using System;\nclass Other { }");
            var noHandler = Objects.Replace("StartReportEvent=\"_StartReport\"", "StartReportEvent=\"_Missing\"");

            Assert.Contains(ReportFormats.Frx.Validate(noClass), i => i.IsError && i.Code == "script-class");
            Assert.Contains(ReportFormats.Frx.Validate(noHandler), i => i.IsError && i.Code == "handler" && i.Message.Contains("_Missing"));
        }

        [Fact]
        public void Broken_xml_wrong_root_wrong_language_and_duplicate_names_are_errors()
        {
            Assert.Contains(ReportFormats.Frx.Validate("<Report><ReportPage>"), i => i.IsError && i.Code == "xml");
            Assert.Contains(ReportFormats.Frx.Validate("<Other/>"), i => i.IsError && i.Code == "root");
            Assert.Contains(ReportFormats.Frx.Validate(Objects.Replace("ScriptLanguage=\"CSharp\"", "ScriptLanguage=\"Vb\"")), i => i.IsError && i.Code == "language");
            Assert.Contains(ReportFormats.Frx.Validate(Objects.Replace("Name=\"Text6\"", "Name=\"Text5\"")), i => i.IsError && i.Code == "names" && i.Message.Contains("Text5"));
            Assert.Contains(ReportFormats.Frx.Validate(Objects.Replace("<ReportPage Name=\"Page1\" Watermark.Font=\"Arial, 60pt\">", "<Stub>").Replace("</ReportPage>", "</Stub>")), i => i.IsError && i.Code == "pages");
        }

        [Fact]
        public void Data_bindings_to_missing_sources_and_columns_are_warnings()
        {
            var badSource = Objects.Replace("DataSource=\"Objects\"", "DataSource=\"Nowhere\"");
            var badColumn = Objects.Replace("[Objects.Title]", "[Objects.Nope]");
            var noParameter = Objects.Replace("<Parameter Name=\"source_types_names\" DataType=\"System.String\" AsString=\"ecm_doc; document\"/>", "");

            Assert.Contains(ReportFormats.Frx.Validate(badSource), i => i.Code == "data-band" && !i.IsError);
            Assert.Contains(ReportFormats.Frx.Validate(badColumn), i => i.Code == "column" && i.Message.Contains("Nope"));
            Assert.Contains(ReportFormats.Frx.Validate(noParameter), i => i.Code == "source-types" && !i.IsError);
        }

        [Fact]
        public void Silent_mistakes_of_the_format_are_found()
        {
            var portrait = Objects.Replace("<ReportPage Name=\"Page1\"", "<ReportPage Name=\"Page1\" Landscape=\"true\"");
            var landscape = Objects.Replace("<ReportPage Name=\"Page1\"", "<ReportPage Name=\"Page1\" Landscape=\"true\" PaperWidth=\"297\" PaperHeight=\"210\"");
            var comma = Objects.Replace("Width=\"718.2\" Height=\"37.8\"", "Width=\"718,2\" Height=\"37.8\"");
            var aggregate = Objects.Replace("Text=\"Страница [Page#] из [TotalPages#]\"", "Text=\"Всего [Count(Data1)] и [Sum([Objects.Size])]\"");
            var pages = Objects.Replace("[TotalPages#]", "[TotalPages]");

            Assert.Contains(ReportFormats.Frx.Validate(portrait), i => i.Code == "orientation" && !i.IsError && i.Message.Contains("PaperWidth=\"297\""));
            Assert.DoesNotContain(ReportFormats.Frx.Validate(landscape), i => i.Code == "orientation");
            Assert.Contains(ReportFormats.Frx.Validate(comma), i => i.Code == "number" && i.Message.Contains("718,2"));
            Assert.Contains(ReportFormats.Frx.Validate(aggregate), i => i.Code == "aggregate" && i.IsError && i.Message.Contains("TotalType"));
            Assert.Contains(ReportFormats.Frx.Validate(pages), i => i.Code == "total-pages" && i.Message.Contains("[TotalPages#]"));
        }

        // ---- правки ----

        [Fact]
        public void Attributes_are_set_and_escaped_in_frx_elements()
        {
            var log = new List<string>();

            var result = ReportPatch.Apply(Objects, Edits(new { op = "set_attributes", name = "Text1", attributes = new { Text = "Тома & \"работы\" <все>", Font = (string)null } }), log);

            Assert.Contains("Text=\"Тома &amp; &quot;работы&quot; &lt;все&gt;\"", result);
            Assert.DoesNotContain("14pt, style=Bold", result);
            Assert.DoesNotContain(ReportFormats.Frx.Validate(result), i => i.IsError);
        }

        [Fact]
        public void An_element_can_be_inserted_before_after_or_into_a_band_and_removed()
        {
            var log = new List<string>();
            const string cell = "<TextObject Name=\"Text7\" Left=\"600\" Width=\"118.2\" Height=\"21\" Text=\"Итого: [TotalSize]\"/>";

            var after = ReportPatch.Apply(Objects, Edits(new { op = "element_insert", name = "Data1", xml = cell, after = "Text5" }), log);
            var before = ReportPatch.Apply(Objects, Edits(new { op = "element_insert", name = "Data1", xml = cell, before = "Text4" }), log);
            var into = ReportPatch.Apply(Objects, Edits(new { op = "element_insert", xml = cell, name = "PageFooter1" }), log);
            var removed = ReportPatch.Apply(after, Edits(new { op = "element_remove", name = "Text7" }), log);

            Assert.True(after.IndexOf("Text5", StringComparison.Ordinal) < after.IndexOf("Text7", StringComparison.Ordinal));
            Assert.True(before.IndexOf("Text7", StringComparison.Ordinal) < before.IndexOf("Text4", StringComparison.Ordinal));
            Assert.True(into.IndexOf("Text6", StringComparison.Ordinal) < into.IndexOf("Text7", StringComparison.Ordinal));
            Assert.DoesNotContain("Text7", removed);
            Assert.DoesNotContain(ReportFormats.Frx.Validate(after), i => i.IsError);
        }

        [Fact]
        public void An_element_can_be_replaced_and_the_script_edited_in_one_batch()
        {
            var log = new List<string>();

            var result = ReportPatch.Apply(Objects, Edits(
                new { op = "element_replace", name = "Text2", xml = "<TextObject Name=\"Text2\" Width=\"500\" Height=\"28.35\" Text=\"Имя\"/>" },
                new { op = "script_replace", find = "_table.Columns.Add(\"Size\", typeof(long));", with = "_table.Columns.Add(\"Size\", typeof(long));\n      _table.Columns.Add(\"Author\", typeof(string));" }), log);

            Assert.Contains("Text=\"Имя\"", result);
            Assert.Contains("_table.Columns.Add(\"Author\", typeof(string));", ReportFormats.Frx.GetScript(result));
            Assert.Equal(2, log.Count);
        }

        [Fact]
        public void A_failed_edit_leaves_the_report_unchanged_and_renumber_is_for_repx_only()
        {
            var log = new List<string>();

            Assert.Throws<ReportEditException>(() => ReportPatch.Apply(Objects, Edits(new { op = "set_attributes", name = "Text1", attributes = new { Text = "x" } }, new { op = "element_remove", name = "NoSuch" }), log));
            Assert.Throws<ReportEditException>(() => ReportPatch.Apply(Objects, Edits(new { op = "renumber" }), log));
            Assert.Throws<ReportEditException>(() => ReportPatch.Apply(Objects, Edits(new { op = "element_insert", name = "Data1", xml = "<TextObject Name=\"Text1\"/>", after = "Text5" }), log));
        }

        // ---- через инструменты ----

        private readonly DataSetStore _store = new DataSetStore();
        private readonly Guid _report = Guid.NewGuid();

        private (PilotTools tools, FakeGateway gateway, FakeConfirmations confirm) Create()
        {
            var gateway = new FakeGateway();
            var confirm = new FakeConfirmations();
            return (new PilotTools(gateway, confirm, new WriteModeSwitch(WriteMode.ReadWrite)), gateway, confirm);
        }

        private async Task<JObject> Call(PilotTools tools, string name, JObject args)
        {
            McpToolResult result;
            using (DataSetScope.Enter(_store))
                result = await tools.CallAsync(name, args, CancellationToken.None);
            Assert.False(result.IsError, result.Text);
            return JObject.Parse(result.Text);
        }

        private static JObject Args(params (string, object)[] pairs)
        {
            var args = new JObject();
            foreach (var (key, value) in pairs)
                args[key] = value == null ? JValue.CreateNull() : JToken.FromObject(value);
            return args;
        }

        [Fact]
        public async Task An_object_with_a_frx_file_opens_and_patches_as_frx_and_is_saved_as_frx()
        {
            var (tools, gateway, confirm) = Create();
            gateway.AddFile(_report, "Список объектов", "Список объектов.frx", Encoding.UTF8.GetBytes(Objects));

            var opened = await Call(tools, "open_report", Args(("id", _report.ToString())));
            var draft = (string)opened["draft"];
            Assert.Equal("frx", (string)opened["format"]);

            var patched = await Call(tools, "patch_report", Args(("draft", draft), ("edits", Edits(new { op = "set_attributes", name = "Text1", attributes = new { Text = "Все объекты" } }))));
            Assert.NotNull(patched["validation"]);

            var text = await Call(tools, "get_report", Args(("draft", draft), ("part", "element:Text1")));
            Assert.Contains("Все объекты", text.ToString());

            var saved = await Call(tools, "save_report", Args(("draft", draft), ("name", "Все объекты")));
            Assert.True((bool)saved["applied"]);
            var request = gateway.LastSaveReport;
            Assert.Equal("Все объекты.frx", request.FileName);
            Assert.Contains(request.Summary, l => l == "Формат: FastReport (.frx)");
            Assert.Equal(new[] { "ecm_doc", "document" }, request.SourceTypes);
            Assert.Contains(request.Summary, l => l.Contains("source_types_names"));
            Assert.Single(confirm.Requests);
        }

        [Fact]
        public async Task Explicit_types_win_over_the_report_parameter()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_report, "Список", "Список.frx", Encoding.UTF8.GetBytes(Objects));
            var draft = (string)(await Call(tools, "open_report", Args(("id", _report.ToString()))))["draft"];

            await Call(tools, "save_report", Args(("draft", draft), ("name", "Свои типы"), ("types", new[] { "task" })));

            Assert.Equal(new[] { "task" }, gateway.LastSaveReport.SourceTypes);
        }

        [Fact]
        public async Task A_frx_sample_can_be_opened_and_the_samples_list_names_both_formats()
        {
            var (tools, _, _) = Create();

            var list = await Call(tools, "find_reports", Args(("samples", true)));
            var set = _store.Get((string)list["set"]);

            var formats = set.Rows.Select(r => Cells.Text(r[1])).Distinct().OrderBy(f => f).ToList();
            Assert.Equal(new[] { "frx", "repx" }, formats);
        }

        [Fact]
        public async Task Validation_through_the_tool_reports_frx_script_problems()
        {
            var (tools, gateway, _) = Create();
            var bad = ReportFormats.Frx.SetScript(Objects, ReportFormats.Frx.GetScript(Objects).Replace("var accessKey = ", "var s = $\"{1}\";\n      var accessKey = "));
            gateway.AddFile(_report, "Плохой", "Плохой.frx", Encoding.UTF8.GetBytes(bad));
            var draft = (string)(await Call(tools, "open_report", Args(("id", _report.ToString()))))["draft"];

            var json = await Call(tools, "validate_report", Args(("draft", draft)));

            Assert.False((bool)json["ok"], json.ToString());
        }

        [Fact]
        public async Task Help_for_frx_mentions_the_client_container_and_the_csharp5_rule()
        {
            var (tools, _, _) = Create();

            Assert.Contains("ReportContainerKeeper", await Help(tools, "frx_script"));
            Assert.Contains("C# 5", await Help(tools, "frx_script"));
            Assert.Contains("SelectObjects", await Help(tools, "frx_api"));
            Assert.Contains("source_types_names", await Help(tools, "frx"));
            Assert.Contains(".frx", await Help(tools, "workflow"));
        }

        private async Task<string> Help(PilotTools tools, string topic)
        {
            McpToolResult result;
            using (DataSetScope.Enter(_store))
                result = await tools.CallAsync("report_help", Args(("topic", topic)), CancellationToken.None);
            Assert.False(result.IsError, result.Text);
            return result.Text;
        }
    }
}
