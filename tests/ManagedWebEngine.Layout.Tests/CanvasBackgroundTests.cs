using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>
/// The canvas background (CSS Backgrounds 3, §2.11.2; #1332): the root element's background colour covers the whole
/// viewport, even where the document is shorter, and the root element's box does not paint it a second time.
/// </summary>
public sealed class CanvasBackgroundTests
{
    private static readonly Color White = new(255, 255, 255, 255);

    // A root element with a white background around a 50px high body: far shorter than the 800x600 viewport.
    private static LayoutHarness ShortDocument()
    {
        var harness = new LayoutHarness();
        harness.Html.StyleData = new Css.ElementStyle(BlockStyle with { BackgroundColor = White });
        harness.Add(harness.Body, "div", BlockStyle with { Height = Px(50) });
        return harness;
    }

    [Fact]
    public void The_root_background_colour_fills_the_viewport_once_before_everything_else()
    {
        var list = new PaintPhase().BuildDisplayList(ShortDocument().Layout(), new Rect(0, 0, 800, 600));

        Assert.Equal(new FillRect(new Rect(0, 0, 800, 600), White), list.Items[0]);
        Assert.Single(list.Items.OfType<FillRect>(), fill => fill.Color == White);
    }

    [Fact]
    public void A_printed_page_without_backgrounds_paints_no_canvas_background()
    {
        var list = new PaintPhase().BuildPrintDisplayList(ShortDocument().Layout(), new Rect(0, 0, 800, 600), backgrounds: false);

        Assert.DoesNotContain(list.Items.OfType<FillRect>(), fill => fill.Color == White);
    }
}
