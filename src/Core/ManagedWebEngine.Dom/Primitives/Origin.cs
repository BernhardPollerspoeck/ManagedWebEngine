namespace ManagedWebEngine.Primitives;

/// <summary>
/// The origin of a URL or a document (HTML, "origins"): a tuple of scheme, host and port for http, https, ws and wss, or an
/// opaque origin, which is only same origin with itself (data:, file: as in Chrome, about:, sandboxed documents). An opaque
/// origin serializes as "null".
/// </summary>
public sealed class Origin : IEquatable<Origin>
{
    private Origin(string scheme, string host, int? port, bool opaque)
    {
        Scheme = scheme;
        Host = host;
        Port = port;
        IsOpaque = opaque;
    }

    /// <summary>A tuple origin; <paramref name="port"/> is null for the scheme's default port.</summary>
    public static Origin Tuple(string scheme, string host, int? port)
    {
        ArgumentException.ThrowIfNullOrEmpty(scheme);
        ArgumentNullException.ThrowIfNull(host);
        return new Origin(scheme.ToLowerInvariant(), host.ToLowerInvariant(), port, false);
    }

    /// <summary>A new opaque origin, same origin only with itself.</summary>
    public static Origin CreateOpaque() => new(string.Empty, string.Empty, null, true);

    /// <summary>The scheme of a tuple origin, empty for an opaque one.</summary>
    public string Scheme { get; }

    /// <summary>The host of a tuple origin in lower case, empty for an opaque one.</summary>
    public string Host { get; }

    /// <summary>The port of a tuple origin, null for the scheme's default port and for an opaque origin.</summary>
    public int? Port { get; }

    public bool IsOpaque { get; }

    /// <summary>HTML, "same origin": two tuple origins with the same scheme, host and port, or the same opaque origin.</summary>
    public bool IsSameOrigin(Origin other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return IsOpaque || other.IsOpaque
            ? ReferenceEquals(this, other)
            : Scheme == other.Scheme && Host == other.Host && Port == other.Port;
    }

    /// <summary>"scheme://host[:port]", or "null" for an opaque origin (the value of the Origin header).</summary>
    public string Serialize() => IsOpaque ? "null" : Port is { } port ? $"{Scheme}://{Host}:{port}" : $"{Scheme}://{Host}";

    /// <inheritdoc/>
    public bool Equals(Origin? other) => other is not null && IsSameOrigin(other);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Origin other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => IsOpaque ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this) : HashCode.Combine(Scheme, Host, Port);

    /// <summary>Returns <see cref="Serialize"/>.</summary>
    public override string ToString() => Serialize();
}
