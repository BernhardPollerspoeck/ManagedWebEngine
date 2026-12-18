using ManagedWebEngine.Host;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Drag and drop (#1424) through the engine's messages, with the real parser, layout and Jint: a press on a draggable element
/// and a move start a drag whose events carry a DataTransfer, a drop needs a canceled dragover, a sortable list reorders, a
/// selected word moves inside an editing host, and files dragged from the operating system arrive as File objects.
/// </summary>
public sealed class DragAndDropTests
{
    private static readonly PageId Id = TextSelectionTests.Page;

    private const string Style = "<style>body{margin:0;font:20px monospace;background:#fff}ul{margin:0;padding:0}"
        + "li{list-style:none;height:30px}div{height:40px}</style>";

    [Fact]
    public async Task A_sortable_list_reorders_by_dragging_and_drop_reads_what_dragstart_set()
    {
        await using var session = await Session.OpenAsync(Style + "<ul id=l><li draggable=true id=a>A</li><li draggable=true id=b>B</li>"
            + "<li draggable=true id=c>C</li></ul><script>let dragged;const l=document.getElementById('l');"
            + "l.addEventListener('dragstart',e=>{dragged=e.target;e.dataTransfer.effectAllowed='move';e.dataTransfer.setData('text/plain',e.target.id);"
            + "console.log(['start',e.constructor.name,e.isTrusted,e.target.id].join('|'));});"
            + "l.addEventListener('dragover',e=>{e.preventDefault();e.dataTransfer.dropEffect='move';});"
            + "l.addEventListener('drop',e=>{e.preventDefault();const t=e.target.closest('li');"
            + "console.log(['drop',e.dataTransfer.getData('text/plain'),e.dataTransfer.types.join(','),e.dataTransfer.dropEffect].join('|'));"
            + "if(t&&t!==dragged)l.insertBefore(dragged,t.nextSibling);});"
            + "l.addEventListener('dragend',e=>console.log(['end',e.dataTransfer.dropEffect,[...l.children].map(x=>x.id).join('')].join('|')));"
            + "l.addEventListener('click',()=>console.log('click'));</script>", scripts: true);

        await DragAsync(session, (10, 15), (10, 75));
        var log = Lines(await session.SyncAsync());
        Assert.Contains("start|DragEvent|true|a", log);
        Assert.Contains("drop|a|text/plain|move", log);
        Assert.Contains("end|move|bca", log);
        Assert.DoesNotContain("click", log);
    }

    [Fact]
    public async Task Only_a_canceled_dragover_accepts_the_drop_and_the_cursor_shows_it()
    {
        await using var session = await Session.OpenAsync(Style + "<div id=s draggable=true>drag</div><div id=yes>yes</div><div id=no>no</div><script>"
            + "for(const t of ['dragenter','dragleave','drop','dragend'])document.addEventListener(t,e=>console.log([t,e.target.id,e.dataTransfer.dropEffect].join('|')));"
            + "document.getElementById('s').addEventListener('dragstart',e=>e.dataTransfer.setData('text','x'));"
            + "document.getElementById('yes').addEventListener('dragover',e=>e.preventDefault());"
            + "document.getElementById('yes').addEventListener('drop',e=>e.preventDefault());</script>", scripts: true);

        // Over "yes" the drop is possible (copy), then over "no" it is not, and the release there drops nothing.
        await session.SendAsync(Pointer(PointerAction.Down, 10, 20, 0, MouseButton.Left, MouseButtons.Left));
        await session.SendAsync(Pointer(PointerAction.Move, 10, 30, 10, MouseButton.None, MouseButtons.Left));
        await session.SendAsync(Pointer(PointerAction.Move, 10, 60, 20, MouseButton.None, MouseButtons.Left));
        var overYes = await session.SyncAsync();
        Assert.Equal(CursorKind.Copy, overYes.OfType<CursorChanged>().Last().Cursor);
        await session.SendAsync(Pointer(PointerAction.Move, 10, 100, 30, MouseButton.None, MouseButtons.Left));
        var overNo = await session.SyncAsync();
        Assert.Equal(CursorKind.NoDrop, overNo.OfType<CursorChanged>().Last().Cursor);
        await session.SendAsync(Pointer(PointerAction.Up, 10, 100, 40, MouseButton.Left, MouseButtons.None));
        var log = Lines([.. overYes, .. overNo, .. await session.SyncAsync()]);
        Assert.Contains("dragenter|yes|copy", log);
        Assert.Contains("dragleave|yes|none", log);
        Assert.Contains("dragenter|no|copy", log);
        Assert.Contains("dragleave|no|none", log);
        Assert.Contains("dragend|s|none", log);
        Assert.DoesNotContain(log, line => line.StartsWith("drop|", StringComparison.Ordinal));

        // The same drag released over "yes" drops there.
        await DragAsync(session, (10, 20), (10, 60), 1000);
        var dropped = Lines(await session.SyncAsync());
        Assert.Contains("drop|yes|copy", dropped);
        Assert.Contains("dragend|s|copy", dropped);
    }

    [Fact]
    public async Task A_selected_word_moves_inside_a_contenteditable()
    {
        await using var session = await Session.OpenAsync(Style + "<div id=e contenteditable style='width:400px'>one two three</div><script>"
            + "const e=document.getElementById('e');e.addEventListener('input',v=>console.log(['input',v.inputType,e.textContent].join('|')));"
            + "e.addEventListener('dragstart',v=>console.log(['start',v.dataTransfer.getData('text/plain'),v.dataTransfer.effectAllowed].join('|')));</script>",
            scripts: true);

        // A double click selects "one" (12 px per character); the press inside it drags it behind "three".
        await session.ClickAsync(18, 10, 0);
        await session.ClickAsync(18, 10, 100);
        await DragAsync(session, (18, 10), (13 * 12 + 4, 10), 2000);
        var log = Lines(await session.SyncAsync());
        Assert.Contains("start|one|uninitialized", log);
        Assert.Contains("input|deleteByDrag| two three", log);
        Assert.Contains("input|insertFromDrop| two threeone", log);
    }

    [Fact]
    public async Task Text_dragged_into_a_text_field_is_inserted_there()
    {
        await using var session = await Session.OpenAsync(Style + "<div><a id=a href='https://example.com/x'>link</a></div><input id=f style='width:300px'><script>"
            + "const f=document.getElementById('f');f.addEventListener('input',v=>console.log(['input',v.inputType,f.value].join('|')));</script>",
            scripts: true);

        await DragAsync(session, (10, 10), (20, 50));
        Assert.Contains("input|insertFromDrop|https://example.com/x", Lines(await session.SyncAsync()));
    }

    [Fact]
    public async Task Files_dragged_from_the_operating_system_arrive_as_File_objects_in_the_drop()
    {
        await using var session = await Session.OpenAsync(Style + "<div id=z>drop here</div><script>const z=document.getElementById('z');"
            + "z.addEventListener('dragover',e=>{e.preventDefault();console.log(['over',e.dataTransfer.types.join(','),e.dataTransfer.files.length].join('|'));});"
            + "z.addEventListener('drop',async e=>{e.preventDefault();console.log('dropped|'+e.dataTransfer.files.length);const f=e.dataTransfer.files[0];"
            + "console.log(['drop',f instanceof File,f.name,f.type,f.size,await f.text()].join('|'));});</script>", scripts: true);

        var file = new ClipboardFile("notes.txt", "text/plain", "hello"u8.ToArray());
        var allowed = DragEffects.Copy | DragEffects.Move | DragEffects.Link;
        await session.SendAsync(new ExternalDrag(Id, ExternalDragAction.Enter, 10, 10, allowed, Files: [file with { Data = [] }]));
        await session.SendAsync(new ExternalDrag(Id, ExternalDragAction.Over, 12, 12, allowed, Files: [file with { Data = [] }]));
        var over = await session.SyncAsync();
        Assert.Contains("over|Files|0", Lines(over));
        Assert.Equal(DragEffects.Copy, over.OfType<DropEffectChanged>().Last().Effect);

        await session.SendAsync(new ExternalDrag(Id, ExternalDragAction.Drop, 12, 12, allowed, Files: [file]));
        var dropped = Lines([.. await session.SyncAsync(), .. await session.SyncAsync()]);
        Assert.Contains("drop|true|notes.txt|text/plain|5|hello", dropped);
    }

    private static async Task DragAsync(Session session, (float X, float Y) from, (float X, float Y) to, long time = 0)
    {
        await session.SendAsync(Pointer(PointerAction.Down, from.X, from.Y, time, MouseButton.Left, MouseButtons.Left));
        await session.SendAsync(Pointer(PointerAction.Move, from.X + 6, from.Y + 6, time + 10, MouseButton.None, MouseButtons.Left));
        await session.SendAsync(Pointer(PointerAction.Move, to.X, to.Y, time + 20, MouseButton.None, MouseButtons.Left));
        await session.SendAsync(Pointer(PointerAction.Up, to.X, to.Y, time + 30, MouseButton.Left, MouseButtons.None));
    }

    private static string[] Lines(List<EngineMessage> messages) => [.. messages.OfType<ConsoleMessage>().Select(m => m.Text)];
}
