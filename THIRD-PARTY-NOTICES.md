# Third-party notices

ManagedWebEngine is MIT licensed (see `LICENSE`). It builds on the third-party components listed here. This file is
packed into every NuGet package built by `dotnet pack`.

The licences were read from each package's nuspec in the NuGet cache and compared with the licence file in the
package's own source repository (the "Source" column), as CLAUDE.md requires. The allowed licences are MIT, BSD
(2-clause, 3-clause) and Apache-2.0; the one exception is MS-PL for `Svg.Custom` (approved in #1156).
`tests/ManagedWebEngine.Contracts.Tests/ThirdPartyNoticesTests.cs` fails when a package of `Directory.Packages.props`
or a package of the restored `src` projects (direct or transitive, from `project.assets.json`) has no row in the first
table below, when its version differs, or when a licence is outside the allowed list. When you add or
update a package, add or update its row here in the same change.

## Shipped NuGet packages

Direct and transitive packages of the projects under `src/`, including the demo host and the MCP server (both are not
packed, but shipped as apps) and the native assets of every platform. A package that two projects resolve in two
versions lists both.

| Package | Version | Licence | Source | Copyright |
| --- | --- | --- | --- | --- |
| `Acornima` | 1.6.2 | BSD-3-Clause | https://github.com/adams85/acornima | Adam Simon |
| `AngleSharp` | 1.11.0 | MIT | https://github.com/AngleSharp/AngleSharp | Copyright 2013-2026, AngleSharp. |
| `AngleSharp.Css` | 1.6.0 | MIT | https://github.com/AngleSharp/AngleSharp.Css | Copyright (c) 2013 - 2026 AngleSharp |
| `Avalonia` | 12.1.3 | MIT | https://github.com/AvaloniaUI/Avalonia | Copyright 2013-2026 © The AvaloniaUI Project |
| `Avalonia.Angle.Windows.Natives` | 2.1.27548.20260419 | BSD-3-Clause | https://github.com/AvaloniaUI/angle | Copyright 2018 The ANGLE Project Authors |
| `Avalonia.BuildServices` | 11.3.2 | MIT | https://github.com/AvaloniaUI/Avalonia.BuildServices | Copyright 2023-2025 © The AvaloniaUI Project |
| `Avalonia.Desktop` | 12.1.3 | MIT | https://github.com/AvaloniaUI/Avalonia | Copyright 2013-2026 © The AvaloniaUI Project |
| `Avalonia.FreeDesktop` | 12.1.3 | MIT | https://github.com/AvaloniaUI/Avalonia | Copyright 2013-2026 © The AvaloniaUI Project |
| `Avalonia.FreeDesktop.AtSpi` | 12.1.3 | MIT | https://github.com/AvaloniaUI/Avalonia | Copyright 2013-2026 © The AvaloniaUI Project |
| `Avalonia.HarfBuzz` | 12.1.3 | MIT | https://github.com/AvaloniaUI/Avalonia | Copyright 2013-2026 © The AvaloniaUI Project |
| `Avalonia.Native` | 12.1.3 | MIT | https://github.com/AvaloniaUI/Avalonia | Copyright 2013-2026 © The AvaloniaUI Project |
| `Avalonia.Remote.Protocol` | 12.1.3 | MIT | https://github.com/AvaloniaUI/Avalonia | Copyright 2013-2026 © The AvaloniaUI Project |
| `Avalonia.Skia` | 12.1.3 | MIT | https://github.com/AvaloniaUI/Avalonia | Copyright 2013-2026 © The AvaloniaUI Project |
| `Avalonia.Themes.Fluent` | 12.1.3 | MIT | https://github.com/AvaloniaUI/Avalonia | Copyright 2013-2026 © The AvaloniaUI Project |
| `Avalonia.Win32` | 12.1.3 | MIT | https://github.com/AvaloniaUI/Avalonia | Copyright 2013-2026 © The AvaloniaUI Project |
| `Avalonia.X11` | 12.1.3 | MIT | https://github.com/AvaloniaUI/Avalonia | Copyright 2013-2026 © The AvaloniaUI Project |
| `CodeBrix.Audio.Core.MitLicenseForever` | 1.0.271.1165 | MIT | https://github.com/ellisnet/CodeBrix.Audio | Copyright (c) 2026 Jeremy Ellis and contributors. Resolved as a dependency of the dav1d package only; none of its assets is used (#1303). |
| `CodeBrix.VideoPlayback.Dav1d.BsdLicenseForever` | 1.0.271.1206 | BSD-2-Clause | https://github.com/ellisnet/CodeBrix.VideoPlayback.Dav1d | Copyright (c) 2026 Jeremy Ellis and contributors. Only its native dav1d libraries are used (AVIF, #1303; see dav1d below). |
| `CodeBrix.VideoPlayback.MitLicenseForever` | 1.0.271.1195 | MIT | https://github.com/ellisnet/CodeBrix.VideoPlayback | Copyright (c) 2026 Jeremy Ellis and contributors. Resolved as a dependency of the dav1d package only; none of its assets is used (#1303). |
| `ExCSS` | 4.3.1 | MIT | https://github.com/TylerBrinks/ExCSS | Copyright (c) 2024 Tyler Brinks |
| `HarfBuzzSharp` | 8.3.1.5, 8.3.1.3 | MIT | https://github.com/mono/SkiaSharp | © Microsoft Corporation. All rights reserved. |
| `HarfBuzzSharp.NativeAssets.Linux` | 8.3.1.5, 8.3.1.3 | MIT | https://github.com/mono/SkiaSharp | © Microsoft Corporation. All rights reserved. |
| `HarfBuzzSharp.NativeAssets.macOS` | 8.3.1.5, 8.3.1.3 | MIT | https://github.com/mono/SkiaSharp | © Microsoft Corporation. All rights reserved. |
| `HarfBuzzSharp.NativeAssets.WebAssembly` | 8.3.1.3 | MIT | https://github.com/mono/SkiaSharp | © Microsoft Corporation. All rights reserved. |
| `HarfBuzzSharp.NativeAssets.Win32` | 8.3.1.5, 8.3.1.3 | MIT | https://github.com/mono/SkiaSharp | © Microsoft Corporation. All rights reserved. |
| `Jint` | 4.11.0 | BSD-2-Clause | https://github.com/sebastienros/jint | Sebastien Ros |
| `MicroCom.Runtime` | 0.11.6 | MIT | https://github.com/kekekeks/MicroCom | Copyright 2021 © Nikita Tsukanov |
| `Microsoft.DotNet.PlatformAbstractions` | 3.1.6 | MIT | https://github.com/dotnet/core-setup | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.AI.Abstractions` | 10.11.0 | MIT | https://github.com/dotnet/extensions | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.Configuration` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.Configuration.Binder` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.Configuration.CommandLine` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.Configuration.EnvironmentVariables` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.Configuration.FileExtensions` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.Configuration.Json` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.Configuration.UserSecrets` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.DependencyInjection` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.DependencyModel` | 9.0.9 | MIT | https://github.com/dotnet/runtime | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.Diagnostics` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.FileProviders.Physical` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.FileSystemGlobbing` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.Hosting` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.Logging` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.Logging.Configuration` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.Logging.Console` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.Logging.Debug` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.Logging.EventLog` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.Logging.EventSource` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Extensions.Options.ConfigurationExtensions` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `ModelContextProtocol` | 2.4.0 | Apache-2.0 | https://github.com/modelcontextprotocol/csharp-sdk | © Model Context Protocol a Series of LF Projects, LLC. |
| `ModelContextProtocol.Core` | 2.4.0 | Apache-2.0 | https://github.com/modelcontextprotocol/csharp-sdk | © Model Context Protocol a Series of LF Projects, LLC. |
| `ShimSkiaSharp` | 5.1.1 | MIT | https://github.com/wieslawsoltes/Svg.Skia | Copyright © Wiesław Šoltés 2026 |
| `Silk.NET.Core` | 2.23.0 | MIT | https://github.com/dotnet/Silk.NET | Copyright (c) 2019-2020 Ultz Limited; Copyright (c) 2021- .NET Foundation and Contributors |
| `Silk.NET.WebGPU` | 2.23.0 | MIT | https://github.com/dotnet/Silk.NET | Copyright (c) 2019-2020 Ultz Limited; Copyright (c) 2021- .NET Foundation and Contributors |
| `Silk.NET.WebGPU.Extensions.WGPU` | 2.23.0 | MIT | https://github.com/dotnet/Silk.NET | Copyright (c) 2019-2020 Ultz Limited; Copyright (c) 2021- .NET Foundation and Contributors |
| `Silk.NET.WebGPU.Native.WGPU` | 2.23.0 | MIT | https://github.com/dotnet/Silk.NET | Copyright (c) 2019-2020 Ultz Limited; Copyright (c) 2021- .NET Foundation and Contributors |
| `SkiaSharp` | 3.119.4 | MIT | https://github.com/mono/SkiaSharp | © Microsoft Corporation. All rights reserved. |
| `SkiaSharp.NativeAssets.Linux` | 3.119.4 | MIT | https://github.com/mono/SkiaSharp | © Microsoft Corporation. All rights reserved. |
| `SkiaSharp.NativeAssets.Linux.NoDependencies` | 3.119.4 | MIT | https://github.com/mono/SkiaSharp | © Microsoft Corporation. All rights reserved. |
| `SkiaSharp.NativeAssets.macOS` | 3.119.4 | MIT | https://github.com/mono/SkiaSharp | © Microsoft Corporation. All rights reserved. |
| `SkiaSharp.NativeAssets.WebAssembly` | 3.119.4 | MIT | https://github.com/mono/SkiaSharp | © Microsoft Corporation. All rights reserved. |
| `SkiaSharp.NativeAssets.Win32` | 3.119.4 | MIT | https://github.com/mono/SkiaSharp | © Microsoft Corporation. All rights reserved. |
| `Svg.Animation` | 5.1.1 | MIT | https://github.com/wieslawsoltes/Svg.Skia | Copyright © Wiesław Šoltés 2026 |
| `Svg.Custom` | 5.1.1 | MS-PL | https://github.com/wieslawsoltes/Svg.Skia | Copyright © Wiesław Šoltés 2026 |
| `Svg.Model` | 5.1.1 | MIT | https://github.com/wieslawsoltes/Svg.Skia | Copyright © Wiesław Šoltés 2026 |
| `Svg.SceneGraph` | 5.1.1 | MIT | https://github.com/wieslawsoltes/Svg.Skia | Copyright © Wiesław Šoltés 2026 |
| `Svg.Skia` | 5.1.1 | MIT | https://github.com/wieslawsoltes/Svg.Skia | Copyright © Wiesław Šoltés 2026 |
| `System.Diagnostics.EventLog` | 11.0.0 | MIT | https://github.com/dotnet/dotnet | © Microsoft Corporation. All rights reserved. |
| `Tmds.DBus.Protocol` | 0.94.1 | MIT | https://github.com/tmds/Tmds.DBus | Copyright 2006 Alp Toker, 2010 other contributors (repository COPYING); nuspec: Tom Deseyn |

Notes on single rows:

- `Svg.Custom` is the SVG parser under Svg.Skia, a fork of [SVG.NET](https://github.com/wieslawsoltes/SVG) (licence
  file `license.txt`, MS-PL). It is the only MS-PL component.
- `ModelContextProtocol` and `ModelContextProtocol.Core`: the repository's `LICENSE` says the project moves from MIT
  to Apache-2.0; contributions without relicensing consent stay MIT. Both licences are on the allowed list.
- `Avalonia.Angle.Windows.Natives`: the package carries ANGLE's BSD-3-Clause text in its `LICENSE` file (the nuspec
  only points at that file; GitHub does not detect an SPDX id for it).
  Since #1220 `ManagedWebEngine.Gpu.WebGl` references it directly: its `av_libglesv2.dll` is the EGL and GLES of
  WebGL on Windows (same version as Avalonia.Desktop's dependency).
- `Microsoft.Extensions.*` and `System.Diagnostics.EventLog` are built from the `dotnet/dotnet` repository
  (MIT, `LICENSE.TXT`); their packages carry their own `THIRD-PARTY-NOTICES.TXT`.

## Components inside the packages that are not NuGet packages

| Component | Licence | Source | Copyright / note |
| --- | --- | --- | --- |
| Noto Sans (Regular, Bold), Noto Sans Mono (Regular), Noto Sans Hebrew, Noto Sans Arabic: embedded fonts of `ManagedWebEngine.Text.HarfBuzz` | OFL-1.1 | https://github.com/notofonts/latin-greek-cyrillic, https://github.com/notofonts/hebrew, https://github.com/notofonts/arabic | Copyright 2015-2020 Google LLC; Copyright 2022-2024 The Noto Project Authors. The Latin faces are subsets. Licence text: `src/Rendering/ManagedWebEngine.Text.HarfBuzz/Fonts/OFL.txt`, packed into the package under `fonts/`. |
| Unicode Character Database 16.0.0 data (bidi classes and brackets) in `BidiData.Generated.cs` of `ManagedWebEngine.Text.Unicode` | Unicode-3.0 | https://www.unicode.org/Public/16.0.0/ucd/ | Copyright 1991-2024 Unicode, Inc. https://www.unicode.org/license.txt |
| Unicode Character Database and Unicode emoji data 17.0.0 (General_Category, Script, Script_Extensions, the binary properties and the emoji sequences of RegExp's `\p{..}`) in `UnicodeProperties.Generated.cs` of `ManagedWebEngine.Script.IL` | Unicode-3.0 | https://www.unicode.org/Public/17.0.0/ | Copyright 1991-2025 Unicode, Inc. https://www.unicode.org/license.txt |
| Unicode CLDR locale data, small hand-copied excerpts in the Intl tables of `ManagedWebEngine.Script.IL` (`Builtins/Intl/IntlTables.cs`: plural rules, relative time, list patterns, likely subtags, region data; `Builtins/Intl/IntlNumberFormat.cs` (#1604): unit patterns, compact notation, currency symbols, the accounting pattern, approximately signs and range separators of de, ja, ko, zh-Hant and en-IN) | Unicode-3.0 | https://cldr.unicode.org | Copyright 1991-2025 Unicode, Inc. https://www.unicode.org/license.txt |
| wgpu-native (`libwgpu_native.so`, `wgpu_native.dll`) inside `Silk.NET.WebGPU.Native.WGPU`, the WebGPU implementation of `ManagedWebEngine.Gpu.WebGpu` (#1219) | MIT OR Apache-2.0 | https://github.com/gfx-rs/wgpu-native | Copyright (c) 2021 The gfx-rs developers; dual licensed (LICENSE.MIT, LICENSE.APACHE), used under MIT. It is built from wgpu and naga (MIT OR Apache-2.0, https://github.com/gfx-rs/wgpu). |
| dav1d 1.5.4 (`libdav1d.so`, `dav1d.dll`; git `1.5.4-1-g52b9d3d3`, API 7) inside `CodeBrix.VideoPlayback.Dav1d.BsdLicenseForever`, the AV1 decoder of AVIF images in `ManagedWebEngine.Images.Skia` (#1303) | BSD-2-Clause | https://code.videolan.org/videolan/dav1d | Copyright © 2018-2025, VideoLAN and dav1d authors. Built by the package's author from the unmodified upstream source; licence text: `runtimes/<rid>/native/LICENSE-Dav1d.txt` in the package, copied next to the library. Called through own P/Invoke. |
| Mesa's EGL and GLES (`libEGL.so.1`, `libGLESv2.so.2`, llvmpipe) for WebGL on Linux (#1220) | MIT | https://gitlab.freedesktop.org/mesa/mesa | Not shipped: the system's libraries, loaded at run time by `ManagedWebEngine.Gpu.WebGl` through own P/Invoke where the machine has them; nothing of Mesa is in the repository or the packages. |
| HRTF responses (`Resources/Composite.wav`, embedded in `ManagedWebEngine.WebAudio`): the 240 averaged head-related impulse responses (24 azimuths times 10 elevations, 256 frames per ear at 44.1 kHz) of the HRTF panner (#1573) | Public domain | https://chromium.googlesource.com/chromium/src/+/main/third_party/blink/renderer/platform/audio/resources/Composite.wav | Derived for WebKit by Chris Rogers by averaging impulse responses of the IRCAM Listen HRTF database and granted to the public domain (as Mozilla's copy, `dom/media/webaudio/blink/IRC_Composite_C_R0195-incl.cpp`, states); the file is Chromium's, unchanged. |
| Public suffix list of `ManagedWebEngine.Net.Cookies` | none | none | Own small hand-written list of common suffixes. It is not a copy of the Public Suffix List (MPL-2.0), so no notice is needed. |

### System libraries used but not shipped

`ManagedWebEngine.Media.GStreamer` (#1203) calls the system's GStreamer (libgstreamer-1.0, libgstapp-1.0) and its GLib and
GObject (LGPL-2.1-or-later, https://gstreamer.freedesktop.org) through its own P/Invoke declarations. They are loaded
dynamically from the operating system at run time, never shipped in a package, and no LGPL binding package is used; the
codec plugins are whatever the distribution installed.

`ManagedWebEngine.Auth.Fido2` (#1388) calls the system's libfido2 (`libfido2.so.1`, the distribution's libfido2-1;
BSD-2-Clause, https://github.com/Yubico/libfido2) through its own P/Invoke declarations, for USB FIDO2 security keys on
Linux. It is loaded dynamically at run time where the machine has it, never shipped in a package and not in the repository.

### Native libraries inside the SkiaSharp and HarfBuzzSharp native assets

`SkiaSharp.NativeAssets.*` and `HarfBuzzSharp.NativeAssets.*` are MIT (Microsoft), but their native binaries
(libSkiaSharp, libHarfBuzzSharp) are built from Skia, HarfBuzz and other libraries. The packages' own
`THIRD-PARTY-NOTICES.txt` lists them with their full licence texts (identical in both packages); the licence texts are
in the NuGet packages, which are restored with the SDK. The components named there and the licence each notice carries:
ANGLE (BSD-3-Clause), HarfBuzz ("Old MIT"), Skia (BSD-3-Clause), etc1 (Apache-2.0), gif (MPL-1.1 / GPL-2.0 / LGPL-2.1
tri-licence), libpng (libpng licence), DNG SDK (Adobe DNG SDK licence), expat (MIT), FreeType (FreeType Licence or
GPL-2.0), ICU (ICU licence), imgui (MIT), jsoncpp (MIT / public domain), libjpeg-turbo (BSD-3-Clause, IJG, zlib), libwebp
(BSD-3-Clause), libmicrohttpd (LGPL-2.1 or eCos), piex (Apache-2.0), SDL (zlib), sfntly (Apache-2.0), SPIR-V Headers
(MIT-style), SPIR-V Tools (Apache-2.0), zlib (zlib).
The gif, libmicrohttpd, DNG SDK and FreeType entries are outside the allowed list; see the pull request of #1190.

## Test-only packages

Used by the test projects and the benchmark program only; they are not part of any NuGet package or app.

| Package | Version | Licence | Source | Copyright |
| --- | --- | --- | --- | --- |
| `Avalonia.Fonts.Inter` | 12.1.3 | MIT | https://github.com/AvaloniaUI/Avalonia | Copyright 2013-2026 © The AvaloniaUI Project |
| `Avalonia.Headless` | 12.1.3 | MIT | https://github.com/AvaloniaUI/Avalonia | Copyright 2013-2026 © The AvaloniaUI Project |
| `BenchmarkDotNet` | 0.15.8 | MIT | https://github.com/dotnet/BenchmarkDotNet | .NET Foundation and contributors |
| `BenchmarkDotNet.Annotations` | 0.15.8 | MIT | https://github.com/dotnet/BenchmarkDotNet | .NET Foundation and contributors |
| `CommandLineParser` | 2.9.1 | MIT | https://github.com/commandlineparser/commandline | Copyright (c) 2005 - 2020 Giacomo Stelluti Scala & Contributors |
| `Gee.External.Capstone` | 2.3.0 | MIT | https://github.com/9ee1/Capstone.NET | Copyright (c) Ahmed Garhy |
| `Iced` | 1.21.0 | MIT | https://github.com/icedland/iced | Copyright (C) 2018-present iced project and contributors |
| `Microsoft.ApplicationInsights` | 2.23.0 | MIT | https://github.com/Microsoft/ApplicationInsights-dotnet | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Bcl.AsyncInterfaces` | 6.0.0 | MIT | https://github.com/dotnet/runtime | © Microsoft Corporation. All rights reserved. |
| `Microsoft.CodeAnalysis.Analyzers` | 3.11.0 | MIT | https://github.com/dotnet/roslyn-analyzers | © Microsoft Corporation. All rights reserved. |
| `Microsoft.CodeAnalysis.Common` | 4.14.0 | MIT | https://github.com/dotnet/roslyn | © Microsoft Corporation. All rights reserved. |
| `Microsoft.CodeAnalysis.CSharp` | 4.14.0 | MIT | https://github.com/dotnet/roslyn | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Diagnostics.NETCore.Client` | 0.2.510501 | MIT | https://github.com/dotnet/diagnostics | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Diagnostics.Runtime` | 3.1.512801 | MIT | https://github.com/Microsoft/clrmd | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Diagnostics.Tracing.TraceEvent` | 3.1.21 | MIT | https://github.com/Microsoft/perfview | © Microsoft Corporation. All rights reserved. |
| `Microsoft.DotNet.PlatformAbstractions` | 3.1.6 | MIT | https://github.com/dotnet/core-setup | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Playwright` | 1.64.1 | Apache-2.0 | https://github.com/microsoft/playwright-dotnet | Copyright (c) Microsoft Corporation |
| `Microsoft.Testing.Extensions.Telemetry` | 2.5.1 | MIT | https://github.com/microsoft/testfx | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Testing.Extensions.TrxReport.Abstractions` | 2.5.1 | MIT | https://github.com/microsoft/testfx | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Testing.Platform` | 2.5.1 | MIT | https://github.com/microsoft/testfx | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Testing.Platform.MSBuild` | 2.5.1 | MIT | https://github.com/microsoft/testfx | © Microsoft Corporation. All rights reserved. |
| `Microsoft.Win32.Registry` | 5.0.0 | MIT | https://github.com/dotnet/runtime | © Microsoft Corporation. All rights reserved. |
| `Perfolizer` | 0.6.1 | MIT | https://github.com/AndreyAkinshin/perfolizer | Copyright (C) 2020-2025 Andrey Akinshin |
| `Pragmastat` | 3.2.4 | MIT | https://github.com/AndreyAkinshin/pragmastat | Copyright (C) 2025 Andrey Akinshin |
| `System.CodeDom` | 9.0.5 | MIT | https://github.com/dotnet/runtime | © Microsoft Corporation. All rights reserved. |
| `System.Management` | 9.0.5 | MIT | https://github.com/dotnet/runtime | © Microsoft Corporation. All rights reserved. |
| `System.Security.AccessControl` | 6.0.1 | MIT | https://github.com/dotnet/runtime | © Microsoft Corporation. All rights reserved. |
| `xunit.analyzers` | 2.2.0 | Apache-2.0 | https://github.com/xunit/xunit.analyzers | Copyright (C) .NET Foundation |
| `xunit.v3.assert` | 4.0.2 | Apache-2.0 | https://github.com/xunit/xunit | Copyright (C) .NET Foundation |
| `xunit.v3.common` | 4.0.2 | Apache-2.0 | https://github.com/xunit/xunit | Copyright (C) .NET Foundation |
| `xunit.v3.core.mtp-v2` | 4.0.2 | Apache-2.0 | https://github.com/xunit/xunit | Copyright (C) .NET Foundation |
| `xunit.v3.extensibility.core` | 4.0.2 | Apache-2.0 | https://github.com/xunit/xunit | Copyright (C) .NET Foundation |
| `xunit.v3.mtp-v2` | 4.0.2 | Apache-2.0 | https://github.com/xunit/xunit | Copyright (C) .NET Foundation |
| `xunit.v3.runner.common` | 4.0.2 | Apache-2.0 | https://github.com/xunit/xunit | Copyright (C) .NET Foundation |
| `xunit.v3.runner.inproc.console` | 4.0.2 | Apache-2.0 | https://github.com/xunit/xunit | Copyright (C) .NET Foundation |

Notes on single rows:

- `Avalonia.Fonts.Inter`: the nuspec says MIT for the package code; the Inter font inside is SIL OFL 1.1.
- `Pragmastat`: its repository licenses the code MIT and the documentation content under a second licence; only the
  code is used.

## Vendored test data

Not part of any package. Only test fixtures.

| Data | Licence | Source | Copyright / note |
| --- | --- | --- | --- |
| The AVIF fixtures of #1303 in `tests/ManagedWebEngine.Contracts.Tests/Images/Fixtures/avif-*` and `tests/reference-pages/avif` | MIT (own images) | this repository | Own PNGs drawn by `tests/make-avif-fixtures.sh`, encoded with `avifenc` of the official libavif release v1.4.2 (BSD-2-Clause, https://github.com/AOMediaCodec/libavif), which the script downloads with a pinned SHA-256 into `artifacts/tools`; the tool is neither committed nor shipped. |
| `tests/data/html5lib-tests` (tree-construction `.dat` files) | MIT | https://github.com/html5lib/html5lib-tests | Licence text: `tests/data/html5lib-tests/LICENSE` |
| `tests/data/wasm-spec` (WebAssembly spec test suite `.wast` files) | Apache-2.0 | https://github.com/WebAssembly/testsuite | Copyright WebAssembly Community Group contributors. Licence text: `tests/data/wasm-spec/LICENSE` |
| `tests/data/wpt` (web-platform-tests reftests and their support files) | BSD-3-Clause | https://github.com/web-platform-tests/wpt | Copyright web-platform-tests contributors. Licence text: `tests/data/wpt/LICENSE.md`. The Ahem font is public domain. The canvas tests' fonts `fonts/CanvasTest*.ttf` and `fonts/mark-origin-y-test.ttf` are test fonts of the WPT repository (BSD-3-Clause); `fonts/Lato-Medium.ttf` is Lato by Łukasz Dziedzic, SIL Open Font License 1.1. `compression/third_party/pako/` is pako's inflate (MIT, Copyright (C) 2014-2017 by Vitaly Puzrin and Andrei Tuputcyn; licence text: `compression/third_party/pako/LICENSE`). `webrtc/third_party/sdp/` is sdp.js (MIT, Copyright (c) 2017 Philipp Hancke; licence text: `webrtc/third_party/sdp/LICENSE`). |
| `tests/data/acid/acid1` (Acid1: `test5526c.htm` and its reference rendering `sec5526c.gif` of the CSS1 Test Suite, unchanged) | W3C Document License | https://www.w3.org/Style/CSS/Test/CSS1/current/ | The CSS1 Test Suite of W3C, NIST and Case Western Reserve University has no licence statement of its own; documents on the W3C site are under the W3C Document License unless otherwise stated (https://www.w3.org/copyright/intellectual-rights/, licence text: https://www.w3.org/copyright/document-license-2023/). `reference.html` next to them is own (MIT). Source and notes: `tests/data/acid/acid1/README.md`. |
| `tests/data/speedometer` (Speedometer 3.1, the runner and the built default workloads) | BSD-2-Clause | https://github.com/WebKit/Speedometer | Copyright 2013-2024 Apple Inc., 2017-2024 Google Inc., 2022-2024 Mozilla Corporation, 2023-2024 Microsoft Corporation. Licence text: `tests/data/speedometer/LICENSE`; `perf.webkit.org` is part of it. |
| `tests/data/tinymce` (TinyMCE 6.8.5: the core, the silver theme, the dom model, the default icons, the lists and link plugins and the oxide skin) | MIT | https://www.tiny.cloud/ (npm `tinymce@6.8.5`) | Copyright (c) 2022 Ephox Corporation DBA Tiny Technologies, Inc. Licence text: `tests/data/tinymce/license.txt`. The editor page of the manual execCommand check (#1421). |
| The workload frameworks bundled in `tests/data/speedometer/resources` | MIT, BSD-3-Clause, ISC, Apache-2.0, 0BSD, CC-BY-4.0 | https://github.com/WebKit/Speedometer/tree/release/3.1/resources | MIT: TodoMVC, React, Redux, Backbone, Underscore, Angular, zone.js, Vue, jQuery, Preact, Svelte, Next.js, Nuxt, CodeMirror, TipTap, ProseMirror, Chart.js, react-stockcharts; BSD-3-Clause: Lit; ISC: Observable Plot, D3; Apache-2.0: RxJS; 0BSD: tslib; CC-BY-4.0: the TodoMVC style sheet `todomvc-app-css`. Their licence comments stay in the bundles. See `tests/data/speedometer/README.md`. |
| `tests/ManagedWebEngine.Text.Unicode.Tests/Fixtures` (`BidiTest.txt`, `BidiCharacterTest.txt`, `LineBreakTest-supported-classes.txt`) | Unicode-3.0 | https://www.unicode.org/Public/16.0.0/ucd/ | Copyright 1991-2024 Unicode, Inc. |
| Liberation Mono Regular in `tests/ManagedWebEngine.Paint.Skia.Tests/Fonts` and `tests/reference-pages/web-fonts` (there also as WOFF 1.0, as WOFF2 `LiberationMono-Regular.woff2`, and as the WOFF2 icon subset `LiberationMono-Icons.woff2`: every glyph but eight symbols emptied, its cmap reduced to those symbols at U+E000-E007; both WOFF2 files encoded with the WOFF2 encoder of `tests/ManagedWebEngine.Text.HarfBuzz.Tests`) | OFL-1.1 | https://github.com/liberationfonts/liberation-fonts | Copyright 2010 Google Corporation, Copyright 2012 Red Hat, Inc. Licence text: `LiberationMono-LICENSE.txt` next to the font. |
| Noto Sans JP Regular, a subset of the characters of the writing-modes reference page, in `tests/reference-pages/writing-modes` | OFL-1.1 | https://github.com/notofonts/noto-cjk | Copyright 2014-2021 Adobe (http://www.adobe.com/), with Reserved Font Name 'Source'. Licence text: `NotoSansJP-LICENSE.txt` next to the font. |
