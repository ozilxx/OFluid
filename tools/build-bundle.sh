#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

dotnet build OFluid.csproj -c Release -p:EnableWindowsTargeting=true

BUNDLE="$ROOT/dist/OFluid.bundle"
rm -rf "$BUNDLE"
mkdir -p "$BUNDLE/Contents/net48" "$BUNDLE/Contents/net8" "$BUNDLE/Contents/net10"
cp "$ROOT/bundle/PackageContents.xml" "$BUNDLE/PackageContents.xml"

for pair in "net48:net48" "net8.0-windows:net8" "net10.0-windows:net10"; do
  tfm="${pair%%:*}"
  out="${pair##*:}"
  src="$ROOT/bin/Release/$tfm"
  dst="$BUNDLE/Contents/$out"
  find "$src" -maxdepth 1 -type f ! -name '*.pdb' -exec cp {} "$dst/" \;
  cp -r "$src/Catalogs" "$dst/Catalogs"
done

echo "Bundle ready: $BUNDLE"
