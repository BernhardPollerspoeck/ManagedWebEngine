namespace ManagedWebEngine.Media.GStreamer.Tests;

/// <summary>The mapping of the pipeline's bus messages to the contract's events; needs no GStreamer.</summary>
public sealed class BusMessagesTests
{
    private const string Page = InstallPages.Ubuntu;

    [Fact]
    public void The_first_async_done_is_the_preroll_and_a_later_one_completes_a_seek()
    {
        var messages = new BusMessages(Page);

        Assert.Equal(
            [MediaPlayerEventKind.MetadataLoaded, MediaPlayerEventKind.FirstFrameLoaded, MediaPlayerEventKind.Progress,
                MediaPlayerEventKind.CanPlay, MediaPlayerEventKind.CanPlayThrough],
            Kinds(messages.Map(new BusMessage(BusMessage.AsyncDone))));
        Assert.True(messages.Prerolled);

        // An async-done without a seek (a state change) reports nothing; after a seek it completes it once.
        Assert.Empty(messages.Map(new BusMessage(BusMessage.AsyncDone)));
        messages.SeekStarted();
        Assert.Equal([MediaPlayerEventKind.SeekCompleted], Kinds(messages.Map(new BusMessage(BusMessage.AsyncDone))));
        Assert.Empty(messages.Map(new BusMessage(BusMessage.AsyncDone)));
    }

    [Fact]
    public void End_of_stream_duration_and_buffering_map_to_ended_duration_changed_waiting_and_progress()
    {
        var messages = new BusMessages(Page);

        Assert.Equal([MediaPlayerEventKind.Ended], Kinds(messages.Map(new BusMessage(BusMessage.Eos))));
        Assert.Equal([MediaPlayerEventKind.DurationChanged], Kinds(messages.Map(new BusMessage(BusMessage.DurationChanged))));
        Assert.Equal([MediaPlayerEventKind.Waiting], Kinds(messages.Map(new BusMessage(BusMessage.Buffering) { Percent = 10 })));
        Assert.Empty(messages.Map(new BusMessage(BusMessage.Buffering) { Percent = 50 }));
        Assert.Equal([MediaPlayerEventKind.Progress], Kinds(messages.Map(new BusMessage(BusMessage.Buffering) { Percent = 100 })));
        Assert.Empty(messages.Map(new BusMessage(1 << 6)));
    }

    [Fact]
    public void A_missing_plugin_message_turns_the_following_error_into_source_not_supported_with_the_installation_page()
    {
        var messages = new BusMessages(Page);

        Assert.Empty(messages.Map(new BusMessage(BusMessage.Element) { MissingPlugin = "H.264 (Main Profile) decoder" }));
        var error = Assert.Single(messages.Map(new BusMessage(BusMessage.Error)
        {
            ErrorDomain = "gst-core-error-quark", ErrorCode = 12, Text = "Your GStreamer installation is missing a plug-in.",
        }));

        Assert.Equal(MediaPlayerEventKind.Error, error.Kind);
        Assert.Equal(MediaErrorKind.SourceNotSupported, error.ErrorKind);
        Assert.Equal(new MediaMissingPlugin("H.264 (Main Profile) decoder", Page), error.MissingPlugin);
    }

    [Fact]
    public void A_missing_plugin_message_of_an_optional_stream_does_not_turn_a_later_unrelated_error_into_the_hint()
    {
        var messages = new BusMessages(Page);

        // playbin plays the video on without the audio whose decoder is missing; later the network fails.
        Assert.Empty(messages.Map(new BusMessage(BusMessage.Element) { MissingPlugin = "AAC decoder" }));
        var network = Assert.Single(messages.Map(new BusMessage(BusMessage.Error) { ErrorDomain = "gst-resource-error-quark", ErrorCode = 3, Text = "read failed" }));

        var other = new BusMessages(Page);
        Assert.Empty(other.Map(new BusMessage(BusMessage.Element) { MissingPlugin = "AAC decoder" }));
        var decode = Assert.Single(other.Map(new BusMessage(BusMessage.Error) { ErrorDomain = "gst-stream-error-quark", ErrorCode = 7, Text = "decode failed" }));

        Assert.Equal(MediaErrorKind.Network, network.ErrorKind);
        Assert.Null(network.MissingPlugin);
        Assert.Equal(MediaErrorKind.Decode, decode.ErrorKind);
        Assert.Null(decode.MissingPlugin);
    }

    [Theory]
    [InlineData("gst-stream-error-quark", 6, MediaErrorKind.SourceNotSupported, true)]
    [InlineData("gst-core-error-quark", 12, MediaErrorKind.SourceNotSupported, true)]
    [InlineData("gst-stream-error-quark", 4, MediaErrorKind.SourceNotSupported, false)]
    [InlineData("gst-resource-error-quark", 3, MediaErrorKind.Network, false)]
    [InlineData("gst-stream-error-quark", 7, MediaErrorKind.Decode, false)]
    [InlineData("gst-core-error-quark", 1, MediaErrorKind.Decode, false)]
    public void Errors_map_by_domain_and_code(string domain, int code, MediaErrorKind expected, bool hint)
    {
        var error = Assert.Single(new BusMessages(Page).Map(new BusMessage(BusMessage.Error) { ErrorDomain = domain, ErrorCode = code, Text = "failed" }));

        Assert.Equal(expected, error.ErrorKind);
        Assert.Equal("failed", error.Message);
        Assert.Equal(hint ? new MediaMissingPlugin("failed", Page) : null, error.MissingPlugin);
    }

    private static MediaPlayerEventKind[] Kinds(IEnumerable<MediaPlayerEvent> events) => [.. events.Select(e => e.Kind)];
}
