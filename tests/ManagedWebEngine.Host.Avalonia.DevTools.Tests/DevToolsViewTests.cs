using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.Avalonia.DevTools.Tests;

/// <summary>
/// The inspector in a headless window against the scripted engine connection: what it sends, and what it shows for the
/// engine's answers, which the test passes to <see cref="DevToolsView.HandleMessage"/> as the host would.
/// </summary>
public sealed class DevToolsViewTests
{
    // One headless Avalonia session for the test run; not disposed (disposing waits for its dispatcher thread forever).
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(TestApp));

    private static readonly PageId Page = new(1);

    private static readonly DomNode Doctype = new(10, DomNodeKind.DocumentType, "html", "", 0);
    private static readonly DomNode Html = new(11, DomNodeKind.Element, "html", "", 2);
    private static readonly DomNode Head = new(12, DomNodeKind.Element, "head", "", 0);
    private static readonly DomNode Body = new(13, DomNodeKind.Element, "body", "", 1);
    private static readonly DomNode Paragraph = new(14, DomNodeKind.Element, "p", "", 1);

    [Fact]
    public Task Opening_loads_the_top_level_and_expanding_a_node_asks_for_its_children() => Run((view, engine) =>
    {
        var open = Assert.IsType<GetDomChildren>(engine.Sent[1]);
        Assert.Equal(new SetInspectorEnabled(Page, true), engine.Sent[0]);
        Assert.Equal(0, open.ParentNodeId);
        view.HandleMessage(new DomChildren(Page, open.RequestId, 0, [Doctype, Html], []));

        Assert.Equal(2, view.Tree.Items.Count);
        var html = view.ItemOf(Html.NodeId)!;
        Assert.Single(html.Items); // the placeholder until expanded

        html.IsExpanded = true;
        var request = Assert.IsType<GetDomChildren>(engine.Sent[^1]);
        Assert.Equal(Html.NodeId, request.ParentNodeId);
        view.HandleMessage(new DomChildren(Page, request.RequestId, Html.NodeId, [Head, Body],
            [new DomAttribute(Body.NodeId, "class", "main")]));

        Assert.Equal([Head.NodeId, Body.NodeId], html.Items.Cast<TreeViewItem>().Select(i => (long)i.Tag!));
        Assert.Equal("<body class=\"main\">", HeaderText(view.ItemOf(Body.NodeId)!));
    });

    [Fact]
    public Task Selecting_a_node_asks_for_its_styles_and_box_and_highlights_it_and_the_style_pane_shows_them() => Run((view, engine) =>
    {
        LoadToParagraph(view, engine);

        view.Tree.SelectedItem = view.ItemOf(Paragraph.NodeId);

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
        var overridden = Blocks(view.StylesPanel).Single(t => t.Text == "  margin-top: 16px;");
        Assert.Equal(TextDecorations.Strikethrough, overridden.TextDecorations);
    });

    [Fact]
    public Task Hovering_a_node_highlights_it_and_leaving_goes_back_to_the_selection() => Run((view, engine) =>
    {
        LoadToParagraph(view, engine);
        var body = view.ItemOf(Body.NodeId)!;

        var window = (Window)TopLevel.GetTopLevel(view)!;
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            window.UpdateLayout();
        }


        var header = (Border)body.Header!;
        var center = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), window)!.Value;

        window.MouseMove(center);
        Assert.Equal(new HighlightNode(Page, Body.NodeId), engine.Sent[^1]);

        window.MouseMove(new Point(790, 390));
        Assert.Equal(new ClearHighlight(Page), engine.Sent[^1]);
    });

    [Fact]
    public Task Select_element_mode_is_sent_and_an_inspected_element_is_revealed_and_selected() => Run((view, engine) =>
    {
        var open = Assert.IsType<GetDomChildren>(engine.Sent[1]);
        view.HandleMessage(new DomChildren(Page, open.RequestId, 0, [Doctype, Html], []));

        view.InspectButton.IsChecked = true;
        Assert.Equal(new SetInspectMode(Page, true), engine.Sent[^1]);

        view.HandleMessage(new NodeInspected(Page, Paragraph.NodeId, [Html, Body, Paragraph]));
        Assert.False(view.InspectButton.IsChecked);
        var htmlChildren = engine.Sent.OfType<GetDomChildren>().Last();
        Assert.Equal(Html.NodeId, htmlChildren.ParentNodeId);
        view.HandleMessage(new DomChildren(Page, htmlChildren.RequestId, Html.NodeId, [Head, Body], []));
        var bodyChildren = engine.Sent.OfType<GetDomChildren>().Last();
        Assert.Equal(Body.NodeId, bodyChildren.ParentNodeId);
        view.HandleMessage(new DomChildren(Page, bodyChildren.RequestId, Body.NodeId, [Paragraph], []));

        Assert.Equal(Paragraph.NodeId, view.SelectedNodeId);
        Assert.Same(view.ItemOf(Paragraph.NodeId), view.Tree.SelectedItem);
    });

    [Fact]
    public Task Dom_changes_reload_shown_children_and_a_new_document_reloads_the_tree() => Run((view, engine) =>
    {
        LoadToParagraph(view, engine);

        view.HandleMessage(new DomChildrenChanged(Page, Body.NodeId, 2));
        var reload = Assert.IsType<GetDomChildren>(engine.Sent[^1]);
        Assert.Equal(Body.NodeId, reload.ParentNodeId);

        view.HandleMessage(new DomNodeChanged(Page, Paragraph, [new DomAttribute(Paragraph.NodeId, "id", "x")]));
        Assert.Equal("<p id=\"x\">", HeaderText(view.ItemOf(Paragraph.NodeId)!));

        view.HandleMessage(new DomDocumentReplaced(Page));
        Assert.Empty(view.Tree.Items);
        Assert.Equal(0, Assert.IsType<GetDomChildren>(engine.Sent[^1]).ParentNodeId);
    });

    [Fact]
    public Task Changed_children_keep_the_expanded_subtrees_and_the_selection_and_removed_nodes_are_forgotten() => Run((view, engine) =>
    {
        LoadToParagraph(view, engine);
        var body = view.ItemOf(Body.NodeId)!;
        var paragraph = view.ItemOf(Paragraph.NodeId)!;
        paragraph.IsExpanded = true;
        var text = new DomNode(15, DomNodeKind.Text, "#text", "Hello", 0);
        view.HandleMessage(new DomChildren(Page, engine.Sent.OfType<GetDomChildren>().Last().RequestId, Paragraph.NodeId, [text], []));
        view.Tree.SelectedItem = paragraph;
        var header = new DomNode(16, DomNodeKind.Element, "header", "", 0);

        // A script inserted a header before the paragraph.
        view.HandleMessage(new DomChildrenChanged(Page, Body.NodeId, 2));
        var reload = Assert.IsType<GetDomChildren>(engine.Sent[^1]);
        view.HandleMessage(new DomChildren(Page, reload.RequestId, Body.NodeId, [header, Paragraph with { ChildCount = 1 }], []));

        Assert.Equal([header.NodeId, Paragraph.NodeId], body.Items.Cast<TreeViewItem>().Select(i => (long)i.Tag!));
        Assert.Same(paragraph, view.ItemOf(Paragraph.NodeId));
        Assert.True(paragraph.IsExpanded);
        Assert.Same(view.ItemOf(text.NodeId), Assert.Single(paragraph.Items));
        Assert.Equal(Paragraph.NodeId, view.SelectedNodeId);

        // ... and removed the paragraph again.
        view.HandleMessage(new DomChildrenChanged(Page, Body.NodeId, 1));
        view.HandleMessage(new DomChildren(Page, Assert.IsType<GetDomChildren>(engine.Sent[^1]).RequestId, Body.NodeId, [header], []));

        Assert.Equal([header.NodeId], body.Items.Cast<TreeViewItem>().Select(i => (long)i.Tag!));
        Assert.Null(view.ItemOf(Paragraph.NodeId));
        Assert.Null(view.ItemOf(text.NodeId));
        Assert.Null(view.SelectedNodeId);
    });

    [Fact]
    public Task A_sibling_removed_before_an_expanded_node_keeps_its_item_expanded_and_selected() => Run((view, engine) =>
    {
        LoadToParagraph(view, engine);
        var body = view.ItemOf(Body.NodeId)!;
        var header = new DomNode(16, DomNodeKind.Element, "header", "", 0);
        view.HandleMessage(new DomChildrenChanged(Page, Body.NodeId, 2));
        view.HandleMessage(new DomChildren(Page, Assert.IsType<GetDomChildren>(engine.Sent[^1]).RequestId, Body.NodeId,
            [header, Paragraph with { ChildCount = 1 }], []));
        var paragraph = view.ItemOf(Paragraph.NodeId)!;
        paragraph.IsExpanded = true;
        var text = new DomNode(15, DomNodeKind.Text, "#text", "Hello", 0);
        view.HandleMessage(new DomChildren(Page, engine.Sent.OfType<GetDomChildren>().Last().RequestId, Paragraph.NodeId, [text], []));
        view.Tree.SelectedItem = paragraph;
        var textItem = view.ItemOf(text.NodeId);

        // A script removed the header before the paragraph.
        view.HandleMessage(new DomChildrenChanged(Page, Body.NodeId, 1));
        view.HandleMessage(new DomChildren(Page, Assert.IsType<GetDomChildren>(engine.Sent[^1]).RequestId, Body.NodeId,
            [Paragraph with { ChildCount = 1 }], []));

        Assert.Same(paragraph, Assert.Single(body.Items));
        Assert.Same(paragraph, view.ItemOf(Paragraph.NodeId));
        Assert.True(paragraph.IsExpanded);
        Assert.Same(textItem, Assert.Single(paragraph.Items));
        Assert.Same(paragraph, view.Tree.SelectedItem);
        Assert.Equal(Paragraph.NodeId, view.SelectedNodeId);
        Assert.Null(view.ItemOf(header.NodeId));

        // The paragraph's children still follow the engine (its item has one set of handlers, no stale item takes them).
        var bold = new DomNode(17, DomNodeKind.Element, "b", "", 0);
        view.HandleMessage(new DomChildrenChanged(Page, Paragraph.NodeId, 2));
        view.HandleMessage(new DomChildren(Page, Assert.IsType<GetDomChildren>(engine.Sent[^1]).RequestId, Paragraph.NodeId, [text, bold], []));
        Assert.Equal([text.NodeId, bold.NodeId], paragraph.Items.Cast<TreeViewItem>().Select(i => (long)i.Tag!));
    });

    [Fact]
    public Task Stepping_the_history_puts_the_caret_at_the_end_also_for_the_same_text() => Run((view, engine) =>
    {
        view.ConsoleInput.Text = "1 + 1";
        view.SubmitConsoleInput();
        view.ConsoleInput.Text = "1 + 1";
        view.ConsoleInput.CaretIndex = 0;

        view.StepHistory(-1);

        Assert.Equal("1 + 1", view.ConsoleInput.Text);
        Assert.Equal(5, view.ConsoleInput.CaretIndex);
    });

    [Fact]
    public Task Switching_select_element_off_highlights_the_selection_again() => Run((view, engine) =>
    {
        LoadToParagraph(view, engine);
        view.Tree.SelectedItem = view.ItemOf(Paragraph.NodeId);
        view.InspectButton.IsChecked = true;

        view.InspectButton.IsChecked = false;

        Assert.Equal([new SetInspectMode(Page, false), new HighlightNode(Page, Paragraph.NodeId)], engine.Sent.TakeLast(2));
    });

    [Fact]
    public Task A_new_document_ends_a_running_reveal() => Run((view, engine) =>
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
    public Task Closing_turns_the_inspector_off_and_nothing_is_sent_while_closed() => Run((view, engine) =>
    {
        view.IsInspectorOpen = false;
        Assert.Equal(new SetInspectorEnabled(Page, false), engine.Sent[^1]);
        var count = engine.Sent.Count;

        view.HandleMessage(new DomDocumentReplaced(Page));

        Assert.Equal(count, engine.Sent.Count);
    });

    private static void LoadToParagraph(DevToolsView view, ScriptedEngineConnection engine)
    {
        var open = Assert.IsType<GetDomChildren>(engine.Sent[1]);
        view.HandleMessage(new DomChildren(Page, open.RequestId, 0, [Doctype, Html], []));
        view.ItemOf(Html.NodeId)!.IsExpanded = true;
        view.HandleMessage(new DomChildren(Page, engine.Sent.OfType<GetDomChildren>().Last().RequestId, Html.NodeId, [Head, Body], []));
        view.ItemOf(Body.NodeId)!.IsExpanded = true;
        view.HandleMessage(new DomChildren(Page, engine.Sent.OfType<GetDomChildren>().Last().RequestId, Body.NodeId, [Paragraph], []));
    }

    [Fact]
    public Task Console_shows_page_lines_by_level_and_evaluate_shows_the_result_and_expands_objects() => Run((view, engine) =>
    {
        Assert.Contains(new SetNetworkEnabled(Page, true), engine.Sent);
        view.HandleMessage(new ConsoleMessage(Page, ConsoleLevel.Log, "hello", "https://site.test/js/app.js", 3));
        view.HandleMessage(new ConsoleMessage(Page, ConsoleLevel.Error, "broken", "https://site.test/js/app.js", 7));
        Assert.Contains("hello", Texts(view.ConsoleLines));
        Assert.Contains("app.js:7", Texts(view.ConsoleLines));

        view.LevelFilter.SelectedIndex = 1; // errors only
        Assert.Equal([false, true], view.ConsoleLines.Children.Select(c => c.IsVisible));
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
        var item = view.ConsoleLines.GetLogicalDescendants().OfType<TreeViewItem>().Single(i => (string?)i.Header == "Object");
        item.IsExpanded = true;
        var properties = Assert.IsType<GetRemoteProperties>(engine.Sent[^1]);
        Assert.Equal("obj-1", properties.ObjectId);
        view.HandleMessage(new RemoteProperties(Page, properties.RequestId,
            [new RemoteProperty("a", new RemoteValue("number", null, null, "1", "1", null, null), true, true, true, true)], null));
        Assert.Equal(["a: 1"], item.Items.OfType<TreeViewItem>().Select(i => (string?)i.Header));

        // The history: Up brings the last expression back.
        view.StepHistory(-1);
        Assert.Equal("({ a: 1 })", view.ConsoleInput.Text);
        view.StepHistory(-1);
        Assert.Equal("1 + 1", view.ConsoleInput.Text);
    });

    [Fact]
    public Task Network_rows_appear_in_order_and_the_detail_shows_headers_and_the_response() => Run((view, engine) =>
    {
        view.HandleMessage(new NetworkRequestStarted(Page, 1, "GET", "https://site.test/", NetworkResourceType.Document, "", 0));
        view.HandleMessage(new NetworkRequestStarted(Page, 2, "GET", "https://site.test/css/site.css", NetworkResourceType.Stylesheet,
            "https://site.test/", 0));
        view.HandleMessage(new NetworkRequestStarted(Page, 3, "GET", "https://site.test/missing.png", NetworkResourceType.Image,
            "https://site.test/", 0));
        view.HandleMessage(new NetworkResponseReceived(Page, 2, "https://site.test/css/site.css", 200, "OK", "text/css",
            [new NetworkHeader("Content-Type", "text/css")]));
        view.HandleMessage(new NetworkRequestFinished(Page, 2, 1500, 4, 6));
        view.HandleMessage(new NetworkRequestFailed(Page, 3, "Connection refused", false, 2));

        var rows = view.Requests.Items.Cast<ListBoxItem>().ToList();
        Assert.Equal([1L, 2L, 3L], rows.Select(r => (long)r.Tag!));
        Assert.Equal(["site.css", "GET", "200", "stylesheet", "1.5 kB", "6 ms"], Texts(rows[1]));
        Assert.Equal("(pending)", Texts(rows[0])[2]);
        Assert.Equal("(failed)", Texts(rows[2])[2]);

        view.TypeFilter.SelectedIndex = 1 + (int)NetworkResourceType.Image;
        Assert.Equal([false, false, true], rows.Select(r => r.IsVisible));
        view.TypeFilter.SelectedIndex = 0;

        view.Requests.SelectedItem = rows[1];
        var body = Assert.IsType<GetResponseBody>(engine.Sent[^1]);
        Assert.Equal(2, body.NetworkRequestId);
        view.HandleMessage(new ResponseBody(Page, body.RequestId, 2, true, "text/css", "p { color: red }"u8.ToArray()));
        var detail = string.Join("\n", view.RequestDetail.Children.OfType<TextBlock>().Select(t =>
            t.Inlines is { Count: > 0 } inlines ? string.Concat(inlines.OfType<global::Avalonia.Controls.Documents.Run>().Select(r => r.Text)) : t.Text));
        Assert.Contains("Request URL: https://site.test/css/site.css", detail);
        Assert.Contains("Content-Type: text/css", detail);
        Assert.Contains("p { color: red }", detail);

        // A navigation clears the log unless it is preserved.
        view.PreserveLog.IsChecked = true;
        view.HandleMessage(new NavigationStarted(Page, new NavigationId(2), "https://site.test/next"));
        Assert.Equal(3, view.Requests.Items.Count);
        view.PreserveLog.IsChecked = false;
        view.HandleMessage(new NavigationStarted(Page, new NavigationId(3), "https://site.test/next"));
        Assert.Empty(view.Requests.Items);
    });

    [Fact]
    public Task Performance_polls_while_its_tab_is_selected_and_shows_the_rates_the_last_frame_and_the_long_tasks() => Run((view, engine) =>
    {
        var performance = view.Inspector.Performance;
        Assert.Empty(engine.Sent.OfType<GetPerformanceMetrics>());

        view.Tabs.SelectedIndex = 4;
        Assert.True(performance.IsActive);
        Assert.False(view.Inspector.Memory.IsActive);
        var first = Assert.Single(engine.Sent.OfType<GetPerformanceMetrics>());
        view.HandleMessage(Metrics(first.RequestId, 1000, frames: 10, scriptMs: 100,
            [new LongTask(1, 400, 205, LongTaskKind.Script, "https://site.test/app.js"), new LongTask(2, 900, 60, LongTaskKind.StyleLayout, "")]));

        Assert.Equal("style 1 ms, layout 2 ms, paint 3 ms, raster 4 ms", view.PerformanceValue("Last frame"));
        var rows = view.LongTasks.Items.Cast<ListBoxItem>().ToList();
        Assert.Equal([2L, 1L], rows.Select(r => (long)r.Tag!));
        Assert.Equal(["60 ms", "Style & layout", "–"], Texts(rows[0])[1..]);
        Assert.Equal(["205 ms", "Script", "https://site.test/app.js"], Texts(rows[1])[1..]);

        // Another tab stops the polling; coming back asks again at once (the timer's once-a-second requests are the core's
        // tests, on a manual clock). The rates come from the two snapshots.
        view.Tabs.SelectedIndex = 1;
        Assert.False(performance.IsActive);
        view.Tabs.SelectedIndex = 4;
        Assert.Equal(2, engine.Sent.OfType<GetPerformanceMetrics>().Count());
        var second = engine.Sent.OfType<GetPerformanceMetrics>().Last();
        Assert.Equal("–", view.PerformanceValue("Input latency: keys"));
        view.HandleMessage(Metrics(second.RequestId, 1500, frames: 40, scriptMs: 150, []) with
        {
            InputLatencies = [new InputLatency(InputKind.Key, new LatencyStats(30, 4, 9, 12.5f), new LatencyStats(28, 1, 2, 3))],
        });
        Assert.Equal("engine 4.0 / 9.0 / 12.5 ms · host 1.0 / 2.0 / 3.0 ms", view.PerformanceValue("Input latency: keys"));
        Assert.Equal("–", view.PerformanceValue("Input latency: wheel"));
        Assert.Equal("60", view.PerformanceValue("Frames per second"));
        Assert.Equal("100.0 ms/s", view.PerformanceValue("Script"));
        Assert.Equal("20.0 ms/s", view.PerformanceValue("Layout"));

        var clear = ((TabItem)view.Tabs.Items[4]!).GetLogicalDescendants().OfType<Button>().Single(b => (string?)b.Content == "Clear");
        clear.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Empty(view.LongTasks.Items);
        Assert.Empty(performance.LongTasks);

        // Another tab: the model stops polling.
        view.Tabs.SelectedIndex = 0;
        Assert.False(performance.IsActive);
    });

    [Fact]
    public Task Memory_polls_while_its_tab_is_selected_and_shows_the_process_and_page_figures() => Run((view, engine) =>
    {
        var memory = view.Inspector.Memory;
        Assert.Equal(["Waiting for the first figures of the page…"], Texts(view.MemoryPanel));

        view.Tabs.SelectedIndex = 5;
        Assert.True(memory.IsActive);
        Assert.False(view.Inspector.Performance.IsActive);
        var request = Assert.Single(engine.Sent.OfType<GetPerformanceMetrics>());
        view.HandleMessage(Metrics(request.RequestId, 1000, frames: 1, scriptMs: 0, []));

        var texts = Texts(view.MemoryPanel);
        Assert.Equal("Process", texts[0]);
        Assert.Equal(["Working set", "1.5 GB"], texts[1..3]);
        Assert.Equal(["Garbage collections (gen 0 / 1 / 2)", "1,200 / 30 / 2"], texts[9..11]);
        Assert.Equal(["GC pause time", "0.4 %"], texts[11..13]);
        Assert.Equal("Page", texts[13]);
        Assert.Equal(["DOM nodes", "12,345"], texts[16..18]);
        Assert.Equal(["Decoded images", "3 (1.2 MB)"], texts[22..24]);
        // The engine does not know the canvases' bytes.
        Assert.Equal(["Canvas surfaces", "1 (–)"], texts[24..26]);

        // Closing the inspector stops the polling until it opens again; another tab stops it for good.
        view.IsInspectorOpen = false;
        var sent = engine.Sent.Count;
        view.IsInspectorOpen = true;
        Assert.Single(engine.Sent.Skip(sent).OfType<GetPerformanceMetrics>());
        view.Tabs.SelectedIndex = 1;
        Assert.False(memory.IsActive);
    });

    private static PerformanceMetricsReported Metrics(long request, long timestampMs, long frames, float scriptMs, LongTask[] tasks) =>
        new(Page, request, new PerformanceCounters(timestampMs, frames, 0, frames, frames / 10f, frames, frames / 3f, 0, 0, scriptMs, scriptMs),
            new FramePhaseTimings(1, 2, 3, 4), tasks,
            new PageContentCounts(2, 12345, 70, 1, 3, 1_200_000, 1, null),
            new EngineProcessMemory(1_500_000_000, 200_000_000, 40_500_000, 2_000_000_000, 1200, 30, 2, 0.4f));

    private static string HeaderText(TreeViewItem item)
    {
        var block = Assert.IsType<TextBlock>(Assert.IsType<Border>(item.Header).Child);
        return block.Inlines is { Count: > 0 } inlines
            ? string.Concat(inlines.OfType<global::Avalonia.Controls.Documents.Run>().Select(r => r.Text))
            : block.Text ?? "";
    }

    private static List<TextBlock> Blocks(Control root) => root.GetLogicalDescendants().OfType<TextBlock>().ToList();

    private static List<string> Texts(Control root) => Blocks(root).Select(t => t.Text ?? "").ToList();

    [Fact]
    public Task Sources_lists_scripts_sets_breakpoints_and_shows_a_pause_with_stack_scopes_and_steps() => Run((view, engine) =>
    {
        const string Url = "https://site.test/js/app.js";
        Assert.Contains(new SetDebuggerEnabled(Page, true), engine.Sent);
        Assert.True(view.NoScriptsHint.IsVisible);
        view.HandleMessage(new DebuggerScriptParsed(Page, "1.1", Url, "function twice(a) {\n  return a * 2;\n}\ntwice(1);", 0));
        view.HandleMessage(new DebuggerScriptParsed(Page, "1.2", "https://site.test/page.html", "var inline = 1;", 9));

        Assert.False(view.NoScriptsHint.IsVisible);
        Assert.Equal(["app.js", "page.html (10)"], view.ScriptList.Items.Cast<ListBoxItem>().Select(i => (string)i.Content!));
        Assert.Equal(4, view.SourceLines.Children.Count);

        view.ToggleBreakpoint(2);
        Assert.Equal(new SetBreakpoint(Page, Url, 2, 0), engine.Sent[^1]);
        Assert.Equal([(Url, 2)], view.Breakpoints);

        var unknown = new RemoteValue("undefined", null, null, null, null, null, null);
        var local = new RemoteValue("object", null, "Object", "Object", null, null, "scope-1");
        view.HandleMessage(new DebuggerPaused(Page, PauseReason.Breakpoint,
            [new DebugCallFrame("twice", "1.1", Url, 2, 3, unknown), new DebugCallFrame("", "1.1", Url, 4, 1, unknown)],
            [new DebugScope(0, DebugScopeKind.Local, local), new DebugScope(0, DebugScopeKind.Global, local with { ObjectId = "scope-2" })],
            null));

        Assert.True(view.PausedBanner.IsVisible);
        Assert.Equal("Paused on breakpoint", view.PausedText.Text);
        Assert.Equal(3, view.Tabs.SelectedIndex);
        Assert.Equal(["twice   app.js:2", "(anonymous)   app.js:4"], view.CallStack.Items.Cast<ListBoxItem>().Select(i => (string)i.Content!));
        Assert.Equal(["Local", "Global"], view.Scopes.Items.Cast<TreeViewItem>().Select(i => (string)i.Header!));
        Assert.Equal(new GetRemoteProperties(Page, ((GetRemoteProperties)engine.Sent[^1]).RequestId, "scope-1", true), engine.Sent[^1]);
        var current = view.SourceLines.Children.Cast<DockPanel>().Single(row => row.Background is not null);
        Assert.Equal(2, current.Tag);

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
        Assert.False(view.PausedBanner.IsVisible);
        Assert.Empty(view.CallStack.Items);
        view.ResumeOrPause();
        Assert.Equal(new PauseScript(Page), engine.Sent[^1]);

        view.ToggleBreakpoint(2);
        Assert.Equal(new RemoveBreakpoint(Page, Url, 2, 0), engine.Sent[^1]);

        // Closing while paused: the engine resumes the page (its DebuggerResumed no longer reaches the closed view), so the view
        // ends its pause itself; after reopening F8 pauses and the console evaluates in the page again.
        view.HandleMessage(new DebuggerPaused(Page, PauseReason.Breakpoint, [new DebugCallFrame("twice", "1.1", Url, 2, 3, unknown)],
            [new DebugScope(0, DebugScopeKind.Local, local)], null));
        Assert.True(view.PausedBanner.IsVisible);
        view.IsInspectorOpen = false;
        view.IsInspectorOpen = true;
        Assert.False(view.PausedBanner.IsVisible);
        Assert.Empty(view.CallStack.Items);
        Assert.Empty(view.Scopes.Items);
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

    private static async Task Run(Action<DevToolsView, ScriptedEngineConnection> test)
    {
        var engine = new ScriptedEngineConnection();
        await Session.Dispatch(() =>
        {
            var view = new DevToolsView { Connection = engine, Page = Page };
            var window = new Window { Width = 800, Height = 400, Content = view };
            window.Show();
            view.IsInspectorOpen = true;
            Dispatcher.UIThread.RunJobs();
            try
            {
                test(view, engine);
            }
            finally
            {
                window.Close();
            }

            return true;
        }, TestContext.Current.CancellationToken);
        await engine.DisposeAsync();
    }
}

/// <summary>An app on Avalonia's headless platform with the Fluent theme (the tree view needs its templates).</summary>
public sealed class TestApp : Application
{
    public override void Initialize() => Styles.Add(new global::Avalonia.Themes.Fluent.FluentTheme());

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TestApp>()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true });
}
