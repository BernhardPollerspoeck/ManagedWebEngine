using ManagedWebEngine.Css;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>Shadows are ink overflow: they paint, but never move a box or grow the document (CSS Backgrounds 3, §7.1).</summary>
public sealed class ShadowLayoutTests
{
    private static readonly Color Black = new(0, 0, 0, 255);

    [Fact]
    public void Shadows_change_neither_layout_nor_document_size()
    {
        var plain = Lay(withShadows: false);
        var shadowed = Lay(withShadows: true);

        Assert.Equal(plain.DocumentSize, shadowed.DocumentSize);
        Assert.Equal(
            plain.All().Select(p => (p.X, p.Y, p.Width, p.Height)),
            shadowed.All().Select(p => (p.X, p.Y, p.Width, p.Height)));
    }

    [Fact]
    public void Shadowed_page_paints_box_and_text_shadows()
    {
        var shadowed = Lay(withShadows: true);

        var items = new Paint.PaintPhase().BuildDisplayList(shadowed, new Rect(0, 0, 400, 300)).Items;

        Assert.Single(items.OfType<DrawBoxShadow>());
        Assert.Single(items.OfType<DrawTextShadow>());
    }

    private static FragmentTree Lay(bool withShadows)
    {
        var page = new LayoutHarness();
        var card = BlockStyle with { Width = Px(200), Height = Px(100) };
        var text = InlineStyle;
        if (withShadows)
        {
            // A shadow far outside the viewport on the right and below: the document must not grow to reach it.
            card = card with { BoxShadow = [new Shadow(300, 500, 40, 20, Black, false)] };
            text = text with { TextShadow = [new Shadow(200, 400, 8, 0, Black, false)] };
        }

        var box = page.Add(page.Body, "div", card);
        page.AddText(page.Add(box, "span", text), "shadow");
        return page.Layout(400, 300);
    }
}
