namespace ManagedWebEngine.Dom.Tests;

/// <summary>Shadow roots, slot assignment, the flat tree and event retargeting (DOM standard 4.8, 2.9).</summary>
public sealed class ShadowDomTests
{
    private sealed class Recorder(List<string> log, string name) : IEventListener
    {
        public void HandleEvent(Event @event) =>
            log.Add($"{name}:{(@event.Target as Element)?.LocalName ?? @event.Target?.GetType().Name}:{@event.EventPhase}");
    }

    [Fact]
    public void Named_and_default_slots_get_the_hosts_children_and_follow_slot_attribute_changes()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var host = document.CreateElement("my-card");
        body.AppendChild(host);
        var title = document.CreateElement("span");
        title.SetAttribute("slot", "title");
        var text = document.CreateTextNode("body text");
        var paragraph = document.CreateElement("p");
        host.AppendChild(title);
        host.AppendChild(text);
        host.AppendChild(paragraph);

        var root = host.AttachShadow(ShadowRootMode.Open);
        var named = (SlotElement)document.CreateElement("slot");
        named.SetAttribute("name", "title");
        var unnamed = (SlotElement)document.CreateElement("slot");
        root.AppendChild(named);
        root.AppendChild(unnamed);

        Assert.Equal([title], named.AssignedNodes);
        Assert.Equal([text, paragraph], unnamed.AssignedNodes);
        Assert.Same(named, title.AssignedSlot);
        Assert.Same(unnamed, paragraph.AssignedSlot);

        paragraph.SetAttribute("slot", "title");
        Assert.Equal([title, paragraph], named.AssignedNodes);
        Assert.Equal([text], unnamed.AssignedNodes);

        host.RemoveChild(title);
        Assert.Null(title.AssignedSlot);
        Assert.Equal([paragraph], named.AssignedNodes);

        // The flat tree: the host shows its shadow tree, a slot its assigned nodes.
        Assert.Equal([named, unnamed], Flat(host));
        Assert.Equal([paragraph], Flat(named));
        Assert.Same(named, paragraph.FlatTreeParent);
        Assert.Same(host, named.FlatTreeParent);
    }

    [Fact]
    public void Manual_assignment_slots_only_assigned_children_of_the_host_and_signals_slotchange()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var host = document.CreateElement("div");
        body.AppendChild(host);
        var a = document.CreateElement("b");
        var b = document.CreateElement("i");
        host.AppendChild(a);
        host.AppendChild(b);
        var signalled = 0;
        document.SlotChangeNeeded = () => signalled++;
        var root = host.AttachShadow(ShadowRootMode.Open, slotAssignment: SlotAssignmentMode.Manual);
        var first = (SlotElement)document.CreateElement("slot");
        var second = (SlotElement)document.CreateElement("slot");
        root.AppendChild(first);
        root.AppendChild(second);
        Assert.Empty(first.AssignedNodes);

        first.Assign([b, a]);
        Assert.Equal([b, a], first.AssignedNodes);
        second.Assign([a]);
        Assert.Equal([b], first.AssignedNodes);
        Assert.Equal([a], second.AssignedNodes);
        Assert.Equal(1, signalled);

        var log = new List<string>();
        root.AddEventListener("slotchange", new Recorder(log, "root"));
        document.FireSlotChanges();
        Assert.Equal(["root:slot:Bubbling", "root:slot:Bubbling"], log);
    }

    [Fact]
    public void Attach_shadow_checks_the_element_and_ids_in_shadow_trees_stay_out_of_the_document()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => document.CreateElement("img").AttachShadow(ShadowRootMode.Open)).Name);
        var host = document.CreateElement("x-host");
        body.AppendChild(host);
        var root = host.AttachShadow(ShadowRootMode.Closed);
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => host.AttachShadow(ShadowRootMode.Open)).Name);

        var inner = document.CreateElement("div");
        inner.SetAttribute("id", "inner");
        root.AppendChild(inner);
        Assert.True(inner.IsConnected);
        Assert.Null(document.GetElementById("inner"));
        Assert.Same(inner, root.GetElementById("inner"));
        Assert.Same(root, inner.GetRootNode());
        Assert.Same(document, inner.GetRootNode(composed: true));
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => root.CloneNode()).Name);
    }

    [Fact]
    public void A_composed_event_from_a_shadow_tree_is_retargeted_to_the_host_and_a_closed_tree_hides_its_path()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var host = document.CreateElement("x-card");
        body.AppendChild(host);
        var root = host.AttachShadow(ShadowRootMode.Closed);
        var button = document.CreateElement("button");
        root.AppendChild(button);
        var log = new List<string>();
        button.AddEventListener("click", new Recorder(log, "button"));
        root.AddEventListener("click", new Recorder(log, "root"));
        host.AddEventListener("click", new Recorder(log, "host"));
        IReadOnlyList<EventTarget>? seenFromBody = null;
        body.AddEventListener("click", new PathRecorder(path => seenFromBody = path));
        body.AddEventListener("click", new Recorder(log, "body"));

        var click = new Event("click") { Bubbles = true, Composed = true };
        button.DispatchEvent(click);

        Assert.Equal(["button:button:AtTarget", "root:button:Bubbling", "host:x-card:AtTarget", "body:x-card:Bubbling"], log);
        Assert.Same(host, click.Target);
        Assert.NotNull(seenFromBody);
        Assert.DoesNotContain(button, seenFromBody!);
        Assert.Same(host, seenFromBody![0]);
    }

    private sealed class RelatedRecorder(List<string> log, string name) : IEventListener
    {
        public void HandleEvent(Event @event) =>
            log.Add($"{name}:{((@event as FocusEvent)?.RelatedTarget as Element)?.Id ?? "null"}");
    }

    [Fact]
    public void The_related_target_is_retargeted_so_a_closed_shadow_tree_does_not_leak_through_it()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var outside = document.CreateElement("input");
        outside.SetAttribute("id", "outside");
        body.AppendChild(outside);
        var host = document.CreateElement("x-field");
        host.SetAttribute("id", "host");
        body.AppendChild(host);
        var root = host.AttachShadow(ShadowRootMode.Closed);
        var first = document.CreateElement("input");
        first.SetAttribute("id", "first");
        var second = document.CreateElement("input");
        second.SetAttribute("id", "second");
        root.AppendChild(first);
        root.AppendChild(second);
        var log = new List<string>();
        body.AddEventListener("focusin", new RelatedRecorder(log, "body"));
        root.AddEventListener("focusin", new RelatedRecorder(log, "root"));

        // From the inner input to an outside one: the document sees the host as the related target, not the inner input.
        var leaving = new FocusEvent("focusin") { Bubbles = true, Composed = true, RelatedTarget = first };
        outside.DispatchEvent(leaving);
        Assert.Equal(["body:host"], log);
        Assert.Same(host, leaving.RelatedTarget);

        // From one inner input to the other: inside the shadow tree both are seen, and the event does not leave it.
        log.Clear();
        var inside = new FocusEvent("focusin") { Bubbles = true, Composed = true, RelatedTarget = first };
        second.DispatchEvent(inside);
        Assert.Equal(["root:first"], log);
        Assert.Null(inside.RelatedTarget);
        Assert.Null(inside.Target);

        // Into the shadow tree from outside: the document sees the host as the target and the outside input as related.
        log.Clear();
        var entering = new FocusEvent("focusin") { Bubbles = true, Composed = true, RelatedTarget = outside };
        first.DispatchEvent(entering);
        Assert.Equal(["root:outside", "body:outside"], log);
    }

    [Fact]
    public void A_related_target_that_is_an_ancestor_of_the_host_lets_the_path_reach_the_document()
    {
        // Focus moves from a focusable wrapper to an input inside a component in that wrapper.
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var wrapper = document.CreateElement("div");
        wrapper.SetAttribute("id", "wrapper");
        body.AppendChild(wrapper);
        var host = document.CreateElement("x-field");
        host.SetAttribute("id", "host");
        wrapper.AppendChild(host);
        var root = host.AttachShadow(ShadowRootMode.Closed);
        var input = document.CreateElement("input");
        input.SetAttribute("id", "input");
        root.AppendChild(input);
        var log = new List<string>();
        root.AddEventListener("focusin", new RelatedRecorder(log, "root"));
        wrapper.AddEventListener("focusin", new RelatedRecorder(log, "wrapper"));
        body.AddEventListener("focusin", new RelatedRecorder(log, "body"));
        document.AddEventListener("focusin", new RelatedRecorder(log, "document"));
        IReadOnlyList<EventTarget>? seenFromDocument = null;
        document.AddEventListener("focusin", new PathRecorder(path => seenFromDocument = path));

        var focusin = new FocusEvent("focusin") { Bubbles = true, Composed = true, RelatedTarget = wrapper };
        input.DispatchEvent(focusin);

        Assert.Equal(["root:wrapper", "wrapper:wrapper", "body:wrapper", "document:wrapper"], log);
        Assert.Equal<EventTarget>([host, wrapper, body], seenFromDocument!.Take(3));
        Assert.Same(host, focusin.Target);
        Assert.Same(wrapper, focusin.RelatedTarget);
    }

    [Fact]
    public void An_event_that_is_not_composed_stops_at_the_shadow_root_and_loses_its_target()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var host = document.CreateElement("div");
        body.AppendChild(host);
        var root = host.AttachShadow(ShadowRootMode.Open);
        var inner = document.CreateElement("span");
        root.AppendChild(inner);
        var log = new List<string>();
        root.AddEventListener("ping", new Recorder(log, "root"));
        host.AddEventListener("ping", new Recorder(log, "host"));

        var ping = new Event("ping") { Bubbles = true };
        inner.DispatchEvent(ping);

        Assert.Equal(["root:span:Bubbling"], log);
        Assert.Null(ping.Target);
    }

    [Fact]
    public void An_event_at_a_slotted_node_passes_its_slot_and_the_shadow_root()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var host = document.CreateElement("div");
        body.AppendChild(host);
        var child = document.CreateElement("em");
        host.AppendChild(child);
        var root = host.AttachShadow(ShadowRootMode.Open);
        var slot = document.CreateElement("slot");
        root.AppendChild(slot);
        IReadOnlyList<EventTarget>? path = null;
        child.AddEventListener("tap", new PathRecorder(p => path = p));

        child.DispatchEvent(new Event("tap") { Bubbles = true });

        Assert.Equal<EventTarget>([child, slot, root, host, body], path!.Take(5));
    }

    private sealed class PathRecorder(Action<IReadOnlyList<EventTarget>> seen) : IEventListener
    {
        public void HandleEvent(Event @event) => seen(@event.ComposedPath());
    }

    private static List<Node> Flat(Node node)
    {
        var result = new List<Node>();
        foreach (var child in node.FlatTreeChildren)
        {
            result.Add(child);
        }

        return result;
    }
}
