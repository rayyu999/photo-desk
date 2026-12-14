#!/usr/bin/env bash
# Android's org.json API for a regular JDK. The jar never enters the APK.
set -euo pipefail
cd "$(dirname "$0")"
out=$(mktemp -d)
trap 'rm -rf "$out"' EXIT
jar=${ANDROID_JSON_JAR:-$out/android-json.jar}
if [[ ! -f "$jar" ]]; then
  curl -fsSL https://repo.maven.apache.org/maven2/com/vaadin/external/google/android-json/0.0.20131108.vaadin1/android-json-0.0.20131108.vaadin1.jar -o "$jar"
fi
echo "dfb7bae2f404cfe0b72b4d23944698cb716b7665171812a0a4d0f5926c0fac79  $jar" | sha256sum -c -
javac --release 8 -encoding UTF-8 -d "$out" -cp "$jar" ../../src/io/github/rayyu999/photodesk/Baidu{Api,Http}.java Protocol.java
java -ea -cp "$jar:$out" io.github.rayyu999.photodesk.Protocol
node integration.mjs "$jar:$out"
