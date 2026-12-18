using System.Globalization;
using System.Runtime.CompilerServices;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Core.Editing;

/// <summary>
/// The execCommand commands of an editing host (#1421), after the W3C execCommand draft and Chrome's default output: bold,
/// italic, underline, strikeThrough, subscript and superscript wrap the selected text in <c>b</c>, <c>i</c>, <c>u</c>,
/// <c>strike</c>, <c>sub</c> and <c>sup</c> (spans with a style under styleWithCSS) and split the formatting ancestors to
/// take it off; foreColor, fontName and fontSize use <c>font</c>, backColor a span; the block commands rename, wrap or
/// convert the blocks the selection touches, text directly in the host first going into a <c>div</c> (or <c>p</c>, the
/// defaultParagraphSeparator). The text commands are <see cref="RichTextEditing"/>'s. Every command returns the selection
/// after it, or null when it did nothing.
/// </summary>
internal static class EditingCommands
{
    /// <summary>The document's styleWithCSS and defaultParagraphSeparator.</summary>
    internal sealed class Settings
    {
        public bool StyleWithCss { get; set; }

        public string ParagraphSeparator { get; set; } = "div";
    }

    private static readonly ConditionalWeakTable<Document, Settings> SettingsTable = new();

    private static readonly string[] CommandNames =
    [
        "bold", "italic", "underline", "strikeThrough", "subscript", "superscript", "insertText", "insertHTML", "delete",
        "forwardDelete", "insertParagraph", "insertLineBreak", "createLink", "unlink", "insertOrderedList", "insertUnorderedList",
        "indent", "outdent", "formatBlock", "removeFormat", "selectAll", "justifyLeft", "justifyCenter", "justifyRight",
        "justifyFull", "foreColor", "backColor", "hiliteColor", "fontName", "fontSize", "insertImage", "insertHorizontalRule",
        "styleWithCSS", "defaultParagraphSeparator", "undo", "redo",
    ];

    private static readonly HashSet<string> FormatBlockNames = ["p", "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "pre", "div", "address"];

    // The inline elements removeFormat takes off (the draft's list).
    private static readonly HashSet<string> RemovableInlines =
    [
        "abbr", "acronym", "b", "bdi", "bdo", "big", "blink", "cite", "code", "dfn", "em", "font", "i", "ins", "kbd", "mark", "nobr",
        "q", "s", "samp", "small", "span", "strike", "strong", "sub", "sup", "tt", "u", "var", "del",
    ];

    // The legacy font sizes 1 to 7 (HTML's font size attribute) in px and as CSS keywords.
    private static readonly int[] LegacySizes = [10, 13, 16, 18, 24, 32, 48];
    private static readonly string[] LegacyKeywords = ["x-small", "small", "medium", "large", "x-large", "xx-large", "xxx-large"];

    private const string IndentStyle = "margin: 0 0 0 40px; border: none; padding: 0px;";

    public static Settings SettingsOf(Document document) => SettingsTable.GetValue(document, static _ => new Settings());

    /// <summary>The command's canonical name (command names are ASCII case-insensitive); null for an unsupported one.</summary>
    public static string? Canonical(string command) =>
        CommandNames.FirstOrDefault(name => string.Equals(name, command, StringComparison.OrdinalIgnoreCase));

    /// <summary>The commands a plaintext-only host takes; the others are not enabled there.</summary>
    public static bool IsPlainText(string command) =>
        command is "insertText" or "delete" or "forwardDelete" or "insertLineBreak" or "insertParagraph" or "selectAll";

    /// <summary>The inputType of the command's beforeinput and input (Input Events 2); empty where the spec names none.</summary>
    public static string InputTypeOf(string command) => command switch
    {
        "bold" => "formatBold",
        "undo" => "historyUndo",
        "redo" => "historyRedo",
        "italic" => "formatItalic",
        "underline" => "formatUnderline",
        "strikeThrough" => "formatStrikeThrough",
        "subscript" => "formatSubscript",
        "superscript" => "formatSuperscript",
        "insertText" => "insertText",
        "delete" => "deleteContentBackward",
        "forwardDelete" => "deleteContentForward",
        "insertParagraph" => "insertParagraph",
        "insertLineBreak" => "insertLineBreak",
        "createLink" => "insertLink",
        "insertOrderedList" => "insertOrderedList",
        "insertUnorderedList" => "insertUnorderedList",
        "insertHorizontalRule" => "insertHorizontalRule",
        "indent" => "formatIndent",
        "outdent" => "formatOutdent",
        "removeFormat" => "formatRemove",
        "justifyLeft" => "formatJustifyLeft",
        "justifyCenter" => "formatJustifyCenter",
        "justifyRight" => "formatJustifyRight",
        "justifyFull" => "formatJustifyFull",
        "foreColor" => "formatFontColor",
        "backColor" or "hiliteColor" => "formatBackColor",
        "fontName" => "formatFontName",
        _ => string.Empty,
    };

    /// <summary>
    /// Runs <paramref name="command"/> (canonical) in <paramref name="host"/> on the selection from <paramref name="start"/> to
    /// <paramref name="end"/>; <paramref name="lineFeed"/> says insertLineBreak inserts a line feed (plaintext-only, pre).
    /// </summary>
    public static (DomPoint Start, DomPoint End)? Apply(Element host, string command, string value, DomPoint start, DomPoint end,
        bool lineFeed, Func<string, Element, DocumentFragment>? parseFragment)
    {
        var settings = SettingsOf(host.OwnerDocument!);
        switch (command)
        {
            case "bold" or "italic" or "underline" or "strikeThrough" or "subscript" or "superscript":
                return ToggleInline(host, command, start, end, settings.StyleWithCss);
            case "foreColor" or "backColor" or "hiliteColor" or "fontName" or "fontSize":
                return SetInlineValue(host, command, value.Trim(), start, end, settings.StyleWithCss);
            case "removeFormat":
                return RemoveFormat(host, start, end);
            case "createLink":
                return CreateLink(host, value, start, end);
            case "unlink":
                return Unlink(host, start, end);
            case "insertText":
                var caret = Delete(host, start, end);
                return Collapsed(RichTextEditing.InsertText(caret.Node, caret.Offset, value));
            case "insertHTML":
                return InsertHtml(host, value, start, end, parseFragment);
            case "insertImage":
                return value.Length == 0 ? null : InsertElement(host, start, end, "img", value);
            case "insertHorizontalRule":
                return InsertElement(host, start, end, "hr", null);
            case "delete" or "forwardDelete":
                return DeleteCommand(host, start, end, forward: command == "forwardDelete");
            case "insertParagraph":
                return Collapsed(RichTextEditing.InsertParagraph(host, Delete(host, start, end), settings.ParagraphSeparator));
            case "insertLineBreak":
                return Collapsed(RichTextEditing.InsertLineBreak(host, Delete(host, start, end), lineFeed));
            case "formatBlock":
                return FormatBlock(host, value, start, end, settings.ParagraphSeparator);
            case "justifyLeft" or "justifyCenter" or "justifyRight" or "justifyFull":
                return Justify(host, command, start, end, settings.ParagraphSeparator);
            case "indent":
                return Indent(host, start, end, settings.ParagraphSeparator);
            case "outdent":
                return Outdent(host, start, end, settings.ParagraphSeparator);
            case "insertOrderedList" or "insertUnorderedList":
                return ToggleList(host, command == "insertOrderedList" ? "ol" : "ul", start, end, settings.ParagraphSeparator);
            default:
                return null;
        }
    }

    /// <summary>queryCommandState: whether the selection (all its text) has the command's formatting.</summary>
    public static bool State(Element host, string command, DomPoint start, DomPoint end)
    {
        switch (command)
        {
            case "bold" or "italic" or "underline" or "strikeThrough" or "subscript" or "superscript":
                List<Node> nodes = start == end ? [CaretNode(start)] : [.. TextsIn(host, start, end)];
                return nodes.Count > 0 && nodes.All(node => HasInline(node, host, command));
            case "justifyLeft" or "justifyCenter" or "justifyRight" or "justifyFull":
                return Alignment(RichTextEditing.BlockOf(start.Node, host)) == command["justify".Length..].ToLowerInvariant();
            case "insertOrderedList" or "insertUnorderedList":
                return ListItemOf(start.Node, host)?.ParentElement?.LocalName == (command == "insertOrderedList" ? "ol" : "ul");
            default:
                return false;
        }
    }

    /// <summary>queryCommandValue: the formatting at the selection's start as text.</summary>
    public static string Value(Element host, string command, DomPoint start, DomPoint end)
    {
        var element = CaretNode(start) as Element ?? CaretNode(start).ParentElement ?? host;
        var style = ElementStyle.Of(element)?.Style;
        switch (command)
        {
            case "formatBlock":
                for (var current = element; current is not null && current != host.ParentElement; current = current.ParentElement)
                {
                    if (RichTextEditing.IsBlock(current))
                    {
                        return FormatBlockNames.Contains(current.LocalName) ? current.LocalName : string.Empty;
                    }
                }

                return string.Empty;
            case "fontName":
                return style is null ? string.Empty : string.Join(", ", style.FontFamily);
            case "fontSize":
                return style is null ? string.Empty : LegacySize(style.FontSize).ToString(CultureInfo.InvariantCulture);
            case "foreColor":
                return style is null ? string.Empty : CssColor(style.Color);
            case "backColor" or "hiliteColor":
                for (var current = element; current is not null; current = current.ParentElement)
                {
                    if (ElementStyle.Of(current)?.Style is { } own && own.BackgroundColor.A > 0)
                    {
                        return CssColor(own.BackgroundColor);
                    }
                }

                return "rgba(0, 0, 0, 0)";
            case "justifyLeft" or "justifyCenter" or "justifyRight" or "justifyFull":
                return Alignment(RichTextEditing.BlockOf(start.Node, host));
            default:
                return State(host, command, start, end) ? "true" : "false";
        }
    }

    private static (DomPoint, DomPoint) Collapsed(DomPoint caret) => (caret, caret);

    // The selection deleted (blocks across it joined); the caret where it was otherwise.
    private static DomPoint Delete(Element host, DomPoint start, DomPoint end)
    {
        if (start == end)
        {
            return start;
        }

        var range = new Dom.Range(host.OwnerDocument!);
        range.SetStart(start.Node, start.Offset);
        range.SetEnd(end.Node, end.Offset);
        return RichTextEditing.DeleteRange(host, range);
    }

    private static (DomPoint, DomPoint)? DeleteCommand(Element host, DomPoint start, DomPoint end, bool forward)
    {
        if (start != end)
        {
            return Collapsed(Delete(host, start, end));
        }

        if (RichTextEditing.DeletionRange(host, start, forward, word: false) is { } span)
        {
            return Collapsed(Delete(host, span.Start, span.End));
        }

        return RichTextEditing.JoinBlocks(host, start, forward) is { } caret ? Collapsed(caret) : null;
    }

    // ---- Inline formatting ----

    private static (DomPoint, DomPoint)? ToggleInline(Element host, string command, DomPoint start, DomPoint end, bool css)
    {
        if (start == end)
        {
            return null;
        }

        var texts = SplitTexts(host, start, end);
        if (texts.Count == 0)
        {
            return null;
        }

        var has = texts.Select(text => HasInline(text, host, command)).ToList();
        var on = has.All(value => value);
        foreach (var (text, index) in texts.Select((text, index) => (text, index)))
        {
            if (command is "subscript" or "superscript")
            {
                RemoveInline(text, host, command == "subscript" ? "superscript" : "subscript");
            }

            if (on)
            {
                RemoveInline(text, host, command);
            }
            else if (!has[index] || command is "subscript" or "superscript")
            {
                Wrap(text, InlineElement(host.OwnerDocument!, command, css));
            }
        }

        return Around(texts);
    }

    private static Element InlineElement(Document document, string command, bool css)
    {
        if (css && command is "bold" or "italic" or "underline" or "strikeThrough")
        {
            var span = document.CreateElement("span");
            span.SetAttribute("style", command switch
            {
                "bold" => "font-weight: bold;",
                "italic" => "font-style: italic;",
                "underline" => "text-decoration-line: underline;",
                _ => "text-decoration-line: line-through;",
            });
            return span;
        }

        return document.CreateElement(command switch
        {
            "bold" => "b",
            "italic" => "i",
            "underline" => "u",
            "strikeThrough" => "strike",
            "subscript" => "sub",
            _ => "sup",
        });
    }

    // Whether the node has the command's formatting: from the computed style where there is one, else from the elements and
    // style attributes around it.
    private static bool HasInline(Node node, Element host, string command)
    {
        var parent = node as Element ?? node.ParentElement;
        if (command is "bold" or "italic" && parent is not null && ElementStyle.Of(parent)?.Style is { } style)
        {
            return command == "bold" ? style.FontWeight >= 600 : style.FontStyle != ManagedWebEngine.Css.FontStyle.Normal;
        }

        for (var current = parent; current is not null; current = current.ParentElement)
        {
            if (command is "underline" or "strikeThrough" && ElementStyle.Of(current)?.Style is { } own)
            {
                if (own.TextDecorationLine.HasFlag(command == "underline" ? TextDecorationLine.Underline : TextDecorationLine.LineThrough))
                {
                    return true;
                }
            }
            else if (Matches(current, command))
            {
                return true;
            }

            if (current == host)
            {
                break;
            }
        }

        return false;
    }

    // Whether the element gives the command's formatting by its name or its style attribute.
    private static bool Matches(Element element, string command)
    {
        var css = StyleOf(element);
        return command switch
        {
            "bold" => element.LocalName is "b" or "strong" || css.TryGetValue("font-weight", out var weight) && weight is "bold" or "bolder" or "600" or "700" or "800" or "900",
            "italic" => element.LocalName is "i" or "em" || css.TryGetValue("font-style", out var fontStyle) && fontStyle is "italic" or "oblique",
            "underline" => element.LocalName is "u" || Decoration(css).Contains("underline", StringComparison.Ordinal),
            "strikeThrough" => element.LocalName is "s" or "strike" or "del" || Decoration(css).Contains("line-through", StringComparison.Ordinal),
            "subscript" => element.LocalName == "sub" || css.TryGetValue("vertical-align", out var sub) && sub == "sub",
            "superscript" => element.LocalName == "sup" || css.TryGetValue("vertical-align", out var sup) && sup == "super",
            _ => false,
        };
    }

    private static string Decoration(Dictionary<string, string> css) =>
        (css.GetValueOrDefault("text-decoration") ?? string.Empty) + " " + (css.GetValueOrDefault("text-decoration-line") ?? string.Empty);

    // Takes the command's formatting off the text: every ancestor below the host that gives it is split around the text and
    // unwrapped there (an element of its own), or loses the style property (a styled element).
    private static void RemoveInline(Node text, Element host, string command)
    {
        while (OutermostAncestor(text, host, element => Matches(element, command)) is { } ancestor)
        {
            var isolated = Isolate(ancestor, text);
            var css = StyleOf(isolated);
            var property = command switch
            {
                "bold" => "font-weight",
                "italic" => "font-style",
                "subscript" or "superscript" => "vertical-align",
                _ => css.ContainsKey("text-decoration") ? "text-decoration" : "text-decoration-line",
            };
            if (css.Remove(property))
            {
                SetStyle(isolated, css);
            }

            if (Matches(isolated, command) || isolated.LocalName == "span" && isolated.Attributes.Count == 0)
            {
                Unwrap(isolated);
            }
        }
    }

    private static (DomPoint, DomPoint)? SetInlineValue(Element host, string command, string value, DomPoint start, DomPoint end, bool css)
    {
        string? size = null;
        if (command == "fontSize")
        {
            size = LegacySizeValue(value);
            if (size is null)
            {
                return null;
            }
        }

        if (value.Length == 0 || start == end)
        {
            return null;
        }

        var texts = SplitTexts(host, start, end);
        var document = host.OwnerDocument!;
        foreach (var text in texts)
        {
            var useSpan = css || command is "backColor" or "hiliteColor";
            // A wrapper of this text alone takes the value itself, so applying again does not nest.
            var wrapper = text.ParentElement is { } parent && parent != host && parent.ChildNodes.Count == 1
                && parent.LocalName == (useSpan ? "span" : "font") ? parent : null;
            if (wrapper is null)
            {
                wrapper = document.CreateElement(useSpan ? "span" : "font");
                Wrap(text, wrapper, merge: false);
            }

            if (useSpan)
            {
                var style = StyleOf(wrapper);
                style[command switch
                {
                    "foreColor" => "color",
                    "fontName" => "font-family",
                    "fontSize" => "font-size",
                    _ => "background-color",
                }] = command == "fontSize" ? LegacyKeywords[int.Parse(size!, CultureInfo.InvariantCulture) - 1] : value;
                SetStyle(wrapper, style);
            }
            else
            {
                wrapper.SetAttribute(command switch { "foreColor" => "color", "fontName" => "face", _ => "size" },
                    command == "fontSize" ? size! : value);
            }
        }

        return texts.Count == 0 ? null : Around(texts);
    }

    private static (DomPoint, DomPoint)? RemoveFormat(Element host, DomPoint start, DomPoint end)
    {
        if (start == end)
        {
            return null;
        }

        var texts = SplitTexts(host, start, end);
        foreach (var text in texts)
        {
            while (OutermostAncestor(text, host, element => RemovableInlines.Contains(element.LocalName)) is { } ancestor)
            {
                Unwrap(Isolate(ancestor, text));
            }
        }

        return texts.Count == 0 ? null : Around(texts);
    }

    private static (DomPoint, DomPoint)? CreateLink(Element host, string url, DomPoint start, DomPoint end)
    {
        if (url.Length == 0)
        {
            return null;
        }

        var document = host.OwnerDocument!;
        if (start == end)
        {
            // A collapsed selection: the link goes in with its address as text (Chrome).
            var link = document.CreateElement("a");
            link.SetAttribute("href", url);
            link.AppendChild(document.CreateTextNode(url));
            var after = InsertNode(start, link);
            return Collapsed(after);
        }

        var texts = SplitTexts(host, start, end);
        foreach (var text in texts)
        {
            if (OutermostAncestor(text, host, element => element.LocalName == "a") is { } existing)
            {
                existing.SetAttribute("href", url);
                continue;
            }

            var link = document.CreateElement("a");
            link.SetAttribute("href", url);
            Wrap(text, link);
        }

        return texts.Count == 0 ? null : Around(texts);
    }

    private static (DomPoint, DomPoint)? Unlink(Element host, DomPoint start, DomPoint end)
    {
        if (start == end)
        {
            // The whole link around the caret goes.
            if (OutermostAncestor(CaretNode(start), host, element => element.LocalName == "a") is not { } link)
            {
                return null;
            }

            Unwrap(link);
            return (start, end);
        }

        var texts = SplitTexts(host, start, end);
        foreach (var text in texts)
        {
            while (OutermostAncestor(text, host, element => element.LocalName == "a") is { } link)
            {
                Unwrap(Isolate(link, text));
            }
        }

        return texts.Count == 0 ? null : Around(texts);
    }

    private static (DomPoint, DomPoint)? InsertHtml(Element host, string markup, DomPoint start, DomPoint end,
        Func<string, Element, DocumentFragment>? parseFragment)
    {
        var caret = Delete(host, start, end);
        if (markup.Length == 0 || parseFragment is null)
        {
            return Collapsed(caret);
        }

        var fragment = parseFragment(markup, RichTextEditing.BlockOf(caret.Node, host));
        if (fragment.ChildNodes.Count == 0)
        {
            return Collapsed(caret);
        }

        return Collapsed(InsertNode(caret, fragment));
    }

    private static (DomPoint, DomPoint) InsertElement(Element host, DomPoint start, DomPoint end, string name, string? source)
    {
        var caret = Delete(host, start, end);
        var element = host.OwnerDocument!.CreateElement(name);
        if (source is not null)
        {
            element.SetAttribute("src", source);
        }

        return Collapsed(InsertNode(caret, element));
    }

    // Inserts a node (a fragment's children) at the caret, splitting a text node there; a placeholder br right after it goes.
    // Returns the point after it.
    private static DomPoint InsertNode(DomPoint caret, Node node)
    {
        Node parent;
        Node? reference;
        if (caret.Node is Dom.Text text)
        {
            parent = text.ParentNode!;
            reference = caret.Offset == 0 ? text : caret.Offset >= text.Length ? text.NextSibling : text.SplitText(caret.Offset);
        }
        else
        {
            parent = caret.Node;
            reference = RichTextEditing.ChildAt(parent, caret.Offset);
        }

        var last = node is DocumentFragment fragment ? fragment.LastChild : node;
        if (reference is Element { LocalName: "br" } br && br.NextSibling is null && parent.ChildNodes.Count == 1)
        {
            parent.RemoveChild(br);
            reference = null;
        }

        parent.InsertBefore(node, reference);
        return last is null || last.ParentNode is null ? caret : new DomPoint(last.ParentNode, RichTextEditing.IndexOf(last) + 1);
    }

    // ---- Block formatting ----

    private static (DomPoint, DomPoint)? FormatBlock(Element host, string value, DomPoint start, DomPoint end, string separator)
    {
        var name = value.Trim().TrimStart('<').TrimEnd('>').ToLowerInvariant();
        if (!FormatBlockNames.Contains(name))
        {
            return null;
        }

        var blocks = SelectedBlocks(host, start, end, separator);
        var document = host.OwnerDocument!;
        if (name == "blockquote")
        {
            WrapBlocks(blocks.Select(block => block.LocalName == "li" ? block.ParentElement! : block).Distinct().ToList(),
                () => document.CreateElement("blockquote"));
            return Keep(host, start, end, blocks);
        }

        var renamed = new List<Element>();
        foreach (var block in blocks)
        {
            if (block.LocalName == name)
            {
                renamed.Add(block);
                continue;
            }

            var replacement = document.CreateElement(name);
            if (block.LocalName is "li" or "dd" or "dt" or "td" or "th")
            {
                // A list item keeps itself: the new block goes inside it.
                while (block.FirstChild is { } child)
                {
                    replacement.AppendChild(child);
                }

                block.AppendChild(replacement);
            }
            else
            {
                while (block.FirstChild is { } child)
                {
                    replacement.AppendChild(child);
                }

                block.ParentNode!.ReplaceChild(replacement, block);
            }

            renamed.Add(replacement);
        }

        return Keep(host, start, end, renamed);
    }

    private static (DomPoint, DomPoint)? Justify(Element host, string command, DomPoint start, DomPoint end, string separator)
    {
        var align = command["justify".Length..].ToLowerInvariant() switch { "full" => "justify", var other => other };
        var blocks = SelectedBlocks(host, start, end, separator);
        foreach (var block in blocks)
        {
            var css = StyleOf(block);
            css["text-align"] = align;
            SetStyle(block, css);
        }

        return Keep(host, start, end, blocks);
    }

    private static (DomPoint, DomPoint)? Indent(Element host, DomPoint start, DomPoint end, string separator)
    {
        var blocks = SelectedBlocks(host, start, end, separator);
        var document = host.OwnerDocument!;
        var others = new List<Element>();
        foreach (var block in blocks)
        {
            if (block.LocalName == "li" && block.ParentElement is { LocalName: "ol" or "ul" } list)
            {
                // A list item goes one level down: into a list of its kind right in its list (Chrome), the previous one if any.
                if (block.PreviousElementSibling is { } previous && previous.LocalName == list.LocalName)
                {
                    previous.AppendChild(block);
                }
                else
                {
                    var nested = document.CreateElement(list.LocalName);
                    list.InsertBefore(nested, block);
                    nested.AppendChild(block);
                }
            }
            else
            {
                others.Add(block);
            }
        }

        WrapBlocks(others, () =>
        {
            var quote = document.CreateElement("blockquote");
            quote.SetAttribute("style", IndentStyle);
            return quote;
        });
        return Keep(host, start, end, blocks);
    }

    private static (DomPoint, DomPoint)? Outdent(Element host, DomPoint start, DomPoint end, string separator)
    {
        var blocks = SelectedBlocks(host, start, end, separator);
        var changed = false;
        foreach (var block in blocks)
        {
            if (block.LocalName == "li" && block.ParentElement is { LocalName: "ol" or "ul" } list && list != host)
            {
                var isolated = Isolate(list, block);
                if (isolated.ParentElement is { LocalName: "ol" or "ul" or "li" })
                {
                    Unwrap(isolated);
                }
                else
                {
                    ItemToInline(block);
                    Unwrap(isolated);
                }

                changed = true;
            }
            else if (OutermostAncestor(block, host, element => element.LocalName == "blockquote", innermost: true) is { } quote)
            {
                Unwrap(Isolate(quote, block));
                changed = true;
            }
        }

        return changed ? Keep(host, start, end, blocks) : null;
    }

    private static (DomPoint, DomPoint)? ToggleList(Element host, string name, DomPoint start, DomPoint end, string separator)
    {
        var blocks = SelectedBlocks(host, start, end, separator);
        var document = host.OwnerDocument!;
        if (blocks.Count > 0 && blocks.All(block => block.LocalName == "li" && block.ParentElement?.LocalName == name))
        {
            // Off: the items leave their list as lines of text (Chrome).
            foreach (var item in blocks)
            {
                var isolated = Isolate(item.ParentElement!, item);
                ItemToInline(item);
                Unwrap(isolated);
            }

            return Keep(host, start, end, []);
        }

        var items = new List<Element>();
        foreach (var block in blocks)
        {
            if (block.LocalName == "li" && block.ParentElement is { LocalName: "ol" or "ul" } list)
            {
                if (list.LocalName != name)
                {
                    var renamed = document.CreateElement(name);
                    while (list.FirstChild is { } child)
                    {
                        renamed.AppendChild(child);
                    }

                    list.ParentNode!.ReplaceChild(renamed, list);
                }

                items.Add(block);
                continue;
            }

            var item = document.CreateElement("li");
            while (block.FirstChild is { } child)
            {
                item.AppendChild(child);
            }

            block.ParentNode!.ReplaceChild(item, block);
            var previous = PreviousNonBlank(item);
            if (previous is Element { } previousList && previousList.LocalName == name)
            {
                previousList.AppendChild(item);
            }
            else
            {
                var created = document.CreateElement(name);
                item.ParentNode!.InsertBefore(created, item);
                created.AppendChild(item);
            }

            items.Add(item);
        }

        // A list of the same kind right after the last one joins it.
        if (items.Count > 0 && items[^1].ParentElement is { } last && NextNonBlank(last) is Element { } next && next.LocalName == name
            && next.LocalName == last.LocalName)
        {
            while (next.FirstChild is { } child)
            {
                last.AppendChild(child);
            }

            next.Remove();
        }

        return Keep(host, start, end, items);
    }

    // A list item leaving its list: its content and a br in its place.
    private static void ItemToInline(Element item)
    {
        var parent = item.ParentNode!;
        while (item.FirstChild is { } child)
        {
            parent.InsertBefore(child, item);
        }

        if (item.PreviousSibling is not Element previous || !RichTextEditing.IsBlock(previous) && previous.LocalName != "br")
        {
            parent.InsertBefore(item.OwnerDocument!.CreateElement("br"), item);
        }

        parent.RemoveChild(item);
    }

    // The blocks the selection touches, in tree order; the host's own inline content around a selected node goes into a new
    // separator block first.
    private static List<Element> SelectedBlocks(Element host, DomPoint start, DomPoint end, string separator)
    {
        List<Node> leaves = start == end ? [CaretNode(start)] : LeavesIn(host, start, end);
        if (leaves.Count == 0)
        {
            leaves.Add(CaretNode(start));
        }

        var blocks = new List<Element>();
        foreach (var leaf in leaves)
        {
            var block = RichTextEditing.BlockOf(leaf, host);
            if (block == host)
            {
                block = WrapInlineRun(host, leaf, separator);
            }

            if (!blocks.Contains(block))
            {
                blocks.Add(block);
            }
        }

        return blocks;
    }

    // The run of inline content directly in the host around the node, up to the next blocks, into a new block.
    private static Element WrapInlineRun(Element host, Node node, string separator)
    {
        var document = host.OwnerDocument!;
        var block = document.CreateElement(separator);
        if (node == host)
        {
            block.AppendChild(document.CreateElement("br"));
            host.AppendChild(block);
            return block;
        }

        var top = node;
        while (top.ParentNode != host)
        {
            top = top.ParentNode!;
        }

        var first = top;
        while (first.PreviousSibling is { } previous && !(previous is Element element && RichTextEditing.IsBlock(element)))
        {
            first = previous;
        }

        host.InsertBefore(block, first);
        while (block.NextSibling is { } next && !(next is Element element && RichTextEditing.IsBlock(element)))
        {
            block.AppendChild(next);
            if (next is Element { LocalName: "br" })
            {
                break;
            }
        }

        return block;
    }

    // Wraps runs of sibling blocks in one new container each.
    private static void WrapBlocks(List<Element> blocks, Func<Element> create)
    {
        Element? container = null;
        foreach (var block in blocks)
        {
            if (container is not null && PreviousNonBlank(block) == container)
            {
                container.AppendChild(block);
                continue;
            }

            container = create();
            block.ParentNode!.InsertBefore(container, block);
            container.AppendChild(block);
        }
    }

    // The selection after a block command: its points where they still stand, else the blocks' ends.
    private static (DomPoint, DomPoint) Keep(Element host, DomPoint start, DomPoint end, List<Element> blocks)
    {
        var first = start.Node is Dom.Text { IsConnected: true } && host.Contains(start.Node) ? start
            : blocks.Count > 0 && blocks[0].IsConnected ? RichTextEditing.FirstPosition(blocks[0]) : RichTextEditing.FirstPosition(host);
        var last = end.Node is Dom.Text { IsConnected: true } && host.Contains(end.Node) ? end
            : blocks.Count > 0 && blocks[^1].IsConnected ? RichTextEditing.LastPosition(blocks[^1]) : first;
        if (start == end)
        {
            last = first;
        }

        return (first, last);
    }

    // ---- Tree helpers ----

    // The text nodes the selection covers, split at its ends so they are covered whole.
    private static List<Dom.Text> SplitTexts(Element host, DomPoint start, DomPoint end)
    {
        if (end.Node is Dom.Text endText && end.Offset > 0 && end.Offset < endText.Length)
        {
            endText.SplitText(end.Offset);
        }

        if (start.Node is Dom.Text startText && start.Offset > 0 && start.Offset < startText.Length)
        {
            var rest = startText.SplitText(start.Offset);
            if (end.Node == startText)
            {
                end = new DomPoint(rest, end.Offset - start.Offset);
            }

            start = new DomPoint(rest, 0);
        }

        return TextsIn(host, start, end);
    }

    // The text nodes of the host with a part inside the selection (no whitespace between blocks, no non-editable island).
    private static List<Dom.Text> TextsIn(Element host, DomPoint start, DomPoint end) =>
        LeavesIn(host, start, end).OfType<Dom.Text>().ToList();

    // The leaves (text with a selected part, br, img, hr) of the host the selection touches, in tree order.
    private static List<Node> LeavesIn(Element host, DomPoint start, DomPoint end)
    {
        var leaves = new List<Node>();
        for (var node = RichTextEditing.NextInTree(host, host); node is not null; node = RichTextEditing.NextInTree(node, host))
        {
            if (ContentEditable.EditingHostOf(node) != host)
            {
                continue;
            }

            if (node is Dom.Text text)
            {
                if (text.Length == 0 || IsInterBlockWhitespace(text))
                {
                    continue;
                }

                var selectedStart = Dom.Range.ComparePoints(text, 0, start.Node, start.Offset) < 0 ? start : new DomPoint(text, 0);
                var selectedEnd = Dom.Range.ComparePoints(text, text.Length, end.Node, end.Offset) > 0 ? end : new DomPoint(text, text.Length);
                if (Dom.Range.ComparePoints(selectedStart.Node, selectedStart.Offset, selectedEnd.Node, selectedEnd.Offset) < 0
                    && Dom.Range.ComparePoints(text, text.Length, start.Node, start.Offset) > 0
                    && Dom.Range.ComparePoints(text, 0, end.Node, end.Offset) < 0)
                {
                    leaves.Add(text);
                }
            }
            else if (node is Element { LocalName: "br" or "img" or "hr" } element && element.ParentNode is { } parent)
            {
                var index = RichTextEditing.IndexOf(element);
                if (Dom.Range.ComparePoints(parent, index, end.Node, end.Offset) < 0
                    && Dom.Range.ComparePoints(parent, index + 1, start.Node, start.Offset) > 0)
                {
                    leaves.Add(element);
                }
            }
        }

        return leaves;
    }

    private static bool IsInterBlockWhitespace(Dom.Text text) =>
        string.IsNullOrWhiteSpace(text.Data) && (IsBlockOrNone(text.PreviousSibling) || IsBlockOrNone(text.NextSibling));

    private static bool IsBlockOrNone(Node? node) => node is null || node is Element element && RichTextEditing.IsBlock(element);

    // The node at a caret: the text node, or the child after it (the element itself at its end).
    private static Node CaretNode(DomPoint point) =>
        point.Node is Dom.Text ? point.Node
        : RichTextEditing.ChildAt(point.Node, point.Offset) ?? (point.Offset > 0 ? RichTextEditing.ChildAt(point.Node, point.Offset - 1) : null) ?? point.Node;

    private static Element? ListItemOf(Node node, Element host)
    {
        for (var current = node as Element ?? node.ParentElement; current is not null && current != host; current = current.ParentElement)
        {
            if (current.LocalName == "li")
            {
                return current;
            }
        }

        return null;
    }

    // The outermost (or innermost) ancestor of the node below the host that matches.
    private static Element? OutermostAncestor(Node node, Element host, Func<Element, bool> match, bool innermost = false)
    {
        Element? found = null;
        for (var current = node.ParentElement; current is not null && current != host; current = current.ParentElement)
        {
            if (match(current))
            {
                found = current;
                if (innermost)
                {
                    return found;
                }
            }
        }

        return found;
    }

    // Splits every element from the node's parent up to the ancestor around the node; returns the copy of the ancestor that
    // holds only the node (and the copies of the elements between).
    private static Element Isolate(Element ancestor, Node node)
    {
        var current = node;
        while (true)
        {
            var parent = (Element)current.ParentNode!;
            var middle = SplitAround(parent, current);
            if (parent == ancestor)
            {
                return middle;
            }

            current = middle;
        }
    }

    private static Element SplitAround(Element parent, Node child)
    {
        if (child.NextSibling is not null)
        {
            var after = ShallowCopy(parent);
            while (child.NextSibling is { } next)
            {
                after.AppendChild(next);
            }

            parent.ParentNode!.InsertBefore(after, parent.NextSibling);
        }

        if (child.PreviousSibling is null)
        {
            return parent;
        }

        var middle = ShallowCopy(parent);
        parent.ParentNode!.InsertBefore(middle, parent.NextSibling);
        middle.AppendChild(child);
        return middle;
    }

    private static Element ShallowCopy(Element element)
    {
        var copy = (Element)element.CloneNode(deep: false);
        copy.RemoveAttribute("id");
        return copy;
    }

    private static void Unwrap(Element element)
    {
        var parent = element.ParentNode!;
        while (element.FirstChild is { } child)
        {
            parent.InsertBefore(child, element);
        }

        parent.RemoveChild(element);
    }

    // Wraps the node in the element; next to an equal element (same name and attributes) it joins that one instead.
    private static void Wrap(Node node, Element element, bool merge = true)
    {
        if (merge && node.PreviousSibling is Element previous && SameKind(previous, element))
        {
            previous.AppendChild(node);
            return;
        }

        node.ParentNode!.InsertBefore(element, node);
        element.AppendChild(node);
    }

    private static bool SameKind(Element a, Element b)
    {
        if (a.LocalName != b.LocalName || a.Attributes.Count != b.Attributes.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Attributes.Count; i++)
        {
            if (b.GetAttribute(a.Attributes[i].QualifiedName) != a.Attributes[i].Value)
            {
                return false;
            }
        }

        return true;
    }

    private static (DomPoint, DomPoint) Around(List<Dom.Text> texts) =>
        (new DomPoint(texts[0], 0), new DomPoint(texts[^1], texts[^1].Length));

    private static Node? PreviousNonBlank(Node node)
    {
        var previous = node.PreviousSibling;
        while (previous is Dom.Text text && string.IsNullOrWhiteSpace(text.Data))
        {
            previous = previous.PreviousSibling;
        }

        return previous;
    }

    private static Node? NextNonBlank(Node node)
    {
        var next = node.NextSibling;
        while (next is Dom.Text text && string.IsNullOrWhiteSpace(text.Data))
        {
            next = next.NextSibling;
        }

        return next;
    }

    // The style attribute's declarations in order (property names in lower case).
    private static Dictionary<string, string> StyleOf(Element element)
    {
        var css = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var declaration in (element.GetAttribute("style") ?? string.Empty).Split(';'))
        {
            var colon = declaration.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                css[declaration[..colon].Trim().ToLowerInvariant()] = declaration[(colon + 1)..].Trim();
            }
        }

        return css;
    }

    private static void SetStyle(Element element, Dictionary<string, string> css)
    {
        if (css.Count == 0)
        {
            element.RemoveAttribute("style");
            return;
        }

        element.SetAttribute("style", string.Join(" ", css.Select(pair => pair.Key + ": " + pair.Value + ";")));
    }

    private static string Alignment(Element block)
    {
        if (StyleOf(block).TryGetValue("text-align", out var own))
        {
            return own == "justify" ? "full" : own;
        }

        return ElementStyle.Of(block)?.Style.TextAlign switch
        {
            TextAlign.Center => "center",
            TextAlign.Right or TextAlign.End => "right",
            TextAlign.Justify => "full",
            _ => "left",
        };
    }

    // fontSize's value: 1 to 7, or +n/-n from 3; null if it is no number.
    private static string? LegacySizeValue(string value)
    {
        var text = value.Trim();
        var relative = text.StartsWith('+') || text.StartsWith('-');
        var digits = new string(text.TrimStart('+', '-').TakeWhile(char.IsAsciiDigit).ToArray());
        if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            return null;
        }

        var size = relative ? 3 + (text[0] == '-' ? -number : number) : number;
        return Math.Clamp(size, 1, 7).ToString(CultureInfo.InvariantCulture);
    }

    private static int LegacySize(float px)
    {
        var best = 0;
        for (var i = 1; i < LegacySizes.Length; i++)
        {
            if (Math.Abs(LegacySizes[i] - px) < Math.Abs(LegacySizes[best] - px))
            {
                best = i;
            }
        }

        return best + 1;
    }

    private static string CssColor(Primitives.Color color) => color.A == 255
        ? $"rgb({color.R}, {color.G}, {color.B})"
        : string.Create(CultureInfo.InvariantCulture, $"rgba({color.R}, {color.G}, {color.B}, {Math.Round(color.A / 255.0, 3)})");
}
