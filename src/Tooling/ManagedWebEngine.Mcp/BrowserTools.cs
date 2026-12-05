using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ManagedWebEngine.Mcp;

/// <summary>The MCP tools: each one is a call of the session, whose <c>McpException</c>s become tool errors.</summary>
[McpServerToolType]
internal sealed class BrowserTools(BrowserSession session)
{
    [McpServerTool(Name = "navigate"), Description("Opens a URL (http, https, file, data or about:blank) or the path of a local file, waits until it has loaded and adds it to the history.")]
    public Task<string> Navigate([Description("The URL or file path to open.")] string url, CancellationToken cancellationToken) =>
        session.NavigateAsync(url, cancellationToken);

    [McpServerTool(Name = "screenshot"), Description("A PNG of the viewport (1024x768 CSS px), or of the whole page with full_page.")]
    public async Task<ImageContentBlock> Screenshot(
        // The name follows the tool's documented parameter name.
        [Description("Capture the whole page instead of the viewport (at most 16384 px tall).")] bool full_page = false,
        CancellationToken cancellationToken = default) =>
        ImageContentBlock.FromBytes(await session.ScreenshotAsync(full_page, cancellationToken), "image/png");

    [McpServerTool(Name = "read_page"), Description("The page as text in reading order: title, URL, scroll position, headings marked with #, every link marked [n] before its text, and the list of links with their targets.")]
    public Task<string> ReadPage(CancellationToken cancellationToken) => session.ReadPageAsync(cancellationToken);

    [McpServerTool(Name = "read_tree"), Description("The page's accessibility tree as text, one node per line, indented by depth: [ref] role \"name\", then level, value, description and states (focusable, focused, checked, selected, expanded, collapsed, disabled, required, invalid). The refs work with click, focus, type and select_option until the next navigation.")]
    public Task<string> ReadTree(
        // The name follows the tool's documented parameter name.
        [Description("Leave out nodes deeper than this; the document is depth 0. Without it the whole tree.")] int? max_depth = null,
        CancellationToken cancellationToken = default) =>
        session.ReadTreeAsync(max_depth, cancellationToken);

    [McpServerTool(Name = "click"), Description("Clicks link n from read_page (scrolled into view first), the node ref from read_tree (its default action: a link opens, a control takes the focus), or the point x, y of the viewport in CSS px. A click on a link opens it; a click that submits a form loads its result.")]
    public Task<string> Click(
        [Description("The number n of a link marked [n] by read_page.")] int? link = null,
        [Description("The ref of a node from read_tree.")] int? @ref = null,
        [Description("The x coordinate in the viewport, in CSS px.")] float? x = null,
        [Description("The y coordinate in the viewport, in CSS px.")] float? y = null,
        CancellationToken cancellationToken = default) =>
        session.ClickAsync(link, @ref, x, y, cancellationToken);

    [McpServerTool(Name = "focus"), Description("Moves the focus to the node ref from read_tree, as the keyboard would.")]
    public Task<string> Focus([Description("The ref of a focusable node from read_tree.")] int @ref, CancellationToken cancellationToken) =>
        session.FocusAsync(@ref, cancellationToken);

    [McpServerTool(Name = "type"), Description("Types text into the text field ref from read_tree (focused first), or into the focused text field without ref. The text replaces the field's selection; the answer shows the field's new value.")]
    public Task<string> Type(
        [Description("The text to type.")] string text,
        [Description("The ref of a text field from read_tree; without it the focused field.")] int? @ref = null,
        CancellationToken cancellationToken = default) =>
        session.TypeAsync(@ref, text, cancellationToken);

    [McpServerTool(Name = "select_option"), Description("Chooses options in the select ref from read_tree, as a user would: each of values is an option's value or, if no option has that value, its label. A single select takes exactly one value, a multiple select exactly the options given (none clears it). The page's input and change handlers run; the answer shows the options with their new selection. A disabled select or option, an unknown value or a ref that is no select is an error.")]
    public Task<string> SelectOption(
        [Description("The ref of a select (combobox or listbox) from read_tree.")] int @ref,
        [Description("The values or labels of the options to choose.")] string[] values,
        CancellationToken cancellationToken) =>
        session.SelectOptionAsync(@ref, values, cancellationToken);

    [McpServerTool(Name = "upload"), Description("Chooses files for the file input ref from read_tree, as a user would in the file dialog: paths are local files (absolute, or relative to the server's working folder); the page's input and change handlers run. An empty list cancels the choice. A ref that is no file input, a disabled one or a missing file is an error.")]
    public Task<string> Upload(
        [Description("The ref of a file input from read_tree.")] int @ref,
        [Description("The local paths of the files to choose.")] string[] paths,
        CancellationToken cancellationToken) =>
        session.UploadAsync(@ref, paths, cancellationToken);

    [McpServerTool(Name = "scroll"), Description("Scrolls the page vertically by dy CSS px (positive scrolls down), kept inside the document.")]
    public Task<string> Scroll([Description("The distance in CSS px; positive scrolls down.")] float dy, CancellationToken cancellationToken) =>
        session.ScrollAsync(dy, cancellationToken);

    [McpServerTool(Name = "back"), Description("Goes back to the previous page in the history.")]
    public Task<string> Back(CancellationToken cancellationToken) => session.BackAsync(cancellationToken);

    [McpServerTool(Name = "forward"), Description("Goes forward to the next page in the history.")]
    public Task<string> Forward(CancellationToken cancellationToken) => session.ForwardAsync(cancellationToken);

    [McpServerTool(Name = "handle_dialog"), Description("Answers the dialog the page opened (alert, confirm, prompt, or the question whether to leave a page with unsaved changes). The page waits until then, and every other tool returns an error naming the dialog. accept true is OK (or Leave), false Cancel (or Stay); text is what an accepted prompt returns.")]
    public Task<string> HandleDialog(
        [Description("True for OK or Leave, false for Cancel or Stay.")] bool accept,
        [Description("The text a prompt returns when accepted; without it the prompt's default text.")] string? text = null,
        CancellationToken cancellationToken = default) =>
        session.HandleDialogAsync(accept, text, cancellationToken);

    [McpServerTool(Name = "reload"), Description("Loads the current page again.")]
    public Task<string> Reload(CancellationToken cancellationToken) => session.ReloadAsync(cancellationToken);
}
