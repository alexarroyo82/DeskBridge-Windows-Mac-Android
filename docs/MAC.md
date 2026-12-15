# Mac • install and use the menu-bar Client

**Native app • 2.3.0 build 236 • Apple Silicon • macOS 14 or later.** No compilation required. The separate 237 download is source for a later revision. Install only on a Mac you control or have permission to use. Leave a working installation and its Keychain entries intact.

**First-launch restriction.** The original app is ad-hoc signed. It passed strict signature verification and the native self-test. Default Gatekeeper assessment rejected it. It has no verified Developer ID or notarization ticket. If your organization requires a notarized app, stop here. [Verification record](RELEASE.md) · [Apple guidance](https://support.apple.com/en-us/102445)

## Download and verify

1. In Apple menu → About This Mac check for an Apple chip and macOS 14+. There is no Intel build. Open the [release page](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.4.0-portfolio.rc14-review.2).
2. Download **[DeskBridge-Mac-2.3.0-236-arm64.zip](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc14-review.2/DeskBridge-Mac-2.3.0-236-arm64.zip)** and **[SHA256SUMS-Cross-Platform.txt](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc14-review.2/SHA256SUMS-Cross-Platform.txt)**. Keep the original ZIP for verification. If a browser automatically expands it, use a download option that retains the ZIP.
3. In Terminal type `shasum -a 256`, add a space, drag the downloaded ZIP into Terminal and press Return. The first 64 characters must match both the entry for this filename and the digest below. Confirm independently with the owner if unsure of origin.

```text
1a74a0411deeb054b2d9d3a472f5d61bc39986efe4fab6c5d122050d9db770a1
```

4. Double-click the ZIP in Finder. Locate the app next to LICENSE inside the extracted folder. In Terminal type `cd`, add a space, drag the folder **containing** the extracted **DeskBridge Mac.app** into Terminal and press Return. Run these checks before opening the app.

```sh
shasum -a 256 "DeskBridge Mac.app/Contents/MacOS/DeskBridgeMac"
codesign --verify --deep --strict --verbose=2 "DeskBridge Mac.app"
codesign --display --verbose=4 "DeskBridge Mac.app"
```

Expect executable SHA-256 `c331901b0b29929f016b1095d02a722aed5f2351c058f4359bfb7b5a633cb5d0`, successful verification, identifier `local.deskbridge.mac2` and `Signature=adhoc`. This checks integrity only. Stop on any mismatch.

## Install and open

1. Place the verified **DeskBridge Mac.app** in Applications on your Mac. If Finder offers to replace an existing copy, cancel. Never run two copies in one account.
2. Open it normally from Finder. If macOS reports only that it cannot verify this developer or check the app, review [Apple's first-open guidance](https://support.apple.com/en-us/102445). Only when you trust the source, have verified both digests and local policy permits it, you may choose the individual app's **Open Anyway** under System Settings → Privacy & Security after the first attempt. Confirm only this app. No first-launch exception was created during packaging.
3. If approval is unavailable, a managed restriction applies, or macOS reports malware, revocation or damage, **stop**. Never disable Gatekeeper or remove quarantine. A clean downloaded launch on a second Mac has not been tested.
4. Look for **DB · count** in the menu bar. No permanent desktop window is expected. The active account must be unlocked.

## Connect to the desk

1. Select **DB** and check the connection status. Keep local control available while setting up.
2. Open **Permissions…**. In System Settings → Privacy & Security approve Accessibility for shared keyboard and mouse input. Approve screen capture under Screen Recording or Screen & System Audio Recording for screenshots if wanted. Allow Local Network and pasteboard access when prompted for those functions. Check each account independently. Follow macOS instructions if relaunch is required. Full Disk Access and Input Monitoring are unnecessary.
3. Complete [Host setup](SETUP.md). On Windows use **Pairing → Copy Mac code**. Transfer privately with a trusted password manager or end-to-end encrypted channel. Avoid clipboard synchronization, email, shared screenshots and manual transcription. Check the Host's private address and Mac port.
4. In **DB → Host and Mac pairing…** enter that address without URL or port, the TCP port (normally 24872) and the complete Mac-specific code. Choose **Save and Connect**. Confirm the active account is connected and the Host sees the Mac. Pairing is account-specific. Preserve Keychain data.
5. On Windows **Displays**, drag the Mac tile to touch the intended local edge, then **Apply layout**. Use Host **Identify** where supported. Build 236 has no menu command to initiate identification. Cross through the shared edge with buttons released, move, scroll, type in TextEdit, release and return. The Windows Host owns the arrangement.

## Daily use and recovery

- By default Windows Ctrl maps to Control and Win to Command. **Swap Windows Ctrl / Win for Mac** reverses them. Release modifiers before changing this. Match the Host's Mobile preference for phone control.
- Try harmless clipboard text and a small image. Use the Host's capture shortcut on the Mac, then a compatible paste destination. Verify visible results. Use **Shared Files…** after a separate Mac file grant. Try **Upload…**, **Download…** and **Copy All…** with disposable data. See [Daily use](USAGE.md).
- Enable **Start at login** per account if wanted. Check Login Items if macOS requires approval. Keep the active account unlocked. Locking or switching accounts can suspend input. Login and protected fields are outside scope.
- Finish transfers, release keys and select **Disconnect** to stop the connection or **Connect** to resume. **Quit** exits the app. If the menu is absent check that the app started under this user. If connected without control check Accessibility, active account and display alignment. For capture-only problems check capture access. For authentication problems verify the Mac-specific code and network before changing anything. Preserve existing trust and see [Support](SUPPORT.md).
- For a rollback, disable **Start at login** if enabled for the trial, disconnect and quit. Keep earlier bundles and account data private. Do not delete credentials or overwrite an existing app to troubleshoot.

## Optional source evaluation • build 237

For developers only, **DeskBridge-Mac-237-SOURCE.zip** adds menu-initiated display identification. It is a separate build from the recovered app. Verify the source ZIP against **SHA256SUMS-Cross-Platform.txt**, extract to a fresh location and follow [Build and test](BUILD.md). This uses Apple tools, ad-hoc signing, strict verification and a required self-test. Never use an intermediate app after a failed build. Preserve any working installation.
