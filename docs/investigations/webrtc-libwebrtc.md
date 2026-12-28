# WebRTC on a ready-made libwebrtc build with a C API (#1489)

Item 10 of the CEO: try libwebrtc beforehand in a process of its own behind a contract of its own, and write down build,
size, licences and the way to update on CVEs. Decision of 2026-12-21: way 1, only ready-made builds of third parties with a
C API; libwebrtc itself has only a C++ API, which .NET cannot call directly. Rules: no own C or C++ code and no C toolchain
in the build (CLAUDE.md; #1217), only permissive building blocks, no SIPSorcery.

**Result: no candidate qualifies.** Every libwebrtc build with a C ABI found is either not a general WebRTC API (LiveKit),
not under a permissive licence (Unity) or dead and Windows-only (Microsoft MixedReality-WebRTC). The current, maintained
prebuilt libwebrtc builds (webrtc-sdk, Shiguredo, crow-misia, LiveKit's static builds) all have a C++ API only, which needs
an own C shim, so own C++ code and a C++ toolchain. So there is no prototype (no `ManagedWebEngine.Rtc.Abstractions`, no
`ManagedWebEngine.RtcProcess`), no test and no new binary in `THIRD-PARTY-NOTICES.md`; the test of two local peers is left
out for that reason. What libdatachannel would give instead and what would remain to be built is in the last sections.

## How it was checked

- 2026-12-26, from the agent container (Linux x64). Repository facts (licence, archived, last push) and releases (tag,
  date, assets, sizes) from the GitHub API (`api.github.com/repos/<owner>/<repo>` and `/releases`), the npm registry for
  `@roamhq/wrtc`.
- The two candidates closest to a C API that ship a shared library were downloaded and inspected:
  `libwebrtc-linux-x64-release.zip` of webrtc-sdk/libwebrtc `libwebrtc.m150.7871.07` and `ffi-linux-x86_64.zip` of
  LiveKit's `livekit-ffi/v0.20.0`: exported symbols (`nm -D --defined-only`, `c++filt`), dependencies (`ldd`), the licence
  files they bring. Nothing of it is in the repository.
- For comparison, the newest libwebrtc milestone branch built by a third party at this date is m161
  (Shiguredo `m161.8219.0.0`, 2026-12-16); Playwright's Chromium of the tests is 156.

## Summary of the candidates

| Candidate | API from .NET | libwebrtc base, last release | linux-x64 / win-x64 / arm64 | Size (linux-x64) | Licence | Qualifies |
|---|---|---|---|---|---|---|
| LiveKit `livekit-ffi` | C ABI (4 functions, protobuf messages) | LiveKit build `webrtc-a6e4448` (2026-12-02); `livekit-ffi/v0.20.0`, 2026-12-21 | yes / yes / yes (Linux, Windows) | `liblivekit_ffi.so` 25.2 MB (zip 10.6 MB) | Apache-2.0, but contains FFmpeg (GPL/LGPL texts) | no: a LiveKit room client, not a WebRTC API |
| Unity `com.unity.webrtc` | C exports of its native plugin (P/Invoke from C#) | M116 (2023); `3.0.0-pre.8`, 2024-12-13 | yes / yes / no Linux arm64 | package 81 MB (all platforms) | Unity Companion License, only for Unity-dependent projects | no: licence not permissive, three years behind |
| Microsoft MixedReality-WebRTC | C API (`mrwebrtc`) plus C# library | M71 (2018); `v2.0.2`, 2020-09-30; archived 2022 | no / yes (Win32, UWP) / no | 24 MB release assets (Windows) | MIT | no: archived, Windows only, M71 |
| webrtc-sdk/libwebrtc (now `libwebrtc-wrapper`) | C++ only (77 exported C++ symbols) | m150; `libwebrtc.m150.7871.07`, 2026-10-24 | yes / yes / yes | `libwebrtc.so` 24.2 MB (zip 8.8 MB) | MIT wrapper, BSD-3 libwebrtc, more inside | no: C++ API |
| Shiguredo `webrtc-build` | C++ only (static `libwebrtc.a` and headers) | m161; `m161.8219.0.0`, 2026-12-16 | yes (Ubuntu) / yes / yes | 109 MB archive (Ubuntu 24.04 x86_64), 778 MB (Windows x86_64) | Apache-2.0 scripts, BSD-3 libwebrtc | no: C++ API |
| crow-misia `libwebrtc-bin` | C++ only (static) | 153 and 159; 2026-11-22 | yes / yes / Linux only | 69 MB archive (`libwebrtc-linux-x64.tar.xz`) | Apache-2.0 scripts, BSD-3 libwebrtc | no: C++ API |
| LiveKit `webrtc-sys` prebuilt | C++ only (static, for Rust's cxx) | `webrtc-a6e4448`, 2026-12-02 | yes / yes / yes | zip 148 MB | BSD-3 libwebrtc, more inside | no: C++ API |
| `webrtc-java` (devopvoid) | JNI, needs a JVM | branch-heads/8127 (M158); `v1.0.2`, 2026-11-27 | yes / yes / yes | from Maven | Apache-2.0 | no: bound to the JVM |
| `node-webrtc` / `@roamhq/wrtc` | Node-API addon, needs Node | old milestone; `@roamhq/wrtc` 0.10.0, 2026-03-10 | yes / yes / partly | from npm | BSD-2-Clause | no: bound to Node |

Sizes are in MB of 1,048,576 bytes; "zip" is the download, the library is the unpacked file.

## Candidates with a C ABI over libwebrtc

### LiveKit `livekit-ffi`

Source: https://github.com/livekit/rust-sdks (folder `livekit-ffi`, releases `livekit-ffi/v*`).

- **Version and upkeep:** `livekit-ffi/v0.20.0` of 2026-12-21, v0.19.0 of 2026-12-17, v0.18.0 of 2026-12-07; the repository
  was pushed on the day of this check. Very active. Its libwebrtc is LiveKit's own build `webrtc-a6e4448` (release of
  2026-12-02, pinned as `WEBRTC_TAG` in `webrtc-sys/build/src/lib.rs`); the tag names a commit of LiveKit's WebRTC fork,
  not a Chromium milestone, so the milestone is not stated by the vendor.
- **C API:** `livekit_ffi.h` declares `livekit_ffi_request(data, len, &res, &res_len)` and `livekit_ffi_drop_handle`; the
  library also exports `livekit_ffi_initialize` (event callback) and `livekit_ffi_dispose`. Every call is a protobuf
  `FfiRequest` (`livekit-ffi/protocol/ffi.proto`). The other exported `livekit_ffi$cxxbridge...` symbols (PeerConnection
  observers and so on) are internal callbacks between Rust and C++, not an API.
- **Scope:** the API is a LiveKit room: `ConnectRequest` takes a server `url` and a `token`, then participants publish and
  subscribe tracks through the LiveKit SFU. There is **no PeerConnection** of its own: no SDP offer and answer, no ICE
  candidates of our own, no own ICE server list (the LiveKit server hands them out), no own proxy and no socket factory.
  Data goes through LiveKit's data packets and streams (`PublishDataRequest`, byte and text streams), not through
  `RTCDataChannel`s that a page opens. Audio and video: own sources and sinks (`NewAudioSource`/`CaptureAudioFrame`,
  `NewVideoSource`/`CaptureVideoFrame`, `NewAudioStream`/`NewVideoStream`), so camera, microphone and screen can be fed by
  the host; Opus, VP8, VP9, H.264 and AV1 by libwebrtc, simulcast through LiveKit, `GetStatsRequest`, and an audio
  processing module of its own (`NewApmRequest`: echo canceller, noise suppression, gain control).
- **Platforms:** Linux x86_64 and arm64, Windows x86_64 and arm64, macOS, iOS, Android (release assets `ffi-*.zip`).
- **Size:** `liblivekit_ffi.so` 26,419,144 bytes (25.2 MB), libwebrtc linked in statically; the zip is 10.6 MB
  (`ffi-linux-x86_64.zip`, 11,106,923 bytes).
- **Licences:** LiveKit's code Apache-2.0. Its `LICENSE.md` (208 KB) lists the parts linked in: libwebrtc (BSD-3), abseil
  (Apache-2.0), BoringSSL, dav1d, **FFmpeg** (the text given is the GNU GPL 2.0; Chromium builds FFmpeg as LGPL-2.1), fft,
  fiat, g711, g722, libaom, libc++, libjpeg-turbo, libsrtp, libvpx, libyuv, llvm-libc, nasm, ooura, **OpenH264**, Opus,
  Perfetto, pffft, protobuf, rnnoise, zlib. FFmpeg is not permissive. H.264: OpenH264 is BSD-2 as code, but the patent
  licence that Cisco pays (MPEG LA / Via LA AVC) covers only the binaries Cisco itself distributes; OpenH264 compiled into
  someone else's library and FFmpeg's H.264 decoder are not covered, so whoever ships them carries the H.264 patent question
  himself.
- **CVEs:** LiveKit rebuilds its libwebrtc on its own schedule (several builds a year, the latest of 2026-12-02); there is no
  published promise to follow Chromium's security fixes. If it does not, we cannot rebuild it without a C++ toolchain.
- **Own process and sandbox:** depends only on libc, libm, libdl, libpthread and libgcc_s; it opens its sockets itself
  (WebSocket to the server, UDP and TCP for ICE), so the process needs network access; it needs no audio or video device,
  because sources and sinks are fed by the caller. Would fit a process of its own well.
- **Verdict: does not qualify.** It is a client of LiveKit's own protocol, not WebRTC as a page uses it: `RTCPeerConnection`
  with its SDP from the page cannot be built on it, Jitsi, Teams or Google Meet do not speak LiveKit's protocol, and two
  local peers would need a LiveKit server. FFmpeg inside is not permissive either.

### Unity `com.unity.webrtc`

Source: https://github.com/Unity-Technologies/com.unity.webrtc.

- **Version and upkeep:** last package release `3.0.0-pre.8` of 2024-12-13 (still a pre-release); the libwebrtc builds it
  uses are `M116` (2023-09-11) and a rebuild `M116-20250805` (2025-08-13) of the same milestone. Last push 2026-08-18.
  About three years and 45 milestones behind m161.
- **C API:** the native plugin (`Plugin~/WebRTCPlugin`) exports C functions that the package's C# calls with P/Invoke:
  context, peer connection (offer, answer, descriptions, ICE candidates), data channels, audio and video tracks, stats
  (`PeerConnectionStatsCollectorCallback`), simulcast (`SimulcastEncoderFactory`), H.264 profile handling. Video sources
  and sinks go through Unity's graphics device (`GraphicsDevice`, Unity textures), audio through Unity's audio
  (`UnityAudioTrackSource`, `DummyAudioDevice`): the plugin expects to run inside Unity.
- **Platforms:** Windows x64, Linux x64, macOS, iOS, Android (release assets `webrtc-win`, `webrtc-linux`, `webrtc-mac`,
  `webrtc-ios`, `webrtc-android`); no Linux arm64.
- **Size:** package `com.unity.webrtc-3.0.0-pre.8.tgz` 81 MB for all platforms; the libwebrtc archives behind it 109 to
  462 MB per platform (155 MB for Linux).
- **Licence:** `LICENSE.md`: "Licensed under the Unity Companion License for Unity-dependent projects". Not permissive and
  not meant for software that does not depend on Unity. By the ticket's open point this would have to go to the CEO before
  any use; it was not used.
- **CVEs:** three years without a new milestone: every libwebrtc fix since M116 is missing. We could not rebuild it without
  a C++ toolchain.
- **Own process and sandbox:** opens its sockets itself (no socket factory in the C API); needs Unity's graphics and audio.
- **Verdict: does not qualify** (licence, age, bound to Unity).

### Microsoft MixedReality-WebRTC

Source: https://github.com/microsoft/MixedReality-WebRTC.

- **Version and upkeep:** archived (read-only) since 2022; last release `v2.0.2` of 2020-09-30. The README: built on "the
  Google M71 milestone" (end of 2018), and "If you want to continue updating it, you must fork and maintain your own
  branch."
- **C API:** a C API (`mrwebrtc`) with a C# library on top: peer connection, data channels, audio and video tracks, own
  sources (external video track source), H.264 on Windows through Media Foundation.
- **Platforms:** Windows only (Win32 x86 and x64, UWP); no Linux, and "ARM64 build: Not supported by WebRTC m71/WebRTC UWP
  SDK" (README).
- **Size:** release assets 24 MB (`v2.0.2`).
- **Licence:** MIT (libwebrtc BSD-3 inside).
- **CVEs:** none since 2020; eight years of libwebrtc fixes missing.
- **Verdict: does not qualify** (dead, M71, no Linux).

## libwebrtc builds with a C++ API only

These are current and well kept, but .NET can call them only through an own C layer (an own C or C++ library over the C++
classes), which the rules exclude. They are listed because they are the realistic sources if the rule is ever changed.

### webrtc-sdk/libwebrtc (now `webrtc-sdk/libwebrtc-wrapper`)

Source: https://github.com/webrtc-sdk/libwebrtc-wrapper (the old name redirects). The wrapper flutter-webrtc's desktop
version uses.

- **Version and upkeep:** `libwebrtc.m150.7871.07` of 2026-10-24 (m150, five builds of m150 between 2026-09-17 and
  2026-10-24); last push 2026-12-03. About eleven milestones behind m161.
- **API:** "A C++ binary wrapper for webrtc" (README): classes with virtual methods and its own `portable::string` and
  `portable::vector`, so it is independent of the compiler's standard library, but still C++. The shared library exports 77
  symbols, every one a C++ symbol (for example `libwebrtc::LibWebRTC::Initialize()`,
  `libwebrtc::RTCVideoFrame::Create(...)`). Scope: peer connection factory and connection, data channels, audio and video
  tracks and sources, custom audio source (patch), desktop capture, audio device and processing, RTP senders and receivers,
  frame cryptor, stats.
- **Platforms:** Linux x64 and arm64, Windows x64 and arm64 (release assets).
- **Size:** `libwebrtc.so` 25,390,064 bytes (24.2 MB), zip 9,244,559 bytes. Depends on glib, gio, X11 and its extensions,
  gbm and drm (desktop capture).
- **Licences:** the archive brings only the MIT licence of the wrapper; libwebrtc (BSD-3) and its third-party parts are not
  listed, although the library contains FFmpeg (its strings are in the binary; it is built with `rtc_use_h264=true
  ffmpeg_branding="Chrome"`, README) and so H.264 through FFmpeg and OpenH264, with the same patent question as above.
- **Verdict: does not qualify** (C++ API).

### Shiguredo `webrtc-build`

Source: https://github.com/shiguredo-webrtc-build/webrtc-build. Static libwebrtc (`libwebrtc.a`, headers) for Ubuntu
20.04 to 26.04 (x86_64 and armv8), Raspberry Pi OS, Windows x86_64 and arm64, macOS arm64, iOS and Android; Apache-2.0
build scripts. The fastest follower: `m161.8219.0.0` of 2026-12-16,
m160 of 2026-12-02 and 2026-12-07, m159 of 2026-11-30, m158 of 2026-11-05 (17 archives per release, about 3.9 GB in
total). C++ only. **Does not qualify** (C++ API).

### crow-misia `libwebrtc-bin`

Source: https://github.com/crow-misia/libwebrtc-bin. Static libwebrtc for Linux x64, arm64 and arm, Windows x64 and x86,
macOS, iOS and Android (9 archives, about 1.1 GB per release; 69 MB for linux-x64), several milestones in parallel (144, 148, 150, 153, 159; the last of 2026-11-22). Apache-2.0
scripts. C++ only. **Does not qualify** (C++ API).

### LiveKit `webrtc-sys` prebuilt

The static libwebrtc behind `livekit-ffi` (release `webrtc-a6e4448`, 2026-12-02: 107 to 259 MB per platform, 148 MB for
linux-x64), used from Rust through cxx. C++ only. **Does not qualify** (C++ API).

## Bindings for other runtimes

- **webrtc-java** (https://github.com/devopvoid/webrtc-java, Apache-2.0): JNI over libwebrtc branch-heads/8127 (M158),
  `v1.0.2` of 2026-11-27, Linux x64, arm64 and arm32, Windows x64 and arm64, macOS. JNI needs a JVM in the process.
  **Does not qualify.**
- **node-webrtc** (https://github.com/node-webrtc/node-webrtc) and its fork `@roamhq/wrtc`
  (https://github.com/WonderInventions/node-webrtc, BSD-2-Clause, 0.10.0 of 2026-03-10): a Node-API addon, needs Node.
  **Does not qualify.**

Not counted as candidates, because they do not build on libwebrtc: Amazon Kinesis Video Streams WebRTC SDK in C (own
implementation), GStreamer's `webrtcbin` (LGPL), Pion (Go), webrtc-rs (Rust), aiortc (Python), SIPSorcery (excluded).

## Across all candidates

- **ICE with an own proxy or socket factory:** libwebrtc has both (`PacketSocketFactory`, proxy settings) in C++ only. None
  of the C ABIs exposes them: the process opens its UDP and TCP sockets itself and needs network access.
- **Devices:** only LiveKit's C ABI is free of devices (the caller feeds and reads frames). The others open the audio
  device module (PulseAudio or ALSA, WASAPI) or need a host's graphics.
- **Size:** 24 to 25 MB for a shared libwebrtc on linux-x64, far below the 200 MB of the ticket's open point; the static
  archives are 69 to 780 MB but would not be shipped as they are.
- **CVEs:** libwebrtc's security fixes arrive with Chromium's milestones about every four weeks. Only Shiguredo follows
  within days; webrtc-sdk is about ten months behind, Unity three years, MixedReality eight. Without a C++ toolchain we
  cannot rebuild any of them ourselves; the only way would be to wait for the vendor or to switch vendors.

## What libdatachannel would give instead

Source: https://github.com/paullouisageneau/libdatachannel (MPL-2.0, `v0.25.0` of 2026-11-29, very active). Not tried in
this ticket. MPL-2.0 is weak copyleft per file (changes to its own files must be published), usable from closed-source
software; the plan lists it as the WebRTC building block.

- **C API** (`include/rtc/rtc.h`): peer connections with SDP offer and answer and ICE candidates, data channels, media
  tracks, WebSocket; usable with P/Invoke as it is.
- **ICE:** its own libjuice (MPL-2.0) with STUN and TURN (UDP, TCP, TLS); `bindAddress` and a port range
  (`portRangeBegin`/`portRangeEnd`); a proxy (`proxyServer`) only with the libnice backend, not with libjuice; no socket
  factory of our own.
- **Data channels:** SCTP over DTLS (usrsctp, BSD-3), complete.
- **Media transport:** SRTP (libsrtp, BSD-3) with RTP packetizers for H.264, H.265, AV1, VP8, VP9, Opus, AAC, PCMU, PCMA
  and G.722 and depacketizers for H.264, H.265 and VP8; RTCP sender and receiver reports, NACK and PLI. Simple statistics
  (bytes sent and received, round-trip time, the selected candidate pair), not `getStats`.
- **Platforms and binaries:** the release brings Windows binaries only (x64 2.9 MB, arm64, x86); for linux-x64 and arm64 a
  prebuilt library would have to come from a distribution package or a NuGet package of a third party, otherwise it is a C
  build, which the rules exclude. That has to be checked first.

### What we would build ourselves

- **Capture:** camera (V4L2 or PipeWire on Linux, Media Foundation on Windows), microphone (PipeWire or PulseAudio,
  WASAPI), screen (the xdg-desktop-portal ScreenCast with PipeWire, DXGI desktop duplication or Windows.Graphics.Capture),
  each with permission prompts; out of scope here, epics "Kamera, Mikrofon, Geräte und Freigaben" and "Bildschirmfreigabe".
- **Codecs:** none are in libdatachannel. Opus (libopus, BSD-3, C API), VP8 and VP9 (libvpx, BSD-3, C API), H.264 (Cisco's
  OpenH264 binary, downloaded at run time from Cisco so its patent licence applies, or the system's encoders and decoders:
  Media Foundation, VA-API or GStreamer). All as prebuilt libraries with own P/Invoke.
- **Real-time media logic:** jitter buffer and loss concealment (libwebrtc's NetEq), audio and video sync, congestion
  control and bandwidth estimation (transport-wide congestion control, GCC), FEC and retransmission policy, simulcast and
  SVC layers, `getStats` with the W3C statistics.
- **Echo and noise suppression, gain control:** libwebrtc's audio processing module is the reference; outside it: the
  `webrtc-audio-processing` library of PulseAudio (BSD-3, C++ API, so not usable without a shim), SpeexDSP (BSD-3, C API:
  echo canceller, noise suppression, AGC; much weaker than libwebrtc's AEC3) and RNNoise (BSD-3, C API, noise suppression
  only).

That is the larger part of what makes libwebrtc worth its size; with libdatachannel the engine gets the transport, not the
media quality of a browser.

## Recommendation

1. **Way 1 is not viable today.** No ready-made libwebrtc build with a C API is at the same time a general WebRTC API,
   permissive, current and available for linux-x64 and win-x64. A prototype was therefore not built.
2. The candidates do not differ in libwebrtc, but in the layer over it: current, permissive prebuilt libwebrtc exists
   (webrtc-sdk m150 as a 24 MB shared library, Shiguredo static up to m161), only its C++ API is in the way. If the meeting
   epics need browser-level media quality (echo cancellation, congestion control, simulcast), the decision that would have
   to be revisited is the rule "no own C or C++ code": a thin own C layer over webrtc-sdk's wrapper or Shiguredo's build,
   compiled in CI, with a C++ toolchain. That is a decision for the CEO, not part of this ticket.
3. Under the current rules the way left is **libdatachannel** for transport and data channels, with prebuilt codec
   libraries (Opus, libvpx, OpenH264 from Cisco) and our own media logic in C#, accepting weaker echo and noise
   suppression (SpeexDSP, RNNoise) and the work listed above. Before that: check where a prebuilt libdatachannel for Linux
   comes from (the upstream release has Windows only).
4. LiveKit's `livekit-ffi` is the best-kept C ABI found, but only worth a look if the product wants a LiveKit server as its
   own meeting backend; it does not help with Jitsi, Teams or Google Meet in the browser engine.
