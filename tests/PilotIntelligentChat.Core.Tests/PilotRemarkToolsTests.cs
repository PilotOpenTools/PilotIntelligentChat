using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    public sealed class PilotRemarkToolsTests
    {
        private readonly Guid _document = Guid.NewGuid();
        private readonly Guid _other = Guid.NewGuid();

        private (PilotTools tools, FakeGateway gateway, FakeConfirmations confirm) Create(WriteMode mode = WriteMode.ReadWrite, Func<string, bool> groupEnabled = null)
        {
            var gateway = new FakeGateway();
            var confirm = new FakeConfirmations();
            return (new PilotTools(gateway, confirm, new WriteModeSwitch(mode), groupEnabled: groupEnabled), gateway, confirm);
        }

        private static async Task<NetIntelligentChat.Core.Mcp.McpToolResult> Run(PilotTools tools, string name, JObject args, DataSetStore store = null)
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

        private static async Task<string> Fail(PilotTools tools, string name, JObject args, DataSetStore store = null)
        {
            var result = await Run(tools, name, args, store);
            Assert.True(result.IsError, result.Text);
            return result.Text;
        }

        // ---- группа ----

        [Fact]
        public async Task Remark_tools_belong_to_the_remarks_group_and_follow_its_switch()
        {
            var (tools, _, _) = Create(groupEnabled: id => id != PilotToolGroups.Remarks);

            foreach (var name in new[] { "get_page_image", "get_remarks", "add_remarks" })
                Assert.Equal(PilotToolGroups.Remarks, tools.GroupOf(name));
            Assert.DoesNotContain(tools.ListTools(), t => t.Name == "get_page_image");
            Assert.Contains("выключена", await Fail(tools, "get_remarks", new JObject { ["ids"] = new JArray(_document.ToString()) }));
        }

        [Fact]
        public void Only_adding_remarks_is_a_write_tool()
        {
            var (tools, _, _) = Create(WriteMode.ReadOnly);

            var names = tools.ListTools().Select(t => t.Name).ToList();

            Assert.Contains("get_page_image", names);
            Assert.Contains("get_remarks", names);
            Assert.DoesNotContain("add_remarks", names);
        }

        // ---- страница картинкой ----

        [Fact]
        public async Task Page_image_is_returned_as_an_image_with_a_text_that_explains_the_coordinates()
        {
            var (tools, gateway, _) = Create();

            var result = await Run(tools, "get_page_image", new JObject { ["id"] = _document.ToString(), ["page"] = 2, ["scale"] = 2, ["file"] = "план.xps" });

            Assert.False(result.IsError, result.Text);
            var image = Assert.Single(result.Images);
            Assert.Equal("image/png", image.MimeType);
            Assert.Equal(0x89, image.Data[0]);
            Assert.Contains("страница 2 из 3", image.Caption);
            var json = JObject.Parse(result.Text);
            Assert.Equal("план.xps", (string)json["file"]);
            Assert.Equal(3, (int)json["pages"]);
            Assert.Equal(793, (double)json["pageWidth"]);
            Assert.Contains("scale=2", (string)json["note"]);
            Assert.Equal(_document, gateway.LastImageDocument);
            Assert.Equal(2, gateway.LastImagePage);
            Assert.Equal(2, gateway.LastImageScale);
        }

        [Fact]
        public async Task A_pdf_page_says_that_remarks_are_drawn_on_it_like_on_xps()
        {
            var (tools, gateway, _) = Create();
            gateway.PageImageResult = new PageImage { Png = new byte[] { 0x89, 1 }, FileName = "чертёж.pdf", Kind = "pdf", Page = 1, Pages = 2, PixelWidth = 1190, PixelHeight = 1684, Scale = 1.5, PageWidth = 793, PageHeight = 1122 };

            var result = await Run(tools, "get_page_image", new JObject { ["id"] = _document.ToString() });

            Assert.False(result.IsError, result.Text);
            var json = JObject.Parse(result.Text);
            Assert.Equal("pdf", (string)json["kind"]);
            Assert.Contains("PDF", (string)json["note"]);
            Assert.Contains("add_remarks", (string)json["note"]);
            Assert.Contains("scale=1.5", (string)json["note"]);
            Assert.DoesNotContain("не рисуются", (string)json["note"]);
        }

        [Theory]
        [InlineData(-1, 1.5)]
        [InlineData(0.1, 0.5)]
        [InlineData(9, 4)]
        public async Task Page_image_scale_defaults_and_is_clamped(double requested, double expected)
        {
            var (tools, gateway, _) = Create();
            var args = new JObject { ["id"] = _document.ToString() };
            if (requested >= 0)
                args["scale"] = requested;

            await Run(tools, "get_page_image", args);

            Assert.Equal(expected, gateway.LastImageScale);
            Assert.Equal(1, gateway.LastImagePage);
        }

        [Fact]
        public async Task Page_image_takes_the_scale_given_as_text_and_never_goes_below_page_one()
        {
            var (tools, gateway, _) = Create();

            await Run(tools, "get_page_image", new JObject { ["id"] = _document.ToString(), ["scale"] = "2.5", ["page"] = -4 });

            Assert.Equal(2.5, gateway.LastImageScale);
            Assert.Equal(1, gateway.LastImagePage);
        }

        [Fact]
        public async Task Page_image_without_a_document_id_is_an_error()
        {
            var (tools, _, _) = Create();

            Assert.NotEmpty(await Fail(tools, "get_page_image", new JObject()));
        }

        [Fact]
        public async Task Page_image_reports_the_scale_the_gateway_really_used()
        {
            var (tools, gateway, _) = Create();
            gateway.PageImageResult = new PageImage { Png = new byte[] { 0x89, 1 }, FileName = "большой.xps", Page = 1, Pages = 1, PixelWidth = 2400, PixelHeight = 1700, Scale = 1.234567, PageWidth = 1944, PageHeight = 1377 };

            var json = await Call(tools, "get_page_image", new JObject { ["id"] = _document.ToString(), ["scale"] = 4 });

            Assert.Equal(1.235, (double)json["scale"], 3);
            Assert.Contains("scale=1.235", (string)json["note"]);
            Assert.Contains("Масштаб уменьшен с 4 до 1.235", (string)json["note"]);
        }

        [Fact]
        public async Task A_rounding_difference_in_the_scale_is_not_reported_as_a_reduction()
        {
            var (tools, gateway, _) = Create();
            gateway.PageImageResult = new PageImage { Png = new byte[] { 0x89, 1 }, FileName = "a.pdf", Kind = "pdf", Page = 1, Pages = 1, PixelWidth = 1190, PixelHeight = 1685, Scale = 1.4995, PageWidth = 793, PageHeight = 1122 };

            var json = await Call(tools, "get_page_image", new JObject { ["id"] = _document.ToString(), ["scale"] = 1.5 });

            Assert.DoesNotContain("уменьшен", (string)json["note"]);
        }

        // ---- чтение замечаний ----

        [Fact]
        public async Task Get_remarks_publishes_a_set_and_passes_the_geometry_flag()
        {
            var (tools, gateway, _) = Create();
            var store = new DataSetStore();

            var json = await Call(tools, "get_remarks", new JObject { ["ids"] = new JArray(_document.ToString(), _other.ToString()), ["geometry"] = true }, store);

            Assert.True(gateway.LastRemarksGeometry);
            Assert.Equal(2, store.Get((string)json["set"]).Rows.Count);
            Assert.Contains("get_remarks:2", gateway.Calls);
        }

        [Fact]
        public async Task Get_remarks_cuts_the_list_at_max_and_says_so()
        {
            var (tools, gateway, _) = Create();
            gateway.RemarksTable = new PilotTable { Columns = new[] { "remarkId", "documentId" } };
            for (var i = 0; i < 5; i++)
                gateway.RemarksTable.Rows.Add(new object[] { Guid.NewGuid().ToString(), _document.ToString() });
            gateway.RemarksTable.Total = 5;
            var store = new DataSetStore();

            var json = await Call(tools, "get_remarks", new JObject { ["ids"] = new JArray(_document.ToString()), ["max"] = 2 }, store);

            Assert.Equal(2, store.Get((string)json["set"]).Rows.Count);
            Assert.Contains("первые 2", json.ToString());
        }

        // ---- рисование замечаний ----

        [Fact]
        public async Task Add_remarks_collects_text_and_shape_items_into_one_request_and_one_card()
        {
            var (tools, gateway, confirm) = Create();
            var args = new JObject
            {
                ["scale"] = 2,
                ["items"] = new JArray
                {
                    new JObject
                    {
                        ["id"] = _document.ToString(), ["comment"] = "Срок не указан", ["find"] = "30 дней", ["page"] = 2, ["occurrence"] = 1,
                        ["style"] = "underline", ["color"] = "blue",
                    },
                    new JObject
                    {
                        ["id"] = _other.ToString(), ["comment"] = "Нет подписи", ["type"] = "doc_note",
                        ["shapes"] = new JArray
                        {
                            new JObject { ["shape"] = "rectangle", ["x"] = 10, ["y"] = 20, ["width"] = 300, ["height"] = 80, ["page"] = 3, ["color"] = "#00FF00", ["strokeWidth"] = 4 },
                            new JObject { ["shape"] = "polyline", ["points"] = "0,0;5,5", ["cloud"] = true },
                            new JObject { ["shape"] = "arrow", ["x"] = "7", ["endEnding"] = "openarrow" },
                        },
                    },
                },
            };

            await Call(tools, "add_remarks", args);

            Assert.Single(confirm.Requests);
            var request = gateway.LastRemarks;
            Assert.Equal(2, request.Scale);
            Assert.Equal(2, request.Items.Count);
            var text = request.Items[0];
            Assert.Equal(_document, text.DocumentId);
            Assert.Equal("30 дней", text.Find);
            Assert.Equal(2, text.Page);
            Assert.Equal(1, text.Occurrence);
            Assert.Equal("underline", text.Style);
            Assert.Equal("blue", text.Color);
            Assert.Empty(text.Shapes);
            var drawn = request.Items[1];
            Assert.Equal("doc_note", drawn.TypeName);
            Assert.Equal(3, drawn.Shapes.Count);
            Assert.Equal(3, drawn.Shapes[0].Page);
            Assert.Equal(4, drawn.Shapes[0].StrokeWidth);
            Assert.Equal(300, drawn.Shapes[0].Width);
            Assert.True(drawn.Shapes[1].Cloud);
            Assert.Equal(7, drawn.Shapes[2].X);
            Assert.Equal("openarrow", drawn.Shapes[2].EndEnding);
        }

        [Fact]
        public async Task Add_remarks_defaults_are_a_highlight_in_red_on_the_default_scale()
        {
            var (tools, gateway, _) = Create();

            await Call(tools, "add_remarks", new JObject { ["items"] = new JArray(new JObject { ["id"] = _document.ToString(), ["find"] = "текст" }) });

            var item = Assert.Single(gateway.LastRemarks.Items);
            Assert.Equal("highlight", item.Style);
            Assert.Equal("red", item.Color);
            Assert.Equal(0, item.Page);
            Assert.Equal(PilotTools.DefaultPageScale, gateway.LastRemarks.Scale);
        }

        [Fact]
        public async Task Add_remarks_passes_the_chosen_file_of_the_document_from_items_and_from_a_set()
        {
            var (tools, gateway, _) = Create();
            await Call(tools, "add_remarks", new JObject { ["items"] = new JArray(new JObject { ["id"] = _document.ToString(), ["find"] = "а", ["file"] = "стих.pdf" }, new JObject { ["id"] = _document.ToString(), ["find"] = "б" }) });

            Assert.Equal("стих.pdf", gateway.LastRemarks.Items[0].File);
            Assert.Null(gateway.LastRemarks.Items[1].File);

            var store = new DataSetStore();
            var set = store.Add(new[] { "id", "find", "file" }, new System.Collections.Generic.List<object[]> { new object[] { _document.ToString(), "в", "стих.xps" } }, "с файлом", out _);
            await Call(tools, "add_remarks", new JObject { ["set"] = set.Id }, store);

            Assert.Equal("стих.xps", Assert.Single(gateway.LastRemarks.Items).File);
        }

        [Fact]
        public async Task Add_remarks_passes_context_from_items_and_from_a_set_column()
        {
            var (tools, gateway, _) = Create();
            await Call(tools, "add_remarks", new JObject { ["items"] = new JArray(new JObject { ["id"] = _document.ToString(), ["find"] = "пажаром", ["context"] = "спаленная пажаром" }) });

            var item = Assert.Single(gateway.LastRemarks.Items);
            Assert.Equal("пажаром", item.Find);
            Assert.Equal("спаленная пажаром", item.Context);

            var store = new DataSetStore();
            var set = store.Add(new[] { "id", "find", "context" }, new System.Collections.Generic.List<object[]> { new object[] { _document.ToString(), "пажаром", "Москва, спаленная пажаром" } }, "с контекстом", out _);
            await Call(tools, "add_remarks", new JObject { ["set"] = set.Id }, store);

            Assert.Equal("Москва, спаленная пажаром", Assert.Single(gateway.LastRemarks.Items).Context);
        }

        [Fact]
        public async Task Add_remarks_refuses_a_context_that_does_not_contain_find()
        {
            var (tools, gateway, confirm) = Create();

            var result = await Run(tools, "add_remarks", new JObject { ["items"] = new JArray(new JObject { ["id"] = _document.ToString(), ["find"] = "пажаром", ["context"] = "совсем другая фраза" }) });

            Assert.True(result.IsError);
            Assert.Contains("context должна содержать find", result.Text);
            Assert.Empty(confirm.Requests);
            Assert.Null(gateway.LastRemarks);
        }

        [Fact]
        public async Task Add_remarks_passes_the_remark_fields_of_each_remark()
        {
            var (tools, gateway, _) = Create();

            await Call(tools, "add_remarks", new JObject
            {
                ["items"] = new JArray(
                    new JObject { ["id"] = _document.ToString(), ["find"] = "а", ["attributes"] = new JObject { ["content"] = "первое", ["gip"] = "Иванов И. И." } },
                    new JObject { ["id"] = _document.ToString(), ["find"] = "б" }),
            });

            Assert.Equal("первое", gateway.LastRemarks.Items[0].Attributes["content"]);
            Assert.Equal("Иванов И. И.", gateway.LastRemarks.Items[0].Attributes["gip"]);
            Assert.Empty(gateway.LastRemarks.Items[1].Attributes);
        }

        [Fact]
        public void Add_remarks_offers_the_fields_of_the_remark_type_per_remark()
        {
            var (tools, _, _) = Create();

            var add = tools.ListTools().Single(t => t.Name == "add_remarks");

            Assert.NotNull(add.InputSchema["properties"]["items"]["items"]["properties"]["attributes"]);
        }

        [Fact]
        public void Add_remarks_asks_for_the_wrong_word_only_and_offers_context()
        {
            var (tools, _, _) = Create();

            var add = tools.ListTools().Single(t => t.Name == "add_remarks");

            Assert.Contains("не предложение", add.InputSchema["properties"]["items"]["items"]["properties"]["find"]["description"].ToString());
            Assert.NotNull(add.InputSchema["properties"]["items"]["items"]["properties"]["context"]);
        }

        [Fact]
        public void Add_remarks_says_it_draws_on_pdf_and_xps_and_nothing_else()
        {
            var (tools, _, _) = Create();

            var description = tools.ListTools().Single(t => t.Name == "add_remarks").Description;

            Assert.Contains("PDF", description);
            Assert.Contains("XPS", description);
            Assert.Contains("doc_text", description);
            Assert.Contains("get_page_image", description);
            Assert.DoesNotContain("только XPS", description);
        }

        [Fact]
        public async Task Add_remarks_scale_is_clamped_like_the_page_image_scale()
        {
            var (tools, gateway, _) = Create();

            await Call(tools, "add_remarks", new JObject { ["scale"] = 12, ["items"] = new JArray(new JObject { ["id"] = _document.ToString(), ["find"] = "а" }) });

            Assert.Equal(PilotTools.MaxPageScale, gateway.LastRemarks.Scale);
        }

        [Fact]
        public async Task Add_remarks_refuses_an_item_with_neither_phrase_nor_shapes_before_asking()
        {
            var (tools, gateway, confirm) = Create();

            var text = await Fail(tools, "add_remarks", new JObject { ["items"] = new JArray(new JObject { ["id"] = _document.ToString(), ["find"] = "есть" }, new JObject { ["id"] = _other.ToString(), ["comment"] = "пусто" }) });

            Assert.Contains("Замечание 2", text);
            Assert.Empty(confirm.Requests);
            Assert.Null(gateway.LastRemarks);
        }

        [Fact]
        public async Task Add_remarks_needs_items_or_a_set_and_a_valid_document_id()
        {
            var (tools, _, confirm) = Create();

            Assert.Contains("items", await Fail(tools, "add_remarks", new JObject()));
            Assert.NotEmpty(await Fail(tools, "add_remarks", new JObject { ["items"] = new JArray() }));
            Assert.NotEmpty(await Fail(tools, "add_remarks", new JObject { ["items"] = new JArray(new JObject { ["id"] = "не guid", ["find"] = "а" }) }));
            Assert.Empty(confirm.Requests);
        }

        [Fact]
        public async Task Add_remarks_refuses_more_than_the_limit_in_one_call()
        {
            var (tools, _, confirm) = Create();
            var items = new JArray(Enumerable.Range(0, 201).Select(i => new JObject { ["id"] = _document.ToString(), ["find"] = "а" + i }));

            var text = await Fail(tools, "add_remarks", new JObject { ["items"] = items });

            Assert.Contains("200", text);
            Assert.Empty(confirm.Requests);
        }

        [Fact]
        public async Task Add_remarks_takes_one_text_remark_per_set_row_and_skips_rows_without_a_phrase()
        {
            var (tools, gateway, _) = Create();
            var store = new DataSetStore();
            var set = store.Add(new[] { "id", "comment", "find", "page", "style", "color", "occurrence" }, new System.Collections.Generic.List<object[]>
            {
                new object[] { _document.ToString(), "Уточнить", "аванс 30%", 2.0, "strikeout", "orange", 1.0 },
                new object[] { _other.ToString(), "Пропустить", "", null, null, null, null },
                new object[] { _other.ToString(), "Проверить", "срок", null, "", "", null },
            }, "замечания", out _);

            await Call(tools, "add_remarks", new JObject { ["set"] = set.Id }, store);

            Assert.Equal(2, gateway.LastRemarks.Items.Count);
            var first = gateway.LastRemarks.Items[0];
            Assert.Equal(_document, first.DocumentId);
            Assert.Equal("Уточнить", first.Comment);
            Assert.Equal(2, first.Page);
            Assert.Equal(1, first.Occurrence);
            Assert.Equal("strikeout", first.Style);
            Assert.Equal("orange", first.Color);
            var second = gateway.LastRemarks.Items[1];
            Assert.Equal("срок", second.Find);
            Assert.Equal("highlight", second.Style);
            Assert.Equal("red", second.Color);
        }

        [Fact]
        public async Task Add_remarks_from_a_set_needs_the_find_column_and_guid_ids()
        {
            var (tools, gateway, _) = Create();
            var store = new DataSetStore();
            var withoutFind = store.Add(new[] { "id", "comment" }, new System.Collections.Generic.List<object[]> { new object[] { _document.ToString(), "а" } }, "без find", out _);
            var badId = store.Add(new[] { "id", "find" }, new System.Collections.Generic.List<object[]> { new object[] { "xyz", "а" } }, "плохой id", out _);

            Assert.Contains("find", await Fail(tools, "add_remarks", new JObject { ["set"] = withoutFind.Id }, store));
            Assert.Contains("xyz", await Fail(tools, "add_remarks", new JObject { ["set"] = badId.Id }, store));
            Assert.Null(gateway.LastRemarks);
        }

        [Fact]
        public async Task Add_remarks_dry_run_shows_the_plan_without_asking()
        {
            var (tools, _, confirm) = Create();

            var json = await Call(tools, "add_remarks", new JObject { ["dryRun"] = true, ["items"] = new JArray(new JObject { ["id"] = _document.ToString(), ["find"] = "а" }) });

            Assert.True((bool)json["dryRun"]);
            Assert.Empty(confirm.Requests);
        }

        [Fact]
        public async Task Add_remarks_is_not_executed_when_the_user_declines()
        {
            var (tools, gateway, confirm) = Create();
            confirm.Decision = ConfirmationDecision.Rejected;

            var result = await Run(tools, "add_remarks", new JObject { ["items"] = new JArray(new JObject { ["id"] = _document.ToString(), ["find"] = "а" }) });

            Assert.True(result.IsError);
            Assert.True(result.IsDeclined);
            Assert.Single(confirm.Requests);
            Assert.DoesNotContain(gateway.Calls, c => c.StartsWith("apply"));
        }

        [Fact]
        public void Shape_and_color_choices_are_listed_in_the_tool_description_for_the_model()
        {
            var (tools, _, _) = Create();

            var add = tools.ListTools().Single(t => t.Name == "add_remarks");

            Assert.Contains("rectangle", add.InputSchema.ToString());
            Assert.Contains("openarrow", add.InputSchema.ToString());
        }
    }
}
