namespace ManagedWebEngine.Conformance.Gate;

/// <summary>
/// The per-test options every conformance runner takes, anywhere in its arguments (#1499): <c>--gate</c> compares the run
/// with the list of the tests that passed in the baseline, <c>--update-baseline</c> writes that list and the baseline's
/// count from the run, <c>--only &lt;file&gt;</c> runs only the tests the file lists (one test id per line, as
/// <c>regressions.txt</c> writes them).
/// </summary>
/// <remarks>
/// A test id is the unit the runner runs (a test262 file, a WPT page, a .wast file), or the unit, a tab and the part of it
/// (a testharness.js subtest, the line of a WebAssembly assertion). <c>--only</c> runs the units its ids name; the gate then
/// looks only at the listed ids (a listed unit covers all its parts).
/// </remarks>
public sealed record GateOptions(bool Gate, bool UpdateBaseline, IReadOnlySet<string>? Only)
{
    /// <summary>The exit code of a run with <c>--gate</c> that found a regression (or had no list to compare with).</summary>
    public const int RegressionExitCode = 3;

    /// <summary>No option: the runner behaves as before.</summary>
    public static GateOptions None { get; } = new(false, false, null);

    private IReadOnlySet<string>? onlyUnits;

    /// <summary>Takes the options off the arguments, wherever they are; the other arguments keep their order.</summary>
    public static (GateOptions Options, string[] Arguments) Take(string[] args)
    {
        var rest = new List<string>();
        bool gate = false, update = false;
        IReadOnlySet<string>? only = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--gate":
                    gate = true;
                    break;
                case "--update-baseline":
                    update = true;
                    break;
                case "--only" when i + 1 < args.Length:
                    only = TestList.Read(args[++i]) ?? throw new FileNotFoundException($"The --only list {args[i]} does not exist.", args[i]);
                    break;
                default:
                    rest.Add(args[i]);
                    break;
            }
        }

        return (new GateOptions(gate, update, only), [.. rest]);
    }

    /// <summary>Whether the runner runs a unit (a test file or page): every unit without <c>--only</c>.</summary>
    public bool Runs(string unit)
    {
        if (Only is null)
        {
            return true;
        }

        onlyUnits ??= Only.Select(TestId.Unit).ToHashSet(StringComparer.Ordinal);
        return onlyUnits.Contains(unit);
    }

    /// <summary>Whether the gate looks at a test id: every id without <c>--only</c>, otherwise a listed id or one of a listed unit.</summary>
    public bool Covers(string id) => Only is null || Only.Contains(id) || Only.Contains(TestId.Unit(id));
}
