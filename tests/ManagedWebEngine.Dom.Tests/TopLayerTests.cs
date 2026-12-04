namespace ManagedWebEngine.Dom.Tests;

/// <summary>The top layer, inertness and the dialog and popover steps of the DOM (#1236).</summary>
public sealed class TopLayerTests
{
    [Fact]
    public void Inert_attribute_makes_the_subtree_inert()
    {
        var (_, _, _, body) = TestDocuments.CreateHtml();
        var section = body.NodeDocument.CreateElement("section");
        var inner = body.NodeDocument.CreateElement("button");
        body.AppendChild(section);
        section.AppendChild(inner);

        Assert.False(Document.IsInert(inner));
        section.SetAttribute("inert", string.Empty);

        Assert.True(Document.IsInert(section));
        Assert.True(Document.IsInert(inner));
        Assert.False(Document.IsInert(body));
    }

    [Fact]
    public void ShowModal_puts_the_dialog_into_the_top_layer_and_makes_the_rest_inert_until_it_closes()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var outside = document.CreateElement("button");
        var dialog = document.CreateElement("dialog");
        var inside = document.CreateElement("button");
        body.AppendChild(outside);
        body.AppendChild(dialog);
        dialog.AppendChild(inside);
        var focused = (Element?)null;
        document.FocusedElement = () => focused;
        document.FocusRequested = element => focused = element;
        document.IsFocusable = element => element.LocalName == "button" && !Document.IsInert(element);
        focused = outside;
        var events = new List<string>();
        dialog.AddEventListener("close", new Listener(e => events.Add(e.Type)));

        Dialogs.ShowModal(dialog);

        Assert.True(dialog.HasAttribute("open"));
        Assert.Equal([dialog], document.TopLayer);
        Assert.Equal(dialog, document.BlockingModal);
        Assert.True((dialog.State & ElementState.Modal) != 0);
        Assert.True(Document.IsInert(outside));
        Assert.True(Document.IsInert(body));
        Assert.False(Document.IsInert(inside));
        Assert.False(Document.IsInert(document));
        Assert.Equal(inside, focused);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => Dialogs.Show(dialog)).Name);

        Dialogs.Close(dialog, "done");

        Assert.False(dialog.HasAttribute("open"));
        Assert.Empty(document.TopLayer);
        Assert.False(Document.IsInert(outside));
        Assert.Equal("done", Dialogs.ReturnValue(dialog));
        Assert.Equal(outside, focused);
        Assert.Equal(["close"], events);
    }

    [Fact]
    public void RequestClose_fires_cancel_and_a_canceled_cancel_keeps_the_dialog_open()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var dialog = document.CreateElement("dialog");
        body.AppendChild(dialog);
        var events = new List<string>();
        var cancel = true;
        dialog.AddEventListener("cancel", new Listener(e =>
        {
            events.Add(e.Type);
            if (cancel)
            {
                e.PreventDefault();
            }
        }));
        dialog.AddEventListener("close", new Listener(e => events.Add(e.Type)));
        Dialogs.ShowModal(dialog);

        Dialogs.RequestClose(dialog, "a");
        Assert.True(dialog.HasAttribute("open"));
        cancel = false;
        Dialogs.RequestClose(dialog, "b");

        Assert.False(dialog.HasAttribute("open"));
        Assert.Equal(["cancel", "cancel", "close"], events);
        Assert.Equal("b", Dialogs.ReturnValue(dialog));
    }

    [Fact]
    public void Show_opens_the_dialog_in_place_without_the_top_layer()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var dialog = document.CreateElement("dialog");
        body.AppendChild(dialog);

        Dialogs.Show(dialog);

        Assert.True(dialog.HasAttribute("open"));
        Assert.Empty(document.TopLayer);
        Assert.False(Document.IsInert(body));
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => Dialogs.ShowModal(dialog)).Name);
    }

    [Fact]
    public void Auto_popovers_close_the_ones_that_are_not_their_ancestors_and_manual_ones_stay()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        Element Popover(Node parent, string state)
        {
            var element = document.CreateElement("div");
            element.SetAttribute("popover", state);
            parent.AppendChild(element);
            return element;
        }

        var menu = Popover(body, "auto");
        var submenu = Popover(menu, "");
        var other = Popover(body, "auto");
        var toast = Popover(body, "manual");
        var toggles = new List<string>();
        menu.AddEventListener("toggle", new Listener(e => toggles.Add(((ToggleEvent)e).NewState)));

        Popovers.Show(toast);
        Popovers.Show(menu);
        Popovers.Show(submenu);
        Assert.Equal([menu, submenu], Popovers.AutoStack(document));
        Assert.True((submenu.State & ElementState.PopoverOpen) != 0);

        Popovers.Show(other);

        Assert.Equal([other], Popovers.AutoStack(document));
        Assert.False(Popovers.IsShowing(menu));
        Assert.False(Popovers.IsShowing(submenu));
        Assert.True(Popovers.IsShowing(toast));
        Assert.Equal([toast, other], document.TopLayer);
        Assert.Equal(["open", "closed"], toggles);

        // Light dismiss: a press inside the popover keeps it, one outside closes it; the manual one stays.
        Popovers.LightDismiss(document, other);
        Assert.True(Popovers.IsShowing(other));
        // A press on the button that controls it keeps it too: the button's click toggles it.
        var button = document.CreateElement("button");
        other.SetAttribute("id", "other");
        button.SetAttribute("popovertarget", "other");
        body.AppendChild(button);
        Popovers.LightDismiss(document, button);
        Assert.True(Popovers.IsShowing(other));
        Popovers.LightDismiss(document, body);
        Assert.False(Popovers.IsShowing(other));
        Assert.True(Popovers.IsShowing(toast));
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => Popovers.Show(body)).Name);
    }

    [Fact]
    public void Canceled_beforetoggle_keeps_the_popover_hidden()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var popover = document.CreateElement("div");
        popover.SetAttribute("popover", "auto");
        body.AppendChild(popover);
        popover.AddEventListener("beforetoggle", new Listener(e => e.PreventDefault()));

        Popovers.Show(popover);

        Assert.False(Popovers.IsShowing(popover));
        Assert.Empty(document.TopLayer);
    }

    private sealed class Listener(Action<Event> handle) : IEventListener
    {
        public void HandleEvent(Event @event) => handle(@event);
    }
}
