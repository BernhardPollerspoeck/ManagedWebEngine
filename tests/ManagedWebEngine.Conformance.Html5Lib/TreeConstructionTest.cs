namespace ManagedWebEngine.Conformance.Html5Lib;

/// <summary>One test of a tree-construction <c>.dat</c> file (format: tree-construction/README.md of html5lib-tests).</summary>
internal sealed record TreeConstructionTest(
    string File, int Index, string Data, string? FragmentContext, bool? Scripting, string ExpectedTree)
{
    public string Id => $"{File}#{Index}";

    private static readonly HashSet<string> Sections =
        ["#data", "#errors", "#new-errors", "#document-fragment", "#script-off", "#script-on", "#document"];

    public static IEnumerable<TreeConstructionTest> Load(string path)
    {
        var file = Path.GetFileName(path);
        var lines = System.IO.File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var index = 0;
        var start = Array.IndexOf(lines, "#data");
        while (start >= 0)
        {
            var next = Array.IndexOf(lines, "#data", start + 1);
            var end = next < 0 ? lines.Length : next;
            index++;
            yield return Parse(file, index, lines[(start + 1)..end]);
            start = next;
        }
    }

    private static TreeConstructionTest Parse(string file, int index, string[] lines)
    {
        var sections = new Dictionary<string, List<string>>();
        var current = new List<string>();
        sections["#data"] = current;
        foreach (var line in lines)
        {
            // "#document" is the last section; inside it (and inside #data) only the test's content follows.
            if (Sections.Contains(line) && !sections.ContainsKey("#document"))
            {
                current = [];
                sections[line] = current;
                continue;
            }

            current.Add(line);
        }

        var document = sections.GetValueOrDefault("#document") ?? [];
        // The blank separator line before the next test (and a trailing newline at the end of the file).
        while (document.Count > 0 && document[^1].Length == 0)
        {
            document.RemoveAt(document.Count - 1);
        }

        bool? scripting = sections.ContainsKey("#script-on") ? true : sections.ContainsKey("#script-off") ? false : null;
        var fragment = sections.TryGetValue("#document-fragment", out var context) ? context.FirstOrDefault()?.Trim() : null;
        return new TreeConstructionTest(file, index, string.Join('\n', sections["#data"]), fragment, scripting, string.Join('\n', document));
    }
}
