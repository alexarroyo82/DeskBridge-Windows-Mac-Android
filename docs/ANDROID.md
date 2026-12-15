# Android • from download to first gesture

**DeskBridge Mobile 2.4.0-mobilefiles.2 • 24003 • Android 12 / API 31 or newer.** The phone drives the current desk and can use the Host's file pool. It has no desktop tile of its own. Start with the [Windows Host and secure code transfer](SETUP.md).

## Get the signed app

1. Sign into the [private review release](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.4.0-portfolio.rc14-review.2). Download **DeskBridge-Android-24003.zip** and **SHA256SUMS-Cross-Platform.txt**. Use the named asset. The automatic source ZIP does not contain the APK. On Windows open Terminal in the download folder, select PowerShell and run `Get-FileHash .\DeskBridge-Android-24003.zip`. Compare every digit to the entry for that name. Stop on a mismatch.
2. Extract All. Keep the notices with the app. In the extracted folder compare `Get-FileHash .\DeskBridge-Mobile.apk` against the APK digest below and the release page. A checksum detects differences. Trust depends on obtaining the reference through an authenticated channel. Confirm the expected certificate separately with the owner if the origin is uncertain.
3. The preserved APK passed signature verification before publication. With Android SDK Build Tools available, run `apksigner verify --verbose --print-certs DeskBridge-Mobile.apk` and check success, one signer and the SHA-256 certificate digest. Reject any mismatch. The certificate is a personal signing identity, without Play Store endorsement.

| Check | Expected |
|---|---|
| Application ID | `local.deskbridge.mobile` |
| APK SHA-256 | `c9218b59a6d96e3d4cf95a9df0b5755f67f6747434daa81694942d165c440fdb` |
| Signer SHA-256 | `4de252e80977627a4d5352a33d63b2dd97e41a7e8ea696f99307ad70a5e02a21` |

4. Copy the verified APK directly to the intended phone, for example over a trusted USB cable in File transfer mode to Downloads. On the unlocked phone open Files or My Files → Downloads, tap the APK and follow the system installer for **Install** or **Update** where allowed. Only proceed when authorized for that device and source. Respect Play Protect, developer verification and device policies. If blocked, stop. No bypass, root or debugging mode is required.
5. For an existing installation expect an in-place update. An unexpected new app, conflicting signature, downgrade or request to remove the old app is a stop condition. Never clear storage or uninstall to force installation. The prior retained 2.1.3 signer matches. A particular phone might have a different build or a higher code. Preserve its data and package. A later update needs the same identity, compatible signer and appropriate version code. Keep a working version until ready. Android may prevent rollback. A separately built `.portfolio` debug app has its own pairing.

## Pair once

1. On Windows enable **Enable DeskBridge Mobile**, save settings and connect on the trusted private LAN. Join the same LAN on the phone. Open DeskBridge. Allow local network access if prompted. Internet permission covers network sockets. Camera is for QR scanning. Android also declares a signature-level app receiver permission. The document picker handles selected files. No all-files or screen-recording permission is needed.
2. Already paired? Unlock, foreground the app and use **Retry** if needed. Otherwise choose **Pair Mobile Device** on the connected Host. In the phone's **Pairing → Scan QR Code** allow the camera and scan privately. Compare the eight-character controller ID on both screens and check the request origin. Choose **Approve device** only for that phone. Cancel unexpected requests. The one-use invitation expires after two minutes. A fresh invitation replaces a failed or expired attempt.
3. Without a camera, use **Copy Mobile code** on the Host. Transfer it privately. In **Pairing**, enter the Host hostname or private IPv4, Mobile TCP port (normally 24873) and complete Mobile pairing code. Select **Save and Connect** and verify the approval request. Never substitute a desktop code. A different previously paired controller requires the owner's deliberate replacement decision.
4. Check the displayed target on the phone before sending input. Pairing survives ordinary reconnects through protected app storage. Authentication runs again. Files require a separate Host grant.

## Use and finish

- Start outside the right strip for pointer gestures, try **Left Click** and **Right Click**, then two-finger scroll. Start inside the strip for vertical scrolling. Use **Cancel drag** to release. Adjust **Scroll & appearance**. Page Up/Down below 1× approximate distance with wheel input. At 1× and above they use page keys. Focus determines what moves.
- In an empty editor use **Show Keyboard**, type a short test and release any selected modifiers. Dictation depends on the system keyboard and its privacy settings. Respect the receiver's Unicode indicator. **Capture** and **Paste** act on the desk. Check the intended target and collection before sending.
- Have the owner allow Android in Host **Shared Files…**. On the phone open **Files**, navigate, **Choose files**, confirm the destination and upload. For a screenshot taken on the phone use Share → DeskBridge. Choose the download folder through Android, select files and download. Verify independent copies. See [Daily use](USAGE.md) for multiple files, cancellation and deletion.
- Release input before leaving. Switching away or locking suspends control and can end the session. The system picker may preserve a limited return opportunity. Return unlocked, check status and retry if needed. For a deliberate stop use Host **Disconnect** (all sharing) or disable Mobile in Host settings and save for subsequent operation. **Revoke / new Mobile code** replaces trust. **Revoke File Access** removes only file approval.
- If offline check foreground, permission, network isolation, port and current Host status. On identity mismatch stop and verify the Host before changing trust. A controller that moves the cursor but cannot browse files needs the correct grant and eligible network. See [Support](SUPPORT.md).

[Signature tool](https://developer.android.com/tools/apksigner) · [Android developer verification](https://developer.android.com/developer-verification) · [Runtime notices](android-notices/THIRD-PARTY-NOTICES.txt)
