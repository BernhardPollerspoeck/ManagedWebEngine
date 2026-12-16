namespace ManagedWebEngine.Host.Demo;

/// <summary>
/// The demo's test of the password manager hooks (#1392): logins the person chose to remember, by frame origin, in memory for
/// this run of the demo only, never written anywhere. Not a password manager: no encryption, no persistence, no UI beyond the
/// bar of <see cref="MainWindow"/>. Shared by the demo's windows; UI thread only.
/// </summary>
internal static class SessionLogins
{
    private static readonly Dictionary<string, (string? Username, string Password)> Logins = new(StringComparer.Ordinal);

    public static void Remember(string origin, string? username, string password) => Logins[origin] = (username, password);

    public static bool TryGet(string origin, out (string? Username, string Password) login) => Logins.TryGetValue(origin, out login);

    /// <summary>Forgets every login (for the tests).</summary>
    public static void Clear() => Logins.Clear();
}
