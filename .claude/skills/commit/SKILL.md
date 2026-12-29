---
name: commit
description: Commit and push Karvon changes the way the maintainer wants - only when asked, one commit per topic, files staged by name, nothing private in a public repository. Use when asked to commit, push, or "commit push qil".
---

# Committing in Karvon

## When

- **Only on request:** commit or push only when the maintainer asks for it in that message ("commit qil", "commit push
  qil", "commit push release"). Never on your own, and never as a side effect of other work.
- **Pushing:** push the working branch. Push `main` only as part of a release (see the `release` skill).

## What

- **One commit per topic,** that is, per change a user would see. A file that holds hunks of two topics is staged by
  hunk. Interactive `git add -p` is not available, so cut the file's diff into hunks and stage the right ones with
  `git apply --cached <patch>`.
- **Stage files by name.** Never `git add -A` or `git add .`.
- **`ROADMAP.md` stays uncommitted:** it holds the maintainer's local notes.
- **Never stage a file you did not change.** The maintainer may have local edits (to `README.md`, say), and the
  untracked `dist/` and `*.code-workspace` are not Karvon's.
- **Green first:** the tests for the change pass, and before a release the full suite is green (see the `run-tests`
  skill).

## How

- **The subject** says what changed for the user, for example "Docker: a read that keeps failing is said once, and WSL's
  commands end with their timeout". Not "fix bug".
- **The body** is a few short lines or bullets: what was wrong, what is done now.
- **The last line** is the attribution trailer the session gives (`Co-Authored-By: ...`).

## Public repository

`karvon-studio/karvon` is public. Nothing private goes into code, tests, fixtures, docs, commit messages or release
notes:

- names, paths, files or hosts of the maintainer's private or work projects;
- internal hosts, e-mail addresses, tokens, keys or passwords.

Use neutral names in tests and examples (`shop`, `karvon-test`, `example.com`). If you are unsure whether something is
private, leave it out and ask.
