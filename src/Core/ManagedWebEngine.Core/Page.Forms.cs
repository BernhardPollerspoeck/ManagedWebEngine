using ManagedWebEngine.Core.Editing;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Layout;

namespace ManagedWebEngine.Core;

/// <summary>
/// Editing in text controls (#1179): typed text (<see cref="TextInput"/>) and pasted text (<see cref="PasteText"/>) go into
/// the focused text field; while one has the focus, the keys edit it (caret and word movement, Shift for selection,
/// Backspace and Delete, Ctrl+A/C/X inside the field, Enter in a textarea) instead of scrolling the viewport. The caret
/// blinks by scheduled frames while a field has the focus. autofocus focuses its element once the document is shown. The
/// field is the one focused in the focused browsing context (the one clicked last), so fields inside iframes edit alike.
/// </summary>
internal sealed partial class Page
{
    private Element? _caretOwner;
    private CancellationTokenSource? _blink;

    /// <summary>The focused element of the focused context if it is a text control.</summary>
    private Element? FocusedTextControl =>
        (_focusedContext ?? _top).Input.Focused is { } focused && TextFields.IsTextControl(focused) ? focused : null;

    /// <summary>
    /// Typed text: inserted into the focused text field, ignored without one, and held back after a canceled keydown or
    /// when a beforeinput listener cancels it.
    /// </summary>
    public void TextInput(string text)
    {
        if (ToFocusedRemoteFrame(new TextInput(_id, text)))
        {
            return;
        }

        if (_suppressText)
        {
            _suppressText = false;
            return;
        }

        Insert(text, "insertText");
    }

    private void Insert(string text, string inputType)
    {
        if (FocusedTextControl is { } field)
        {
            if (!FireBeforeInput(field, text, inputType))
            {
                return;
            }

            NoteFieldBefore(field);
            if (TextFields.Insert(field, text) && UserChanged(field))
            {
                Edited(field, inputType, text);
            }
        }
        else
        {
            // An editing host (contenteditable, #1385) takes the text into its DOM.
            EditingInsert(text, inputType);
        }
    }

    /// <summary>A key while a text field has the focus; true if the field handled it (Tab never: it moves the focus).</summary>
    private bool FieldKey(KeyInput key)
    {
        if (key.Action != KeyAction.Down || FocusedTextControl is not { } field)
        {
            return false;
        }

        if (Composing)
        {
            // The IME edits its composition with the keys; the field takes them only after it (#1384).
            return true;
        }

        var control = key.Modifiers.HasFlag(Modifiers.Control);
        var shift = key.Modifiers.HasFlag(Modifiers.Shift);
        if (key.Modifiers.HasFlag(Modifiers.Alt) || key.Modifiers.HasFlag(Modifiers.Meta) || key.Key == "Tab")
        {
            return false;
        }

        if (control && HistoryKey(key, TextFields.IsMutable(field) ? UndoStack.IfCreated(field) : null))
        {
            return true;
        }

        NoteFieldBefore(field);
        switch (key.Key)
        {
            case "a" or "A" when control:
                TextFields.SelectAll(field);
                CaretMoved();
                return true;

            case "c" or "C" when control:
                // The copy event (#1423) at the field; the selected text unless a listener canceled it.
                CopyOrCut(field, isCut: false,
                    () => TextFields.SelectedText(field) is { Length: > 0 } copied ? (copied, string.Empty) : null, null);
                return true;

            case "x" or "X" when control:
                // The cut event (#1423); a canceled one deletes nothing. A read-only field cuts nothing.
                CopyOrCut(field, isCut: true,
                    () => TextFields.SelectedText(field) is { Length: > 0 } cut && TextFields.IsMutable(field) ? (cut, string.Empty) : null,
                    () =>
                    {
                        if (TextFields.DeleteBackward(field, word: false) && UserChanged(field))
                        {
                            Edited(field, "deleteByCut", null);
                        }
                    });
                return true;

            case "v" or "V" when control:
                // The host reads its clipboard and sends PasteText; the key itself does nothing.
                return true;

            case "Backspace":
                if (TextFields.DeleteBackward(field, control) && UserChanged(field))
                {
                    Edited(field, control ? "deleteWordBackward" : "deleteContentBackward", null);
                }

                return true;

            case "Delete":
                if (TextFields.DeleteForward(field, control) && UserChanged(field))
                {
                    Edited(field, control ? "deleteWordForward" : "deleteContentForward", null);
                }

                return true;

            case "Enter":
                // Enter inserts a line break in a textarea; in an input it submits the form implicitly (#1180).
                if (!TextFields.IsMultiline(field))
                {
                    HideValidationMessage();
                    if (!control && !shift)
                    {
                        ImplicitSubmit(_focusedContext ?? _top, field);
                    }
                }
                else if (!control && TextFields.Insert(field, "\n") && UserChanged(field))
                {
                    Edited(field, "insertLineBreak", null);
                }

                return true;

            case "ArrowLeft" or "ArrowRight" or "ArrowUp" or "ArrowDown" or "Home" or "End":
                TextFields.Move(field, key.Key, control, shift);
                CaretMoved();
                return true;

            case "PageUp" or "PageDown":
                // The viewport scrolls only without a focused field.
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// The value of the focused field changed through the user: input fires at it (HTML 4.10.5.5), and change follows when
    /// the field loses the focus (<see cref="InputState.EditedControl"/>).
    /// </summary>
    private void Edited(Element field, string inputType, string? data)
    {
        RecordFieldEdit(field, inputType, data);
        NoteLoginInput(field);
        (_focusedContext ?? _top).Input.EditedControl = field;
        field.DispatchEvent(new InputEvent("input")
        {
            Bubbles = true, Composed = true, IsTrusted = true, View = field.NodeDocument.DefaultView, Data = data, InputType = inputType,
        });
        HideValidationMessage();
        CaretMoved();
    }

    /// <summary>The caret or selection of the focused field moved: the caret shows at once and blinks again from there.</summary>
    private void CaretMoved()
    {
        _caretOwner = null;
        UpdateCaret();
        RefreshEditing(restartBlink: true);
    }

    /// <summary>
    /// Starts the caret blinking when a text field got the focus and stops it when the focus left; called after every input
    /// that can move the focus.
    /// </summary>
    private void UpdateCaret()
    {
        EndStaleComposition();
        // The caret of a focused editing host (#1385) follows the document's selection.
        RefreshEditing(restartBlink: false);
        var field = FocusedTextControl;
        if (field == _caretOwner)
        {
            return;
        }

        _blink?.Cancel();
        _blink = null;
        _caretOwner = field;
        if (field is null)
        {
            return;
        }

        var state = TextFields.StateOf(field);
        state.CaretVisible = true;
        if (Services.CaretBlinkInterval is { } interval && interval > TimeSpan.Zero)
        {
            _blink = new CancellationTokenSource();
            _ = BlinkAsync(state, interval, _blink.Token);
        }
    }

    // Runs on the engine thread (its synchronization context): every toggle marks layout dirty, so the rendering update after
    // the task brings the next frame.
    private static async Task BlinkAsync(FormControlState state, TimeSpan interval, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(interval, cancellationToken);
                state.CaretVisible = !state.CaretVisible;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void StopCaret()
    {
        _blink?.Cancel();
        _blink = null;
        _caretOwner = null;
    }

    /// <summary>
    /// HTML 6.6.5: the first rendered, focusable element with autofocus gets the focus when the document of
    /// <paramref name="context"/> is shown.
    /// </summary>
    internal void Autofocus(BrowsingContext context, Document document)
    {
        var candidate = document.DocumentElement is { } root ? FindAutofocus(root) : null;
        if (candidate is not null)
        {
            context.Input.Focus(candidate, visible: TextFields.IsTextControl(candidate));
            UpdateCaret();
        }
    }

    private static Element? FindAutofocus(Element element)
    {
        if (ElementStyle.Of(element)?.Style.Display == Display.None)
        {
            return null;
        }

        if (element.HasAttribute("autofocus") && InputState.IsFocusable(element))
        {
            return element;
        }

        for (var child = element.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            if (FindAutofocus(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// A left press inside a text field puts its caret at the pressed character (Shift: extends the selection to it). The
    /// field's text is generated content, so its fragments are found by the field's box and its source offsets.
    /// </summary>
    private void FieldPointer(PointerInput pointer, BrowsingContext context)
    {
        if (pointer.Action != PointerAction.Down || pointer.Button != MouseButton.Left || FocusedTextControl is not { } field
            || context.Fragments is not { } fragments || ViewportOrigin(context) is not { } origin)
        {
            UpdateCaret();
            return;
        }

        // The state first: on the first press it does not exist yet, and the shown text is its initial value.
        var state = TextFields.StateOf(field);
        var point = new Primitives.Point(pointer.X / DeviceScale - origin.X + context.Scroll.X,
            pointer.Y / DeviceScale - origin.Y + context.Scroll.Y);
        if (FieldIndexAt(fragments.Root, field, point, 0, 0) is { } index)
        {
            state.Select(pointer.Modifiers.HasFlag(Modifiers.Shift) ? state.Anchor : index, index);
        }

        CaretMoved();
    }

    // The value index nearest to the point among the text fragments of the field's box: the nearest line first, then the
    // character boundary nearest to x. Null if the field has no box or shows no value (the placeholder, empty).
    private static int? FieldIndexAt(Fragment fragment, Element field, Primitives.Point point, float x, float y)
    {
        x += fragment.Offset.X;
        y += fragment.Offset.Y;
        if (fragment is BoxFragment box && box.Node == field)
        {
            if (TextFields.StateOf(field) is not { Value.Length: > 0 } state)
            {
                return 0;
            }

            int? best = null;
            var bestDy = float.PositiveInfinity;
            foreach (var (text, position) in TextsOf(box, x, y))
            {
                if (text.SourceOffsets.Count != text.Text.Length + 1)
                {
                    continue;
                }

                var dy = point.Y < position.Y ? position.Y - point.Y
                    : point.Y > position.Y + text.Size.Height ? point.Y - position.Y - text.Size.Height : 0;
                if (dy < bestDy)
                {
                    bestDy = dy;
                    best = Math.Min(state.Value.Length, text.SourceOffsets[BoundaryAt(text, point.X - position.X)]);
                }
            }

            return best;
        }

        var children = fragment switch
        {
            BoxFragment parent => parent.Children,
            LineFragment line => line.Children,
            _ => [],
        };
        foreach (var child in children)
        {
            if (FieldIndexAt(child, field, point, x, y) is { } index)
            {
                return index;
            }
        }

        return null;
    }

    private static IEnumerable<(TextFragment Text, Primitives.Point Position)> TextsOf(Fragment fragment, float x, float y)
    {
        var children = fragment switch
        {
            BoxFragment parent => parent.Children,
            LineFragment line => line.Children,
            _ => [],
        };
        foreach (var child in children)
        {
            var childX = x + child.Offset.X;
            var childY = y + child.Offset.Y;
            if (child is TextFragment text)
            {
                yield return (text, new Primitives.Point(childX, childY));
            }
            else
            {
                foreach (var nested in TextsOf(child, childX, childY))
                {
                    yield return nested;
                }
            }
        }
    }

    // The rendered character boundary nearest to x (from the fragment's left edge), as the layout's hit testing finds it.
    private static int BoundaryAt(TextFragment text, float x)
    {
        var run = text.Glyphs;
        var pen = 0f;
        for (var g = 0; g < run.GlyphIds.Length; g++)
        {
            var advance = run.Advances[g];
            if (x < pen + advance / 2)
            {
                return run.Clusters[g];
            }

            pen += advance;
        }

        return run.TextStart + run.TextLength;
    }
}

/// <summary>
/// Operating form controls (#1180): a click (press and release on the same control) toggles a checkbox, checks a radio button
/// (and unchecks its group), opens and closes a drop-down's list (drawn by layout as an overlay) and picks its options, selects
/// list box rows (Ctrl adds to a multiple one), resets or submits the form; a click on a label does that for its control (or
/// focuses it). Keys: Space on a checkbox, radio button or button; the arrows, Space, Enter and Escape in a select; Enter in an
/// input submits implicitly (HTML 4.10.21.2). Submission validates the constraints first: the first invalid control gets the
/// focus and a message bubble. The top-level page leaves the navigation to the host (<see cref="FormSubmitted"/>); an iframe
/// with no target or _self navigates itself.
/// </summary>
internal sealed partial class Page
{
    private Element? _pressedControl;
    private Element? _openSelect;
    private Element? _invalidShown;

    // The forms that fire their submission events now (HTML: firing submission events).
    private readonly HashSet<Element> _firingSubmissionEvents = [];

    /// <summary>
    /// The control a click on <paramref name="node"/> operates: the nearest option, button-like input, button, select, label
    /// or summary of a details element (unless the click is on a link inside it, which is the activation target then), or a
    /// details element without summary hit itself (its default legend).
    /// </summary>
    private static Element? ClickTarget(Node? node)
    {
        var inLink = false;
        for (var current = node; current is not null; current = current.ParentNode)
        {
            if (current is not Element { IsHtml: true } element)
            {
                continue;
            }

            inLink |= element.LocalName is HtmlNames.A or HtmlNames.Area && element.HasAttribute(AttributeNames.Href);
            switch (element.LocalName)
            {
                case "option" or "button" or "select" or "label":
                    return element;
                case "input" when Forms.InputType(element) is "checkbox" or "radio" or "submit" or "reset" or "button" or "file":
                    return element;
                case "summary" when Details.IsSummary(element):
                    return inLink ? null : element;
                case "details" when element == node && Details.SummaryOf(element) is null:
                    return element;
                case "input" or "textarea":
                    return null;
            }
        }

        return null;
    }

    /// <summary>The form part of <see cref="Pointer"/>, after the press moved the focus.</summary>
    private void FormPointer(PointerInput pointer, BrowsingContext context, Node? target)
    {
        if (pointer.Button != MouseButton.Left)
        {
            return;
        }

        if (pointer.Action == PointerAction.Down)
        {
            HideValidationMessage();
            _pressedControl = ClickTarget(target);
            if (_openSelect is { } open && !(target is not null && IsInclusiveAncestor(open, target)))
            {
                CloseDropDown();
            }
        }
        else if (pointer.Action == PointerAction.Up)
        {
            var control = ClickTarget(target);
            if (control is not null && control == _pressedControl)
            {
                Click(context, control, pointer.Modifiers);
            }

            _pressedControl = null;
        }
    }

    private static bool IsInclusiveAncestor(Node ancestor, Node node)
    {
        for (var current = node; current is not null; current = current.ParentNode)
        {
            if (current == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The activation behaviour of <paramref name="target"/>, the activation target of a script's <c>element.click()</c> no
    /// listener canceled (#1614; the checkbox, radio and label steps are the bindings' own, ClickOperations): a link is followed,
    /// a submit or reset button, a summary or a popover invoker acts as after a click of the mouse. The engine's own pages get
    /// nothing (the actions of the warning pages are the user's), and a file input asks for files only with transient
    /// activation (as in Chrome).
    /// </summary>
    internal void ActivateScriptClick(BrowsingContext context, Element target)
    {
        if (context.UrlWarning is not null || context.CertificateWarning is not null || context.UserAgentMaskWarning is not null)
        {
            return;
        }

        if (target.LocalName is HtmlNames.A or HtmlNames.Area)
        {
            if (context.BaseUrl is { } baseUrl && ResolveLink(target, baseUrl) is { } link)
            {
                FollowLink(context, target, link);
            }
        }
        else if (target.LocalName == "input" && Forms.InputType(target) == "file")
        {
            if (!Forms.IsDisabled(target) && HasTransientActivation)
            {
                RequestFiles(context, target);
            }
        }
        else
        {
            Click(context, target, Modifiers.None);
        }
    }

    /// <summary>The activation behaviour of a clicked control.</summary>
    private void Click(BrowsingContext context, Element control, Modifiers modifiers)
    {
        if (control.LocalName is "summary" or "details")
        {
            Details.Toggle(control.LocalName == "summary" ? control.ParentElement! : control);
            return;
        }

        if (control.LocalName == "option")
        {
            if (ClosestSelect(control) is { } owner && !Forms.IsDisabled(owner) && !Forms.IsDisabled(control))
            {
                var dropDown = Forms.IsDropDown(owner);
                Forms.SelectOption(owner, control, add: !dropDown && owner.HasAttribute("multiple") && modifiers.HasFlag(Modifiers.Control));
                UserChanged(owner);
                if (dropDown)
                {
                    CloseDropDown();
                }
            }

            return;
        }

        if (Forms.IsDisabled(control))
        {
            return;
        }

        // The buttons of the engine's own mask warning page (#1274); anywhere else they are ordinary buttons.
        if (context.UserAgentMaskWarning is { } maskWarning && control.LocalName == "button"
            && control.GetAttribute("id") is UserAgentMaskWarningPage.AcceptId or UserAgentMaskWarningPage.CancelId)
        {
            UserAgentMaskWarningAction(context, maskWarning.Site, control.GetAttribute("id") == UserAgentMaskWarningPage.AcceptId);
            return;
        }

        if (control.LocalName == "label")
        {
            if (Forms.LabeledControl(control) is { } labeled && !Forms.IsDisabled(labeled))
            {
                context.Input.FocusElement(labeled, visible: TextFields.IsTextControl(labeled));
                UpdateCaret();
                if (labeled.LocalName != "select" && ClickTarget(labeled) == labeled)
                {
                    Click(context, labeled, modifiers);
                }
            }

            return;
        }

        if (Forms.IsSelect(control))
        {
            if (Forms.IsDropDown(control))
            {
                if (_openSelect == control)
                {
                    CloseDropDown();
                }
                else
                {
                    OpenDropDown(control);
                }
            }

            return;
        }

        if (Forms.IsCheckbox(control) || Forms.IsRadio(control))
        {
            Activate(control);
        }
        else if (control.LocalName == "input" && Forms.InputType(control) == "file")
        {
            RequestFiles(context, control);
        }
        else if (Forms.IsSubmitButton(control) && Forms.FormOwner(control) is { } form)
        {
            Submit(context, form, control);
        }
        else if (PopoverTarget(control) is { } popover)
        {
            // popovertarget and popovertargetaction (#1236): toggle (the default), show or hide. An invoker runs the steps
            // without exceptions (HTML: throwExceptions false): a popover that cannot change (a modal dialog, removed by a
            // beforetoggle listener) just stays as it is.
            try
            {
                switch (control.GetAttribute("popovertargetaction")?.Trim().ToLowerInvariant())
                {
                    case "show":
                        if (!Popovers.IsShowing(popover))
                        {
                            Popovers.Show(popover, control);
                        }

                        break;
                    case "hide":
                        Popovers.Hide(popover);
                        break;
                    default:
                        Popovers.Toggle(popover, null, control);
                        break;
                }
            }
            catch (DomException)
            {
            }
        }
        else if (Forms.IsResetButton(control) && Forms.FormOwner(control) is { } resetForm)
        {
            // The reset event (HTML 4.10.21.4): a listener that cancels it keeps the controls as they are.
            if (resetForm.DispatchEvent(new Event("reset") { Bubbles = true, Cancelable = true, IsTrusted = true }))
            {
                Forms.Reset(resetForm);
            }
        }
    }

    // The popover a button (button, or input of type button, submit, reset or image) controls with popovertarget; none for a
    // submit button of a form (HTML 6.12.6).
    private static Element? PopoverTarget(Element control)
    {
        if (!control.IsHtml || control.GetAttribute("popovertarget") is not { } id || id.Length == 0
            || !(control.LocalName == "button" || (control.LocalName == "input" && Forms.InputType(control) is "button" or "submit" or "reset" or "image"))
            || (Forms.IsSubmitButton(control) && Forms.FormOwner(control) is not null)
            || control.NodeDocument.GetElementById(id) is not { } target || Popovers.State(target) is null)
        {
            return null;
        }

        return target;
    }

    private static Element? ClosestSelect(Element option)
    {
        for (var ancestor = option.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
        {
            if (ancestor.LocalName == "select")
            {
                return ancestor;
            }

            if (ancestor.LocalName != "optgroup")
            {
                return null;
            }
        }

        return null;
    }

    private void OpenDropDown(Element select)
    {
        CloseDropDown();
        var state = Forms.SelectStateOf(select);
        state.ActiveOption = Math.Max(0, Forms.SelectedIndex(select));
        state.Open = true;
        _openSelect = select;
    }

    private void CloseDropDown()
    {
        if (_openSelect?.FormState is { } state)
        {
            state.Open = false;
        }

        _openSelect = null;
    }

    // A checkbox or radio button activated by the user: a changed checkedness fires input and change (HTML 4.10.5.1.16, .17).
    private static void Activate(Element control)
    {
        var was = FormControlState.IsChecked(control);
        Forms.Activate(control);
        UserChanged(control);
        if (FormControlState.IsChecked(control) != was)
        {
            control.DispatchEvent(new Event("input") { Bubbles = true, Composed = true, IsTrusted = true });
            control.DispatchEvent(new Event("change") { Bubbles = true, IsTrusted = true });
        }
    }

    // The user changed the control (or tried to submit its form): from now on :user-valid and :user-invalid match it (#1234).
    // A radio button's whole group counts, as do the other radio buttons whose validity follows the group's checkedness.
    private static bool UserChanged(Element control)
    {
        control.SetState(ElementState.UserInteracted, true);
        if (Forms.IsRadio(control))
        {
            foreach (var radio in Forms.RadioGroup(control))
            {
                radio.SetState(ElementState.UserInteracted, true);
                radio.NoteFormStateChanged();
            }
        }

        return true;
    }

    private void HideValidationMessage()
    {
        if (_invalidShown?.FormState is { } state)
        {
            state.ValidationMessage = null;
        }

        _invalidShown = null;
    }

    /// <summary>The keys of the focused form control that is no text field; true if it handled the key.</summary>
    private bool FormKey(KeyInput key)
    {
        if (key.Action != KeyAction.Down)
        {
            return false;
        }

        HideValidationMessage();
        var context = _focusedContext ?? _top;
        if (context.Input.Focused is not { IsHtml: true } focused || Forms.IsDisabled(focused))
        {
            return false;
        }

        var plain = key.Modifiers == Modifiers.None;
        if (Forms.IsSelect(focused))
        {
            return SelectKey(context, focused, key, plain);
        }

        if (!plain)
        {
            return false;
        }

        if (key.Key == " " && (Forms.IsCheckbox(focused) || Forms.IsRadio(focused)))
        {
            Activate(focused);
            return true;
        }

        // Enter and Space on a focused summary: a click a listener can cancel, then the details element opens or closes.
        if (key.Key is " " or "Enter" && Details.IsSummary(focused))
        {
            if (FireSyntheticClick(focused))
            {
                Click(context, focused, key.Modifiers);
            }

            return true;
        }

        if (key.Key is " " or "Enter" && ClickTarget(focused) == focused && focused.LocalName is "button" or "input"
            && !(Forms.IsCheckbox(focused) || Forms.IsRadio(focused)))
        {
            Click(context, focused, key.Modifiers);
            return true;
        }

        if (key.Key == "Enter" && focused.LocalName == "input")
        {
            ImplicitSubmit(context, focused);
            return true;
        }

        return false;
    }

    private bool SelectKey(BrowsingContext context, Element select, KeyInput key, bool plain)
    {
        var options = Forms.Options(select);
        var state = Forms.SelectStateOf(select);
        if (_openSelect == select)
        {
            switch (key.Key)
            {
                case "ArrowDown" or "ArrowUp" when plain:
                    state.ActiveOption = Forms.NextEnabled(options, state.ActiveOption, key.Key == "ArrowDown" ? 1 : -1);
                    return true;
                case "Enter" or " " when plain:
                    if (state.ActiveOption >= 0 && state.ActiveOption < options.Count && !Forms.IsDisabled(options[state.ActiveOption]))
                    {
                        Forms.SelectOption(select, options[state.ActiveOption]);
                        UserChanged(select);
                    }

                    CloseDropDown();
                    return true;
                case "Escape":
                    CloseDropDown();
                    return true;
                case "Tab":
                    CloseDropDown();
                    return false;
                default:
                    return true;
            }
        }

        var dropDown = Forms.IsDropDown(select);
        if (dropDown && (key.Key == " " && plain || key.Key == "F4" && plain || key.Key == "ArrowDown" && key.Modifiers == Modifiers.Alt))
        {
            OpenDropDown(select);
            return true;
        }

        if (key.Key is "ArrowDown" or "ArrowUp" && plain)
        {
            var current = Forms.SelectedIndex(select);
            var next = Forms.NextEnabled(options, current, key.Key == "ArrowDown" ? 1 : -1);
            if (next >= 0 && next < options.Count)
            {
                Forms.SelectOption(select, options[next]);
                UserChanged(select);
            }

            return true;
        }

        if (key.Key == "Enter" && plain)
        {
            ImplicitSubmit(context, select);
            return true;
        }

        return false;
    }

    // The submission events of Submit (HTML 4.10.21.3): interactive validation unless novalidate or formnovalidate says otherwise
    // (an invalid event at every invalid control; the first one whose event was not canceled shows its message), then the submit
    // event. False when the submission ends here: an invalid control, a canceled submit event or a form no longer connected.
    private bool SubmissionEvents(BrowsingContext context, Element form, Element? submitter)
    {
        if (!form.HasAttribute("novalidate") && submitter?.HasAttribute("formnovalidate") != true
            && Forms.InvalidControls(form) is { Count: > 0 } invalidControls)
        {
            // A submission attempt counts as user interaction for :user-valid and :user-invalid of every control (#1234).
            foreach (var control in Forms.Controls(form))
            {
                UserChanged(control);
            }

            // Interactive validation (HTML 4.10.20.2): an invalid event at every invalid control; the first one whose event was not
            // canceled shows its message. The form is not submitted either way.
            (Element Control, string Message)? report = null;
            foreach (var (invalid, message) in invalidControls)
            {
                if (invalid.DispatchEvent(new Event("invalid") { Cancelable = true, IsTrusted = true }) && report is null)
                {
                    report = (invalid, message);
                }
            }

            if (report is var (shown, shownMessage))
            {
                ReportValidity(context, shown, shownMessage);
            }

            return false;
        }

        // The submit event (HTML 4.10.21.3, step 6): a listener that cancels it stops the submission, as script-driven forms do.
        return form.DispatchEvent(new Event("submit") { Bubbles = true, Cancelable = true, IsTrusted = true }) && form.IsConnected;
    }


    /// <summary>
    /// Reports a control's validity problem to the user (HTML 4.10.20.2): the message bubble at the control, which gets the focus;
    /// the submission attempt and a script's <c>reportValidity()</c> use it.
    /// </summary>
    internal void ReportValidity(BrowsingContext context, Element control, string message)
    {
        HideValidationMessage();

        // A form-associated custom element (#1307) shows its message and gets the focus at its validation anchor, if any.
        var custom = FormValidation.IsFormAssociatedCustomElement(control);
        var state = custom ? control.GetOrCreateFormState(string.Empty)
            : TextFields.IsTextControl(control) ? TextFields.StateOf(control)
            : Forms.IsSelect(control) ? Forms.SelectStateOf(control)
            : Forms.StateOf(control);
        state.ValidationMessage = message;
        _invalidShown = control;
        context.Input.FocusElement(custom ? control.Internals!.ValidationAnchor ?? control : control, visible: true);
        UpdateCaret();
    }

    /// <summary>
    /// Implicit submission (HTML 4.10.21.2): Enter in a field clicks the form's default button (nothing if it is disabled), or
    /// without one submits the form if it has at most one field that blocks implicit submission.
    /// </summary>
    private void ImplicitSubmit(BrowsingContext context, Element field)
    {
        if (Forms.FormOwner(field) is not { } form)
        {
            return;
        }

        if (Forms.DefaultButton(form) is { } button)
        {
            if (!Forms.IsDisabled(button))
            {
                Click(context, button, Modifiers.None);
            }

            return;
        }

        if (Forms.AllowsImplicitSubmission(form))
        {
            Submit(context, form, null);
        }
    }

    /// <summary>
    /// Submits <paramref name="form"/> (HTML 4.10.21.3): validates its constraints unless novalidate or formnovalidate says
    /// otherwise, fires submit (a canceled one ends it), then plans the request and hands it to the host (top level) or navigates the iframe.
    /// <paramref name="fromSubmitMethod"/> (a script's <c>form.submit()</c>) skips the validation and the submit event.
    /// </summary>
    internal void Submit(BrowsingContext context, Element form, Element? submitter, bool fromSubmitMethod = false)
    {
        if (context.Document is not { } document || context.BaseUrl is not { } baseUrl)
        {
            return;
        }

        if (!fromSubmitMethod)
        {
            // HTML 4.10.21.3: while a form fires its submission events (invalid, submit), another submission of it does nothing,
            // so a requestSubmit() inside a submit listener cannot recurse.
            if (!_firingSubmissionEvents.Add(form))
            {
                return;
            }

            try
            {
                if (!SubmissionEvents(context, form, submitter))
                {
                    return;
                }
            }
            finally
            {
                _firingSubmissionEvents.Remove(form);
            }
        }

        // method=dialog (#1236): closes the form's dialog with the submitter's value instead of a request.
        if ((submitter?.GetAttribute("formmethod") ?? form.GetAttribute("method"))?.Trim().Equals("dialog", StringComparison.OrdinalIgnoreCase) == true)
        {
            for (var ancestor = form.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
            {
                if (Dialogs.IsDialog(ancestor))
                {
                    if (Dialogs.IsOpen(ancestor))
                    {
                        Dialogs.Close(ancestor, submitter?.GetAttribute("value"));
                        UpdateCaret();
                    }

                    break;
                }
            }

            return;
        }

        if (Forms.Plan(form, submitter, document.Url, baseUrl) is not { } plan)
        {
            return;
        }

        // CSP form-action (and upgrade-insecure-requests) of the form's document: a refused submission does not happen.
        var csp = BrowsingContext.CspOf(document);
        if (Primitives.Url.TryParse(plan.Url, null, out var action))
        {
            action = csp.Upgrade(action!);
            plan = plan with { Url = action.Href };
            if (context.Refused(csp.CheckFormAction(action, document.Origin), document))
            {
                return;
            }
        }

        // A login form's submission goes to the host's password manager (#1392), whatever the target.
        SubmittedLogin(context, form, plan.Url);

        if (MailMode)
        {
            // Mail mode (#1457): every submitted form, whatever its target or frame, is the host's.
            Publish(new FormSubmitted(_id, plan.Url, plan.Method, plan.Body, plan.ContentType));
            return;
        }

        var name = (plan.Target ?? BaseTarget(context))?.Trim() ?? string.Empty;
        var target = name.ToLowerInvariant();
        if (target is not ("" or "_self" or "_parent" or "_top"))
        {
            // Another window (#1270): a new window gets the form's method and body; forms open with opener (HTML: rel applies).
            var rel = (form.GetAttribute("rel") ?? string.Empty).ToLowerInvariant();
            OpenWindow(plan.Url, name, rel.Contains("noopener") || rel.Contains("noreferrer"), default, document.Url.Href, plan.Method,
                plan.Body, plan.ContentType);
            return;
        }

        var destination = context.IsTop ? null : target switch
        {
            "" or "_self" => context,
            "_parent" => context.Parent!.IsTop ? null : context.Parent,
            _ => null,
        };
        if (destination is null)
        {
            Publish(new FormSubmitted(_id, plan.Url, plan.Method, plan.Body, plan.ContentType));
            return;
        }

        destination.Navigate(default, plan.Url, revalidate: false,
            plan.Method == "POST" ? new DocumentRequest(plan.Method, plan.Body ?? [], plan.ContentType) : null);
    }
}
