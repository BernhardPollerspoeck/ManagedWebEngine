using System.Text.RegularExpressions;

namespace ManagedWebEngine.Host.Demo;

/// <summary>Turns what a person types into the address bar into a URL for the engine.</summary>
internal static partial class AddressNormalizer
{
    private static readonly string[] KnownSchemes = ["http", "https", "file", "data", "about"];

    /// <summary>
    /// Null for empty input. Local paths (absolute, <c>./</c>, <c>../</c>, <c>~/</c>, a Windows drive or UNC path, or an
    /// existing relative file) become <c>file:</c> URLs; input with a known scheme or <c>://</c> stays; anything else gets
    /// <c>https://</c> in front.
    /// </summary>
    public static string? Normalize(string? input)
    {
        var text = input?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (IsLocalPath(text))
        {
            return ToFileUrl(text);
        }

        var scheme = SchemePattern().Match(text);
        if (text.Contains("://", StringComparison.Ordinal)
            || (scheme.Success && KnownSchemes.Contains(scheme.Groups[1].Value.ToLowerInvariant())))
        {
            return text;
        }

        return "https://" + text;
    }

    private static bool IsLocalPath(string text) =>
        text.StartsWith('/') || text.StartsWith(@"\\", StringComparison.Ordinal) || text.StartsWith("./", StringComparison.Ordinal)
        || text.StartsWith("../", StringComparison.Ordinal) || text.StartsWith(@".\", StringComparison.Ordinal)
        || text.StartsWith(@"..\", StringComparison.Ordinal) || text.StartsWith("~/", StringComparison.Ordinal)
        || DrivePattern().IsMatch(text) || (!text.Contains(':') && File.Exists(text));

    private static string ToFileUrl(string path)
    {
        if (path.StartsWith("~/", StringComparison.Ordinal))
        {
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
        }

        if (DrivePattern().IsMatch(path))
        {
            return new Uri("file:///" + path.Replace('\\', '/')).AbsoluteUri;
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return new Uri("file:" + path.Replace('\\', '/')).AbsoluteUri;
        }

        return new Uri(Path.GetFullPath(path)).AbsoluteUri;
    }

    [GeneratedRegex("^([a-zA-Z][a-zA-Z0-9+.-]*):")]
    private static partial Regex SchemePattern();

    [GeneratedRegex(@"^[a-zA-Z]:[\\/]")]
    private static partial Regex DrivePattern();
}
