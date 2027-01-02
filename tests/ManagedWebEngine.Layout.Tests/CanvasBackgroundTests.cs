using ManagedWebEngine.Css;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>
/// The canvas background (CSS Backgrounds 3, §2.11.2; #1332): the root element's background colour covers the whole
/// viewport, even where the document is shorter, and the root element's box does not paint it a second time; its
/// background image layers cover the viewport too, tiled from the root element's box (#1606).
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
    public void The_root_background_image_tiles_over_the_whole_viewport_from_the_root_box()
    {
        var harness = new LayoutHarness();
        Url.TryParse("https://example.test/green.png", null, out var url);
        var id = harness.Images.Add(4, 2, new Color(0, 255, 0, 255));
        harness.Images.MapUrl(url!, id);
        harness.Html.StyleData = new ElementStyle(BlockStyle with { BackgroundLayers = [BackgroundLayer.Initial with { Image = new UrlImage(url!) }] });
        harness.Add(harness.Body, "div", BlockStyle with { Height = Px(50) });

        var list = new PaintPhase().BuildDisplayList(harness.Layout(), new Rect(0, 0, 800, 600));

        // The painting area is the viewport, the tile is placed in the root element's box (at its top left).
        var draw = Assert.Single(list.Items.OfType<DrawImageTiled>());
        Assert.Equal(new DrawImageTiled(id, new Rect(0, 0, 800, 600), new Rect(0, 0, 4, 2), TileRepeat.Both), draw);
    }

    [Fact]
    public void The_body_background_colour_and_image_paint_the_canvas_when_the_root_has_none()
    {
        var harness = new LayoutHarness();
        Url.TryParse("https://example.test/green.png", null, out var url);
        var id = harness.Images.Add(4, 2, new Color(0, 255, 0, 255));
        harness.Images.MapUrl(url!, id);
        harness.Body.StyleData = new ElementStyle(BlockStyle with
        {
            BackgroundColor = White, BackgroundLayers = [BackgroundLayer.Initial with { Image = new UrlImage(url!) }],
        });
        harness.Add(harness.Body, "div", BlockStyle with { Height = Px(50) });

        var list = new PaintPhase().BuildDisplayList(harness.Layout(), new Rect(0, 0, 800, 600));

        // The body's colour goes to the canvas too, under its image layers, and its box paints neither again.
        Assert.Equal(new FillRect(new Rect(0, 0, 800, 600), White), list.Items[0]);
        Assert.Equal(new Rect(0, 0, 800, 600), Assert.IsType<DrawImageTiled>(list.Items[1]).Area);
        Assert.Single(list.Items.OfType<FillRect>(), fill => fill.Color == White);
        Assert.Single(list.Items.OfType<DrawImageTiled>());
    }

    [Fact]
    public void A_printed_page_without_backgrounds_paints_no_canvas_background()
    {
        var list = new PaintPhase().BuildPrintDisplayList(ShortDocument().Layout(), new Rect(0, 0, 800, 600), backgrounds: false);

        Assert.DoesNotContain(list.Items.OfType<FillRect>(), fill => fill.Color == White);
    }
}
