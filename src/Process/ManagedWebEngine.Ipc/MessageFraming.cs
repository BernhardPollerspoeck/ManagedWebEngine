using System.Buffers.Binary;

namespace ManagedWebEngine.Ipc;

/// <summary>Messages on the stream: a 4-byte little-endian length, then that many bytes of UTF-8 JSON.</summary>
internal static class MessageFraming
{
    /// <summary>The largest message accepted; a page text or a serialized document stays far below it.</summary>
    public const int MaxMessageLength = 256 * 1024 * 1024;

    public static async ValueTask WriteAsync(Stream stream, byte[] json, CancellationToken cancellationToken)
    {
        var prefix = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, json.Length);
        await stream.WriteAsync(prefix, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(json, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The next message, or null at the end of the stream (the other process closed it or ended).</summary>
    public static async ValueTask<byte[]?> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var prefix = new byte[4];
        if (!await FillAsync(stream, prefix, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (length is < 0 or > MaxMessageLength)
        {
            throw new InvalidDataException($"Invalid message length {length}.");
        }

        var json = new byte[length];
        return await FillAsync(stream, json, cancellationToken).ConfigureAwait(false)
            ? json
            : throw new EndOfStreamException("The stream ended inside a message.");
    }

    // False if the stream ended before the first byte.
    private static async ValueTask<bool> FillAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(read), cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                return read == 0 ? false : throw new EndOfStreamException("The stream ended inside a message.");
            }

            read += count;
        }

        return true;
    }
}
