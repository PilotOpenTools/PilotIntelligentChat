using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using PilotIntelligentChat.Core.Reports;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    public sealed class ReportPatchTests
    {
        private static string Frozen() => ReportSamples.Find("Отчет по замороженным элементам", out _, out _);

        private static string Apply(string content, params object[] edits) => ReportPatch.Apply(content, new JArray(edits.Select(e => JObject.FromObject(e))), new List<string>());

        private static ReportEditException Fails(string content, params object[] edits) =>
            Assert.Throws<ReportEditException>(() => Apply(content, edits));

        private static void AssertValid(string content)
        {
            var errors = ReportXml.Validate(content).Where(i => i.IsError).ToList();
            Assert.True(errors.Count == 0, string.Join("; ", errors.Select(e => e.Code + ": " + e.Message)));
        }

        // ---- текст ----

        [Fact]
        public void Replace_changes_the_one_matching_text_and_nothing_else()
        {
            var content = Frozen();

            var result = Apply(content, new { op = "replace", find = "Text=\"Наименование\"", with = "Text=\"Название\"" });

            Assert.Equal(content.Replace("Text=\"Наименование\"", "Text=\"Название\""), result);
        }

        [Fact]
        public void Replace_refuses_an_ambiguous_or_missing_text_and_lists_where()
        {
            var content = Frozen();

            var ambiguous = Fails(content, new { op = "replace", find = "ControlType=\"XRTableCell\"", with = "x" });
            var missing = Fails(content, new { op = "replace", find = "нет такого текста", with = "x" });

            Assert.Contains("встречается", ambiguous.Message);
            Assert.Contains("строки", ambiguous.Message);
            Assert.Contains("all=true", ambiguous.Message);
            Assert.Contains("не найден", missing.Message);
        }

        [Fact]
        public void Replace_all_changes_every_match()
        {
            var result = Apply(Frozen(), new { op = "replace", find = "Segoe UI Light", with = "Arial", all = true });

            Assert.DoesNotContain("Segoe UI Light", result);
            Assert.Contains("Arial, 14pt", result);
        }

        [Fact]
        public void Script_replace_works_on_plain_csharp_and_leaves_the_xml_outside_untouched()
        {
            var content = ReportSamples.Find("Отчет о чатах по проекту", out _, out _);

            var result = Apply(content, new { op = "script_replace", find = "throw new ReportException(\"Проект не выбран\")", with = "throw new ReportException(\"Выберите проект <обязательно>\")" });

            Assert.Contains("Выберите проект <обязательно>", ReportXml.GetScript(result));
            Assert.Equal(ReportXml.WithoutScript(content), ReportXml.WithoutScript(result));
            AssertValid(result);
        }

        [Fact]
        public void Script_replace_can_span_several_lines()
        {
            var script = ReportXml.GetScript(Frozen()).Replace("\r\n", "\n");
            var firstTwoLines = string.Join("\n", script.Split('\n').Take(2));

            var result = Apply(Frozen(), new { op = "script_replace", find = firstTwoLines, with = "// два первых" });

            Assert.StartsWith("// два первых", ReportXml.GetScript(result));
        }

        [Fact]
        public void Script_set_replaces_the_whole_script_and_escapes_it()
        {
            var result = Apply(Frozen(), new { op = "script_set", text = "class A\n{\n\tstring s = \"<&>\";\n}" });

            Assert.Equal("class A\r\n{\r\n\tstring s = \"<&>\";\r\n}", ReportXml.GetScript(result));
            Assert.Contains("&lt;&amp;&gt;", result);
            Assert.DoesNotContain(ReportXml.Validate(result), i => i.Code == "script-escape");
        }

        // ---- атрибуты ----

        [Fact]
        public void Set_attributes_changes_adds_and_removes_attributes_of_one_element()
        {
            var result = Apply(Frozen(), new { op = "set_attributes", name = "titleLabel", attributes = new Dictionary<string, object> { ["Text"] = "Замороженные & \"особые\" <элементы>", ["Multiline"] = "true", ["TextAlignment"] = null } });

            var span = XmlSpans.FindByName(XmlSpans.Parse(result), "titleLabel");
            Assert.Equal("Замороженные &amp; &quot;особые&quot; &lt;элементы&gt;", span.Attribute("Text"));
            Assert.Equal("true", span.Attribute("Multiline"));
            Assert.Null(span.Attribute("TextAlignment"));
            Assert.Equal("XRLabel", span.Attribute("ControlType"));
            AssertValid(result);
        }

        [Fact]
        public void Set_attributes_works_on_a_self_closing_element_and_refuses_ref()
        {
            var result = Apply(Frozen(), new { op = "set_attributes", name = "TopMargin", attributes = new Dictionary<string, object> { ["HeightF"] = "40" } });

            Assert.Equal("40", XmlSpans.FindByName(XmlSpans.Parse(result), "TopMargin").Attribute("HeightF"));
            Assert.Contains("Ref", Fails(Frozen(), new { op = "set_attributes", name = "TopMargin", attributes = new Dictionary<string, object> { ["Ref"] = "99" } }).Message);
            Assert.Contains("Name=\"Нет\"", Fails(Frozen(), new { op = "set_attributes", name = "Нет", attributes = new Dictionary<string, object> { ["A"] = "1" } }).Message);
        }

        // ---- элементы ----

        [Fact]
        public void Element_insert_adds_a_control_numbers_items_and_refs()
        {
            var content = Frozen();
            var label = "<Item Ref=\"new\" ControlType=\"XRLabel\" Name=\"noteLabel\" Text=\"Примечание\" SizeF=\"200,20\" LocationFloat=\"0,40\"><StylePriority Ref=\"new\" UseFont=\"false\" /></Item>";

            var result = Apply(content, new { op = "element_insert", name = "ReportHeader", xml = label });

            var header = XmlSpans.FindByName(XmlSpans.Parse(result), "ReportHeader");
            var controls = header.Children.Single(c => c.Tag == "Controls");
            Assert.Equal(new[] { "Item1", "Item2" }, controls.Children.Select(c => c.Tag).ToArray());
            Assert.Equal("noteLabel", controls.Children[1].Attribute("Name"));
            AssertValid(result);
            Assert.Equal(content.Split(new[] { "Ref=\"" }, StringSplitOptions.None).Length + 2, result.Split(new[] { "Ref=\"" }, StringSplitOptions.None).Length);
        }

        [Fact]
        public void Element_insert_can_go_before_or_after_a_sibling_and_into_a_self_closing_list()
        {
            var item = "<Item Ref=\"new\" ControlType=\"XRLabel\" Name=\"{0}\" Text=\"x\" />";

            var before = Apply(Frozen(), new { op = "element_insert", name = "ReportHeader", xml = string.Format(item, "first"), before = "titleLabel" });
            var after = Apply(Frozen(), new { op = "element_insert", name = "ReportHeader", xml = string.Format(item, "last"), after = "titleLabel" });
            var emptyList = Apply(Frozen(), new { op = "element_insert", name = "TopMargin", into = "Controls", xml = string.Format(item, "inTop") });

            Assert.Equal(new[] { "first", "titleLabel" }, Names(before, "ReportHeader"));
            Assert.Equal(new[] { "titleLabel", "last" }, Names(after, "ReportHeader"));
            Assert.Equal(new[] { "inTop" }, Names(emptyList, "TopMargin"));
            AssertValid(before);
            AssertValid(after);
            AssertValid(emptyList);
        }

        private static string[] Names(string content, string owner) =>
            XmlSpans.FindByName(XmlSpans.Parse(content), owner).Children.Single(c => c.Tag == "Controls").Children.Select(c => c.Attribute("Name")).ToArray();

        [Fact]
        public void Element_replace_keeps_the_original_tag_name()
        {
            var result = Apply(Frozen(), new { op = "element_replace", name = "titleLabel", xml = "<Item Ref=\"new\" ControlType=\"XRLabel\" Name=\"titleLabel\" Text=\"Новый заголовок\" />" });

            var span = XmlSpans.FindByName(XmlSpans.Parse(result), "titleLabel");
            Assert.Equal("Item1", span.Tag);
            Assert.Equal("Новый заголовок", span.Attribute("Text"));
            AssertValid(result);
        }

        [Fact]
        public void Element_remove_deletes_the_element_and_closes_the_gap_in_refs()
        {
            var content = Frozen();

            var result = Apply(content, new { op = "element_remove", name = "table2" });

            Assert.Null(XmlSpans.FindByName(XmlSpans.Parse(result), "table2"));
            Assert.Null(XmlSpans.FindByName(XmlSpans.Parse(result), "tableCell5"));
            Assert.True(result.Length < content.Length);
            AssertValid(result);
            Assert.DoesNotContain(ReportXml.Validate(result), i => i.Code == "refs");
        }

        [Fact]
        public void Structural_edits_refuse_the_root_unknown_names_and_bad_xml()
        {
            Assert.Contains("Корневой", Fails(Frozen(), new { op = "element_remove", name = "PilotReport" }).Message);
            Assert.Contains("Name=\"нет\"", Fails(Frozen(), new { op = "element_remove", name = "нет" }).Message);
            Assert.Contains("Список into", Fails(Frozen(), new { op = "element_insert", name = "titleLabel", into = "rows<", xml = "<Item Ref=\"new\"/>" }).Message);
            Assert.Contains("нет «ghost»", Fails(Frozen(), new { op = "element_insert", name = "ReportHeader", before = "ghost", xml = "<Item Ref=\"new\"/>" }).Message);
            Assert.Contains("не разбирается", Fails(Frozen(), new { op = "element_insert", name = "ReportHeader", xml = "<Item Ref=\"new\"><Open></Item>" }).Message);
            Assert.Contains("корневого", Fails(Frozen(), new { op = "element_replace", name = "titleLabel", xml = "<A/><B/>" }).Message);
        }

        // ---- пачки ----

        [Fact]
        public void A_failing_edit_applies_nothing_and_names_its_number()
        {
            var ex = Fails(Frozen(),
                new { op = "replace", find = "Наименование", with = "Название" },
                new { op = "replace", find = "такого нет", with = "x" });

            Assert.Contains("Правка 2", ex.Message);
            Assert.Contains("Ничего не применено", ex.Message);
        }

        [Fact]
        public void Edits_are_applied_in_order_so_a_later_edit_sees_an_earlier_one()
        {
            var result = Apply(Frozen(),
                new { op = "replace", find = "Наименование", with = "Название" },
                new { op = "replace", find = "Название", with = "Имя" });

            Assert.Contains("Text=\"Имя\"", result);
        }

        [Fact]
        public void Unknown_operations_and_empty_batches_are_refused()
        {
            Assert.Contains("Неизвестная операция", Fails(Frozen(), new { op = "магия" }).Message);
            Assert.Throws<ReportEditException>(() => ReportPatch.Apply(Frozen(), new JArray(), null));
            Assert.Throws<ReportEditException>(() => ReportPatch.Apply(Frozen(), new JArray(Enumerable.Range(0, 51).Select(i => new JObject { ["op"] = "renumber" })), null));
        }

        [Fact]
        public void Renumber_op_repairs_a_report_with_gaps()
        {
            var broken = Frozen().Replace("Ref=\"10\"", "Ref=\"110\"");
            Assert.Contains(ReportXml.Validate(broken), i => i.Code == "refs");

            var fixedContent = Apply(broken, new { op = "renumber" });

            Assert.DoesNotContain(ReportXml.Validate(fixedContent), i => i.Code == "refs");
        }
    }
}
