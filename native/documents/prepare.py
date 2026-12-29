#!/usr/bin/env python3
"""The engines Karvon changes, before `cargo build`: each at the commit pinned here, from its repository on GitHub, with
its patch of patches/ on it, in engines/ (not in git). Run it again after a patch or a commit here changes; one that is as
it should be is left alone.

    python3 prepare.py              get and patch what is not as it should be
    python3 prepare.py --diff       write patches/ anew from what was changed in engines/
"""
import hashlib
import pathlib
import re
import shutil
import subprocess
import sys

here = pathlib.Path(__file__).resolve().parent
engines, patches = here / "engines", here / "patches"

COMMITS = {
    "gridcraft": "fde057f8c21eea16e1ec7a8dd20d262f840db02c",
    "wordcraft": "6c6ac698cacabbb41ec71afec47f10dba55bb08c",
    "deckcraft": "4f5607f7642e6d3e796f986ac31717d8a6f5c619",
    # What reads and writes WordCraft's files, at the commit WordCraft pins.
    "craft-libs": "0b8bbaf4c842da2d47de7b3fddd7170ba6115541",
}


def git(folder, *arguments, **options):
    return subprocess.run(["git", "-c", "core.autocrlf=false", *arguments], cwd=folder, check=True, **options)


def crates_of(folder):
    """The crates of a repository by their names: where each one is."""
    found = {}
    for manifest in sorted((folder / "crates").glob("*/Cargo.toml")):
        if name := re.search(r'^name\s*=\s*"([^"]+)"', manifest.read_text(encoding="utf-8"), re.M):
            found[name[1]] = manifest.parent
    return found


def link(name, folder):
    """The dependencies a patched engine takes from here rather than from GitHub: written after the patch, no part of it."""
    manifest = folder / "Cargo.toml"
    text = manifest.read_text(encoding="utf-8")
    if name == "gridcraft":
        # GridCraft's PDF writer with embedded fonts (vendor/gridcraft-pdf/README.md).
        text, n = re.subn(r'^(gridcraft-pdf = \{ path = )"crates/pdf"', r'\1"../../vendor/gridcraft-pdf"', text, flags=re.M)
        assert n == 1, "gridcraft-pdf is no longer a path of GridCraft's workspace"
    elif name == "wordcraft":
        crates = crates_of(engines / "craft-libs")

        def local(match):
            package = re.search(r'package = "([^"]+)"', match[0])
            crate = package[1] if package else match[1]
            return re.sub(r'git = "https://github.com/storytold/craft-libs", rev = "[0-9a-f]+"',
                          f'path = "../craft-libs/crates/{crates[crate].name}"', match[0])

        head, patched = text.split("\n[patch.crates-io]", 1)
        head, n = re.subn(r'^([\w-]+) = \{[^}\n]*git = "https://github.com/storytold/craft-libs", rev = "' + COMMITS["craft-libs"] + r'"[^}\n]*\}',
                          local, head, flags=re.M)
        assert n > 10, "WordCraft pins another commit of craft-libs: put it in COMMITS"
        text = head + "\n[patch.crates-io]" + patched
    else:
        return
    manifest.write_text(text, encoding="utf-8", newline="\n")


def stamp(name):
    patch = patches / f"{name}.patch"
    made = hashlib.sha256(COMMITS[name].encode() + patch.read_bytes() + pathlib.Path(__file__).read_bytes())
    return made.hexdigest()


def prepare(name):
    folder, done = engines / name, engines / f"{name}.done"
    if done.exists() and done.read_text() == stamp(name):
        print(f"{name}: as it should be")
        return
    shutil.rmtree(folder, ignore_errors=True)
    folder.mkdir(parents=True)
    git(folder, "init", "-q")
    git(folder, "remote", "add", "origin", f"https://github.com/storytold/{name}")
    git(folder, "fetch", "-q", "--depth", "1", "origin", COMMITS[name])
    git(folder, "checkout", "-q", "FETCH_HEAD")
    git(folder, "apply", "--whitespace=nowarn", str(patches / f"{name}.patch"))
    link(name, folder)
    done.write_text(stamp(name))
    print(f"{name}: {COMMITS[name][:12]} with patches/{name}.patch")


def diff(name):
    folder = engines / name
    # Cargo.toml is link()'s.
    made = git(folder, "diff", "HEAD", "--", "crates", capture_output=True).stdout
    (patches / f"{name}.patch").write_bytes(made)
    (engines / f"{name}.done").write_text(stamp(name))
    print(f"patches/{name}.patch: {len(made)} bytes")


for engine in ("craft-libs", "gridcraft", "wordcraft", "deckcraft"):
    (diff if "--diff" in sys.argv[1:] else prepare)(engine)
