# Set up and update DeskBridge on Windows

**Prepare secure copy and paste first.** The desktop code is long. Use a trusted password manager's private sharing function or an end-to-end encrypted channel between verified devices. Never type the code by hand, send it in ordinary email, show it on a screen share or put it into a support chat. Avoid clipboard history and synchronization. Close screen sharing, pause clipboard sync where necessary, and remove leftover copies after use. Treat the QR display as private too.

## 1 • Set up Windows Host

1. Use an unlocked Windows PC and an intended peer on the same trusted private physical Ethernet or Wi-Fi network. Pick the Windows 11 x64 PC with the keyboard and mouse as Host. For an existing installation, first read [Safe switch and rollback](#safe-switch-and-rollback).
2. Download the [Windows 2.5.1 ZIP](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.1/DeskBridge-2.5.1-Windows-x64.zip) and [SHA-256 list](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.1/SHA256SUMS-2.5.1.txt) from the [2.5.1 release](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.5.1). In PowerShell in the download folder, run `Get-FileHash .\DeskBridge-2.5.1-Windows-x64.zip` and compare the result with the ZIP entry. Stop on any mismatch. GitHub’s automatic source archives contain no Windows executable.
3. Use **Extract All** into a stable new local folder. Keep the notices. Check `Get-FileHash .\DeskBridge.exe` inside that folder against the [published EXE checksum](RELEASE.md#download-verification). This is unsigned software. Verify provenance before running. Respect system warnings and policy. No administrator launch, service, installer or separate .NET download is needed.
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

Use the displayed ports if different. Each manual DB1 value contains a random secret and a certificate fingerprint. DeskBridge expects the prefix, two separators and two 64-character hexadecimal fields, 133 characters in all. Always copy the whole field. **New host code**, **Revoke Mac pairing** and **Revoke / new Mobile code** replace existing trust. Avoid them for routine connection problems. Changing a pairing can interrupt sharing and clear remembered file access.

## 3 • Add the other Windows PC

Extract the same Windows ZIP separately there. Launch as that PC's normal user. Choose **Pairing → Mode → Client**. Enter **Host address**, the Windows **TCP port**, and paste the complete Windows code. Select **Save settings**, then **Connect**. Allow time for authentication. Check that the Host lists Surface as ready and that the Client sees the Host arrangement. Never transfer the Host profile to the Client.

If the Client has no saved port, enter the Windows TCP port shown on the Host. Confirm the destination only after comparing both fields. Host and Client retain separate ports, pairing credentials and automatic connection preferences. Switching roles does not require a pairing reset.

The Client layout is read-only. Apply changes on the Host. With an unlocked Client, minimize the main window or leave it behind another application. Closing the main window requests exit. Verify fresh input after minimizing. If control stops, release held input, use the [emergency return and tray controls](TRAY.md) and check both peers before reconnecting. A lost route and a lost heartbeat require different checks. See [Support](SUPPORT.md).

## 4 • Add a Mac

Follow [Mac installation and pairing](MAC.md) for **DeskBridge-Mac-2.5.0-238-arm64.dmg**. Build 238 requires Apple Silicon, macOS 14+ and an environment that permits ad-hoc apps. Check the digest and signing limits before installation. Keep existing Keychain entries.

## 5 • Add an Android controller

Follow [Android APK verification, installation and pairing](ANDROID.md). Use **DeskBridge-Android-24003.zip**. For new pairings enable Mobile on Windows, save, connect and choose **Pair Mobile Device**. In Android **Pairing → Scan QR Code**, compare IDs and approve on the Host. Preserve an existing healthy pairing.

## 6 • Verify the desk

In Host **Displays**, drag the Surface against the desired edge and the Mac above or beside a local screen. Align a usable length of shared edge. Apply the layout. Use Identify where supported. Move through the middle of that edge with buttons up. Check the active destination, scroll, type harmless text in a blank editor and cross back. Minimize the Windows Client and repeat. Verify phone control separately with the controller foregrounded. See [Daily use](USAGE.md) and [Troubleshooting](SUPPORT.md) if any step fails.

## Safe switch and rollback

Use the same public ZIP on both PCs. The trial and published application both display `2.5.1-endpoint.1`. Compare the [executable checksum](RELEASE.md#download-verification) to identify the public build.

For a previous version, use the [Windows 2.5.0 ZIP](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.0/DeskBridge-2.5.0-Windows-x64.zip) and [its checksums](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.0/SHA256SUMS-2.5.0.txt). It reports `2.5.0-expansion.6`. Saving settings in an older version may discard the inactive role’s preferences. Keep the newer profile backup and preserve current pool data. [Windows RC16](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.4.0-portfolio.rc16) is an older fallback.

**Before downgrading any desktop**, verify pending and interrupted batches, including any retained for restore. Finish them or save all needed images independently. Return the Host limit to 15 and save settings before reverting. Older receivers, including [Mac 236](MAC.md#roll-back), cannot take a larger batch. Avoid restoring 20-image state into an older build. Record the layout and check shared edges again after reverting.

Finish captures, pastes and transfers. Save independent copies of important files. On the Host check **Shared Files → Exit cleanup… → No** and confirm retention before exiting. If uncertain or cleanup is pending, stop the switch. Record the original executable paths, versions and startup targets privately. Exit Client then Host from their trays. Verify complete exit including recovery helpers. Never launch competing copies.

Back up each closed **%LOCALAPPDATA%\DeskBridge22** folder privately on its own PC under the same Windows account, including the Host pool. Retain the original packages for both PCs. Extract into new folders, start Host then Client and verify pairings. Leave startup entries unchanged during evaluation. Stop on unexpected reset or re-enrollment. To revert, repeat the retention and exit steps, preserve the current data separately and launch the known compatible prior binaries on both PCs. Never overwrite newer data with an older snapshot as a routine rollback. Resolve any profile incompatibility privately before restoring. Keep Mac and Android installations and their data intact.

Windows rollback downloads are available for [RC15](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.4.0-portfolio.rc15) and [RC14](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.4.0-portfolio.rc14). Compare each ZIP with the checksum on its own release page and use the same version on both Windows PCs.
