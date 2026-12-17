#!/bin/bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APP="${1:-$ROOT/dist/PhotoDesk.app}"
SRC="$ROOT/mac/Sources"
RES="$APP/Contents/Resources/assets"
SDK="$(xcrun --show-sdk-path 2>/dev/null || echo /Library/Developer/CommandLineTools/SDKs/MacOSX.sdk)"
ARCH="$(uname -m)"

rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$RES"

for f in index.html desk.css map.css thumbnail-size.js selection.js gear-art.js gear.js map.js map-data.js settings.js frames.js editors.js tags.js; do
  cp "$ROOT/design/$f" "$RES/$f"
done
for f in home.html home.css home.js desktop.css desktop.js; do
  cp "$ROOT/app/ui/$f" "$RES/$f"
done
cp "$ROOT/mac/Info.plist" "$APP/Contents/Info.plist"

swiftc -O -swift-version 5 -sdk "$SDK" -target "${ARCH}-apple-macos12.0" \
  -framework Cocoa -framework WebKit -framework ImageIO -framework UniformTypeIdentifiers -framework CoreGraphics \
  -o "$APP/Contents/MacOS/PhotoDesk" "$SRC"/*.swift

if command -v codesign >/dev/null 2>&1; then
  codesign --force --sign - "$APP"
fi
echo "Built $APP"
