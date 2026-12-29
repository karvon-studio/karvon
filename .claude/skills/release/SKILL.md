---
name: release
description: Release a new Karvon Studio version (vX.Y.Z on GitHub) - push, local Linux and Windows builds, tag, the macOS run, release notes, checksums. Use when the maintainer says "release", "release chiqar", "commit push release" or asks for a new version.
---

# Releasing Karvon Studio

"release chiqar" (or "release") means all of the steps below, macOS included. Do not ask about any of them. If the
auto-mode classifier blocks a step, say so once and stop.

Releases are built on this machine, never by CI. Only the macOS packages, which need a Mac, come from GitHub Actions.
Every Actions run counts against the maintainer's minutes even though the repository is public: one `macos.yml` run per
release, watched by one background `gh run watch`, never polled in a loop. Only `macos.yml` and `documents.yml` exist,
both `workflow_dispatch`.

## 0. Before

- What ships is committed (see the `commit` skill) and the full suite is green (see the `run-tests` skill).
- The version is the last tag's patch + 1 (`git describe --tags --abbrev=0`), unless the maintainer names another.
- Work in a scratch folder outside the repository (the session's scratchpad when it has one), called `$W` below.

## 1. Push

`main` is kept equal to the working branch (`design/vectorcraft` at the time of writing):

```bash
git branch -f main design/vectorcraft
git push origin design/vectorcraft main
```

## 2. Build Linux and Windows

```bash
V=1.2.3; W=<scratch>/rel-$V
rm -rf $W && mkdir -p $W/dist $W/inno/out
nice -n 5 dotnet publish src/Karvon -c Release -r linux-x64 --self-contained -o $W/linux -p:Version=$V -nologo -nodeReuse:false
deploy/linux/package.sh $W/linux $V $W/dist          # .deb and .tar.gz (no AppImage: see below)
nice -n 5 dotnet publish src/Karvon -c Release -r win-x64 --self-contained -o $W/win -p:Version=$V -nologo -nodeReuse:false
```

Windows `.zip`: the `karvon-distribution` marker beside the program says how it was installed (`AppInstall.cs`), so it is
`zip` inside the zip and `setup` inside the installer:

```bash
printf zip > $W/win/karvon-distribution
python3 - "$W" "$V" <<'EOF'
import os, sys, zipfile
w, v = sys.argv[1], sys.argv[2]; src = os.path.join(w, 'win'); out = os.path.join(w, 'dist', f'karvon-studio-{v}-win-x64.zip')
with zipfile.ZipFile(out, 'w', zipfile.ZIP_DEFLATED) as z:
    for root, _, files in os.walk(src):
        for f in files:
            p = os.path.join(root, f); z.write(p, os.path.relpath(p, src))
EOF
printf setup > $W/win/karvon-distribution
cp deploy/windows/karvon.iss deploy/windows/karvon.ico $W/inno/
nice -n 5 docker run --rm -v $W/inno:/work -v $W/win:/work/src amake/innosetup:innosetup6 /DAppVersion=$V \
  '/DSourceDir=Z:\work\src' '/DOutputDir=Z:\work\out' '/DIconFile=Z:\work\karvon.ico' karvon.iss
rm -f $W/win/karvon-distribution
cp $W/inno/out/Karvon-Studio-$V-Setup.exe $W/dist/
(cd $W/dist && sha256sum Karvon-Studio-$V-Setup.exe karvon-studio-$V-linux-x64.tar.gz karvon-studio-$V-win-x64.zip karvon-studio_${V}_amd64.deb > SHA256SUMS)
dpkg-deb -f $W/dist/karvon-studio_${V}_amd64.deb Version
```

The Inno Setup container is a throwaway (`--rm`); never touch the maintainer's own containers.

## 3. Tag, the macOS run, the release

```bash
git tag -a v$V -m "Karvon Studio $V" <sha>
git push origin v$V
gh workflow run macos.yml --ref main -f tag=v$V
gh release create v$V --verify-tag --title "Karvon Studio $V" --notes-file $W/notes-$V.md \
  $W/dist/karvon-studio_${V}_amd64.deb $W/dist/karvon-studio-$V-linux-x64.tar.gz \
  $W/dist/karvon-studio-$V-win-x64.zip $W/dist/Karvon-Studio-$V-Setup.exe $W/dist/SHA256SUMS
```

## 4. Watch the macOS run once

```bash
id=$(gh run list -R karvon-studio/karvon -w macos.yml -L 1 --json databaseId --jq '.[0].databaseId')
gh run watch $id -R karvon-studio/karvon --interval 60 --exit-status    # in the background, once
```

A job cancelled because no runner was free: `gh run rerun $id --failed`, once.

## 5. Add the macOS files, write the checksums again, check them

```bash
rm -rf $W/mac && mkdir -p $W/mac && gh run download $id -R karvon-studio/karvon -D $W/mac
cp $W/mac/*/* $W/dist/
(cd $W/dist && sha256sum Karvon-Studio-$V-Setup.exe Karvon-Studio-$V-arm64.dmg Karvon-Studio-$V-x64.dmg \
  karvon-studio-$V-linux-x64.tar.gz karvon-studio-$V-win-x64.zip karvon-studio-arm64.rb karvon-studio-x64.rb \
  karvon-studio_${V}_amd64.deb > SHA256SUMS)
gh release upload v$V $W/dist/Karvon-Studio-$V-arm64.dmg $W/dist/Karvon-Studio-$V-x64.dmg $W/dist/karvon-studio-arm64.rb $W/dist/karvon-studio-x64.rb
gh release upload v$V $W/dist/SHA256SUMS --clobber
rm -rf $W/check && mkdir -p $W/check && gh release download v$V -p SHA256SUMS -D $W/check --clobber && cmp $W/check/SHA256SUMS $W/dist/SHA256SUMS
gh release view v$V --json assets --jq '.assets[] | "\(.name) \(.size)"'    # 9 files
```

## 6. Report

Say what shipped, and give the install line:

```bash
cd /tmp && gh release download v$V -R karvon-studio/karvon -p 'karvon-studio_'$V'_amd64.deb' --clobber && sudo apt install ./karvon-studio_${V}_amd64.deb
```

## Release notes

They are for Karvon's users, the people who install it, not for its developers. Before writing them, tell the maintainer
in one line who they are written for. Follow the last release's shape (`gh release view v<last> --json body --jq .body`):

- a first line: "Karvon Studio X.Y.Z" and what it brings, in one sentence;
- a `##` section per feature or fix, in plain words: what the user sees and does, the menu paths in bold;
- the `## Install` table from the last notes, with the version changed;
- the last line: `**Full Changelog**: https://github.com/karvon-studio/karvon/compare/v<last>...v<new>`.

## Not done

- No AppImage unless the maintainer asks: `appimagetool` is not installed, and it is not downloaded without asking.
- Never let a tag's CI build or publish a release.
- The old `v0.3.1` draft release stays.
