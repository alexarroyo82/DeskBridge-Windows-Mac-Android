#!/bin/bash
# Developer ID mode contacts Apple's timestamp and notary services.
# Never pass an installed app. Build a new, disposable product first.
set -Eeuo pipefail
umask 077
cd -P "$(dirname "$0")"
[[ $(uname -s) == Darwin && $(uname -m) == arm64 ]] || exit 64
[[ $# == 1 ]] || exit 64
case "$1" in
  --preview) release=0 ;;
  --approved-developer-id-and-notary)
    release=1
    : "${DESKBRIDGE_DEVELOPER_ID:?approved Developer ID Application identity required}"
    : "${DESKBRIDGE_NOTARY_PROFILE:?approved notarytool profile name required}"
    [[ $DESKBRIDGE_DEVELOPER_ID == "Developer ID Application: "* ]] || exit 64 ;;
  *) exit 64 ;;
esac
work=$(mktemp -d "$HOME/Library/Caches/DeskBridge-DMG.XXXXXXXX")
echo "DeskBridge packaging folder $work"
mount="$work/volume"
mkdir "$mount"
attached=0
detach() {
    if (( attached )); then
        hdiutil detach "$mount" || { echo "Eject only $mount in Finder" >&2; return 1; }
        attached=0
    fi
}
trap detach EXIT
trap 'exit 130' INT TERM
# The native build retains its own per-phase log. Do not pipe the self-test
# through tee or obscure the failing compiler or self-test status.
bash ../macos/build.sh > "$work/native.log" || { cat "$work/native.log" >&2; exit 1; }
cat "$work/native.log"
build=$(sed -n 's/^Build folder: //p' "$work/native.log")
[[ $build == "$HOME/Library/Caches/DeskBridge-build238."* && -f "$build/install.png" ]] || exit 1
# Refuse unexpected files in the staged bundle, including any links.
app="$work/DeskBridge Mac.app"
ditto "$build/DeskBridge Mac.app" "$app"
check() {
    local pkg=$1
    local plist="$pkg/Contents/Info.plist"
    local links
    links=$(find "$pkg" -type l -print)
    [[ -z "$links" ]]
    plutil -lint "$plist"
    [[ $(plutil -extract CFBundleExecutable raw "$plist") == DeskBridgeMac ]]
    [[ $(plutil -extract CFBundleShortVersionString raw "$plist") == 2.5.0 ]]
    [[ $(plutil -extract CFBundleIdentifier raw "$plist") == local.deskbridge.mac2 ]]
    [[ $(plutil -extract CFBundleVersion raw "$plist") == 238 ]]
    [[ $(plutil -extract LSMinimumSystemVersion raw "$plist") == 14.0 ]]
    [[ -s "$pkg/Contents/Resources/DeskBridge.icns" ]]
    lipo -verify_arch arm64 "$pkg/Contents/MacOS/DeskBridgeMac"
    codesign --verify --strict --verbose=2 "$pkg"
    codesign --display --verbose=4 "$pkg"
}
check "$app"
if (( release )); then
    codesign --force --timestamp --options runtime --sign "$DESKBRIDGE_DEVELOPER_ID" "$app"
    check "$app"
fi
"$app/Contents/MacOS/DeskBridgeMac" --self-test "$PWD/../macos/Tests/ProtocolVectors.json"
rw="$work/installer.dmg"
image="$work/DeskBridge-macOS.dmg"
hdiutil create -size 128m -volname DeskBridge -fs HFS+ -type UDIF "$rw"
hdiutil attach -nobrowse -noautoopen -mountpoint "$mount" "$rw"
attached=1
ditto "$app" "$mount/DeskBridge Mac.app"
ln -s /Applications "$mount/Applications"
mkdir "$mount/.background"
cp "$build/install.png" "$mount/.background/install.png"
osascript Installer.applescript "$mount"
[[ -s "$mount/.DS_Store" ]]
detach
hdiutil convert "$rw" -format UDZO -o "$image"
if (( release )); then
    codesign --timestamp --sign "$DESKBRIDGE_DEVELOPER_ID" "$image"
    xcrun notarytool submit "$image" --keychain-profile "$DESKBRIDGE_NOTARY_PROFILE" --wait --output-format plist > "$work/notary.plist"
    [[ $(plutil -extract status raw "$work/notary.plist") == Accepted ]]
    xcrun stapler staple "$image"
    xcrun stapler validate "$image"
    codesign --verify --verbose=2 "$image"
    spctl --assess --type open --context context:primary-signature -vv "$image"
else
    echo "Preview only. Ad hoc app. No notarization or Gatekeeper distribution approval."
fi
hdiutil verify "$image"
hdiutil attach -readonly -nobrowse -noautoopen -mountpoint "$mount" "$image"
attached=1
[[ -L "$mount/Applications" && $(readlink "$mount/Applications") == /Applications && -s "$mount/.DS_Store" ]]
[[ -s "$mount/.background/install.png" ]]
cmp "$build/install.png" "$mount/.background/install.png"
check "$mount/DeskBridge Mac.app"
mkdir "$work/clean"
ditto "$mount/DeskBridge Mac.app" "$work/clean/DeskBridge Mac.app"
detach
copy="$work/clean/DeskBridge Mac.app"
check "$copy"
for relative in Contents/MacOS/DeskBridgeMac Contents/Info.plist Contents/Resources/DeskBridge.icns; do
    cmp "$app/$relative" "$copy/$relative"
done
"$copy/Contents/MacOS/DeskBridgeMac" --self-test "$PWD/../macos/Tests/ProtocolVectors.json"
if (( release )); then
    spctl --assess --type open --context context:primary-signature -vv "$image"
    spctl --assess --type execute -vv "$copy"
    syspolicy_check distribution "$copy"
fi
shasum -a 256 "$image" "$copy/Contents/MacOS/DeskBridgeMac" | tee "$work/SHA256SUMS"
