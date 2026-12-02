using System.Diagnostics;
using System.Globalization;

namespace ManagedWebEngine.Conformance.History;

/// <summary>
/// Reads the baseline history from git: every <c>tests/*/baseline.txt</c> of the checkout, every first-parent commit that
/// changed it (so a merged branch counts on the day it was merged), and the file's content in that commit.
/// </summary>
internal sealed class GitHistory(string repository)
{
    /// <summary>
    /// Why there is no history to read: not a git checkout, git missing, or a shallow clone (CI checks out one commit by
    /// default). Null when the full history is there.
    /// </summary>
    public string? Unavailable()
    {
        string output;
        try
        {
            output = Git("rev-parse", "--is-shallow-repository");
        }
        catch (GitException exception)
        {
            return $"no git history ({exception.Message})";
        }

        return output.Trim() == "true" ? "shallow clone without history (check out with full history, e.g. fetch-depth: 0)" : null;
    }

    /// <summary>All points of all suites, oldest first per suite.</summary>
    public IReadOnlyList<HistoryPoint> Read()
    {
        var points = new List<HistoryPoint>();
        var files = Git("ls-files", "--", ":(glob)tests/*/baseline.txt")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var file in files)
        {
            var suite = SuiteName(file);
            var log = Git("log", "--first-parent", "--format=%H%x09%cI", "--", file)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var line in log.Reverse())
            {
                var (commit, date) = (line[..line.IndexOf('\t')], line[(line.IndexOf('\t') + 1)..]);
                string content;
                try
                {
                    content = Git("show", $"{commit}:{file}");
                }
                catch (GitException)
                {
                    continue; // the commit deleted the file
                }

                if (Baseline.Parse(content) is { } baseline)
                {
                    points.Add(new HistoryPoint(DateTimeOffset.Parse(date, CultureInfo.InvariantCulture).ToUniversalTime(), commit, suite, baseline));
                }
            }
        }

        return points;
    }

    /// <summary><c>tests/ManagedWebEngine.Conformance.Html5Lib/baseline.txt</c> is the suite <c>html5lib</c>.</summary>
    public static string SuiteName(string baselinePath)
    {
        var folder = Path.GetFileName(Path.GetDirectoryName(baselinePath.Replace('\\', '/'))) ?? baselinePath;
        const string Prefix = "ManagedWebEngine.Conformance.";
        return (folder.StartsWith(Prefix, StringComparison.Ordinal) ? folder[Prefix.Length..] : folder).ToLowerInvariant();
    }

    private string Git(params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = repository, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new GitException("git did not start");
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new GitException($"git not found: {exception.Message}");
        }

        using (process)
        {
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new GitException(error.Result.Trim());
            }

            return output;
        }
    }

    private sealed class GitException(string message) : Exception(message);
}
