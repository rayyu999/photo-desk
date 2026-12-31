#!/bin/bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APP="$ROOT/dist/PhotoDesk.app"
DMG=""
MAKE_DMG=0
ARCH="$(uname -m)"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --dmg)
      MAKE_DMG=1
      if [[ $# -gt 1 && "${2}" != --* ]]; then
        DMG="$2"
        shift 2
      else
        shift
      fi
      ;;
    *)
      APP="$1"
      shift
      ;;
  esac
done

SRC="$ROOT/mac/Sources"
RES="$APP/Contents/Resources/assets"
SDK="$(xcrun --show-sdk-path 2>/dev/null || echo /Library/Developer/CommandLineTools/SDKs/MacOSX.sdk)"

rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$RES"

for f in index.html desk.css map.css thumbnail-size.js selection.js gear-art.js film-art.js film.js gear.js map.js map-data.js settings.js frames.js editors.js tags.js rolls.js; do
  cp "$ROOT/design/$f" "$RES/$f"
done
for f in home.html home.css home.js desktop.css desktop.js; do
  cp "$ROOT/app/ui/$f" "$RES/$f"
done
cp "$ROOT/mac/Info.plist" "$APP/Contents/Info.plist"
cp "$ROOT/mac/AppIcon.icns" "$APP/Contents/Resources/AppIcon.icns"

swiftc -O -swift-version 5 -sdk "$SDK" -target "${ARCH}-apple-macos12.0" \
  -framework Cocoa -framework WebKit -framework ImageIO -framework UniformTypeIdentifiers -framework CoreGraphics \
  -o "$APP/Contents/MacOS/PhotoDesk" "$SRC"/*.swift

if command -v codesign >/dev/null 2>&1; then
  codesign --force --sign - "$APP"
fi
echo "Built $APP"

if [[ "$MAKE_DMG" -eq 1 ]]; then
  DMG="${DMG:-$ROOT/dist/PhotoDesk-macOS-${ARCH}.dmg}"
  STAGE="$(mktemp -d)"
  trap 'rm -rf "$STAGE"' EXIT
  ditto "$APP" "$STAGE/$(basename "$APP")"
  ln -s /Applications "$STAGE/Applications"
  mkdir -p "$(dirname "$DMG")"
  rm -f "$DMG"
  hdiutil create -volname "Photo Desk" -srcfolder "$STAGE" -ov -format UDZO -imagekey zlib-level=9 "$DMG" >/dev/null
  hdiutil verify "$DMG" >/dev/null
  echo "Built $DMG"
fi
