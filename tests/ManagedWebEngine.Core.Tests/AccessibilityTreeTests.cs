using ManagedWebEngine.Compositor;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The accessibility tree through the engine's messages, with the real parser, style engine and layout (embedded fonts): the
/// tree of a reference page, the updates after a state change and a new document, and the actions.
/// </summary>
public sealed class AccessibilityTreeTests
{
    private const int Width = 400;
    private const int Height = 200;

    private const string ReferencePage = """
        <title>Reference</title>
        <style>body{margin:0;font:16px/20px sans-serif} h1{margin:0} .gone{display:none} .invisible{visibility:hidden} #far{margin-top:2000px}</style>
        <header><h1>Welcome</h1></header>
        <nav><a href="https://a11y.test/next">Next page</a></nav>
        <main>
          <label for="user">User name</label> <input id="user" value="ada">
          <button aria-expanded="false" title="Opens the menu">Menu</button>
          <p class="gone">Display none</p>
          <p class="invisible">Invisible <span style="visibility:visible">but this</span></p>
          <p id="far"><button>Far away</button></p>
        </main>
        """;

    private static readonly PageId Page = new(1);

    [Fact]
    public async Task Tree_of_the_reference_page_has_roles_names_states_and_bounds()
    {
        await using var session = await Session.OpenAsync(ReferencePage);

        var nodes = await session.TreeAsync();

        var root = nodes[0];
        Assert.Equal(("document", "Reference", 0), (root.Role, root.Name, root.Parent));
        Assert.True(root.Height > 2000);
        var heading = Single(nodes, "heading", "Welcome");
        Assert.Equal(1, heading.Level);
        Assert.Equal(Single(nodes, "banner", "").Id, heading.Parent);
        Assert.Equal((0f, 0f), (heading.X, heading.Y));
        Assert.True(heading.Width > 0 && heading.Height >= 20, $"{heading}");
        Assert.Equal(Single(nodes, "navigation", "").Id, Single(nodes, "link", "Next page").Parent);
        var field = Single(nodes, "textbox", "User name");
        Assert.Equal("ada", field.Value);
        // A text field that can be changed is Editable (#1385).
        Assert.Equal(AccessibilityStates.Focusable | AccessibilityStates.Editable, field.States);
        var menu = Single(nodes, "button", "Menu");
        Assert.Equal("Opens the menu", menu.Description);
        Assert.Equal(AccessibilityStates.Focusable | AccessibilityStates.Collapsed, menu.States);
        Assert.True(Single(nodes, "button", "Far away").Y >= 2000);
        // display: none is pruned, visibility: hidden hides the element but not a visible descendant.
        Assert.DoesNotContain(nodes, n => n.Name.Contains("Display none", StringComparison.Ordinal));
        Assert.DoesNotContain(nodes, n => n.Name.Contains("Invisible", StringComparison.Ordinal));
        Assert.Contains(nodes, n => n is { Role: "text", Name: "but this" });
        // Parents come before their children, and the children of a node are numbered in order.
        var seen = new HashSet<int>();
        foreach (var node in nodes)
        {
            Assert.True(node.Parent == 0 || seen.Contains(node.Parent), $"{node}");
            seen.Add(node.Id);
        }

        Assert.All(nodes.GroupBy(n => n.Parent), siblings => Assert.Equal(Enumerable.Range(0, siblings.Count()), siblings.Select(n => n.Index)));
    }

    [Fact]
    public async Task A_focus_change_sends_the_changed_nodes_once_per_frame()
    {
        await using var session = await Session.OpenAsync(ReferencePage);
        var nodes = await session.TreeAsync();
        var link = Single(nodes, "link", "Next page");

        await session.SendAsync(new KeyInput(Page, KeyAction.Down, "Tab", "Tab", Modifiers.None, false, 0));
        var update = await session.ReadUntilAsync<AccessibilityTreeChanged>();

        var changed = Assert.Single(update.Changed, n => n.Id == link.Id);
        Assert.Equal(AccessibilityStates.Focusable | AccessibilityStates.Focused, changed.States);
        Assert.Empty(update.Removed);
        Assert.DoesNotContain(update.Changed, n => n.Role == "heading");
    }

    [Fact]
    public async Task A_new_document_removes_the_old_nodes_and_adds_the_new_ones()
    {
        await using var session = await Session.OpenAsync(ReferencePage);
        var nodes = await session.TreeAsync();

        await session.SendAsync(new Navigate(Page, new NavigationId(2), "data:text/html," + Uri.EscapeDataString(
            "<title>Second</title><h2>Other page</h2>")));
        var update = await session.ReadUntilAsync<AccessibilityTreeChanged>();

        Assert.Equal(nodes.Select(n => n.Id).Order(), update.Removed);
        Assert.Contains(update.Changed, n => n is { Role: "document", Name: "Second" });
        Assert.Contains(update.Changed, n => n is { Role: "heading", Name: "Other page", Level: 2 });
    }

    [Fact]
    public async Task Focus_action_focuses_the_node()
    {
        await using var session = await Session.OpenAsync(ReferencePage);
        var field = Single(await session.TreeAsync(), "textbox", "User name");

        await session.SendAsync(new PerformAccessibilityAction(Page, field.Id, AccessibilityAction.Focus));
        var update = await session.ReadUntilAsync<AccessibilityTreeChanged>();

        Assert.Equal(AccessibilityStates.Focusable | AccessibilityStates.Focused | AccessibilityStates.Editable,
            Assert.Single(update.Changed, n => n.Id == field.Id).States);
    }

    [Fact]
    public async Task Click_action_on_a_link_reports_the_link()
    {
        await using var session = await Session.OpenAsync(ReferencePage);
        var link = Single(await session.TreeAsync(), "link", "Next page");

        await session.SendAsync(new PerformAccessibilityAction(Page, link.Id, AccessibilityAction.Click));

        Assert.Equal("https://a11y.test/next", (await session.ReadUntilAsync<LinkClicked>()).Url);
    }

    [Fact]
    public async Task Scroll_into_view_action_scrolls_to_the_node()
    {
        await using var session = await Session.OpenAsync(ReferencePage);
        var far = Single(await session.TreeAsync(), "button", "Far away");

        await session.SendAsync(new PerformAccessibilityAction(Page, far.Id, AccessibilityAction.ScrollIntoView));
        var scrolled = await session.ReadUntilAsync<ScrollPositionChanged>();

        Assert.True(scrolled.Y <= far.Y && far.Y + far.Height <= scrolled.Y + Height, $"{scrolled} {far}");
    }

    [Fact]
    public async Task Without_a_document_the_tree_is_empty_and_unknown_ids_are_ignored()
    {
        await using var session = await Session.OpenAsync(null);

        Assert.Empty(await session.TreeAsync());
        await session.SendAsync(new PerformAccessibilityAction(Page, 12345, AccessibilityAction.Click));
        Assert.Empty(await session.TreeAsync());
    }

    private const string SelectPage = """
        <title>Selects</title>
        <select id="one" aria-label="One"><option value="a">Alpha</option><option value="b">Beta</option><option value="c" disabled>Gamma</option></select>
        <select id="many" aria-label="Many" multiple><option value="x">Ex</option><option value="y" selected>Why</option><option>Zed</option></select>
        <select id="off" aria-label="Off" disabled><option>Only</option></select>
        <script>
          var seen = [];
          function note(e) { seen.push(e.type + ":" + e.target.id + ":" + e.bubbles + ":" + e.isTrusted); document.title = seen.join(","); }
          document.addEventListener("input", note);
          document.addEventListener("change", note);
        </script>
        """;

    [Fact]
    public async Task Select_options_chooses_by_value_or_label_fires_input_and_change_and_updates_the_tree()
    {
        await using var session = await Session.OpenAsync(SelectPage);
        var nodes = await session.TreeAsync();
        var one = Single(nodes, "combobox", "One");
        var many = Single(nodes, "listbox", "Many");
        Assert.Equal("Alpha", one.Value);
        Assert.Equal(AccessibilityStates.Selected, Single(nodes, "option", "Why").States & AccessibilityStates.Selected);
        Assert.Equal(AccessibilityStates.Selected, Single(nodes, "option", "Alpha").States & AccessibilityStates.Selected);

        Assert.Null(await session.SelectAsync(one.Id, "Beta"));
        nodes = await session.TreeAsync();
        Assert.Equal("Beta", Single(nodes, "combobox", "One").Value);
        Assert.Equal(AccessibilityStates.None, Single(nodes, "option", "Alpha").States & AccessibilityStates.Selected);
        Assert.Equal(AccessibilityStates.Selected, Single(nodes, "option", "Beta").States & AccessibilityStates.Selected);
        Assert.Equal("input:one:true:true,change:one:true:true", nodes[0].Name);

        Assert.Null(await session.SelectAsync(many.Id, "x", "Zed"));
        nodes = await session.TreeAsync();
        Assert.Equal(["Ex", "Zed"], nodes.Where(n => n is { Role: "option" } && n.States.HasFlag(AccessibilityStates.Selected))
            .Where(n => n.Parent == many.Id).Select(n => n.Name));
        Assert.Equal("input:one:true:true,change:one:true:true,input:many:true:true,change:many:true:true", nodes[0].Name);
    }

    [Fact]
    public async Task Select_options_refuses_what_a_user_could_not_do_and_changes_nothing()
    {
        await using var session = await Session.OpenAsync(SelectPage);
        var nodes = await session.TreeAsync();
        var one = Single(nodes, "combobox", "One");

        Assert.Equal("The select is disabled.", await session.SelectAsync(Single(nodes, "combobox", "Off").Id, "Only"));
        Assert.Equal("No option has the value or label \"nope\".", await session.SelectAsync(one.Id, "nope"));
        Assert.Equal("The option \"c\" is disabled.", await session.SelectAsync(one.Id, "c"));
        Assert.Equal("A select without multiple takes exactly one option.", await session.SelectAsync(one.Id, "a", "b"));
        Assert.Equal("The node is not a select.", await session.SelectAsync(nodes[0].Id, "a"));
        Assert.Equal("The node is no longer on the page.", await session.SelectAsync(12345, "a"));
        // Choosing what is selected already is no change: no event.
        Assert.Null(await session.SelectAsync(one.Id, "Alpha"));

        var after = await session.TreeAsync();
        Assert.Equal("Selects", after[0].Name);
        Assert.Equal("Alpha", Single(after, "combobox", "One").Value);
    }

    private static AccessibilityNode Single(AccessibilityNode[] nodes, string role, string name) =>
        Assert.Single(nodes, n => n.Role == role && n.Name == name);

    private sealed class Session : IAsyncDisposable
    {
        private readonly IEngineConnection _connection;
        private readonly IAsyncEnumerator<EngineMessage> _messages;
        private long _nextRequest = 1;

        private Session(IEngineConnection connection)
        {
            _connection = connection;
            _messages = connection.ReadMessagesAsync(TestContext.Current.CancellationToken)
                .GetAsyncEnumerator(TestContext.Current.CancellationToken);
        }

        public static async Task<Session> OpenAsync(string? html)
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
                Script = new JintScriptEngine(),
                Paint = new SkiaPaintBackend(),
                Compositor = new LayerCompositor(new SkiaPaintBackend()),
            };
            var session = new Session(InProcessEngine.Start(services));
            await session.SendAsync(new CreatePage(Page, Width, Height, 1));
            await session.ReadUntilAsync<PageCreated>();
            if (html is not null)
            {
                await session.SendAsync(new Navigate(Page, new NavigationId(1), "data:text/html," + Uri.EscapeDataString(html)));
                await session.ReadUntilAsync<LoadStateChanged>(m => m.State == LoadState.Complete);
            }

            return session;
        }

        public ValueTask SendAsync(HostMessage message) => _connection.SendAsync(message, TestContext.Current.CancellationToken);

        public async Task<AccessibilityNode[]> TreeAsync()
        {
            var request = _nextRequest++;
            await SendAsync(new GetAccessibilityTree(Page, request));
            return (await ReadUntilAsync<AccessibilityTree>(m => m.RequestId == request)).Nodes;
        }

        /// <summary>Chooses options of a select node; the error the engine answers with, null on success.</summary>
        public async Task<string?> SelectAsync(int node, params string[] choices)
        {
            var request = _nextRequest++;
            await SendAsync(new SelectOptions(Page, request, node, [.. choices.Select(c => new OptionChoice(c))]));
            return (await ReadUntilAsync<OptionsSelected>(m => m.RequestId == request)).Error;
        }

        public async Task<T> ReadUntilAsync<T>(Func<T, bool>? filter = null)
            where T : EngineMessage
        {
            while (true)
            {
                if (await NextAsync() is T match && (filter is null || filter(match)))
                {
                    return match;
                }
            }
        }

        private async Task<EngineMessage> NextAsync()
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var next = _messages.MoveNextAsync().AsTask();
            await Task.WhenAny(next, Task.Delay(Timeout.Infinite, timeout.Token).ContinueWith(_ => { }, TaskScheduler.Default));
            if (!next.IsCompleted || !await next)
            {
                throw new TimeoutException("No message from the engine.");
            }

            var message = _messages.Current;
            Assert.IsNotType<EngineFault>(message);
            if (message is FrameReady frame)
            {
                await SendAsync(new FrameAck(Page, frame.FrameId));
            }

            return message;
        }

        public async ValueTask DisposeAsync()
        {
            await _messages.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
