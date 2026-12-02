namespace ManagedWebEngine.Conformance.Test262;

/// <summary>
/// The metadata of a test262 file: the YAML block between <c>/*---</c> and <c>---*/</c>. Only the keys the runner needs
/// are read; lists come inline (<c>[a, b]</c>) or as block lists (<c>- a</c>).
/// </summary>
internal sealed record Frontmatter(
    IReadOnlyList<string> Includes,
    IReadOnlySet<string> Flags,
    IReadOnlyList<string> Features,
    string? NegativePhase,
    string? NegativeType)
{
    public bool OnlyStrict => Flags.Contains("onlyStrict");

    public bool NoStrict => Flags.Contains("noStrict");

    public bool Raw => Flags.Contains("raw");

    public bool Module => Flags.Contains("module");

    public bool Async => Flags.Contains("async");

    public bool CanBlock => Flags.Contains("CanBlockIsTrue") || Flags.Contains("CanBlockIsFalse");

    public static Frontmatter Parse(string source)
    {
        var lists = new Dictionary<string, List<string>>(StringComparer.Ordinal)
        {
            ["includes"] = [], ["flags"] = [], ["features"] = [],
        };
        string? phase = null, type = null;
        var start = source.IndexOf("/*---", StringComparison.Ordinal);
        var end = start < 0 ? -1 : source.IndexOf("---*/", start, StringComparison.Ordinal);
        if (end >= 0)
        {
            string? key = null;
            foreach (var line in source[(start + 5)..end].Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                if (line[0] is not (' ' or '\t'))
                {
                    var colon = trimmed.IndexOf(':', StringComparison.Ordinal);
                    key = colon < 0 ? null : trimmed[..colon].Trim();
                    var value = colon < 0 ? string.Empty : trimmed[(colon + 1)..].Trim();
                    if (key is not null && lists.TryGetValue(key, out var inline) && value.StartsWith('[') && value.EndsWith(']'))
                    {
                        inline.AddRange(value[1..^1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    }
                }
                else if (trimmed.StartsWith("- ", StringComparison.Ordinal) && key is not null && lists.TryGetValue(key, out var block))
                {
                    block.Add(trimmed[2..].Trim());
                }
                else if (key == "negative" && trimmed.IndexOf(':', StringComparison.Ordinal) is var colon and > 0)
                {
                    var value = trimmed[(colon + 1)..].Trim();
                    switch (trimmed[..colon].Trim())
                    {
                        case "phase":
                            phase = value;
                            break;
                        case "type":
                            type = value;
                            break;
                    }
                }
            }
        }

        return new Frontmatter(lists["includes"], new HashSet<string>(lists["flags"], StringComparer.Ordinal), lists["features"],
            phase, type);
    }
}
