using System.Reflection;

namespace ManagedWebEngine.Contracts.Tests;

internal static class ContractAssemblies
{
    /// <summary>Dom, every *.Abstractions and Host.Abstractions: the public contract surface.</summary>
    public static readonly Assembly[] All =
    [
        typeof(ManagedWebEngine.Dom.Node).Assembly,
        typeof(ManagedWebEngine.Net.IHttpTransport).Assembly,
        typeof(ManagedWebEngine.Html.IHtmlParser).Assembly,
        typeof(ManagedWebEngine.Css.ICssParser).Assembly,
        typeof(ManagedWebEngine.Text.ITextShaper).Assembly,
        typeof(ManagedWebEngine.Images.IImageDecoder).Assembly,
        typeof(ManagedWebEngine.Paint.IPaintBackend).Assembly,
        typeof(ManagedWebEngine.Layout.ILayoutEngine).Assembly,
        typeof(ManagedWebEngine.Host.IEngineConnection).Assembly,
        typeof(ManagedWebEngine.Script.IScriptEngine).Assembly,
        typeof(ManagedWebEngine.Sandbox.IProcessSandbox).Assembly,
        typeof(ManagedWebEngine.UrlCheck.IUrlCheck).Assembly,
        typeof(ManagedWebEngine.Gpu.IGpu).Assembly,
        typeof(ManagedWebEngine.WebApi.IStorageBackend).Assembly,
        typeof(ManagedWebEngine.Media.IMediaBackend).Assembly,
        typeof(ManagedWebEngine.Wasm.IWasmEngine).Assembly,
        typeof(ManagedWebEngine.Drm.IKeySystem).Assembly,
        typeof(ManagedWebEngine.Auth.IAuthenticator).Assembly,
        typeof(ManagedWebEngine.WebAudio.IWebAudioEngine).Assembly,
    ];

    /// <summary>The implementations: their public surface follows the same rule (no third-party type).</summary>
    public static readonly Assembly[] Implementations =
    [
        typeof(ManagedWebEngine.Html.AngleSharp.AngleSharpHtmlParser).Assembly,
        typeof(ManagedWebEngine.Css.AngleSharp.AngleSharpCssParser).Assembly,
        typeof(ManagedWebEngine.Net.Cookies.InMemoryCookieStore).Assembly,
        typeof(ManagedWebEngine.Net.Cache.MemoryHttpCache).Assembly,
        typeof(ManagedWebEngine.Script.Jint.JintScriptEngine).Assembly,
        typeof(ManagedWebEngine.Ipc.IpcEngineConnection).Assembly,
        typeof(ManagedWebEngine.Gpu.WebGpu.WgpuGpu).Assembly,
        typeof(ManagedWebEngine.Gpu.WebGl.WebGlBackend).Assembly,
        typeof(ManagedWebEngine.WebAudio.ManagedWebAudioEngine).Assembly,
        typeof(ManagedWebEngine.WebApi.Storage.MemoryStorageBackend).Assembly,
        typeof(ManagedWebEngine.Wasm.Compiler.WasmCompilerEngine).Assembly,
        typeof(ManagedWebEngine.Drm.ClearKey.ClearKeySystem).Assembly,
        typeof(ManagedWebEngine.Host.WebViewCore).Assembly,
        typeof(ManagedWebEngine.Auth.Windows.WindowsAuthenticator).Assembly,
        typeof(ManagedWebEngine.Host.Skia.WebViewSkiaPainter).Assembly,
        typeof(ManagedWebEngine.Host.DevTools.DevToolsInspector).Assembly,
    ];

    public static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ManagedWebEngine.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("ManagedWebEngine.slnx not found above the test output folder.");
    }
}
