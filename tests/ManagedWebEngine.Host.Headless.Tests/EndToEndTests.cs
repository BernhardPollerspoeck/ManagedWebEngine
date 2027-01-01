using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The whole engine through the headless host: a page with an external style sheet, an &lt;img&gt; and a CSS background
/// image (and a page with a web font), served over local HTTP or read from files, rendered to PNG and checked at chosen pixels.
/// <see cref="OutOfProcessEndToEndTests"/> runs every one of them again with the engine in the renderer process.
/// </summary>
public class EndToEndTests : IDisposable
{
    private const string Page = """
        <!DOCTYPE html>
        <html><head><title>E2E</title><link rel="stylesheet" href="style.css"></head>
        <body><div class="box"></div><img src="red-40x30.png"><div class="tiled"></div></body></html>
        """;

    // The box's colour and the body margin come only from the external sheet.
    private const string StyleSheet = """
        html { background-color: #ffffff; }
        body { margin: 0; }
        .box { width: 100px; height: 50px; background-color: rgb(0, 128, 255); }
        img { display: block; }
        .tiled { width: 80px; height: 30px; background-image: url(green-10x10.png); }
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-e2e-").FullName;

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>True to run the engine in its own process (the renderer program) instead of in the test process.</summary>
    protected virtual bool OutOfProcess => false;

    private Task<HeadlessRenderResult> Render(string url, int width, int height, float scale, bool fullPage, string output,
        CancellationToken cancellationToken, Action<ConsoleMessage>? console = null) =>
        HeadlessRenderer.RenderToPngAsync(url, width, height, scale, fullPage, output, cancellationToken, console, outOfProcess: OutOfProcess);

    private static Dictionary<string, (string ContentType, byte[] Body)> Files() => new()
    {
        ["/index.html"] = ("text/html; charset=utf-8", Encoding.UTF8.GetBytes(Page)),
        ["/style.css"] = ("text/css", Encoding.UTF8.GetBytes(StyleSheet)),
        ["/red-40x30.png"] = ("image/png", SolidPng(40, 30, r: 255, g: 0, b: 0)),
        ["/green-10x10.png"] = ("image/png", SolidPng(10, 10, r: 0, g: 160, b: 0)),
        ["/document.pdf"] = ("application/pdf", Encoding.ASCII.GetBytes("%PDF-1.4")),
        ["/data.json"] = ("application/json", Encoding.UTF8.GetBytes("{\"a\":1}")),
        ["/tall.html"] = ("text/html", Encoding.UTF8.GetBytes(
            "<html><body style=\"margin:0\"><div style=\"height:2000px;background-color:#00ff00\"></div></body></html>")),
    };

    [Fact]
    public async Task Renders_a_page_served_over_local_http_with_its_style_sheet_and_images()
    {
        await using var server = LocalServer.Start(Files());
        var output = Path.Combine(_folder, "http.png");

        var result = await Render(server.Url("/index.html"), 320, 240, 1, fullPage: false, output,
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Error);
        AssertRenderedPage(PngReader.Read(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken)));
        Assert.Contains("/style.css", server.Requested);
        Assert.Contains("/red-40x30.png", server.Requested);
        Assert.Contains("/green-10x10.png", server.Requested);
    }

    [Fact]
    public async Task A_web_font_is_fetched_over_http_relative_to_its_sheet_and_used_in_the_rendered_page()
    {
        // The first source answers 404, the second is Liberation Mono; both URLs are relative to the sheet in /css/.
        var font = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fonts", "LiberationMono-Regular.ttf"),
            TestContext.Current.CancellationToken);
        var files = new Dictionary<string, (string ContentType, byte[] Body)>
        {
            ["/fonts.html"] = ("text/html; charset=utf-8", Encoding.UTF8.GetBytes("""
                <!DOCTYPE html>
                <html><head><link rel="stylesheet" href="css/fonts.css"></head>
                <body><p class="web">iiiiiiiiii</p><p class="fallback">iiiiiiiiii</p></body></html>
                """)),
            ["/css/fonts.css"] = ("text/css", Encoding.UTF8.GetBytes("""
                @font-face { font-family: "E2E Mono"; src: url(../fonts/missing.ttf) format("truetype"), url(../fonts/mono.ttf) format("truetype"); }
                html { background-color: #ffffff; }
                body { margin: 0; }
                p { margin: 0; height: 40px; font-size: 20px; color: #000000; }
                .web { font-family: "E2E Mono", sans-serif; }
                .fallback { font-family: sans-serif; }
                """)),
            ["/fonts/mono.ttf"] = ("font/ttf", font),
        };
        await using var server = LocalServer.Start(files);
        var output = Path.Combine(_folder, "fonts.png");

        var result = await Render(server.Url("/fonts.html"), 320, 120, 1, fullPage: false, output,
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Error);
        Assert.Contains("/fonts/missing.ttf", server.Requested);
        Assert.Contains("/fonts/mono.ttf", server.Requested);
        var png = PngReader.Read(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
        // Ten "i" at 20 px: about 120 px wide in the monospaced web font (0.6 em each), about 50 px in Noto Sans.
        Assert.InRange(RightmostInk(png, 0, 40), 100, 130);
        Assert.InRange(RightmostInk(png, 40, 80), 30, 70);
    }

    [Fact]
    public async Task Cross_origin_fonts_and_crossorigin_images_load_only_when_their_server_allows_cors()
    {
        // The page's server and a second one on another port (another origin): only the second server's /cors/ files carry
        // Access-Control-Allow-Origin. Fonts are always cors requests, img elements with crossorigin too (#1191).
        var font = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fonts", "LiberationMono-Regular.ttf"),
            TestContext.Current.CancellationToken);
        await using var other = LocalServer.Start(new Dictionary<string, (string ContentType, byte[] Body)>
        {
            ["/cors/mono.ttf"] = ("font/ttf", font),
            ["/mono.ttf"] = ("font/ttf", font),
            ["/cors/green.png"] = ("image/png", SolidPng(60, 30, r: 0, g: 160, b: 0)),
            ["/red.png"] = ("image/png", SolidPng(60, 30, r: 255, g: 0, b: 0)),
        });
        var files = new Dictionary<string, (string ContentType, byte[] Body)>
        {
            ["/cors.html"] = ("text/html; charset=utf-8", Encoding.UTF8.GetBytes($$"""
                <!DOCTYPE html>
                <html><head><style>
                @font-face { font-family: "Allowed Mono"; src: url({{other.Url("/cors/mono.ttf")}}) format("truetype"); }
                @font-face { font-family: "Denied Mono"; src: url({{other.Url("/mono.ttf")}}) format("truetype"); }
                html { background-color: #ffffff; }
                body { margin: 0; }
                p { margin: 0; height: 40px; font-size: 20px; color: #000000; }
                .allowed { font-family: "Allowed Mono", sans-serif; }
                .denied { font-family: "Denied Mono", sans-serif; }
                img { position: absolute; top: 90px; width: 60px; height: 30px; }
                </style></head>
                <body><p class="allowed">iiiiiiiiii</p><p class="denied">iiiiiiiiii</p>
                <img crossorigin src="{{other.Url("/cors/green.png")}}" style="left: 20px">
                <img crossorigin src="{{other.Url("/red.png")}}" style="left: 120px"></body></html>
                """)),
        };
        await using var server = LocalServer.Start(files);
        var output = Path.Combine(_folder, "cors.png");

        var result = await Render(server.Url("/cors.html"), 320, 140, 1, fullPage: false, output,
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Error);
        Assert.Contains("/mono.ttf", other.Requested);
        Assert.Contains("/red.png", other.Requested);
        var bytes = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
        var png = PngReader.Read(bytes);
        // Ten "i" at 20 px: about 120 px wide in the allowed monospaced web font, about 50 px in the fallback Noto Sans.
        Assert.InRange(RightmostInk(png, 0, 40), 100, 130);
        Assert.InRange(RightmostInk(png, 40, 80), 30, 70);
        Assert.Equal((0, 160, 0), Rgb(png.Pixel(50, 105)));
        Assert.NotEqual((255, 0, 0), Rgb(png.Pixel(150, 105)));
        if (!OutOfProcess)
        {
            var folder = Path.Combine(Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } root
                ? root
                : Path.Combine(AppContext.BaseDirectory, "screenshots"), "security");
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(Path.Combine(folder, "cors-fonts-and-images.png"), bytes, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task A_require_corp_page_draws_only_the_images_and_frames_that_allow_it()
    {
        // The page sends COOP and COEP require-corp (#1256); a second server on another port (another origin) serves a green
        // image and frame that allow it (CORP, and the frame its own COEP) and a red image and frame that do not: the red
        // image stays undrawn and the red frame shows the engine's error page.
        await using var other = LocalServer.Start(new Dictionary<string, (string ContentType, byte[] Body)>
        {
            ["/corp/green.png"] = ("image/png", SolidPng(60, 30, r: 0, g: 160, b: 0)),
            ["/red.png"] = ("image/png", SolidPng(60, 30, r: 255, g: 0, b: 0)),
            ["/coep/corp/green.html"] = ("text/html", Encoding.UTF8.GetBytes("<body style=\"margin: 0\"><div style=\"height: 90px; background: #00a000\"></div>")),
            ["/red.html"] = ("text/html", Encoding.UTF8.GetBytes("<body style=\"margin: 0\"><div style=\"height: 90px; background: #ff0000\"></div>")),
        });
        await using var server = LocalServer.Start(new Dictionary<string, (string ContentType, byte[] Body)>
        {
            ["/coep/page.html"] = ("text/html; charset=utf-8", Encoding.UTF8.GetBytes($$"""
                <!DOCTYPE html>
                <html><head><style>
                html { background-color: #ffffff; }
                body { margin: 0; }
                img, iframe { position: absolute; border: 0; }
                img { top: 10px; width: 60px; height: 30px; }
                iframe { top: 60px; width: 120px; height: 90px; }
                </style></head>
                <body>
                <img src="{{other.Url("/corp/green.png")}}" style="left: 20px">
                <img src="{{other.Url("/red.png")}}" style="left: 180px">
                <iframe src="{{other.Url("/coep/corp/green.html")}}" style="left: 20px"></iframe>
                <iframe src="{{other.Url("/red.html")}}" style="left: 180px"></iframe>
                </body></html>
                """)),
        });
        var output = Path.Combine(_folder, "coep.png");

        var result = await Render(server.Url("/coep/page.html"), 320, 160, 1, fullPage: false, output,
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Error);
        Assert.Contains("/red.png", other.Requested);
        Assert.Contains("/red.html", other.Requested);
        var bytes = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
        var png = PngReader.Read(bytes);
        Assert.Equal((0, 160, 0), Rgb(png.Pixel(50, 25)));
        Assert.NotEqual((255, 0, 0), Rgb(png.Pixel(210, 25)));
        Assert.Equal((0, 160, 0), Rgb(png.Pixel(80, 105)));
        Assert.NotEqual((255, 0, 0), Rgb(png.Pixel(240, 105)));
        Assert.NotEqual((255, 0, 0), Rgb(png.Pixel(185, 65)));
        if (!OutOfProcess)
        {
            var folder = Path.Combine(Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } root
                ? root
                : Path.Combine(AppContext.BaseDirectory, "screenshots"), "security");
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(Path.Combine(folder, "coep-images-and-frames.png"), bytes, TestContext.Current.CancellationToken);
        }
    }

    private static (int R, int G, int B) Rgb((byte R, byte G, byte B, byte A) pixel) => (pixel.R, pixel.G, pixel.B);

    /// <summary>The x of the rightmost dark pixel in the rows from <paramref name="top"/> to <paramref name="bottom"/>; -1 if none.</summary>
    private static int RightmostInk(PngReader png, int top, int bottom)
    {
        var rightmost = -1;
        for (var y = top; y < bottom; y++)
        {
            for (var x = 0; x < png.Width; x++)
            {
                if (png.Pixel(x, y).R < 128 && x > rightmost)
                {
                    rightmost = x;
                }
            }
        }

        return rightmost;
    }

    [Fact]
    public async Task Renders_a_local_file_with_its_style_sheet_and_images()
    {
        foreach (var (path, (_, body)) in Files())
        {
            await File.WriteAllBytesAsync(Path.Combine(_folder, path.TrimStart('/')), body, TestContext.Current.CancellationToken);
        }

        var output = Path.Combine(_folder, "out", "file.png");
        var url = new Uri(Path.Combine(_folder, "index.html")).AbsoluteUri;

        var result = await Render(url, 320, 240, 1, fullPage: false, output, TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Error);
        AssertRenderedPage(PngReader.Read(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken)));
    }

    // In each case the box must end up rgb(0, 128, 255); red means the layers were ordered wrong.
    [Theory]
    [InlineData(
        "The imported #box rule has the higher specificity but sits in a layer, so the unlayered .box rule wins",
        "@import url(base.css) layer(base); .box { background-color: rgb(0, 128, 255) }",
        "base.css", "#box { background-color: rgb(255, 0, 0) }",
        null, null)]
    [InlineData(
        "The @layer statement before the imports fixes the order, as in Tailwind: utilities beat components",
        "@layer components, utilities; @import url(utilities.css) layer(utilities); @import url(components.css) layer(components);",
        "utilities.css", ".box { background-color: rgb(0, 128, 255) }",
        "components.css", "#box { background-color: rgb(255, 0, 0) }")]
    [InlineData(
        "An anonymous layered import and its own import share one layer, so specificity decides between them",
        "@import url(a.css) layer;",
        "a.css", "@import url(b.css); .box { background-color: rgb(255, 0, 0) }",
        "b.css", "#box { background-color: rgb(0, 128, 255) }")]
    public async Task Layered_imports_order_the_cascade(string reason, string main, string firstName, string first, string? secondName, string? second)
    {
        var files = new Dictionary<string, string>
        {
            ["layers.html"] = "<html><head><link rel=\"stylesheet\" href=\"main.css\"><style>body { margin: 0 } .box { width: 100px; height: 50px }</style></head>"
                + "<body><div id=\"box\" class=\"box\"></div></body></html>",
            ["main.css"] = main,
            [firstName] = first,
        };
        if (secondName is not null)
        {
            files[secondName] = second!;
        }

        foreach (var (name, text) in files)
        {
            await File.WriteAllTextAsync(Path.Combine(_folder, name), text, TestContext.Current.CancellationToken);
        }

        var output = Path.Combine(_folder, "layers.png");
        var url = new Uri(Path.Combine(_folder, "layers.html")).AbsoluteUri;

        var result = await Render(url, 320, 240, 1, fullPage: false, output, TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Error);
        Assert.True(PngReader.Read(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken)).Pixel(50, 25) is (0, 128, 255, _), reason);
    }

    [Fact]
    public async Task Console_lines_of_the_page_scripts_reach_the_host_and_the_page_renders()
    {
        var page = Path.Combine(_folder, "script.html");
        await File.WriteAllTextAsync(page, "<p>text</p><script>console.warn('from', 'script'); missing();</script>",
            TestContext.Current.CancellationToken);
        var output = Path.Combine(_folder, "out", "script.png");
        var lines = new List<string>();

        var result = await Render(new Uri(page).AbsoluteUri, 160, 120, 1, fullPage: false, output,
            TestContext.Current.CancellationToken, message => lines.Add(ConsoleLine.Format(message)));

        Assert.True(result.Succeeded, result.Error);
        var source = new Uri(page).AbsoluteUri;
        Assert.Equal(2, lines.Count);
        Assert.Equal($"[console.warn] from script ({source}:1)", lines[0]);
        Assert.StartsWith("[console.error] Uncaught ReferenceError", lines[1], StringComparison.Ordinal);
        Assert.True(File.Exists(output));
    }

    // Picture-in-Picture (#1508), in process and in the renderer process: the bindings and the engine's checks answer the same.
    // A video without metadata is refused before the gesture check (the standard's order), a page without a gesture is refused,
    // and exitPictureInPicture without a video in it is refused.
    [Fact]
    public async Task Picture_in_picture_is_enabled_and_refuses_what_the_standard_refuses()
    {
        var page = Path.Combine(_folder, "pip.html");
        await File.WriteAllTextAsync(page, """
            <video id="v"></video>
            <script>
              const v = document.getElementById('v');
              console.log('enabled', document.pictureInPictureEnabled, document.pictureInPictureElement, typeof PictureInPictureWindow);
              v.requestPictureInPicture().catch(e => console.log('request', e.name));
              document.exitPictureInPicture().catch(e => console.log('exit', e.name));
            </script>
            """, TestContext.Current.CancellationToken);
        var output = Path.Combine(_folder, "out", "pip.png");
        var lines = new List<string>();

        var result = await Render(new Uri(page).AbsoluteUri, 160, 120, 1, fullPage: false, output,
            TestContext.Current.CancellationToken, message => lines.Add(message.Text));

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["enabled true null function", "request InvalidStateError", "exit InvalidStateError"], lines);
    }

    // #1473: the script engine option runs the page on the own engine (Script.IL), in process and in the renderer process
    // (RendererProcessOptions.OwnScriptEngine, the renderer's --script-engine il): DOMException, EventTarget, since #1474 the
    // DOM core with document and, since #1475, the window with its location.
    [Fact]
    public async Task The_script_engine_option_runs_the_page_on_the_own_engine()
    {
        var page = Path.Combine(_folder, "engine.html");
        await File.WriteAllTextAsync(page, """
            <p>text</p><script>
            const target = new EventTarget();
            target.addEventListener('ping', e => console.log(document.querySelector('p').textContent, e.type, new DOMException('', 'NotFoundError').code,
              window === self && window instanceof EventTarget, location.protocol));
            target.dispatchEvent(new Event('ping'));
            </script>
            """, TestContext.Current.CancellationToken);
        var lines = new List<string>();

        var result = await HeadlessRenderer.RenderToPngAsync(new Uri(page).AbsoluteUri, 160, 120, 1, false, Path.Combine(_folder, "out", "il.png"),
            TestContext.Current.CancellationToken, message => lines.Add(ConsoleLine.Format(message)), outOfProcess: OutOfProcess,
            ownScriptEngine: true);

        Assert.True(result.Succeeded, result.Error);
        Assert.StartsWith("[console.log] text ping 8 true file: ", Assert.Single(lines), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_reftest_wait_option_sends_TestRendered_and_takes_the_frame_after_the_class_is_removed()
    {
        // WPT's reftest-wait protocol (#1607): the page turns green only in its TestRendered handler, and then removes the class.
        // The limit is only a safety net: the page removes the class at once, so the render never waits for it.
        var page = Path.Combine(_folder, "reftest-wait.html");
        await File.WriteAllTextAsync(page, """
            <html class="reftest-wait"><body style="margin: 0"><div id="box" style="width: 40px; height: 30px; background: red"></div><script>
            document.documentElement.addEventListener('TestRendered', e => {
              console.log('rendered', e.target.localName);
              document.getElementById('box').style.background = 'lime';
              e.target.removeAttribute('class');
            });
            </script></body></html>
            """, TestContext.Current.CancellationToken);
        var output = Path.Combine(_folder, "out", "reftest-wait.png");
        var lines = new List<string>();

        var result = await HeadlessRenderer.RenderToPngAsync(new Uri(page).AbsoluteUri, 40, 30, 1, false, output,
            TestContext.Current.CancellationToken, message => lines.Add(ConsoleLine.Format(message)), outOfProcess: OutOfProcess,
            reftestWait: TimeSpan.FromSeconds(60));

        Assert.True(result.Succeeded, result.Error);
        Assert.StartsWith("[console.log] rendered html ", Assert.Single(lines), StringComparison.Ordinal);
        Assert.Equal((0, 255, 0, 255), PngReader.Read(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken)).Pixel(20, 15));
    }

    [Fact]
    public async Task Script_dialogs_get_the_defaults_and_are_printed_with_the_console()
    {
        var page = Path.Combine(_folder, "dialogs.html");
        await File.WriteAllTextAsync(page, """
            <p>text</p><script>alert('Hi'); console.log('confirm ' + confirm('Sure?') + ' prompt ' + prompt('Name?', 'Ann'));</script>
            """, TestContext.Current.CancellationToken);
        var output = Path.Combine(_folder, "out", "dialogs.png");
        var lines = new List<string>();

        var result = await HeadlessRenderer.RenderToPngAsync(new Uri(page).AbsoluteUri, 160, 120, 1, false, output,
            TestContext.Current.CancellationToken, message => lines.Add(ConsoleLine.Format(message)), outOfProcess: OutOfProcess,
            dialog: request => lines.Add(ConsoleLine.Format(request)));

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["[dialog.alert] Hi (null) -> ok", "[dialog.confirm] Sure? (null) -> false", "[dialog.prompt] Name? (null) -> null"],
            lines.Take(3));
        Assert.StartsWith("[console.log] confirm false prompt null", lines[3], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Module_scripts_run_from_a_local_http_server_without_the_old_module_warning()
    {
        var js = "text/javascript";
        await using var server = LocalServer.Start(new Dictionary<string, (string ContentType, byte[] Body)>
        {
            ["/modules.html"] = ("text/html; charset=utf-8", Encoding.UTF8.GetBytes("""
                <p>modules</p>
                <script type="importmap">{"imports": {"greeting": "/lib/greeting.js"}}</script>
                <script type="module" src="/main.js"></script>
                <script nomodule>console.log('nomodule');</script>
                """)),
            ["/main.js"] = (js, Encoding.UTF8.GetBytes("import { text } from 'greeting'; console.log(text); import('./lib/later.js').then(m => console.log(m.later));")),
            ["/lib/greeting.js"] = (js, Encoding.UTF8.GetBytes("export const text = 'hello from a module';")),
            ["/lib/later.js"] = (js, Encoding.UTF8.GetBytes("export const later = 'dynamic import';")),
        });
        var output = Path.Combine(_folder, "out", "modules.png");
        var lines = new List<string>();

        var result = await HeadlessRenderer.RenderToPngAsync(server.Url("/modules.html"), 160, 120, 1, fullPage: false, output,
            TestContext.Current.CancellationToken, message => lines.Add(ConsoleLine.Format(message)));

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(
            [$"[console.log] hello from a module ({server.Url("/main.js")}:1)", $"[console.log] dynamic import ({server.Url("/main.js")}:1)"],
            lines);
    }

    [Fact]
    public async Task Scale_multiplies_the_image_size_and_full_page_grows_to_the_document()
    {
        await using var server = LocalServer.Start(Files());
        var scaled = Path.Combine(_folder, "scaled.png");
        var full = Path.Combine(_folder, "full.png");

        await Render(server.Url("/index.html"), 160, 120, 2, fullPage: false, scaled,
            TestContext.Current.CancellationToken);
        var result = await Render(server.Url("/tall.html"), 200, 100, 1, fullPage: true, full,
            TestContext.Current.CancellationToken);

        var scaledPng = PngReader.Read(await File.ReadAllBytesAsync(scaled, TestContext.Current.CancellationToken));
        Assert.Equal((320, 240), (scaledPng.Width, scaledPng.Height));
        scaledPng.AssertColor(190, 90, 0, 128, 255);
        Assert.True(result.Succeeded, result.Error);
        var fullPng = PngReader.Read(await File.ReadAllBytesAsync(full, TestContext.Current.CancellationToken));
        Assert.Equal((200, 2000), (fullPng.Width, fullPng.Height));
        fullPng.AssertColor(100, 1990, 0, 255, 0);
    }

    [Fact]
    public async Task Full_page_grows_again_while_the_document_grows_with_the_viewport()
    {
        // #1294: a vertical box in a page takes its height from the viewport (CSS Writing Modes 4, §7.3), so the document
        // grows with every resize: 400px at the 100px viewport, 700px at 400px, 840px at 700px, where it holds. Six 90px
        // inline-blocks stand in its one vertical line, 20px wide at the left.
        var blocks = string.Concat(Enumerable.Repeat("<span style=\"display:inline-block;width:20px;height:90px;background-color:#00ff00\"></span> ", 6));
        var files = new Dictionary<string, (string ContentType, byte[] Body)>
        {
            ["/vertical.html"] = ("text/html; charset=utf-8", Encoding.UTF8.GetBytes(
                "<html><body style=\"margin:0\"><div style=\"height:300px;background-color:#ff0000\"></div>"
                + $"<div style=\"writing-mode:vertical-rl;font-size:0\">{blocks}</div></body></html>")),
        };
        await using var server = LocalServer.Start(files);
        var output = Path.Combine(_folder, "vertical.png");

        var result = await Render(server.Url("/vertical.html"), 200, 100, 1, fullPage: true, output,
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Error);
        var png = PngReader.Read(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
        Assert.Equal((200, 840), (png.Width, png.Height));
        png.AssertColor(10, 835, 0, 255, 0);
    }

    [Fact]
    public async Task A_page_that_refreshes_to_a_second_page_after_0_seconds_ends_on_the_second_page()
    {
        // #1293: the meta refresh asks the host to navigate (replace); the render follows it and writes the second page, red
        // bar and "Refreshing" before, green bar and "Target page" after.
        var files = new Dictionary<string, (string ContentType, byte[] Body)>
        {
            ["/first.html"] = ("text/html; charset=utf-8", Encoding.UTF8.GetBytes(
                "<html><head><meta http-equiv=\"refresh\" content=\"0; url=second.html\"></head>"
                + "<body style=\"margin:0;font:16px sans-serif\"><div style=\"height:40px;background-color:#ff0000\"></div>"
                + "<p style=\"margin:8px\">Refreshing to second.html ...</p></body></html>")),
            ["/second.html"] = ("text/html; charset=utf-8", Encoding.UTF8.GetBytes(
                "<html><body style=\"margin:0;font:16px sans-serif\"><div style=\"height:40px;background-color:#00ff00\"></div>"
                + "<p style=\"margin:8px\">Target page: reached by &lt;meta http-equiv=\"refresh\" content=\"0; url=second.html\"&gt;</p>"
                + "</body></html>")),
        };
        await using var server = LocalServer.Start(files);
        var output = Path.Combine(_folder, "refresh.png");

        var result = await Render(server.Url("/first.html"), 480, 100, 1, fullPage: false, output, TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Error);
        var bytes = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
        PngReader.Read(bytes).AssertColor(240, 20, 0, 255, 0);
        Assert.Contains("/second.html", server.Requested);
        if (!OutOfProcess)
        {
            var folder = Path.Combine(Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } root
                ? root
                : Path.Combine(AppContext.BaseDirectory, "screenshots"), "refresh");
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(Path.Combine(folder, "meta-refresh-target.png"), bytes, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task An_unsupported_content_type_fails_and_writes_the_engines_error_page()
    {
        await using var server = LocalServer.Start(Files());
        var output = Path.Combine(_folder, "error.png");

        // JSON is shown by browsers, not downloaded (#1272), but the engine cannot show it yet: its error page.
        var result = await Render(server.Url("/data.json"), 800, 400, 1, fullPage: false, output,
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains("application/json", result.Error);
        Assert.True(result.PngWritten);
        // The error page: a white box 640 px wide, centred 64 px below the top, with a red top border on a grey page.
        var png = PngReader.Read(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
        png.AssertColor(400, 66, 0xB9, 0x1C, 0x1C);   // red top border of the box
        png.AssertColor(40, 100, 0xF4, 0xF4, 0xF5);   // grey page beside the box
        png.AssertColor(700, 200, 0xFF, 0xFF, 0xFF);  // inside the white box, right of the text
    }

    [Fact]
    public async Task A_pdf_is_a_download_that_render_reports_without_writing_a_png()
    {
        await using var server = LocalServer.Start(Files());
        var output = Path.Combine(_folder, "download.png");

        var result = await Render(server.Url("/document.pdf"), 800, 400, 1, fullPage: false, output,
            TestContext.Current.CancellationToken);

        Assert.Equal("the URL is a download (document.pdf, application/pdf).", result.Error);
        Assert.False(result.PngWritten);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task A_refused_connection_fails_with_a_message()
    {
        var output = Path.Combine(_folder, "refused.png");

        var result = await Render($"http://127.0.0.1:{LocalServer.FreePort()}/", 320, 240, 1, fullPage: false,
            output, TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.StartsWith("ConnectionFailed", result.Error);
    }

    private static void AssertRenderedPage(PngReader png)
    {
        Assert.Equal((320, 240), (png.Width, png.Height));
        png.AssertColor(50, 25, 0, 128, 255);   // .box from the external sheet
        png.AssertColor(20, 65, 255, 0, 0);     // <img> below it
        png.AssertColor(60, 95, 0, 160, 0);     // background image of .tiled
        png.AssertColor(200, 25, 255, 255, 255);  // html background beside the box
    }

    private static byte[] SolidPng(int width, int height, byte r, byte g, byte b)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (b, g, r, 255);
        }

        return PngEncoder.Encode(pixels, width, height, width * 4);
    }

    /// <summary>An in-process HTTP server on a free loopback port that serves fixed files.</summary>
    private sealed class LocalServer : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Dictionary<string, (string ContentType, byte[] Body)> _files;
        private readonly Task _loop;
        private readonly int _port;

        private LocalServer(Dictionary<string, (string ContentType, byte[] Body)> files)
        {
            _files = files;
            _port = FreePort();
            _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
            _listener.Start();
            _loop = Task.Run(ServeAsync);
        }

        public System.Collections.Concurrent.ConcurrentBag<string> Requested { get; } = [];

        public static LocalServer Start(Dictionary<string, (string ContentType, byte[] Body)> files) => new(files);

        public static int FreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        public string Url(string path) => $"http://127.0.0.1:{_port}{path}";

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            _listener.Close();
            try
            {
                await _loop;
            }
            catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException)
            {
            }
        }

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                var path = context.Request.Url!.AbsolutePath;
                Requested.Add(path);
                if (_files.TryGetValue(path, out var file))
                {
                    if (path.StartsWith("/cors/", StringComparison.Ordinal))
                    {
                        context.Response.AddHeader("Access-Control-Allow-Origin", "*");
                    }

                    // Cross-origin isolation (#1256): /coep/ files send COOP same-origin and COEP require-corp, files in a
                    // corp/ folder send CORP cross-origin.
                    if (path.StartsWith("/coep/", StringComparison.Ordinal))
                    {
                        context.Response.AddHeader("Cross-Origin-Opener-Policy", "same-origin");
                        context.Response.AddHeader("Cross-Origin-Embedder-Policy", "require-corp");
                    }

                    if (path.Contains("/corp/", StringComparison.Ordinal))
                    {
                        context.Response.AddHeader("Cross-Origin-Resource-Policy", "cross-origin");
                    }

                    context.Response.ContentType = file.ContentType;
                    context.Response.ContentLength64 = file.Body.Length;
                    await context.Response.OutputStream.WriteAsync(file.Body);
                }
                else
                {
                    context.Response.StatusCode = 404;
                }

                context.Response.Close();
            }
        }
    }
}
