using ManagedWebEngine.Host;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Undo and redo (#1422) through the engine's messages, with the real parser, style engine, layout and Jint: Ctrl+Z undoes
/// typing word by word, Ctrl+Y and Ctrl+Shift+Z redo, undo after bold, paste and Enter brings back the DOM and the selection
/// exactly, a canceled historyUndo beforeinput changes nothing, a text field gets back its value and caret, and
/// execCommand('undo'/'redo') works on the same history.
/// </summary>
public sealed class UndoRedoTests
{
    private static readonly PageId Id = TextSelectionTests.Page;

    private const string Style = "<style>body{margin:0;font:20px monospace;background:#fff}#e{width:400px;outline:none}p{margin:0}</style>";

    // input as "inputType|innerHTML|selection", beforeinput of the history as "before|inputType" (a page flag cancels it);
    // snap() logs "snap|innerHTML|selection".
    private const string Logger = "<script>const e=document.getElementById('e');"
        + "function d(n){return n.nodeType==3?'\"'+n.data+'\"':n.nodeName;}"
        + "function s(){const g=getSelection();return g.anchorNode?d(g.anchorNode)+':'+g.anchorOffset+'-'+d(g.focusNode)+':'+g.focusOffset:'';}"
        + "function snap(){console.log(['snap',e.innerHTML,s()].join('|'));}"
        + "e.addEventListener('beforeinput',v=>{if(v.inputType.startsWith('history')){console.log('before|'+v.inputType);if(window.cancel)v.preventDefault();}});"
        + "e.addEventListener('input',v=>console.log([v.inputType,e.innerHTML,s()].join('|')));"
        + "</script>";

    [Fact]
    public async Task Ctrl_z_undoes_typing_word_by_word_and_ctrl_y_and_ctrl_shift_z_redo_it()
    {
        await using var session = await Session.OpenAsync(Style + "<div id=e contenteditable></div>" + Logger, scripts: true);

        await session.SendAsync(new EvaluateScript(Id, 1, "e.focus()", true, false, null));
        foreach (var c in "Hi you all")
        {
            await session.SendAsync(new TextInput(Id, c.ToString()));
        }

        await session.SyncAsync();
        await session.KeyAsync("z", Modifiers.Control);
        await session.KeyAsync("z", Modifiers.Control);
        await session.KeyAsync("y", Modifiers.Control);
        await session.KeyAsync("z", Modifiers.Control | Modifiers.Shift);
        await session.KeyAsync("z", Modifiers.Control);
        await session.KeyAsync("z", Modifiers.Control);
        await session.KeyAsync("z", Modifiers.Control);
        // Nothing left to undo: no events.
        await session.KeyAsync("z", Modifiers.Control);
        var log = History(await session.SyncAsync());

        Assert.Equal(
        [
            "before|historyUndo", "historyUndo|Hi you |\"Hi you \":7-\"Hi you \":7",
            "before|historyUndo", "historyUndo|Hi |\"Hi \":3-\"Hi \":3",
            "before|historyRedo", "historyRedo|Hi you |\"Hi you \":7-\"Hi you \":7",
            "before|historyRedo", "historyRedo|Hi you all|\"Hi you all\":10-\"Hi you all\":10",
            "before|historyUndo", "historyUndo|Hi you |\"Hi you \":7-\"Hi you \":7",
            "before|historyUndo", "historyUndo|Hi |\"Hi \":3-\"Hi \":3",
            "before|historyUndo", "historyUndo||DIV:0-DIV:0",
        ], log);
    }

    [Fact]
    public async Task Undo_after_bold_paste_and_enter_restores_the_dom_and_the_selection_exactly()
    {
        await using var session = await Session.OpenAsync(Style + "<div id=e contenteditable><p>Hello world</p></div>" + Logger, scripts: true);

        await session.ClickAsync(11 * 12 + 2, 12, 0);
        for (var i = 0; i < 5; i++)
        {
            await session.KeyAsync("ArrowLeft", Modifiers.Shift);
        }

        // Bold on "world", undone and redone.
        await SnapAsync(session);
        await session.KeyAsync("b", Modifiers.Control);
        await session.KeyAsync("z", Modifiers.Control);
        await SnapAsync(session);
        await session.KeyAsync("y", Modifiers.Control);

        // Paste of two lines over the selection, undone.
        await SnapAsync(session);
        await session.SendAsync(new PasteText(Id, "one\ntwo"));
        await session.KeyAsync("z", Modifiers.Control);
        await SnapAsync(session);

        // Enter at the caret, undone.
        await session.KeyAsync("Home", Modifiers.None);
        await SnapAsync(session);
        await session.KeyAsync("Enter", Modifiers.None);
        await session.KeyAsync("z", Modifiers.Control);
        await SnapAsync(session);
        var lines = Lines(await session.SyncAsync());
        var snaps = lines.Where(line => line.StartsWith("snap|", StringComparison.Ordinal)).ToArray();

        Assert.Equal(6, snaps.Length);
        Assert.Equal("snap|<p>Hello world</p>|\"Hello world\":11-\"Hello world\":6", snaps[0]);
        Assert.Equal(snaps[0], snaps[1]);
        Assert.Equal(snaps[2], snaps[3]);
        Assert.Equal(snaps[4], snaps[5]);
        Assert.Contains("formatBold|<p>Hello <b>world</b></p>|", lines.First(line => line.StartsWith("formatBold|", StringComparison.Ordinal)));
        Assert.StartsWith("historyRedo|<p>Hello <b>world</b></p>|", lines.First(line => line.StartsWith("historyRedo|", StringComparison.Ordinal)));
        Assert.StartsWith("snap|<p>Hello <b>world</b></p>|", snaps[2]);
        Assert.Contains(lines, line => line.StartsWith("insertFromPaste|", StringComparison.Ordinal) && line.Contains("two", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("insertParagraph|", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_canceled_history_undo_changes_nothing_and_exec_command_undo_and_redo_work_on_the_same_history()
    {
        await using var session = await Session.OpenAsync(Style + "<div id=e contenteditable>ab</div>" + Logger, scripts: true);

        await session.ClickAsync(2 * 12 + 2, 12, 0);
        await session.SendAsync(new TextInput(Id, "c"));
        await session.SendAsync(new EvaluateScript(Id, 1, "window.cancel=true", true, false, null));
        await session.KeyAsync("z", Modifiers.Control);
        await SnapAsync(session);
        await session.SendAsync(new EvaluateScript(Id, 2, "window.cancel=false;"
            + "console.log('enabled|'+document.queryCommandEnabled('undo')+'|'+document.queryCommandEnabled('redo'));"
            + "console.log('undo|'+document.execCommand('undo')+'|'+e.innerHTML);"
            + "console.log('undo|'+document.execCommand('undo')+'|'+e.innerHTML);"
            + "console.log('redo|'+document.execCommand('redo')+'|'+e.innerHTML);", true, false, null));
        var lines = Lines(await session.SyncAsync());

        Assert.Equal(
        [
            "insertText|abc|\"abc\":3-\"abc\":3",
            "before|historyUndo",
            "snap|abc|\"abc\":3-\"abc\":3",
            "enabled|true|false",
            "before|historyUndo", "historyUndo|ab|\"ab\":2-\"ab\":2",
            "undo|true|ab",
            "undo|false|ab",
            "before|historyRedo", "historyRedo|abc|\"abc\":3-\"abc\":3",
            "redo|true|abc",
        ], lines);
    }

    [Fact]
    public async Task Undo_in_an_input_field_restores_its_value_and_caret()
    {
        await using var session = await Session.OpenAsync(
            "<style>body{margin:0;font:16px monospace}input{display:block;width:300px}</style><input id=f value=start>"
            + "<script>const f=document.getElementById('f');"
            + "f.addEventListener('beforeinput',v=>{if(v.inputType.startsWith('history'))console.log('before|'+v.inputType);});"
            + "f.addEventListener('input',v=>console.log([v.inputType,f.value,f.selectionStart,f.selectionEnd].join('|')));</script>",
            scripts: true);

        await session.ClickAsync(200, 8, 0);
        await session.KeyAsync("End", Modifiers.None);
        // As the test browser's client sends typing: the key's keydown, then its text.
        foreach (var c in " ab cd")
        {
            await session.KeyAsync(c.ToString(), Modifiers.None);
            await session.SendAsync(new TextInput(Id, c.ToString()));
        }

        await session.KeyAsync("Home", Modifiers.None);
        await session.KeyAsync("Delete", Modifiers.None);
        await session.SyncAsync();
        await session.KeyAsync("z", Modifiers.Control);
        await session.KeyAsync("z", Modifiers.Control);
        await session.KeyAsync("z", Modifiers.Control);
        await session.KeyAsync("y", Modifiers.Control);
        await session.KeyAsync("y", Modifiers.Control);
        await session.KeyAsync("y", Modifiers.Control);
        // Nothing left to redo: no events, the value stays.
        await session.KeyAsync("y", Modifiers.Control);
        var lines = Lines(await session.SyncAsync()).Where(line => line.StartsWith("history", StringComparison.Ordinal)
            || line.StartsWith("before|", StringComparison.Ordinal)).ToArray();

        Assert.Equal(
        [
            "before|historyUndo", "historyUndo|start ab cd|0|0",
            "before|historyUndo", "historyUndo|start ab |9|9",
            // The space typed first is a word of its own.
            "before|historyUndo", "historyUndo|start |6|6",
            "before|historyRedo", "historyRedo|start ab |9|9",
            "before|historyRedo", "historyRedo|start ab cd|11|11",
            "before|historyRedo", "historyRedo|tart ab cd|0|0",
        ], lines);
    }

    private static ValueTask SnapAsync(Session session) => session.SendAsync(new EvaluateScript(Id, 9, "snap()", true, false, null));

    private static string[] Lines(List<EngineMessage> messages) => [.. messages.OfType<ConsoleMessage>().Select(m => m.Text)];

    private static string[] History(List<EngineMessage> messages) =>
        [.. Lines(messages).Where(line => line.StartsWith("history", StringComparison.Ordinal) || line.StartsWith("before|", StringComparison.Ordinal))];
}
