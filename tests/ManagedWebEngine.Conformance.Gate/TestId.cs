namespace ManagedWebEngine.Conformance.Gate;

/// <summary>Test ids: a unit (a file or page), or a unit, a tab and a part of it (a subtest, an assertion's line).</summary>
public static class TestId
{
    /// <summary>The id of a part of a unit; tabs and line breaks in the part become spaces, so the id stays one line.</summary>
    public static string Of(string unit, string part) => unit + "\t" + part.ReplaceLineEndings(" ").Replace('\t', ' ');

    /// <summary>The unit of an id: the text before its first tab.</summary>
    public static string Unit(string id) => id.IndexOf('\t') is var tab and >= 0 ? id[..tab] : id;
}
