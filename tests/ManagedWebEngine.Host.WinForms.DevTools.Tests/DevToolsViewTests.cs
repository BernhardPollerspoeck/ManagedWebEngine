using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using ManagedWebEngine.Host.DevTools;
using ManagedWebEngine.TestDoubles;
using static ManagedWebEngine.Host.WinForms.Tests.WinFormsHarness;

namespace ManagedWebEngine.Host.WinForms.DevTools.Tests;

/// <summary>
/// The inspector in a window against the scripted engine connection, in the scenarios of the Avalonia inspector's tests: what
/// it sends, and what it shows for the engine's answers, which the test passes to <see cref="DevToolsView.HandleMessage"/> as
/// the host would. Each tab is saved as a screenshot, <c>screenshots/winforms/inspector-&lt;tab&gt;.png</c> (DrawToBitmap of
/// the window; it opens off to the side of the screen for the time of the test).
/// </summary>
public sealed class DevToolsViewTests
{
    private static readonly PageId Page = new(1);

    private static readonly DomNode Doctype = new(10, DomNodeKind.DocumentType, "html", "", 0);
    private static readonly DomNode Html = new(11, DomNodeKind.Element, "html", "", 2);
    private static readonly DomNode Head = new(12, DomNodeKind.Element, "head", "", 0);
    private static readonly DomNode Body = new(13, DomNodeKind.Element, "body", "", 1);
    private static readonly DomNode Paragraph = new(14, DomNodeKind.Element, "p", "", 1);

    [Fact]
    public void Opening_loads_the_top_level_and_expanding_a_node_asks_for_its_children() => Run((view, engine) =>
    {
        var open = Assert.IsType<GetDomChildren>(engine.Sent[1]);
        Assert.Equal(new SetInspectorEnabled(Page, true), engine.Sent[0]);
        Assert.Equal(0, open.ParentNodeId);
        view.HandleMessage(new DomChildren(Page, open.RequestId, 0, [Doctype, Html], []));

        Assert.Equal(2, view.Tree.Nodes.Count);
        var html = view.ItemOf(Html.NodeId)!;
        Assert.Single(html.Nodes); // the placeholder until expanded

        html.Expand();
        var request = Assert.IsType<GetDomChildren>(engine.Sent[^1]);
        Assert.Equal(Html.NodeId, request.ParentNodeId);
        view.HandleMessage(new DomChildren(Page, request.RequestId, Html.NodeId, [Head, Body],
            [new DomAttribute(Body.NodeId, "class", "main")]));

        Assert.Equal([Head.NodeId, Body.NodeId], html.Nodes.Cast<TreeNode>().Select(NodeId));
        Assert.Equal("<body class=\"main\">", view.ItemOf(Body.NodeId)!.Text);
        Assert.True(html.IsExpanded);
    });

    [Fact]
    public void Selecting_a_node_asks_for_its_styles_and_box_and_highlights_it_and_the_style_pane_shows_them() => Run((view, engine) =>
    {
        LoadToParagraph(view, engine);

        view.Tree.SelectedNode = view.ItemOf(Paragraph.NodeId);

        Assert.Equal(Paragraph.NodeId, view.SelectedNodeId);
        var styles = Assert.Single(engine.Sent.OfType<GetNodeStyles>());
        var box = Assert.Single(engine.Sent.OfType<GetBoxModel>());
        Assert.Equal(new HighlightNode(Page, Paragraph.NodeId), engine.Sent[^1]);

        view.HandleMessage(new NodeStyles(Page, styles.RequestId, Paragraph.NodeId, true,
            [
                new MatchedCssRule("#x", "https://site.test/css/site.css", 12, CssRuleOrigin.Author),
                new MatchedCssRule("p", "about:blank", 0, CssRuleOrigin.UserAgent),
            ],
            [
                new CssDeclarationEntry(0, "color", "rgb(0, 0, 255)", false, false),
                new CssDeclarationEntry(1, "margin-top", "16px", false, true),
            ],
            [new ComputedCssProperty("color", "rgb(0, 0, 255)")]));
        view.HandleMessage(new NodeBoxModel(Page, box.RequestId, Paragraph.NodeId, true, new BoxRect(0, 0, 120, 40),
            new BoxRect(10, 10, 100, 20), new BoxRect(10, 10, 100, 20), new BoxRect(10, 10, 100, 20)));

        var texts = Texts(view.StylesPanel);
        Assert.Contains("#x {", texts);
        Assert.Contains("site.css:12", texts);
        Assert.Contains("  color: rgb(0, 0, 255);", texts);
        Assert.Contains("user agent stylesheet", texts);
        Assert.Contains("margin: 120 × 40 at 0, 0", texts);
        Assert.Contains("color: rgb(0, 0, 255)", texts);
        var overridden = Labels(view.StylesPanel).Single(l => l.Text == "  margin-top: 16px;");
        Assert.True(overridden.Font.Strikeout);

        Screenshot(view, 0, "inspector-elements.png");
    });

    [Fact]
    public void Hovering_a_node_highlights_it_and_leaving_goes_back_to_the_selection() => Run((view, engine) =>
    {
        LoadToParagraph(view, engine);
        Application.DoEvents();
        var body = view.ItemOf(Body.NodeId)!.Bounds;

        MouseMove(view.Tree, body.Left + body.Width / 2, body.Top + body.Height / 2);
        Assert.Equal(new HighlightNode(Page, Body.NodeId), engine.Sent[^1]);

        MouseMove(view.Tree, 5, view.Tree.ClientSize.Height - 5);
        Assert.Equal(new ClearHighlight(Page), engine.Sent[^1]);
    });

    [Fact]
    public void Select_element_mode_is_sent_and_an_inspected_element_is_revealed_and_selected() => Run((view, engine) =>
    {
        var open = Assert.IsType<GetDomChildren>(engine.Sent[1]);
        view.HandleMessage(new DomChildren(Page, open.RequestId, 0, [Doctype, Html], []));

        view.InspectButton.Checked = true;
        Assert.Equal(new SetInspectMode(Page, true), engine.Sent[^1]);

        view.HandleMessage(new NodeInspected(Page, Paragraph.NodeId, [Html, Body, Paragraph]));
        Assert.False(view.InspectButton.Checked);
        var htmlChildren = engine.Sent.OfType<GetDomChildren>().Last();
        Assert.Equal(Html.NodeId, htmlChildren.ParentNodeId);
        view.HandleMessage(new DomChildren(Page, htmlChildren.RequestId, Html.NodeId, [Head, Body], []));
        var bodyChildren = engine.Sent.OfType<GetDomChildren>().Last();
        Assert.Equal(Body.NodeId, bodyChildren.ParentNodeId);
        view.HandleMessage(new DomChildren(Page, bodyChildren.RequestId, Body.NodeId, [Paragraph], []));

        Assert.Equal(Paragraph.NodeId, view.SelectedNodeId);
        Assert.Same(view.ItemOf(Paragraph.NodeId), view.Tree.SelectedNode);
    });

    [Fact]
    public void Dom_changes_reload_shown_children_and_a_new_document_reloads_the_tree() => Run((view, engine) =>
    {
        LoadToParagraph(view, engine);

        view.HandleMessage(new DomChildrenChanged(Page, Body.NodeId, 2));
        var reload = Assert.IsType<GetDomChildren>(engine.Sent[^1]);
        Assert.Equal(Body.NodeId, reload.ParentNodeId);

        view.HandleMessage(new DomNodeChanged(Page, Paragraph, [new DomAttribute(Paragraph.NodeId, "id", "x")]));
        Assert.Equal("<p id=\"x\">", view.ItemOf(Paragraph.NodeId)!.Text);

        view.HandleMessage(new DomDocumentReplaced(Page));
        Assert.Empty(view.Tree.Nodes);
        Assert.Equal(0, Assert.IsType<GetDomChildren>(engine.Sent[^1]).ParentNodeId);
    });

    [Fact]
    public void Changed_children_keep_the_expanded_subtrees_and_the_selection_and_removed_nodes_are_forgotten() => Run((view, engine) =>
    {
        LoadToParagraph(view, engine);
        var body = view.ItemOf(Body.NodeId)!;
        var paragraph = view.ItemOf(Paragraph.NodeId)!;
        paragraph.Expand();
        var text = new DomNode(15, DomNodeKind.Text, "#text", "Hello", 0);
        view.HandleMessage(new DomChildren(Page, engine.Sent.OfType<GetDomChildren>().Last().RequestId, Paragraph.NodeId, [text], []));
        view.Tree.SelectedNode = paragraph;
        var header = new DomNode(16, DomNodeKind.Element, "header", "", 0);

        // A script inserted a header before the paragraph.
        view.HandleMessage(new DomChildrenChanged(Page, Body.NodeId, 2));
        var reload = Assert.IsType<GetDomChildren>(engine.Sent[^1]);
        view.HandleMessage(new DomChildren(Page, reload.RequestId, Body.NodeId, [header, Paragraph with { ChildCount = 1 }], []));

        Assert.Equal([header.NodeId, Paragraph.NodeId], body.Nodes.Cast<TreeNode>().Select(NodeId));
        Assert.Same(paragraph, view.ItemOf(Paragraph.NodeId));
        Assert.True(paragraph.IsExpanded);
        Assert.Same(view.ItemOf(text.NodeId), Assert.Single(paragraph.Nodes.Cast<TreeNode>()));
        Assert.Equal(Paragraph.NodeId, view.SelectedNodeId);

        // ... and removed the paragraph again.
        view.HandleMessage(new DomChildrenChanged(Page, Body.NodeId, 1));
        view.HandleMessage(new DomChildren(Page, Assert.IsType<GetDomChildren>(engine.Sent[^1]).RequestId, Body.NodeId, [header], []));

        Assert.Equal([header.NodeId], body.Nodes.Cast<TreeNode>().Select(NodeId));
        Assert.Null(view.ItemOf(Paragraph.NodeId));
        Assert.Null(view.ItemOf(text.NodeId));
        Assert.Null(view.SelectedNodeId);
    });

    [Fact]
    public void A_sibling_removed_before_an_expanded_node_keeps_its_item_expanded_and_selected() => Run((view, engine) =>
    {
        LoadToParagraph(view, engine);
        var body = view.ItemOf(Body.NodeId)!;
        var header = new DomNode(16, DomNodeKind.Element, "header", "", 0);
        view.HandleMessage(new DomChildrenChanged(Page, Body.NodeId, 2));
        view.HandleMessage(new DomChildren(Page, Assert.IsType<GetDomChildren>(engine.Sent[^1]).RequestId, Body.NodeId,
            [header, Paragraph with { ChildCount = 1 }], []));
        var paragraph = view.ItemOf(Paragraph.NodeId)!;
        paragraph.Expand();
        var text = new DomNode(15, DomNodeKind.Text, "#text", "Hello", 0);
        view.HandleMessage(new DomChildren(Page, engine.Sent.OfType<GetDomChildren>().Last().RequestId, Paragraph.NodeId, [text], []));
        view.Tree.SelectedNode = paragraph;
        var textItem = view.ItemOf(text.NodeId);
        var styleRequests = engine.Sent.OfType<GetNodeStyles>().Count();

        // A script removed the header before the paragraph.
        view.HandleMessage(new DomChildrenChanged(Page, Body.NodeId, 1));
        view.HandleMessage(new DomChildren(Page, Assert.IsType<GetDomChildren>(engine.Sent[^1]).RequestId, Body.NodeId,
            [Paragraph with { ChildCount = 1 }], []));

        Assert.Same(paragraph, Assert.Single(body.Nodes.Cast<TreeNode>()));
        Assert.Same(paragraph, view.ItemOf(Paragraph.NodeId));
        Assert.True(paragraph.IsExpanded);
        Assert.Same(textItem, Assert.Single(paragraph.Nodes.Cast<TreeNode>()));
        Assert.Same(paragraph, view.Tree.SelectedNode);
        Assert.Equal(Paragraph.NodeId, view.SelectedNodeId);
        Assert.Equal(styleRequests, engine.Sent.OfType<GetNodeStyles>().Count());
        Assert.Null(view.ItemOf(header.NodeId));

        // The paragraph's children still follow the engine (its item has one set of handlers, no stale item takes them).
        var bold = new DomNode(17, DomNodeKind.Element, "b", "", 0);
        view.HandleMessage(new DomChildrenChanged(Page, Paragraph.NodeId, 2));
        view.HandleMessage(new DomChildren(Page, Assert.IsType<GetDomChildren>(engine.Sent[^1]).RequestId, Paragraph.NodeId, [text, bold], []));
        Assert.Equal([text.NodeId, bold.NodeId], paragraph.Nodes.Cast<TreeNode>().Select(NodeId));
    });

    [Fact]
    public void A_removed_selected_node_ends_the_selection_and_no_neighbour_is_selected() => Run((view, engine) =>
    {
        LoadToParagraph(view, engine);
        view.Tree.SelectedNode = view.ItemOf(Paragraph.NodeId);
        var sent = engine.Sent.Count;

        // A script removed the selected paragraph: the tree would select its parent or a sibling on its own.
        view.HandleMessage(new DomChildrenChanged(Page, Body.NodeId, 0));
        view.HandleMessage(new DomChildren(Page, Assert.IsType<GetDomChildren>(engine.Sent[^1]).RequestId, Body.NodeId, [], []));

        Assert.Null(view.SelectedNodeId);
        Assert.Null(view.Tree.SelectedNode);
        Assert.DoesNotContain(engine.Sent.Skip(sent), m => m is GetNodeStyles or GetBoxModel or HighlightNode);
    });

    [Fact]
    public void Stepping_the_history_puts_the_caret_at_the_end_also_for_the_same_text() => Run((view, engine) =>
    {
        view.Tabs.SelectedIndex = 1;
        view.ConsoleInput.Text = "1 + 1";
        view.SubmitConsoleInput();
        view.ConsoleInput.Text = "1 + 1";
        view.ConsoleInput.SelectionStart = 0;

        view.StepHistory(-1);

        Assert.Equal("1 + 1", view.ConsoleInput.Text);
        Assert.Equal(5, view.ConsoleInput.SelectionStart);
    });

    [Fact]
    public void A_new_document_ends_a_running_reveal() => Run((view, engine) =>
    {
        var open = Assert.IsType<GetDomChildren>(engine.Sent[1]);
        view.HandleMessage(new DomChildren(Page, open.RequestId, 0, [Doctype, Html], []));
        view.HandleMessage(new NodeInspected(Page, Paragraph.NodeId, [Html, Body, Paragraph]));

        view.HandleMessage(new DomDocumentReplaced(Page));
        var top = Assert.IsType<GetDomChildren>(engine.Sent[^1]);
        // The new document has nodes with the old ids no more; its top level does not expand anything.
        view.HandleMessage(new DomChildren(Page, top.RequestId, 0, [Doctype with { NodeId = 20 }, Html with { NodeId = 21 }], []));

        Assert.Equal(top, engine.Sent[^1]);
        Assert.Null(view.SelectedNodeId);
    });

    [Fact]
    public void Switching_select_element_off_highlights_the_selection_again() => Run((view, engine) =>
    {
        LoadToParagraph(view, engine);
        view.Tree.SelectedNode = view.ItemOf(Paragraph.NodeId);
        view.InspectButton.Checked = true;

        view.InspectButton.Checked = false;

        Assert.Equal([new SetInspectMode(Page, false), new HighlightNode(Page, Paragraph.NodeId)], engine.Sent.TakeLast(2));
    });

    [Fact]
    public void Closing_turns_the_inspector_off_and_nothing_is_sent_while_closed() => Run((view, engine) =>
    {
        view.IsInspectorOpen = false;
        Assert.Equal(new SetInspectorEnabled(Page, false), engine.Sent[^1]);
        var count = engine.Sent.Count;

        view.HandleMessage(new DomDocumentReplaced(Page));

        Assert.Equal(count, engine.Sent.Count);
    });

    [Fact]
    public void Console_shows_page_lines_by_level_and_evaluate_shows_the_result_and_expands_objects() => Run((view, engine) =>
    {
        view.Tabs.SelectedIndex = 1;
        Assert.Contains(new SetNetworkEnabled(Page, true), engine.Sent);
        view.HandleMessage(new ConsoleMessage(Page, ConsoleLevel.Log, "hello", "https://site.test/js/app.js", 3));
        view.HandleMessage(new ConsoleMessage(Page, ConsoleLevel.Error, "broken", "https://site.test/js/app.js", 7));
        Assert.Contains("hello", Texts(view.ConsoleLines));
        Assert.Contains("app.js:7", Texts(view.ConsoleLines));

        view.LevelFilter.SelectedIndex = 1; // errors only
        Assert.Equal([false, true], view.ConsoleLines.Controls.Cast<Control>().Select(c => c.Visible));
        view.LevelFilter.SelectedIndex = 0;

        view.ConsoleInput.Text = "1 + 1";
        view.SubmitConsoleInput();
        var evaluate = Assert.IsType<EvaluateScript>(engine.Sent[^1]);
        Assert.Equal("1 + 1", evaluate.Expression);
        Assert.Equal("", view.ConsoleInput.Text);
        view.HandleMessage(new ScriptEvaluated(Page, evaluate.RequestId, new RemoteValue("number", null, null, "2", "2", null, null), null));
        Assert.Equal("2", Texts(view.ConsoleLines)[^1]);

        // An object: a tree whose item asks for the properties when expanded.
        view.ConsoleInput.Text = "({ a: 1 })";
        view.SubmitConsoleInput();
        var second = Assert.IsType<EvaluateScript>(engine.Sent[^1]);
        view.HandleMessage(new ScriptEvaluated(Page, second.RequestId, new RemoteValue("object", null, "Object", "Object", null, null, "obj-1"), null));
        var item = view.ConsoleLines.Controls.OfType<TreeView>().Single().Nodes[0];
        Assert.Equal("Object", item.Text);
        item.Expand();
        var properties = Assert.IsType<GetRemoteProperties>(engine.Sent[^1]);
        Assert.Equal("obj-1", properties.ObjectId);
        view.HandleMessage(new RemoteProperties(Page, properties.RequestId,
            [new RemoteProperty("a", new RemoteValue("number", null, null, "1", "1", null, null), true, true, true, true)], null));
        Assert.Equal(["a: 1"], item.Nodes.Cast<TreeNode>().Select(n => n.Text));
        Assert.True(item.IsExpanded);

        Screenshot(view, 1, "inspector-console.png");

        // The history: Up brings the last expression back, with the caret at its end.
        view.StepHistory(-1);
        Assert.Equal("({ a: 1 })", view.ConsoleInput.Text);
        view.StepHistory(-1);
        Assert.Equal("1 + 1", view.ConsoleInput.Text);
        Assert.Equal(5, view.ConsoleInput.SelectionStart);
    });

    [Fact]
    public void Network_rows_appear_in_order_and_the_detail_shows_headers_and_the_response() => Run((view, engine) =>
    {
        view.Tabs.SelectedIndex = 2;
        view.HandleMessage(new NetworkRequestStarted(Page, 1, "GET", "https://site.test/", NetworkResourceType.Document, "", 0));
        view.HandleMessage(new NetworkRequestStarted(Page, 2, "GET", "https://site.test/css/site.css", NetworkResourceType.Stylesheet,
            "https://site.test/", 0));
        view.HandleMessage(new NetworkRequestStarted(Page, 3, "GET", "https://site.test/missing.png", NetworkResourceType.Image,
            "https://site.test/", 0));
        view.HandleMessage(new NetworkResponseReceived(Page, 2, "https://site.test/css/site.css", 200, "OK", "text/css",
            [new NetworkHeader("Content-Type", "text/css")]));
        view.HandleMessage(new NetworkRequestFinished(Page, 2, 1500, 4, 6));
        view.HandleMessage(new NetworkRequestFailed(Page, 3, "Connection refused", false, 2));

        Assert.Equal([1L, 2L, 3L], RequestIds(view));
        var rows = view.Requests.Items.Cast<ListViewItem>().ToList();
        Assert.Equal(["site.css", "GET", "200", "stylesheet", "1.5 kB", "6 ms"], Cells(rows[1]));
        Assert.Equal("(pending)", Cells(rows[0])[2]);
        Assert.Equal("(failed)", Cells(rows[2])[2]);

        view.TypeFilter.SelectedIndex = 1 + (int)NetworkResourceType.Image;
        Assert.Equal([3L], RequestIds(view));
        view.TypeFilter.SelectedIndex = 0;
        Assert.Equal([1L, 2L, 3L], RequestIds(view));

        view.Requests.Items[1].Selected = true;
        var body = Assert.IsType<GetResponseBody>(engine.Sent[^1]);
        Assert.Equal(2, body.NetworkRequestId);
        view.HandleMessage(new ResponseBody(Page, body.RequestId, 2, true, "text/css", "p { color: red }"u8.ToArray()));
        var detail = string.Join("\n", Texts(view.RequestDetail));
        Assert.Contains("Request URL: https://site.test/css/site.css", detail);
        Assert.Contains("Content-Type: text/css", detail);
        Assert.Contains("p { color: red }", detail);

        Screenshot(view, 2, "inspector-network.png");

        // A navigation clears the log unless it is preserved.
        view.PreserveLog.Checked = true;
        view.HandleMessage(new NavigationStarted(Page, new NavigationId(2), "https://site.test/next"));
        Assert.Equal(3, view.Requests.Items.Count);
        view.PreserveLog.Checked = false;
        view.HandleMessage(new NavigationStarted(Page, new NavigationId(3), "https://site.test/next"));
        Assert.Empty(view.Requests.Items);
    });

    [Fact]
    public void Sources_lists_scripts_sets_breakpoints_and_shows_a_pause_with_stack_scopes_and_steps() => Run((view, engine) =>
    {
        const string Url = "https://site.test/js/app.js";
        view.Tabs.SelectedIndex = 3;
        Assert.Contains(new SetDebuggerEnabled(Page, true), engine.Sent);
        Assert.True(view.NoScriptsHint.Visible);
        view.HandleMessage(new DebuggerScriptParsed(Page, "1.1", Url, "function twice(a) {\n  return a * 2;\n}\ntwice(1);", 0));
        view.HandleMessage(new DebuggerScriptParsed(Page, "1.2", "https://site.test/page.html", "var inline = 1;", 9));

        Assert.False(view.NoScriptsHint.Visible);
        Assert.Equal(["app.js", "page.html (10)"], view.ScriptList.Items.Cast<DevToolsView.ScriptItem>().Select(i => i.Label));
        Assert.Equal(4, view.SourceLines.Items.Count);

        view.ToggleBreakpoint(2);
        Assert.Equal(new SetBreakpoint(Page, Url, 2, 0), engine.Sent[^1]);
        Assert.Equal([(Url, 2)], view.Breakpoints);

        var unknown = new RemoteValue("undefined", null, null, null, null, null, null);
        var local = new RemoteValue("object", null, "Object", "Object", null, null, "scope-1");
        view.Tabs.SelectedIndex = 0;
        view.HandleMessage(new DebuggerPaused(Page, PauseReason.Breakpoint,
            [new DebugCallFrame("twice", "1.1", Url, 2, 3, unknown), new DebugCallFrame("", "1.1", Url, 4, 1, unknown)],
            [new DebugScope(0, DebugScopeKind.Local, local), new DebugScope(0, DebugScopeKind.Global, local with { ObjectId = "scope-2" })],
            null));

        Assert.Equal(3, view.Tabs.SelectedIndex);
        Assert.True(view.PausedText.Visible);
        Assert.Equal("Paused on breakpoint", view.PausedText.Text);
        Assert.Equal(["twice   app.js:2", "(anonymous)   app.js:4"], view.CallStack.Items.Cast<string>());
        Assert.Equal(["Local", "Global"], view.Scopes.Nodes.Cast<TreeNode>().Select(n => n.Text));
        Assert.Equal(new GetRemoteProperties(Page, ((GetRemoteProperties)engine.Sent[^1]).RequestId, "scope-1", true), engine.Sent[^1]);
        view.HandleMessage(new RemoteProperties(Page, ((GetRemoteProperties)engine.Sent[^1]).RequestId,
            [new RemoteProperty("a", new RemoteValue("number", null, null, "1", "1", null, null), true, true, true, true)], null));
        var current = view.SourceLines.Items.Cast<ListViewItem>().Single(row => row.SubItems[1].BackColor != view.SourceLines.Items[0].SubItems[1].BackColor);
        Assert.Equal(2, current.Tag);

        Screenshot(view, 3, "inspector-sources.png");

        // F10 steps over while paused, wherever the focus is in the inspector.
        var key = Message.Create(view.Handle, 0x0100 /* WM_KEYDOWN */, (nint)Keys.F10, 0);
        Assert.True(view.PreProcessMessage(ref key));
        Assert.Equal(new ResumeScript(Page, ResumeAction.StepOver), engine.Sent[^1]);

        // The console evaluates on the selected frame while paused.
        view.CallStack.SelectedIndex = 1;
        view.ConsoleInput.Text = "a";
        view.SubmitConsoleInput();
        Assert.Equal(1, Assert.IsType<EvaluateOnCallFrame>(engine.Sent[^1]).FrameIndex);

        view.Step(ResumeAction.StepOver);
        Assert.Equal(new ResumeScript(Page, ResumeAction.StepOver), engine.Sent[^1]);
        view.ResumeOrPause();
        Assert.Equal(new ResumeScript(Page, ResumeAction.Resume), engine.Sent[^1]);

        view.HandleMessage(new DebuggerResumed(Page));
        Assert.False(view.PausedText.Visible);
        Assert.Empty(view.CallStack.Items);
        view.ResumeOrPause();
        Assert.Equal(new PauseScript(Page), engine.Sent[^1]);

        view.ToggleBreakpoint(2);
        Assert.Equal(new RemoveBreakpoint(Page, Url, 2, 0), engine.Sent[^1]);

        // Closing while paused ends the pause in the view; after reopening F8 pauses and the console evaluates in the page.
        view.HandleMessage(new DebuggerPaused(Page, PauseReason.Breakpoint, [new DebugCallFrame("twice", "1.1", Url, 2, 3, unknown)],
            [new DebugScope(0, DebugScopeKind.Local, local)], null));
        Assert.True(view.PausedText.Visible);
        view.IsInspectorOpen = false;
        view.IsInspectorOpen = true;
        Assert.False(view.PausedText.Visible);
        Assert.Empty(view.CallStack.Items);
        Assert.Empty(view.Scopes.Nodes);
        view.ResumeOrPause();
        Assert.Equal(new PauseScript(Page), engine.Sent[^1]);
        view.ConsoleInput.Text = "1";
        view.SubmitConsoleInput();
        Assert.IsType<EvaluateScript>(engine.Sent[^1]);
        view.HandleMessage(new DebuggerScriptParsed(Page, "2.1", Url, "function twice(a) {\n  return a * 2;\n}\ntwice(1);", 0));

        // Closing turns the engine's debugger off; reopening sends the breakpoints and the exception choice again.
        view.ToggleBreakpoint(3);
        view.ExceptionMode.SelectedIndex = 2;
        Assert.Equal(new SetPauseOnExceptions(Page, PauseOnExceptions.All), engine.Sent[^1]);
        view.IsInspectorOpen = false;
        Assert.Contains(new SetDebuggerEnabled(Page, false), engine.Sent);
        var before = engine.Sent.Count;
        view.IsInspectorOpen = true;
        var reopened = engine.Sent.Skip(before).ToList();
        Assert.Contains(new SetDebuggerEnabled(Page, true), reopened);
        Assert.Contains(new SetBreakpoint(Page, Url, 3, 0), reopened);
        Assert.Contains(new SetPauseOnExceptions(Page, PauseOnExceptions.All), reopened);
    });

    [Fact]
    public void Performance_polls_only_while_selected_and_shows_the_rates_the_last_frame_and_the_long_tasks() => Run((view, engine) =>
    {
        Assert.Empty(engine.Sent.OfType<GetPerformanceMetrics>());
        Assert.Equal("Performance", view.Tabs.TabPages[4].Text);

        view.Tabs.SelectedIndex = 4;
        var first = Assert.Single(engine.Sent.OfType<GetPerformanceMetrics>());
        view.HandleMessage(Metrics(first.RequestId, new PerformanceCounters(1000, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), default,
            [new LongTask(1, 900, 75, LongTaskKind.Script, "https://site.test/js/app.js")]));
        Assert.Equal(["75 ms", "Script", "app.js"], Cells(Assert.Single(view.LongTasks.Items.Cast<ListViewItem>()))[1..]);

        // The next snapshot comes about a second later, on the view's own clock.
        Pump(() => engine.Sent.OfType<GetPerformanceMetrics>().Count() == 2);
        var second = engine.Sent.OfType<GetPerformanceMetrics>().Last();
        view.HandleMessage(Metrics(second.RequestId, new PerformanceCounters(2000, 60, 10, 4, 8, 4, 12, 30, 40, 120, 250),
            new FramePhaseTimings(1, 2, 3, 4),
            [new LongTask(1, 900, 75, LongTaskKind.Script, "https://site.test/js/app.js"), new LongTask(2, 1500, 120, LongTaskKind.StyleLayout, "")]));

        Assert.Equal("60", view.PerformanceValue("Frames per second"));
        Assert.Equal("120.0 ms/s", view.PerformanceValue("Script"));
        Assert.Equal("8.0 ms/s", view.PerformanceValue("Style"));
        Assert.Equal("12.0 ms/s", view.PerformanceValue("Layout"));
        Assert.Equal("30.0 ms/s", view.PerformanceValue("Paint"));
        Assert.Equal("40.0 ms/s", view.PerformanceValue("Raster"));
        Assert.Equal("style 1 ms · layout 2 ms · paint 3 ms · raster 4 ms", view.PerformanceValue("Last frame"));
        var tasks = view.LongTasks.Items.Cast<ListViewItem>().Select(Cells).ToList();
        Assert.Equal([["120 ms", "Style and layout", ""], ["75 ms", "Script", "app.js"]], tasks.Select(t => t[1..]));
        Assert.All(tasks, t => Assert.Matches(@"^\d\d:\d\d:\d\d\.\d{3}$", t[0]));

        Screenshot(view, 4, "inspector-performance.png");

        view.PerformanceClear.PerformClick();
        Assert.Empty(view.LongTasks.Items);

        // Another tab stops the polling.
        view.Tabs.SelectedIndex = 0;
        Assert.False(view.Inspector.Performance.IsActive);
        Assert.False(view.Inspector.Memory.IsActive);
    });

    [Fact]
    public void Memory_polls_only_while_selected_and_shows_the_process_and_page_figures_with_unknown_values_as_a_dash() => Run((view, engine) =>
    {
        Assert.Equal("Memory", view.Tabs.TabPages[5].Text);
        Assert.All(view.ProcessRows.Concat(view.PageRows), row => Assert.Equal("–", row.Value));

        view.Tabs.SelectedIndex = 5;
        Assert.True(view.Inspector.Memory.IsActive);
        Assert.False(view.Inspector.Performance.IsActive);
        var request = Assert.Single(engine.Sent.OfType<GetPerformanceMetrics>());
        view.HandleMessage(new PerformanceMetricsReported(Page, request.RequestId, new PerformanceCounters(1000, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
            default, [], new PageContentCounts(2, 12_345, 40, 1, 3, null, 1, 480_000),
            new EngineProcessMemory(1_500_000_000, 120_000_000, 45_000_000, 900_000_000, 12, 3, 1, 0.4f)));

        Assert.Equal(
            [
                ("Working set", "1.5 GB"), ("Private bytes", "120 MB"), ("Managed heap", "45 MB"), ("Allocated in total", "900 MB"),
                ("Garbage collections (gen 0 / 1 / 2)", "12 / 3 / 1"), ("GC pause time", "0.4 %"),
            ],
            view.ProcessRows);
        Assert.Equal(
            [
                ("Documents", "2"), ("DOM nodes", "12,345"), ("Event listeners", "40"), ("Workers", "1"), ("Decoded images", "3 (–)"),
                ("Canvas surfaces", "1 (480 kB)"),
            ],
            view.PageRows);
        Assert.Contains("Process", Texts(view.MemoryPanel));
        Assert.Contains("Page", Texts(view.MemoryPanel));

        Screenshot(view, 5, "inspector-memory.png");

        // Closing the inspector stops the polling too.
        view.IsInspectorOpen = false;
        var before = engine.Sent.Count;
        view.Tabs.SelectedIndex = 4;
        Assert.Equal(before, engine.Sent.Count);
    });

    private static PerformanceMetricsReported Metrics(long requestId, PerformanceCounters counters, FramePhaseTimings lastFrame, LongTask[] tasks) =>
        new(Page, requestId, counters, lastFrame, tasks, new PageContentCounts(1, 10, 0, 0, 0, 0, 0, 0),
            new EngineProcessMemory(1, 1, 1, 1, 0, 0, 0, 0));

    private static void LoadToParagraph(DevToolsView view, ScriptedEngineConnection engine)
    {
        var open = Assert.IsType<GetDomChildren>(engine.Sent[1]);
        view.HandleMessage(new DomChildren(Page, open.RequestId, 0, [Doctype, Html], []));
        view.ItemOf(Html.NodeId)!.Expand();
        view.HandleMessage(new DomChildren(Page, engine.Sent.OfType<GetDomChildren>().Last().RequestId, Html.NodeId, [Head, Body], []));
        view.ItemOf(Body.NodeId)!.Expand();
        view.HandleMessage(new DomChildren(Page, engine.Sent.OfType<GetDomChildren>().Last().RequestId, Body.NodeId, [Paragraph], []));
    }

    private static long NodeId(TreeNode item) => ((DomTreeNode)item.Tag!).NodeId;

    private static List<long> RequestIds(DevToolsView view) =>
        [.. view.Requests.Items.Cast<ListViewItem>().Select(i => ((NetworkRequestRow)i.Tag!).Started.NetworkRequestId)];

    private static List<string> Cells(ListViewItem item) => [.. item.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => s.Text)];

    private static List<Label> Labels(Control root) =>
        [.. root.Controls.Cast<Control>().SelectMany(c => c is Label label ? new List<Label> { label } : Labels(c))];

    private static List<string> Texts(Control root) => [.. Labels(root).Select(l => l.Text)];

    /// <summary>Moves the mouse over a control, as Windows does (WM_MOUSEMOVE with the client point).</summary>
    private static void MouseMove(Control control, int x, int y) => SendMessage(control.Handle, 0x0200, 0, (y << 16) | (x & 0xFFFF));

    /// <summary>Shows a tab and saves the window as <c>screenshots/winforms/&lt;name&gt;</c>.</summary>
    private static void Screenshot(DevToolsView view, int tab, string name)
    {
        view.Tabs.SelectedIndex = tab;
        var form = view.FindForm()!;
        for (var i = 0; i < 5; i++)
        {
            Application.DoEvents();
        }

        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
        var folder = Path.Combine(ScreenshotFolder, "winforms");
        Directory.CreateDirectory(folder);
        bitmap.Save(Path.Combine(folder, name), ImageFormat.Png);
    }

    private static void Run(Action<DevToolsView, ScriptedEngineConnection> test)
    {
        var engine = new ScriptedEngineConnection();
        RunOnUiThread(() =>
        {
            var view = new DevToolsView { Connection = engine, Page = Page, Dock = DockStyle.Fill };
            using var form = new Form
            {
                StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), ClientSize = new Size(1000, 420), Text = "DevTools",
            };
            form.Controls.Add(view);
            form.Show();
            // The tab strip has the focus, so the tree does not select its first node on its own.
            view.Tabs.Focus();
            Application.DoEvents();
            view.IsInspectorOpen = true;
            try
            {
                test(view, engine);
            }
            finally
            {
                form.Close();
            }
        });
        engine.Complete();
    }
}
