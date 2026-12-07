using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using ManagedWebEngine.Host.Wpf.Tests;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.Wpf.DevTools.Tests;

/// <summary>
/// The WPF inspector against the scripted engine connection, in the scenarios of the Avalonia inspector's tests: what it
/// sends, and what it shows for the engine's answers, which the test passes to <see cref="DevToolsView.HandleMessage"/> as
/// the host would. No window opens: the view is laid out on its own.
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

        Assert.Equal([Head.NodeId, Body.NodeId], html.Items.Cast<TreeViewItem>().Select(i => (long)i.Tag));
        Assert.Equal("<body class=\"main\">", HeaderText(view.ItemOf(Body.NodeId)!));
    });

    [Fact]
    public Task Selecting_a_node_asks_for_its_styles_and_box_and_highlights_it_and_the_style_pane_shows_them() => Run((view, engine) =>
    {
        LoadToParagraph(view, engine);

        view.ItemOf(Paragraph.NodeId)!.IsSelected = true;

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
        Assert.Equal(TextDecorationLocation.Strikethrough, Assert.Single(overridden.TextDecorations).Location);
    });

    [Fact]
    public Task Hovering_a_node_highlights_it_and_leaving_goes_back_to_the_selection() => Run((view, engine) =>
    {
        LoadToParagraph(view, engine);
        var header = (Border)view.ItemOf(Body.NodeId)!.Header;

        header.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
        Assert.Equal(new HighlightNode(Page, Body.NodeId), engine.Sent[^1]);

        header.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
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
        Assert.True(view.ItemOf(Paragraph.NodeId)!.IsSelected);
        Assert.True(view.ItemOf(Body.NodeId)!.IsExpanded);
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
        paragraph.IsSelected = true;
        var header = new DomNode(16, DomNodeKind.Element, "header", "", 0);

        // A script inserted a header before the paragraph.
        view.HandleMessage(new DomChildrenChanged(Page, Body.NodeId, 2));
        var reload = Assert.IsType<GetDomChildren>(engine.Sent[^1]);
        view.HandleMessage(new DomChildren(Page, reload.RequestId, Body.NodeId, [header, Paragraph with { ChildCount = 1 }], []));

        Assert.Equal([header.NodeId, Paragraph.NodeId], body.Items.Cast<TreeViewItem>().Select(i => (long)i.Tag));
        Assert.Same(paragraph, view.ItemOf(Paragraph.NodeId));
        Assert.True(paragraph.IsExpanded);
        Assert.Same(view.ItemOf(text.NodeId), Assert.Single(paragraph.Items));
        Assert.Equal(Paragraph.NodeId, view.SelectedNodeId);

        // ... and removed the paragraph again.
        view.HandleMessage(new DomChildrenChanged(Page, Body.NodeId, 1));
        view.HandleMessage(new DomChildren(Page, Assert.IsType<GetDomChildren>(engine.Sent[^1]).RequestId, Body.NodeId, [header], []));

        Assert.Equal([header.NodeId], body.Items.Cast<TreeViewItem>().Select(i => (long)i.Tag));
        Assert.Null(view.ItemOf(Paragraph.NodeId));
        Assert.Null(view.ItemOf(text.NodeId));
        Assert.Null(view.SelectedNodeId);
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
        view.ItemOf(Paragraph.NodeId)!.IsSelected = true;
        view.InspectButton.IsChecked = true;

        view.InspectButton.IsChecked = false;

        Assert.Equal([new SetInspectMode(Page, false), new HighlightNode(Page, Paragraph.NodeId)], engine.Sent.TakeLast(2));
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

    [Fact]
    public Task Console_shows_page_lines_by_level_and_evaluate_shows_the_result_and_expands_objects() => Run((view, engine) =>
    {
        Assert.Contains(new SetNetworkEnabled(Page, true), engine.Sent);
        view.HandleMessage(new ConsoleMessage(Page, ConsoleLevel.Log, "hello", "https://site.test/js/app.js", 3));
        view.HandleMessage(new ConsoleMessage(Page, ConsoleLevel.Error, "broken", "https://site.test/js/app.js", 7));
        Assert.Contains("hello", Texts(view.ConsoleLines));
        Assert.Contains("app.js:7", Texts(view.ConsoleLines));

        view.LevelFilter.SelectedIndex = 1; // errors only
        Assert.Equal([false, true], view.ConsoleLines.Children.Cast<UIElement>().Select(c => c.Visibility == Visibility.Visible));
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
        var item = Logical(view.ConsoleLines).OfType<TreeViewItem>().Single(i => i.Header is "Object");
        item.IsExpanded = true;
        var properties = Assert.IsType<GetRemoteProperties>(engine.Sent[^1]);
        Assert.Equal("obj-1", properties.ObjectId);
        view.HandleMessage(new RemoteProperties(Page, properties.RequestId,
            [new RemoteProperty("a", new RemoteValue("number", null, null, "1", "1", null, null), true, true, true, true)], null));
        Assert.Equal(["a: 1"], item.Items.OfType<TreeViewItem>().Select(i => (string)i.Header));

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
        Assert.Equal([1L, 2L, 3L], rows.Select(r => (long)r.Tag));
        Assert.Equal(["site.css", "GET", "200", "stylesheet", "1.5 kB", "6 ms"], Texts(rows[1]));
        Assert.Equal("(pending)", Texts(rows[0])[2]);
        Assert.Equal("(failed)", Texts(rows[2])[2]);

        view.TypeFilter.SelectedIndex = 1 + (int)NetworkResourceType.Image;
        Assert.Equal([false, false, true], rows.Select(r => r.Visibility == Visibility.Visible));
        view.TypeFilter.SelectedIndex = 0;

        view.Requests.SelectedItem = rows[1];
        var body = Assert.IsType<GetResponseBody>(engine.Sent[^1]);
        Assert.Equal(2, body.NetworkRequestId);
        view.HandleMessage(new ResponseBody(Page, body.RequestId, 2, true, "text/css", "p { color: red }"u8.ToArray()));
        var detail = string.Join("\n", view.RequestDetail.Children.OfType<TextBlock>().Select(TextOf));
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
    public Task Sources_lists_scripts_sets_breakpoints_and_shows_a_pause_with_stack_scopes_and_steps() => Run((view, engine) =>
    {
        const string Url = "https://site.test/js/app.js";
        Assert.Contains(new SetDebuggerEnabled(Page, true), engine.Sent);
        Assert.Equal(Visibility.Visible, view.NoScriptsHint.Visibility);
        view.HandleMessage(new DebuggerScriptParsed(Page, "1.1", Url, "function twice(a) {\n  return a * 2;\n}\ntwice(1);", 0));
        view.HandleMessage(new DebuggerScriptParsed(Page, "1.2", "https://site.test/page.html", "var inline = 1;", 9));

        Assert.Equal(Visibility.Collapsed, view.NoScriptsHint.Visibility);
        Assert.Equal(["app.js", "page.html (10)"], view.ScriptList.Items.Cast<ListBoxItem>().Select(i => (string)i.Content));
        Assert.Equal(4, view.SourceLines.Children.Count);

        // A click on a line number in the gutter sets the breakpoint.
        var gutter = (Border)((DockPanel)view.SourceLines.Children[1]).Children[0];
        gutter.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
        Assert.Equal(new SetBreakpoint(Page, Url, 2, 0), engine.Sent[^1]);
        Assert.Equal([(Url, 2)], view.Breakpoints);

        var unknown = new RemoteValue("undefined", null, null, null, null, null, null);
        var local = new RemoteValue("object", null, "Object", "Object", null, null, "scope-1");
        view.HandleMessage(new DebuggerPaused(Page, PauseReason.Breakpoint,
            [new DebugCallFrame("twice", "1.1", Url, 2, 3, unknown), new DebugCallFrame("", "1.1", Url, 4, 1, unknown)],
            [new DebugScope(0, DebugScopeKind.Local, local), new DebugScope(0, DebugScopeKind.Global, local with { ObjectId = "scope-2" })],
            null));

        Assert.Equal(Visibility.Visible, view.PausedBanner.Visibility);
        Assert.Equal("Paused on breakpoint", view.PausedText.Text);
        Assert.Equal(3, view.Tabs.SelectedIndex);
        Assert.Equal(["twice   app.js:2", "(anonymous)   app.js:4"], view.CallStack.Items.Cast<ListBoxItem>().Select(i => (string)i.Content));
        Assert.Equal(["Local", "Global"], view.Scopes.Items.Cast<TreeViewItem>().Select(i => (string)i.Header));
        Assert.Equal(new GetRemoteProperties(Page, ((GetRemoteProperties)engine.Sent[^1]).RequestId, "scope-1", true), engine.Sent[^1]);
        var current = view.SourceLines.Children.Cast<DockPanel>().Single(row => row.Background is not null);
        Assert.Equal(2, current.Tag);

        // The console evaluates on the selected frame while paused.
        view.CallStack.SelectedIndex = 1;
        view.ConsoleInput.Text = "a";
        view.SubmitConsoleInput();
        Assert.Equal(1, Assert.IsType<EvaluateOnCallFrame>(engine.Sent[^1]).FrameIndex);

        // The keys: F10 steps over (WPF reports it as a system key), F8 resumes.
        Assert.True(view.HandleDebuggerKey(Key.F10, ModifierKeys.None));
        Assert.Equal(new ResumeScript(Page, ResumeAction.StepOver), engine.Sent[^1]);
        Assert.True(view.HandleDebuggerKey(Key.F11, ModifierKeys.Shift));
        Assert.Equal(new ResumeScript(Page, ResumeAction.StepOut), engine.Sent[^1]);
        Assert.True(view.HandleDebuggerKey(Key.F8, ModifierKeys.None));
        Assert.Equal(new ResumeScript(Page, ResumeAction.Resume), engine.Sent[^1]);

        view.HandleMessage(new DebuggerResumed(Page));
        Assert.Equal(Visibility.Collapsed, view.PausedBanner.Visibility);
        Assert.Empty(view.CallStack.Items);
        Assert.False(view.HandleDebuggerKey(Key.F11, ModifierKeys.None));
        view.ResumeOrPause();
        Assert.Equal(new PauseScript(Page), engine.Sent[^1]);

        view.ToggleBreakpoint(2);
        Assert.Equal(new RemoveBreakpoint(Page, Url, 2, 0), engine.Sent[^1]);

        // Closing while paused ends the pause in the view; reopening sends the breakpoints and the exception choice again.
        view.HandleMessage(new DebuggerPaused(Page, PauseReason.Breakpoint, [new DebugCallFrame("twice", "1.1", Url, 2, 3, unknown)],
            [new DebugScope(0, DebugScopeKind.Local, local)], null));
        Assert.Equal(Visibility.Visible, view.PausedBanner.Visibility);
        view.ToggleBreakpoint(3);
        view.ExceptionMode.SelectedIndex = 2;
        Assert.Equal(new SetPauseOnExceptions(Page, PauseOnExceptions.All), engine.Sent[^1]);
        view.IsInspectorOpen = false;
        Assert.Contains(new SetDebuggerEnabled(Page, false), engine.Sent);
        var before = engine.Sent.Count;
        view.IsInspectorOpen = true;
        Assert.Equal(Visibility.Collapsed, view.PausedBanner.Visibility);
        Assert.Empty(view.CallStack.Items);
        Assert.Empty(view.Scopes.Items);
        var reopened = engine.Sent.Skip(before).ToList();
        Assert.Contains(new SetDebuggerEnabled(Page, true), reopened);
        Assert.Contains(new SetBreakpoint(Page, Url, 3, 0), reopened);
        Assert.Contains(new SetPauseOnExceptions(Page, PauseOnExceptions.All), reopened);
    });

    [Fact]
    public Task Performance_and_memory_ask_for_figures_only_while_their_tab_is_selected_and_show_them() => Run((view, engine) =>
    {
        Assert.Empty(engine.Sent.OfType<GetPerformanceMetrics>());
        Assert.Equal(["Elements", "Console", "Network", "Sources", "Performance", "Memory"],
            view.Tabs.Items.Cast<TabItem>().Select(t => (string)t.Header));

        // Performance: two snapshots a second apart give the rates (leaving the tab and coming back asks at once again).
        view.Tabs.SelectedIndex = 4;
        var first = Assert.Single(engine.Sent.OfType<GetPerformanceMetrics>());
        Assert.Equal(new GetPerformanceMetrics(Page, first.RequestId), first);
        view.HandleMessage(Metrics(first.RequestId, 1000, frames: 10, scriptMs: 5, [SlowTask(1, "https://site.test/js/app.js")]));
        view.Tabs.SelectedIndex = 0;
        var before = engine.Sent.Count;
        view.Tabs.SelectedIndex = 4;
        var second = Assert.IsType<GetPerformanceMetrics>(Assert.Single(engine.Sent.Skip(before)));
        view.HandleMessage(Metrics(second.RequestId, 2000, frames: 70, scriptMs: 125, [SlowTask(1, "https://site.test/js/app.js"), SlowTask(2, "")]));

        var figures = Texts(view.PerformanceFigures);
        Assert.Equal(["60", "Frames per second", "120.0 ms/s", "Script"], figures.Take(4));
        Assert.Contains("Last frame: layout", figures);
        Assert.Contains("2.5 ms", figures);
        var tasks = view.LongTasks.Items.Cast<ListBoxItem>().ToList();
        Assert.Equal(2, tasks.Count);
        Assert.Equal(["0.200 s", "60 ms", "Paint", ""], Texts(tasks[0]));
        Assert.Equal(["0.100 s", "60 ms", "Script", "app.js"], Texts(tasks[1]));
        Assert.Equal("https://site.test/js/app.js", tasks[1].ToolTip);
        var clear = Logical(view.Tabs.Items.Cast<TabItem>().ElementAt(4)).OfType<Button>().Single(b => b.Content is "Clear");
        clear.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Assert.Empty(view.LongTasks.Items);

        // Memory: "–" until the first snapshot, then its rows; the Performance tab stops asking.
        view.Tabs.SelectedIndex = 5;
        Assert.False(view.Inspector.Performance.IsActive);
        Assert.Equal(["Process", "–", "Page", "–"], Texts(view.MemoryPanel));
        var memory = Assert.IsType<GetPerformanceMetrics>(engine.Sent[^1]);
        view.HandleMessage(Metrics(memory.RequestId, 3000, frames: 80, scriptMs: 130, []));
        var rows = Texts(view.MemoryPanel);
        Assert.Equal("Process", rows[0]);
        Assert.Equal(["Working set", "1.5 GB"], rows.Skip(1).Take(2));
        Assert.Contains("Garbage collections (gen 0 / 1 / 2)", rows);
        Assert.Contains("1,200 / 30 / 2", rows);
        Assert.Contains("Page", rows);
        Assert.Equal(["Canvas surfaces", "1 (–)"], rows.TakeLast(2));

        // Closed, or open on another tab, nothing is asked for.
        view.IsInspectorOpen = false;
        before = engine.Sent.Count;
        view.Tabs.SelectedIndex = 4;
        view.Tabs.SelectedIndex = 0;
        view.IsInspectorOpen = true;
        Assert.Empty(engine.Sent.Skip(before).OfType<GetPerformanceMetrics>());
        view.IsInspectorOpen = false;
    });

    private static LongTask SlowTask(long id, string source) =>
        new(id, id * 100, 60, id == 1 ? LongTaskKind.Script : LongTaskKind.Paint, source);

    private static PerformanceMetricsReported Metrics(long request, long timestampMs, long frames, float scriptMs, LongTask[] tasks) =>
        new(Page, request, new PerformanceCounters(timestampMs, frames, 0, frames, 0, frames, 0, 0, 0, scriptMs, scriptMs),
            new FramePhaseTimings(1, 2.5f, 3, 4), tasks,
            new PageContentCounts(2, 12345, 70, 1, 3, 1_200_000, 1, null),
            new EngineProcessMemory(1_500_000_000, 200_000_000, 40_500_000, 2_000_000_000, 1200, 30, 2, 0.4f));

    private static void LoadToParagraph(DevToolsView view, ScriptedEngineConnection engine)
    {
        var open = Assert.IsType<GetDomChildren>(engine.Sent[1]);
        view.HandleMessage(new DomChildren(Page, open.RequestId, 0, [Doctype, Html], []));
        view.ItemOf(Html.NodeId)!.IsExpanded = true;
        view.HandleMessage(new DomChildren(Page, engine.Sent.OfType<GetDomChildren>().Last().RequestId, Html.NodeId, [Head, Body], []));
        view.ItemOf(Body.NodeId)!.IsExpanded = true;
        view.HandleMessage(new DomChildren(Page, engine.Sent.OfType<GetDomChildren>().Last().RequestId, Body.NodeId, [Paragraph], []));
    }

    private static string HeaderText(TreeViewItem item) => TextOf(Assert.IsType<TextBlock>(Assert.IsType<Border>(item.Header).Child));

    /// <summary>A text block's text, also when it is made of runs.</summary>
    internal static string TextOf(TextBlock block) => new TextRange(block.ContentStart, block.ContentEnd).Text;

    /// <summary>The logical descendants of an element, depth first.</summary>
    internal static IEnumerable<DependencyObject> Logical(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var descendant in Logical(child))
            {
                yield return descendant;
            }
        }
    }

    private static List<TextBlock> Blocks(DependencyObject root) => Logical(root).OfType<TextBlock>().ToList();

    private static List<string> Texts(DependencyObject root) => Blocks(root).Select(TextOf).ToList();

    private static Task Run(Action<DevToolsView, ScriptedEngineConnection> test) => Sta.Run(async () =>
    {
        var engine = new ScriptedEngineConnection();
        var view = new DevToolsView { Connection = engine, Page = Page };
        Sta.Layout(view, 800, 400);
        view.IsInspectorOpen = true;
        try
        {
            test(view, engine);
        }
        finally
        {
            await engine.DisposeAsync();
        }
    });
}
