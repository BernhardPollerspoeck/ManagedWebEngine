using ManagedWebEngine.Css;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>Parsing and computing the grid properties (CSS Grid Layout 1, §7 and §8).</summary>
public sealed class GridPropertyTests
{
    private static readonly Url Base = Url.TryParse("https://example.test/", null, out var url) ? url! : throw new InvalidOperationException();

    private static GridTrackSize Px(float value) => new(new GridBreadth(GridBreadthKind.Length, value), new GridBreadth(GridBreadthKind.Length, value));

    private static GridTrackSize Fr(float value) => new(GridBreadth.Auto, new GridBreadth(GridBreadthKind.Flex, value));

    [Fact]
    public void Track_lists_parse_into_sizes_names_and_functions()
    {
        var value = new AngleSharpCssParser().ParseDeclarations("grid-template-columns: [a] 100px repeat(2, minmax(10px, 1fr)) [b]",
            new CssParseOptions(Base, CssOrigin.Author)).Declarations.Single().Value;

        var items = Assert.IsType<CssList>(value).Items;
        Assert.Equal(["a"], Assert.IsType<CssLineNames>(items[0]).Names);
        Assert.Equal(new CssLength(100, LengthUnit.Px), items[1]);
        var repeat = Assert.IsType<CssFunction>(items[2]);
        Assert.Equal("repeat", repeat.Name);
        Assert.Equal(new CssInteger(2), repeat.Arguments[0]);
        var minmax = Assert.IsType<CssFunction>(repeat.Arguments[1]);
        Assert.Equal(new CssLength(10, LengthUnit.Px), minmax.Arguments[0]);
        Assert.Equal(new CssFlex(1), minmax.Arguments[1]);
        Assert.Equal(["b"], Assert.IsType<CssLineNames>(items[3]).Names);
    }

    [Fact]
    public void Display_grid_and_inline_grid()
    {
        Assert.Equal(new Display(DisplayOutside.Block, DisplayInside.Grid, false), StyledDocument.Declarations("display: grid").Display);
        Assert.Equal(new Display(DisplayOutside.Inline, DisplayInside.Grid, false), StyledDocument.Declarations("display: inline-grid").Display);
    }

    [Fact]
    public void Template_columns_compute_lengths_percentages_flex_and_keywords()
    {
        var style = StyledDocument.Declarations("grid-template-columns: 2em 25% 1fr auto min-content max-content minmax(100px, 2fr)");

        var group = Assert.Single(style.GridTemplateColumns.Groups);
        Assert.Equal(
            [
                Px(32),
                new GridTrackSize(new GridBreadth(GridBreadthKind.Percentage, 25), new GridBreadth(GridBreadthKind.Percentage, 25)),
                Fr(1),
                GridTrackSize.Auto,
                new GridTrackSize(new GridBreadth(GridBreadthKind.MinContent, 0), new GridBreadth(GridBreadthKind.MinContent, 0)),
                new GridTrackSize(new GridBreadth(GridBreadthKind.MaxContent, 0), new GridBreadth(GridBreadthKind.MaxContent, 0)),
                new GridTrackSize(new GridBreadth(GridBreadthKind.Length, 100), new GridBreadth(GridBreadthKind.Flex, 2)),
            ],
            group.Tracks);
    }

    [Fact]
    public void Repeat_and_line_names_make_groups()
    {
        var style = StyledDocument.Declarations("grid-template-columns: [full-start] 10px repeat(3, [col] 1fr) [full-end]");

        var groups = style.GridTemplateColumns.Groups;
        Assert.Equal(3, groups.Count);
        Assert.Equal([Px(10)], groups[0].Tracks);
        Assert.Equal(["full-start"], groups[0].LineNames[0]);
        Assert.Equal(GridRepeatKind.Count, groups[1].Kind);
        Assert.Equal(3, groups[1].Count);
        Assert.Equal(["col"], groups[1].LineNames[0]);
        Assert.Empty(groups[2].Tracks);
        Assert.Equal(["full-end"], groups[2].LineNames[0]);
    }

    [Theory]
    [InlineData("auto-fill", GridRepeatKind.AutoFill)]
    [InlineData("auto-fit", GridRepeatKind.AutoFit)]
    public void Auto_repeat_with_fixed_minimum(string keyword, GridRepeatKind kind)
    {
        var style = StyledDocument.Declarations($"grid-template-columns: repeat({keyword}, minmax(200px, 1fr))");

        var group = Assert.Single(style.GridTemplateColumns.Groups);
        Assert.Equal(kind, group.Kind);
        Assert.Equal([new GridTrackSize(new GridBreadth(GridBreadthKind.Length, 200), new GridBreadth(GridBreadthKind.Flex, 1))], group.Tracks);
    }

    [Theory]
    [InlineData("grid-template-columns: repeat(auto-fill, 1fr)")]
    [InlineData("grid-template-columns: repeat(auto-fill, 10px) repeat(auto-fit, 10px)")]
    [InlineData("grid-template-columns: repeat(0, 10px)")]
    [InlineData("grid-template-columns: minmax(1fr, 10px)")]
    [InlineData("grid-template-columns: fit-content(100px)")]
    [InlineData("grid-template-areas: \"a b\" \"a\"")]
    [InlineData("grid-template-areas: \"a b a\"")]
    public void Invalid_values_are_dropped(string declaration)
    {
        var style = StyledDocument.Declarations(declaration);

        Assert.Equal(GridTrackList.None, style.GridTemplateColumns);
        Assert.Null(style.GridTemplateAreas);
    }

    [Fact]
    public void Template_areas_compute_to_rectangles()
    {
        var style = StyledDocument.Declarations("grid-template-areas: \"head head\" \"side main\" \". foot\"");

        var areas = style.GridTemplateAreas!;
        Assert.Equal(3, areas.Rows);
        Assert.Equal(2, areas.Columns);
        Assert.Equal(
            [
                new GridNamedArea("head", 1, 2, 1, 3),
                new GridNamedArea("side", 2, 3, 1, 2),
                new GridNamedArea("main", 2, 3, 2, 3),
                new GridNamedArea("foot", 3, 4, 2, 3),
            ],
            areas.Areas);
    }

    [Fact]
    public void Grid_template_shorthand_sets_rows_columns_and_areas()
    {
        var style = StyledDocument.Declarations("grid-template: \"a a\" 40px \"b c\" 1fr / 100px 1fr");

        Assert.Equal(GridTrackList.Of(Px(40), Fr(1)), style.GridTemplateRows);
        Assert.Equal(GridTrackList.Of(Px(100), Fr(1)), style.GridTemplateColumns);
        Assert.Equal(2, style.GridTemplateAreas!.Areas.Count(a => a.Name is "b" or "c"));
    }

    [Fact]
    public void Grid_shorthand_sets_the_auto_flow_and_resets_the_rest()
    {
        var style = StyledDocument.Declarations("grid-template-rows: 5px; grid: auto-flow dense / 100px 1fr");

        Assert.Equal(GridAutoFlow.RowDense, style.GridAutoFlow);
        Assert.Equal(GridTrackList.Of(Px(100), Fr(1)), style.GridTemplateColumns);
        Assert.Equal(GridTrackList.None, style.GridTemplateRows);
        Assert.Equal(GridTrackList.Auto, style.GridAutoRows);
    }

    [Fact]
    public void Placement_lines_numbers_spans_and_names()
    {
        var style = StyledDocument.Declarations("grid-row: 2 / span 3; grid-column: col 2 / -1");

        Assert.Equal(new GridLine(GridLineKind.Line, 2, null), style.GridRowStart);
        Assert.Equal(new GridLine(GridLineKind.Span, 3, null), style.GridRowEnd);
        Assert.Equal(new GridLine(GridLineKind.Line, 2, "col"), style.GridColumnStart);
        Assert.Equal(new GridLine(GridLineKind.Line, -1, null), style.GridColumnEnd);
    }

    [Fact]
    public void Grid_area_with_a_name_sets_all_four_lines()
    {
        var style = StyledDocument.Declarations("grid-area: main");

        var main = new GridLine(GridLineKind.Line, 0, "main");
        Assert.Equal([main, main, main, main], new[] { style.GridRowStart, style.GridColumnStart, style.GridRowEnd, style.GridColumnEnd });
    }

    [Fact]
    public void Auto_tracks_flow_and_alignment()
    {
        var style = StyledDocument.Declarations(
            "grid-auto-rows: minmax(50px, auto); grid-auto-columns: 1fr 2fr; grid-auto-flow: column dense;" +
            "justify-items: center; justify-self: end; justify-content: space-between");

        Assert.Equal(GridTrackList.Of(new GridTrackSize(new GridBreadth(GridBreadthKind.Length, 50), GridBreadth.Auto)), style.GridAutoRows);
        Assert.Equal(GridTrackList.Of(Fr(1), Fr(2)), style.GridAutoColumns);
        Assert.Equal(GridAutoFlow.ColumnDense, style.GridAutoFlow);
        Assert.Equal(JustifyItems.Center, style.JustifyItems);
        Assert.Equal(JustifySelf.End, style.JustifySelf);
        Assert.Equal(JustifyContent.SpaceBetween, style.JustifyContent);
    }

    [Fact]
    public void Normal_justify_content_stays_normal()
    {
        Assert.Equal(JustifyContent.Normal, ComputedStyle.Initial.JustifyContent);
        Assert.Equal(JustifyContent.Normal, StyledDocument.Declarations("justify-content: start; justify-content: normal").JustifyContent);
        Assert.Equal(JustifyItems.Stretch, StyledDocument.Declarations("justify-items: normal").JustifyItems);
    }

    [Fact]
    public void Children_of_a_grid_container_are_blockified()
    {
        var page = new StyledDocument();
        var grid = page.Add("div", ("id", "g"));
        var span = page.Add(grid, "span");
        page.Style("#g { display: grid }");

        Assert.Equal(new Display(DisplayOutside.Block, DisplayInside.Flow, false), StyledDocument.Of(span).Display);
    }

    [Fact]
    public void Grid_properties_are_not_inherited()
    {
        var page = new StyledDocument();
        var grid = page.Add("div", ("id", "g"));
        var child = page.Add(grid, "div");
        page.Style("#g { grid-template-columns: 1fr 1fr; grid-column: 2; justify-items: center }");

        Assert.Equal(GridTrackList.None, StyledDocument.Of(child).GridTemplateColumns);
        Assert.Equal(default, StyledDocument.Of(child).GridColumnStart);
        Assert.Equal(JustifyItems.Stretch, StyledDocument.Of(child).JustifyItems);
    }
}
