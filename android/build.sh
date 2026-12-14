#!/usr/bin/env bash
# Dependency-free APK build with the standard JDK and Android SDK tools.
set -euo pipefail
cd "$(dirname "$0")"
: "${ANDROID_HOME:?Set ANDROID_HOME to your Android SDK directory}"
export PATH="${JAVA_HOME:+$JAVA_HOME/bin:}$ANDROID_HOME/build-tools/${BUILD_TOOLS:-35.0.1}:$PATH"
platform="$ANDROID_HOME/platforms/android-35/android.jar"
out="$(mktemp -d)"
trap 'rm -rf "$out"' EXIT
mkdir -p "$out"/{assets,classes,dex} ../dist
cp ../design/{desk.css,selection.js,thumbnail-size.js,frames.js,settings.js} ../app/ui/desktop.{css,js} web/* "$out/assets/"
sed -e 's/选片台设计稿/选片台/' \
    -e '/^<body>$/r home.html' \
    -e 's|</head>|<link rel="stylesheet" href="desktop.css"><link rel="stylesheet" href="touch.css"></head>|' \
    -e 's|<script src="thumbnail-size.js">|<script src="bridge.js"></script><script src="thumbnail-size.js">|' \
    -e 's|<script src="desk.js"></script>|<script src="touch.js"></script><script src="desktop.js"></script>|' \
    ../design/index.html > "$out/assets/index.html"
manifest=AndroidManifest.xml; apk=../dist/PhotoDesk-Android.apk; extra=()
if [[ "${1:-}" == --test ]]; then
    manifest=tests/AndroidManifest.xml; apk=../dist/PhotoDesk-Tests.apk; extra=(tests/*.java)
fi
aapt2 compile --dir res -o "$out/res.zip"
aapt2 link -I "$platform" --manifest "$manifest" -A "$out/assets" -o "$out/app.apk" "$out/res.zip"
javac -encoding UTF-8 --release 8 -classpath "$platform" -d "$out/classes" src/io/github/rayyu999/photodesk/*.java "${extra[@]}"
jar cf "$out/code.jar" -C "$out/classes" .
d8 --min-api 26 --lib "$platform" --output "$out/dex" "$out/code.jar"
jar uf "$out/app.apk" -C "$out/dex" classes.dex
zipalign -f 4 "$out/app.apk" "$out/aligned.apk"
key="${PHOTO_DESK_KEYSTORE:-$HOME/.android/photo-desk-local.p12}"
if [[ -z "${PHOTO_DESK_KEYSTORE:-}" ]]; then
    export PHOTO_DESK_KEY_PASS=android
    if [[ ! -e "$key" ]]; then
        (umask 077; mkdir -p "$(dirname "$key")"
         keytool -genkeypair -keystore "$key" -storepass:env PHOTO_DESK_KEY_PASS -keyalg RSA -keysize 3072 \
             -alias photodesk -validity 10000 -dname "CN=Photo Desk Local Test")
    fi
fi
apksigner sign --ks "$key" --ks-pass env:PHOTO_DESK_KEY_PASS --out "$apk" "$out/aligned.apk"
apksigner verify --verbose "$apk"
sha256sum "$apk"
