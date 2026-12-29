---
name: run-tests
description: Build and run Karvon's test suite safely (isolated from the maintainer's real config, keyring, gh, kubectl and containers), read its results, know the known failures and flaky tests, and prove a new test catches its bug. Use before any commit or release, and whenever tests are written or run.
---

# Running Karvon's tests

## Build

```bash
dotnet build tests/Karvon.Tests -nologo -nodeReuse:false -m:2 -v:q
```

Never rebuild the tests while a full run is going: it replaces the assemblies under it. Building only `src/` meanwhile
is fine.

## Run, isolated

Every run sets these. Tests must never use the real `~/.config/karvon`, `~/.ssh`, the keyring, `~/.claude.json`, the
signed-in `gh` or `kubectl`:

```bash
export BENGINE_KEYRING=off KARVON_GH_PATH=off KARVON_KUBECTL_PATH=off KARVON_DOTNET_DIAGNOSTICS=off KARVON_CONFIG_DIR=/tmp/karvon-test-config
T=tests/Karvon.Tests/bin/Debug/net10.0/Karvon.Tests
$T -class Karvon.Tests.DockerExplorerTests             # a class
$T -method Karvon.Tests.DockerExplorerTests.Some_test   # one test (-class and -method are not combined)
nice -n 5 $T > <scratch>/full.txt 2>&1                  # the whole suite: in the background, to a file
```

Read a run by `grep -E "\[FAIL\]|Total:"`. Never cut the output in a way that loses a failing test's name.

## Green

The full suite is green when everything passes except these known failures:

- `UiTests.Terminal_runs_the_shell_in_the_solution_folder`
- `UiTests.Start_window_lists_recent_and_creates_a_project_from_a_template`
- `ClaudeCodeToolsTests.Claude_finds_and_reads_code_by_what_it_means`

Some tests are flaky under the full suite's load and pass when run alone. Run a failure alone (`-method` or `-class`)
before you call it real. Flaky ones seen so far:

- `TerminalTests` (shells side by side, exit), `TelegramTests` (a token is checked), `ClaudeApiTests` ("Address already
  in use"), `UiWatchdogTests`, `ResultExportTests`, `ProcessWindowTests`
- `ModelAgentTests`, `MachineTests` (ports), `DockerExplorerTests`, `CodeMapTests`, `GitHistoryTests`, `BekTests`,
  `GitChangesTests`, `VaultPassphraseTests`, `McpTests`, `ClaudeRemoteControlTests`, `AcpPanelTests`,
  `KubernetesTests`, `BrowserTests`, `DocumentsTests` (pages not drawn in time under load)

`ClaudeIdeToolsTests` counts the tools Karvon gives Claude: a new tool changes that number.

## A fix has a test that fails without it

1. Write the test.
2. Prove it catches the bug: `git diff -- <the fix's files> > fix.patch && git checkout -- <the fix's files>`.
3. Build, run the test, and see it fail.
4. Restore with `git apply fix.patch`, build again, and see it pass.

## How the tests are written

- **Names are sentences** that say the behaviour: `A_server_that_went_away_is_not_an_error_with_each_message_it_does_not_get`.
- **Stand-ins live in `tests/Karvon.Tests/TestAssets`:** FakeClaude, FakeDocker, FakeWsl, FakeLsp, FakeGh, FakeKubectl,
  FakeCodex, FakeAcp, FakeMcp and others. Extend a fake rather than reach a real program or service.
- **No real containers:** never the maintainer's own containers, images or volumes. A throwaway `docker run --rm` is
  the most a test may do with the real engine, and no image is pulled without asking.
- **Errors nobody awaited:** to catch them, hook `TaskScheduler.UnobservedTaskException` and run `GC.Collect()` in a
  loop. `ClaudeSecretsTests.A_tunnel_that_ends_in_a_reset_leaves_no_error_nobody_looked_at` shows how.
- **Watchdog folders:** leave `/tmp/karvon-watchdog-*` alone, since one may be the maintainer's real dump. Don't kill
  processes you did not start, and never use `pkill -f`.
