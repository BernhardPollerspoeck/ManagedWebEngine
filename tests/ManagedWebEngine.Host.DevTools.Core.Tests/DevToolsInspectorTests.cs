using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.DevTools.Tests;

/// <summary>
/// The inspector's models without a UI against the scripted engine connection: what they send, and their state after the
/// engine's answers, which the test passes to <see cref="DevToolsInspector.HandleMessage"/> as the host would.
/// </summary>
public sealed class DevToolsInspectorTests : IAsyncDisposable
{
    private static readonly PageId Page = new(1);

    private static readonly DomNode Doctype = new(10, DomNodeKind.DocumentType, "html", "", 0);
    private static readonly DomNode Html = new(11, DomNodeKind.Element, "html", "", 2);
    private static readonly DomNode Head = new(12, DomNodeKind.Element, "head", "", 0);
    private static readonly DomNode Body = new(13, DomNodeKind.Element, "body", "", 1);
    private static readonly DomNode Paragraph = new(14, DomNodeKind.Element, "p", "", 1);

    private readonly ScriptedEngineConnection _engine = new();
    private readonly DevToolsInspector _inspector;

    public DevToolsInspectorTests()
    {
        _inspector = new DevToolsInspector(message => _ = _engine.SendAsync(message).AsTask()) { Page = Page, IsOpen = true };
    }

    private List<HostMessage> Sent => _engine.Sent;

    public ValueTask DisposeAsync() => _engine.DisposeAsync();

    [Fact]
    public void Opening_loads_the_top_level_and_expanding_a_node_loads_its_children()
    {
        Assert.Equal(new SetInspectorEnabled(Page, true), Sent[0]);
        var open = Assert.IsType<GetDomChildren>(Sent[1]);
        Assert.Contains(new SetNetworkEnabled(Page, true), Sent);
        Assert.Contains(new SetDebuggerEnabled(Page, true), Sent);
        _inspector.HandleMessage(new DomChildren(Page, open.RequestId, 0, [Doctype, Html], []));

        var html = Assert.IsType<DomTreeNode>(_inspector.Elements.Find(Html.NodeId));
        Assert.Equal([Doctype.NodeId, Html.NodeId], _inspector.Elements.Roots.Select(n => n.NodeId));
        Assert.True(html.HasUnloadedChildren);

        html.IsExpanded = true;
        var request = Assert.IsType<GetDomChildren>(Sent[^1]);
        Assert.Equal(Html.NodeId, request.ParentNodeId);
        _inspector.HandleMessage(new DomChildren(Page, request.RequestId, Html.NodeId, [Head, Body], [new DomAttribute(Body.NodeId, "class", "main")]));

        Assert.False(html.HasUnloadedChildren);
        Assert.Equal([Head.NodeId, Body.NodeId], html.Children.Select(n => n.NodeId));
        Assert.Equal([new DomAttribute(Body.NodeId, "class", "main")], _inspector.Elements.Find(Body.NodeId)!.Attributes);

        // An answer to an unknown request changes nothing.
        _inspector.HandleMessage(new DomChildren(Page, 999, Html.NodeId, [], []));
        Assert.Equal(2, html.Children.Count);
    }

    [Fact]
    public void Selecting_asks_for_styles_and_box_and_highlights_and_the_style_pane_gets_the_answers()
    {
        LoadToParagraph();

        _inspector.Elements.Select(Paragraph.NodeId);

        Assert.Equal(Paragraph.NodeId, _inspector.Elements.SelectedNodeId);
        var styles = Assert.Single(Sent.OfType<GetNodeStyles>());
        var box = Assert.Single(Sent.OfType<GetBoxModel>());
        Assert.Equal(new HighlightNode(Page, Paragraph.NodeId), Sent[^1]);

        var answer = new NodeStyles(Page, styles.RequestId, Paragraph.NodeId, true,
            [new MatchedCssRule("#x", "https://site.test/css/site.css", 12, CssRuleOrigin.Author)],
            [new CssDeclarationEntry(0, "color", "red", true, false)],
            [new ComputedCssProperty("color", "rgb(255, 0, 0)")]);
        _inspector.HandleMessage(answer);
        _inspector.HandleMessage(new NodeStyles(Page, styles.RequestId + 100, Paragraph.NodeId, false, [], [], []));
        var boxAnswer = new NodeBoxModel(Page, box.RequestId, Paragraph.NodeId, true, new BoxRect(0, 0, 120, 40),
            new BoxRect(10, 10, 100, 20), new BoxRect(10, 10, 100, 20), new BoxRect(10, 10, 100, 20));
        _inspector.HandleMessage(boxAnswer);

        Assert.Same(answer, _inspector.Elements.Styles);
        Assert.Same(boxAnswer, _inspector.Elements.BoxModel);
        Assert.Equal("site.css:12", DevToolsText.RuleSource(answer.Rules[0]));
        Assert.Equal("  color: red !important;", DevToolsText.Declaration(answer.Declarations[0]));
        Assert.Equal("margin: 120 × 40 at 0, 0", DevToolsText.Box("margin", boxAnswer.Margin));
    }

    [Fact]
    public void Hover_highlights_and_ending_it_goes_back_to_the_selection_or_clears()
    {
        LoadToParagraph();

        _inspector.Elements.Hover(Body.NodeId);
        Assert.Equal(new HighlightNode(Page, Body.NodeId), Sent[^1]);
        _inspector.Elements.EndHover();
        Assert.Equal(new ClearHighlight(Page), Sent[^1]);

        _inspector.Elements.Select(Paragraph.NodeId);
        _inspector.Elements.Hover(Body.NodeId);
        _inspector.Elements.EndHover();
        Assert.Equal(new HighlightNode(Page, Paragraph.NodeId), Sent[^1]);
    }

    [Fact]
    public void Select_element_mode_reveals_and_selects_the_inspected_element()
    {
        var open = Assert.IsType<GetDomChildren>(Sent[1]);
        _inspector.HandleMessage(new DomChildren(Page, open.RequestId, 0, [Doctype, Html], []));
        DomTreeNode? revealed = null;
        _inspector.Elements.Revealed += (_, node) => revealed = node;

        Assert.True(_inspector.Execute(DevToolsCommands.ToggleSelectElement));
        Assert.Equal(new SetInspectMode(Page, true), Sent[^1]);

        _inspector.HandleMessage(new NodeInspected(Page, Paragraph.NodeId, [Html, Body, Paragraph]));
        Assert.False(_inspector.Elements.InspectMode);
        Assert.True(_inspector.Elements.Find(Html.NodeId)!.IsExpanded);
        var htmlChildren = Sent.OfType<GetDomChildren>().Last();
        Assert.Equal(Html.NodeId, htmlChildren.ParentNodeId);
        _inspector.HandleMessage(new DomChildren(Page, htmlChildren.RequestId, Html.NodeId, [Head, Body], []));
        var bodyChildren = Sent.OfType<GetDomChildren>().Last();
        Assert.Equal(Body.NodeId, bodyChildren.ParentNodeId);
        _inspector.HandleMessage(new DomChildren(Page, bodyChildren.RequestId, Body.NodeId, [Paragraph], []));

        Assert.Equal(Paragraph.NodeId, _inspector.Elements.SelectedNodeId);
        Assert.Same(_inspector.Elements.Find(Paragraph.NodeId), revealed);
        Assert.Equal(new HighlightNode(Page, Paragraph.NodeId), Sent[^1]);
    }

    [Fact]
    public void Switching_select_element_off_highlights_the_selection_again()
    {
        LoadToParagraph();
        _inspector.Elements.Select(Paragraph.NodeId);
        _inspector.Elements.InspectMode = true;

        _inspector.Elements.InspectMode = false;

        Assert.Equal([new SetInspectMode(Page, false), new HighlightNode(Page, Paragraph.NodeId)], Sent.TakeLast(2));
    }

    [Fact]
    public void Changed_children_keep_nodes_and_selection_and_removed_nodes_are_forgotten_and_a_new_document_reloads()
    {
        LoadToParagraph();
        var body = _inspector.Elements.Find(Body.NodeId)!;
        var paragraph = _inspector.Elements.Find(Paragraph.NodeId)!;
        _inspector.Elements.Select(Paragraph.NodeId);
        var header = new DomNode(16, DomNodeKind.Element, "header", "", 0);

        _inspector.HandleMessage(new DomChildrenChanged(Page, Body.NodeId, 2));
        var reload = Assert.IsType<GetDomChildren>(Sent[^1]);
        _inspector.HandleMessage(new DomChildren(Page, reload.RequestId, Body.NodeId, [header, Paragraph], []));
        Assert.Equal([header.NodeId, Paragraph.NodeId], body.Children.Select(n => n.NodeId));
        Assert.Same(paragraph, _inspector.Elements.Find(Paragraph.NodeId));
        Assert.Equal(Paragraph.NodeId, _inspector.Elements.SelectedNodeId);

        _inspector.HandleMessage(new DomNodeChanged(Page, Paragraph, [new DomAttribute(Paragraph.NodeId, "id", "x")]));
        Assert.Equal("x", Assert.Single(paragraph.Attributes).Value);

        _inspector.HandleMessage(new DomChildrenChanged(Page, Body.NodeId, 1));
        _inspector.HandleMessage(new DomChildren(Page, Assert.IsType<GetDomChildren>(Sent[^1]).RequestId, Body.NodeId, [header], []));
        Assert.Null(_inspector.Elements.Find(Paragraph.NodeId));
        Assert.Null(_inspector.Elements.SelectedNodeId);

        _inspector.HandleMessage(new DomDocumentReplaced(Page));
        Assert.Empty(_inspector.Elements.Roots);
        Assert.Equal(0, Assert.IsType<GetDomChildren>(Sent[^1]).ParentNodeId);
    }

    [Fact]
    public void Reordered_children_move_and_never_leave_the_list_while_removed_ones_go()
    {
        LoadToParagraph();
        var body = _inspector.Elements.Find(Body.NodeId)!;
        var header = new DomNode(16, DomNodeKind.Element, "header", "", 0);
        _inspector.HandleMessage(new DomChildrenChanged(Page, Body.NodeId, 2));
        _inspector.HandleMessage(new DomChildren(Page, Assert.IsType<GetDomChildren>(Sent[^1]).RequestId, Body.NodeId, [header, Paragraph], []));
        var paragraph = _inspector.Elements.Find(Paragraph.NodeId)!;
        var removals = new List<object>();
        body.Children.CollectionChanged += (_, e) =>
        {
            if (e.OldItems is { } old && e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove)
            {
                removals.AddRange(old.Cast<object>());
            }
        };

        _inspector.HandleMessage(new DomChildrenChanged(Page, Body.NodeId, 1));
        _inspector.HandleMessage(new DomChildren(Page, Assert.IsType<GetDomChildren>(Sent[^1]).RequestId, Body.NodeId, [Paragraph], []));

        Assert.Same(paragraph, Assert.Single(body.Children));
        Assert.Equal([header.NodeId], removals.Cast<DomTreeNode>().Select(n => n.NodeId));
    }

    [Fact]
    public void Closing_turns_everything_off_and_nothing_is_sent_while_closed()
    {
        _inspector.IsOpen = false;
        Assert.Equal([new SetDebuggerEnabled(Page, false), new SetNetworkEnabled(Page, false), new SetInspectorEnabled(Page, false)], Sent.TakeLast(3));
        var count = Sent.Count;

        _inspector.HandleMessage(new DomDocumentReplaced(Page));
        _inspector.Console.Input = "1";
        _inspector.Console.Submit();

        Assert.Equal(count, Sent.Count);
    }

    [Fact]
    public void Messages_of_another_page_are_ignored()
    {
        _inspector.HandleMessage(new ConsoleMessage(new PageId(2), ConsoleLevel.Log, "other", "", 0));

        Assert.Empty(_inspector.Console.Entries);
    }

    [Fact]
    public void Console_filters_by_level_evaluates_with_history_and_expands_object_previews()
    {
        _inspector.HandleMessage(new ConsoleMessage(Page, ConsoleLevel.Log, "hello", "https://site.test/js/app.js", 3));
        _inspector.HandleMessage(new ConsoleMessage(Page, ConsoleLevel.Error, "broken", "https://site.test/js/app.js", 7));
        var console = _inspector.Console;
        Assert.Equal("app.js:7", console.Entries[1].SourceLink);

        console.LevelFilter = ConsoleLevel.Error;
        Assert.Equal([false, true], console.Entries.Select(console.Shows));
        console.LevelFilter = null;

        console.Input = "1 + 1";
        console.Submit();
        var evaluate = Assert.IsType<EvaluateScript>(Sent[^1]);
        Assert.Equal("1 + 1", evaluate.Expression);
        Assert.Equal(ConsoleModel.ObjectGroup, evaluate.ObjectGroup);
        Assert.Equal("", console.Input);
        Assert.Equal(ConsoleEntryKind.Input, console.Entries[^1].Kind);
        _inspector.HandleMessage(new ScriptEvaluated(Page, evaluate.RequestId, new RemoteValue("number", null, null, "2", "2", null, null), null));
        Assert.Equal("2", console.Entries[^1].Value!.Header);
        Assert.False(console.Entries[^1].Value!.IsExpandable);

        console.Input = "({ a: 1 })";
        console.Submit();
        var second = Assert.IsType<EvaluateScript>(Sent[^1]);
        _inspector.HandleMessage(new ScriptEvaluated(Page, second.RequestId, new RemoteValue("object", null, "Object", "Object", null, null, "obj-1"), null));
        var result = console.Entries[^1].Value!;
        Assert.Equal("Object", result.Header);
        Assert.True(result.HasUnloadedChildren);
        result.IsExpanded = true;
        var properties = Assert.IsType<GetRemoteProperties>(Sent[^1]);
        Assert.Equal("obj-1", properties.ObjectId);
        _inspector.HandleMessage(new RemoteProperties(Page, properties.RequestId,
            [
                new RemoteProperty("a", new RemoteValue("number", null, null, "1", "1", null, null), true, true, true, true),
                new RemoteProperty("inherited", new RemoteValue("number", null, null, "2", "2", null, null), false, true, true, true),
            ], null));
        Assert.Equal(["a: 1"], result.Children.Select(c => c.Header));
        Assert.False(result.HasUnloadedChildren);

        console.Input = "throw 1";
        console.Submit();
        _inspector.HandleMessage(new ScriptEvaluated(Page, ((EvaluateScript)Sent[^1]).RequestId, null,
            new RemoteException("Uncaught 1", "", 1, 0, null)));
        Assert.Equal(ConsoleEntryKind.Exception, console.Entries[^1].Kind);

        console.StepHistory(-1);
        Assert.Equal("throw 1", console.Input);
        console.StepHistory(-1);
        Assert.Equal("({ a: 1 })", console.Input);
        console.StepHistory(1);
        console.StepHistory(1);
        Assert.Equal("", console.Input);

        console.Clear();
        Assert.Empty(console.Entries);
        Assert.Equal(new ReleaseRemoteObjects(Page, null, ConsoleModel.ObjectGroup), Sent[^1]);
    }

    [Fact]
    public void Network_rows_follow_their_messages_filter_by_type_fetch_the_body_and_clear_on_navigation()
    {
        _inspector.HandleMessage(new NetworkRequestStarted(Page, 1, "GET", "https://site.test/", NetworkResourceType.Document, "", 0));
        _inspector.HandleMessage(new NetworkRequestStarted(Page, 2, "GET", "https://site.test/css/site.css", NetworkResourceType.Stylesheet, "https://site.test/", 0));
        _inspector.HandleMessage(new NetworkRequestStarted(Page, 3, "GET", "https://site.test/missing.png", NetworkResourceType.Image, "https://site.test/", 0));
        _inspector.HandleMessage(new NetworkResponseReceived(Page, 2, "https://site.test/css/site.css", 200, "OK", "text/css",
            [new NetworkHeader("Content-Type", "text/css")]));
        _inspector.HandleMessage(new NetworkRequestFinished(Page, 2, 1500, 4, 6));
        _inspector.HandleMessage(new NetworkRequestFailed(Page, 3, "Connection refused", false, 2));
        var network = _inspector.Network;

        Assert.Equal([1L, 2L, 3L], network.Rows.Select(r => r.Started.NetworkRequestId));
        var css = network.Rows[1];
        Assert.Equal(["site.css", "200", "stylesheet", "1.5 kB", "6 ms"], [css.Name, css.Status, css.TypeText, css.SizeText, css.TimeText]);
        Assert.Equal("(pending)", network.Rows[0].Status);
        Assert.Equal("(failed)", network.Rows[2].Status);
        Assert.True(network.Rows[2].IsError);
        Assert.Equal("site.test", network.Rows[0].Name);

        network.TypeFilter = NetworkResourceType.Image;
        Assert.Equal([false, false, true], network.Rows.Select(network.Shows));
        network.TypeFilter = null;

        network.SelectedRow = css;
        var body = Assert.IsType<GetResponseBody>(Sent[^1]);
        Assert.Equal(2, body.NetworkRequestId);
        _inspector.HandleMessage(new ResponseBody(Page, body.RequestId, 2, true, "text/css", "p { color: red }"u8.ToArray()));
        Assert.NotNull(css.Body);
        var details = css.Details();
        Assert.Contains(("Request URL", "https://site.test/css/site.css"), details[0].Lines);
        Assert.Equal(["General", "Timing", "Response headers"], details.Select(d => d.Section));

        network.PreserveLog = true;
        _inspector.HandleMessage(new NavigationStarted(Page, new NavigationId(2), "https://site.test/next"));
        Assert.Equal(3, network.Rows.Count);
        network.PreserveLog = false;
        _inspector.HandleMessage(new NavigationStarted(Page, new NavigationId(3), "https://site.test/next"));
        Assert.Empty(network.Rows);
        Assert.Null(network.SelectedRow);
    }

    [Fact]
    public void Sources_breakpoints_pause_scopes_and_steps()
    {
        const string Url = "https://site.test/js/app.js";
        var sources = _inspector.Sources;
        _inspector.HandleMessage(new DebuggerScriptParsed(Page, "1.1", Url, "function twice(a) {\n  return a * 2;\n}\ntwice(1);", 0));
        _inspector.HandleMessage(new DebuggerScriptParsed(Page, "1.2", "https://site.test/page.html", "var inline = 1;", 9));
        Assert.Equal(["app.js", "page.html (10)"], sources.Scripts.Select(sources.ScriptLabel));
        Assert.Equal("1.1", sources.ShownScript!.ScriptId);

        sources.ToggleBreakpoint(2);
        Assert.Equal(new SetBreakpoint(Page, Url, 2, 0), Sent[^1]);
        Assert.True(sources.HasBreakpoint(Url, 2));

        // F10 does nothing while the page runs; F8 pauses it.
        Assert.False(_inspector.Execute(DevToolsCommands.ForKey("F10", shift: false)!));
        Assert.True(_inspector.Execute(DevToolsCommands.ForKey("F8", shift: false)!));
        Assert.Equal(new PauseScript(Page), Sent[^1]);

        var unknown = new RemoteValue("undefined", null, null, null, null, null, null);
        var local = new RemoteValue("object", null, "Object", "Object", null, null, "scope-1");
        _inspector.HandleMessage(new DebuggerPaused(Page, PauseReason.Breakpoint,
            [new DebugCallFrame("twice", "1.1", Url, 2, 3, unknown), new DebugCallFrame("", "1.1", Url, 4, 1, unknown)],
            [new DebugScope(0, DebugScopeKind.Local, local), new DebugScope(0, DebugScopeKind.Global, local with { ObjectId = "scope-2" }),
             new DebugScope(1, DebugScopeKind.Global, local with { ObjectId = "scope-2" })],
            null));

        Assert.Equal("Paused on breakpoint", sources.PauseText);
        Assert.Equal(["twice   app.js:2", "(anonymous)   app.js:4"], sources.Paused!.CallFrames.Select(SourcesModel.FrameLabel));
        Assert.Equal(["Local", "Global"], sources.Scopes.Select(s => s.Header));
        Assert.True(sources.Scopes[0].IsExpanded);
        Assert.Equal("scope-1", Assert.IsType<GetRemoteProperties>(Sent[^1]).ObjectId);
        Assert.Equal(2, sources.PausedLine);

        sources.SelectFrame(1);
        Assert.Equal(["Global"], sources.Scopes.Select(s => s.Header));
        Assert.Equal(4, sources.PausedLine);
        _inspector.Console.Input = "a";
        _inspector.Console.Submit();
        Assert.Equal(1, Assert.IsType<EvaluateOnCallFrame>(Sent[^1]).FrameIndex);

        Assert.True(_inspector.Execute(DevToolsCommands.ForKey("F10", shift: false)!));
        Assert.Equal(new ResumeScript(Page, ResumeAction.StepOver), Sent[^1]);
        Assert.True(_inspector.Execute(DevToolsCommands.ForKey("F11", shift: false)!));
        Assert.Equal(new ResumeScript(Page, ResumeAction.StepInto), Sent[^1]);
        Assert.True(_inspector.Execute(DevToolsCommands.ForKey("F11", shift: true)!));
        Assert.Equal(new ResumeScript(Page, ResumeAction.StepOut), Sent[^1]);
        _inspector.Execute(DevToolsCommands.ResumeOrPause);
        Assert.Equal(new ResumeScript(Page, ResumeAction.Resume), Sent[^1]);

        _inspector.HandleMessage(new DebuggerResumed(Page));
        Assert.Null(sources.Paused);
        Assert.Empty(sources.Scopes);
        Assert.Equal(0, sources.PausedLine);

        // Closing and reopening sends the breakpoints and the exception choice again.
        sources.PauseOnExceptions = PauseOnExceptions.Uncaught;
        Assert.Equal(new SetPauseOnExceptions(Page, PauseOnExceptions.Uncaught), Sent[^1]);
        _inspector.IsOpen = false;
        var before = Sent.Count;
        _inspector.IsOpen = true;
        var reopened = Sent.Skip(before).ToList();
        Assert.Contains(new SetBreakpoint(Page, Url, 2, 0), reopened);
        Assert.Contains(new SetPauseOnExceptions(Page, PauseOnExceptions.Uncaught), reopened);
        Assert.Empty(sources.Scripts);
        Assert.Null(sources.ShownScript);
    }

    [Theory]
    [InlineData("https://site.test/css/site.css?v=2", 7, CssRuleOrigin.Author, "site.css:7")]
    [InlineData("data:text/html,...", 3, CssRuleOrigin.Author, "(inline):3")]
    [InlineData("about:blank", 0, CssRuleOrigin.UserAgent, "user agent stylesheet")]
    [InlineData("https://site.test/", 0, CssRuleOrigin.StyleAttribute, "style attribute")]
    public void Rule_source_names_the_sheet_and_line(string source, int line, CssRuleOrigin origin, string expected) =>
        Assert.Equal(expected, DevToolsText.RuleSource(new MatchedCssRule("p", source, line, origin)));

    [Theory]
    [InlineData(512, "512 B")]
    [InlineData(1500, "1.5 kB")]
    [InlineData(2_300_000, "2.3 MB")]
    public void Size_is_in_decimal_units(long bytes, string expected) => Assert.Equal(expected, DevToolsText.Size(bytes));

    private void LoadToParagraph()
    {
        var open = Assert.IsType<GetDomChildren>(Sent[1]);
        _inspector.HandleMessage(new DomChildren(Page, open.RequestId, 0, [Doctype, Html], []));
        _inspector.Elements.Find(Html.NodeId)!.IsExpanded = true;
        _inspector.HandleMessage(new DomChildren(Page, Sent.OfType<GetDomChildren>().Last().RequestId, Html.NodeId, [Head, Body], []));
        _inspector.Elements.Find(Body.NodeId)!.IsExpanded = true;
        _inspector.HandleMessage(new DomChildren(Page, Sent.OfType<GetDomChildren>().Last().RequestId, Body.NodeId, [Paragraph], []));
    }
}
