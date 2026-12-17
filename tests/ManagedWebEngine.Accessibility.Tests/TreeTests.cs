using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Accessibility.Tests;

/// <summary>The tree of a document without layout: structure, pruning, states and stable ids.</summary>
public sealed class TreeTests
{
    [Fact]
    public void Generic_elements_are_left_out_and_their_children_move_up()
    {
        var document = Fixture.Parse("<title>Shop</title><div><div><h1>Offers</h1><p>Cheap <a href=x>here</a></p></div></div>");

        var nodes = Fixture.Builder().Build(document, null).Nodes;

        Assert.Equal(["document:Shop", "heading:Offers", "text:Offers", "paragraph:", "text:Cheap", "link:here", "text:here"],
            nodes.Select(n => $"{n.Role}:{n.Name}"));
        var root = nodes[0];
        Assert.Equal((0, 0), (root.Parent, root.Index));
        var heading = nodes[1];
        var paragraph = nodes[3];
        Assert.Equal((root.Id, 0, 1), (heading.Parent, heading.Index, heading.Level));
        Assert.Equal((root.Id, 1), (paragraph.Parent, paragraph.Index));
        Assert.Equal((paragraph.Id, 1), (nodes[5].Parent, nodes[5].Index));
    }

    [Fact]
    public void Inert_content_and_the_page_behind_a_modal_dialog_are_left_out()
    {
        var document = Fixture.Parse("""
            <button>Page</button>
            <div inert><button>Inert</button></div>
            <dialog id="t"><button>Dialog</button></dialog>
            """);
        string[] Tree() => [.. Fixture.Builder().Build(document, null).Nodes.Select(n => n.Role == "document" ? n.Role : $"{n.Role}:{n.Name}")];

        // No style here: the closed dialog is not display: none.
        Assert.Equal(["document", "button:Page", "text:Page", "dialog:", "button:Dialog", "text:Dialog"], Tree());

        Dialogs.ShowModal(document.GetElementById("t")!);

        Assert.Equal(["document", "dialog:", "button:Dialog", "text:Dialog"], Tree());
    }

    [Fact]
    public void Hidden_content_is_pruned()
    {
        var document = Fixture.Parse("""
            <button>Shown</button>
            <button aria-hidden="true">aria-hidden</button>
            <div aria-hidden="true"><button>inside aria-hidden</button></div>
            <button hidden>hidden attribute</button>
            <input type="hidden" value="x">
            <script>var a = 1;</script>
            """);

        var nodes = Fixture.Builder().Build(document, null).Nodes;

        Assert.Equal(["document", "button:Shown", "text:Shown"], nodes.Select(n => n.Role == "document" ? n.Role : $"{n.Role}:{n.Name}"));
    }

    [Fact]
    public void States_come_from_attributes()
    {
        var document = Fixture.Parse("""
            <input id="c" type="checkbox" checked required>
            <div id="m" role="checkbox" aria-checked="mixed" tabindex="0">Some</div>
            <button id="e" aria-expanded="true">Menu</button>
            <button id="f" aria-expanded="false">More</button>
            <fieldset disabled><input id="d"></fieldset>
            <input id="i" aria-invalid="true">
            <select id="s"><option>A</option><option id="o" selected>B</option></select>
            """);
        var snapshot = Fixture.Builder().Build(document, null);

        AccessibilityStates StateOf(string id) =>
            snapshot.Nodes.Single(n => snapshot.Targets[n.Id] == document.GetElementById(id)).States;

        Assert.Equal(AccessibilityStates.Focusable | AccessibilityStates.Checked | AccessibilityStates.Required, StateOf("c"));
        Assert.Equal(AccessibilityStates.Focusable | AccessibilityStates.Checked | AccessibilityStates.Mixed, StateOf("m"));
        Assert.Equal(AccessibilityStates.Focusable | AccessibilityStates.Expanded, StateOf("e"));
        Assert.Equal(AccessibilityStates.Focusable | AccessibilityStates.Collapsed, StateOf("f"));
        Assert.True(StateOf("d").HasFlag(AccessibilityStates.Disabled));
        Assert.True(StateOf("i").HasFlag(AccessibilityStates.Invalid));
        Assert.Equal(AccessibilityStates.Selected, StateOf("o"));
    }

    [Fact]
    public void An_editing_host_is_an_editable_multiline_textbox_whose_content_stays_visible()
    {
        var document = Fixture.Parse("""
            <div id="e" contenteditable><p id="p">Hello <b>bold</b></p></div>
            <div id="o" contenteditable="plaintext-only" aria-multiline="false">one line</div>
            <div id="r" role="note" contenteditable>own role</div>
            <input id="t"><input id="ro" readonly><textarea id="a"></textarea>
            """);
        var snapshot = Fixture.Builder().Build(document, null);

        AccessibilityNode NodeOf(string id) => snapshot.Nodes.Single(n => snapshot.Targets[n.Id] == document.GetElementById(id));

        var host = NodeOf("e");
        Assert.Equal("textbox", host.Role);
        Assert.True(host.States.HasFlag(AccessibilityStates.Editable));
        Assert.True(host.States.HasFlag(AccessibilityStates.Multiline));
        Assert.Equal("Hello bold", host.Value);
        // Its content is not hidden inside the text box, as the content of a text field is.
        Assert.Equal(host.Id, NodeOf("p").Parent);
        Assert.Equal("textbox", NodeOf("o").Role);
        Assert.Equal(AccessibilityStates.Editable, NodeOf("o").States & (AccessibilityStates.Editable | AccessibilityStates.Multiline));
        Assert.Equal("note", NodeOf("r").Role);
        Assert.True(NodeOf("r").States.HasFlag(AccessibilityStates.Editable));
        Assert.True(NodeOf("t").States.HasFlag(AccessibilityStates.Editable));
        Assert.False(NodeOf("t").States.HasFlag(AccessibilityStates.Multiline));
        Assert.False(NodeOf("ro").States.HasFlag(AccessibilityStates.Editable));
        Assert.True(NodeOf("a").States.HasFlag(AccessibilityStates.Multiline));
    }

    [Fact]
    public void A_custom_element_gets_its_role_and_states_from_its_internals_and_its_own_attributes_override_them()
    {
        // The script bindings set these through attachInternals (internals.role, internals.ariaChecked, ...); here directly.
        var document = Fixture.Parse("""
            <label for="t">Wi-Fi</label><x-toggle id="t" tabindex="0"></x-toggle>
            <x-toggle id="o" role="switch" aria-checked="false" tabindex="0">Own</x-toggle>
            <fieldset disabled><x-toggle id="d"></x-toggle></fieldset>
            """);
        foreach (var id in new[] { "t", "o", "d" })
        {
            var element = document.GetElementById(id)!;
            element.CustomElementState = CustomElementState.Custom;
            var internals = element.GetOrCreateInternals();
            internals.FormAssociated = true;
            internals.SetAria("role", "checkbox");
            internals.SetAria("aria-checked", "true");
        }

        var snapshot = Fixture.Builder().Build(document, null);
        AccessibilityNode NodeOf(string id) => snapshot.Nodes.Single(n => snapshot.Targets[n.Id] == document.GetElementById(id));

        Assert.Equal(("checkbox", "Wi-Fi", AccessibilityStates.Focusable | AccessibilityStates.Checked),
            (NodeOf("t").Role, NodeOf("t").Name, NodeOf("t").States));
        Assert.Equal(("switch", AccessibilityStates.Focusable), (NodeOf("o").Role, NodeOf("o").States));
        Assert.True(NodeOf("d").States.HasFlag(AccessibilityStates.Disabled));
    }

    [Fact]
    public void Node_ids_stay_the_same_across_builds()
    {
        var document = Fixture.Parse("<button>One</button><button>Two</button>");
        var builder = Fixture.Builder();

        var first = builder.Build(document, null).Nodes.Select(n => n.Id).ToArray();
        var second = builder.Build(document, null).Nodes.Select(n => n.Id).ToArray();

        Assert.Equal(first, second);
        Assert.Equal(first.Length, first.Distinct().Count());
    }

    [Fact]
    public void The_summary_of_a_details_element_is_expanded_while_it_is_open_and_collapsed_while_closed()
    {
        var document = Fixture.Parse("""
            <details><summary id="closed">Closed</summary><p>Hidden</p></details>
            <details open><summary id="open">Open</summary><summary id="second">Second</summary></details>
            """);
        // Core makes the summary of a details element focusable.
        var snapshot = new AccessibilityTreeBuilder(element => element.LocalName == "summary").Build(document, null);

        AccessibilityStates StateOf(string id) =>
            snapshot.Nodes.Single(n => snapshot.Targets[n.Id] == document.GetElementById(id)).States;

        Assert.Equal(AccessibilityStates.Focusable | AccessibilityStates.Collapsed, StateOf("closed"));
        Assert.Equal(AccessibilityStates.Focusable | AccessibilityStates.Expanded, StateOf("open"));
        Assert.Equal(AccessibilityStates.Focusable, StateOf("second"));
        // The content of the closed details element is not rendered and stays out of the tree; the open one's shows.
        Assert.DoesNotContain(snapshot.Nodes, n => n.Name == "Hidden");
        Assert.Contains(snapshot.Nodes, n => n.Name == "Second");
    }
}
