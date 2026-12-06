# GitHub Actions workflows

The CI workflows of ManagedWebEngine. They are kept here instead of in `.github/workflows/` because the token the
agents push with may not create or change workflow files on GitHub. GitHub runs them only from `.github/workflows/`,
so the repository owner copies them there by hand.

| File          | Runs                                   | What it does                                                                                                                                   |
|---------------|----------------------------------------|------------------------------------------------------------------------------------------------------------------------------------------------|
| `ci.yml`      | push to `main`, every pull request     | Linux: installs the `wasm-tools` workload (the AOT Blazor tests), then `tests/run-autotest.sh` with report, screenshots and TRX as artifact. Windows: `dotnet build` and `dotnet test` in Release. Demo window published for win-x64 as artifact. |
| `nightly.yml` | daily at 03:00 UTC, and by hand        | installs Playwright's Chromium, then `tests/run-autotest.sh --test262 --wpt-all --wpt-testharness-all --speedometer` with the conformance numbers (html5lib, WPT reftests, all WPT testharness.js pages, test262), Speedometer 3 against Chromium and their curve over time (checked out with full history); the whole results folder as artifact. |

Both use no secrets, have read-only permissions and publish nothing (no NuGet push, no release).

## Activating them

With a token or account that has the `workflow` scope, from the repository root:

```bash
mkdir -p .github/workflows
cp ci/github-actions/ci.yml ci/github-actions/nightly.yml .github/workflows/
git add .github/workflows
git commit -m "Activate the CI workflows"
git push
```

Or on github.com: Add file → Create new file, name it `.github/workflows/ci.yml`, paste the content of `ci.yml`, commit;
the same for `nightly.yml`.

The CI badge in the top-level README shows the status of `ci.yml` once it is active.

## Changing them

Change the files here, then copy them to `.github/workflows/` again the same way. Keep both copies identical.
