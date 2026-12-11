using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using PilotIntelligentChat.Core.Reports;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    public sealed class ReportXmlTests
    {
        public static System.Collections.Generic.IEnumerable<object[]> SampleNames() => ReportSamples.Names().Select(n => new object[] { n });

        private static string Sample(string name) => ReportSamples.Find(name, out _, out _);

        [Fact]
        public void All_fifteen_samples_are_embedded()
        {
            Assert.Equal(15, ReportSamples.Names().Count);
        }

        [Theory]
        [MemberData(nameof(SampleNames))]
        public void Real_samples_pass_validation_without_errors(string name)
        {
            var issues = ReportXml.Validate(Sample(name));

            Assert.True(issues.All(i => !i.IsError), string.Join("; ", issues.Where(i => i.IsError).Select(i => i.Code + ": " + i.Message + " (" + i.Line + ")")));
        }

        // ---- устройство, скрипт ----

        [Fact]
        public void Outline_describes_parameters_bands_handlers_and_script()
        {
            var outline = ReportXml.Outline(Sample("Отчет о чатах по проекту"));

            Assert.Equal("PilotReport", (string)outline["name"]);
            Assert.Equal("A4", (string)outline["paper"]);
            var parameter = Assert.Single((JArray)outline["parameters"]);
            Assert.Equal("Project", (string)parameter["name"]);
            Assert.Equal("RObject", (string)parameter["type"]);
            Assert.Contains(((JArray)outline["bands"]).Select(b => (string)b["kind"]), k => k == "DetailBand");
            Assert.Contains(((JArray)outline["script"]["methods"]).Select(m => (string)m), m => m == "PilotReport_DataSourceDemanded");
            Assert.Contains(((JArray)outline["script"]["classes"]).Select(c => (string)c), c => c == "ReportDocument");
            Assert.True((int)outline["script"]["lines"] > 50);
        }

        [Fact]
        public void Outline_lists_table_cells_and_label_texts()
        {
            var outline = ReportXml.Outline(Sample("Отчет по замороженным элементам")).ToString();

            Assert.Contains("XRTable table1", outline);
            Assert.Contains("[Title]", outline);
            Assert.Contains("OnBeforePrint = tableCell3_BeforePrint", outline);
        }

        [Fact]
        public void Outline_is_far_smaller_than_the_file()
        {
            foreach (var name in ReportSamples.Names())
            {
                var content = Sample(name);
                var size = ReportXml.Outline(content).ToString(Newtonsoft.Json.Formatting.None).Length;
                Assert.True(size < content.Length / 2 + 2000 && size < 9000, name + ": " + size + " из " + content.Length);
            }
        }

        [Theory]
        [MemberData(nameof(SampleNames))]
        public void Setting_the_script_it_already_has_leaves_the_file_unchanged(string name)
        {
            var content = Sample(name);

            Assert.Equal(content, ReportXml.SetScript(content, ReportXml.GetScript(content)));
        }

        [Fact]
        public void Script_is_unescaped_to_plain_csharp_and_escaped_back()
        {
            var content = Sample("Отчет о чатах по проекту");
            var script = ReportXml.GetScript(content);

            Assert.Contains("\r\n", script);
            Assert.Contains("throw new ReportException(\"Проект не выбран\")", script);
            Assert.Contains("=> {", script);

            var changed = ReportXml.SetScript(content, script.Replace("Проект не выбран", "Выбери <проект> & \"повтори\""));
            Assert.Contains("Выбери &lt;проект&gt; &amp; &quot;повтори&quot;", changed);
            Assert.Contains("Выбери <проект> & \"повтори\"", ReportXml.GetScript(changed));
            Assert.DoesNotContain(ReportXml.Validate(changed), i => i.IsError);
        }

        [Fact]
        public void A_report_without_a_script_gets_one_on_set()
        {
            var content = Sample("Отчет о чатах по проекту");
            var span = XmlSpans.Parse(content);
            var withoutScript = ReportXml.WithoutScript(content).Replace(" ScriptsSource=\"\"", "");

            var restored = ReportXml.SetScript(withoutScript, "int x;");

            Assert.Equal("int x;", ReportXml.GetScript(restored));
            Assert.Contains("ScriptsSource", span.Attributes.Keys);
        }

        [Fact]
        public void Encoded_files_have_a_bom_and_decode_back()
        {
            var bytes = ReportXml.Encode("<a>Привет</a>");

            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
            Assert.Equal("<a>Привет</a>", ReportXml.Decode(bytes).TrimStart('\uFEFF'));
        }

        // ---- Ref ----

        [Fact]
        public void Renumbering_closes_gaps_keeps_order_and_rewrites_references()
        {
            var content = "<R Ref=\"1\" DataSource=\"#Ref-0\"><A Ref=\"4\" Type=\"#Ref-9\"/><B Ref=\"9\"/><S Ref=\"0\"/></R>";

            var result = ReportXml.Renumber(content, out var changed);

            Assert.Equal("<R Ref=\"1\" DataSource=\"#Ref-0\"><A Ref=\"2\" Type=\"#Ref-3\"/><B Ref=\"3\"/><S Ref=\"0\"/></R>", result);
            Assert.Equal(2, changed);
        }

        [Fact]
        public void New_and_duplicate_refs_get_numbers_after_the_last_one()
        {
            var content = "<R Ref=\"1\"><A Ref=\"new\"/><B Ref=\"2\"/><C Ref=\"2\"/><D Ref=\"new\"/></R>";

            var result = ReportXml.Renumber(content, out var changed);

            Assert.Equal("<R Ref=\"1\"><A Ref=\"3\"/><B Ref=\"2\"/><C Ref=\"4\"/><D Ref=\"5\"/></R>", result);
            Assert.Equal(3, changed);
        }

        [Fact]
        public void Renumbering_a_valid_sample_changes_nothing()
        {
            foreach (var name in ReportSamples.Names())
            {
                var content = Sample(name);

                Assert.Equal(content, ReportXml.Renumber(content, out var changed));
                Assert.Equal(0, changed);
            }
        }

        // ---- проверка ----

        private static string Chat() => Sample("Отчет о чатах по проекту");

        private static ReportIssue Single(string content, string code) =>
            Assert.Single(ReportXml.Validate(content), i => i.Code == code || i.Code.StartsWith(code, StringComparison.Ordinal));

        [Fact]
        public void Broken_xml_is_reported_with_the_line()
        {
            var issue = Assert.Single(ReportXml.Validate("<XtraReportsLayoutSerializer>\n<Bands>\n</XtraReportsLayoutSerializer>"));

            Assert.Equal("xml", issue.Code);
            Assert.True(issue.IsError);
            Assert.True(issue.Line >= 3);
        }

        [Fact]
        public void An_empty_or_foreign_document_is_not_a_report()
        {
            Assert.Equal("empty", Single("  ", "empty").Code);
            Assert.Contains(ReportXml.Validate("<html/>"), i => i.Code == "root" && i.IsError);
        }

        [Fact]
        public void A_missing_extension_is_an_error_that_names_it()
        {
            var content = Chat().Replace("Key=\"DataEditorExtension\"", "Key=\"Other\"");

            var issue = Single(content, "extensions");

            Assert.Contains("DataEditorExtension", issue.Message);
        }

        [Fact]
        public void Gaps_duplicates_and_dangling_references_in_refs_are_errors()
        {
            bool Has(string content, string text) => ReportXml.Validate(content).Any(i => i.Code == "refs" && i.IsError && i.Message.Contains(text));

            Assert.True(Has(Chat().Replace("Ref=\"10\"", "Ref=\"110\""), "пропущены"));
            Assert.True(Has(Chat().Replace("Ref=\"10\"", "Ref=\"11\""), "повторяется"));
            Assert.True(Has(Chat().Replace("Type=\"#Ref-5\"", "Type=\"#Ref-77\""), "#Ref-77"));
            Assert.True(Has(Chat().Replace("Ref=\"10\"", "Ref=\"new\""), "без номера"));
        }

        [Fact]
        public void Duplicate_control_names_are_errors()
        {
            var content = Chat().Replace("Name=\"label2\"", "Name=\"Detail\"");

            Assert.Contains("Detail", Single(content, "names").Message);
        }

        [Theory]
        [InlineData("var s = $\"a{b}\";", "string-interpolation")]
        [InlineData("var x = a?.b;", "null-conditional")]
        [InlineData("private int F() => 5;", "expression-bodied")]
        [InlineData("var n = nameof(x);", "nameof")]
        [InlineData("async void F() { }", "async-await")]
        [InlineData("int.TryParse(s, out var n);", "out-var")]
        [InlineData("if (o is string s) { }", "is-pattern")]
        public void Newer_csharp_in_the_script_is_an_error_with_the_script_line(string line, string code)
        {
            var script = "class A {\n" + line + "\n}";
            var content = ReportXml.SetScript(Chat(), script);

            var issue = Single(content, "script-" + code);

            Assert.Equal("script", issue.Where);
            Assert.True(issue.IsError);
            Assert.Equal(2, issue.Line);
        }

        [Fact]
        public void An_unbalanced_script_is_an_error()
        {
            var content = ReportXml.SetScript(Chat(), "class A {\n void F() {\n}");

            Assert.Contains("не закрыта", Single(content, "script-brackets").Message);
        }

        [Fact]
        public void Raw_newlines_inside_the_script_attribute_are_an_error()
        {
            var content = Chat().Replace("&#xD;&#xA;using Ascon.Pilot.ClientCore.Search;", "\nusing Ascon.Pilot.ClientCore.Search;");

            Assert.Contains(ReportXml.Validate(content), i => i.Code == "script-escape" && i.IsError);
        }

        [Fact]
        public void A_handler_missing_from_the_script_is_only_a_warning()
        {
            var content = Chat().Replace("OnDataSourceDemanded=\"PilotReport_DataSourceDemanded\"", "OnDataSourceDemanded=\"Нет_такого\"");
            var issue = ReportXml.Validate(content).First(i => i.Code == "handler" && i.Message.Contains("Нет_такого"));

            Assert.False(issue.IsError);
        }

        [Fact]
        public void Unbalanced_binding_brackets_are_a_warning()
        {
            var content = Chat().Replace("Text=\"[Title]\"", "Text=\"[Title\"");

            Assert.False(Single(content, "binding").IsError);
        }

        // ---- сканер ----

        [Fact]
        public void The_scanner_ignores_strings_and_comments_and_accepts_old_syntax()
        {
            var script =
                "// var x = a?.b; $\"no\"\n" +
                "/* async await nameof(x) */\n" +
                "class A {\n" +
                "  string s = \"a?.b and $\\\"x\\\" => {\";\n" +
                "  string v = @\"verbatim ?. \"\"quoted\"\" \";\n" +
                "  char c = '\\'';\n" +
                "  public int F(out int x, int y) { x = y > 0 ? .5 > 0 ? 1 : 2 : 3; return x; }\n" +
                "  void G(object o) { var f = (System.Func<int, int>)(i => i + 1); switch (1) { default: break; } }\n" +
                "  public System.Func<int> H = () => 1;\n" +
                "  void I() { list.ForEach(x => { Do(x); }); var n = (object)null; var m = n as string; if (m != null) { } }\n" +
                "}";

            Assert.Empty(CSharp4Scanner.Scan(script));
        }

        [Fact]
        public void The_scanner_finds_several_problems_in_order()
        {
            var issues = CSharp4Scanner.Scan("class A {\nvoid F() { var a = $\"x\"; }\nvoid G() { b?.c(); }\n}");

            Assert.Equal(new[] { 2, 3 }, issues.Select(i => i.Line).ToArray());
        }
    }
}
