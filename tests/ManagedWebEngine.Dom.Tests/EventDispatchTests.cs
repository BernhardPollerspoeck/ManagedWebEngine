namespace ManagedWebEngine.Dom.Tests;

public sealed class EventDispatchTests
{
    private sealed class Recorder(List<string> log, string name, Action<Event>? action = null) : IEventListener
    {
        public void HandleEvent(Event @event)
        {
            log.Add($"{name}:{@event.EventPhase}");
            action?.Invoke(@event);
        }
    }

    private static (Document Document, EventTarget Window, Element Body, Element Div) Tree()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var window = new EventTarget();
        document.DefaultView = window;
        var div = document.CreateElement("div");
        body.AppendChild(div);
        return (document, window, body, div);
    }

    [Fact]
    public void Capture_target_and_bubble_phases_run_in_order()
    {
        var (document, window, body, div) = Tree();
        var log = new List<string>();
        window.AddEventListener("click", new Recorder(log, "window-capture"), new EventListenerOptions(Capture: true));
        window.AddEventListener("click", new Recorder(log, "window"));
        body.AddEventListener("click", new Recorder(log, "body"));
        body.AddEventListener("click", new Recorder(log, "body-capture"), new EventListenerOptions(Capture: true));
        div.AddEventListener("click", new Recorder(log, "div"));
        div.AddEventListener("click", new Recorder(log, "div-capture"), new EventListenerOptions(Capture: true));
        document.AddEventListener("click", new Recorder(log, "document"));

        var result = div.DispatchEvent(new Event("click") { Bubbles = true });

        Assert.True(result);
        Assert.Equal(
        [
            "window-capture:Capturing", "body-capture:Capturing", "div-capture:AtTarget", "div:AtTarget", "body:Bubbling",
            "document:Bubbling", "window:Bubbling",
        ], log);
    }

    [Fact]
    public void A_non_bubbling_event_stops_at_the_target_and_resets_after_dispatch()
    {
        var (_, _, body, div) = Tree();
        var log = new List<string>();
        body.AddEventListener("focus", new Recorder(log, "body"));
        body.AddEventListener("focus", new Recorder(log, "body-capture"), new EventListenerOptions(Capture: true));
        div.AddEventListener("focus", new Recorder(log, "div", e => Assert.Same(div, e.CurrentTarget)));
        var focus = new Event("focus");

        div.DispatchEvent(focus);

        Assert.Equal(["body-capture:Capturing", "div:AtTarget"], log);
        Assert.Same(div, focus.Target);
        Assert.Null(focus.CurrentTarget);
        Assert.Equal(EventPhase.None, focus.EventPhase);
        Assert.False(focus.Dispatching);
    }

    [Fact]
    public void Load_does_not_reach_the_window_from_the_document()
    {
        var (document, window, _, _) = Tree();
        var log = new List<string>();
        window.AddEventListener("load", new Recorder(log, "window"));
        window.AddEventListener("other", new Recorder(log, "window"));

        document.DispatchEvent(new Event("load") { Bubbles = true });
        document.DispatchEvent(new Event("other") { Bubbles = true });

        Assert.Equal(["window:Bubbling"], log);
    }

    [Fact]
    public void StopPropagation_ends_the_path_after_the_current_target_and_stopImmediate_after_the_listener()
    {
        var (_, _, body, div) = Tree();
        var log = new List<string>();
        div.AddEventListener("click", new Recorder(log, "div1", e => e.StopPropagation()));
        div.AddEventListener("click", new Recorder(log, "div2"));
        body.AddEventListener("click", new Recorder(log, "body"));

        div.DispatchEvent(new Event("click") { Bubbles = true });
        Assert.Equal(["div1:AtTarget", "div2:AtTarget"], log);

        log.Clear();
        var (_, _, body2, div2) = Tree();
        div2.AddEventListener("click", new Recorder(log, "first", e => e.StopImmediatePropagation()));
        div2.AddEventListener("click", new Recorder(log, "second"));
        body2.AddEventListener("click", new Recorder(log, "body"));
        div2.DispatchEvent(new Event("click") { Bubbles = true });
        Assert.Equal(["first:AtTarget"], log);
    }

    [Fact]
    public void Listeners_removed_during_dispatch_do_not_run_and_added_ones_wait_for_the_next()
    {
        var (_, _, _, div) = Tree();
        var log = new List<string>();
        var second = new Recorder(log, "second");
        var late = new Recorder(log, "late");
        div.AddEventListener("click", new Recorder(log, "first", _ =>
        {
            div.RemoveEventListener("click", second);
            div.AddEventListener("click", late);
        }));
        div.AddEventListener("click", second);

        div.DispatchEvent(new Event("click"));
        Assert.Equal(["first:AtTarget"], log);

        log.Clear();
        div.DispatchEvent(new Event("click"));
        Assert.Equal(["first:AtTarget", "late:AtTarget"], log);
    }

    [Fact]
    public void The_same_callback_is_added_once_per_capture_flag()
    {
        var (_, _, _, div) = Tree();
        var log = new List<string>();
        var listener = new Recorder(log, "l");
        div.AddEventListener("click", listener);
        div.AddEventListener("click", listener);
        div.AddEventListener("click", listener, new EventListenerOptions(Capture: true));

        div.DispatchEvent(new Event("click"));

        Assert.Equal(["l:AtTarget", "l:AtTarget"], log);
        div.RemoveEventListener("click", listener, capture: true);
        div.RemoveEventListener("click", listener);
        Assert.False(div.HasEventListener("click"));
    }

    [Fact]
    public void Once_listeners_run_a_single_time()
    {
        var (_, _, _, div) = Tree();
        var log = new List<string>();
        div.AddEventListener("click", new Recorder(log, "once"), new EventListenerOptions(Once: true));

        div.DispatchEvent(new Event("click"));
        div.DispatchEvent(new Event("click"));

        Assert.Equal(["once:AtTarget"], log);
    }

    [Fact]
    public void PreventDefault_cancels_only_cancelable_events_outside_passive_listeners()
    {
        var (_, _, _, div) = Tree();
        div.AddEventListener("a", new Recorder([], "passive", e => e.PreventDefault()), new EventListenerOptions(Passive: true));
        div.AddEventListener("b", new Recorder([], "active", e => e.PreventDefault()));

        Assert.True(div.DispatchEvent(new Event("a") { Cancelable = true }));
        Assert.True(div.DispatchEvent(new Event("b")));
        var canceled = new Event("b") { Cancelable = true };
        Assert.False(div.DispatchEvent(canceled));
        Assert.True(canceled.DefaultPrevented);
    }

    [Fact]
    public void An_aborted_signal_removes_its_listeners_and_blocks_new_ones()
    {
        var (_, _, _, div) = Tree();
        var log = new List<string>();
        var signal = new AbortSignal();
        var aborts = new List<string>();
        signal.AddEventListener("abort", new Recorder(aborts, "abort"));
        div.AddEventListener("click", new Recorder(log, "signalled"), new EventListenerOptions(Signal: signal));

        div.DispatchEvent(new Event("click"));
        signal.Abort("why");
        div.DispatchEvent(new Event("click"));
        div.AddEventListener("click", new Recorder(log, "late"), new EventListenerOptions(Signal: signal));
        div.DispatchEvent(new Event("click"));

        Assert.Equal(["signalled:AtTarget"], log);
        Assert.Equal(["abort:AtTarget"], aborts);
        Assert.Equal("why", signal.Reason);
    }

    [Fact]
    public void Dispatching_an_event_twice_at_once_is_an_InvalidStateError()
    {
        var (_, _, body, div) = Tree();
        DomException? error = null;
        div.AddEventListener("click", new Recorder([], "nested", e => error = Assert.Throws<DomException>(() => body.DispatchEvent(e))));

        div.DispatchEvent(new Event("click"));

        Assert.Equal("InvalidStateError", error?.Name);
    }
}
