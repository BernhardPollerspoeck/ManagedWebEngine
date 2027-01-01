using System.Xml.Linq;

namespace ManagedWebEngine.Contracts.Tests;

/// <summary>The project dependency graph and its rules (design section 6), read from the project files.</summary>
public sealed class DependencyRuleTests
{
    // Section 6: the exact references of Dom and every abstraction project.
    private static readonly Dictionary<string, string[]> ContractGraph = new()
    {
        ["ManagedWebEngine.Dom"] = [],
        ["ManagedWebEngine.Net.Abstractions"] = ["ManagedWebEngine.Dom"],
        ["ManagedWebEngine.Html.Abstractions"] = ["ManagedWebEngine.Dom"],
        ["ManagedWebEngine.Css.Abstractions"] = ["ManagedWebEngine.Dom"],
        ["ManagedWebEngine.Text.Abstractions"] = ["ManagedWebEngine.Dom"],
        ["ManagedWebEngine.Images.Abstractions"] = ["ManagedWebEngine.Dom"],
        ["ManagedWebEngine.Paint.Abstractions"] =
            ["ManagedWebEngine.Dom", "ManagedWebEngine.Text.Abstractions", "ManagedWebEngine.Images.Abstractions"],
        ["ManagedWebEngine.Layout.Abstractions"] =
        [
            "ManagedWebEngine.Dom", "ManagedWebEngine.Css.Abstractions", "ManagedWebEngine.Text.Abstractions",
            "ManagedWebEngine.Images.Abstractions", "ManagedWebEngine.Paint.Abstractions",
        ],
        ["ManagedWebEngine.Script.Abstractions"] =
        [
            "ManagedWebEngine.Dom", "ManagedWebEngine.Paint.Abstractions", "ManagedWebEngine.WebApi.Abstractions", "ManagedWebEngine.Gpu.Abstractions",
            // #1510: the Web Audio bindings drive the graph of the AudioContext the host keeps.
            "ManagedWebEngine.WebAudio.Abstractions",
            // #1253: the WebAssembly global passes through to the host's WebAssembly engine.
            "ManagedWebEngine.Wasm.Abstractions",
            // #1512: WebCodecs pass through to the media backend's codecs.
            "ManagedWebEngine.Media.Abstractions",
        ],
        // #1219, #1220: the GPU contracts (WebGPU, WebGL); the canvas contexts present into an image bitmap.
        ["ManagedWebEngine.Gpu.Abstractions"] = ["ManagedWebEngine.Dom", "ManagedWebEngine.Images.Abstractions"],
        ["ManagedWebEngine.Host.Abstractions"] = [],
        ["ManagedWebEngine.Sandbox.Abstractions"] = [],
        ["ManagedWebEngine.UrlCheck.Abstractions"] = [],
        ["ManagedWebEngine.WebApi.Abstractions"] = [],
        ["ManagedWebEngine.Media.Abstractions"] = [],
        // #1206: the key system contract of Encrypted Media Extensions, own types only.
        ["ManagedWebEngine.Drm.Abstractions"] = [],
        // #1250: the WebAssembly contract, own types only.
        ["ManagedWebEngine.Wasm.Abstractions"] = [],
        // #1386: the WebAuthn authenticator contract with its CBOR, own types only.
        ["ManagedWebEngine.Auth.Abstractions"] = [],
        // #1510: the Web Audio contract (graph, nodes, parameters, buffers), own types only.
        ["ManagedWebEngine.WebAudio.Abstractions"] = [],
    };

    // Section 6: the accessibility tree is a library of the engine (no contract of its own), used by Core.
    private const string Accessibility = "ManagedWebEngine.Accessibility";

    // Section 6 (#1191): the origin, same-site, referrer and CORS logic is a library of the engine too, used by Core.
    private const string Security = "ManagedWebEngine.Security";

    private static readonly Dictionary<string, Project> Projects = LoadProjects();

    [Fact]
    public void Dom_and_every_abstraction_project_exist_and_reference_exactly_the_designed_projects()
    {
        foreach (var (name, expected) in ContractGraph)
        {
            Assert.True(Projects.TryGetValue(name, out var project), $"{name} is missing");
            Assert.Equal(expected.Order(), project.ProjectReferences.Order());
        }
    }

    [Fact]
    public void Dom_and_abstraction_projects_reference_no_package()
    {
        var offenders = Projects.Values
            .Where(p => p.Name == "ManagedWebEngine.Dom" || p.Name.EndsWith(".Abstractions", StringComparison.Ordinal))
            .Where(p => p.PackageReferences.Count > 0)
            .Select(p => $"{p.Name}: {string.Join(", ", p.PackageReferences)}");

        Assert.Empty(offenders);
    }

    [Fact]
    public void Core_references_only_dom_abstractions_and_the_accessibility_and_security_libraries()
    {
        var core = Projects["ManagedWebEngine.Core"];

        Assert.Empty(core.PackageReferences);
        Assert.All(core.ProjectReferences, name => Assert.True(IsContract(name) || name == Accessibility || name == Security, name));
        Assert.Contains(Security, core.ProjectReferences);
    }

    [Fact]
    public void Security_references_exactly_dom_and_the_net_contract_and_no_package()
    {
        var security = Projects[Security];

        Assert.Empty(security.PackageReferences);
        Assert.Equal(["ManagedWebEngine.Dom", "ManagedWebEngine.Net.Abstractions"], security.ProjectReferences.Order());
    }

    [Fact]
    public void Accessibility_references_exactly_the_designed_projects_and_no_package()
    {
        var accessibility = Projects[Accessibility];

        Assert.Empty(accessibility.PackageReferences);
        Assert.Equal(
            ["ManagedWebEngine.Css.Abstractions", "ManagedWebEngine.Dom", "ManagedWebEngine.Host.Abstractions",
                "ManagedWebEngine.Layout.Abstractions"],
            accessibility.ProjectReferences.Order());
    }

    [Fact]
    public void Ipc_references_only_the_host_net_sandbox_url_check_and_web_api_contracts_the_linux_sandbox_and_no_package_and_the_renderer_is_a_composition_root()
    {
        var ipc = Projects["ManagedWebEngine.Ipc"];
        var renderer = Projects["ManagedWebEngine.Renderer"];

        Assert.Equal(
            ["ManagedWebEngine.Gpu.Abstractions", "ManagedWebEngine.Host.Abstractions", "ManagedWebEngine.Images.Abstractions",
                "ManagedWebEngine.Media.Abstractions", "ManagedWebEngine.Net.Abstractions", "ManagedWebEngine.Sandbox.Abstractions",
                "ManagedWebEngine.Sandbox.Linux", "ManagedWebEngine.UrlCheck.Abstractions",
                // The renderers' localStorage and IndexedDB through the network process (#1565).
                "ManagedWebEngine.WebApi.Abstractions"],
            ipc.ProjectReferences.Order());
        Assert.Empty(ipc.PackageReferences);
        Assert.False(ipc.IsHost);
        Assert.True(renderer.IsHost);
        Assert.Contains("ManagedWebEngine.Ipc", renderer.ProjectReferences);
        Assert.Contains("ManagedWebEngine.Core", renderer.ProjectReferences);
    }

    [Fact]
    public void The_renderer_has_no_network_implementation_and_the_network_program_is_a_composition_root_of_the_net_and_storage_implementations()
    {
        var renderer = Projects["ManagedWebEngine.Renderer"];
        var network = Projects["ManagedWebEngine.Network"];

        Assert.DoesNotContain(renderer.ProjectReferences, name => name.StartsWith("ManagedWebEngine.Net.", StringComparison.Ordinal)
            && !IsContract(name));
        Assert.True(network.IsHost);
        Assert.Empty(network.PackageReferences);
        Assert.Equal(
            ["ManagedWebEngine.Ipc", "ManagedWebEngine.Net.Abstractions", "ManagedWebEngine.Net.Cache", "ManagedWebEngine.Net.Cookies",
                "ManagedWebEngine.Net.HttpClient",
                // The renderers' localStorage and IndexedDB, kept by the network process (#1565).
                "ManagedWebEngine.WebApi.Storage"],
            network.ProjectReferences.Order());
    }

    [Fact]
    public void Implementations_reference_only_dom_and_abstractions()
    {
        var implementations = Projects.Values.Where(p => !IsContract(p.Name) && p.Name != "ManagedWebEngine.Core" && !p.IsHost);

        Assert.All(implementations, project =>
            Assert.All(project.ProjectReferences, name => Assert.True(IsContract(name) || IsSandboxOfIpc(project.Name, name) || IsFido2OfHostCore(project.Name, name)
                || IsParserOfOwnEngine(project.Name, name) || IsSharedBindingsOfAnEngine(project.Name, name), $"{project.Name} -> {name}")));
    }

    [Fact]
    public void The_webgpu_implementation_references_the_gpu_and_image_contracts_and_only_the_silk_net_webgpu_packages()
    {
        var webGpu = Projects["ManagedWebEngine.Gpu.WebGpu"];

        Assert.Equal(["ManagedWebEngine.Gpu.Abstractions", "ManagedWebEngine.Images.Abstractions"], webGpu.ProjectReferences.Order());
        Assert.Equal(["Silk.NET.WebGPU", "Silk.NET.WebGPU.Extensions.WGPU", "Silk.NET.WebGPU.Native.WGPU"], webGpu.PackageReferences.Order());
    }

    [Fact]
    public void The_web_host_references_only_host_abstractions_and_the_headless_host_and_no_package()
    {
        var web = Projects["ManagedWebEngine.Host.Web"];

        Assert.True(web.IsHost);
        Assert.Equal(["ManagedWebEngine.Host.Abstractions", "ManagedWebEngine.Host.Headless"], web.ProjectReferences.Order());
        Assert.Empty(web.PackageReferences);
    }

    // Section 6: the Avalonia controls carry no engine: Host.Abstractions and Avalonia only; the web view also names the URL
    // check contract, which its UrlCheck property hands to the host's composition root (#1194), and the host core it wraps (#1261).
    [Theory]
    [InlineData("ManagedWebEngine.Host.Avalonia",
        new[] { "ManagedWebEngine.Host.Abstractions", "ManagedWebEngine.Host.Core", "ManagedWebEngine.UrlCheck.Abstractions" })]
    [InlineData("ManagedWebEngine.Host.Avalonia.DevTools", new[] { "ManagedWebEngine.Host.Abstractions", "ManagedWebEngine.Host.DevTools.Core" })]
    public void Avalonia_controls_reference_only_host_abstractions_and_avalonia(string name, string[] references)
    {
        var project = Projects[name];

        Assert.Equal(references, project.ProjectReferences.Order());
        Assert.Equal(["Avalonia"], project.PackageReferences);
    }

    // #1264: the WinForms control carries no engine either: the host core it wraps, Host.Abstractions and the URL check
    // contract (its UrlCheck property, as the Avalonia web view); WinForms is part of the Windows desktop framework, no package.
    [Fact]
    public void The_winforms_control_references_only_the_host_core_and_contracts_and_no_package()
    {
        var project = Projects["ManagedWebEngine.Host.WinForms"];

        Assert.Equal(["ManagedWebEngine.Host.Abstractions", "ManagedWebEngine.Host.Core", "ManagedWebEngine.UrlCheck.Abstractions"],
            project.ProjectReferences.Order());
        Assert.Empty(project.PackageReferences);
    }

    // #1266: the WinForms inspector is a view over the DevTools core: Host.Abstractions and Host.DevTools.Core only, no package.
    [Fact]
    public void The_winforms_inspector_references_only_host_abstractions_and_the_devtools_core_and_no_package()
    {
        var project = Projects["ManagedWebEngine.Host.WinForms.DevTools"];

        Assert.Equal(["ManagedWebEngine.Host.Abstractions", "ManagedWebEngine.Host.DevTools.Core"], project.ProjectReferences.Order());
        Assert.Empty(project.PackageReferences);
    }

    // #1387: the Windows authenticator binds webauthn.dll with its own P/Invoke: the authenticator contract only, no package.
    [Fact]
    public void The_windows_authenticator_references_only_the_authenticator_contract_and_no_package()
    {
        var project = Projects["ManagedWebEngine.Auth.Windows"];

        Assert.Equal(["ManagedWebEngine.Auth.Abstractions"], project.ProjectReferences);
        Assert.Empty(project.PackageReferences);
    }

    // #1261: the host core is framework-neutral (Host.Abstractions only, no UI framework, and since #1386 the authenticator
    // contract of WebViewCore.Authenticator, since #1387 its Windows default on webauthn.dll, and since #1388 the libfido2
    // authenticator, its default on Linux); its only package is the D-Bus client of the Linux print dialog (#1304:
    // Tmds.DBus.Protocol, as the ticket names it). The raw Skia host adds only SkiaSharp.
    [Fact]
    public void The_host_core_references_only_host_abstractions_and_the_dbus_client_and_the_skia_host_only_the_core_and_skiasharp()
    {
        var core = Projects["ManagedWebEngine.Host.Core"];
        var skia = Projects["ManagedWebEngine.Host.Skia"];

        Assert.Equal(["ManagedWebEngine.Auth.Abstractions", "ManagedWebEngine.Auth.Fido2", "ManagedWebEngine.Auth.Windows",
            "ManagedWebEngine.Host.Abstractions"],
            core.ProjectReferences.Order());
        Assert.Equal(["Tmds.DBus.Protocol"], core.PackageReferences);
        Assert.Equal(["ManagedWebEngine.Host.Abstractions", "ManagedWebEngine.Host.Core"], skia.ProjectReferences.Order());
        Assert.All(skia.PackageReferences, name => Assert.StartsWith("SkiaSharp", name, StringComparison.Ordinal));
    }

    // #1263: the WPF web view is a thin wrapper of the host core: Host.Abstractions and Host.Core only, no package (WPF is part
    // of the Windows desktop framework, not a package).
    [Fact]
    public void The_wpf_control_references_only_host_abstractions_and_the_host_core_and_no_package()
    {
        var wpf = Projects["ManagedWebEngine.Host.Wpf"];

        Assert.Equal(["ManagedWebEngine.Host.Abstractions", "ManagedWebEngine.Host.Core"], wpf.ProjectReferences.Order());
        Assert.Empty(wpf.PackageReferences);
    }

    // #1262: the inspector's logic is framework-neutral, so Avalonia, WPF and WinForms views share it: Host.Abstractions only.
    [Fact]
    public void The_devtools_core_references_only_host_abstractions_and_no_package()
    {
        var core = Projects["ManagedWebEngine.Host.DevTools.Core"];

        Assert.Equal(["ManagedWebEngine.Host.Abstractions"], core.ProjectReferences);
        Assert.Empty(core.PackageReferences);
    }

    // Section 6 (#1217): the process boundary starts the renderer in the platform's sandbox, so Ipc names it.
    private static bool IsSandboxOfIpc(string project, string reference) =>
        project == "ManagedWebEngine.Ipc" && reference == "ManagedWebEngine.Sandbox.Linux";

    // #1388: the host core's default authenticator on Linux is the libfido2 one.
    private static bool IsFido2OfHostCore(string project, string reference) =>
        project == "ManagedWebEngine.Host.Core" && reference == "ManagedWebEngine.Auth.Fido2";

    // #1391: the own JavaScript engine compiles the own parser's AST, its only reference besides the script contract.
    private static bool IsParserOfOwnEngine(string project, string reference) =>
        project == "ManagedWebEngine.Script.IL" && reference == "ManagedWebEngine.Script.Parser";

    // #1473: the engine-neutral part of the DOM and web API bindings (contracts.md 9.102), which both script engines call.
    private const string SharedBindings = "ManagedWebEngine.Script.Bindings";

    private static bool IsSharedBindingsOfAnEngine(string project, string reference) =>
        project is "ManagedWebEngine.Script.IL" or "ManagedWebEngine.Script.Jint" && reference == SharedBindings;

    [Fact]
    public void The_own_javascript_engine_references_only_the_script_contract_the_parser_and_the_shared_bindings()
    {
        var own = Projects["ManagedWebEngine.Script.IL"];
        Assert.Equal(["ManagedWebEngine.Script.Abstractions", SharedBindings, "ManagedWebEngine.Script.Parser"], own.ProjectReferences.Order());
        Assert.Empty(own.PackageReferences);
        // #1473: only composition roots choose it (the script engine option); the default engine since #1498, Jint stays selectable.
        Assert.All(Projects.Values.Where(p => p.ProjectReferences.Contains("ManagedWebEngine.Script.IL")), p => Assert.True(p.IsHost, p.Name));
    }

    [Fact]
    public void The_shared_bindings_reference_only_dom_and_no_package()
    {
        var shared = Projects[SharedBindings];

        Assert.Equal(["ManagedWebEngine.Dom"], shared.ProjectReferences);
        Assert.Empty(shared.PackageReferences);
    }

    [Fact]
    public void Web_api_storage_references_only_the_web_api_contract_and_no_package()
    {
        var storage = Projects["ManagedWebEngine.WebApi.Storage"];

        Assert.Equal(["ManagedWebEngine.WebApi.Abstractions"], storage.ProjectReferences);
        Assert.Empty(storage.PackageReferences);
    }

    [Fact]
    public void Clear_key_references_only_the_key_system_contract_and_no_package()
    {
        var clearKey = Projects["ManagedWebEngine.Drm.ClearKey"];

        Assert.Equal(["ManagedWebEngine.Drm.Abstractions"], clearKey.ProjectReferences);
        Assert.Empty(clearKey.PackageReferences);
    }

    [Fact]
    public void The_webassembly_compiler_references_only_the_webassembly_contract_and_no_package()
    {
        var compiler = Projects["ManagedWebEngine.Wasm.Compiler"];

        Assert.Equal(["ManagedWebEngine.Wasm.Abstractions"], compiler.ProjectReferences);
        Assert.Empty(compiler.PackageReferences);
    }

    [Fact]
    public void The_linux_sandbox_references_only_the_sandbox_contract_and_no_package()
    {
        var sandbox = Projects["ManagedWebEngine.Sandbox.Linux"];

        Assert.Equal(["ManagedWebEngine.Sandbox.Abstractions"], sandbox.ProjectReferences);
        Assert.Empty(sandbox.PackageReferences);
    }

    private static bool IsContract(string name) =>
        name == "ManagedWebEngine.Dom" || name.EndsWith(".Abstractions", StringComparison.Ordinal);

    private static Dictionary<string, Project> LoadProjects()
    {
        var src = Path.Combine(ContractAssemblies.RepositoryRoot(), "src");
        return Directory.EnumerateFiles(src, "*.csproj", SearchOption.AllDirectories)
            .Select(Project.Load)
            .ToDictionary(p => p.Name);
    }

    private sealed record Project(string Name, bool IsHost, IReadOnlyList<string> ProjectReferences, IReadOnlyList<string> PackageReferences)
    {
        public static Project Load(string path)
        {
            var xml = XDocument.Load(path);
            var projectReferences = xml.Descendants("ProjectReference")
                .Select(e => Path.GetFileNameWithoutExtension(e.Attribute("Include")!.Value.Replace('\\', '/')))
                .ToList();
            var packageReferences = xml.Descendants("PackageReference").Select(e => e.Attribute("Include")!.Value).ToList();
            // Hosts, tools (the MCP server), the renderer, the network program, the GPU program (#1222) and the media program
            // (#1486) are composition roots: they may name implementations. So may the runtime package, whose dependencies are the
            // libraries of those programs (#1480).
            var isHost = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(path))) is "Hosts" or "Tooling"
                || Path.GetFileNameWithoutExtension(path) is "ManagedWebEngine.Renderer" or "ManagedWebEngine.Network"
                    or "ManagedWebEngine.GpuProcess" or "ManagedWebEngine.MediaProcess" or "ManagedWebEngine.Sandbox.Linux.Launcher"
                    or "ManagedWebEngine.Runtime";
            return new Project(Path.GetFileNameWithoutExtension(path), isHost, projectReferences, packageReferences);
        }
    }
}
