using System.Text;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Net.HttpClient;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The file input (#1273) through the engine's messages, with the real pipeline and HTTP transport against a local server:
/// a click asks the host for files (<see cref="FilePickerRequested"/>), the test answers as the host (<see cref="FilesChosen"/>)
/// with files of a temporary folder, and checks the form post, fetch with FormData, FileReader and cancel.
/// </summary>
public sealed class FileInputTests : IDisposable
{
    private static readonly PageId Id = TextSelectionTests.Page;

    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-file-input-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private const string Page = """
        <style>body{margin:0;font:16px sans-serif}.a{position:absolute;left:10px;margin:0}</style>
        <form action="/echo" method="post" enctype="multipart/form-data">
          <input type="file" name="doc" accept=".txt, Image/*" class="a" style="top:0">
          <input name="note" value="hi">
          <button class="a" style="top:60px;width:60px;height:24px">Send</button>
        </form>
        <script>
          const input = document.querySelector('input[type=file]');
          input.addEventListener('cancel', () => console.log('cancel ' + input.files.length + ' ' + input.value));
          input.addEventListener('input', () => console.log('input'));
          input.addEventListener('change', () => {
            const file = input.files[0];
            console.log(`change ${input.files.length} ${file.name} ${file.size} ${file.type} ${input.value} ${input.files === input.files} ${file.lastModified > 0}`);
            const text = new FileReader();
            text.onload = () => console.log('text ' + text.result + ' ' + text.readyState);
            text.readAsText(file);
            const url = new FileReader();
            url.addEventListener('loadend', () => console.log('url ' + url.result));
            url.readAsDataURL(file);
            file.arrayBuffer().then(buffer => console.log('buffer ' + buffer.byteLength));
            file.slice(6).text().then(text => console.log('slice ' + text));
            fetch('/fetched', { method: 'POST', body: new FormData(document.querySelector('form')) }).then(r => console.log('fetched ' + r.status));
          });
        </script>
        """;

    private static LocalHttpServer Server() => LocalHttpServer.Respond(request => request.Target switch
    {
        "/form" => LocalHttpServer.Response("HTTP/1.1 200 OK", Page, ("Content-Type", "text/html; charset=utf-8")),
        _ => LocalHttpServer.Response("HTTP/1.1 200 OK", "<p>" + request.Method + " " + request.Target, ("Content-Type", "text/html")),
    });

    private static async Task<string> ConsoleAsync(Session session, string prefix) =>
        (await session.ReadUntilAsync<ConsoleMessage>(m => m.Text.StartsWith(prefix, StringComparison.Ordinal))).Text;

    [Fact]
    public async Task A_chosen_file_fills_the_input_is_read_by_script_and_posted_with_the_form_and_fetch()
    {
        var path = Path.Combine(_folder, "notes.txt");
        await File.WriteAllTextAsync(path, "Hello file", TestContext.Current.CancellationToken);
        await using var server = Server();
        await using var session = await Session.OpenAsync(string.Empty, new HttpClientTransport(), server.Url("/form"), scripts: true);

        await session.ClickAsync(30, 10, 1000);
        var request = await session.ReadUntilAsync<FilePickerRequested>();
        Assert.Equal([new FileAcceptToken(".txt"), new FileAcceptToken("image/*")], request.Accept);
        Assert.False(request.Multiple);
        Assert.False(request.Directory);

        await session.SendAsync(new FilesChosen(Id, request.RequestId, [new ChosenFile(path)]));
        Assert.Equal("input", await ConsoleAsync(session, "input"));
        Assert.Equal(@"change 1 notes.txt 10 text/plain C:\fakepath\notes.txt true true", await ConsoleAsync(session, "change"));
        var lines = new List<string>();
        while (lines.Count < 5)
        {
            var line = (await session.ReadUntilAsync<ConsoleMessage>()).Text;
            lines.Add(line);
        }

        Assert.Contains("text Hello file 2", lines);
        Assert.Contains("url data:text/plain;base64," + Convert.ToBase64String(Encoding.ASCII.GetBytes("Hello file")), lines);
        Assert.Contains("buffer 10", lines);
        Assert.Contains("slice file", lines);
        Assert.Contains("fetched 200", lines);
        var fetched = server.Received.Single(r => r.Target == "/fetched");
        var fetchedBody = Encoding.UTF8.GetString(fetched.Body);
        Assert.Contains("name=\"doc\"; filename=\"notes.txt\"\r\nContent-Type: text/plain\r\n\r\nHello file\r\n", fetchedBody);

        await session.ClickAsync(30, 70, 3000);
        var form = (await session.SyncAsync()).OfType<FormSubmitted>().Single();
        Assert.StartsWith("multipart/form-data; boundary=", form.ContentType);
        await session.SendAsync(new Navigate(Id, new NavigationId(2), form.Url, form.Method, form.Body, form.ContentType));
        await session.ReadUntilAsync<NavigationCommitted>(m => m.Navigation == new NavigationId(2));
        var posted = server.Received.Single(r => r.Target == "/echo");
        var body = Encoding.UTF8.GetString(posted.Body);
        Assert.Contains("Content-Disposition: form-data; name=\"doc\"; filename=\"notes.txt\"\r\nContent-Type: text/plain\r\n\r\nHello file\r\n", body);
        Assert.Contains("Content-Disposition: form-data; name=\"note\"\r\n\r\nhi\r\n", body);
    }

    // The own engine's file input and form entry natives (#1640): the FileList, new FormData(form) and the form post. The
    // change line leaves out input.value, which the own engine does not bind for form controls yet.
    [Fact]
    public async Task The_own_engine_gives_the_chosen_file_to_the_file_list_form_data_and_the_form()
    {
        var path = Path.Combine(_folder, "notes.txt");
        await File.WriteAllTextAsync(path, "Hello file", TestContext.Current.CancellationToken);
        await using var server = Server();
        await using var session = await Session.OpenAsync(string.Empty, new HttpClientTransport(), server.Url("/form"),
            new ManagedWebEngine.Script.IL.ILScriptEngine());

        await session.ClickAsync(30, 10, 1000);
        var request = await session.ReadUntilAsync<FilePickerRequested>();
        await session.SendAsync(new FilesChosen(Id, request.RequestId, [new ChosenFile(path)]));
        var change = await ConsoleAsync(session, "change");
        Assert.StartsWith("change 1 notes.txt 10 text/plain ", change);
        Assert.EndsWith(" true true", change);
        Assert.Equal("fetched 200", await ConsoleAsync(session, "fetched"));
        var fetched = Encoding.UTF8.GetString(server.Received.Single(r => r.Target == "/fetched").Body);
        Assert.Contains("name=\"doc\"; filename=\"notes.txt\"\r\nContent-Type: text/plain\r\n\r\nHello file\r\n", fetched);
        Assert.Contains("name=\"note\"\r\n\r\nhi\r\n", fetched);

        await session.ClickAsync(30, 70, 3000);
        var form = (await session.SyncAsync()).OfType<FormSubmitted>().Single();
        await session.SendAsync(new Navigate(Id, new NavigationId(2), form.Url, form.Method, form.Body, form.ContentType));
        await session.ReadUntilAsync<NavigationCommitted>(m => m.Navigation == new NavigationId(2));
        Assert.Contains("name=\"doc\"; filename=\"notes.txt\"\r\nContent-Type: text/plain\r\n\r\nHello file\r\n",
            Encoding.UTF8.GetString(server.Received.Single(r => r.Target == "/echo").Body));
    }

    [Fact]
    public async Task Cancel_leaves_the_input_empty_and_a_label_and_the_keyboard_open_the_picker_too()
    {
        await using var server = Server();
        await using var session = await Session.OpenAsync(string.Empty, new HttpClientTransport(), server.Url("/form"), scripts: true);

        await session.ClickAsync(30, 10, 1000);
        var first = await session.ReadUntilAsync<FilePickerRequested>();
        await session.SendAsync(new FilesChosen(Id, first.RequestId, []));
        Assert.Equal("cancel 0 ", await ConsoleAsync(session, "cancel"));

        // The focused input opens the picker again with Enter; an answer to the old request changes nothing.
        await session.KeyAsync("Enter", Modifiers.None);
        var second = await session.ReadUntilAsync<FilePickerRequested>();
        Assert.True(second.RequestId > first.RequestId);
        await session.SendAsync(new FilesChosen(Id, first.RequestId, [new ChosenFile(Path.Combine(_folder, "none.txt"))]));
        await session.SendAsync(new FilesChosen(Id, second.RequestId, []));
        Assert.Equal("cancel 0 ", await ConsoleAsync(session, "cancel"));
    }

    [Fact]
    public async Task Form_reset_clears_the_chosen_files()
    {
        var path = Path.Combine(_folder, "a.bin");
        await File.WriteAllBytesAsync(path, [1, 2, 3], TestContext.Current.CancellationToken);
        await using var session = await Session.OpenAsync("""
            <form><label id=l style="display:block;height:30px">Pick <input type="file" multiple></label>
            <input type=reset style="display:block;width:60px;height:24px"></form>
            <script>
              const input = document.querySelector('input');
              input.onchange = () => console.log(`change ${input.files.length} ${input.files[0].type === ''} ${input.files.item(0).size}`);
              document.querySelector('[type=reset]').onclick = () => setTimeout(() => console.log(`reset ${input.files.length} ${input.value === ''}`));
            </script>
            """, scripts: true);

        await session.ClickAsync(20, 18, 1000);
        var request = await session.ReadUntilAsync<FilePickerRequested>();
        Assert.True(request.Multiple);
        Assert.Empty(request.Accept);

        await session.SendAsync(new FilesChosen(Id, request.RequestId, [new ChosenFile(path)]));
        Assert.Equal("change 1 true 3", await ConsoleAsync(session, "change"));
        await session.ClickAsync(30, 52, 2000);
        Assert.Equal("reset 0 true", await ConsoleAsync(session, "reset"));
    }
}
