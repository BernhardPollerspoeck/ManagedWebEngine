using ManagedWebEngine.Host;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The renderer's side of the boundary: serves one engine over one connection. Host messages from the stream go to the
/// engine; engine messages go to the stream, with each frame's pixels copied into shared memory first. The host's FrameAck
/// frees the frame's slot and is passed on to the engine, so the engine keeps its back-pressure (one frame per page in flight).
/// The host's heartbeats are answered here, from the renderer's message loop, and never reach the engine.
/// </summary>
public static class IpcEngineServer
{
    /// <summary>
    /// The exit code of a renderer that ran out of memory (#1466): the host reports its page as crashed for lack of memory
    /// (<see cref="PageCrashReason.OutOfMemory"/>) instead of as just ended.
    /// </summary>
    public const int OutOfMemoryExitCode = 251;

    // Freed when memory runs out, so ending the process has room for its few allocations.
    private static byte[]? _reserve;

    // What the memory test hook holds on to.
    private static readonly List<byte[]> Exhausted = [];

    /// <summary>
    /// Makes an <see cref="OutOfMemoryException"/> that nothing handled (an allocation failed under the process's memory
    /// limit: the Windows job object or RLIMIT_DATA) end the process with <see cref="OutOfMemoryExitCode"/>.
    /// </summary>
    public static void EndOnOutOfMemory()
    {
        _reserve = new byte[1024 * 1024];
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is OutOfMemoryException)
            {
                ExitOutOfMemory();
            }
        };
    }

    /// <summary>
    /// Ends the process with <see cref="OutOfMemoryExitCode"/>: for an <see cref="OutOfMemoryException"/> that something caught
    /// (the engine thread's tasks and rendering updates, <c>EngineServices.OutOfMemory</c>) as for one nothing handled.
    /// </summary>
    public static void ExitOutOfMemory()
    {
        _reserve = null;
        lock (Exhausted)
        {
            Exhausted.Clear();
        }

        Environment.Exit(OutOfMemoryExitCode);
    }

    // The memory test hook: allocates in blocks of 16 MiB until an allocation fails.
    private static void ExhaustMemory()
    {
        while (true)
        {
            var block = new byte[16 * 1024 * 1024];
            lock (Exhausted)
            {
                Exhausted.Add(block);
            }
        }
    }

    /// <summary>
    /// Runs until the host closes the connection (or the process on the other side ends). With <paramref name="testHooks"/>
    /// the renderer obeys the host's test hooks: a hung renderer (it stops reading and answering) and the sandbox probe.
    /// </summary>
    /// <param name="frameDescriptors">
    /// A sandboxed renderer's frames channel (Linux): the frames' shared memory becomes memfds passed to the host over it,
    /// instead of files in <paramref name="framesDirectory"/>.
    /// </param>
    /// <param name="bridge">
    /// The renderer's bridge to the host (#1487): its URL check questions and BroadcastChannel messages go over this connection,
    /// and the host's answers and the other renderers' messages come back to it.
    /// </param>
    public static async Task ServeAsync(IEngineConnection engine, Stream stream, string framesDirectory,
        CancellationToken cancellationToken = default, bool testHooks = false, Stream? frameDescriptors = null, HostBridge? bridge = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentException.ThrowIfNullOrEmpty(framesDirectory);

        using var frames = new SharedFrameWriter(framesDirectory, (frameDescriptors as System.Net.Sockets.NetworkStream)?.Socket);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var writeLock = new SemaphoreSlim(1, 1);
        var toHost = Task.Run(() => ForwardToHostAsync(engine, stream, frames, writeLock, stop, bridge), CancellationToken.None);
        bridge?.Connect(async (message, token) =>
        {
            try
            {
                using var both = CancellationTokenSource.CreateLinkedTokenSource(token, stop.Token);
                await WriteAsync(stream, writeLock, IpcSerializer.Serialize(message), both.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // The host is gone or the server stops: a URL check waits for the engine's time limit (fail open).
            }
        });
        try
        {
            while (await MessageFraming.ReadAsync(stream, stop.Token).ConfigureAwait(false) is { } json)
            {
                var message = IpcSerializer.DeserializeHostMessage(json);
                if (message is Heartbeat heartbeat)
                {
                    await WriteAsync(stream, writeLock, IpcSerializer.Serialize(new HeartbeatReply(heartbeat.Sequence)), stop.Token)
                        .ConfigureAwait(false);
                    continue;
                }

                if (message is HangForTest)
                {
                    if (testHooks)
                    {
                        // A hung renderer: nothing is read or answered any more until the host ends the process.
                        await Task.Delay(Timeout.Infinite, stop.Token).ConfigureAwait(false);
                    }

                    continue;
                }

                if (message is ExhaustMemoryForTest)
                {
                    if (testHooks)
                    {
                        // Its own thread: the OutOfMemoryException goes unhandled there, as a real one would (EndOnOutOfMemory).
                        new Thread(ExhaustMemory) { IsBackground = true }.Start();
                    }

                    continue;
                }

                if (message is ProbeSandboxForTest probe)
                {
                    if (testHooks)
                    {
                        var result = await Task.Run(() => SandboxProbe.Run(probe), stop.Token).ConfigureAwait(false);
                        await WriteAsync(stream, writeLock, IpcSerializer.Serialize(result), stop.Token).ConfigureAwait(false);
                    }

                    continue;
                }

                if (message is SandboxProbeForTest)
                {
                    if (testHooks && OperatingSystem.IsLinux())
                    {
                        var (socket, home, write, execve) = ManagedWebEngine.Sandbox.Linux.SandboxProbe.Run(framesDirectory);
                        await WriteAsync(stream, writeLock, IpcSerializer.Serialize(new SandboxProbeReply(socket, home, write, execve)), stop.Token)
                            .ConfigureAwait(false);
                    }

                    continue;
                }

                if (message is UrlCheckReply reply)
                {
                    bridge?.Answer(reply);
                    continue;
                }

                if (message is BroadcastDelivered broadcast)
                {
                    bridge?.Deliver(broadcast);
                    continue;
                }

                if (message is StorageChangeDelivered change)
                {
                    bridge?.Deliver(change);
                    continue;
                }

                if (message is FrameAck ack)
                {
                    frames.Release(ack.Page, ack.FrameId);
                }

                if (message is PictureInPictureFrameAck pictureAck)
                {
                    frames.Release(pictureAck.Page, pictureAck.FrameId, pictureInPicture: true);
                }

                await engine.SendAsync(message, stop.Token).ConfigureAwait(false);
                if (message is ClosePage close)
                {
                    frames.ReleasePage(close.Page);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException)
        {
            // The host is gone or the caller stopped the server.
        }
        finally
        {
            bridge?.Connect(null);
            await stop.CancelAsync().ConfigureAwait(false);
            await toHost.ConfigureAwait(false);
        }
    }

    // If this direction stops (the host is gone, a frame cannot be copied), the other one stops too, so the renderer ends and
    // the host sees the end of the connection instead of waiting for messages that never come.
    private static async Task ForwardToHostAsync(IEngineConnection engine, Stream stream, SharedFrameWriter frames,
        SemaphoreSlim writeLock, CancellationTokenSource stop, HostBridge? bridge)
    {
        var cancellationToken = stop.Token;
        try
        {
            await foreach (var message in engine.ReadMessagesAsync(cancellationToken).ConfigureAwait(false))
            {
                // The page's phase timings go before its frame, as the engine's callback runs before the frame goes out.
                if (message is FrameReady && bridge?.TakeTimings(message.Page) is { } timings)
                {
                    await WriteAsync(stream, writeLock, IpcSerializer.Serialize(timings), cancellationToken).ConfigureAwait(false);
                }

                var outgoing = message switch
                {
                    FrameReady frame => frame with { Buffer = frames.Write(frame.Page, frame.FrameId, engine.Frames.GetPixels(frame.Buffer), frame.Buffer.Stride) },
                    // The Picture-in-Picture window's own frame stream (#1508), in the same shared memory as the page's frames.
                    PictureInPictureFrame picture => picture with
                    {
                        Buffer = frames.Write(picture.Page, picture.FrameId, engine.Frames.GetPixels(picture.Buffer), picture.Buffer.Stride, pictureInPicture: true),
                    },
                    _ => message,
                };
                await WriteAsync(stream, writeLock, IpcSerializer.Serialize(outgoing), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // The host is gone or the server stops.
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
        }
    }

    // Engine messages and heartbeat replies share the stream: one message at a time.
    private static async Task WriteAsync(Stream stream, SemaphoreSlim writeLock, byte[] json, CancellationToken cancellationToken)
    {
        await writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MessageFraming.WriteAsync(stream, json, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            writeLock.Release();
        }
    }
}
