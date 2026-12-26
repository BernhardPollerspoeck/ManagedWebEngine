using ManagedWebEngine.Ipc;
using ManagedWebEngine.WebApi.Storage;

namespace ManagedWebEngine.Contracts.Tests.WebApi;

/// <summary>
/// The IndexedDB turn of the network process (#1565): two renderers' transactions are never open at the same time, so one
/// renderer's abort cannot undo another's commit. Each session is one renderer's connection.
/// </summary>
public sealed class StorageServerTurnTests
{
    [Fact]
    public async Task A_second_renderers_transaction_waits_until_the_first_renderers_last_transaction_ended()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var server = new StorageServer(new MemoryStorageBackend(), new MemoryIndexedDbBackend());
        using var first = server.Connect();
        using var second = server.Connect();

        var one = Number(await first.AnswerAsync(NetworkMessageKind.IndexedDbBegin, 1, Begin(), cancellationToken));
        var waiting = second.AnswerAsync(NetworkMessageKind.IndexedDbBegin, 2, Begin(), cancellationToken);
        Assert.False(waiting.IsCompleted);

        // The first renderer's own next transaction needs no turn; the turn stays until its last one ends.
        var two = Number(await first.AnswerAsync(NetworkMessageKind.IndexedDbBegin, 3, Begin(), cancellationToken));
        Assert.Equal(0, Status(await first.AnswerAsync(NetworkMessageKind.IndexedDbOperation, 4, End(one, IndexedDbOperation.Commit), cancellationToken)));
        Assert.False(waiting.IsCompleted);
        Assert.Equal(0, Status(await first.AnswerAsync(NetworkMessageKind.IndexedDbOperation, 5, End(two, IndexedDbOperation.Abort), cancellationToken)));

        Assert.Equal(0, Status(await waiting));
    }

    [Fact]
    public async Task A_turn_that_does_not_come_fails_the_begin_and_a_renderer_that_is_gone_gives_its_turn_up()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        // A small limit: the first renderer never ends its transaction, so the outcome does not depend on the time.
        var server = new StorageServer(new MemoryStorageBackend(), new MemoryIndexedDbBackend(), TimeSpan.FromMilliseconds(50));
        var first = server.Connect();
        using var second = server.Connect();
        Number(await first.AnswerAsync(NetworkMessageKind.IndexedDbBegin, 1, Begin(), cancellationToken));

        Assert.Equal((byte)StorageStatus.Io, Status(await second.AnswerAsync(NetworkMessageKind.IndexedDbBegin, 2, Begin(), cancellationToken)));

        first.Dispose();
        Assert.Equal(0, Status(await second.AnswerAsync(NetworkMessageKind.IndexedDbBegin, 3, Begin(), cancellationToken)));
    }

    private static ArraySegment<byte> Begin() => Payload(w =>
    {
        w.Write("https://example.com");
        w.Write("db");
        w.Write(false);
    });

    private static ArraySegment<byte> End(int transaction, IndexedDbOperation operation) => Payload(w =>
    {
        w.Write(transaction);
        w.Write((byte)operation);
    });

    // A message's payload: after its length (4 bytes), kind (1) and id (4).
    private static ArraySegment<byte> Payload(Action<BinaryWriter> write)
    {
        var message = NetworkWire.Message(NetworkMessageKind.Reply, 0, write);
        return new ArraySegment<byte>(message, 9, message.Length - 9);
    }

    private static byte Status(byte[] reply) => reply[9];

    private static int Number(byte[] reply)
    {
        Assert.Equal(0, Status(reply));
        return BitConverter.ToInt32(reply, 10);
    }
}
