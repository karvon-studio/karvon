#!/usr/bin/env bash
# The snap of Karvon Studio, built here with snapd's own snap pack (no snapcraft, LXD or Multipass): the same snap
# snapcraft.yaml beside this file makes from the release's .tar.gz, from a published Karvon instead. Run locally:
#   dotnet publish src/Karvon -c Release -r linux-x64 --self-contained -o out -p:Version=1.2.3
#   deploy/snap/package.sh out 1.2.3 dist
# Try it without the store: sudo snap install --dangerous --classic dist/karvon-studio_1.2.3_amd64.snap
set -euo pipefail

SRC=$(realpath "$1")
VERSION=$2
DIST=$(mkdir -p "$3" && realpath "$3")
HERE=$(cd "$(dirname "$0")" && pwd)
ASSETS=$(realpath "$HERE/../../src/Karvon.Core/Assets")
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT

if [[ ! -x "$SRC/Karvon" ]]; then
  echo "$SRC/Karvon not found: publish Karvon first (see the header of this script)" >&2
  exit 1
fi

# As snapcraft.yaml lays it out: the app (as the .tar.gz has it, its icons beside it) marked a snap, the launcher,
# the menu entry.
ROOT=$WORK/root
mkdir -p "$ROOT/app" "$ROOT/bin" "$ROOT/meta/gui"
cp -a "$SRC/." "$ROOT/app/"
install -m 644 "$ASSETS/karvon.png" "$ASSETS/karvon.svg" "$ROOT/app/"
echo snap > "$ROOT/app/karvon-distribution"
install -m 755 "$HERE/karvon" "$ROOT/bin/karvon"
install -m 644 "$HERE/karvon-studio.desktop" "$ROOT/meta/gui/karvon-studio.desktop"
install -m 644 "$ASSETS/karvon.png" "$ROOT/meta/gui/icon.png"
chmod -R u=rwX,go=rX "$ROOT"
chmod 755 "$ROOT/app/Karvon" "$ROOT/bin/karvon"

# meta/snap.yaml: snapcraft.yaml's fields (JSON is YAML too), with the version given.
python3 -I - "$HERE/snapcraft.yaml" "$VERSION" > "$ROOT/meta/snap.yaml" <<'PY'
import json, sys, yaml
spec = yaml.safe_load(open(sys.argv[1], encoding="utf-8"))
snap = {key: spec[key] for key in ("name", "title", "summary", "description", "license", "base", "grade", "confinement")}
snap["version"] = sys.argv[2]
snap["architectures"] = list(spec["platforms"])
snap["apps"] = {name: {"command": app["command"]} for name, app in spec["apps"].items()}
print(json.dumps(snap, indent=2))
PY

snap pack "$ROOT" "$DIST" >/dev/null
echo "$DIST/karvon-studio_${VERSION}_amd64.snap"
