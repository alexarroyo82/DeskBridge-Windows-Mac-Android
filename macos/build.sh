#!/bin/bash
set -Eeuo pipefail

umask 077
cd -P "$(dirname "$0")"
if [[ "$(uname -s)" != Darwin || "$(uname -m)" != arm64 ]]; then
    echo "Build this source on Apple Silicon macOS." >&2
    exit 1
fi

# Give each signed executable a new inode and keep generated files together.
# Output from Apple tools and the self-test goes directly to Terminal.
build_root=$(mktemp -d "$HOME/Library/Caches/DeskBridge-build238.XXXXXXXX")
log="$build_root/native-build.log"
printf 'Build folder: %s\n' "$build_root"
phase="creating the milestone log"

failed() {
    local status=$1
    trap - ERR
    printf 'Build stopped during %s (exit status %d).\n' "$phase" "$status" >&2
    if ! printf 'FAILED %s status=%d\n' "$phase" "$status" >> "$log"; then
        printf 'The milestone log also could not be written. Keep the Terminal output.\n' >&2
    fi
    exit "$status"
}
trap 'failed "$?"' ERR

begin() {
    phase=$1
    local stamp
    stamp=$(date -u '+%Y-%m-%dT%H:%M:%SZ')
    printf '%s  %s\n' "$stamp" "$phase"
    if ! printf '%s  %s\n' "$stamp" "$phase" >> "$log"; then
        printf 'Cannot write the build milestone log. Build stopped before %s.\n' "$phase" >&2
        exit 74
    fi
}

begin "preparing the build"
mkdir -p "$build_root/module-cache" "$build_root/tmp"
export TMPDIR="$build_root/tmp/"
export CLANG_MODULE_CACHE_PATH="$build_root/module-cache"
compiler="$(xcrun --no-cache --find swiftc)"
sdk="$(xcrun --no-cache --sdk macosx --show-sdk-path)"
echo "Compiler: $compiler"
echo "SDK: $sdk"
"$compiler" --version
app="$build_root/DeskBridge Mac.app"
mkdir -p "$app/Contents/MacOS"
cp Info.plist "$app/Contents/Info.plist"
begin "Swift compilation"
"$compiler" -parse-as-library -import-objc-header "$PWD/DeskBridgeMac/FileDescriptors.h" -sdk "$sdk" -module-cache-path "$CLANG_MODULE_CACHE_PATH" \
  -swift-version 5 -j 2 -O -target arm64-apple-macos14.0 DeskBridgeMac/*.swift \
  -framework AppKit -framework CoreGraphics -framework ApplicationServices \
  -framework ScreenCaptureKit -framework Network -framework Security -framework CryptoKit \
  -framework ImageIO -framework UniformTypeIdentifiers -framework ServiceManagement -framework Carbon \
  -o "$app/Contents/MacOS/DeskBridgeMac"
begin "preparing the native app icon"
mkdir -p "$app/Contents/Resources" "$build_root/DeskBridge.iconset"
xcrun swift -module-cache-path "$CLANG_MODULE_CACHE_PATH" ../package/Artwork.swift ../package/DeskBridge.ico "$build_root"
iconutil -c icns "$build_root/DeskBridge.iconset" -o "$app/Contents/Resources/DeskBridge.icns"
begin "ad-hoc signing"
codesign --force --sign - --identifier local.deskbridge.mac2 "$app"
begin "strict signature verification"
codesign --verify --strict --verbose=2 "$app"
begin "native self-test"
"$app/Contents/MacOS/DeskBridgeMac" --self-test "$PWD/Tests/ProtocolVectors.json"

begin "packaging the tested app"
archive="$build_root/DeskBridge-2.5.0-mac238-macos-arm64.zip"
partial="$build_root/verified-app.partial.zip"
ditto -c -k --sequesterRsrc --keepParent "$app" "$partial"
digest=$(shasum -a 256 "$partial")
begin "publishing the verified archive"
mv "$partial" "$archive"
printf 'Verified app ZIP: %s\nSHA-256: %s\n' "$archive" "${digest%% *}"
