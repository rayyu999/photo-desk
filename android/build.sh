#!/usr/bin/env bash
# APK build with the standard JDK, Android SDK tools, and pinned SMB2/3 client jars.
set -euo pipefail
cd "$(dirname "$0")"
: "${ANDROID_HOME:?Set ANDROID_HOME to your Android SDK directory}"
export PATH="${JAVA_HOME:+$JAVA_HOME/bin:}$ANDROID_HOME/build-tools/${BUILD_TOOLS:-35.0.1}:$PATH"
platform="$ANDROID_HOME/platforms/android-35/android.jar"
libs="${PHOTO_DESK_LIBS:-$HOME/.cache/photodesk-android/libs}"
mkdir -p "$libs"
ensure_jar() {
    local file="$libs/$1" sha="$2" url="$3"
    if [[ ! -f "$file" ]] || ! echo "$sha  $file" | sha256sum -c - >/dev/null 2>&1; then
        curl -fsSL --retry 3 -o "$file.tmp" "$url"
        echo "$sha  $file.tmp" | sha256sum -c - >/dev/null
        mv "$file.tmp" "$file"
    fi
}
ensure_jar smbj-0.13.0.jar d9a2fb2585ec2f62d2689b894e0b98f30ac694d3da18509dbd99ed60959ab093 https://repo1.maven.org/maven2/com/hierynomus/smbj/0.13.0/smbj-0.13.0.jar
ensure_jar asn-one-0.6.0.jar e4f70fd92849b52240048b8ebace0c9a17d3bb7b9c882b3c7778cec3458495f5 https://repo1.maven.org/maven2/com/hierynomus/asn-one/0.6.0/asn-one-0.6.0.jar
ensure_jar mbassador-1.3.0.jar f065031a490c88c9b20d34f3c9c4eb6e0dffe329c090788c383574e1ac7c6bba https://repo1.maven.org/maven2/net/engio/mbassador/1.3.0/mbassador-1.3.0.jar
ensure_jar slf4j-api-2.0.9.jar 0818930dc8d7debb403204611691da58e49d42c50b6ffcfdce02dadb7c3c2b6c https://repo1.maven.org/maven2/org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.jar
jars=("$libs/smbj-0.13.0.jar" "$libs/asn-one-0.6.0.jar" "$libs/mbassador-1.3.0.jar" "$libs/slf4j-api-2.0.9.jar")
cp_libs=$(IFS=:; echo "${jars[*]}")
out="$(mktemp -d)"
trap 'rm -rf "$out"' EXIT
mkdir -p "$out"/{assets,classes,dex} ../dist
cp ../design/{desk.css,selection.js,gear-art.js,film-art.js,film.js,gear.js,map.js,map-data.js,map.css,thumbnail-size.js,frames.js,editors.js,settings.js,tags.js,rolls.js} ../app/ui/desktop.{css,js} web/* "$out/assets/"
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
javac -encoding UTF-8 --release 8 -classpath "$platform:$cp_libs" -d "$out/classes" src/org/bouncycastle/util/*.java src/io/github/rayyu999/photodesk/*.java ${extra[@]+"${extra[@]}"}
jar cf "$out/code.jar" -C "$out/classes" .
d8 --min-api 26 --lib "$platform" --output "$out/dex" "$out/code.jar" "${jars[@]}"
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
