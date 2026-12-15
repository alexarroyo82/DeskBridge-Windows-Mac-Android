# First connection

**Prepare secure copy and paste first.** The desktop code is long. Use a trusted password manager's private sharing function or an end-to-end encrypted channel between verified devices. Never type the code by hand, send it in ordinary email, show it on a screen share or put it into a support chat. Avoid clipboard history and synchronization. Close screen sharing, pause clipboard sync where necessary, and remove leftover copies after use. Treat the QR display as private too.

## 1 • Set up Windows Host

1. Use two unlocked computers on the same trusted private physical Ethernet or Wi-Fi network. Pick the Windows 11 x64 PC with the keyboard and mouse as Host. For an existing installation, first read **Safe switch** below.
2. Sign into GitHub with approved access. In the [RC14 release](https://github.com/alexarroyo82/deskbridge-windows-personal/releases/tag/v2.4.0-portfolio.rc14) download **DeskBridge-RC14-Windows-x64.zip** and **SHA256SUMS.txt**. The automatic source archives contain no runnable Windows release. Compare SHA-256 before use. Windows PowerShell in the download folder can show it with `Get-FileHash .\DeskBridge-RC14-Windows-x64.zip`. Stop on any mismatch.
3. Use **Extract All** into a stable new local folder. Keep the notices. Check `Get-FileHash .\DeskBridge.exe` inside that folder against the release record. This is unsigned software. Verify provenance before running. Respect system warnings and policy. No administrator launch, service, installer or separate .NET download is needed.
4. Run **DeskBridge.exe** once. Choose **Pairing**, select **Host** in Mode and review **TCP port**. The Host address field is for the Client. In Windows Settings → Network & internet → the active network's properties find the physical adapter's **IPv4 address**. Use that address or a local hostname resolving to it. Exclude public addresses, VPNs, virtual adapters and URL prefixes.
5. Choose **Displays → Identify**. Compare the numbered physical screens with the actual desk. Windows owns their physical coordinates. Arrange remote displays in DeskBridge once discovered. Select **Save settings**. Use **Apply layout** for layout changes.
6. Select **Connect** to start listening. Keep Windows Firewall enabled. Authorize only the verified app on a trusted private network if prompted and permitted. Never open a public port, forward the router or disable protection. If network policy refuses access, stop and check the intended network with its owner.
7. Confirm the Host is running before adding peers. The general Connected heading can coexist with an offline peer. Check each device's status separately.

## 2 • Choose the right credential

| Destination | Host control in Pairing | Default TCP |
|---|---|---|
| Windows Client (Surface slot) | **Copy** next to the Windows pairing code | 24871 |
| Mac | **Copy Mac code** | 24872 |
| Android | **Pair Mobile Device** or **Copy Mobile code** | 24873 for the controller |

Use the displayed ports if different. Each manual DB1 value contains a random secret and a certificate fingerprint. RC14 expects the prefix, two separators and two 64-character hexadecimal fields, 133 characters in all. Always copy the whole field. **New host code**, **Revoke Mac pairing** and **Revoke / new Mobile code** replace existing trust. Avoid them for routine connection problems. Changing a pairing can interrupt sharing and clear remembered file access.

## 3 • Add the other Windows PC

Extract the same Windows ZIP separately there. Launch as that PC's normal user. Choose **Pairing → Mode → Client**. Enter **Host address**, the Windows **TCP port**, and paste the complete Windows code. Select **Save settings**, then **Connect**. Allow time for authentication. Check that the Host lists Surface as ready and that the Client sees the Host arrangement. Never transfer the Host profile to the Client.

## 4 • Add a Mac

The private release supplies [source and native build instructions](BUILD.md). Use an authorized, locally verified app from the Apple Silicon build process. After successful signing checks and self-test, extract the generated ZIP, place **DeskBridge Mac.app** in a stable Applications location and open it under the intended account. Stop if macOS blocks it. No security overrides.

Open the menu-bar icon → **Host and Mac pairing…**. Fill **Host Address**, **TCP Port** and **Mac Pairing Code** from the Mac row. Select **Save and Connect**. The menu also offers **Connect** when disconnected. **Permissions…** reports status. In System Settings → Privacy & Security, approve Accessibility for controlled input and screen capture for screenshots only if wanted. Allow Local Network and pasteboard access if prompted for those features. Verify per account. Input Monitoring and Full Disk Access are unnecessary. Keep the same app identity and Keychain. Use **Start at login** separately per account if desired.

## 5 • Add an Android controller

Keep a working pairing. There is no release APK here. For a separate evaluation build, follow [Build and test](BUILD.md), use Android Studio to install the debug variant on an authorized device, and expect a separate profile. Do not uninstall the existing app. Open DeskBridge and grant local network access where requested.

On Windows turn on **Enable DeskBridge Mobile**, save and connect. While sharing is active use **Pair Mobile Device**. On the phone open **Pairing → Scan QR Code**, allow camera for scanning and scan the displayed invitation. Verify the request on the Host and select **Approve device** only for the intended phone. Cancel an unexpected request. Invitations are single-use and last up to two minutes. Successful pairing starts connection and the stored pairing is used next time. An existing different mobile identity can prevent enrollment. Only the owner should deliberately revoke the prior phone before authorizing a replacement.

For manual entry use **Pairing**, Host hostname or private IPv4, **Mobile TCP port** and **Mobile pairing code**, then **Save and Connect**. Check Host approval prompts. Use **Retry** for a saved connection. Pairing alone grants no pool access.

## 6 • Verify the desk

In Host **Displays**, drag the Surface against the desired edge and the Mac above or beside a local screen. Align a usable length of shared edge. Apply the layout. Use Identify where supported. Move through the middle of that edge with buttons up. Check the active destination, scroll, type harmless text in a blank editor and cross back. Minimize the Windows Client and repeat. Verify phone control separately with the controller foregrounded. See [Daily use](USAGE.md) and [Troubleshooting](SUPPORT.md) if any step fails.

## Safe switch and rollback

Finish captures, pastes and transfers. Save independent copies of important files. On the Host check **Shared Files → Exit cleanup… → No** and confirm retention before exiting. If uncertain or cleanup is pending, stop the switch. Record the original executable paths, versions and startup targets privately. Exit Client then Host from their trays. Verify complete exit including recovery helpers. Never launch competing copies.

Back up each closed **%LOCALAPPDATA%\DeskBridge22** folder privately on its own PC under the same Windows account, including the Host pool. Retain both original packages. Extract into new folders, start Host then Client and verify pairings. Leave startup entries unchanged during evaluation. Stop on unexpected reset or re-enrollment. To revert, repeat the retention and exit steps, preserve the current data separately and launch the known compatible prior binaries on both PCs. Never overwrite newer data with an older snapshot as a routine rollback. Resolve any profile incompatibility privately before restoring. Keep Mac and Android installations and their data intact.
