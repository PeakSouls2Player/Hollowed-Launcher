#!/usr/bin/env bash
# Builds the installer from an exported launcher folder with NSIS 3 (apt install nsis; also runs on Windows' makensis).
#   tools/installer/build-installer.sh <version> <exported launcher folder> <out dir>
set -euo pipefail
ver=$1; stage=$(realpath "$2"); out=$(realpath "$3")
here=$(cd "$(dirname "$0")" && pwd); root=$(cd "$here/../.." && pwd)
work=$(mktemp -d)
mkdir -p "$work/stage"
cp -r "$stage/." "$work/stage/"
cp "$root/src/DSCollection.Launcher/icon.ico" "$work/icon.ico"
# The uninstaller deletes exactly the installed top-level entries.
{
  for p in "$work/stage"/* "$work/stage"/.[!.]*; do
    [ -e "$p" ] || continue
    n=$(basename "$p")
    if [ -d "$p" ]; then echo "  RMDir /r \"\$INSTDIR\\$n\""; else echo "  Delete \"\$INSTDIR\\$n\""; fi
  done
} > "$work/uninstall-files.nsh"
cp "$here/DSCollection.nsi" "$here/restore-dups.ps1" "$work/"
makensis -V2 -DVERSION="$ver" -DSTAGE="$work/stage" -DOUTFILE="$out/DSCollection-$ver-setup.exe" "$work/DSCollection.nsi"
rm -rf "$work"
ls -l "$out/DSCollection-$ver-setup.exe"
