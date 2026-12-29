# Features

What Karvon Studio does, in detail; the [README](../README.md) has the short version.

## OS View (View > OS View)

Karvon as a desktop of apps, for whoever wants it (the IDE as it always was stays the default). Each tool window is an
app, opened as it always is, and the IDE itself is the desktop. A dock as Ubuntu's stands for the activity bars: the
apps pinned to it and those open (a dot by them), at the left, the right or the bottom (its menu). An app clicked comes
up; clicked again while open, it goes down. Its last button shows every app in a grid over the IDE, which is blurred
behind it: type to search, Enter opens the first, Esc goes back. Right-click an app to pin or unpin it. Drag an app along the dock or in the grid to put it in
another place (one open but not pinned is pinned where it is dropped); both orders are kept. An app's picture
is its module's, or Karvon's own in `src/Karvon.Core/Assets/Apps/<id>.png` or `.svg`; without one, its icon on a tile of
its own colour. The grid sits in the middle of the screen, a few columns wide (larger tiles on a large screen), its apps
coming up one after another. Outside the OS view the activity bars show the same apps' 2D pictures
(`src/Karvon.Core/Assets/Icons2D/<id>.png`).

## English, Russian, Uzbek (Settings > General > Language)

Karvon Studio in English, Русский or O‘zbekcha: its menus, windows, tool windows, settings, dialogs and messages, and the
agent panels (whose language button goes through the three). What is open changes at once; a few texts made before
the change, at the next start. What goes to Claude and the other agents stays English. The translations are
`src/Karvon.Core/Lang/ru/*.json` and `src/Karvon.Core/Lang/uz/*.json`, English text to its translation; a text without
one shows in English. In XAML a text is written `v:Loc.Text="Build"` (and `Loc.Header`, `Loc.Content`, `Loc.Tip`,
`Loc.PlaceholderText`, `Loc.Title`), in code `L.T("Build")` or `L.F("Deleted {0} rows", count)`; a test checks that every
one has its Russian and its Uzbek.

## Languages

| Language | Language server | Debugger | Build and run | Tests |
|---|---|---|---|---|
| C#, ASP.NET Core, Blazor | Roslyn, Razor included | netcoredbg | `dotnet build`, launch profiles | xUnit, NUnit, MSTest |
| TypeScript, JavaScript | TypeScript 7, ESLint | js-debug (Node.js, Chrome, Edge) | `package.json` scripts | Vitest, Jest, Playwright |
| HTML, CSS, SCSS, Less, JSON | VS Code's | | | |
| Python | Pyright | debugpy | the folder's `.venv`, uv | pytest |
| Go | gopls | Delve | `go build`, `vet`, `run` | `go test` |
| Rust | rust-analyzer | CodeLLDB | `cargo build`, `check`, `clippy`, `run` | `cargo test` |
| C, C++ | clangd | CodeLLDB | CMake, Make | CTest |
| Java | jdtls | java-debug | Maven, Gradle | JUnit 5 and 4 |
| Kotlin | kotlin-lsp (JetBrains') | kotlin-lsp's | Gradle (its import, and `gradle run`) | Gradle's `test` |
| JWC | `jwc lsp` (the compiler's) | none yet | `jwc check`, `build`, `lint`, `serve`, `run` | `jwc test` |
| Arche | `arche-lsp` | none yet | `arche-driver build`, `run`, `clean` | `arche-test` |

Working on solutions needs the .NET 10 SDK; each language needs its own toolchain (Node.js, Python, Go, Rust, a C and
C++ compiler, a JDK, jwc, a build of Arche). The language servers and debuggers download the first time they are needed (or when their module
is turned on in Tools > Get Tools and Features, which lists them): `roslyn-language-server` and `netcoredbg` (both MIT); TypeScript 7 (Apache-2.0, its own language server; no
Node.js needed); js-debug, VS Code's HTML, CSS and JSON servers and its ESLint server (MIT; they run on Node.js, and
ESLint runs a folder's own ESLint only where you let it); Pyright and debugpy (MIT); rust-analyzer, clangd and CodeLLDB;
jdtls, java-debug and JUnit's console launcher; JetBrains' kotlin-lsp (about 350 MB, with its own Java runtime; partly
closed source, and it sends nothing). gopls and Delve are built with your Go (`go install`). JWC's server is your jwc itself
(on the PATH, or in `~/.jwc/bin`, where its installer puts it); Format Document is `jwc fmt`, and `jwc test` needs the project's
database.
Arche's tools are yours too: on the PATH, or a build of arche-lang (`make -C compiler`, `make -C driver`) at `ARCHE_HOME` or
`~/.arche`, never the open folder's; `arche-lsp` runs the compiler for each request, and tests need clang.

## Editor

IntelliSense in each language by its language server (C# and Razor by Roslyn), Quick Info, parameter info, squiggles,
Ctrl+. quick actions and refactorings (a linter's fixes too: ESLint's), Go To Definition / Implementation, Find All
References, Rename, Format Document, outlining (Ctrl+M), Find in Files, zoom.
Markdown files open with a live preview to the right or below (VS 2022's Markdown editor), following the editor's scrolling.
**Multiple carets** (Visual Studio's): Ctrl+Alt+click adds one, Shift+Alt+. a selection at the next match, Shift+Alt+;
at every match; typing, Backspace, Delete, Enter, Left, Right, Home and End act at each; Escape leaves one.
**Inlay hints** (a parameter's name before its argument, a type after a var; Roslyn's and any language server's) and
**CodeLens** (a member's references on a row of its own above it, as Visual Studio has them, which finds them;
View > CodeLens turns it off); **Fix All** in a quick action's menu (Fix all
occurrences in Document, Project or Solution); **Sticky Scroll** (the lines that open the scopes the view is in stay at
its top; one clicked goes there); a **Minimap** in place of the vertical scroll bar (VS's map mode). Each is in the
View menu, kept; the minimap is off at first.
**Inline completions** (as Visual Studio's Copilot): a moment after typing stops, an AI's suggestion in gray after the
caret, its further lines under it, pushing the code down; see [Inline Completions](#inline-completions-tools--inline-completions).

## Solutions

`.sln`, `.slnx` or a lone project file; Solution Explorer with VS file nesting, Dependencies and
[Material Icon Theme](https://github.com/material-extensions/vscode-material-icon-theme) icons. Add New Item
(Ctrl+Shift+A: class, interface, record, Razor component...), Existing Item, New Folder, New EditorConfig, Rename in
place (F2) and Delete; it follows files changed on disk. The solution's own menu as VS's: Add > New Project (the new
project wizard), Existing Project, New Solution Folder, solution items (New / Existing Item, listed in Solution Items),
Remove (Del) and Rename for projects (the project file and the references to it), solution folders, solution items
and the solution itself; Run Tests, Restore NuGet Packages, Set Startup Project, Create Git Repository, Edit
Solution File. On projects: Pack, Publish to Folder, Add > Project Reference (Reference Manager), Manage User
Secrets; in Dependencies, Remove for packages and project references. A solution or project file changed elsewhere
(an editor, git, `dotnet sln`) is read again, keeping what is expanded. While a solution opens, a loader covers the
window until its git, its panels and its conversation are ready.

On Linux Karvon draws with EGL, then GLX, then without the graphics card (`KARVON_RENDERING=egl,glx,software` chooses).
A window that stops drawing (its graphics context failed) is said in a desktop notification, and opens again with its
solution and conversation once no file is unsaved and no agent is at work; stopped again soon after, it opens drawing
without the graphics card.

## Folders (File > Open Folder)

Any folder as it is, built, run and tested by its tasks: `.vscode/tasks.json`'s (shell,
process and npm tasks, their build and test groups), its `package.json` scripts (npm, pnpm, yarn or bun) and its .NET
solution's or projects' (`dotnet build`, `dotnet test`, and `dotnet run` of each app by its launch profile, which F5
debugs after its build; Roslyn loads them, and Test Explorer has their tests), as each language's module finds them. Build
(Ctrl+Shift+B) runs the build task with its errors in the Error List, Run All Tests the test task; Build > Run Task
runs any of them, a watch beside the rest. The toolbar chooses what starts: a `.vscode/launch.json` configuration (F5
debugs it with the debugger of its type, after its `preLaunchTask`; Ctrl+F5 runs it without) or a run task (dev,
start...: Ctrl+F5 runs it, and F5 debugs a `package.json` script with every node process it starts). A solution shows
the `package.json` folders beside its projects (a frontend) in Solution Explorer, their scripts in Run Task, those of
its repository too (a backend's project opened with its frontend beside it); Start with the Solution on one runs its dev
server beside the startup project, as VS's multiple startup projects do.

**Add Folder to Workspace** (File, or the solution's menu in Solution Explorer): another folder beside the solution's own,
as VS Code's workspaces, a root of Solution Explorer of its own. Git Changes has its repositories, Find in Files and
Claude reach it (Claude Code's `--add-dir`, the sandbox's folders to change, `find_in_files`, `open_document`, git's
`repo`), and it is kept with the solution in its `.vs` (state.json), opened again with it, until Remove Folder from
Workspace on it.

## Build and run

Build / Rebuild / Clean, Error List, launch profiles, Ctrl+F5; offers to trust the ASP.NET Core
HTTPS development certificate.

A **console app** runs in a console of its own, as in Visual Studio's console window: Ctrl+F5 and F5 start it in the
Terminal window (in place of the shell, which the window's switch button brings back), its output there and the
keyboard its input; after it exits, Enter closes the console. Under F5 the program waits before `Main` until the
debugger has attached (a startup hook of Karvon's), so a breakpoint on its first line is hit. A web app, a worker or
a window's app keeps its output in Output. A launch.json's `"console"` says otherwise: `internalConsole` for Output,
`integratedTerminal` or `externalTerminal` for the console.

**Hot Reload** (Debug > Enable Hot Reload, on by default): Ctrl+F5 of an app with its output in Output (a web app, a
worker, a window's app) runs it under `dotnet watch`. A code change applies as it is saved, the app going on with
its state; the flame on the toolbar (Debug > Hot Reload, Alt+F10) saves the documents to apply theirs now. The status
bar says what it did: the changes applied, the code that does not compile, or a change it cannot apply (a rude edit),
for which the app restarts by itself. A web app's pages refresh, and its CSS changes apply in place. Once the app exits
by itself, the run ends with its exit code. On Linux it polls for changes (a user has 128 inotify instances, and
`dotnet watch` takes one for each folder). A console app runs without it: `dotnet watch` reads the keyboard itself, so
the app would get none of it.

**Hot Reload for Node.js** (JavaScript, and TypeScript as Node.js runs it): a program Karvon runs, with Ctrl+F5 or F5
(a `package.json` script, a launch.json's `node` configuration), gets Karvon's agent first (`NODE_OPTIONS --require`).
A saved change inside a function of a file it loaded applies in place, the program going on with its state (V8's
LiveEdit, through the inspector of the process: no port is opened); code that does not compile is said in the status
bar, and applied once fixed. A change outside the file's functions (code that ran as it loaded), or to a file it reads
(a JSON, a template), restarts the run. Code a loader made (tsx, a bundler) restarts too. A dev server or a watcher that
reloads by itself (Vite, Next.js, Nuxt, Angular's, webpack's, nodemon, `tsx watch`, `--watch`) has its own hot module
replacement for the browser's code, and Karvon restarts nothing for it.

**Restart on Save**, for a run without the debugger that has no Hot Reload (a Go, Python, Rust, Java, Kotlin, C++
or JWC program, a Node.js script, a .NET console app): once a file of the workspace is saved (not a Markdown one), the run
stops and starts again as Ctrl+F5 started it, built first; Alt+F10 restarts it at once. When the restart's build
fails, the run starts again once the fix is saved. Stop ends it; Debug > Enable Hot Reload turns both off.

## Debug

F5 debugs with the language's debugger (see Languages; TypeScript through its source maps): breakpoints that follow
edits, Step Over / Into / Out, Locals, Watch, Call Stack, data tips, debugging tests, several programs at once
(launch.json's compounds).
A breakpoint's **Conditions** and **Actions** (right-click it, or the editor's Breakpoint > Insert Conditional
Breakpoint / Insert Tracepoint): break only when a condition is true or at a hit count, log a message instead of
breaking (`{x}` puts in a value), or keep it off; its glyph says which, and the settings go with it as lines move.
The **Breakpoints** window (Ctrl+Alt+B) lists them all, to turn on and off, edit, go to or delete. **Exception
Settings** (Ctrl+Alt+E): the exceptions the debugger says it can break on, checked as you like for each debugger
(kept, and told to a running session at once). The **Immediate** window (Ctrl+Alt+I): an expression evaluated where
the program stopped (an assignment too: Locals and Watch follow), Up for the ones before.
**Diagnostic Tools** (Ctrl+Alt+F2): while the program runs (F5 or Ctrl+F5), its processes' CPU (a share of all the
processors) and memory, each second, as graphs. For a .NET process (dotnet run's app, not the SDK's own) **Take Memory
Snapshot** lists the GC heap's types by size and count (dotnet-gcdump), and **Record CPU Profile** lists the functions
by the CPU spent in them for the seconds chosen, Total and Self (dotnet-trace; the managed code's time on the CPU).
Both tools are Microsoft's, installed once you say so (dotnet tool install, into Karvon's data folder); the dump and
the trace are deleted as soon as they are read.

## Test Explorer

Discover, Run All / Failed / Selected, theory rows, durations, failures with stack traces; .NET's
tests (xUnit, NUnit, MSTest), Vitest's, Jest's and Playwright's (by the package's own copy; each project of a Playwright
configuration a test of its own), pytest's (by the workspace's .venv),
go test's, cargo test's, CTest's and JUnit's, run or debugged.
**Code coverage** (Test > Analyze Code Coverage for All Tests): .NET's tests run with coverlet's collector (the test
project needs the coverlet.collector package), then every file's lines are colored beside the text (covered green,
not covered red, some branches only amber) and **Code Coverage Results** lists the files, the least covered first.
Another tool's report (Cobertura's XML, LCOV: Vitest's, Jest's, pytest-cov's, cargo llvm-cov's) is loaded with Test >
Load Coverage Report. Claude reads it with `test_coverage` (a file's lines not covered too).

## Git

Every repository of the solution in one Changes window (trees of staged and unstaged changes), stage,
commit (a message Claude writes from the diff, if you like), fetch, pull, push, sync, local and remote branches, diff
with word highlights, change bars in the editor margin, badges in Solution Explorer; follows commits and checkouts
made in the terminal.
**History** (Git > View Branch History, or a file's View History in Solution Explorer and on its tab): the commits
with their graph (HEAD's, or All Branches), branches and tags, author, date and hash, a filter; a commit's message,
author, committer, parents and files, each opening as a diff against its first parent; and, from a commit's menu,
Create Branch / Tag, Checkout (detached), Cherry-Pick, Revert and Reset (soft, mixed, hard), the ones that change
files asking first. A file's history follows its renames; the histories open follow new commits and checkouts.
**Blame (Annotate)** (Git menu, or the editor's menu): left of the line numbers, the commit each line last changed in
(date, author, subject; a bar as warm as the commit is new), unsaved lines as not committed yet; it follows edits
and commits, hovering tells the commit, clicking opens it in the history. **Show Line Blame** (on by default): the
caret line's commit after its text, as GitLens has it (who, when, why).
**Stashes** (Git Changes' Stash: All, All and Keep Staged, Staged; the message box's text the stash's message): each
applied, popped or dropped, its files each a diff. **Manage Worktrees** (Git menu): a branch's worktree beside the
repository (a new branch's too), opened here, removed, the gone ones pruned. **Interactive Rebase from Here** (a
commit's menu in the history): the commits after it, oldest first, each picked, reworded, stopped at to edit,
squashed, fixed up or dropped, in the order they are put in; git's editor never opens.
**Merge conflicts**: a conflicted file opens in the **merge editor** (Visual Studio's): the incoming and current sides
above, their conflicts shaded, the result below, editable; each conflict taken from one side, the other or both (or all
at once), the result red where a conflict is left; **Ask Claude to Resolve** (its edit of the file comes back here to
review); **Accept Merge** writes it and stages it. Git Changes says when a merge, a cherry-pick, a revert or a rebase
is under way and how many files conflict, with **Abort** (asked first) and **Continue**.

## Database Explorer (Ctrl+Alt+S)

[Bengine Data Studio](https://github.com/nbkabdulakhadov/bengine) inside Karvon —
PostgreSQL, MySQL/MariaDB, SQL Server, SQLite, Oracle and MongoDB: object tree, table data with staged edits, SQL
consoles with completion and explain plans, DDL, table designer, ER diagrams, schema and data compare, backup and
restore, import and export, server activity. Each solution has its own: data sources, consoles, open tabs, tree
and history are kept in its `.vs` folder and come back only with it; with no solution open it shows Studio's list.

## Docker Explorer (View > Docker Explorer)

A tool window, as the Database Explorer, through your `docker` (or
`podman`) command line: a tree of containers (compose projects as stacks, the solution's first), images, volumes and
networks, with a context menu for each. What it opens is a document. Docker Desktop's tables: containers with CPU
and memory, search, only running, start, stop, restart, pause and delete (one or ticked together); images (pull,
run with ports, volumes and variables, clean up), volumes and networks. A container's page: its logs as they come
(colors, timestamps, search), inspect, bind mounts, a shell in it and live stats charts. It follows the engine's
events, says why when the engine is not running, and knows the solution: its stack first, Compose up / down for
its compose file and what the file gets wrong (a service that reaches another through `localhost`), database
containers opened in the Database Explorer, Ask Claude why a container fails (with its last log lines, secrets
hidden).

On Windows with no `docker` or `podman` on the PATH, it is the Docker Engine in WSL's default distribution (`wsl --exec
docker`): folders are mounted where WSL has them (`E:\x` is `/mnt/e/x`), a stack compose started there is known as the
solution's, and what is followed ends with Karvon. `KARVON_DOCKER_PATH=wsl` chooses it whatever is on the PATH.

## Servers (View > Servers)

The machines of `~/.ssh/config` (Include, ProxyJump and wildcards as OpenSSH reads
them) and those you add, in groups, with whether Karvon is connected and how fast each answers. A machine's page: its
state (system, uptime, CPU, memory, disks), a terminal (your `ssh`), its files (upload by dropping them, open one in
the editor and saving puts it back, asking when it changed there), its systemd services (start, stop, restart) and
its logs (the journal, a unit's or a file's, followed as they come, secrets hidden), Ask Claude about them. A new
host key is shown to compare before it is trusted; passwords and passphrases are asked once and can go to the system
keyring; a production machine asks before every change, yours and Claude's.
**Remote folders** (a machine's Open Remote Folder, or Open in Karvon on its Files tab), as VS Code's Remote SSH without
a server of its own there: the folder is copied here (only what changed, when it was before; not .git, node_modules,
bin, obj, target, .venv and the like, nor files over 5 MB) and opened as the workspace, `SSH: machine` in the status
bar. What changes in the copy (saved in the editor, written by Claude, a tool or a checkout) goes there half a second
after; the tasks, the build and the terminal run there (your ssh, in the folder there, a login shell), the paths they
print read as the copy's; what changed there comes when it opens and when the status bar item is clicked. A file
changed on both sides is asked about. The language servers and the debugger run here, on the copy.

## Jira (View > Jira)

Jira Cloud sites (an email and an API token) and Server or Data Center sites (a personal access token, or a name and
password); Test connection says as whom it signs in. The token or password stays in the system keyring (without one,
Karvon asks for it once a session); `jira.json` in Karvon's settings has only the sites. Under each site: the issues
assigned to you and those you reported, your favourite filters, the boards. An issue opens as a page: its fields,
description and comments (as the site renders them), Move to (its workflow's transitions now), a comment, Assign to
me, Open in Jira, and Ask Claude. A board opens as its columns, of its active sprint, its cards as Jira's: the type's
icon, the key, the priority's arrows and the assignee's picture (their initials when it cannot be read; a grey figure
when nobody is assigned). A picture on the site is read signed in, one elsewhere (Gravatar) without the site's secret. A
card dragged to another column moves by its workflow's transition. The board is drawn larger or smaller (its − and +,
Ctrl and the wheel, Ctrl+0), the same for every board and kept. JQL search, and New Issue (its project's types, by their
ids; yours; its dates).

Claude Code's Jira tools work through Karvon's sign-in, so Claude never sees a token: `jira_sites`, `jira_search`
(JQL), `jira_issue`, `jira_projects`, and, each asking you first, `jira_create` (assigned to the signed-in user, its
type by the project's id, its start and end in the site's date fields), `jira_transition` (by the transition's or the
status's name, in the workflow's own language), `jira_comment` and `jira_assign`.

## Ports (View > Ports)

As Visual Studio Code's port forwarding: a local port at a public address through a jprq tunnel service (tulki.uz by
default; another one by its config page or its event port, host:4321). HTTP is `https://name.domain` (the service's
TLS in front of the plain local port; the name is your key's when you give none), TCP a host and port (SSH, a database,
an HTTPS port as it is; a fixed public port where the service allows it). The window lists the forwarded ports (their
address, protocol, visitors and state, with copy, open, stop and remove) and the ports the running program listens on
(its "Now listening on" or a task's local URLs), one click to forward; nothing is forwarded by itself. A lost connection
is made again, waiting longer each time. The service's API key stays in the system keyring (`ports.json` has the
service only); jprq sends it to the service's event port as its own client does, without TLS. The solution keeps its
forwarded ports, stopped; they stop when it closes.

Claude Code's tools: `tunnel_list`, `tunnel_open` (asking you first: it makes the port public) and `tunnel_close`,
through Karvon's own client, so Claude never sees the key. A `jprq`, `ngrok` or `cloudflared` tunnel in Bash is sent to
them.

## This Computer (View > This Computer)

An explorer of this computer, as Docker Explorer's: its sections, Ports, Processes, Resources and Disks (with how many there are) and, at its foot, the CPU,
memory and uptime; a section chosen opens its page in the document well, read again every few seconds while it shows.
**Ports**: the ports it listens on (TCP listening, UDP bound), a process's sockets on several addresses one row (its
addresses in the tooltip): the address (all addresses, this computer only, or which), the process that holds it (name,
pid, user, command line with its secrets hidden; another user's or the system's without its name), Karvon's own marked;
how many there are, how many are yours, how many the network reaches; searched, or yours alone; a port opened in the
browser, its process stopped (asked first). **Processes**: what runs, by its CPU (over the last seconds) or memory, or by
name or pid, each with the ports it listens on, the machine's CPU and memory above; searched, or yours alone; a process
stopped (asked first). **Resources**: the CPU in all and each core's, memory and swap, the last five minutes of both as a
line, each disk's space and each network interface's traffic (a container's virtual cable left out), the uptime.
**Disks**: each disk (its name as the file manager gives it: its label, the computer's name for its root, else its
size; where it is mounted, how full; the system's boot partition left out, as the file manager leaves it), and on Linux those not mounted (a Windows partition, a second disk; not the
system's own boot and recovery ones), mounted by udisks when chosen (the system asks for the password it wants) and
browsed; its files browsed: a folder's files and folders (hidden ones when asked), searched, by name, size or date; its
folders measured, the largest first, to see what took the space (other disks and /proc's kind not entered), and drawn
as **rings** beside them (as the Disk Usage Analyzer's: each ring a level of folders, four deep, each as much of it as
its share; the one pointed at told in the middle, one clicked gone into, the middle back up; a folder gone into within
the one measured is known at once); a folder opened, a **picture** in a page of its own (fitted or at its size, the
folder's others with ← and →), a **video or a sound played in Karvon** by the system's GStreamer (play and pause with
Space, its line to seek, ← and → five seconds, its volume; a video's pictures drawn on the page; a video's **mini
player**, a small window over every other at the screen's corner that plays on while you work, its page closed or not:
dragged, made larger from its corner, its buttons under the pointer, back to its page on a double click), the rest in the
editor, or any of them with the system's program. Where GStreamer is not (Windows, macOS), a video or sound opens with the
system's player.
Claude gets `machine_ports` (all of them, or whether one port is taken, and by what), `machine_processes`,
`machine_resources` and `machine_stop_process` (the user is asked, at the computer); `ss`, `netstat`, `lsof -i`, `ps aux`
and `top -b` are sent to them. Linux reads /proc, macOS lsof and ps, Windows netstat.

## Pipelines (View > Pipelines)

The open repository's CI, as it goes: GitHub Actions' workflow runs (read through your own `gh`, signed in; without
it, a token with the repo and workflow scopes) and GitLab CI's pipelines (gitlab.com's or your company's, found by the
remote; a personal access token, read_api to watch, api to retry and cancel). Tokens stay in the system keyring. The
window lists the checked-out branch's runs (or every branch's), read again every 10 s while one runs and every minute
else, and right after a push; the branch's latest run is in the status bar, and a run that finishes says so. A run
opens as a page: its state, commit, branch, who and how long; its jobs (by stage on GitLab), a job's steps (GitHub's)
and log, colored (GitLab's as it runs, GitHub's once the job is done); Re-run failed jobs, Re-run all, Cancel, a job
again or a manual one started, Open in browser, and Ask Claude to fix a failed run. Nothing is read before a sign-in.

Claude Code's tools: `pipeline_list`, `pipeline_jobs`, `pipeline_log` (the end of a job's log, the failed one's by
default), and, each asking you first, `pipeline_retry` and `pipeline_cancel`. `gh run`, `glab ci` and GitLab's
pipelines API by curl in Bash are sent to them.

## Pull Requests (View > Pull Requests)

The repository's GitHub pull requests and GitLab merge requests (any GitLab host, found by the remote): open, created
by you, waiting for your review, closed or all, read again every two minutes and after a push; the checked-out
branch's own in the status bar. One opens as a page: what it asks, its description, the conversation (comments on
lines with their file and line), the reviewers' say, its checks, its files, each a diff against what the change
started from; Comment, Approve, Request Changes, Merge (a merge commit, squash or rebase; the branch deleted, if you
like), Close, Check Out (a fork's as `pr/N`), Open in Browser, Ask Claude to Review. **New Pull Request** pushes the
branch and proposes it into the default branch. Signed in as the Pipelines are: your own `gh` for GitHub, a token in
the keyring for a GitLab (the same one).
Claude gets `pr_list`, `pr_view` and `pr_diff`, and, asking you, `pr_create`, `pr_comment`, `pr_review` and
`pr_merge`; `gh pr` and `glab mr` in Bash are sent to them.

## HTTP Client (.http files, View > Endpoints Explorer)

Visual Studio's HTTP editor: a `.http` file's requests (between `###` lines: a method and URL, `?` and `&` query lines,
headers, a body) sent from the editor, ▶ beside each or **Send Request** for the one at the caret; the response beside
the file (status, time, size; the body highlighted, JSON indented; its headers; the request as it went out, its
variables put in) and the file's earlier responses. Variables: `@name = value`, `http-client.env.json`'s environments
(`$shared`, and the `.user` file's own values over them; one chosen in the pane), `# @name login` and
`{{login.response.body.$.token}}`, `{{$guid}}`, `{{$randomInt}}`, `{{$timestamp}}`, `{{$datetime}}`,
`{{$processEnv}}`, `{{$dotenv}}`. A development server's own certificate is taken (https://localhost).
The **Endpoints Explorer** lists the solution's ASP.NET Core endpoints by project (controllers' actions with their
routes, minimal APIs' `MapGet`... after their `MapGroup`s, `@page`s), read again when a source is saved; one opens where
it is written or, with **Generate Request**, goes into its project's `.http` file (its host address from
`launchSettings.json`). Claude gets `http_endpoints` and `http_send` (a file's request with its environment, or one of
its own; to localhost at once, elsewhere asking you).

## Postman (View > Postman)

Postman's collections (v2.0, v2.1) and environments, without Postman or an account: those in the open folder
(`*.postman_collection.json`, `*.postman_environment.json`, `*.postman_globals.json`, as Postman exports them), and files
opened from anywhere. **Import** copies collections and environments into Karvon's own folder: they are listed wherever
Karvon is, and stay when the file they came from is gone (a file opened where it is can be imported from its row too). A new
one goes in the folder's `postman` folder, as a v2.1 file Postman imports. What Karvon does not show (ids, protocol options)
stays in the file as it was, and the file keeps its indentation.
**A request** opens as a document: method and URL, its query and path variables (`/orders/:id`) as tables in step with the
URL, Authorization (inherited, bearer, basic, API key, OAuth 2.0, AWS Signature, digest, NTLM), headers, body (form-data with files,
x-www-form-urlencoded, raw, binary, GraphQL), pre-request script, tests, description. **Send** (Ctrl+Enter) sends it as it is
typed, saved or not; Ctrl+S puts it in its collection. What came back: the body (Pretty, Raw, Preview), headers, the tests,
what scripts printed, the cookies, the request as it went out. **Preview** shows a PDF, a Word or Excel file, a picture, a video
or a sound in Karvon's own viewer, by the name its server gave it; an HTML page opens in the browser. **Save Response** writes
it to a file as it came. **Code** shows the request as cURL, the HTTP message, C# (HttpClient), Python (requests) or JavaScript
(fetch), with the environment's values in it as Postman's code has them, to copy. In the tree, **Copy** and **Paste**
(Ctrl+C, Ctrl+V) put a request or a folder in another folder or collection, and **Copy as cURL** copies a request. Claude gets
none of it: a response it sent is kept as text. **A cURL command** pasted in the URL (a browser's Copy as cURL, an API's docs)
becomes the request: its method, URL, headers, body and basic sign-in. **Bulk Edit** shows params, headers and form fields as
`key:value` lines (`//` before one that is off). **Save as Example** keeps what came back with the request in its collection
(its examples are listed under it, and open as its response). **History** lists the requests you sent, the latest first, as
they are written (`{{baseUrl}}/orders`, never an environment's value), with their status; one opens with its response while
Karvon runs. A file changed meanwhile (a checkout) is read again.
**OAuth 2.0** tokens are asked for with **Get New Access Token**: the authorization code (with PKCE or without) and the
implicit grant in your browser, back to a listener of Karvon's on this machine (or the address it ends at pasted, where the
sign-in goes back elsewhere), the password's and the client's own; refreshed when they end. **Cookies** servers set are kept
and sent back to them (Cookies in the window lists them).
**Scripts** run in an interpreter inside Karvon, as in Postman: `pm.test`, `pm.expect` (chai's), `pm.response` (and its
`to.have`, `to.be`), `pm.environment`, `pm.collectionVariables`, `pm.globals`, `pm.variables`, `pm.request`, `pm.sendRequest`,
`pm.execution.setNextRequest` and `skipRequest`, `pm.info`, the older `tests[...]` and `postman.*`; the collection's, the
folders' and the request's, in that order; `pm.cookies` and its jar, `jsonSchema`. `require` gives Postman's libraries
(crypto-js, lodash, moment, ajv, tv4, cheerio, xml2js, csv-parse, uuid, chai) and what scripts use of Node's (buffer, url, path,
querystring, util, assert, events...); `CryptoJS`, `_`, `moment`, `cheerio`, `tv4` and `xml2Json` are there without it. They have
no file, no .NET and no network but `pm.sendRequest`, and 30 seconds. Not there: the visualizer, `postman-collection`.
**Variables** (`{{name}}`): a script's, the environment's, the collection's, the globals', and the dynamic ones (`{{$guid}}`,
`{{$timestamp}}`, `{{$randomEmail}}`...). **An environment's** file keeps its names; its values (what you type, what scripts
set) stay in the sealed part of Karvon's vault, which only the vault's passphrase opens, or until Karvon closes without one. A
file that came with values keeps them until you move them (Move to the Vault). Its values go to its own hosts (those of its
addresses, and any you add): before they go to another, you are asked. The environment in use is chosen above the tree and
kept with the solution.
**Run…** on a collection or a folder runs its requests in their order (or as `setNextRequest` says): iterations, a delay,
stop at a failure, a data file (CSV or JSON, an iteration for each row), each with its status and tests.
Claude gets `postman_collections`, `postman_request`, `postman_environments`, `postman_send` and `postman_run` (to localhost at
once, elsewhere asking you, with where), `postman_save`, `postman_delete` and `postman_set`. **No agent gets an environment**:
Claude and the others have its variables' names and no value, from no tool, script or file, whatever the settings (see
[permissions](permissions.md)). Their requests take its values only when you let agents send with it (off at first), to its
own hosts alone. A call goes only where it was said to go, whatever a script, a variable or a file changed since; a body's
file is the folder's, and none that holds secrets. `newman run` is sent to `postman_run`.

## Kubernetes (View > Kubernetes)

Your clusters through your own `kubectl` and kubeconfig (its auth plugins and all); Karvon names the context in every
command, so kubectl's current one never changes. A context's namespaces (or every one), and in them the deployments,
stateful and daemon sets, jobs, cron jobs, pods, services, ingresses, config maps and secrets (their keys, never their
values), the failing first and counted, read again every ten seconds while the window shows (**Auto Refresh**, on by
default and remembered; off, only Refresh reads them; shown again, at once); the cluster's Argo CD applications and Flux
kustomizations and Helm releases, when it has them. An object opens as a page: its facts, containers, conditions,
events and pods; its logs, following (a container's or all, the run before a crash); its YAML; a shell in a pod.
Restart, Scale, Roll Back, Delete, Port Forward (listed in the window, to open or stop), a cron job run now or
suspended, an app synced or refreshed, Ask Claude; each asks first, in red on a production cluster (by its name).
Nothing is asked of a cluster before the window shows. Claude gets `k8s_contexts`, `k8s_get`, `k8s_describe`,
`k8s_logs` and `k8s_events`, and, asking you, `k8s_restart`, `k8s_scale` and `k8s_delete_pod`; `kubectl get`,
`describe`, `logs`, `rollout restart`, `scale` and `delete pod` in Bash are sent to them.

## MCP Servers (View > MCP Servers)

The MCP servers of every agent's configuration in one tree, this folder's
`.mcp.json`, Claude Code's (every project's and this folder's), Codex's `config.toml` and Gemini CLI's, with Karvon's own
tools first. A server connects when you open it (never at start) and shows its tools, resources and prompts; its page
runs a tool with a form made from its schema, reads a resource, gets a prompt, and logs everything said (its stderr
too). Add and edit servers (a program, with its environment, or a URL, with its headers) in each file's own format,
keeping the rest of it; `${VAR}` stays as written. The Claude Code sessions Karvon starts get the servers you switch on
for them, beside those Claude Code reads itself.

## Skills (View > Skills)

The skills Claude Code loads (the folder's `.claude/skills`, yours, the plugins'), each
with its checks (the name matches its folder and the rules, the description says when to use it, linked files exist,
scripts can run), "Try a prompt" (whether a prompt gives an agent a reason to load it) and its files; New Skill from a
template. The subagents, commands and hooks of the folder and yours. AGENTS.md and GEMINI.md written from CLAUDE.md
(with the folder's skills, which those agents do not load themselves) and kept in step, never over a file written by
hand without asking. A marketplace of skills from GitHub repositories, teams' registries and
[Agensi](https://www.agensi.io) (chosen by source, searched, free or paid) shows what a skill asks for (the tools it
allows, its scripts and their text, the network) before it is installed, updated or removed; Agensi's skills are
licensed to run through Agensi, so "Use in Claude Code" gives Claude Code its MCP server and the skill loads on demand
(a paid one is bought only when you agree).

## Documents (PDF, Word, Excel, PowerPoint)

PDF, Word (.docx, .doc, .odt, .rtf), Excel (.xlsx, .xls, .ods, .csv) and PowerPoint (.pptx) files open in Karvon and
are Claude Code's tools, through document engines in Karvon's own process: [PdfCraft](https://github.com/storytold/pdfcraft),
[WordCraft](https://github.com/storytold/wordcraft), [GridCraft](https://github.com/storytold/gridcraft) and
[DeckCraft](https://github.com/storytold/deckcraft) (MIT or Apache-2.0), headless, in one library built from
`native/documents` and downloaded the first time a document is opened (Tools > Get Tools and Features lists it).

Opened from Solution Explorer or File > Open, a document is a tab of its own: its pages drawn by
[MuCraft](https://github.com/portable-document-format/MuCraft) (MIT, part of Karvon: nothing is downloaded for it), each
while it is in view, as wide as the window or zoomed (Ctrl+wheel), drawn again when the file changes; Open Externally
hands it to the system's program. Besides PDF, Word, Excel and PowerPoint (old formats too) it shows OpenDocument,
Pages, Numbers and Keynote, Visio, CorelDRAW, Publisher, XPS and PostScript, EPUB and other books. A password-protected
one asks for its password in a window of its own. Claude is told the document in front is open, as an editor's file. A
`.csv`, `.md` or `.html` stays in the editor.

- `document_convert` turns any of them into a PDF file, pictures of its pages (Claude sees them, or they are written) or its
  text (plain, Markdown, HTML): an Excel workbook as a PDF, a page to look at, without LibreOffice. What writes a file asks first.

- `document_open` opens a file, or starts a new Word, Excel or PowerPoint document, in memory, and lists its engine's tools.
  A password-protected workbook or Word document (Claude's or a preview's) has Karvon ask you for its password in a
  window of its own (again when it is wrong): it goes to the engine alone, and Claude learns only whether it opened.
- `document_call` runs one of them on it: its text or structure, cells read and written, a page drawn (Claude sees the
  picture), any of the engine's commands. `document_tools` gives one's arguments only when they are needed, so few
  tokens go to tools a session does not use. A command given a parameter it does not have is refused with those it has,
  before anything changes (it would act on what is selected instead), and a batch with a wrong command runs none of it.
- `document_save` writes it, to its own file or to another format by the extension (a .docx or a .pptx as .pdf); it
  asks first, as does a command that names a file. A file another program changed since it was opened is not written over
  unless you want it. `document_close` closes it.
- A `.csv` opened and saved holds what it held: codes with zeros in front, 14-digit numbers and dates stay as written,
  columns of plain numbers add up, and its encoding (Windows-1251 too) is kept. A new Word or Excel document is on A4,
  or on Letter where that is the paper; `05.04.2026` in a cell is the 5th of April. A chart another program made, and
  Claude did not change, stays as it was in the file, with the values of now.

A file Claude opens or saves shows in Karvon (its tab drawn again if it is open), as the other tools' work does.

A script that reads or writes such files with python-docx, openpyxl, python-pptx or pypdf in the command, or
`soffice --convert-to`, is sent to these tools (`document_convert` for the conversion) while "Before the shell" (MCP
Servers > karvon) is on.

## Browser (View > Browser)

Karvon's own Chrome: the installed Google Chrome (or Chromium, or Edge) with a profile of Karvon's, in its own window,
which Claude Code drives. Chrome does not allow remote control of your everyday profile, so this one is Karvon's: the
sites you sign in to there stay signed in, its cookies stay, and Chrome's password manager keeps what you save in it.
Karvon drives it through a pipe only Karvon holds, not a debugging port another program could reach, and it closes with
Karvon (on Windows it has a port on 127.0.0.1, stays open when Karvon closes, and Karvon finds it again the next time).
The Browser window starts and closes it, opens an address, shows its tabs (a click brings one to the front), and keeps
the sign-ins Karvon fills in for Claude.

- `browser_open` opens a page (in a new tab), back, forward, reload; `browser_snapshot` reads the page as an outline (its
  headings, text and controls, each control with a ref), cheaper than a picture; `browser_screenshot` is the picture.
- `browser_click`, `browser_type`, `browser_select` and `browser_press` act on a control by its ref, as the mouse and the
  keyboard do, and wait for a page they open; `browser_wait` waits for a text.
- `browser_logs` is the page's console (errors, dialogs) or its network (each request and its status); `browser_eval`
  runs a script in it; `browser_tabs` lists, chooses and closes tabs.
- `browser_login` signs in with a sign-in saved in the Browser window: Karvon types the password into the page itself, so
  Claude never sees it, and `browser_type` refuses a password field.
- `browser_test` writes the steps Claude took (since it began them again) as a Playwright test: `.ts` or `.js`
  (@playwright/test), `.py` (pytest-playwright) or `.cs` (Microsoft.Playwright.NUnit), each control by its role and name,
  the texts it should show at the end; a sign-in's password is read from an environment variable
  (`GITHUB_COM_PASSWORD`), never written. Test Explorer runs it.

This machine's sites and those open in the browser already go at once; a site not open yet, a form sent, a script and
a sign-in ask first. A confirm or prompt a page shows is turned down, an alert closed, and both said in its console.

## Terminal

Your `$SHELL` in a real pty, in the solution folder; a console app's own console while it runs (see Build and run).

## Bek Preview (View > Bek Preview...)

An app of Bek OS's phone (a WebAssembly component of its world) runs in a document of the document well (beside the editor
and Claude Code's conversation, in view) as the phone runs it, without an emulator: bek-preview, bek-sdk's tool (`cargo install --git https://github.com/bek-family/bek-sdk bek-preview`), draws its
page with the phone's own code. Solution Explorer's **Preview on the Phone** opens an app's component (cargo's
`wasm32-wasip2` build, or a `.wasm` with its `.manifest` beside it), or an app's folder (its `manifest`, and its crate's
`cargo build --target wasm32-wasip2` in its own `target`, its workspace's or `CARGO_TARGET_DIR`). A click taps, a drag or the wheel scrolls, keys
type into the field in focus, Esc is Back; Dark, the phone's language and the page's size change how it shows; a new
build of the component starts it again at once, its store kept (Reset empties it). Its log is beside it, and in Output
(Bek Preview); its elements with their boxes and styles, and its store, are in bek-preview's page in the browser.
Claude Code's `bek_preview_open`, `bek_preview_screen` (with the page's nodes), `bek_preview_act` and `bek_preview_log`
see and use the same preview, and bring its document to the front. Closing the document stops the app.

## Packages

Each language's packages in one Package Manager, as Visual Studio's NuGet one: Browse its registry, the Installed
packages and their Updates, a package's versions and details, Install, Update and Uninstall by the project's own
package manager, from Solution Explorer's menu of its folder or its manifest:

- NuGet: your configured feeds, `dotnet add package` (Manage NuGet Packages...).
- npm: npmjs.com, a `package.json` folder's dependencies or devDependencies, by its npm, pnpm, yarn or bun.
- Cargo: crates.io, a Cargo package's dependencies, dev- or build-dependencies (`cargo add`, `cargo remove`).
- Python: PyPI (a package by its name: pypi.org's search is for browsers), a uv project's dependencies and dependency
  groups (`uv add`, `uv remove`), else `pip` into the folder's virtual environment for its requirements.txt.
- Go: pkg.go.dev's search and the module proxy's versions, go.mod's requirements (`go get module@version`, `@none`).
- Java: Maven Central, a pom.xml's dependencies by their scopes or a build.gradle's (.kts) by their configurations;
  Maven and Gradle have no command that adds one, so Karvon edits the file as it is written.

**A folder whose packages are not installed** (its language server cannot resolve their imports): the first time its
server starts in a session, Karvon asks to install them, and Ctrl+. on such an import offers it too. It runs in Output
(Package Manager), then IntelliSense starts again with the packages. A no is kept with the folder.

- Python: a uv project is synced (`uv sync`). A requirements.txt folder gets a virtual environment (`python3 -m venv`,
  named as its .gitignore leaves one out, else `.venv`) with `pip install -r requirements.txt` into it. A folder that
  already has one gets requirements.txt installed into it (Pyright's `reportMissingImports`).
- JavaScript and TypeScript: a package.json with dependencies and no node_modules is installed by its npm, pnpm, yarn
  or bun (`install`; TypeScript's "Cannot find module", TS2307).
- .NET, Rust, Go, Java and Kotlin need nothing: Roslyn asks for its restore, and cargo, go, Gradle and Maven download
  what the build needs.

## Inline Completions (Tools > Inline Completions)

Off until you turn them on in Tools > Inline Completions: they send the code around the caret to the provider, on
your key. As you type, a moment after you stop (at a line's end, or before only what closes it: brackets, quotes, a semicolon), a
suggestion in gray after the caret: the rest of the line, or the next lines when the caret starts a block or a blank
line, those under the caret's line and the code after them moved down. **Tab** takes it (one undo step), **Ctrl+Right**
its next word, **Escape** dismisses it, as do moving the caret and typing something else; typing what it says keeps the
rest of it. **Alt+\\** asks for one at once. None while IntelliSense's list is open, with several carets or a selection.
The suggestions come from **Claude** through Anthropic's API (Claude Haiku 5.5 by default, which answers fastest and
costs least, or Sonnet 5.5, or Opus 5.5; your API key, kept in the system keyring, else ANTHROPIC_API_KEY's), asked with
little thinking and the API's own fallback model when the one asked declines; or from a **local model through Ollama**
(one that fills in the middle: `ollama pull qwen2.5-coder:1.5b`), so the code stays on the machine. What goes is the
code around the caret: up to 8,000 characters before it and 2,000 after, with the file's path in the folder; nothing of
a file that holds secrets (`.env`, `appsettings*.json`, keys, certificates, credentials). The status
bar says where they come from (and why none came, as Output (Inline Completions) does); clicking it, or Tools > Inline
Completions, changes that, turns them off, or forgets the key. The settings are in `completions.json` beside Karvon's,
never the key.

## Code Map (View > Code Map)

The workspace's map: its files (git's, its submodules' too, without what `.gitignore` leaves out; else the folder's, without
build output and dependencies; those that are not text by their names alone), and each file's declarations as its language
server outlines them (types, their members, functions; with their signatures and their doc comment's first sentence).
It is kept in the solution's own folder (`.vs/…/Karvon/codemap.db`, never in the repository; in Karvon's
own when that cannot be written, and made anew when it is damaged) and kept as
the workspace is: a scan, cheap for files that did not change (their size and time, then their hash), reads again only
what changed, when a file is saved, after a checkout or a commit, every 30 seconds while the window shows, and before
each of Claude's calls, so Claude never reads a map older than the files. Declarations come from language servers that
run already (the map starts none: one would be downloaded the first time); a language's files are read once its server
runs, as when one of its files is opened.
**Search** as you type: declarations and files by the start of any word of their names (`OrderTotals` by "totals" or
"order tot", `Type.Member` by "type member"), their paths, signatures and doc comments ("invoice tax rate"), in any
script, the name itself first; Down goes to the hits, Enter opens one at its line. Below, the tree: folders, files, their
declarations, each with its doc comment.
Claude reads it with `code_map` (a folder's tree with its files' count and what each file declares, or a file's
declarations with their lines) and `code_search` (the search above, best first), before `code_read_symbol` reads what
they found; a command that only lists what the map has (`tree`, `ls -R`, `find` by name or type) is sent to them, before
the shell; one that does anything else with the files, or anything else beside it, is the shell's.

## Claude Code (Ctrl+Esc)

Drives your installed `claude` CLI, so your login, settings and MCP servers apply.
Streamed answers, tool calls with inline diffs, approvals, questions and plans, modes (Bypass permissions among
them) and effort, usage, MCP servers, images, `/` commands and `@` files, past conversations, conversations that
keep working in the background, Remote Control (go on from claude.ai or the Claude app), several accounts (each
`~/.claude-NAME` folder is one beside `~/.claude`, as with `CLAUDE_CONFIG_DIR` in a terminal: chosen, added and signed in
to, by `claude auth login` in the Terminal window, from the header), Ask Claude from Solution Explorer; English, Русский or O‘zbekcha. Old conversations open at their last message, compaction summaries and long
prompts fold; a compacted one shows what follows its last compaction (what Claude works from), the rest a button away.
For long work (Settings > Claude and Agents > Long work): a call not approved within the time you choose (10 minutes at
first) does not run and Claude is told to go on without it (one Telegram asks waits for your answer there); a conversation the usage limit stopped is told to go on when
the limit resets; and Claude Code can compact the conversation at a smaller context than its own (200K–600K tokens).
Karvon's git tools take `repo` in a folder of several repositories.
**The agents talk to each other**: each Karvon window's Claude is on a network of this computer's (a WebSocket on
127.0.0.1, hosted by the first window, then by another when it closes; its key where only you read), named by its folder
(`arche-agent_1`). "Tell the arche agent..." finds it (`agents_list`) and sends it the message (`agent_send`) once you
allow it; it comes there as a prompt, said to be that agent's, after the turn at work, and its answer comes back the same way.
Claude gets Karvon's own tools (`mcp__karvon__*`, an MCP server inside Karvon): the build and the tests (`run_build`,
`build_errors`, `run_tests`, `test_failures`, `test_coverage`), running the app as Ctrl+F5 does (`app_control`: start, stop, restart,
its URLs and output), the debugger where it stopped (`debug_state`, `debug_locals`, `debug_evaluate`,
`debug_control`), the editor (`editor_selection`, `open_document`, `code_diagnostics`,
`find_in_files`), the project by the Code Map (`code_map`: its tree with what each file declares, or a file's
declarations; `code_search`: declarations and files by name or doc comment), the code by what it means,
through the language servers (`code_symbols`: declarations by name;
`code_outline`: a file's declarations with their lines; `code_read_symbol`: a declaration's source by its name, every
overload; `code_definition`: what a name on a line refers to; `code_references`: every use, with the member each is in;
`code_implementations`), in place of grep and reading files by line ranges, the Database Explorer's data sources (`db_connections`, `db_schema`, `db_query`, `db_export`: every row of a query to an Excel, CSV, TSV or JSON file, `db_add_connection`: a connection string of the solution's appsettings as a data source, its password kept by Karvon, `db_explain`),
the solution's containers (`container_list`, `container_logs`, `container_inspect`, `container_restart`,
`compose_up`, `container_remove`) and the Servers (`server_list`, `server_logs`, `server_exec`), with your own
connections and passwords, which it never sees. Reading, building,
testing and stepping run at once; a change asks first, one call at a time (destructive SQL says so), read-only data
sources refuse changes, and secrets in logs and variables are hidden.
Every session Karvon starts (new or resumed) uses them **before the shell**: its system prompt says so, and a Bash
command one of them does (`dotnet build` or `test`, `npm run test`, `psql`, `docker ps`, `ssh` to one of the Servers,
`curl` to Jira's API) is sent to the tool instead, and nothing of that command runs, which Claude is told; the same command again goes through, for what the tools cannot do. A loop that sleeps, or kubectl waiting for a rollout, goes through at once: no tool waits. The row of a command sent to the tools is grey, as nothing failed.
Turned off with **Before the shell** on the karvon page of the MCP Servers window, for the sessions started after.
What Claude may do with them, what asks and what refuses, where your secrets are kept and what can reach them:
[permissions.md](permissions.md).

## Telegram remote control (Settings > Claude and Agents, or its button by Settings)

Your conversations (Claude Code's and the Agents panel's) in a Telegram group of yours, set up in a window (the toolbar's
Telegram button, before Settings, opens it, with a green dot while it is on): a bot's token from @BotFather (checked
with Telegram), a group with Topics on where the bot is an administrator who may manage topics, and a code sent there,
which pairs the group and the person who sent it. Each conversation gets a topic of its own, named by its first prompt.
**A turn leaves one message**: while it works, a message edited without a sound says what it does (working, thinking,
waiting for you, the step it is on, the files it changed); a question comes as a message of its own, with a sound, and
goes once it is answered; when the turn ends, both go, and its answer comes with a sound: how long it took and the files
it changed, then what it did and asked, folded (each step, each question and how it was answered), then the answer, its
Markdown shown as Telegram shows it (a long answer as a file, its start under it). A question has **Allow**, **Allow for
the session** and **Deny**; Claude's questions with options have their options as buttons (ticked, then Done, where
several may be picked), or a text written in the topic as your own answer. A message in a topic is a prompt for its
conversation (one no longer open in Karvon is opened again); `/stop` there stops it; a message in General begins a new
conversation. **Photos and files** go with the prompt their caption is: a photo (or an image sent as a file) as an
image, a text file (a log, code, JSON, up to 100 KB) in the prompt, whole, anything else saved on this machine with the
prompt saying where; several sent at once are one prompt. A question answered in Karvon goes from Telegram too, and one
answered in Telegram closes its card here. Turned off and on again, the questions that still wait are asked there again,
each in its conversation's own topic; the same group paired again keeps its topics, and one deleted there is made again. Karvon hears the person who paired it alone, in that group alone. Karvon's own
questions about a destructive call (a `DROP`, a pod deleted, a command outside the sandbox) are answered there too, with
Karvon's warning over Allow and Deny (once, never for the session); a plan is told there and approved in Karvon. The token, the pairing and the topics are kept in the vault's sealed part, which no agent reaches
(without a vault passphrase, until Karvon closes); what is sent has its secrets hidden. Karvon reaches Telegram (long
polling): nothing reaches Karvon. With several Karvon windows open, one polls the bot and hands each of the others what
is theirs (a question of theirs answered, a message in their conversation's topic, a past conversation of their folder)
over a socket of the user's, where each side proves it knows a key kept in the vault's sealed part; when it closes,
or lets the bot go (forgotten in another window, its token refused, the vault locked), another takes the bot over. The
others follow what one window does within a second (turned off or on, forgotten, set up again, paired with another
group), and a window whose vault is opened after it started polls then, by itself. A message sent while no Karvon was running is not done hours later: Karvon says so. Its
button's menu turns it **off and on** (in every Karvon window): off, what it shows of the turns that run goes, nothing is
told, and a message written there is answered, once, that it is off. Settings keeps answering to Karvon alone, or leaves
out the progress.

## Karvon Studio Installer and updates (Tools > Get Tools and Features)

As Visual Studio Installer: the installed Karvon Studio (its version, how it was installed, its update and the
release's notes), and **Modify**: the modules as **workloads** (languages and tools; one turned on downloads its
components now, one turned off goes when Karvon Studio starts again), their language servers and debuggers as
**individual components** (installed at once, removed when Karvon Studio starts again), **installation locations**,
and the space it all takes. It opens on its own too: `karvon --installer` (Karvon Studio Installer in the menu).

**Updates** come from the GitHub releases (a private repository's through your own `gh`, signed in): checked once a
day as Karvon Studio starts, downloaded, checked against the release's `SHA256SUMS`, and installed as Karvon Studio
closes (or at once with Restart and update; the status bar says when one is there). Each package updates in its own
way: the `.deb` by apt (pkexec asks for your password, so only when you ask), the AppImage and the `.tar.gz` by their
file and folder, the macOS app by its bundle, the Windows installer silently, the `.zip` by its files once Karvon has
exited. Help > Check for Updates checks now; the settings are on the installer's page. A build of the sources does not
update itself.

## Settings (Tools > Settings, Ctrl+,)

Every setting of Karvon's and its modules' in one document (also the cog at the toolbar's right): General (updates, modules,
Settings Sync, the vault, settings.json), Editor (zoom, inlay hints, CodeLens, sticky scroll, the minimap, line blame, the
Markdown preview, inline completions), Run and Debug, Claude and Agents (safety: the secrets, the gateway, the sandboxes and
their folders, the trusted folders; Karvon's tools and their rules; the language), Tool Windows (the skills marketplace, the
memory files, the tunnel service) and Languages (ESLint's folders). The search finds a setting in any page, by its words or
by its name in settings.json. A change is kept at once; one made elsewhere (the View menu, MCP Servers' Karvon page,
Settings Sync) shows there. A module that is off has none. The model, the permission mode and the effort are chosen in the
Claude Code window.

## Settings Sync (Tools > Settings Sync)

The preferences go with you to your other machines, as VS Code's Settings Sync takes them: the editor's (inlay hints,
CodeLens, sticky scroll, the minimap, line blame, zoom, Markdown preview), Claude's, the updates', the modules on and
off, the Skills' sources and the exceptions to break on; not this machine's paths, window, recent lists, installs or
account. They are kept in a folder another tool syncs (Dropbox, Syncthing, OneDrive, a share) or in a secret gist of
your GitHub account (through gh, signed in as it is). Synced when Karvon starts, a moment after one of them changes,
and with Sync Now; two machines' changes merge by setting (what changed here since the last sync stays here's). The
first time, when both sides have settings, you choose whose.

## Layout

Tool windows at the sides as VS Code's activity bar (an icon each, Git with a badge; click the
icon in front to fold the side), drag them to another place on the bar, to dock or to float them. **Git** (Git
Changes, Pull Requests, Pipelines) and **Testing** (Test Explorer, Code Coverage Results) are one icon each, their tool
windows tabs at its bottom as in Visual Studio's panes; each docks and floats as one, and the tab in front is
remembered. The bottom tool windows have Minimize and Auto Hide (Visual Studio's pin) at the right of their tabs:
minimized, they are their tabs only and a tab opens them again; on Auto Hide a tab, or a tool window that is asked
for (Output on a build), shows them over the documents, and a click outside hides them. Tab groups (Window > New Vertical / Horizontal Tab Group),
Window > Split, floating documents, tabs dragged to reorder; documents, groups, layout and startup project are
restored per solution.
Keyboard shortcuts follow Visual Studio (Help > Keyboard Shortcuts).

## Not yet

Debugging Blazor WebAssembly in the browser,
WinForms / WPF designers.
