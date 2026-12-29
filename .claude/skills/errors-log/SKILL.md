---
name: errors-log
description: Investigate what Karvon itself reported - "Something went wrong, and Karvon went on", "the window did not answer", an issue's error - from Karvon's errors.log, grouped by cause, and fix it at its source. Use for bug reports, GitHub issues and status bar errors.
---

# Karvon's own errors

## Where they are

`errors.log` is in Karvon's settings folder. `KARVON_CONFIG_DIR` overrides it.

- **Linux and macOS:** `~/.config/karvon/errors.log`
- **Windows:** `%APPDATA%\karvon\errors.log`

The text is written with its secrets hidden. Still, read only the entries the question needs.

## What is written there

- **`Caught, Karvon Studio went on: <exception>`** is an exception nothing caught: a command's, or a task's that
  nothing awaited ("A Task's exception(s) were not observed..."). The status bar shows it as "Something went wrong, and
  Karvon went on: ...". The cause is the inner exception (`--->`) and its first `at Karvon.` frame.
- **`The window did not answer for N s: It waited in <method>`** is the UI watchdog (`UiWatchdog.cs`): the window's
  thread stack while it did not answer. The status bar shows "the window did not answer for N s, waiting in ...".

## Grouping them

Many entries come from a handful of causes. Group them before reading them one by one:

```bash
python3 -I - <<'EOF'
import re, os, collections
t = open(os.path.expanduser('~/.config/karvon/errors.log'), encoding='utf-8', errors='replace').read()
entries = re.split(r'\n\n(?=\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} )', t)
c = collections.Counter(); last = {}
for e in entries:
    m = re.search(r'---> ([^\n]+)', e)
    inner = re.sub(r'\d+', 'N', m.group(1) if m else e.split('\n')[0][20:])[:110]
    frames = [re.sub(r' in /.*', '', l.strip())[3:] for l in e.split('\n') if l.strip().startswith('at Karvon.')]
    k = (inner, frames[0][:120] if frames else ''); c[k] += 1; last[k] = e[:16]
for k, n in c.most_common(): print(f'{n:4} last {last[k]} | {k[0]} | {k[1]}')
EOF
```

## Reading them right

- **The time:** a GitHub issue's time is UTC, while the log's is local. Match the two to find the entry the issue shows.
- **Since when:** check whether the cause still happens. Compare its last entry with the release that fixed it
  (`git log --tags --simplify-by-decoration --format='%ci %d'`).
- **One text, several causes:** the same status bar text can come from different causes. Ask or check which one the
  maintainer means.
- **Windows signs:** `docker --exec docker ...` or `wsl` in a message means Karvon on Windows, with Docker or Claude Code
  in WSL. That log is on the Windows machine.

## Fixing them

Fix the cause where it happens, not by hiding the report:

- catch the failure that is expected there, for example a server or CLI that went away, or a keyring that does not
  answer;
- say it in the window it belongs to;
- do slow work off the window's thread;
- leave no `_ = SomethingAsync()` whose failure nobody observes.

Each fix gets a test that fails without it (see the `run-tests` skill).
