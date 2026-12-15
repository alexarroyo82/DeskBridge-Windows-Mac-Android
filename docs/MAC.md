# Mac • build and use the menu-bar Client

**Source kit only • 2.3.0 build 237 • Apple Silicon • macOS 14 or later.** There is no verified ready-to-open Mac app in this release. Build 236 is the prior working reference in the records. Its installed bundle was unavailable for inspection. Leave any working installation intact. For an authorized evaluation use a separate environment with Apple's developer tools. See [platform evidence](RELEASE.md).

## Make and check a local app

1. On the Mac check Apple menu → About This Mac for an Apple chip and the macOS version. Use a native Terminal with a configured Xcode toolchain, Swift and macOS SDK. Check `uname -m` for `arm64`, `xcrun --find swiftc` and `xcrun --sdk macosx --show-sdk-path`. Intel and translated builds are outside this kit.
2. From the [private release](https://github.com/alexarroyo82/deskbridge-windows-personal/releases/tag/v2.4.0-portfolio.rc14-review.2) download **DeskBridge-Mac-237-SOURCE.zip** and **SHA256SUMS.txt**. In Terminal type `shasum -a 256 ` followed by a space, drag the downloaded ZIP into Terminal and press Return. Compare all 64 digits to that filename's entry. Stop on a mismatch. Double-click the ZIP to extract locally.
3. In Terminal type `cd ` followed by a space, drag the extracted **macos** folder containing **build.sh** into Terminal, then press Return. Review the script. Run `bash build.sh`. It makes a fresh directory in the account's Library/Caches, compiles for arm64, ad-hoc signs, verifies and runs the native self-test, including file operations. Only accept exit success with **Verified app ZIP** and **SHA-256**. A signed intermediate app alone is insufficient.
4. Locate the printed folder in Finder with **Go → Go to Folder**. Expect `DeskBridge-2.3.0-mac237-macos-arm64.zip`. Compare its `shasum -a 256` to the **build output**. That hash belongs to your local build. Extract in a fresh empty folder, then use the same Terminal drag method to change into the folder containing **DeskBridge Mac.app**. Check the bundle before use.

```sh
file "DeskBridge Mac.app/Contents/MacOS/DeskBridgeMac"
codesign --verify --strict --verbose=2 "DeskBridge Mac.app"
codesign --display --verbose=4 "DeskBridge Mac.app"
```

Expect Mach-O arm64, successful verification, `local.deskbridge.mac2` and an ad-hoc signature. This checks local integrity. It provides neither verified Developer ID provenance nor notarization. If the build, self-test, signature or Mac policy refuses the app, stop. Keep the failed stage and sanitized error privately. Never disable Gatekeeper or strip security attributes. [Apple guidance](https://support.apple.com/en-us/102445).

## Connect to the desk

1. Put the verified app in a stable Applications location for the intended account without overwriting another installation. Open normally from Finder. Look for **DB · count** in the menu bar at the top of the screen. The app runs there without a permanent desktop window.
2. Open **Permissions…**. In System Settings → Privacy & Security approve Accessibility for shared keyboard and mouse input. Approve screen capture under Screen Recording or Screen & System Audio Recording for screenshots if wanted. Allow Local Network and pasteboard access when prompted for those functions. Check each account independently. Follow macOS instructions if relaunch is required. Full Disk Access and Input Monitoring are unnecessary.
3. Complete [Host setup](SETUP.md). On Windows use **Pairing → Copy Mac code**. Transfer privately with a trusted password manager or end-to-end encrypted channel. Avoid clipboard synchronization, email, shared screenshots and manual transcription. Check the Host's private address and Mac port.
4. In **DB → Host and Mac pairing…** enter that address without URL or port, the TCP port (normally 24872) and the complete Mac-specific code. Choose **Save and Connect**. Confirm the active account is connected and the Host sees the Mac. Pairing is account-specific. Preserve Keychain data.
5. On Windows **Displays**, drag the Mac tile to touch the intended local edge, then **Apply layout**. Build 237 adds **Identify Displays** to the Mac menu. Older versions can differ. Cross through the shared edge with buttons released, move, scroll, type in TextEdit, release and return. The Windows Host owns the arrangement.

## Daily use and recovery

- By default Windows Ctrl maps to Control and Win to Command. **Swap Windows Ctrl / Win for Mac** reverses them. Release modifiers before changing this. Match the Host's Mobile preference for phone control.
- Try harmless clipboard text and a small image. Use the Host's capture shortcut on the Mac, then a compatible paste destination. Verify visible results. Use **Shared Files…** after a separate Mac file grant. Try **Upload…**, **Download…** and **Copy All…** with disposable data. See [Daily use](USAGE.md).
- Enable **Start at login** per account if wanted. Check Login Items if macOS requires approval. Keep the active account unlocked. Locking or switching accounts can suspend input. Login and protected fields are outside scope.
- Finish transfers, release keys and select **Disconnect** to stop the connection or **Connect** to resume. **Quit** exits the app. If the menu is absent check that the app started under this user. If connected without control check Accessibility, active account and display alignment. For capture-only problems check capture access. For authentication problems verify the Mac-specific code and network before changing anything. Preserve existing trust and see [Support](SUPPORT.md).
