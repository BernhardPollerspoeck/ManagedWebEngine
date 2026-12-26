using ManagedWebEngine.Compositor;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Core.Tests;

/// <summary>The inspector messages (F12) against the real parser, style engine, layout and paint backend.</summary>
public sealed class InspectorTests : IAsyncDisposable
{
    private static readonly PageId Page = new(1);
    private const int Width = 400;
    private const int Height = 300;

    private const string StyledPage = """
        <!DOCTYPE html>
        <html><head><title>Lines count in the document</title>
        <style>
        body { margin: 0 }
        p.note { color: red; font-size: 20px }
        #x { color: blue }
        div { margin: 10px; padding: 5px; border: 2px solid black; width: 100px; height: 20px }
        a { display: block }
        </style></head><body>
          <p id="x" class="note" style="margin-top: 4px">Hello</p>
          <div id="box"></div>
          <a href="https://example.test/">link</a>
        </body></html>
        """;

    private IEngineConnection? _connection;
    private IAsyncEnumerator<EngineMessage>? _messages;
    private long _requestId;

    // The page file of a test with scripts (file: URL), deleted at the end.
    private string? _pageFile;

    [Fact]
    public async Task Dom_children_come_one_level_at_a_time_with_node_ids_and_attributes()
    {
        await OpenAsync(StyledPage);

        var top = await RequestAsync<DomChildren>(id => new GetDomChildren(Page, id, 0));
        Assert.Equal([DomNodeKind.DocumentType, DomNodeKind.Element], top.Children.Select(c => c.Kind));
        Assert.Equal("html", top.Children[1].Name);
        Assert.Equal(2, top.Children[1].ChildCount);

        var html = await RequestAsync<DomChildren>(id => new GetDomChildren(Page, id, top.Children[1].NodeId));
        Assert.Equal(["head", "body"], html.Children.Select(c => c.Name));

        // White-space-only text between the elements is left out.
        var body = await RequestAsync<DomChildren>(id => new GetDomChildren(Page, id, html.Children[1].NodeId));
        Assert.Equal(["p", "div", "a"], body.Children.Select(c => c.Name));
        var p = body.Children[0];
        Assert.Equal(
            [new DomAttribute(p.NodeId, "id", "x"), new DomAttribute(p.NodeId, "class", "note"), new DomAttribute(p.NodeId, "style", "margin-top: 4px")],
            body.Attributes.Where(a => a.NodeId == p.NodeId));

        var text = await RequestAsync<DomChildren>(id => new GetDomChildren(Page, id, p.NodeId));
        Assert.Equal(new DomNode(text.Children[0].NodeId, DomNodeKind.Text, "#text", "Hello", 0), Assert.Single(text.Children));
    }

    [Fact]
    public async Task Node_styles_list_the_matched_rules_by_precedence_with_overridden_declarations_and_the_computed_style()
    {
        await OpenAsync(StyledPage);
        var p = await FindAsync("body", "p");

        var styles = await RequestAsync<NodeStyles>(id => new GetNodeStyles(Page, id, p.NodeId));

        Assert.True(styles.Found);
        Assert.Equal(new MatchedCssRule("element.style", "data:", 0, CssRuleOrigin.StyleAttribute) with { Source = styles.Rules[0].Source },
            styles.Rules[0]);
        // The lines count in the document, not in the style element's text.
        Assert.Equal(("#x", 6, CssRuleOrigin.Author), (styles.Rules[1].Selector, styles.Rules[1].Line, styles.Rules[1].Origin));
        Assert.Equal(("p.note", 5, CssRuleOrigin.Author), (styles.Rules[2].Selector, styles.Rules[2].Line, styles.Rules[2].Origin));
        Assert.Contains(styles.Rules.Skip(3), r => r.Origin == CssRuleOrigin.UserAgent && r.Source == "user agent");

        Assert.Contains(new CssDeclarationEntry(1, "color", "rgb(0, 0, 255)", false, false), styles.Declarations);
        Assert.Contains(new CssDeclarationEntry(2, "color", "rgb(255, 0, 0)", false, true), styles.Declarations);
        Assert.Contains(new CssDeclarationEntry(2, "font-size", "20px", false, false), styles.Declarations);
        Assert.Contains(new CssDeclarationEntry(0, "margin-top", "4px", false, false), styles.Declarations);

        Assert.Contains(new ComputedCssProperty("color", "rgb(0, 0, 255)"), styles.Computed);
        Assert.Contains(new ComputedCssProperty("font-size", "20px"), styles.Computed);
        Assert.Contains(new ComputedCssProperty("margin-top", "4px"), styles.Computed);
        Assert.Equal(styles.Computed.Select(c => c.Name).Order(StringComparer.Ordinal), styles.Computed.Select(c => c.Name));
    }

    [Fact]
    public async Task Unknown_nodes_have_no_styles_and_no_box_model()
    {
        await OpenAsync(StyledPage);

        Assert.False((await RequestAsync<NodeStyles>(id => new GetNodeStyles(Page, id, long.MaxValue))).Found);
        Assert.False((await RequestAsync<NodeBoxModel>(id => new GetBoxModel(Page, id, long.MaxValue))).Found);
    }

    [Fact]
    public async Task Box_model_has_the_margin_border_padding_and_content_boxes_in_document_px()
    {
        await OpenAsync(StyledPage);
        var div = await FindAsync("body", "div");

        var box = await RequestAsync<NodeBoxModel>(id => new GetBoxModel(Page, id, div.NodeId));

        Assert.True(box.Found);
        Assert.Equal(new BoxRect(box.Border.X + 2, box.Border.Y + 2, 110, 30), box.Padding);
        Assert.Equal(new BoxRect(box.Border.X + 7, box.Border.Y + 7, 100, 20), box.Content);
        Assert.Equal((114f, 34f), (box.Border.Width, box.Border.Height));
        Assert.Equal(new BoxRect(box.Border.X - 10, box.Border.Y - 10, 134, 54), box.Margin);
        Assert.Equal((0f, 10f), (box.Margin.X, box.Border.X));
    }

    [Fact]
    public async Task Highlight_paints_the_overlay_in_the_devtools_colours_and_clear_removes_it()
    {
        await OpenAsync(StyledPage);
        var div = await FindAsync("body", "div");
        var box = await RequestAsync<NodeBoxModel>(id => new GetBoxModel(Page, id, div.NodeId));
        var contentX = (int)(box.Content.X + 50);
        var contentY = (int)(box.Content.Y + 10);
        var marginX = (int)(box.Margin.X + 3);
        var before = await FramePixelsAsync();

        await SendAsync(new HighlightNode(Page, div.NodeId));
        var highlighted = await FramePixelsAsync();
        await SendAsync(new ClearHighlight(Page));
        var cleared = await FramePixelsAsync();

        Assert.Equal(Pixel(before, contentX, contentY), Pixel(cleared, contentX, contentY));
        Assert.NotEqual(Pixel(before, contentX, contentY), Pixel(highlighted, contentX, contentY));
        var content = Pixel(highlighted, contentX, contentY);
        Assert.True(content.B > content.R, $"content overlay is blue: {content}");
        var margin = Pixel(highlighted, marginX, contentY);
        Assert.True(margin.R > margin.B, $"margin overlay is orange: {margin}");
    }

    [Fact]
    public async Task Inspect_mode_selects_the_clicked_element_with_its_path_and_the_page_does_not_get_the_click()
    {
        await OpenAsync(StyledPage);
        var link = await FindAsync("body", "a");
        var linkBox = await RequestAsync<NodeBoxModel>(id => new GetBoxModel(Page, id, link.NodeId));
        Assert.True(linkBox.Found);
        var x = linkBox.Content.X + 5;
        var y = linkBox.Content.Y + 5;

        await SendAsync(new SetInspectMode(Page, true));
        await SendAsync(Pointer(PointerAction.Move, x, y, MouseButton.None));
        await SendAsync(Pointer(PointerAction.Down, x, y, MouseButton.Left));
        await SendAsync(Pointer(PointerAction.Up, x, y, MouseButton.Left));
        var messages = await SyncAsync();

        var inspected = Assert.Single(messages.OfType<NodeInspected>());
        Assert.Equal(link.NodeId, inspected.NodeId);
        Assert.Equal(["html", "body", "a"], inspected.Path.Select(n => n.Name));
        Assert.DoesNotContain(messages, m => m is LinkClicked);

        // The mode ended with that click: the next click goes to the page again.
        await SendAsync(Pointer(PointerAction.Down, x, y, MouseButton.Left));
        await SendAsync(Pointer(PointerAction.Up, x, y, MouseButton.Left));
        Assert.Contains(await SyncAsync(), m => m is LinkClicked);
    }

    [Fact]
    public async Task Switching_the_inspect_mode_off_without_a_click_removes_the_hover_highlight()
    {
        await OpenAsync(StyledPage);
        var div = await FindAsync("body", "div");
        var box = await RequestAsync<NodeBoxModel>(id => new GetBoxModel(Page, id, div.NodeId));
        var x = (int)(box.Content.X + 50);
        var y = (int)(box.Content.Y + 10);
        var before = await FramePixelsAsync();

        await SendAsync(new SetInspectMode(Page, true));
        await SendAsync(Pointer(PointerAction.Move, x, y, MouseButton.None));
        var hovered = await FramePixelsAsync();
        await SendAsync(new SetInspectMode(Page, false));
        var off = await FramePixelsAsync();

        Assert.NotEqual(Pixel(before, x, y), Pixel(hovered, x, y));
        Assert.Equal(Pixel(before, x, y), Pixel(off, x, y));
    }

    [Fact]
    public async Task An_open_inspector_hears_of_a_new_document()
    {
        await OpenAsync(StyledPage);
        await SendAsync(new SetInspectorEnabled(Page, true));
        await RequestAsync<DomChildren>(id => new GetDomChildren(Page, id, 0));

        await SendAsync(new Navigate(Page, new NavigationId(2), "data:text/html,<p>second"));

        Assert.IsType<DomDocumentReplaced>(await ReadUntilAsync(m => m is DomDocumentReplaced));
    }

    [Fact]
    public void Changes_of_handed_out_nodes_are_reported_and_others_are_not()
    {
        Url.TryParse("https://example.test/", null, out var url);
        var document = new Document(url!);
        var html = document.CreateElement("html");
        document.AppendChild(html);
        var body = document.CreateElement("body");
        html.AppendChild(body);
        var published = new List<EngineMessage>();
        var inspector = new DomInspector(document, published.Add, Page);
        document.MutationListener = inspector;

        inspector.Children(1, 0);
        inspector.Children(2, html.NodeId);
        body.AppendChild(document.CreateElement("p"));
        body.SetAttribute("class", "main");
        var unseen = (Element)body.FirstChild!;
        unseen.SetAttribute("title", "not handed out");

        Assert.Equal(
        [
            new DomChildrenChanged(Page, body.NodeId, 1),
            new DomNodeChanged(Page, new DomNode(body.NodeId, DomNodeKind.Element, "body", "", 1), [new DomAttribute(body.NodeId, "class", "main")]),
        ], published);
    }

    [Fact]
    public void A_shadow_host_shows_its_shadow_root_first_and_paths_cross_it()
    {
        Url.TryParse("https://example.test/", null, out var url);
        var document = new Document(url!);
        var html = document.CreateElement("html");
        document.AppendChild(html);
        var host = document.CreateElement("div");
        html.AppendChild(host);
        host.AppendChild(document.CreateElement("span"));
        var shadowRoot = host.AttachShadow(ShadowRootMode.Closed);
        var inner = document.CreateElement("p");
        shadowRoot.AppendChild(inner);
        var published = new List<EngineMessage>();
        var inspector = new DomInspector(document, published.Add, Page);
        document.MutationListener = inspector;

        Assert.Equal(2, inspector.Describe(host).ChildCount);
        var children = inspector.Children(1, host.NodeId).Children;
        Assert.Equal(["#shadow-root (closed)", "span"], children.Select(c => c.Name));
        Assert.Equal(new DomNode(shadowRoot.NodeId, DomNodeKind.Other, "#shadow-root (closed)", "", 1), children[0]);
        Assert.Equal(["p"], inspector.Children(2, shadowRoot.NodeId).Children.Select(c => c.Name));
        Assert.Equal(["html", "div", "#shadow-root (closed)", "p"], inspector.PathTo(inner).Select(n => n.Name));
        Assert.Same(inner, new DomInspector(document, _ => { }, Page).Find(inner.NodeId));

        shadowRoot.AppendChild(document.CreateElement("slot"));
        Assert.Equal(new DomChildrenChanged(Page, shadowRoot.NodeId, 2), Assert.Single(published));
    }

    public async ValueTask DisposeAsync()
    {
        if (_messages is not null)
        {
            await _messages.DisposeAsync();
        }

        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }

        if (_pageFile is not null)
        {
            File.Delete(_pageFile);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_debugger_pauses_a_timer_on_a_breakpoint_answers_while_paused_and_resumes(bool ownScriptEngine)
    {
        // The own engine (Script.IL, #1497) has no document.title binding yet: its tick writes a global instead.
        var target = ownScriptEngine ? "lastTick" : "document.title";
        await OpenAsync($$"""
            <!DOCTYPE html><title>t</title>
            <script>
            function tick(count) {
              var doubled = count * 2;
              {{target}} = 'Tick ' + doubled;
            }
            setInterval(() => tick(21), 20);
            </script>
            """, scripts: true, ownScriptEngine);

        // The document loaded before the debugger was on has no debuggable realm; the reloaded one has.
        await SendAsync(new SetDebuggerEnabled(Page, true));
        await SendAsync(new Reload(Page, new NavigationId(2)));
        var script = (DebuggerScriptParsed)await ReadUntilAsync(m => m is DebuggerScriptParsed);
        // The line of "var doubled" in the document: the script's text starts on the line of its start tag.
        var line = script.LineOffset + 1 + Array.FindIndex(script.Source.Split('\n'), l => l.Contains("var doubled", StringComparison.Ordinal));
        await SendAsync(new SetBreakpoint(Page, script.Url, line, 0));

        var paused = (DebuggerPaused)await ReadUntilAsync(m => m is DebuggerPaused);
        Assert.Equal(PauseReason.Breakpoint, paused.Reason);
        Assert.Equal(("tick", line), (paused.CallFrames[0].FunctionName, paused.CallFrames[0].Line));
        Assert.Contains(paused.Scopes, s => s.FrameIndex == 0 && s.Kind == DebugScopeKind.Local);

        // Paused: the engine thread still answers the debugger, also a plain evaluation and the properties of a scope.
        var evaluated = await RequestAsync<ScriptEvaluated>(id => new EvaluateOnCallFrame(Page, id, 0, "count * 2", null));
        Assert.Equal("42", evaluated.Result?.Description ?? evaluated.Result?.Json);
        var local = paused.Scopes.First(s => s.Kind == DebugScopeKind.Local).Object.ObjectId!;
        var properties = await RequestAsync<RemoteProperties>(id => new GetRemoteProperties(Page, id, local, true));
        Assert.Contains(properties.Properties, p => p.Name == "count");

        await SendAsync(new RemoveBreakpoint(Page, script.Url, line, 0));
        await SendAsync(new ResumeScript(Page, ResumeAction.Resume));
        await ReadUntilAsync(m => m is DebuggerResumed);
        var title = await RequestAsync<ScriptEvaluated>(id => new EvaluateScript(Page, id, target, true, false, null));
        Assert.Equal("\"Tick 42\"", title.Result?.Json);
    }

    private async Task OpenAsync(string html, bool scripts = false, bool ownScriptEngine = false)
    {
        var services = Fakes.Services() with
        {
            Html = new AngleSharpHtmlParser(),
            CssParser = new AngleSharpCssParser(),
            StyleEngine = parser => new AngleSharpStyleEngine(parser),
            Fonts = new HarfBuzzFontSystem(useSystemFonts: false),
            Shaper = pageFonts => new HarfBuzzTextShaper(pageFonts),
            LineBreaker = new UnicodeLineBreaker(),
            Layout = layout => new LayoutEngine(layout),
            FormattingContexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(),
                new BlockFormattingContext(), new BlockFormattingContext(), new BlockFormattingContext()),
            PaintPhase = new PaintPhase(),
            Paint = new SkiaPaintBackend(),
            Compositor = new LayerCompositor(new SkiaPaintBackend()),
            Script = !scripts ? null
                : ownScriptEngine ? new ManagedWebEngine.Script.IL.ILScriptEngine() : new ManagedWebEngine.Script.Jint.JintScriptEngine(),
        };
        _connection = InProcessEngine.Start(services);
        _messages = _connection.ReadMessagesAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        await SendAsync(new CreatePage(Page, Width, Height, 1));
        var url = "data:text/html," + Uri.EscapeDataString(html);
        if (scripts)
        {
            _pageFile = Path.Combine(Path.GetTempPath(), $"mwe-inspector-{Guid.NewGuid():N}.html");
            File.WriteAllText(_pageFile, html);
            url = new Uri(_pageFile).AbsoluteUri;
        }

        await SendAsync(new Navigate(Page, new NavigationId(1), url));
        await ReadUntilAsync(m => m is LoadStateChanged { State: LoadState.Complete });
    }

    /// <summary>The first element child named <paramref name="name"/> of the first element named <paramref name="parent"/> below html.</summary>
    private async Task<DomNode> FindAsync(string parent, string name)
    {
        var top = await RequestAsync<DomChildren>(id => new GetDomChildren(Page, id, 0));
        var html = await RequestAsync<DomChildren>(id => new GetDomChildren(Page, id, top.Children.Single(c => c.Kind == DomNodeKind.Element).NodeId));
        var children = await RequestAsync<DomChildren>(id => new GetDomChildren(Page, id, html.Children.Single(c => c.Name == parent).NodeId));
        return children.Children.First(c => c.Name == name);
    }

    private async Task<T> RequestAsync<T>(Func<long, HostMessage> request)
        where T : EngineMessage
    {
        var id = ++_requestId;
        await SendAsync(request(id));
        return (T)await ReadUntilAsync(m => m is T && RequestIdOf(m) == id);
    }

    private static long RequestIdOf(EngineMessage message) => message switch
    {
        DomChildren m => m.RequestId,
        NodeStyles m => m.RequestId,
        NodeBoxModel m => m.RequestId,
        ScriptEvaluated m => m.RequestId,
        RemoteProperties m => m.RequestId,
        _ => -1,
    };

    private ValueTask SendAsync(HostMessage message) => _connection!.SendAsync(message, TestContext.Current.CancellationToken);

    private static PointerInput Pointer(PointerAction action, float x, float y, MouseButton button) =>
        new(Page, action, x, y, button, button == MouseButton.Left && action == PointerAction.Down ? MouseButtons.Left : MouseButtons.None,
            Modifiers.None, 0);

    private int _nextMarker = 100;

    /// <summary>The page's messages until the engine handled everything sent so far (the reply to a marker page comes after them).</summary>
    private async Task<List<EngineMessage>> SyncAsync()
    {
        var marker = new PageId(_nextMarker++);
        await SendAsync(new CreatePage(marker, 1, 1, 1));
        var seen = new List<EngineMessage>();
        while (await NextAsync() is var message && !(message is PageCreated created && created.Page == marker))
        {
            seen.Add(message);
        }

        return seen;
    }

    /// <summary>The pixels (BGRA8) of a frame rendered after every message sent so far.</summary>
    private async Task<byte[]> FramePixelsAsync()
    {
        await SyncAsync();
        await SendAsync(new Resize(Page, Width, Height, 1));
        while (true)
        {
            if (await NextAsync(acknowledgeFrames: false) is FrameReady frame)
            {
                var pixels = _connection!.Frames.GetPixels(frame.Buffer).ToArray();
                await SendAsync(new FrameAck(Page, frame.FrameId));
                return pixels;
            }
        }
    }

    private static (byte R, byte G, byte B) Pixel(byte[] pixels, int x, int y)
    {
        var i = (y * Width + x) * 4;
        return (pixels[i + 2], pixels[i + 1], pixels[i]);
    }

    private async Task<EngineMessage> ReadUntilAsync(Func<EngineMessage, bool> filter)
    {
        while (true)
        {
            var message = await NextAsync();
            if (filter(message))
            {
                return message;
            }
        }
    }

    private async Task<EngineMessage> NextAsync(bool acknowledgeFrames = true)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var next = _messages!.MoveNextAsync().AsTask();
        await Task.WhenAny(next, Task.Delay(Timeout.Infinite, timeout.Token).ContinueWith(_ => { }, TaskScheduler.Default));
        if (!next.IsCompleted || !await next)
        {
            throw new TimeoutException("No message from the engine.");
        }

        var message = _messages.Current;
        Assert.IsNotType<EngineFault>(message);
        if (acknowledgeFrames && message is FrameReady frame)
        {
            await SendAsync(new FrameAck(Page, frame.FrameId));
        }

        return message;
    }
}
