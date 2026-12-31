# GitHub Actions workflows

The CI workflows of ManagedWebEngine. They are kept here instead of in `.github/workflows/` because the token the
agents push with may not create or change workflow files on GitHub. GitHub runs them only from `.github/workflows/`,
so the repository owner copies them there by hand.

| File          | Runs                                   | What it does                                                                                                                                   |
|---------------|----------------------------------------|------------------------------------------------------------------------------------------------------------------------------------------------|
| `ci.yml`      | push to `main`, every pull request     | Linux: installs the `wasm-tools` workload (the AOT Blazor tests), then `tests/run-autotest.sh` with report, screenshots and TRX as artifact. Windows: `dotnet build` and `dotnet test` in Release. Demo window published for win-x64 as artifact. |
| `nightly.yml` | daily at 03:00 UTC, and by hand        | installs Playwright's Chromium, finds the last green nightly run (Actions API), then `tests/run-autotest.sh --test262 --wpt-all --wpt-testharness-all --speedometer --real-sites --bot-checks --acceptance --both-engines --soak-minutes 45 --gate` with the conformance numbers (html5lib, WPT reftests, all WPT testharness.js pages, test262), Speedometer 3 against Chromium, the real sites, the acceptance check of real sites and a 45 minute soak run (each with a status of its own and its history in the section "Nightly checks" of `report.md` and the job summary; a failed check makes the run red only with the input `checks_fail_run` or the repository variable `NIGHTLY_CHECKS_FAIL_RUN`, #1502) and their curve over time (checked out with full history); a regression against the per-test baselines or a listed test class that no longer runs (`tests/gate-test-classes.txt`, `tests/gate-skipped-tests.txt`) makes it red, and `tests/bisect-regression.sh` names the commit of each regression in `report.md` (#1501); the whole results folder as artifact. The real sites, the bot checks (`tests/bot-checks.txt` with the Firefox mask), the acceptance check, the soak run, Speedometer and every WPT testharness.js page run once more on Script.IL (`--both-engines`, #1583), side by side with Jint in the section "Jint and Script.IL" of `report.md`; the checks on Script.IL never make the run red. |
| `engines.yml` | by hand only                           | the evidence for the switch to Script.IL (#1498): every WPT testharness.js page, the real sites, the bot checks, the acceptance check of real sites, a soak run (input `soak_minutes`, 45 by default) and Speedometer 3 (with `--steps`), each on Jint and on Script.IL in a job of its own, in parallel, so every job stays within GitHub's 6 hours (the nightly run with `--both-engines` does not); the last job writes `report.md` with `tests/engine-comparison-report.sh` (both engines side by side, the WPT directories where Script.IL passes fewer subtests, Speedometer per step, each check's summary), also in the job summary, and keeps it with every result folder in the artifact `engine-comparison-<run number>`. |

They use no secrets, have read-only permissions (the nightly also reads the Actions and pull request APIs) and publish nothing (no NuGet push, no release, no revert, no issue).

## Activating them

With a token or account that has the `workflow` scope, from the repository root:

```bash
mkdir -p .github/workflows
cp ci/github-actions/ci.yml ci/github-actions/nightly.yml ci/github-actions/engines.yml .github/workflows/
git add .github/workflows
git commit -m "Activate the CI workflows"
git push
```

Or on github.com: Add file → Create new file, name it `.github/workflows/ci.yml`, paste the content of `ci.yml`, commit;
the same for `nightly.yml`.

The CI badge in the top-level README shows the status of `ci.yml` once it is active.

## Changing them

Change the files here, then copy them to `.github/workflows/` again the same way. Keep both copies identical.
