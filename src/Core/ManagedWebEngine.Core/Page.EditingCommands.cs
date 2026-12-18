using ManagedWebEngine.Core.Editing;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// document.execCommand and the queryCommand* methods (#1421) on a document's selection: the command runs in the editing host
/// the selection starts in (false outside one), after a cancelable beforeinput with its inputType at the host, and input
/// follows; <see cref="EditingCommands"/> changes the DOM. Ctrl+B, Ctrl+I and Ctrl+U in a focused editing host run bold,
/// italic and underline.
/// </summary>
internal sealed partial class Page
{
    /// <summary>Runs an execCommand command on <paramref name="document"/>'s selection; true if it ran.</summary>
    internal bool ExecCommand(Document document, string command, string value, Func<string, Element, DocumentFragment>? parseFragment)
    {
        if (EditingCommands.Canonical(command) is not { } name)
        {
            return false;
        }

        var settings = EditingCommands.SettingsOf(document);
        switch (name)
        {
            case "styleWithCSS":
                settings.StyleWithCss = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
                return true;
            case "defaultParagraphSeparator":
                var separator = value.ToLowerInvariant();
                if (separator is not ("div" or "p"))
                {
                    return false;
                }

                settings.ParagraphSeparator = separator;
                return true;
        }

        if (name is "undo" or "redo")
        {
            return History(document, redo: name == "redo");
        }

        var range = document.SelectionIfCreated?.Range;
        var host = SelectionHost(range, name);
        if (name == "selectAll")
        {
            // The host's content, or the whole document outside one.
            if (host is not null)
            {
                var (first, last) = RichTextEditing.Contents(host);
                document.Selection.SetBaseAndExtent(first.Node, first.Offset, last.Node, last.Offset);
            }
            else if ((document.Body ?? document.DocumentElement) is { } root)
            {
                document.Selection.SelectAllChildren(root);
            }

            _needsFrame = true;
            CaretMoved();
            return true;
        }

        if (host is null || range is null)
        {
            return false;
        }

        var start = new DomPoint(range.StartContainer, range.StartOffset);
        var end = new DomPoint(range.EndContainer, range.EndOffset);
        var inputType = EditingCommands.InputTypeOf(name);
        string? data = name switch
        {
            "insertText" or "foreColor" or "backColor" or "hiliteColor" or "fontName" or "createLink" => value,
            _ => null,
        };
        var view = host.NodeDocument.DefaultView;
        var before = new InputEvent("beforeinput")
        {
            Bubbles = true, Cancelable = true, Composed = true, IsTrusted = true, View = view, Data = data, InputType = inputType,
            TargetRanges = [new StaticRange(start.Node, start.Offset, end.Node, end.Offset)],
        };
        if (!host.DispatchEvent(before) || !host.IsConnected)
        {
            return false;
        }

        var lineFeed = ContentEditable.IsPlaintextOnly(host) || PreservesLineFeeds(RichTextEditing.BlockOf(start.Node, host));
        var step = new DomUndoStep(host, inputType, data);
        if (step.Record(() => EditingCommands.Apply(host, name, value, start, end, lineFeed, parseFragment)) is not var (newStart, newEnd))
        {
            return false;
        }

        if (newStart == newEnd)
        {
            document.Selection.Collapse(newStart.Node, newStart.Offset);
        }
        else
        {
            document.Selection.SetBaseAndExtent(newStart.Node, newStart.Offset, newEnd.Node, newEnd.Offset);
        }

        step.Commit();
        host.DispatchEvent(new InputEvent("input")
        {
            Bubbles = true, Composed = true, IsTrusted = true, View = view, Data = data, InputType = inputType,
        });
        _needsFrame = true;
        CaretMoved();
        return true;
    }

    /// <summary>A queryCommand* answer for <paramref name="document"/>'s selection ("true"/"false", or the value).</summary>
    internal string QueryCommand(Document document, EditingQuery query, string command)
    {
        var name = EditingCommands.Canonical(command);
        if (query == EditingQuery.Supported || name is null)
        {
            return query == EditingQuery.Value ? string.Empty : name is null ? "false" : "true";
        }

        var settings = EditingCommands.SettingsOf(document);
        switch (name)
        {
            case "styleWithCSS":
                return query == EditingQuery.Enabled || settings.StyleWithCss ? "true" : "false";
            case "defaultParagraphSeparator":
                return query == EditingQuery.Value ? settings.ParagraphSeparator : query == EditingQuery.Enabled ? "true" : "false";
        }

        if (name is "undo" or "redo")
        {
            return query == EditingQuery.Enabled && HistoryStack(document) is { } stack
                && (name == "redo" ? stack.NextRedo : stack.NextUndo) is not null ? "true"
                : query == EditingQuery.Value ? string.Empty : "false";
        }

        var range = document.SelectionIfCreated?.Range;
        var host = SelectionHost(range, name);
        if (query == EditingQuery.Enabled)
        {
            return name == "selectAll" || host is not null ? "true" : "false";
        }

        if (host is null || range is null)
        {
            return query == EditingQuery.Value ? string.Empty : "false";
        }

        var start = new DomPoint(range.StartContainer, range.StartOffset);
        var end = new DomPoint(range.EndContainer, range.EndOffset);
        return query == EditingQuery.State
            ? EditingCommands.State(host, name, start, end) ? "true" : "false"
            : EditingCommands.Value(host, name, start, end);
    }

    // The editing host a command runs in: the one both ends of the selection lie in, not inert, and for a plaintext-only host
    // only for its plain text commands; null otherwise (execCommand and queryCommandEnabled use the same check).
    private static Element? SelectionHost(Dom.Range? range, string command)
    {
        if (range is null || ContentEditable.EditingHostOf(range.StartContainer) is not { } host || Document.IsInert(host)
            || ContentEditable.EditingHostOf(range.EndContainer) != host
            || ContentEditable.IsPlaintextOnly(host) && !EditingCommands.IsPlainText(command))
        {
            return null;
        }

        return host;
    }

    // Ctrl+B, Ctrl+I and Ctrl+U in the focused editing host: the formatting commands, with their beforeinput and input.
    private bool EditingShortcut(Element host, string key)
    {
        var command = key.ToLowerInvariant() switch { "b" => "bold", "i" => "italic", "u" => "underline", _ => null };
        if (command is null || ContentEditable.IsPlaintextOnly(host))
        {
            return command is not null;
        }

        UpdateLayoutNow();
        ExecCommand(host.OwnerDocument!, command, string.Empty, null);
        return true;
    }
}
