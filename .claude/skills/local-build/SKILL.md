---
name: local-build
description: Build a local .deb of Karvon Studio for the maintainer to install and try before a release (version <last release>+N). Use when asked for a test build, a local deb, "o'rnatib ko'ray", or to try a change in the real app.
---

# A local test build

The maintainer tries changes in the installed Karvon before they are released. Build a `.deb` from the working tree,
without committing anything:

```bash
V=$(git describe --tags --abbrev=0 | sed 's/^v//')     # the last release
N=1                                                     # the next local number for this V
D=<scratch>/local-$V-<topic>                            # a scratch folder outside the repository
rm -rf $D && mkdir -p $D
timeout 900 nice -n 5 dotnet publish src/Karvon -c Release -r linux-x64 --self-contained -o $D/out -p:Version=$V \
  -nodeReuse:false -m:2 -v q -nologo 2>&1 | grep -E " error " | head -3
deploy/linux/package.sh $D/out "$V+$N" $D/dist 2>&1 | grep "\.deb"
```

- **The version:** `X.Y.Z+N` sorts above the release `X.Y.Z` and below the next one, so the next release replaces it.
  Count N up from the last local build given for this version: `dpkg-query -W -f '${Version}\n' karvon-studio` shows
  the installed one.
- **What to give the maintainer:** the install command with the full path, for example
  `sudo apt install /full/path/to/karvon-studio_X.Y.Z+N_amd64.deb`.
- **What not to do:** don't install it yourself, and don't start or stop the maintainer's running Karvon windows. Say
  that the open windows need a restart to run the new build.
- **Tests:** build and run the tests that cover the change first (see the `run-tests` skill).
