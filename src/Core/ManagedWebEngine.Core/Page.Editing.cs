using ManagedWebEngine.Core.Editing;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Layout;

namespace ManagedWebEngine.Core;

/// <summary>
/// Editing in an editing host (contenteditable, #1385): while one has the focus, typed and pasted text, the editing keys and
/// the IME composition change its DOM through the document's selection (<see cref="RichTextEditing"/>). Every command fires
/// a cancelable beforeinput at the host with its inputType, data and target ranges, then input; a canceled beforeinput
/// leaves the DOM as it is (editors such as ProseMirror, Lexical and Slate do the change themselves then). The caret blinks
/// at a collapsed selection inside the host (<see cref="Document.Editing"/>, painted by the layout's paint phase).
/// </summary>
internal sealed partial class Page
{
    private EditingComposition? _editingComposition;
    private Document? _editingDocument;
    private Element? _editingHost;
    private CancellationTokenSource? _editingBlink;

    /// <summary>An IME composition in an editing host: the text node it stands in, its start and its text.</summary>
    private sealed class EditingComposition(Element host)
    {
        public Element Host { get; } = host;

        public Dom.Text? Node { get; set; }

        public int Start { get; set; }

        public string Data { get; set; } = string.Empty;
    }

    /// <summary>The focused element of the focused context if it is an editing host that is not inert.</summary>
    private Element? FocusedEditingHost
    {
        get
        {
            var context = _focusedContext ?? _top;
            var focused = context.Input.Focused;
            if (focused is not null && ContentEditable.IsEditingHost(focused))
            {
                return Document.IsInert(focused) ? null : focused;
            }

            // designMode (#1421): the body of a document in design mode edits, also while an element inside it (a link, an
            // element with tabindex) has the focus; a text control there keeps its own editing.
            return context.Document is { DesignMode: true } document && (document.Body ?? document.DocumentElement) is { } root
                && (focused is null || ContentEditable.EditingHostOf(focused) == root) && !Document.IsInert(root) ? root : null;
        }
    }

    private static bool IsInside(Element host, Node node) => host == node || host.Contains(node);

    /// <summary>The selection of the host's document as two points; null if it does not lie inside the host.</summary>
    private static (DomPoint Start, DomPoint End)? HostSelection(Element host)
    {
        if (host.OwnerDocument?.SelectionIfCreated?.Range is not { } range
            || !IsInside(host, range.StartContainer) || !IsInside(host, range.EndContainer))
        {
            return null;
        }

        return (new DomPoint(range.StartContainer, range.StartOffset), new DomPoint(range.EndContainer, range.EndOffset));
    }

    private void CollapseIn(Element host, DomPoint caret)
    {
        host.OwnerDocument!.Selection.Collapse(caret.Node, caret.Offset);
        SelectIn(_focusedContext ?? _top);
        _needsFrame = true;
    }

    /// <summary>
    /// One editing command: beforeinput (cancelable unless composing) with the target range, the change, then input. False if
    /// a listener canceled it or nothing was to do.
    /// </summary>
    private bool RunEditing(Element host, string inputType, string? data, (DomPoint Start, DomPoint End) target, Func<DomPoint?> change,
        bool composing = false)
    {
        var view = host.NodeDocument.DefaultView;
        var before = new InputEvent("beforeinput")
        {
            Bubbles = true, Cancelable = !composing, Composed = true, IsTrusted = true, View = view, Data = data, InputType = inputType,
            IsComposing = composing,
            TargetRanges = [new StaticRange(target.Start.Node, target.Start.Offset, target.End.Node, target.End.Offset)],
        };
        if ((!host.DispatchEvent(before) && !composing) || !host.IsConnected || FocusedEditingHost != host)
        {
            return false;
        }

        // A command that found nothing to change (Delete at the end of the last block) fires no input. Its DOM changes are
        // one step of the document's undo history (#1422).
        var step = new DomUndoStep(host, inputType, data);
        if (step.Record(change) is not { } caret)
        {
            CaretMoved();
            return false;
        }

        CollapseIn(host, caret);
        step.Commit();
        host.DispatchEvent(new InputEvent("input")
        {
            Bubbles = true, Composed = true, IsTrusted = true, View = view, Data = data, InputType = inputType, IsComposing = composing,
        });
        CaretMoved();
        return true;
    }

    /// <summary>Typed or pasted text into the focused editing host: replaces the selection; pasted lines become paragraphs.</summary>
    private bool EditingInsert(string text, string inputType)
    {
        if (FocusedEditingHost is not { } host)
        {
            return false;
        }

        var plain = ContentEditable.IsPlaintextOnly(host);
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var target = HostSelection(host) ?? EnsureCaret(host);
        RunEditing(host, inputType, text, target, () =>
        {
            var caret = DeleteSelection(host);
            if (plain || inputType != "insertFromPaste" || !text.Contains('\n', StringComparison.Ordinal))
            {
                return RichTextEditing.InsertText(caret.Node, caret.Offset, plain ? text : text.Replace("\n", " ", StringComparison.Ordinal));
            }

            var lines = text.Split('\n');
            caret = RichTextEditing.InsertText(caret.Node, caret.Offset, lines[0]);
            foreach (var line in lines.Skip(1))
            {
                caret = RichTextEditing.InsertParagraph(host, caret);
                caret = RichTextEditing.InsertText(caret.Node, caret.Offset, line);
            }

            return caret;
        });
        return true;
    }

    // The selection inside the host deleted (it joins blocks across), or the caret where it is.
    private static DomPoint DeleteSelection(Element host)
    {
        var (start, end) = HostSelection(host) ?? (RichTextEditing.FirstPosition(host), RichTextEditing.FirstPosition(host));
        if (start == end)
        {
            return start;
        }

        var range = new Dom.Range(host.OwnerDocument!);
        range.SetStart(start.Node, start.Offset);
        range.SetEnd(end.Node, end.Offset);
        return RichTextEditing.DeleteRange(host, range);
    }

    // A selection inside the host, at its start when there is none (the focus came by Tab or script).
    private (DomPoint Start, DomPoint End) EnsureCaret(Element host)
    {
        if (HostSelection(host) is { } selection)
        {
            return selection;
        }

        var first = RichTextEditing.FirstPosition(host);
        host.OwnerDocument!.Selection.Collapse(first.Node, first.Offset);
        return (first, first);
    }

    /// <summary>A key while an editing host has the focus; true if it handled the key (Tab never: it moves the focus).</summary>
    private bool EditingKey(KeyInput key)
    {
        if (key.Action != KeyAction.Down || FocusedEditingHost is not { } host)
        {
            return false;
        }

        if (Composing)
        {
            return true;
        }

        var control = key.Modifiers.HasFlag(Modifiers.Control);
        var shift = key.Modifiers.HasFlag(Modifiers.Shift);
        if (key.Modifiers.HasFlag(Modifiers.Alt) || key.Modifiers.HasFlag(Modifiers.Meta) || key.Key == "Tab")
        {
            return false;
        }

        if (control && HistoryKey(key, UndoStack.IfCreated(host.OwnerDocument!)))
        {
            return true;
        }

        var plain = ContentEditable.IsPlaintextOnly(host);
        var (start, end) = EnsureCaret(host);
        switch (key.Key)
        {
            case "a" or "A" when control:
                // Ctrl+A selects the host's content, not the page.
                var (first, last) = RichTextEditing.Contents(host);
                host.OwnerDocument!.Selection.SetBaseAndExtent(first.Node, first.Offset, last.Node, last.Offset);
                SelectIn(_focusedContext ?? _top);
                _needsFrame = true;
                CaretMoved();
                return true;

            case "b" or "B" or "i" or "I" or "u" or "U" when control && !shift:
                return EditingShortcut(host, key.Key);

            case "c" or "C" when control:
                // The page's copy (Page.Selection.cs) copies the selected text.
                return false;

            case "x" or "X" when control:
                // The cut event (#1423) at the host; the selection's text and HTML, then its deletion, unless a listener canceled it.
                CopyOrCut(host, isCut: true, () =>
                {
                    UpdateLayoutNow();
                    return HostSelection(host) is var (from, to) && from != to && (_focusedContext ?? _top) is { Fragments: { } fragments } context
                        && context.Selection.Range is { } selected && TextSelection.TextOf(fragments, selected) is { Length: > 0 } cut
                        ? (cut, SelectionHtml(host.OwnerDocument!))
                        : null;
                }, () =>
                {
                    if (HostSelection(host) is { } selection && FocusedEditingHost == host)
                    {
                        RunEditing(host, "deleteByCut", null, selection, () => DeleteSelection(host));
                    }
                });
                return true;

            case "v" or "V" when control:
                // The host reads its clipboard and sends PasteText.
                return true;

            case "Backspace" or "Delete":
                Delete(host, start, end, forward: key.Key == "Delete", word: control);
                return true;

            case "Enter" when !control:
                if (plain || shift)
                {
                    var lineFeed = plain || PreservesLineFeeds(RichTextEditing.BlockOf(start.Node, host));
                    RunEditing(host, "insertLineBreak", null, (start, end), () =>
                    {
                        var caret = DeleteSelection(host);
                        return RichTextEditing.InsertLineBreak(host, caret, lineFeed);
                    });
                }
                else
                {
                    RunEditing(host, "insertParagraph", null, (start, end), () => RichTextEditing.InsertParagraph(host, DeleteSelection(host)));
                }

                return true;

            case "ArrowLeft" or "ArrowRight" or "ArrowUp" or "ArrowDown" or "Home" or "End":
                MoveInHost(host, key.Key, control, shift);
                return true;

            case " " or "PageUp" or "PageDown":
                // The page does not scroll while an editing host has the focus: Space arrives as typed text, and the
                // page keys stay with the editor, as in a text field.
                return true;

            default:
                return false;
        }
    }

    private static bool PreservesLineFeeds(Element block) =>
        ElementStyle.Of(block)?.Style.WhiteSpaceCollapse is WhiteSpaceCollapse.Preserve or WhiteSpaceCollapse.PreserveBreaks
            or WhiteSpaceCollapse.BreakSpaces;

    // Backspace and Delete: the selection, else a character or word, a br, or the join of two blocks.
    private void Delete(Element host, DomPoint start, DomPoint end, bool forward, bool word)
    {
        var inputType = word
            ? forward ? "deleteWordForward" : "deleteWordBackward"
            : forward ? "deleteContentForward" : "deleteContentBackward";
        if (start != end)
        {
            RunEditing(host, inputType, null, (start, end), () => DeleteSelection(host));
            return;
        }

        if (RichTextEditing.DeletionRange(host, start, forward, word) is { } span)
        {
            RunEditing(host, inputType, null, span, () =>
            {
                var range = new Dom.Range(host.OwnerDocument!);
                range.SetStart(span.Start.Node, span.Start.Offset);
                range.SetEnd(span.End.Node, span.End.Offset);
                return RichTextEditing.DeleteRange(host, range);
            });
            return;
        }

        var block = RichTextEditing.BlockOf(start.Node, host);
        if (block == host && !forward)
        {
            return;
        }

        // At the edge of a block: it joins with its neighbour; the target range is the seam, as far as it is known before.
        var dry = forward ? RichTextEditing.LastPosition(block) : RichTextEditing.FirstPosition(block);
        RunEditing(host, inputType, null, (dry, dry), () => RichTextEditing.JoinBlocks(host, start, forward));
    }

    // Caret movement in the host: Left/Right by character (Ctrl: word) through the rendered text, Up/Down by line, Home/End to
    // the line's ends; with Shift the selection's focus moves, its anchor stays.
    private void MoveInHost(Element host, string key, bool word, bool extend)
    {
        // The movement goes through the rendered text: the layout of the last edit first.
        UpdateLayoutNow();
        var context = _focusedContext ?? _top;
        var selection = host.OwnerDocument!.Selection;
        if (selection.AnchorNode is not { } anchorNode || selection.FocusNode is not { } focusNode || context.Fragments is not { } fragments)
        {
            return;
        }

        var anchor = new DomPoint(anchorNode, selection.AnchorOffset);
        var focus = new DomPoint(focusNode, selection.FocusOffset);
        DomPoint? moved = null;
        if (!extend && anchor != focus && key is "ArrowLeft" or "ArrowRight")
        {
            // A selection collapses to its start (Left) or end (Right).
            var range = selection.Range!;
            moved = key == "ArrowLeft" ? new DomPoint(range.StartContainer, range.StartOffset) : new DomPoint(range.EndContainer, range.EndOffset);
        }
        else if (TextSelection.ToText(focus.Node, focus.Offset, forward: true) is { } position && IsInside(host, position.Node))
        {
            if (key is "ArrowLeft" or "ArrowRight")
            {
                var caret = new CaretMap(fragments);
                if (!caret.IsEmpty)
                {
                    var forward = (key == "ArrowRight") != caret.IsRtl(caret.IndexOf(position));
                    if (caret.Move(position, forward, word) is { } next && IsInside(host, next.Node))
                    {
                        moved = new DomPoint(next.Node, next.Offset);
                    }
                }
            }
            else if (CaretRect(fragments, position) is { } rect)
            {
                moved = key switch
                {
                    "Home" or "End" => LineEnd(fragments, host, rect, key == "End"),
                    _ => context.Pipeline.HitTestText(fragments,
                            new Primitives.Point(rect.X, key == "ArrowUp" ? rect.Y - rect.Height / 2 : rect.Y + rect.Height * 1.5f)) is { } hit
                        && IsInside(host, hit.Node) && !Document.IsInert(hit.Node)
                            ? new DomPoint(hit.Node, hit.Offset)
                            : null,
                };
            }
        }

        if (moved is not { } target)
        {
            CaretMoved();
            return;
        }

        if (extend)
        {
            selection.SetBaseAndExtent(anchor.Node, anchor.Offset, target.Node, target.Offset);
        }
        else
        {
            selection.Collapse(target.Node, target.Offset);
        }

        SelectIn(context);
        _needsFrame = true;
        CaretMoved();
    }

    // The caret's rectangle at a text position, document coordinates of its context.
    private static Primitives.Rect? CaretRect(FragmentTree fragments, TextPosition position)
    {
        foreach (var (text, origin) in TextsOf(fragments.Root, 0, 0))
        {
            if (text.Node != position.Node || text.SourceOffsets.Count != text.Text.Length + 1)
            {
                continue;
            }

            var first = Math.Clamp(text.Glyphs.TextStart, 0, text.Text.Length);
            var last = Math.Clamp(text.Glyphs.TextStart + text.Glyphs.TextLength, first, text.Text.Length);
            if (position.Offset < text.SourceOffsets[first] || position.Offset > text.SourceOffsets[last])
            {
                continue;
            }

            var index = first;
            while (index < last && text.SourceOffsets[index] < position.Offset)
            {
                index++;
            }

            var pen = 0f;
            var run = text.Glyphs;
            for (var g = 0; g < run.GlyphIds.Length && run.Clusters[g] < index; g++)
            {
                pen += run.Advances[g];
            }

            return new Primitives.Rect(origin.X + pen, origin.Y, 1, text.Size.Height);
        }

        return null;
    }

    // The start (Home) or end (End) of the rendered line the caret is on, among the host's text.
    private static DomPoint? LineEnd(FragmentTree fragments, Element host, Primitives.Rect caret, bool end)
    {
        DomPoint? best = null;
        var bestX = end ? float.MinValue : float.MaxValue;
        foreach (var (text, origin) in TextsOf(fragments.Root, 0, 0))
        {
            if (text.Node is not { } node || !IsInside(host, node) || text.SourceOffsets.Count != text.Text.Length + 1
                || origin.Y + text.Size.Height <= caret.Y || origin.Y >= caret.Y + caret.Height)
            {
                continue;
            }

            var first = Math.Clamp(text.Glyphs.TextStart, 0, text.Text.Length);
            var last = Math.Clamp(text.Glyphs.TextStart + text.Glyphs.TextLength, first, text.Text.Length);
            var x = end ? origin.X + text.Size.Width : origin.X;
            if (end ? x > bestX : x < bestX)
            {
                bestX = x;
                // The end of a wrapped line stops before the space it wrapped at.
                var offset = end ? text.SourceOffsets[last] : text.SourceOffsets[first];
                if (end && last > first && text.Text[last - 1] == ' ')
                {
                    offset = text.SourceOffsets[last - 1];
                }

                best = new DomPoint(node, offset);
            }
        }

        return best;
    }

    /// <summary>
    /// Keeps <see cref="Document.Editing"/> of the focused editing host up to date: the caret at a collapsed selection inside
    /// it (shown at once after a move, then blinking), the composition's underline; nothing without a focused host.
    /// </summary>
    private void RefreshEditing(bool restartBlink)
    {
        var host = FocusedEditingHost;
        var document = host?.OwnerDocument;
        if (_editingDocument is { } previous && previous != document)
        {
            previous.Editing = null;
            _editingBlink?.Cancel();
            _editingBlink = null;
        }

        _editingDocument = document;
        var focusedNow = host != _editingHost;
        _editingHost = host;
        if (host is null || document is null)
        {
            return;
        }

        // A host that just got the focus (Tab, script) without the selection in it, or one without any selection, gets the
        // caret at its start; a selection the mouse drags out of the host stays as it is.
        if (focusedNow || document.SelectionIfCreated?.Range is null)
        {
            EnsureCaret(host);
        }

        var caret = HostSelection(host) is var (start, end) && start == end ? CaretPoint(start) : (DomPoint?)null;
        var composition = _editingComposition is { Node: { } node } c && c.Host == host && node.IsConnected ? c : null;
        var restart = restartBlink || document.Editing is null || document.Editing.CaretNode != caret?.Node
            || document.Editing.CaretOffset != (caret?.Offset ?? 0);
        document.Editing = new EditingMarks(caret?.Node, caret?.Offset ?? 0, caret is not null && (restart || document.Editing!.CaretVisible),
            composition?.Node, composition?.Start ?? 0, (composition?.Start ?? 0) + (composition?.Data.Length ?? 0));
        if (!restart && _editingBlink is not null)
        {
            return;
        }

        _editingBlink?.Cancel();
        _editingBlink = null;
        if (caret is not null && Services.CaretBlinkInterval is { } interval && interval > TimeSpan.Zero)
        {
            _editingBlink = new CancellationTokenSource();
            _ = BlinkEditingAsync(document, interval, _editingBlink.Token);
        }
    }

    // The caret at a text position where there is one next to the point; at the element otherwise (an empty block).
    private static DomPoint CaretPoint(DomPoint point)
    {
        if (point.Node is Dom.Text)
        {
            return point;
        }

        var after = RichTextEditing.ChildAt(point.Node, point.Offset);
        if (after is Dom.Text)
        {
            return new DomPoint(after, 0);
        }

        if (point.Offset > 0 && RichTextEditing.ChildAt(point.Node, point.Offset - 1) is Dom.Text before)
        {
            return new DomPoint(before, before.Length);
        }

        return point;
    }

    private static async Task BlinkEditingAsync(Document document, TimeSpan interval, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(interval, cancellationToken);
                if (document.Editing is { } marks)
                {
                    document.Editing = marks with { CaretVisible = !marks.CaretVisible };
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>The IME shows <paramref name="update"/>'s text in the focused editing host.</summary>
    private bool EditingCompositionUpdate(Host.CompositionUpdate update)
    {
        if (FocusedEditingHost is not { } host)
        {
            return false;
        }

        if (_editingComposition is null)
        {
            UpdateLayoutNow();
            var (start, end) = EnsureCaret(host);
            var replaced = start == end || (_focusedContext ?? _top) is not { Fragments: { } fragments } context
                || context.Selection.Range is not { } range ? string.Empty : TextSelection.TextOf(fragments, range);
            _editingComposition = new EditingComposition(host);
            FireComposition(host, "compositionstart", replaced);
            if (_editingComposition is null || FocusedEditingHost != host)
            {
                return true;
            }

            if (start != end)
            {
                // The replaced selection belongs to the composition's undo step.
                var step = new DomUndoStep(host, "insertCompositionText", null);
                CollapseIn(host, step.Record(() => DeleteSelection(host)));
                step.Commit();
            }
        }

        ReplaceEditingComposition(host, update.Text, Math.Clamp(update.SelectionEnd, 0, update.Text.Length));
        return true;
    }

    /// <summary>The IME committed <paramref name="text"/> in the editing host: it replaces the composition, which ends.</summary>
    private bool EditingCompositionCommit(string text)
    {
        if (_editingComposition is not { } composition || FocusedEditingHost != composition.Host)
        {
            return false;
        }

        ReplaceEditingComposition(composition.Host, text, text.Length);
        EndEditingComposition(text);
        return true;
    }

    /// <summary>The IME canceled the composition in the editing host: its text goes.</summary>
    private bool EditingCompositionCancel()
    {
        if (_editingComposition is not { } composition || FocusedEditingHost != composition.Host)
        {
            return false;
        }

        ReplaceEditingComposition(composition.Host, string.Empty, 0);
        EndEditingComposition(string.Empty);
        return true;
    }

    // One composition step in the host: beforeinput and compositionupdate, the text in place of the composition, then input.
    private void ReplaceEditingComposition(Element host, string text, int caretInText)
    {
        var composition = _editingComposition!;
        var target = composition.Node is { IsConnected: true } current
            ? (new DomPoint(current, composition.Start), new DomPoint(current, composition.Start + composition.Data.Length))
            : EnsureCaret(host);
        var changed = text != composition.Data;
        RunEditing(host, "insertCompositionText", text, target, () =>
        {
            if (changed)
            {
                FireComposition(host, "compositionupdate", text);
            }

            if (_editingComposition != composition)
            {
                return null;
            }

            if (composition.Node is { IsConnected: true } node)
            {
                var start = Math.Min(composition.Start, node.Length);
                node.ReplaceData(start, Math.Min(composition.Data.Length, node.Length - start), text);
                composition.Data = text;
                return new DomPoint(node, start + caretInText);
            }

            var (caret, _) = EnsureCaret(host);
            var after = RichTextEditing.InsertText(caret.Node, caret.Offset, text);
            if (after.Node is Dom.Text inserted)
            {
                composition.Node = inserted;
                composition.Start = after.Offset - text.Length;
            }

            composition.Data = text;
            return new DomPoint(after.Node, after.Offset - text.Length + caretInText);
        }, composing: true);
    }

    private void EndEditingComposition(string data)
    {
        if (_editingComposition is not { } composition)
        {
            return;
        }

        _editingComposition = null;
        // The composition is one undo step; what is typed next starts a new one.
        if (composition.Host.OwnerDocument is { } document)
        {
            UndoStack.IfCreated(document)?.Close();
        }

        FireComposition(composition.Host, "compositionend", data);
        RefreshEditing(restartBlink: true);
    }
}
