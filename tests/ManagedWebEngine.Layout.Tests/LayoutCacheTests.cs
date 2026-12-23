using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;
using ManagedWebEngine.Text.Unicode;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>
/// The layout cache (#1479): a kept box laid out again under the same constraints gets its last result, so after a change
/// deep in the tree only the changed subtree and its ancestors are laid out again; the result is the one a full layout gives.
/// </summary>
public sealed class LayoutCacheTests
{
    private static readonly ComputedStyle Flex = BlockStyle with { Display = new Display(DisplayOutside.Block, DisplayInside.Flex, false) };

    [Fact]
    public void A_text_change_deep_in_the_tree_lays_out_only_its_ancestors_and_its_paragraph()
    {
        var page = new LayoutHarness();
        var texts = new List<Dom.Text>();
        var sections = new List<Element>();
        for (var i = 0; i < 5; i++)
        {
            var section = page.Add(page.Body, "section", BlockStyle);
            sections.Add(section);
            var div = page.Add(section, "div", BlockStyle);
            for (var j = 0; j < 10; j++)
            {
                texts.Add(page.AddText(page.Add(div, "p", BlockStyle), $"paragraph {i} {j} with some words"));
            }
        }

        var engine = new LayoutEngine(page.Services()) { LaidOut = [] };
        engine.Layout(page.Document, Environment());
        // The initial containing block, html, body, 5 sections, 5 divs and 50 paragraphs.
        Assert.Equal(63, engine.LaidOut.Count);

        texts[23].Data = "changed, and long enough now to take more than one line in its paragraph of the page " + new string('x', 40);
        engine.LaidOut.Clear();
        var tree = engine.Layout(page.Document, Environment());

        var paragraph = texts[23].ParentNode!;
        Node?[] expected = [page.Document, page.Html, page.Body, sections[2], paragraph.ParentNode, paragraph];
        Assert.Equal(expected, engine.LaidOut.Select(box => box.Node));
        Assert.Equal(Geometry(FullLayout(page)), Geometry(tree));
    }

    [Fact]
    public void Nothing_changed_lays_out_only_the_initial_containing_block()
    {
        var page = new LayoutHarness();
        page.AddText(page.Add(page.Body, "p", BlockStyle), "text");
        var engine = new LayoutEngine(page.Services()) { LaidOut = [] };
        var first = engine.Layout(page.Document, Environment());
        engine.LaidOut.Clear();

        var second = engine.Layout(page.Document, Environment());

        Assert.Equal([page.Document], engine.LaidOut.Select(box => box.Node));
        Assert.Equal(Geometry(first), Geometry(second));
    }

    [Fact]
    public void Another_viewport_lays_out_every_box_again()
    {
        var page = new LayoutHarness();
        page.AddText(page.Add(page.Body, "p", BlockStyle), "text");
        var engine = new LayoutEngine(page.Services()) { LaidOut = [] };
        engine.Layout(page.Document, Environment());
        engine.LaidOut.Clear();

        var tree = engine.Layout(page.Document, Environment(400));

        Assert.Equal(4, engine.LaidOut.Count);
        Assert.Equal(400, tree.BoxOf(page.Body).Width);
    }

    [Fact]
    public void Changed_web_fonts_lay_out_every_box_again()
    {
        var page = new LayoutHarness();
        page.AddText(page.Add(page.Body, "p", BlockStyle), "text");
        var fonts = new FixedAdvanceFontSystem().CreatePageFonts();
        var engine = new LayoutEngine(new LayoutServices(fonts, new FixedAdvanceShaper(fonts), new SpaceLineBreaker(), page.Images, Contexts())
        {
            BidiResolver = new UnicodeBidiResolver(),
        }) { LaidOut = [] };
        engine.Layout(page.Document, Environment());
        engine.LaidOut.Clear();

        fonts.Clear();
        engine.Layout(page.Document, Environment());

        Assert.Equal(4, engine.LaidOut.Count);
    }

    [Fact]
    public void A_paragraph_next_to_a_float_changes_as_in_a_full_layout()
    {
        var page = new LayoutHarness();
        var floated = page.Add(page.Body, "div", BlockStyle with { Float = Float.Left, Width = Px(200), Height = Px(300) });
        page.AddText(floated, "float");
        var texts = new List<Dom.Text>();
        for (var i = 0; i < 6; i++)
        {
            texts.Add(page.AddText(page.Add(page.Body, "p", BlockStyle), $"paragraph {i} beside the float with words"));
        }

        var engine = new LayoutEngine(page.Services());
        engine.Layout(page.Document, Environment());
        texts[1].Data = string.Join(' ', Enumerable.Repeat("longer", 60));
        var tree = engine.Layout(page.Document, Environment());

        Assert.Equal(Geometry(FullLayout(page)), Geometry(tree));
    }

    [Fact]
    public void A_changed_flex_item_lays_out_its_container_again_and_keeps_the_other_containers()
    {
        var page = new LayoutHarness();
        var items = new List<Dom.Text>();
        var containers = new List<Element>();
        for (var i = 0; i < 4; i++)
        {
            var container = page.Add(page.Body, "div", Flex);
            containers.Add(container);
            for (var j = 0; j < 3; j++)
            {
                items.Add(page.AddText(page.Add(container, "div", BlockStyle), $"item {i} {j}"));
            }
        }

        var engine = new LayoutEngine(page.Services()) { LaidOut = [] };
        engine.Layout(page.Document, Environment());
        engine.LaidOut.Clear();

        items[7].Data = "a much longer item text than before";
        var tree = engine.Layout(page.Document, Environment());

        var laidOut = engine.LaidOut.Select(box => box.Node).Distinct().ToList();
        Assert.Contains(containers[2], laidOut);
        Assert.Contains(items[7].ParentNode, laidOut);
        Assert.DoesNotContain(containers[1], laidOut);
        Assert.DoesNotContain(items[6].ParentNode, laidOut);
        Assert.Equal(Geometry(FullLayout(page)), Geometry(tree));
    }

    private static LayoutEnvironment Environment(float width = 800) => new(new Size(width, 600), 1);

    // A layout without kept boxes, so without cached results.
    private static FragmentTree FullLayout(LayoutHarness page)
    {
        Forget(page.Document);
        return new LayoutEngine(page.Services()).Layout(page.Document, Environment());

        static void Forget(Node node)
        {
            node.LayoutData = null;
            foreach (var child in node.ChildNodes)
            {
                Forget(child);
            }
        }
    }

    private static List<string> Geometry(FragmentTree tree) =>
        [.. tree.All().Select(p => $"{p.Fragment.GetType().Name} {p.Fragment.Node?.NodeName} {p.X} {p.Y} {p.Width} {p.Height}")];
}
