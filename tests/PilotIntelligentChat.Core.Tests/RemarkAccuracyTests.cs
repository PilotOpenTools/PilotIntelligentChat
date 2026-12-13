using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Ascon.Pilot.DataClasses.Markups;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;
using PilotIntelligentChat.Core.Pilot;
using PilotIntelligentChat.Markup;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>Точность фигур на странице (доли страницы, предел картинки) и повторные замечания.</summary>
    public sealed class RemarkAccuracyTests
    {
        private const double PageWidthDip = 793.7;
        private const double PageHeightDip = 1122.5;
        private readonly Guid _document = Guid.NewGuid();

        private static RemarkShape Fraction(string shape, double x, double y, double width, double height) =>
            new RemarkShape { Shape = shape, Unit = "fraction", X = x, Y = y, Width = width, Height = height };

        // ---- доли страницы ----

        [Fact]
        public void A_fraction_shape_lands_on_the_same_page_point_whatever_the_picture_scale()
        {
            var shape = Fraction("ellipse", 0.5, 0.25, 0.1, 0.05);

            var small = Assert.IsType<EllipseMarkup>(MarkupBuilder.Build(1, MarkupBuilder.ToPixels(shape, 0.98, PageWidthDip, PageHeightDip), 0.98, PageHeightDip));
            var large = Assert.IsType<EllipseMarkup>(MarkupBuilder.Build(1, MarkupBuilder.ToPixels(shape, 1.5, PageWidthDip, PageHeightDip), 1.5, PageHeightDip));

            Assert.Equal(large.Center.X, small.Center.X, 2);
            Assert.Equal(large.Center.Y, small.Center.Y, 2);
            Assert.Equal(large.RadiusX, small.RadiusX, 2);
            Assert.Equal(large.RadiusY, small.RadiusY, 2);
            Assert.Equal(PageWidthDip * 0.5 * 72 / 96, large.Center.X, 1);             // середина страницы по ширине, в пунктах
            Assert.Equal((PageHeightDip - PageHeightDip * 0.25) * 72 / 96, large.Center.Y, 1); // четверть от верха, ось вверх
            Assert.Equal(PageWidthDip * 0.1 / 2 * 72 / 96, large.RadiusX, 1);
        }

        [Fact]
        public void Fraction_points_are_converted_one_by_one()
        {
            var shape = new RemarkShape { Shape = "polyline", Unit = "fraction", Points = "0.1,0.2; 0.5,0.5" };

            var pixels = MarkupBuilder.ToPixels(shape, 2, PageWidthDip, PageHeightDip);

            var parts = pixels.Points.Split(';').Select(p => p.Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray()).ToArray();
            Assert.Equal(0.1 * PageWidthDip * 2, parts[0][0], 3);
            Assert.Equal(0.2 * PageHeightDip * 2, parts[0][1], 3);
            Assert.Equal(0.5 * PageWidthDip * 2, parts[1][0], 3);
            Assert.Equal("px", pixels.Unit);
        }

        [Fact]
        public void Pixel_shapes_are_left_as_they_are()
        {
            var shape = new RemarkShape { Shape = "rectangle", X = 120, Y = 340, Width = 300, Height = 80 };

            Assert.Same(shape, MarkupBuilder.ToPixels(shape, 1.5, PageWidthDip, PageHeightDip));
        }

        [Fact]
        public void Pixels_given_as_fractions_are_refused_with_an_explanation()
        {
            var shape = Fraction("ellipse", 850, 400, 60, 40);

            var ex = Assert.Throws<ArgumentException>(() => MarkupBuilder.ToPixels(shape, 1.5, PageWidthDip, PageHeightDip));

            Assert.Contains("долей страницы", ex.Message);
            Assert.Contains("850", ex.Message);
        }

        [Fact]
        public void An_unknown_unit_is_refused_and_the_choices_are_named()
        {
            var ex = Assert.Throws<ArgumentException>(() => MarkupBuilder.ToPixels(new RemarkShape { Shape = "ellipse", Unit = "mm" }, 1, PageWidthDip, PageHeightDip));

            Assert.Contains("px", ex.Message);
            Assert.Contains("fraction", ex.Message);
        }

        [Fact]
        public async Task The_tool_reads_the_unit_and_gives_fractions_a_proportional_default_size()
        {
            var gateway = new FakeGateway();
            var tools = new PilotTools(gateway, new FakeConfirmations(), new WriteModeSwitch(WriteMode.ReadWrite));
            var args = new JObject
            {
                ["items"] = new JArray(new JObject
                {
                    ["id"] = _document.ToString(),
                    ["shapes"] = new JArray(
                        new JObject { ["shape"] = "ellipse", ["unit"] = "fraction", ["x"] = 0.4, ["y"] = 0.6 },
                        new JObject { ["shape"] = "ellipse", ["x"] = 400, ["y"] = 600 }),
                }),
            };

            using (DataSetScope.Enter(new DataSetStore()))
                Assert.False((await tools.CallAsync("add_remarks", args, CancellationToken.None)).IsError);

            var shapes = gateway.LastRemarks.Items[0].Shapes;
            Assert.Equal("fraction", shapes[0].Unit);
            Assert.Equal(0.1, shapes[0].Width);
            Assert.Equal(0.05, shapes[0].Height);
            Assert.Equal("px", shapes[1].Unit);
            Assert.Equal(100, shapes[1].Width);
            Assert.Equal(60, shapes[1].Height);
        }

        [Fact]
        public void The_picture_limit_is_what_providers_keep_and_the_shape_unit_is_in_the_tool_description()
        {
            Assert.Equal(1568, PilotTools.MaxPageImageSide);
            var tools = new PilotTools(new FakeGateway(), new FakeConfirmations(), new WriteModeSwitch(WriteMode.ReadWrite));

            var schema = tools.ListTools().Single(t => t.Name == "add_remarks").InputSchema.ToString();

            Assert.Contains("fraction", schema);
        }

        [Fact]
        public async Task The_page_image_answer_offers_fractions_and_names_the_real_limit()
        {
            var gateway = new FakeGateway();
            gateway.PageImageResult = new PageImage { Png = new byte[] { 0x89, 1 }, FileName = "план.xps", Page = 1, Pages = 1, PixelWidth = 1109, PixelHeight = 1568, Scale = 0.98, PageWidth = 1131, PageHeight = 1600 };
            var tools = new PilotTools(gateway, new FakeConfirmations(), new WriteModeSwitch(WriteMode.ReadWrite));

            string note;
            using (DataSetScope.Enter(new DataSetStore()))
            {
                var result = await tools.CallAsync("get_page_image", new JObject { ["id"] = _document.ToString(), ["scale"] = 1.5 }, CancellationToken.None);
                Assert.False(result.IsError, result.Text);
                note = (string)JObject.Parse(result.Text)["note"];
            }

            Assert.Contains("unit=fraction", note);
            Assert.Contains("не больше 1568 px", note);
        }

        // ---- повторные замечания ----

        private static byte[] Packed(long ticks, double x, double y)
        {
            var shape = new RemarkShape { Shape = "ellipse", X = x, Y = y, Width = 80, Height = 50 };
            return MarkupCodec.Pack(ticks, new[] { MarkupBuilder.Build(1, shape, 1.5, PageHeightDip) });
        }

        private static string Sign(byte[] bytes, long ticks, string comment) =>
            MarkupCodec.Signature(bytes, ticks, p => p == 1 ? PageHeightDip : (double?)null, comment);

        [Fact]
        public void The_same_remark_has_the_same_signature_whatever_the_time_it_was_packed()
        {
            const long ticks = 639000000000000000;

            Assert.Equal(Sign(Packed(ticks, 300, 400), ticks, "Опечатка"), Sign(Packed(ticks, 300, 400), ticks, "  Опечатка  "));
            Assert.Equal(Sign(Packed(ticks, 300, 400), ticks, "Две  слова\nтут"), Sign(Packed(ticks, 300, 400), ticks, "Две слова тут"));
        }

        [Fact]
        public void Another_text_or_another_place_is_another_remark()
        {
            const long ticks = 639000000000000000;
            var basis = Sign(Packed(ticks, 300, 400), ticks, "Опечатка");

            Assert.NotEqual(basis, Sign(Packed(ticks, 300, 400), ticks, "Другая опечатка"));
            Assert.NotEqual(basis, Sign(Packed(ticks, 300, 460), ticks, "Опечатка"));
            Assert.NotEqual(basis, Sign(Packed(ticks, 300, 400), ticks, null));
        }

        [Fact]
        public void A_text_highlight_of_the_same_word_is_a_repeat_and_another_word_is_not()
        {
            const long ticks = 639000000000000000;
            byte[] Highlight(double x) => MarkupCodec.Pack(ticks, new[] { MarkupBuilder.TextDecoration(1, 1, x, 200, 60, 24, "highlight", "red", PageHeightDip) });

            Assert.Equal(Sign(Highlight(100), ticks, "пажаром"), Sign(Highlight(100), ticks, "пажаром"));
            Assert.NotEqual(Sign(Highlight(100), ticks, "пажаром"), Sign(Highlight(220), ticks, "пажаром"));
        }

        [Fact]
        public async Task A_plan_with_nothing_new_is_answered_without_a_card()
        {
            var gateway = new FakeGateway { RemarksNothingToDo = "Такие замечания уже есть у документа (3): ничего не добавлено." };
            var confirm = new FakeConfirmations();
            var tools = new PilotTools(gateway, confirm, new WriteModeSwitch(WriteMode.ReadWrite));

            JObject json;
            using (DataSetScope.Enter(new DataSetStore()))
            {
                var result = await tools.CallAsync("add_remarks", new JObject { ["items"] = new JArray(new JObject { ["id"] = _document.ToString(), ["find"] = "а" }) }, CancellationToken.None);
                Assert.False(result.IsError, result.Text);
                json = JObject.Parse(result.Text);
            }

            Assert.Empty(confirm.Requests);
            Assert.False((bool)json["applied"]);
            Assert.True((bool)json["nothingToDo"]);
            Assert.Contains("уже есть", (string)json["message"]);
            Assert.DoesNotContain(gateway.Calls, c => c.StartsWith("apply"));
        }
    }
}
