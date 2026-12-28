using System.Buffers.Binary;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>
/// A fake session bus with xdg-desktop-portal's Print interface for the portal tests (#1484): a Unix domain socket in a
/// folder of its own, the SASL handshake (EXTERNAL, Unix descriptors agreed), the bus's own methods (Hello, GetNameOwner, the
/// match rules), and PreparePrint and Print answered with the Response signal of their request, PreparePrint with the
/// results the test gives. It records the calls' bodies as read from the wire (little endian only, as the client writes on
/// x86-64 and arm64). Descriptors sent with Print are not received; the kernel closes them.
/// With a <see cref="ScreenCast"/> answer it is the ScreenCast portal instead (#1513): CreateSession, SelectSources and
/// Start answered with their Response signal (Start with one stream, or cancelled), OpenPipeWireRemote with a descriptor of
/// a file of its folder (SCM_RIGHTS), Session.Close recorded; or every portal call answered "no such service".
/// </summary>
internal sealed class FakePortalBus : IAsyncDisposable
{
    private const string ClientName = ":1.42";
    private const string PortalName = ":1.7";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"mwe-bus-{Guid.NewGuid():N}");
    private readonly Socket _listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly Task _serving;
    private readonly uint _prepareCode;
    private readonly Dictionary<string, (string Signature, object Value)> _prepareResults;
    private readonly ScreenCast _screenCast;
    private Socket? _client;
    private uint _serial;

    public FakePortalBus(uint prepareCode, Dictionary<string, (string Signature, object Value)> prepareResults)
        : this(ScreenCast.None)
    {
        _prepareCode = prepareCode;
        _prepareResults = prepareResults;
    }

    public FakePortalBus(ScreenCast screenCast)
    {
        _screenCast = screenCast;
        _prepareResults = [];
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "bus");
        _listener.Bind(new UnixDomainSocketEndPoint(path));
        _listener.Listen(1);
        Address = $"unix:path={path}";
        _serving = Task.Run(ServeAsync);
    }

    public string Address { get; }

    /// <summary>The body of PreparePrint: parent window, title, settings, page setup, options.</summary>
    public List<object>? PreparePrint { get; private set; }

    /// <summary>The body of Print: parent window, title, descriptor index, options.</summary>
    public List<object>? Print { get; private set; }

    /// <summary>How the ScreenCast portal answers; None for the Print portal.</summary>
    public enum ScreenCast
    {
        None,
        Shares,
        Cancels,
        Missing,
    }

    /// <summary>The ScreenCast calls as read from the wire, by member: their bodies.</summary>
    public Dictionary<string, List<object>> ScreenCastCalls { get; } = [];

    /// <summary>The object path Session.Close was called on; null before.</summary>
    public string? ClosedSession { get; private set; }

    /// <summary>The content of the file whose descriptor OpenPipeWireRemote sends.</summary>
    public static ReadOnlySpan<byte> RemoteContent => "pipewire-0"u8;

    public async ValueTask DisposeAsync()
    {
        _listener.Dispose();
        try
        {
            await _serving;
        }
        catch (Exception exception) when (exception is SocketException or IOException or ObjectDisposedException or EndOfStreamException)
        {
            // The client closed its connection.
        }

        Directory.Delete(_folder, true);
    }

    private async Task ServeAsync()
    {
        using var socket = await _listener.AcceptAsync();
        _client = socket;
        await using var stream = new NetworkStream(socket);
        await AuthenticateAsync(stream);
        while (true)
        {
            var message = await ReadMessageAsync(stream);
            await AnswerAsync(stream, message);
        }
    }

    private static async Task AuthenticateAsync(NetworkStream stream)
    {
        var zero = new byte[1];
        await stream.ReadExactlyAsync(zero);
        while (true)
        {
            var line = await ReadLineAsync(stream);
            var answer = line.StartsWith("AUTH", StringComparison.Ordinal) ? "OK 0123456789abcdef0123456789abcdef"
                : line == "NEGOTIATE_UNIX_FD" ? "AGREE_UNIX_FD"
                : line == "BEGIN" ? null
                : "ERROR";
            if (answer is null)
            {
                return;
            }

            await stream.WriteAsync(Encoding.ASCII.GetBytes(answer + "\r\n"));
        }
    }

    private static async Task<string> ReadLineAsync(NetworkStream stream)
    {
        var line = new StringBuilder();
        var one = new byte[1];
        while (!line.ToString().EndsWith("\r\n", StringComparison.Ordinal))
        {
            await stream.ReadExactlyAsync(one);
            line.Append((char)one[0]);
        }

        return line.ToString()[..^2];
    }

    private async Task AnswerAsync(NetworkStream stream, Message message)
    {
        if (message.Type != 1)
        {
            return;
        }

        if (message.Destination == "org.freedesktop.DBus")
        {
            if ((message.Flags & 1) == 0)
            {
                var name = message.Member switch { "Hello" => ClientName, "GetNameOwner" => PortalName, _ => null };
                await SendAsync(stream, Reply(message, "org.freedesktop.DBus", name is null ? null : ("s", name)));
            }

            return;
        }

        if (_screenCast != ScreenCast.None)
        {
            await AnswerScreenCastAsync(stream, message);
            return;
        }

        if (message.Member == "Get")
        {
            // The portal's properties (#1485): any answer says the Print interface is there.
            await SendAsync(stream, Reply(message, PortalName, ("s", "2")));
            return;
        }

        var results = new Dictionary<string, (string Signature, object Value)>();
        var code = 0u;
        if (message.Member == "PreparePrint")
        {
            PreparePrint = message.Body;
            (code, results) = (_prepareCode, _prepareResults);
        }
        else
        {
            Print = message.Body;
        }

        await AnswerRequestAsync(stream, message, code, results);
    }

    private async Task AnswerScreenCastAsync(NetworkStream stream, Message message)
    {
        if (_screenCast == ScreenCast.Missing)
        {
            var error = new Writer();
            error.Value("s", "The name org.freedesktop.portal.Desktop was not provided by any .service files");
            await SendAsync(stream, Build(3, [(4, "s", "org.freedesktop.DBus.Error.ServiceUnknown"), (5, "u", message.Serial), (6, "s", ClientName),
                (7, "s", "org.freedesktop.DBus"), (8, "g", "s")], error));
            return;
        }

        if (message.Interface == "org.freedesktop.portal.Session")
        {
            ClosedSession = message.Path;
            if ((message.Flags & 1) == 0)
            {
                await SendAsync(stream, Reply(message, PortalName, null));
            }

            return;
        }

        ScreenCastCalls[message.Member!] = message.Body;
        if (message.Member == "OpenPipeWireRemote")
        {
            var file = Path.Combine(_folder, "remote");
            File.WriteAllBytes(file, RemoteContent.ToArray());
            using var remote = File.OpenHandle(file);
            var reply = new Writer();
            reply.UInt32(0);
            SendWithDescriptor(Build(2, [(5, "u", message.Serial), (6, "s", ClientName), (7, "s", PortalName), (8, "g", "h"), (9, "u", 1u)], reply),
                (int)remote.DangerousGetHandle());
            return;
        }

        var options = (Dictionary<string, object>)message.Body[^1];
        var code = 0u;
        var results = new Dictionary<string, (string Signature, object Value)>();
        if (message.Member == "CreateSession")
        {
            results["session_handle"] = ("s", $"/org/freedesktop/portal/desktop/session/{ClientName[1..].Replace('.', '_')}/{options["session_handle_token"]}");
        }
        else if (message.Member == "Start")
        {
            if (_screenCast == ScreenCast.Cancels)
            {
                code = 1;
            }
            else
            {
                // One window of 1280 × 720 on node 57.
                results["streams"] = ("a(ua{sv})", new List<(uint, Dictionary<string, (string Signature, object Value)>)>
                {
                    (57u, new() { ["source_type"] = ("u", 2u), ["size"] = ("(ii)", (1280, 720)), ["position"] = ("(ii)", (0, 0)) }),
                });
            }
        }

        await AnswerRequestAsync(stream, message, code, results);
    }

    // Answers a portal call with its request object's path, then the request's Response signal with the code and results.
    private async Task AnswerRequestAsync(NetworkStream stream, Message message, uint code, Dictionary<string, (string Signature, object Value)> results)
    {
        var options = (Dictionary<string, object>)message.Body[^1];
        var request = $"/org/freedesktop/portal/desktop/request/{ClientName[1..].Replace('.', '_')}/{options["handle_token"]}";
        await SendAsync(stream, Reply(message, PortalName, ("o", request)));
        var body = new Writer();
        body.UInt32(code);
        body.Dictionary(results);
        await SendAsync(stream, Build(4, [(1, "o", request), (2, "s", "org.freedesktop.portal.Request"), (3, "s", "Response"),
            (6, "s", ClientName), (7, "s", PortalName), (8, "g", "ua{sv}")], body));
    }

    // Sends a whole message with one descriptor as SCM_RIGHTS: msghdr, iovec and cmsghdr as on 64-bit Linux.
    private void SendWithDescriptor(byte[] message, int descriptor)
    {
        var data = Marshal.AllocHGlobal(message.Length);
        var iov = Marshal.AllocHGlobal(16);
        var control = Marshal.AllocHGlobal(24);
        var header = Marshal.AllocHGlobal(56);
        try
        {
            Marshal.Copy(message, 0, data, message.Length);
            Marshal.WriteIntPtr(iov, 0, data);
            Marshal.WriteInt64(iov, 8, message.Length);
            Marshal.Copy(new byte[24], 0, control, 24);
            Marshal.WriteInt64(control, 0, 20);
            Marshal.WriteInt32(control, 8, 1 /* SOL_SOCKET */);
            Marshal.WriteInt32(control, 12, 1 /* SCM_RIGHTS */);
            Marshal.WriteInt32(control, 16, descriptor);
            Marshal.Copy(new byte[56], 0, header, 56);
            Marshal.WriteIntPtr(header, 16, iov);
            Marshal.WriteInt64(header, 24, 1);
            Marshal.WriteIntPtr(header, 32, control);
            Marshal.WriteInt64(header, 40, 24);
            if (sendmsg((int)_client!.SafeHandle.DangerousGetHandle(), header, 0x4000 /* MSG_NOSIGNAL */) != message.Length)
            {
                throw new IOException($"sendmsg failed: {Marshal.GetLastPInvokeError()}");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(header);
            Marshal.FreeHGlobal(control);
            Marshal.FreeHGlobal(iov);
            Marshal.FreeHGlobal(data);
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern nint sendmsg(int socket, nint message, int flags);

    private byte[] Reply(Message call, string sender, (string Signature, string Value)? value)
    {
        var body = new Writer();
        List<(byte, string, object)> fields = [(5, "u", call.Serial), (6, "s", ClientName), (7, "s", sender)];
        if (value is { } single)
        {
            body.Value(single.Signature, single.Value);
            fields.Add((8, "g", single.Signature));
        }

        return Build(2, fields, body);
    }

    private byte[] Build(byte type, List<(byte Code, string Signature, object Value)> fields, Writer body)
    {
        var header = new Writer();
        header.Bytes((byte)'l', type, 0, 1);
        header.UInt32((uint)body.Length);
        header.UInt32(++_serial);
        header.Array(8, () =>
        {
            foreach (var (code, signature, value) in fields)
            {
                header.Align(8);
                header.Bytes(code);
                header.Value("v", (signature, value));
            }
        });
        header.Align(8);
        return [.. header.ToArray(), .. body.ToArray()];
    }

    private static async Task SendAsync(NetworkStream stream, byte[] message) => await stream.WriteAsync(message);

    private static async Task<Message> ReadMessageAsync(NetworkStream stream)
    {
        var start = new byte[16];
        await stream.ReadExactlyAsync(start);
        var bodyLength = BinaryPrimitives.ReadUInt32LittleEndian(start.AsSpan(4));
        var fieldsLength = BinaryPrimitives.ReadUInt32LittleEndian(start.AsSpan(12));
        var headerLength = (16 + (int)fieldsLength + 7) & ~7;
        var buffer = new byte[headerLength + (int)bodyLength];
        start.CopyTo(buffer, 0);
        await stream.ReadExactlyAsync(buffer.AsMemory(16));
        var reader = new Reader(buffer) { Position = 12 };
        var header = (List<object>)reader.Value("a(yv)");
        var fields = header.Cast<List<object>>().ToDictionary(field => (byte)field[0], field => field[1]);
        reader.Position = headerLength;
        var body = new List<object>();
        if (fields.TryGetValue(8, out var signature))
        {
            var text = (string)signature;
            for (var i = 0; i < text.Length; )
            {
                var single = Reader.SingleType(text, i);
                body.Add(reader.Value(single));
                i += single.Length;
            }
        }

        return new Message(start[1], start[2], BinaryPrimitives.ReadUInt32LittleEndian(start.AsSpan(8)),
            fields.TryGetValue(6, out var destination) ? (string)destination : null, fields.TryGetValue(3, out var member) ? (string)member : null, body)
        {
            Path = fields.TryGetValue(1, out var path) ? (string)path : null,
            Interface = fields.TryGetValue(2, out var name) ? (string)name : null,
        };
    }

    private sealed record Message(byte Type, byte Flags, uint Serial, string? Destination, string? Member, List<object> Body)
    {
        public string? Path { get; init; }

        public string? Interface { get; init; }
    }

    /// <summary>Reads D-Bus values: a{..} as a dictionary by the key's text, arrays and structs as lists, variants as their value.</summary>
    private sealed class Reader(byte[] buffer)
    {
        public int Position { get; set; }

        public static string SingleType(string signature, int index)
        {
            var end = index;
            while (signature[end] == 'a')
            {
                end++;
            }

            if (signature[end] is '(' or '{')
            {
                var depth = 0;
                do
                {
                    depth += signature[end] is '(' or '{' ? 1 : signature[end] is ')' or '}' ? -1 : 0;
                    end++;
                }
                while (depth > 0);
            }
            else
            {
                end++;
            }

            return signature[index..end];
        }

        public object Value(string signature)
        {
            switch (signature[0])
            {
                case 'y':
                    return buffer[Position++];
                case 'b':
                    return UInt32() != 0;
                case 'u' or 'h':
                    return UInt32();
                case 'i':
                    return (int)UInt32();
                case 'd':
                    Align(8);
                    var number = BinaryPrimitives.ReadDoubleLittleEndian(buffer.AsSpan(Position));
                    Position += 8;
                    return number;
                case 's' or 'o':
                    var length = (int)UInt32();
                    var text = Encoding.UTF8.GetString(buffer, Position, length);
                    Position += length + 1;
                    return text;
                case 'g':
                    return Signature();
                case 'v':
                    return Value(Signature());
                case '(':
                    Align(8);
                    var fields = new List<object>();
                    for (var i = 1; i < signature.Length - 1; )
                    {
                        var single = SingleType(signature, i);
                        fields.Add(Value(single));
                        i += single.Length;
                    }

                    return fields;
                case 'a':
                    var bytes = (int)UInt32();
                    var element = signature[1..];
                    Align(element[0] is '(' or '{' or 'd' ? 8 : 4);
                    var end = Position + bytes;
                    if (element[0] == '{')
                    {
                        var dictionary = new Dictionary<string, object>();
                        while (Position < end)
                        {
                            Align(8);
                            var key = Value(SingleType(element, 1));
                            dictionary[key.ToString()!] = Value(SingleType(element, 1 + SingleType(element, 1).Length));
                        }

                        return dictionary;
                    }

                    var items = new List<object>();
                    while (Position < end)
                    {
                        items.Add(Value(element));
                    }

                    return items;
                default:
                    throw new NotSupportedException($"The fake bus does not read '{signature}'.");
            }
        }

        private string Signature()
        {
            var length = buffer[Position++];
            var text = Encoding.ASCII.GetString(buffer, Position, length);
            Position += length + 1;
            return text;
        }

        private uint UInt32()
        {
            Align(4);
            var value = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(Position));
            Position += 4;
            return value;
        }

        private void Align(int alignment) => Position = (Position + alignment - 1) / alignment * alignment;
    }

    /// <summary>Writes D-Bus values (little endian) for the replies and signals: y, u, d, s, o, g, v, a{sv}, (ii) and a(ua{sv}).</summary>
    private sealed class Writer
    {
        private readonly List<byte> _bytes = [];

        public int Length => _bytes.Count;

        public byte[] ToArray() => [.. _bytes];

        public void Bytes(params byte[] values) => _bytes.AddRange(values);

        public void Align(int alignment)
        {
            while (_bytes.Count % alignment != 0)
            {
                _bytes.Add(0);
            }
        }

        public void UInt32(uint value)
        {
            Align(4);
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            _bytes.AddRange(bytes);
        }

        public void Array(int elementAlignment, Action elements)
        {
            UInt32(0);
            var lengthAt = _bytes.Count - 4;
            Align(elementAlignment);
            var start = _bytes.Count;
            elements();
            var length = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)(_bytes.Count - start));
            for (var i = 0; i < 4; i++)
            {
                _bytes[lengthAt + i] = length[i];
            }
        }

        public void Dictionary(Dictionary<string, (string Signature, object Value)> entries) => Array(8, () =>
        {
            foreach (var (key, value) in entries)
            {
                Align(8);
                Value("s", key);
                Value("v", value);
            }
        });

        public void Value(string signature, object value)
        {
            switch (signature)
            {
                case "y":
                    _bytes.Add((byte)value);
                    break;
                case "u":
                    UInt32((uint)value);
                    break;
                case "(ii)":
                    Align(8);
                    var (first, second) = ((int, int))value;
                    UInt32((uint)first);
                    UInt32((uint)second);
                    break;
                case "a(ua{sv})":
                    Array(8, () =>
                    {
                        foreach (var (node, properties) in (List<(uint, Dictionary<string, (string Signature, object Value)>)>)value)
                        {
                            Align(8);
                            UInt32(node);
                            Dictionary(properties);
                        }
                    });
                    break;
                case "d":
                    Align(8);
                    var number = new byte[8];
                    BinaryPrimitives.WriteDoubleLittleEndian(number, (double)value);
                    _bytes.AddRange(number);
                    break;
                case "s" or "o":
                    var text = Encoding.UTF8.GetBytes((string)value);
                    UInt32((uint)text.Length);
                    _bytes.AddRange(text);
                    _bytes.Add(0);
                    break;
                case "g":
                    var ascii = Encoding.ASCII.GetBytes((string)value);
                    _bytes.Add((byte)ascii.Length);
                    _bytes.AddRange(ascii);
                    _bytes.Add(0);
                    break;
                case "v":
                    var (inner, innerValue) = ((string, object))value;
                    Value("g", inner);
                    Value(inner, innerValue);
                    break;
                case "a{sv}":
                    Dictionary((Dictionary<string, (string Signature, object Value)>)value);
                    break;
                default:
                    throw new NotSupportedException($"The fake bus does not write '{signature}'.");
            }
        }
    }
}
