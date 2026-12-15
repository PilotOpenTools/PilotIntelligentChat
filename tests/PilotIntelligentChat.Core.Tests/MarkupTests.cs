using System;
using System.Linq;
using Ascon.Pilot.DataClasses.Markups;
using PilotIntelligentChat.Core.Pilot;
using PilotIntelligentChat.Markup;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>Правила формата замечаний клиента Pilot 26.20: единицы, ось Y, знак высоты, цвета, упаковка.</summary>
    public sealed class MarkupTests
    {
        private const double PageHeightDip = 1000;
        private const double Scale = 1.5;

        private static RemarkShape Shape(string kind, double x = 0, double y = 0, double w = 100, double h = 60) =>
            new RemarkShape { Shape = kind, X = x, Y = y, Width = w, Height = h };

        [Fact]
        public void A_rectangle_is_stored_with_the_top_edge_and_a_negative_height_in_points()
        {
            // 300x75 px при масштабе 1.5 = 200x50 DIP = 150x37.5 pt; верх на 200 px = 133.33 DIP от верха страницы
            var markup = Assert.IsType<RectangleMarkup>(MarkupBuilder.Build(7, Shape("rectangle", 150, 300, 300, 75), Scale, PageHeightDip));

            Assert.Equal(7, markup.Id);
            Assert.Equal(1, markup.Page);
            Assert.Equal(150 / Scale * 0.75, markup.Bounds.X, 3);
            Assert.Equal((PageHeightDip - 300 / Scale) * 0.75, markup.Bounds.Y, 3);
            Assert.Equal(300 / Scale * 0.75, markup.Bounds.Width, 3);
            Assert.True(markup.Bounds.Height < 0);
            Assert.Equal(-75 / Scale * 0.75, markup.Bounds.Height, 3);
        }

        [Fact]
        public void An_ellipse_is_given_by_its_bounding_box_and_stored_by_centre_and_radii()
        {
            var markup = Assert.IsType<EllipseMarkup>(MarkupBuilder.Build(1, Shape("ellipse", 150, 300, 90, 60), Scale, PageHeightDip));

            Assert.Equal(90 / Scale * 0.75 / 2, markup.RadiusX, 3);
            Assert.Equal(60 / Scale * 0.75 / 2, markup.RadiusY, 3);
        }

        [Fact]
        public void An_arrow_points_with_its_head_at_x_y_and_the_tail_at_plus_width_height()
        {
            var markup = Assert.IsType<LineMarkup>(MarkupBuilder.Build(1, Shape("arrow", 150, 300, 90, 60), Scale, PageHeightDip));

            // остриё в (x, y): это конец линии с открытой стрелкой
            Assert.Equal(150 / Scale * 0.75, markup.End.X, 3);
            Assert.Equal((PageHeightDip - 300 / Scale) * 0.75, markup.End.Y, 3);
            Assert.Equal((150 + 90) / Scale * 0.75, markup.Start.X, 3);
            Assert.Equal(MarkupLineEndings.OpenArrow, markup.EndEnding);
            Assert.Equal(MarkupLineEndings.None, markup.StartEnding);
        }

        [Fact]
        public void A_polygon_takes_its_vertices_from_the_points_string()
        {
            var shape = Shape("polygon");
            shape.Points = "0,0; 150,0; 150,150";

            var markup = Assert.IsType<PolygonMarkup>(MarkupBuilder.Build(1, shape, Scale, PageHeightDip));

            Assert.Equal(3, markup.Points.Count());
            Assert.Equal(150 / Scale * 0.75, markup.Points.ElementAt(1).X, 3);
        }

        [Theory]
        [InlineData("polygon", "0,0;10,10")]
        [InlineData("polyline", "5,5")]
        [InlineData("ink", "")]
        public void Too_few_points_are_refused_with_the_needed_count(string kind, string points)
        {
            var shape = Shape(kind);
            shape.Points = points;

            var ex = Assert.Throws<ArgumentException>(() => MarkupBuilder.Build(1, shape, Scale, PageHeightDip));

            Assert.Contains("минимум", ex.Message);
        }

        [Fact]
        public void A_point_that_cannot_be_parsed_is_named_in_the_error()
        {
            var shape = Shape("polyline");
            shape.Points = "1,2;три,четыре";

            var ex = Assert.Throws<ArgumentException>(() => MarkupBuilder.Build(1, shape, Scale, PageHeightDip));

            Assert.Contains("три,четыре", ex.Message);
        }

        [Fact]
        public void Bad_shapes_are_refused_before_anything_is_built()
        {
            Assert.Throws<ArgumentException>(() => MarkupBuilder.Build(1, Shape("spiral"), Scale, PageHeightDip));
            Assert.Throws<ArgumentException>(() => MarkupBuilder.Build(1, Shape("rectangle", w: 0), Scale, PageHeightDip));
            Assert.Throws<ArgumentException>(() => MarkupBuilder.Build(1, Shape("rectangle", x: double.NaN), Scale, PageHeightDip));
            Assert.Throws<ArgumentException>(() => MarkupBuilder.Build(1, new RemarkShape { Shape = "rectangle", Page = 0 }, Scale, PageHeightDip));
            Assert.Throws<ArgumentException>(() => MarkupBuilder.Build(1, new RemarkShape { Shape = "rectangle", StrokeWidth = 0 }, Scale, PageHeightDip));
            Assert.Throws<ArgumentException>(() => MarkupBuilder.Build(1, new RemarkShape { Shape = "rectangle", Cloud = true }, Scale, PageHeightDip));
            Assert.Throws<ArgumentException>(() => MarkupBuilder.Build(1, new RemarkShape { Shape = "rectangle", EndEnding = "openarrow" }, Scale, PageHeightDip));
            Assert.Throws<ArgumentException>(() => MarkupBuilder.Build(1, new RemarkShape { Shape = "arrow", EndEnding = "diamond" }, Scale, PageHeightDip));
        }

        [Fact]
        public void Text_decoration_is_a_quad_listed_top_left_top_right_bottom_right_bottom_left()
        {
            var markup = Assert.IsType<TextDecorationMarkup>(MarkupBuilder.TextDecoration(3, 2, 100, 200, 80, 20, "highlight", "yellow", PageHeightDip));

            Assert.Equal(2, markup.Page);
            Assert.Equal(MarkupTextDecorationKind.Highlight, markup.Kind);
            Assert.Equal(4, markup.QuadPoints.Length);
            Assert.Equal(100 * 0.75, markup.QuadPoints[0].X, 3);
            Assert.Equal((PageHeightDip - 200) * 0.75, markup.QuadPoints[0].Y, 3);
            Assert.Equal(180 * 0.75, markup.QuadPoints[1].X, 3);
            Assert.Equal((PageHeightDip - 220) * 0.75, markup.QuadPoints[2].Y, 3);
            Assert.Equal(100 * 0.75, markup.QuadPoints[3].X, 3);
        }

        [Fact]
        public void Squiggly_is_not_offered_because_the_client_cannot_show_it()
        {
            Assert.DoesNotContain("squiggly", MarkupBuilder.TextDecorationKinds.Keys);
            var ex = Assert.Throws<ArgumentException>(() => MarkupBuilder.TextDecoration(1, 1, 0, 0, 10, 10, "squiggly", "red", PageHeightDip));
            Assert.Contains("highlight", ex.Message);
        }

        [Theory]
        [InlineData("red", 0xFF0000)]
        [InlineData("Blue", 0x0000FF)]
        [InlineData("#00ff00", 0x00FF00)]
        public void Opaque_colours_are_stored_as_plain_rgb(string text, int expected) =>
            Assert.Equal(expected, MarkupBuilder.ParseColor(text));

        [Fact]
        public void Black_is_stored_with_alpha_because_zero_means_transparent_to_the_client()
        {
            Assert.Equal(unchecked((int)0xFF000000), MarkupBuilder.ParseColor("black"));
            Assert.Equal(unchecked((int)0xFF000000), MarkupBuilder.ParseColor("#000000"));
            Assert.Equal(0, MarkupBuilder.ParseColor("#00000000"));
        }

        [Fact]
        public void Half_transparent_colours_keep_their_alpha_and_unknown_names_list_the_choices()
        {
            Assert.Equal(unchecked((int)0x80FF0000), MarkupBuilder.ParseColor("#80FF0000"));
            var ex = Assert.Throws<ArgumentException>(() => MarkupBuilder.ParseColor("зелёненький"));
            Assert.Contains("red", ex.Message);
        }

        [Theory]
        [InlineData(0xFF0000, "#FF0000")]
        [InlineData(0, "transparent")]
        public void Colours_are_shown_back_in_text(int value, string expected) =>
            Assert.Equal(expected, MarkupBuilder.FormatColor(value));

        [Theory]
        [InlineData("yellow", "#FFFF00 (yellow)")]
        [InlineData("Orange", "#FF8C00 (orange)")]
        [InlineData("black", "#000000 (black)")]
        [InlineData("#ff0000", "#FF0000")]
        [InlineData("#FF000000", "#000000")]
        [InlineData("#80FF8800", "#80FF8800")]
        [InlineData("#00FF0000", "transparent")]
        public void The_card_gets_the_code_of_the_colour_and_the_name_when_there_was_one(string text, string expected) =>
            Assert.Equal(expected, MarkupBuilder.DescribeColor(text));

        [Fact]
        public void The_colour_for_the_card_is_the_one_that_is_stored()
        {
            // Образец в карточке и цвет в замечании берутся из одного разбора: «какой код показали, такой и запишется».
            foreach (var text in new[] { "red", "green", "blue", "yellow", "orange", "purple", "pink", "black", "white", "gray", "cyan", "magenta", "#12AB34", "#80123456" })
            {
                var shown = MarkupBuilder.DescribeColor(text);
                var code = shown.Split(' ')[0];
                Assert.Equal(MarkupBuilder.ParseColor(text), MarkupBuilder.ParseColor(code));
            }
        }

        [Fact]
        public void An_unknown_colour_name_is_an_error_before_any_card()
        {
            var ex = Assert.Throws<ArgumentException>(() => MarkupBuilder.DescribeColor("зелёненький"));
            Assert.Contains("red", ex.Message);
        }

        // ---- упаковка и разбор ----

        [Fact]
        public void Packed_markups_describe_themselves_back_in_page_units()
        {
            var rectangle = MarkupBuilder.Build(1, Shape("rectangle", 150, 300, 300, 75), Scale, PageHeightDip);
            var highlight = MarkupBuilder.TextDecoration(2, 1, 100, 200, 80, 20, "highlight", "yellow", PageHeightDip);
            var bytes = MarkupCodec.Pack(638000000000000000L, new[] { rectangle, highlight });

            var description = MarkupCodec.Describe(bytes, 638000000000000000L, page => PageHeightDip);

            Assert.True(description.IsCurrent);
            Assert.Equal(2, description.Shapes.Count);
            var rect = description.Shapes[0];
            Assert.Equal(1, rect.Page);
            Assert.Equal(150 / Scale, rect.X.Value, 2);
            Assert.Equal(300 / Scale, rect.Y.Value, 2);
            Assert.Equal(300 / Scale, rect.Width.Value, 2);
            Assert.Equal(75 / Scale, rect.Height.Value, 2);
            Assert.Equal("#FF0000", rect.Color);
            var text = description.Shapes[1];
            Assert.Equal(100, text.X.Value, 2);
            Assert.Equal(200, text.Y.Value, 2);
            Assert.Equal(80, text.Width.Value, 2);
            Assert.Equal(20, text.Height.Value, 2);
        }

        [Fact]
        public void Markup_of_another_file_version_is_still_read_but_marked_as_not_current()
        {
            var bytes = MarkupCodec.Pack(100, new[] { MarkupBuilder.Build(1, Shape("rectangle"), Scale, PageHeightDip) });

            var description = MarkupCodec.Describe(bytes, 200, null);

            Assert.False(description.IsCurrent);
            Assert.Single(description.Shapes);
            Assert.Null(description.Shapes[0].X);
        }

        [Fact]
        public void Unreadable_bytes_throw_so_the_caller_can_report_them()
        {
            Assert.ThrowsAny<Exception>(() => MarkupCodec.Describe(new byte[] { 1, 2, 3 }, 1, null));
        }

        [Fact]
        public void A_page_height_that_is_unknown_leaves_the_bounds_empty()
        {
            var bytes = MarkupCodec.Pack(5, new[] { MarkupBuilder.Build(1, Shape("ellipse"), Scale, PageHeightDip) });

            var shape = MarkupCodec.Describe(bytes, 5, page => (double?)null).Shapes.Single();

            Assert.Null(shape.Width);
            Assert.Equal(1, shape.Page);
        }
    }
}
