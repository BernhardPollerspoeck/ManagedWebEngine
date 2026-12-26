using System.Globalization;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.RealSites;

namespace ManagedWebEngine.Soak;

/// <summary>
/// The local test pages of the soak run, served on a loopback port so the run means something without network: animations
/// (CSS and a canvas drawn every frame), many images (new ones every few seconds), a single-page app that navigates with
/// pushState and rebuilds its content, and iframes (one same-site, one cross-site on <c>localhost</c>, which site isolation
/// runs in a renderer of its own).
/// </summary>
internal sealed class LocalPages : IAsyncDisposable
{
    private readonly LocalHttpServer _server;

    public LocalPages() => _server = LocalHttpServer.Respond(Answer);

    /// <summary>The pages as sites of the run, named local-*.</summary>
    public IReadOnlyList<Site> Sites =>
    [
        new("local-animations", _server.Url("/animations.html")),
        new("local-images", _server.Url("/images.html")),
        new("local-spa", _server.Url("/spa.html")),
        new("local-iframes", _server.Url("/iframes.html")),
    ];

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    private byte[] Answer(ReceivedRequest request)
    {
        var path = request.Target.Split('?')[0];
        if (path.StartsWith("/image/", StringComparison.Ordinal))
        {
            var number = int.TryParse(path["/image/".Length..].Replace(".svg", "", StringComparison.Ordinal), NumberStyles.None,
                CultureInfo.InvariantCulture, out var n) ? n : 0;
            return LocalHttpServer.Response("HTTP/1.1 200 OK", Image(number), ("Content-Type", "image/svg+xml"));
        }

        return Html(path) is { } html
            ? LocalHttpServer.Response("HTTP/1.1 200 OK", html, ("Content-Type", "text/html; charset=utf-8"))
            : LocalHttpServer.Response("HTTP/1.1 404 Not Found", "not found", ("Content-Type", "text/plain"));
    }

    /// <summary>An image of its own per number: a coloured square with the number on it.</summary>
    internal static string Image(int number) =>
        $"""<svg xmlns="http://www.w3.org/2000/svg" width="96" height="96"><rect width="96" height="96" fill="hsl({number * 37 % 360},70%,50%)"/><text x="48" y="56" font-size="24" text-anchor="middle" fill="#fff">{number}</text></svg>""";

    internal string? Html(string path) => path switch
    {
        "/animations.html" => """
            <!doctype html><html><head><title>Animations</title><style>
            .box { width: 60px; height: 60px; margin: 8px; display: inline-block; background: #36c; animation: spin 2s linear infinite; }
            .box:nth-child(2n) { background: #c63; animation-duration: 3s; }
            @keyframes spin { from { transform: rotate(0deg); } to { transform: rotate(360deg); } }
            </style></head><body><h1>Animations</h1>
            <div id="boxes"></div><canvas id="c" width="400" height="200"></canvas>
            <script>
            const boxes = document.getElementById('boxes');
            for (let i = 0; i < 40; i++) { const d = document.createElement('div'); d.className = 'box'; boxes.appendChild(d); }
            const ctx = document.getElementById('c').getContext('2d');
            let t = 0;
            function frame() {
              t++;
              ctx.fillStyle = `hsl(${t % 360},60%,80%)`; ctx.fillRect(0, 0, 400, 200);
              ctx.fillStyle = '#000'; ctx.beginPath(); ctx.arc(200 + 150 * Math.sin(t / 30), 100, 20, 0, 7); ctx.fill();
              requestAnimationFrame(frame);
            }
            requestAnimationFrame(frame);
            </script></body></html>
            """,
        "/images.html" => """
            <!doctype html><html><head><title>Images</title><style>img { margin: 2px; }</style></head><body><h1>Images</h1>
            <div id="grid"></div>
            <script>
            let round = 0;
            function fill() {
              const grid = document.getElementById('grid');
              grid.textContent = '';
              for (let i = 0; i < 60; i++) {
                const img = new Image(96, 96);
                img.src = '/image/' + (round * 60 + i) + '.svg';
                grid.appendChild(img);
              }
              round++;
            }
            fill();
            setInterval(fill, 5000);
            </script></body></html>
            """,
        "/spa.html" or "/spa/view" => """
            <!doctype html><html><head><title>SPA</title></head><body><nav id="nav"></nav><main id="main"></main>
            <script>
            let view = 0;
            function render() {
              const main = document.getElementById('main');
              main.textContent = '';
              const h = document.createElement('h1'); h.textContent = 'View ' + view; main.appendChild(h);
              const list = document.createElement('ul');
              for (let i = 0; i < 200; i++) {
                const li = document.createElement('li');
                li.textContent = 'Item ' + i + ' of view ' + view;
                li.addEventListener('click', () => li.classList.toggle('on'));
                list.appendChild(li);
              }
              main.appendChild(list);
              document.title = 'SPA view ' + view;
            }
            function next() { view++; history.pushState({ view }, '', '/spa/view?n=' + view); render(); }
            addEventListener('popstate', e => { view = e.state ? e.state.view : 0; render(); });
            render();
            setInterval(next, 2000);
            </script></body></html>
            """,
        "/iframes.html" => $$"""
            <!doctype html><html><head><title>Iframes</title></head><body><h1>Iframes</h1>
            <iframe src="/frame.html" width="400" height="200"></iframe>
            <iframe src="http://localhost:{{_server.Port}}/frame.html" width="400" height="200"></iframe>
            <script>
            // The same-site frame is loaded again every few seconds, so frames come and go.
            setInterval(() => { document.querySelector('iframe').src = '/frame.html?' + Date.now(); }, 5000);
            </script></body></html>
            """,
        "/frame.html" => """
            <!doctype html><html><body style="background:#eef"><p id="p">frame</p>
            <script>let n = 0; setInterval(() => { document.getElementById('p').textContent = 'frame tick ' + (++n); }, 500);</script>
            </body></html>
            """,
        _ => null,
    };
}
