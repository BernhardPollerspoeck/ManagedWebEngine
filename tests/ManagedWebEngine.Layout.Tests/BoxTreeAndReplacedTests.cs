using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

public sealed class BoxTreeTests
{
    [Fact]
    public void Display_none_makes_no_box_and_contents_keeps_the_children()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", BlockStyle with { Display = Display.None });
        var contents = page.Add(page.Body, "div", BlockStyle with { Display = Display.Contents });
        var child = page.Add(contents, "div", BlockStyle);

        var body = page.BuildBoxes().Children[0].Children[0];

        Assert.Equal(child, Assert.Single(body.Children).Node);
    }

    [Fact]
    public void Inline_content_next_to_blocks_is_wrapped_in_anonymous_blocks()
    {
        var page = new LayoutHarness();
        page.AddText(page.Body, "text");
        page.Add(page.Body, "div", BlockStyle);
        page.AddText(page.Body, "\n  ");

        var body = (BlockContainerBox)page.BuildBoxes().Children[0].Children[0];

        Assert.False(body.ChildrenAreInline);
        Assert.Equal(2, body.Children.Count);
        var anonymous = Assert.IsType<BlockContainerBox>(body.Children[0]);
        Assert.Null(anonymous.Node);
        Assert.True(anonymous.ChildrenAreInline);
        Assert.IsType<TextBox>(Assert.Single(anonymous.Children));
    }

    [Fact]
    public void A_block_inside_an_inline_splits_the_inline()
    {
        var page = new LayoutHarness();
        var span = page.Add(page.Body, "span", InlineStyle);
        page.AddText(span, "before");
        var div = page.Add(span, "div", BlockStyle);
        page.AddText(span, "after");

        var body = page.BuildBoxes().Children[0].Children[0];

        Assert.Equal(3, body.Children.Count);
        Assert.Equal(span, Assert.IsType<InlineBox>(Assert.Single(body.Children[0].Children)).Node);
        Assert.Equal(div, body.Children[1].Node);
        Assert.Equal(span, Assert.IsType<InlineBox>(Assert.Single(body.Children[2].Children)).Node);
    }

    [Fact]
    public void Box_types_follow_the_display_value()
    {
        var page = new LayoutHarness();
        var inlineBlock = page.Add(page.Body, "span", InlineBlockStyle);
        page.Add(page.Body, "br", InlineStyle);
        page.Add(page.Body, "img", InlineStyle);
        page.Add(page.Body, "div", BlockStyle with { Display = new Display(DisplayOutside.Block, DisplayInside.Flex, false) });

        var body = page.BuildBoxes().Children[0].Children[0];
        var anonymous = body.Children[0];

        Assert.True(Assert.IsType<BlockContainerBox>(anonymous.Children[0]).EstablishesBfc);
        Assert.Equal(inlineBlock, anonymous.Children[0].Node);
        Assert.IsType<LineBreakBox>(anonymous.Children[1]);
        Assert.IsType<ReplacedBox>(anonymous.Children[2]);
        Assert.IsType<FlexContainerBox>(body.Children[1]);
    }

    [Fact]
    public void List_items_get_markers_of_their_type()
    {
        var page = new LayoutHarness();
        // start="4" reaches layout as the presentational hint counter-reset: list-item 3 (#1237).
        var list = page.Add(page.Body, "ol", BlockStyle with { CounterReset = [new CounterChange("list-item", 3)] });
        list.SetAttribute("start", "4");
        page.Add(list, "li", ListItemStyle with { ListStyleType = ListStyleType.Decimal });
        page.Add(list, "li", ListItemStyle with { ListStyleType = ListStyleType.Decimal });
        page.Add(list, "li", ListItemStyle with { ListStyleType = ListStyleType.Square, ListStylePosition = ListStylePosition.Inside });
        page.Add(list, "li", ListItemStyle with { ListStyleType = ListStyleType.Circle });
        page.Add(list, "li", ListItemStyle with { ListStyleType = ListStyleType.None });

        var items = page.BuildBoxes().Children[0].Children[0].Children[0].Children;

        Assert.Equal("4. ", Assert.IsType<ListMarkerBox>(items[0].Children[0]).Text);
        Assert.Equal("5. ", Assert.IsType<ListMarkerBox>(items[1].Children[0]).Text);
        Assert.Equal("▪ ", Assert.IsType<TextBox>(items[2].Children[0]).Text);
        Assert.Equal("◦ ", Assert.IsType<ListMarkerBox>(items[3].Children[0]).Text);
        Assert.Empty(items[4].Children);
    }

    [Fact]
    public void Every_url_layer_is_resolved_in_layer_order()
    {
        var page = new LayoutHarness();
        Url.TryParse("https://example.test/top.png", null, out var top);
        Url.TryParse("https://example.test/bottom.png", null, out var bottom);
        var id = page.Images.Add(4, 2, new Color(255, 0, 0, 255));
        page.Images.MapUrl(bottom!, id);
        var gradient = new Gradient(GradientKind.Linear, false, [new GradientStop(new Color(0, 0, 0, 255), null)]);
        var layers = new[]
        {
            BackgroundLayer.Initial with { Image = new UrlImage(top!) },
            BackgroundLayer.Initial with { Image = gradient },
            BackgroundLayer.Initial with { Image = new UrlImage(bottom!) },
        };
        var div = page.Add(page.Body, "div", BlockStyle with { BackgroundLayers = layers, Height = Px(10) });

        var fragment = (BoxFragment)page.Layout().BoxOf(div).Fragment;

        // The top image is not loaded and the gradient needs no image: only the bottom layer has one.
        Assert.Equal([null, null, new BackgroundImage(id, new Size(4, 2))], fragment.Background);
    }

    [Fact]
    public void Background_images_are_resolved_through_the_image_lookup()
    {
        var page = new LayoutHarness();
        Url.TryParse("https://example.test/bg.png", null, out var url);
        var id = page.Images.Add(4, 2, new Color(255, 0, 0, 255));
        page.Images.MapUrl(url!, id);
        var div = page.Add(page.Body, "div", BlockStyle with { BackgroundLayers = [BackgroundLayer.Initial with { Image = new UrlImage(url!) }], Height = Px(10) });

        var fragment = (BoxFragment)page.Layout().BoxOf(div).Fragment;

        Assert.Equal(new BackgroundImage(id, new Size(4, 2)), Assert.Single(fragment.Background));
    }

    [Fact]
    public void The_empty_part_after_a_block_inside_an_inline_is_kept_for_its_end_edge()
    {
        var page = new LayoutHarness();
        var span = page.Add(page.Body, "span", InlineStyle with { BorderRightWidth = 3 });
        page.AddText(span, "text");
        page.Add(span, "div", BlockStyle);

        var tree = page.Layout();
        var body = page.BuildBoxes().Children[0].Children[0];

        Assert.Equal(3, body.Children.Count);
        Assert.Equal(span, Assert.IsType<InlineBox>(Assert.Single(body.Children[2].Children)).Node);
        var parts = tree.BoxesOf(span);
        Assert.Equal(2, parts.Count);
        Assert.Equal(3, ((BoxFragment)parts[1].Fragment).Border.Right);
    }

    [Fact]
    public void Before_and_after_boxes_hold_their_string_content()
    {
        var page = new LayoutHarness();
        var quote = page.Element("q", InlineStyle);
        quote.StyleData = new ElementStyle(InlineStyle,
            before: ComputedStyle.InheritFrom(InlineStyle) with { Content = [new ContentString("<")] },
            after: ComputedStyle.InheritFrom(InlineStyle) with { Content = [new ContentString(">")], Display = BlockStyle.Display });
        page.Body.AppendChild(quote);
        page.AddText(quote, "q");

        var body = page.BuildBoxes().Children[0].Children[0];
        var texts = page.Layout().Texts().Select(FragmentQueries.TextOf);

        var before = Assert.IsType<InlineBox>(body.Children[0].Children[0].Children[0]);
        Assert.Null(before.Node);
        Assert.Equal("<", Assert.IsType<TextBox>(Assert.Single(before.Children)).Text);
        Assert.IsType<BlockContainerBox>(body.Children[1]);
        Assert.Equal(["<", "q", ">"], texts);
    }
}

public sealed class ReplacedSizingTests
{
    private static (LayoutHarness Page, Dom.Element Img) Image(ComputedStyle style, int naturalWidth = 200, int naturalHeight = 100)
    {
        var page = new LayoutHarness();
        var img = page.Add(page.Body, "img", style);
        if (naturalWidth > 0)
        {
            page.Images.MapElement(img, page.Images.Add(naturalWidth, naturalHeight, new Color(0, 0, 255, 255)));
        }

        return (page, img);
    }

    [Fact]
    public void Natural_size_without_css_sizes()
    {
        var (page, img) = Image(BlockStyle);

        var fragment = (BoxFragment)page.Layout().BoxOf(img).Fragment;

        Assert.Equal(new Size(200, 100), fragment.Size);
        var image = Assert.IsType<ImageFragment>(Assert.Single(fragment.Children));
        Assert.Equal(new Rect(0, 0, 200, 100), image.ContentRect);
    }

    [Fact]
    public void A_canvas_is_replaced_with_the_size_of_its_attributes_and_its_drawn_bitmap()
    {
        var page = new LayoutHarness();
        var sized = page.Add(page.Body, "canvas", BlockStyle);
        sized.SetAttribute("width", "120");
        sized.SetAttribute("height", " 40px");
        var fallback = page.Add(sized, "div", BlockStyle with { Height = Px(500) });
        var plain = page.Add(page.Body, "canvas", BlockStyle);
        page.Images.MapElement(sized, page.Images.Add(120, 40, new Color(0, 0, 255, 255)));

        var layout = page.Layout();
        var drawn = (BoxFragment)layout.BoxOf(sized).Fragment;

        Assert.Equal(new Size(120, 40), drawn.Size);
        Assert.IsType<ImageFragment>(Assert.Single(drawn.Children));
        Assert.Equal(new Size(300, 150), layout.BoxOf(plain).Fragment.Size);
        Assert.Empty(((BoxFragment)layout.BoxOf(plain).Fragment).Children);
        Assert.Empty(layout.BoxesOf(fallback));
    }

    [Fact]
    public void An_object_with_a_loaded_image_is_replaced_and_one_without_shows_its_fallback()
    {
        // Acid2's eyes (#1483): the outer objects fall back to their children, the innermost one shows its image.
        var page = new LayoutHarness();
        var outer = page.Add(page.Body, "object", BlockStyle);
        var fallback = page.Add(outer, "div", BlockStyle with { Height = Px(30) });
        var inner = page.Add(outer, "object", BlockStyle);
        var hidden = page.Add(inner, "div", BlockStyle with { Height = Px(500) });
        page.Images.MapElement(inner, page.Images.Add(96, 24, new Color(0, 0, 255, 255)));

        var layout = page.Layout();
        var image = (BoxFragment)layout.BoxOf(inner).Fragment;

        Assert.Equal(new Size(96, 24), image.Size);
        Assert.IsType<ImageFragment>(Assert.Single(image.Children));
        Assert.Empty(layout.BoxesOf(hidden));
        Assert.Equal(30, layout.BoxOf(fallback).Fragment.Size.Height);
        Assert.Equal(54, layout.BoxOf(outer).Fragment.Size.Height);
    }

    [Fact]
    public void A_canvas_keeps_its_bitmap_ratio_when_css_sets_only_its_width()
    {
        // The attributes are the canvas's natural size (no hint): width: 240px makes it 240 × 80, as in Chrome.
        var page = new LayoutHarness();
        var canvas = page.Add(page.Body, "canvas", BlockStyle with { Width = Px(240) });
        canvas.SetAttribute("width", "120");
        canvas.SetAttribute("height", "40");

        Assert.Equal(new Size(240, 80), page.Layout().BoxOf(canvas).Fragment.Size);
    }

    [Fact]
    public void A_video_is_sized_by_its_attribute_hints_and_an_author_height_auto_follows_their_ratio()
    {
        // width="320" height="180": the hints width: 320px; height: 180px; aspect-ratio: auto 320 / 180. Without a poster or
        // a frame there is no natural size, so the hint ratio gives the height when the author sets width: 160px; height: auto.
        var page = new LayoutHarness();
        var ratio = new AspectRatio(320f / 180f, true);
        var hinted = page.Add(page.Body, "video", BlockStyle with { Width = Px(320), Height = Px(180), AspectRatio = ratio });
        var styled = page.Add(page.Body, "video", BlockStyle with { Width = Px(160), AspectRatio = ratio });
        foreach (var video in new[] { hinted, styled })
        {
            video.SetAttribute("width", "320");
            video.SetAttribute("height", "180");
        }

        var layout = page.Layout();

        Assert.Equal(new Size(320, 180), layout.BoxOf(hinted).Fragment.Size);
        Assert.Equal(new Size(160, 90), layout.BoxOf(styled).Fragment.Size);
    }

    [Fact]
    public void An_outer_svg_takes_an_authors_width_and_the_height_of_its_attribute()
    {
        // <svg width=24 height=24 style="width:48px">: the presentation attributes give height: 24px, the author width: 48px.
        var page = new LayoutHarness();
        var svg = page.Document.CreateElementNS(Dom.Namespaces.Svg, "svg");
        svg.SetAttribute("width", "24");
        svg.SetAttribute("height", "24");
        svg.StyleData = new ElementStyle(BlockStyle with { Width = Px(48), Height = Px(24) });
        page.Body.AppendChild(svg);

        Assert.Equal(new Size(48, 24), page.Layout().BoxOf(svg).Fragment.Size);
    }

    [Fact]
    public void A_video_is_replaced_with_its_poster_size_or_300_by_150_and_never_renders_its_children()
    {
        var page = new LayoutHarness();
        var withPoster = page.Add(page.Body, "video", BlockStyle with { ObjectFit = ObjectFit.Contain });
        withPoster.SetAttribute("controls", "");
        var fallback = page.Add(withPoster, "div", BlockStyle with { Height = Px(500) });
        var plain = page.Add(page.Body, "video", BlockStyle);
        var audio = page.Add(page.Body, "audio", BlockStyle);
        audio.SetAttribute("controls", "");
        page.Images.MapElement(withPoster, page.Images.Add(160, 90, new Color(0, 0, 255, 255)));

        var layout = page.Layout();
        var video = (BoxFragment)layout.BoxOf(withPoster).Fragment;

        Assert.Equal(new Size(160, 90), video.Size);
        Assert.Collection(video.Children, poster => Assert.IsType<ImageFragment>(poster),
            media => Assert.True(Assert.IsType<MediaFragment>(media) is { HasControls: true, IsVideo: true, ShowsVideo: false, TimeLabel: not null }));
        Assert.Empty(layout.BoxesOf(fallback));
        Assert.Equal(new Size(300, 150), layout.BoxOf(plain).Fragment.Size);
        Assert.Equal(300, layout.BoxOf(audio).Fragment.Size.Width, 3);
        Assert.Equal(54, layout.BoxOf(audio).Fragment.Size.Height, 3);
    }

    [Fact]
    public void The_media_controls_put_play_left_fullscreen_right_and_the_timeline_between_and_hit_test_their_parts()
    {
        var box = new Size(320, 180);
        var parts = MediaControlsLayout.Parts(box, video: true).ToDictionary(p => p.Part, p => p.Rect);

        Assert.Equal(new Rect(0, 140, 320, 40), MediaControlsLayout.Bar(box, video: true));
        Assert.Equal(new Rect(0, 0, 300, 54), MediaControlsLayout.Bar(new Size(300, 54), video: false));
        Assert.True(parts[MediaControlPart.PlayPause].X < parts[MediaControlPart.Timeline].X);
        Assert.True(parts[MediaControlPart.Timeline].X + parts[MediaControlPart.Timeline].Width <= parts[MediaControlPart.Mute].X);
        Assert.True(parts[MediaControlPart.Volume].X < parts[MediaControlPart.Fullscreen].X);
        Assert.DoesNotContain(MediaControlsLayout.Parts(new Size(300, 54), video: false), p => p.Part == MediaControlPart.Fullscreen);
        Assert.Equal(MediaControlPart.PlayPause, MediaControlsLayout.HitTest(box, true, new Point(20, 160)));
        Assert.Null(MediaControlsLayout.HitTest(box, true, new Point(20, 60)));
        Assert.Equal("1:05 / --:--", MediaControlsLayout.TimeText(65.9, double.NaN));
    }

    [Fact]
    public void A_media_notice_sits_above_the_controls_of_a_video_and_in_place_of_the_time_and_timeline_of_an_audio()
    {
        // A video: 8 px in from each side, centred in the 140 px above the 40 px bar.
        Assert.Equal(new Rect(8, 50, 304, 40), MediaControlsLayout.Notice(new Size(320, 180), video: true, lines: 2));
        Assert.Equal(new Rect(8, 58, 304, 24), MediaControlsLayout.Notice(new Size(320, 180), video: true, lines: 1));

        // An audio element: from the time's left edge to the timeline's right edge, between play/pause and mute.
        var audio = new Size(300, 54);
        var parts = MediaControlsLayout.Parts(audio, video: false).ToDictionary(p => p.Part, p => p.Rect);
        var notice = MediaControlsLayout.Notice(audio, video: false, lines: 2);
        Assert.Equal(parts[MediaControlPart.Time].X, notice.X);
        Assert.Equal(parts[MediaControlPart.Timeline].X + parts[MediaControlPart.Timeline].Width, notice.X + notice.Width);
        Assert.True(parts[MediaControlPart.PlayPause].X + parts[MediaControlPart.PlayPause].Width <= notice.X);
        Assert.True(notice.X + notice.Width <= parts[MediaControlPart.Mute].X);
        Assert.Equal(new Rect(notice.X, 7, notice.Width, 40), notice);
    }

    [Fact]
    public void Width_alone_keeps_the_aspect_ratio()
    {
        var (page, img) = Image(BlockStyle with { Width = Px(100) });

        Assert.Equal(new Size(100, 50), page.Layout().BoxOf(img).Fragment.Size);
    }

    [Fact]
    public void Height_alone_keeps_the_aspect_ratio()
    {
        var (page, img) = Image(BlockStyle with { Height = Px(30) });

        Assert.Equal(new Size(60, 30), page.Layout().BoxOf(img).Fragment.Size);
    }

    [Fact]
    public void Layout_does_not_read_the_width_and_height_attributes()
    {
        // The attributes reach layout only as presentational hints of the cascade (#1340); this style has none.
        var (page, img) = Image(BlockStyle);
        img.SetAttribute("width", "50");
        img.SetAttribute("height", "10");

        Assert.Equal(new Size(200, 100), page.Layout().BoxOf(img).Fragment.Size);
    }

    [Fact]
    public void Width_and_height_hints_size_the_image_without_author_css()
    {
        // width="50" height="10": the hints width: 50px; height: 10px; aspect-ratio: auto 50 / 10.
        var (page, img) = Image(BlockStyle with { Width = Px(50), Height = Px(10), AspectRatio = new AspectRatio(5, true) });
        var widthOnly = page.Add(page.Body, "img", BlockStyle with { Width = Px(50) });
        page.Images.MapElement(widthOnly, page.Images.Add(200, 100, new Color(0, 0, 255, 255)));
        var percent = page.Add(page.Body, "img", BlockStyle with { Width = Percent(50) });
        page.Images.MapElement(percent, page.Images.Add(200, 100, new Color(0, 0, 255, 255)));

        var tree = page.Layout(400, 300);

        Assert.Equal(new Size(50, 10), tree.BoxOf(img).Fragment.Size);
        Assert.Equal(new Size(50, 25), tree.BoxOf(widthOnly).Fragment.Size);
        Assert.Equal(new Size(200, 100), tree.BoxOf(percent).Fragment.Size);
    }

    [Theory]
    // The cases of #1340, a 512 × 512 image with width="512" height="512" (or none) in a 250 px wide box; height: auto wins
    // over the height hint, so the height follows the width through the ratio.
    [InlineData("A", 100, 176, true, 176, 176)]
    [InlineData("B", 100, 176, false, 176, 176)]
    [InlineData("C", 0, 0, true, 176, 176)]
    [InlineData("D", 100, 0, true, 250, 250)]
    public void Author_height_auto_keeps_the_ratio_whatever_the_attributes(string name, float percentWidth, float maxWidth, bool attributes, float width, float height)
    {
        var style = BlockStyle with
        {
            Width = percentWidth > 0 ? Percent(percentWidth) : Px(176),
            MaxWidth = maxWidth > 0 ? new MaxSize(maxWidth, LengthKind.Length) : new MaxSize(0, LengthKind.None),
            AspectRatio = attributes ? new AspectRatio(1, true) : default,
        };
        var page = new LayoutHarness();
        var box = page.Add(page.Body, "div", BlockStyle with { Width = Px(250) });
        var img = page.Add(box, "img", style);
        if (attributes)
        {
            img.SetAttribute("width", "512");
            img.SetAttribute("height", "512");
        }

        page.Images.MapElement(img, page.Images.Add(512, 512, new Color(0, 0, 255, 255)));

        Assert.True(new Size(width, height) == page.Layout().BoxOf(img).Fragment.Size, name);
    }

    [Fact]
    public void Attribute_hints_size_a_flex_item_and_a_shrink_to_fit_container_as_in_chrome()
    {
        // A 512 × 512 image with width="200" height="200" in a 100 px flex container stays 200 × 200 (min-width: auto is the
        // smaller of the hinted width and the natural one); with width="200" height="100" a float shrinks to 200 px.
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", BlockStyle with { Display = new(DisplayOutside.Block, DisplayInside.Flex, false), Width = Px(100) });
        var item = page.Add(flex, "img", BlockStyle with { Width = Px(200), Height = Px(200), AspectRatio = new AspectRatio(1, true) });
        var floated = page.Add(page.Body, "div", BlockStyle with { Float = Float.Left });
        var inFloat = page.Add(floated, "img", BlockStyle with { Width = Px(200), Height = Px(100), AspectRatio = new AspectRatio(2, true) });
        var id = page.Images.Add(512, 512, new Color(0, 0, 255, 255));
        page.Images.MapElement(item, id);
        page.Images.MapElement(inFloat, id);

        var tree = page.Layout();

        Assert.Equal(new Size(200, 200), tree.BoxOf(item).Fragment.Size);
        Assert.Equal(new Size(200, 100), tree.BoxOf(inFloat).Fragment.Size);
        Assert.Equal(200, tree.BoxOf(floated).Fragment.Size.Width, 3);
    }

    [Fact]
    public void Before_the_image_loads_the_attributes_ratio_gives_the_height_and_after_it_the_natural_ratio_wins()
    {
        // width="400" height="300" with width: 100%; height: auto: aspect-ratio: auto 400 / 300 stands in until loaded.
        var style = BlockStyle with { Width = Percent(100), AspectRatio = new AspectRatio(400f / 300f, true) };
        var page = new LayoutHarness();
        var box = page.Add(page.Body, "div", BlockStyle with { Width = Px(250) });
        var pending = page.Add(box, "img", style);
        var loaded = page.Add(box, "img", style);
        page.Images.MapElement(loaded, page.Images.Add(200, 100, new Color(0, 0, 255, 255)));

        var tree = page.Layout();

        Assert.Equal(new Size(250, 187.5f), tree.BoxOf(pending).Fragment.Size);
        Assert.Equal(new Size(250, 125), tree.BoxOf(loaded).Fragment.Size);
    }

    [Fact]
    public void Max_width_scales_the_image_down_with_its_ratio()
    {
        var (page, img) = Image(BlockStyle with { MaxWidth = new MaxSize(50, LengthKind.Percentage) }, 1000, 500);

        Assert.Equal(new Size(400, 200), page.Layout().BoxOf(img).Fragment.Size);
    }

    [Fact]
    public void Missing_image_uses_its_attribute_size_or_300_by_150_and_has_no_image_fragment()
    {
        var (page, img) = Image(BlockStyle, 0, 0);
        // width="40" height="30" as their hints.
        var sized = page.Add(page.Body, "img", BlockStyle with { Width = Px(40), Height = Px(30), AspectRatio = new AspectRatio(40f / 30f, true) });
        sized.SetAttribute("width", "40");
        sized.SetAttribute("height", "30");

        var tree = page.Layout();

        Assert.Equal(new Size(300, 150), tree.BoxOf(img).Fragment.Size);
        Assert.Empty(((BoxFragment)tree.BoxOf(img).Fragment).Children);
        Assert.Equal(new Size(40, 30), tree.BoxOf(sized).Fragment.Size);
    }

    [Fact]
    public void Ratio_without_natural_size_fills_the_containing_block_width()
    {
        var page = new LayoutHarness();
        var img = page.Add(page.Body, "img", BlockStyle with { MarginLeft = Px(10), MarginRight = Px(30) });
        page.Images.MapElement(img, page.Images.AddWithoutNaturalSize(2, new Color(0, 0, 255, 255)));

        var fragment = (BoxFragment)page.Layout(400, 300).BoxOf(img).Fragment;

        Assert.Equal(new Size(360, 180), fragment.Size);
        Assert.Equal(new Rect(0, 0, 360, 180), Assert.IsType<ImageFragment>(Assert.Single(fragment.Children)).ContentRect);
    }

    [Fact]
    public void Ratio_without_natural_size_follows_a_given_width_or_height()
    {
        var page = new LayoutHarness();
        var byWidth = page.Add(page.Body, "img", BlockStyle with { Width = Px(100) });
        var byHeight = page.Add(page.Body, "img", BlockStyle with { Height = Px(40) });
        var id = page.Images.AddWithoutNaturalSize(2, new Color(0, 0, 255, 255));
        page.Images.MapElement(byWidth, id);
        page.Images.MapElement(byHeight, id);

        var tree = page.Layout(400, 300);

        Assert.Equal(new Size(100, 50), tree.BoxOf(byWidth).Fragment.Size);
        Assert.Equal(new Size(80, 40), tree.BoxOf(byHeight).Fragment.Size);
    }

    [Fact]
    public void Image_without_natural_size_and_ratio_is_300_by_150()
    {
        var page = new LayoutHarness();
        var img = page.Add(page.Body, "img", BlockStyle);
        page.Images.MapElement(img, page.Images.AddWithoutNaturalSize(null, new Color(0, 0, 255, 255)));

        var fragment = (BoxFragment)page.Layout(400, 300).BoxOf(img).Fragment;

        Assert.Equal(new Size(300, 150), fragment.Size);
        Assert.IsType<ImageFragment>(Assert.Single(fragment.Children));
    }

    [Fact]
    public void Inline_block_shrinks_to_300_px_around_an_image_with_only_a_ratio()
    {
        var page = new LayoutHarness();
        var wrapper = page.Add(page.Body, "span", InlineBlockStyle);
        var img = page.Add(wrapper, "img", BlockStyle);
        page.Images.MapElement(img, page.Images.AddWithoutNaturalSize(2, new Color(0, 0, 255, 255)));

        var tree = page.Layout(800, 300);

        Assert.Equal(new Size(300, 150), tree.BoxOf(img).Fragment.Size);
    }

    [Fact]
    public void Padding_and_borders_surround_the_content_box()
    {
        var (page, img) = Image(BlockStyle with { Width = Px(100), PaddingLeft = new(10, false), BorderTopWidth = 3 });

        var fragment = (BoxFragment)page.Layout().BoxOf(img).Fragment;

        Assert.Equal(new Size(110, 53), fragment.Size);
        var image = Assert.IsType<ImageFragment>(Assert.Single(fragment.Children));
        Assert.Equal(new Point(10, 3), image.Offset);
        Assert.Equal(new Size(100, 50), image.Size);
    }

    [Fact]
    public void An_image_with_padding_and_a_border_paints_its_border_once_around_the_border_box()
    {
        // Acid2's eyes (#1483): the image fragment is the content box, so painting the border there as well drew a second
        // right border over the image's last pixels.
        var (page, img) = Image(InlineStyle with
        {
            PaddingLeft = new(11, false), PaddingRight = new(12, false), BorderRightWidth = 12, BorderRightStyle = BorderStyle.Solid,
            BorderRightColor = new Color(0, 0, 0, 255), BackgroundColor = new Color(255, 255, 0, 255),
        });

        var layout = page.Layout();
        var box = layout.BoxOf(img);
        var list = new Paint.PaintPhase().BuildDisplayList(layout, new Rect(0, 0, 800, 600));

        var border = Assert.Single(list.Items.OfType<ManagedWebEngine.Paint.DrawBorder>());
        Assert.Equal(new Rect(box.X, box.Y, 235, 100), border.Rect);
        Assert.Equal(new Rect(box.X, box.Y, 235, 100), Assert.Single(list.Items.OfType<ManagedWebEngine.Paint.FillRect>(),
            fill => fill.Color == new Color(255, 255, 0, 255)).Rect);
        Assert.Equal(new Rect(box.X + 11, box.Y, 200, 100), Assert.Single(list.Items.OfType<ManagedWebEngine.Paint.DrawImage>()).Destination);
    }

    [Fact]
    public void Object_fit_contain_centres_the_image_in_the_content_box()
    {
        var (page, img) = Image(BlockStyle with { Width = Px(100), Height = Px(100), ObjectFit = ObjectFit.Contain });

        var image = (ImageFragment)((BoxFragment)page.Layout().BoxOf(img).Fragment).Children[0];

        Assert.Equal(new Rect(0, 25, 100, 50), image.ContentRect);
    }

    [Fact]
    public void Block_level_image_is_centred_by_auto_margins()
    {
        var (page, img) = Image(BlockStyle with { MarginLeft = Auto, MarginRight = Auto });

        Assert.Equal(300, page.Layout().BoxOf(img).X);
    }

    [Fact]
    public void Inline_block_shrinks_to_an_image_with_a_percentage_max_width()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle);
        var block = page.Add(p, "span", InlineBlockStyle);
        var img = page.Add(block, "img", InlineStyle with { MaxWidth = new MaxSize(100, LengthKind.Percentage) });
        page.Images.MapElement(img, page.Images.Add(200, 100, new Color(0, 0, 255, 255)));

        var tree = page.Layout();

        Assert.Equal(200, tree.BoxOf(block).Width);
        Assert.Equal(new Size(200, 100), tree.BoxOf(img).Fragment.Size);
    }

    [Fact]
    public void Percentage_width_image_uses_its_natural_width_for_the_max_content_size()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle);
        var block = page.Add(p, "span", InlineBlockStyle);
        var img = page.Add(block, "img", InlineStyle with { Width = Percent(50) });
        page.Images.MapElement(img, page.Images.Add(200, 100, new Color(0, 0, 255, 255)));

        var tree = page.Layout();

        Assert.Equal(200, tree.BoxOf(block).Width);
        Assert.Equal(new Size(100, 50), tree.BoxOf(img).Fragment.Size);
    }

    [Fact]
    public void A_closed_details_element_builds_only_its_summary_and_an_open_one_all_its_children()
    {
        var page = new LayoutHarness();
        var closed = page.Add(page.Body, "details", BlockStyle);
        var summary = page.Add(closed, "summary", BlockStyle);
        page.Add(closed, "p", BlockStyle);
        page.AddText(closed, "loose text");
        var open = page.Add(page.Body, "details", BlockStyle);
        open.SetAttribute("open", "");
        page.Add(open, "summary", BlockStyle);
        page.Add(open, "p", BlockStyle);

        var body = page.BuildBoxes().Children[0].Children[0];

        Assert.Equal(summary, Assert.Single(body.Children[0].Children).Node);
        Assert.Equal(2, body.Children[1].Children.Count(child => child.Node is not null));
    }

    [Fact]
    public void A_details_element_without_summary_builds_a_details_legend_with_a_triangle()
    {
        var page = new LayoutHarness();
        var details = page.Add(page.Body, "details", BlockStyle);
        page.Add(details, "p", BlockStyle);

        var body = page.BuildBoxes().Children[0].Children[0];

        var legend = Assert.Single(body.Children[0].Children);
        Assert.Null(legend.Node);
        Assert.True(legend.Style.Display.ListItem);
        Assert.Equal(ListStyleType.DisclosureClosed, legend.Style.ListStyleType);
        Assert.Contains(legend.Children, child => child is TextBox { Text: "Details" });
    }
}
