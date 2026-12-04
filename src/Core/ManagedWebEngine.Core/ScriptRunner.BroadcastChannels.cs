using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// The document's (or worker's) BroadcastChannels (#1247): opened in the engine's <see cref="BroadcastChannels"/> under the
/// origin that keys its storage (<see cref="StorageOrigin"/>); a message for one of them is a task of its own on this
/// runner's thread. The channels of a runner close with it.
/// </summary>
internal sealed partial class ScriptRunner
{
    // A worker's runner has no browsing context: the page's runner hands it the engine's channels (CreateWorkerRunner).
    private BroadcastChannels? _workerBroadcasts;
    private readonly List<IScriptBroadcastChannel> _broadcastChannels = [];

    private BroadcastChannels? Broadcasts => _context?.Page.Broadcasts ?? _workerBroadcasts;

    IScriptBroadcastChannel IScriptHost.OpenBroadcastChannel(string name, ScriptCallback onMessage)
    {
        var broadcasts = Broadcasts ?? throw new NotSupportedException("This document has no broadcast channels.");
        var own = SynchronizationContext.Current;
        IScriptBroadcastChannel? channel = null;
        channel = broadcasts.Open(StorageOrigin, name, data => own?.Post(_ =>
        {
            if (!_disposed && _broadcastChannels.Contains(channel!))
            {
                Deliver(onMessage, [data]);
            }
        }, null));
        _broadcastChannels.Add(channel);
        return new OwnedChannel(this, channel);
    }

    /// <summary>Closes the runner's channels (the runner is disposed).</summary>
    private void CloseBroadcastChannels()
    {
        foreach (var channel in _broadcastChannels.ToArray())
        {
            channel.Close();
        }

        _broadcastChannels.Clear();
    }

    /// <summary>A channel as the realm sees it: closing it also forgets it here.</summary>
    private sealed class OwnedChannel(ScriptRunner runner, IScriptBroadcastChannel channel) : IScriptBroadcastChannel
    {
        public void PostMessage(StructuredData data) => channel.PostMessage(data);

        public void Close()
        {
            channel.Close();
            runner._broadcastChannels.Remove(channel);
        }
    }
}
