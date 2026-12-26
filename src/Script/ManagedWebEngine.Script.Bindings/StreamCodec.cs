using System.IO.Compression;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The codecs of CompressionStream and DecompressionStream (Compression Streams), on System.IO.Compression, shared by both
/// script engines (contracts.md 9.102, #1492). Each step returns the bytes it produced so far and the TypeError's message,
/// if any, so the stream gets the bytes before it errors.
/// </summary>
public static class StreamCodec
{
    /// <summary>A codec of one stream: write a chunk, end the stream; each with its bytes and error.</summary>
    public interface ICodec
    {
        (byte[] Bytes, string? Error) Write(byte[] chunk);

        (byte[] Bytes, string? Error) End();
    }

    /// <summary>The compressor of a format ("gzip", "deflate" or "deflate-raw").</summary>
    public static ICodec Compressor(string format) => new Compression(format);

    /// <summary>
    /// The decompressor of a format. The compressed bytes are fed as they come; write returns what it could decompress so
    /// far, end the rest. Damaged data, data after the end of the compressed data and deflate or deflate-raw data that stops
    /// early are an error; gzip data that stops early ends the output where it stops.
    /// </summary>
    public static ICodec Decompressor(string format) => new Decompression(format);

    private sealed class Compression : ICodec
    {
        private readonly MemoryStream _output = new();
        private readonly Stream _compressor;

        public Compression(string format) => _compressor = format switch
        {
            "gzip" => new GZipStream(_output, CompressionLevel.Optimal, leaveOpen: true),
            "deflate" => new ZLibStream(_output, CompressionLevel.Optimal, leaveOpen: true),
            _ => new DeflateStream(_output, CompressionLevel.Optimal, leaveOpen: true),
        };

        public (byte[] Bytes, string? Error) Write(byte[] chunk) => Run(() => _compressor.Write(chunk));

        public (byte[] Bytes, string? Error) End() => Run(_compressor.Dispose);

        private (byte[] Bytes, string? Error) Run(Action step)
        {
            string? error = null;
            try
            {
                step();
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException)
            {
                error = "Failed to compress: " + exception.Message;
            }

            var bytes = _output.ToArray();
            _output.SetLength(0);
            return (bytes, error);
        }
    }

    private sealed class Decompression : ICodec
    {
        private readonly ChunkFeed _input = new();
        private readonly Stream _decompressor;
        private readonly string _format;
        private bool _ended;

        public Decompression(string format)
        {
            _format = format;
            _decompressor = format switch
            {
                "gzip" => new GZipStream(_input, CompressionMode.Decompress),
                "deflate" => new ZLibStream(_input, CompressionMode.Decompress),
                _ => new DeflateStream(_input, CompressionMode.Decompress),
            };
        }

        public (byte[] Bytes, string? Error) Write(byte[] chunk)
        {
            if (_ended && chunk.Length > 0)
            {
                return ([], "Failed to decompress: there is data after the end of the compressed data.");
            }

            _input.Add(chunk);
            return Drain(last: false);
        }

        public (byte[] Bytes, string? Error) End() => Drain(last: true);

        // Decompresses what has been fed so far; the bytes produced come back with the error, if any, so the stream gets
        // them before it errors (output before damaged data or before data after the end).
        private (byte[] Bytes, string? Error) Drain(bool last)
        {
            var output = new MemoryStream();
            var buffer = new byte[16384];
            string? error = null;
            try
            {
                while (!_ended)
                {
                    _input.Starved = false;
                    var read = _decompressor.Read(buffer, 0, buffer.Length);
                    if (read > 0)
                    {
                        output.Write(buffer, 0, read);
                        continue;
                    }

                    // No output: the decompressor waits for the next chunk when it asked for input that is not there yet;
                    // otherwise its compressed data ended.
                    if (_input.Starved)
                    {
                        break;
                    }

                    _ended = true;
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException)
            {
                // Damaged data: InvalidDataException, or zlib's own error (an IOException).
                error = "Failed to decompress: the compressed data is invalid.";
            }

            if (error is null && _ended && _input.Remaining > 0)
            {
                error = "Failed to decompress: there is data after the end of the compressed data.";
            }

            // deflate and deflate-raw end without asking for more input; one that still asks at the end was cut off. A gzip
            // decompressor always asks (for a next member), so cut-off gzip data ends the output where it stops.
            if (error is null && last && !_ended && _format != "gzip")
            {
                error = "Failed to decompress: the compressed data ended too early.";
            }

            return (output.ToArray(), error);
        }
    }

    /// <summary>
    /// The compressed input of a decompressor: the chunks written so far. A read with nothing queued returns 0 and marks the
    /// feed starved, so the decompressor stops and the next chunk continues it. The only seek is back within the current
    /// chunk.
    /// </summary>
    private sealed class ChunkFeed : Stream
    {
        private readonly Queue<byte[]> _chunks = new();
        private int _offset;

        public bool Starved { get; set; }

        public int Remaining => _chunks.Sum(c => c.Length) - _offset;

        public void Add(byte[] bytes)
        {
            if (bytes.Length > 0)
            {
                _chunks.Enqueue(bytes);
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            while (_chunks.Count > 0 && _offset >= _chunks.Peek().Length)
            {
                _chunks.Dequeue();
                _offset = 0;
            }

            if (_chunks.Count == 0)
            {
                Starved = true;
                return 0;
            }

            var chunk = _chunks.Peek();
            var n = Math.Min(count, chunk.Length - _offset);
            Array.Copy(chunk, _offset, buffer, offset, n);
            _offset += n;
            return n;
        }

        public override bool CanRead => true;

        // Seekable only so far that the decompressor can hand back the input it read past the end of the compressed data
        // (it seeks back by the unused bytes of its last read, which came from the current chunk): they count as Remaining.
        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            if (origin != SeekOrigin.Current || offset > 0 || -offset > _offset)
            {
                throw new NotSupportedException();
            }

            _offset += (int)offset;
            return 0;
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

}
