using System.Text.Json;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The bundled TinyMCE 6.8.5 page (tests/data/tinymce/editor.html, an inline editor on a contenteditable div; #1432) through
/// the whole headless engine: the editor initialises (its theme, model, icons and plugins are script-inserted scripts, its
/// skin a script-inserted style sheet), its Bold, InsertUnorderedList and mceInsertLink commands, text the host types and
/// Ctrl+B change the content as in Chrome. The edited page is the screenshot editing/tinymce.png.
/// </summary>
public sealed class TinyMceEditorTests
{
    private const int Width = 800;
    private const int Height = 400;
    private static readonly PageId Page = new(1);

    [Fact]
    public async Task The_editor_starts_and_edits()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "data", "tinymce", "editor.html")).AbsoluteUri;
        await using var connection = HeadlessEngine.Start();
        await connection.SendAsync(new CreatePage(Page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(Page, new NavigationId(1), url), cancellation);
        await using var messages = connection.ReadMessagesAsync(cancellation).GetAsyncEnumerator(cancellation);
        var errors = new List<string>();
        var requests = 0L;

        async Task<JsonElement> Next(Func<EngineMessage, bool> wanted)
        {
            while (await messages.MoveNextAsync())
            {
                switch (messages.Current)
                {
                    case EngineFault fault:
                        Assert.Fail(fault.Message);
                        break;
                    case ConsoleMessage { Level: ConsoleLevel.Error } error:
                        errors.Add(error.Text);
                        break;
                }

                // The check may read a frame's pixels: its buffer is acknowledged (and may be reused) only after it.
                var found = wanted(messages.Current);
                if (messages.Current is FrameReady frame)
                {
                    await connection.SendAsync(new FrameAck(Page, frame.FrameId), cancellation);
                }

                if (found)
                {
                    return messages.Current is ScriptEvaluated { Result.Json: { } json } ? JsonDocument.Parse(json).RootElement : default;
                }
            }

            throw new InvalidOperationException("The engine stopped.");
        }

        async Task<JsonElement> Evaluate(string expression)
        {
            var id = ++requests;
            await connection.SendAsync(new EvaluateScript(Page, id, expression, ReturnByValue: true, AwaitPromise: true, null), cancellation);
            var result = await Next(message => message is ScriptEvaluated evaluated && evaluated.RequestId == id);
            var evaluated = (ScriptEvaluated)messages.Current;
            Assert.True(evaluated.Exception is null, evaluated.Exception?.Text);
            return result;
        }

        async Task<string> Content() => (await Evaluate("tinymce.get('editor').getContent()")).GetString()!;

        await Next(message => message is LoadStateChanged { State: LoadState.Complete });
        // The theme, model, icons, plugins and skin load after the page's load; the editor says when it is ready.
        var initialized = await Evaluate("""
            new Promise(resolve => {
              const end = Date.now() + 20000;
              const poll = () => tinymce.get('editor')?.initialized || Date.now() > end
                ? resolve(!!tinymce.get('editor')?.initialized) : setTimeout(poll, 20);
              poll();
            })
            """);
        Assert.True(initialized.GetBoolean(), string.Join("\n", errors));
        Assert.Equal("<p>Hello <strong>TinyMCE</strong>, type here.</p>", await Content());

        // Text the host types goes in at the caret, at the end of the paragraph.
        await Evaluate("""
            (() => {
              const editor = tinymce.get('editor');
              editor.focus();
              const text = editor.getBody().querySelector('p').lastChild;
              editor.selection.setCursorLocation(text, text.data.length);
            })()
            """);
        await connection.SendAsync(new TextInput(Page, " Typed"), cancellation);
        Assert.Equal("<p>Hello <strong>TinyMCE</strong>, type here. Typed</p>", await Content());

        // Ctrl+B makes the selected word bold.
        await Evaluate("""
            (() => {
              const editor = tinymce.get('editor');
              const text = editor.getBody().querySelector('p').lastChild;
              const range = editor.dom.createRng();
              range.setStart(text, text.data.indexOf('Typed'));
              range.setEnd(text, text.data.length);
              editor.selection.setRng(range);
            })()
            """);
        await connection.SendAsync(new KeyInput(Page, KeyAction.Down, "Control", "ControlLeft", Modifiers.Control, false, 1000), cancellation);
        await connection.SendAsync(new KeyInput(Page, KeyAction.Down, "b", "KeyB", Modifiers.Control, false, 1010), cancellation);
        await connection.SendAsync(new KeyInput(Page, KeyAction.Up, "b", "KeyB", Modifiers.Control, false, 1020), cancellation);
        await connection.SendAsync(new KeyInput(Page, KeyAction.Up, "Control", "ControlLeft", Modifiers.None, false, 1030), cancellation);
        Assert.Equal("<p>Hello <strong>TinyMCE</strong>, type here. <strong>Typed</strong></p>", await Content());

        // The editor's commands: Bold on "Hello ", a bulleted list, a link on ", type here. ".
        await Evaluate("""
            (() => {
              const editor = tinymce.get('editor');
              editor.selection.select(editor.getBody().querySelector('p').firstChild);
              editor.execCommand('Bold');
            })()
            """);
        Assert.Equal("<p><strong>Hello TinyMCE</strong>, type here. <strong>Typed</strong></p>", await Content());
        await Evaluate("tinymce.get('editor').execCommand('InsertUnorderedList')");
        Assert.Equal("<ul>\n<li><strong>Hello TinyMCE</strong>, type here. <strong>Typed</strong></li>\n</ul>", await Content());
        await Evaluate("""
            (() => {
              const editor = tinymce.get('editor');
              const text = editor.getBody().querySelector('li').childNodes[1];
              editor.selection.select(text);
              editor.execCommand('mceInsertLink', false, 'https://example.com/');
            })()
            """);
        Assert.Equal("<ul>\n<li><strong>Hello TinyMCE</strong><a href=\"https://example.com/\">, type here. </a><strong>Typed</strong></li>\n</ul>",
            await Content());
        Assert.Empty(errors);

        // The edited page: a resize asks for a new frame.
        await connection.SendAsync(new Resize(Page, Width, Height + 1, 1), cancellation);
        byte[]? png = null;
        await Next(message =>
        {
            if (message is FrameReady { Height: Height + 1 } frame)
            {
                png = PngEncoder.Encode(connection.Frames.GetPixels(frame.Buffer), frame.Width, frame.Height, frame.Buffer.Stride);
                return true;
            }

            return false;
        });
        var folder = Path.Combine(ScreenshotFolder(), "editing");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "tinymce.png"), png!, cancellation);
    }

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "ManagedWebEngine.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found.");
    }

    private static string ScreenshotFolder() =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
}
