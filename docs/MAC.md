# DeskBridge Mac Client · 2.5.0 build 238

Apple Silicon, macOS 14 or later. The menu-bar Client uses **DeskBridge Mac.app** and the existing `local.deskbridge.mac2` bundle identifier and account-specific pairing storage. Keep your Keychain items intact. An update may require fresh privacy approvals. This build has no Developer ID signature or Apple notarization.

## Install or upgrade

1. Download the [build 238 disk image](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.0/DeskBridge-Mac-2.5.0-238-arm64.dmg) and [checksums](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.0/SHA256SUMS-2.5.0.txt). In Terminal run `shasum -a 256 ~/Downloads/DeskBridge-Mac-2.5.0-238-arm64.dmg` if you saved it there. Compare all 64 characters against `9f732fd1e9010d84d099c201047678388dde940a971d0736409049b73c0fa085`. Stop on a mismatch.
2. Finish transfers and pending pastes. Quit the existing Mac client on each signed-in account using it. Preserve a copy of the existing app outside Applications. Keep the settings and Keychain entries intact.
3. Double-click the DMG, drag **DeskBridge Mac** onto **Applications** and choose **Replace** if upgrading. Eject the image. Open **DeskBridge Mac** from Applications under the same macOS account.
4. The app is ad-hoc signed and has no Apple notarization. The default Gatekeeper assessment rejected the extracted copy. For an unverified-developer warning only, if you have verified the hash, trust this build and local policy allows it, use Apple's per-app option under **System Settings → Privacy & Security → Open Anyway** after attempting launch. See [Apple’s guide](https://support.apple.com/en-us/102445). Stop if macOS reports malware, damage or an integrity failure. Do not disable Gatekeeper or remove quarantine.
5. Check the existing connection in the **DB** menu. Approve only expected DeskBridge requests, including any prompts for the existing Keychain item, Local Network or pasteboard access. If a previously working pairing is missing, stop and preserve the current settings and Keychain entries.

## Restore control and screenshots after upgrading to 238

**Verified on the owner's Mac mini.** Toggling the existing entries was insufficient. Normal operation returned after the owner removed DeskBridge from all three lists below, added the updated app back and enabled all three. Use this procedure if control or capture fails after the upgrade.

1. Quit DeskBridge Mac. In the affected macOS account, open **System Settings → Privacy & Security**.
2. Remove only the old **DeskBridge Mac** entry from each of these lists. Leave the app itself in Applications.
   - **Screen & System Audio Recording**
   - **Input Monitoring**
   - **Device Control & Data Access**
3. In each list, add **/Applications/DeskBridge Mac.app** again and enable it. Select the installed build 238 copy. Avoid selecting a backup or the copy on the disk image.
4. Reopen DeskBridge Mac. In **DB → Permissions…**, check **Accessibility** and **Screen capture**. This dialog reports those two checks only. Verify **Input Monitoring** in System Settings. Test pointer movement, scrolling, typing and a new screenshot from the Mac.

These are the labels on the tested Mac. Apple has [changed the control categories across macOS versions](https://developer.apple.com/news/?id=oqng0zjk). If your Mac uses different labels, follow its [Accessibility prompts](https://support.apple.com/guide/mac-help/mh43185/mac). Do not grant Full Disk Access or a protection override as a substitute.

## What build 238 checks

- **Remote control and paste shortcuts** require permission to post input events. DeskBridge checks `CGPreflightPostEventAccess()` and reports it as **Accessibility**. The client receives commands from the Host and posts mouse, scroll and keyboard events to the active Mac session.
- **Taking a new Mac screenshot** requires [screen capture access](https://support.apple.com/guide/mac-help/control-access-screen-system-audio-recording-mchld6aa7d23/mac). DeskBridge checks `CGPreflightScreenCaptureAccess()` and uses ScreenCaptureKit for a still image. This operation does not record audio. If the first attempt requests permission, grant it and retry that capture.
- **[Input Monitoring](https://support.apple.com/guide/mac-help/mchl4cedafb6/mac)** covers observing keyboard, mouse or trackpad activity while other apps are in use. The reviewed client posts events using `CGEvent.post(tap:)`. No system-wide input listener or separate listen-access check was found. The successful recovery established that the three settings worked together. It did not establish whether Input Monitoring was independently required.

## Connect to the desk

1. Select **DB** and check the connection status. Keep local control available while setting up.
2. Open **Permissions…** and check the controls above. Allow expected Local Network and pasteboard requests for the features you use. Check each account independently.
3. Complete [Host setup](SETUP.md). On Windows use **Pairing → Copy Mac code**. Transfer privately with a trusted password manager or end-to-end encrypted channel. Avoid clipboard synchronization, email, shared screenshots and manual transcription. Check the Host's private address and Mac port.
4. In **DB → Host and Mac pairing…** enter that address without URL or port, the TCP port (normally 24872) and the complete Mac-specific code. Choose **Save and Connect**. Confirm the active account is connected and the Host sees the Mac. Pairing is account-specific. Preserve Keychain data.
5. On Windows **Displays**, drag the Mac tile to touch the intended local edge, then **Apply layout**. Use Host **Identify** where supported. Build 238 can request display identification from the DB menu. Cross through the shared edge with buttons released, move, scroll, type in TextEdit, release and return. The Windows Host owns the arrangement.

## Daily use and recovery

- By default Windows Ctrl maps to Control and Win to Command. **Swap Windows Ctrl / Win for Mac** reverses them. Release modifiers before changing this. Match the Host's Mobile preference for phone control.
- Try harmless clipboard text and a small image. Use the Host's capture shortcut on the Mac, then a compatible paste destination. Verify visible results. Use **Shared Files…** after a separate Mac file grant. Try **Upload…**, **Download…** and **Copy All…** with disposable data. See [Daily use](USAGE.md).
- Enable **Start at login** per account if wanted. Check Login Items if macOS requires approval. Keep the active account unlocked. Locking or switching accounts can suspend input. Login and protected fields are outside scope.
- Finish transfers, release keys and select **Disconnect** to stop the connection or **Connect** to resume. **Quit** exits the app. If the menu is absent check that the app started under this user. If connected without control check Accessibility, active account and display alignment. For capture-only problems check capture access. For authentication problems verify the Mac-specific code and network before changing anything. Preserve existing trust and see [Support](SUPPORT.md).

## Short physical check

- Use the same 20-capable Windows build on the Host and Surface. Confirm Mac control, return to each Windows display, scrolling, key and button release, normal clipboard and Shared Files.
- Start with a small batch. On the Host set **Images** to **20** and save. Capture numbered test images from all three desktops, including 16–20 from the Mac. Verify all 20 reach the intended Windows destination once and in order.
- Use a fresh batch of 20 for delivery to the Mac. Check the 21st reservation is refused, the active batch clears when complete and crossing after the final command does not repeat it. For an interruption, verify the batch is retained and nothing is automatically pasted elsewhere. Check storage if captures are refused early. The limit is a count ceiling, not a storage guarantee.

## Roll back

Resolve or preserve any unfinished batch first. Set the Host limit back to 15. Build 236 cannot receive a larger batch, including a restored one. Quit build 238 on every active Mac account. Restore the saved **DeskBridge Mac.app** to Applications or extract the [original 236 ZIP](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc14-review.2/DeskBridge-Mac-2.3.0-236-arm64.zip) and copy that app back. Reopen under the original account without changing Keychain or settings.

Check the 236 archive against [its original checksums](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc14-review.2/SHA256SUMS-Cross-Platform.txt). Do not restore old credentials to work around a revocation.

## Build evidence

The native build and the copy from the verified disk image passed strict signature verification and offline self-tests. The owner installed build 238, restored control using the procedure above and verified 20-image capture and paste. The native executable `Contents/MacOS/DeskBridgeMac` has SHA-256 `9d6fcc55641baf385b5fbd56b558eee63a2f8c7bd4c95fe10cbab0d554c78923`. [Build from source](BUILD.md) if desired.
