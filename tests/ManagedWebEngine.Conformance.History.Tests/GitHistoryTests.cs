using System.Diagnostics;
using ManagedWebEngine.Conformance.History;

namespace ManagedWebEngine.Conformance.History.Tests;

/// <summary>The history read from fake git repositories, built in a temporary folder with fixed commit dates.</summary>
public sealed class GitHistoryTests : IDisposable
{
    private readonly string _repository = Directory.CreateTempSubdirectory("mwe-history-").FullName;

    public GitHistoryTests()
    {
        Git(_repository, null, "init", "--quiet", "--initial-branch=main");
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_repository, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal); // git's object files are read-only, which Windows refuses to delete
        }

        Directory.Delete(_repository, recursive: true);
    }

    [Fact]
    public void Every_commit_that_changed_a_baseline_is_a_point_of_its_suite_oldest_first()
    {
        Commit("tests/ManagedWebEngine.Conformance.Html5Lib/baseline.txt", "1500\n", "2026-11-01T10:00:00+01:00");
        Commit("README.md", "unrelated\n", "2026-11-02T10:00:00Z");
        Commit("tests/ManagedWebEngine.Conformance.Wpt/baseline.txt", "2000 of 6000\n", "2026-11-03T10:00:00Z");
        Commit("tests/ManagedWebEngine.Conformance.Html5Lib/baseline.txt", "1704 of 1784\n", "2026-11-04T10:00:00Z");

        var points = new GitHistory(_repository).Read();

        Assert.Equal(
        [
            ("html5lib", new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero), new Baseline(1500, null)),
            ("html5lib", new DateTimeOffset(2026, 11, 4, 10, 0, 0, TimeSpan.Zero), new Baseline(1704, 1784)),
            ("wpt", new DateTimeOffset(2026, 11, 3, 10, 0, 0, TimeSpan.Zero), new Baseline(2000, 6000)),
        ], points.Select(point => (point.Suite, point.Date, point.Baseline)).OrderBy(point => point.Suite, StringComparer.Ordinal).ThenBy(point => point.Date));
        Assert.All(points, point => Assert.Equal(40, point.Commit.Length));
    }

    [Fact]
    public void A_baseline_changed_on_a_merged_branch_counts_from_the_merge()
    {
        Commit("tests/ManagedWebEngine.Conformance.Wpt/baseline.txt", "2000 of 6000\n", "2026-11-01T10:00:00Z");
        Git(_repository, null, "checkout", "--quiet", "-b", "ticket");
        Commit("tests/ManagedWebEngine.Conformance.Wpt/baseline.txt", "2100 of 6000\n", "2026-11-02T10:00:00Z");
        Git(_repository, null, "checkout", "--quiet", "main");
        Commit("README.md", "unrelated\n", "2026-11-03T10:00:00Z");
        Git(_repository, "2026-11-05T10:00:00Z", "merge", "--quiet", "--no-ff", "-m", "Merge ticket", "ticket");

        var points = new GitHistory(_repository).Read();

        Assert.Equal(
            [(new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero), 2000), (new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero), 2100)],
            points.Select(point => (point.Date, point.Baseline.Passed)));
    }

    [Fact]
    public void The_passed_lists_and_the_other_baselines_next_to_a_baseline_are_no_points()
    {
        // #1608: the list of every testharness page (page, a tab and the subtest) lies next to the WPT baseline.
        Commit("tests/ManagedWebEngine.Conformance.Wpt/baseline.txt", "2000 of 6000\n", "2026-11-01T10:00:00Z");
        Commit("tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness-all.txt", "45314 of 97878\n", "2026-11-02T10:00:00Z");
        Commit("tests/ManagedWebEngine.Conformance.Wpt/baseline-testharness-all-passed.txt", "css/cssom/CSS.html\tCSS.escape\n", "2026-11-03T10:00:00Z");
        Commit("tests/ManagedWebEngine.Conformance.Wpt/baseline.txt", "2100 of 6000\n", "2026-11-04T10:00:00Z");

        var points = new GitHistory(_repository).Read();

        Assert.Equal([("wpt", 2000), ("wpt", 2100)], points.Select(point => (point.Suite, point.Baseline.Passed)));
    }

    [Fact]
    public void The_suite_is_the_test_folder_without_the_conformance_prefix()
    {
        Assert.Equal("html5lib", GitHistory.SuiteName("tests/ManagedWebEngine.Conformance.Html5Lib/baseline.txt"));
        Assert.Equal("test262", GitHistory.SuiteName("tests/ManagedWebEngine.Conformance.Test262/baseline.txt"));
        Assert.Equal("wasmspec", GitHistory.SuiteName("tests/ManagedWebEngine.Conformance.WasmSpec/baseline.txt"));
    }

    [Fact]
    public void A_full_history_is_available()
    {
        Commit("tests/ManagedWebEngine.Conformance.Wpt/baseline.txt", "2000 of 6000\n", "2026-11-01T10:00:00Z");

        Assert.Null(new GitHistory(_repository).Unavailable());
    }

    [Fact]
    public void A_shallow_clone_has_no_history()
    {
        Commit("tests/ManagedWebEngine.Conformance.Wpt/baseline.txt", "2000 of 6000\n", "2026-11-01T10:00:00Z");
        Commit("tests/ManagedWebEngine.Conformance.Wpt/baseline.txt", "2100 of 6000\n", "2026-11-02T10:00:00Z");
        var clone = Path.Combine(_repository, "shallow");
        Git(_repository, null, "clone", "--quiet", "--depth", "1", new Uri(_repository).AbsoluteUri, clone);

        Assert.Contains("shallow clone", new GitHistory(clone).Unavailable(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_folder_outside_git_has_no_history()
    {
        var folder = Directory.CreateTempSubdirectory("mwe-history-plain-").FullName;
        try
        {
            Assert.StartsWith("no git history", new GitHistory(folder).Unavailable(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder);
        }
    }

    private void Commit(string path, string content, string date)
    {
        var file = Path.Combine(_repository, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        Git(_repository, null, "add", path);
        Git(_repository, date, "commit", "--quiet", "-m", $"Change {path}");
    }

    private static void Git(string workingDirectory, string? date, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in (string[])["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", .. arguments])
        {
            start.ArgumentList.Add(argument);
        }

        if (date is not null)
        {
            start.Environment["GIT_AUTHOR_DATE"] = date;
            start.Environment["GIT_COMMITTER_DATE"] = date;
        }

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', arguments)} failed: {error.Result}");
    }
}
