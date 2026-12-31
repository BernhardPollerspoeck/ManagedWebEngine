using System.Text.Json;

namespace ManagedWebEngine.Media.GStreamer.Tests;

/// <summary>
/// The links of the system sound under PipeWire (#1516) over a graph as pw-dump writes it: every other program's playback
/// stream to the capture node, the engine's own (this process's) never; no PipeWire needed.
/// </summary>
public sealed class PipeWireAudioRouterTests
{
    private const string Capture = "managedwebengine-system-audio-test";
    private const int OwnProcess = 4242;

    // The capture node 40 (inputs 41 FL, 42 FR); a music player of process 100 (node 50, outputs 51 FL, 52 FR); the engine's
    // own stream of process 4242 (node 60, outputs 61 FL, 62 FR); a mono stream of process 200 (node 70, output 71); a
    // speaker sink (node 80, input 81, monitor 82), which is no playback stream.
    private const string Graph = """
        [
          { "id": 40, "type": "PipeWire:Interface:Node", "info": { "props": { "node.name": "managedwebengine-system-audio-test", "media.class": "Stream/Input/Audio", "application.process.id": 4242 } } },
          { "id": 41, "type": "PipeWire:Interface:Port", "info": { "direction": "input", "props": { "node.id": 40, "audio.channel": "FL" } } },
          { "id": 42, "type": "PipeWire:Interface:Port", "info": { "direction": "input", "props": { "node.id": 40, "audio.channel": "FR" } } },
          { "id": 50, "type": "PipeWire:Interface:Node", "info": { "props": { "node.name": "Music", "media.class": "Stream/Output/Audio", "application.process.id": 100 } } },
          { "id": 51, "type": "PipeWire:Interface:Port", "info": { "direction": "output", "props": { "node.id": 50, "audio.channel": "FL" } } },
          { "id": 52, "type": "PipeWire:Interface:Port", "info": { "direction": "output", "props": { "node.id": 50, "audio.channel": "FR" } } },
          { "id": 60, "type": "PipeWire:Interface:Node", "info": { "props": { "node.name": "ManagedWebEngine", "media.class": "Stream/Output/Audio", "application.process.id": "4242" } } },
          { "id": 61, "type": "PipeWire:Interface:Port", "info": { "direction": "output", "props": { "node.id": 60, "audio.channel": "FL" } } },
          { "id": 62, "type": "PipeWire:Interface:Port", "info": { "direction": "output", "props": { "node.id": 60, "audio.channel": "FR" } } },
          { "id": 70, "type": "PipeWire:Interface:Node", "info": { "props": { "node.name": "Notification", "media.class": "Stream/Output/Audio", "application.process.id": 200 } } },
          { "id": 71, "type": "PipeWire:Interface:Port", "info": { "direction": "output", "props": { "node.id": 70, "audio.channel": "MONO" } } },
          { "id": 80, "type": "PipeWire:Interface:Node", "info": { "props": { "node.name": "alsa_output.speakers", "media.class": "Audio/Sink" } } },
          { "id": 81, "type": "PipeWire:Interface:Port", "info": { "direction": "input", "props": { "node.id": 80, "audio.channel": "FL" } } },
          { "id": 82, "type": "PipeWire:Interface:Port", "info": { "direction": "output", "props": { "node.id": 80, "audio.channel": "FL", "port.monitor": true } } },
          { "id": 90, "type": "PipeWire:Interface:Link", "info": { "output-port-id": 52, "input-port-id": 42 } }
        ]
        """;

    [Fact]
    public void Other_programs_are_linked_channel_by_channel_and_the_engine_s_own_stream_never()
    {
        using var graph = JsonDocument.Parse(Graph);

        var links = PipeWireAudioRouter.Plan(graph.RootElement, Capture, OwnProcess);

        // 52 → 42 is there already; the mono stream goes to both inputs; nothing of node 60 (this process) or of the sink.
        Assert.Equal([(51, 41), (71, 41), (71, 42)], links);
    }

    // PipeWire handles the sound only with an output device or virtual sink in its graph; for screen sharing only (PulseAudio
    // plays the sound, Ubuntu 22.04) it has none, and the system's sound is not offered.
    [Fact]
    public void PipeWire_handles_the_sound_only_with_an_audio_sink_in_its_graph()
    {
        using var graph = JsonDocument.Parse(Graph);
        using var screenOnly = JsonDocument.Parse("""
            [
              { "id": 30, "type": "PipeWire:Interface:Node", "info": { "props": { "node.name": "xdg-desktop-portal-gnome", "media.class": "Video/Source" } } },
              { "id": 31, "type": "PipeWire:Interface:Node", "info": { "props": { "node.name": "Music", "media.class": "Stream/Output/Audio" } } }
            ]
            """);

        Assert.True(PipeWireSystemAudio.HandlesSound(graph.RootElement));
        Assert.False(PipeWireSystemAudio.HandlesSound(screenOnly.RootElement));
    }

    [Fact]
    public void Nothing_is_linked_before_the_capture_node_is_in_the_graph()
    {
        using var graph = JsonDocument.Parse(Graph);

        Assert.Empty(PipeWireAudioRouter.Plan(graph.RootElement, "managedwebengine-system-audio-other", OwnProcess));
    }
}
