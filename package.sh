#!/usr/bin/env bash
# Builds Crucible (NOINSTALL) and writes dist/Crucible-<version>.zip, version from swinfo.json.
# The zip holds one folder, Crucible/, to unzip into <KSP2>/mods/. Needs: zip (or python3), and what build.sh needs.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
VER="$(sed -n 's/.*"version"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' swinfo.json | head -1)"
[ -n "$VER" ] || { echo "no version in swinfo.json" >&2; exit 1; }
NOINSTALL=1 OUT=obj/Crucible.dll ./build.sh
STAGE="obj/package/Crucible"
rm -rf obj/package; mkdir -p "$STAGE/lib" "$STAGE/flights" dist
cp obj/Crucible.dll swinfo.json LICENSE README.md "$STAGE/"
cp lib/Mono.Cecil.dll lib/Mono.Cecil.LICENSE.txt "$STAGE/lib/"
cp flights/* "$STAGE/flights/"
cat > "$STAGE/INSTALL.txt" <<EOT
Crucible $VER - debugging suite for KSP2 Redux mod developers

1. Close the game.
2. Put this whole Crucible folder into <KSP2>/mods/ so that you have <KSP2>/mods/Crucible/Crucible.dll.
   (KSP2 Redux and SpaceWarp 2 must already be installed.)
3. Start the game. Press Ctrl+Alt+C for the Crucible window. crucible.cfg is made on first start.
4. To update: replace the folder's files with the new ones. Keep crucible.cfg and logs/.

Full instructions: README.md. Uninstall: delete the Crucible folder.
EOT
ZIP="dist/Crucible-$VER.zip"
rm -f "$ZIP"
if command -v zip >/dev/null; then (cd obj/package && zip -qr "../../$ZIP" Crucible)
else python3 -I - "$ZIP" <<'PY'
import sys, os, zipfile
with zipfile.ZipFile(sys.argv[1], "w", zipfile.ZIP_DEFLATED) as z:
    for root, _, files in os.walk("obj/package"):
        for f in sorted(files):
            p = os.path.join(root, f); z.write(p, os.path.relpath(p, "obj/package"))
PY
fi
echo "Packaged $ZIP ($(du -h "$ZIP" | cut -f1))"
