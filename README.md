# DeskBridge — Windows · macOS · Android

Use one keyboard and mouse across a Windows PC, a second Windows computer and a Mac. Move through a shared screen edge to change computers. Copy text or images, paste a collection of screenshots, or exchange files over your trusted local network. A paired Android phone can control the desk.

DeskBridge began as a way to work across two computers without switching input devices. The owner set requirements, tested builds on real devices, rejected regressions and made release decisions. AI coding agents carried out much of the implementation, investigation, testing and documentation. See the [development timeline](docs/HISTORY.md) and [QA case study](docs/CASE-STUDY.md).

## Free downloads

| Your device | What to get | What it does |
|---|---|---|
| Windows 11 x64 | [**Windows 2.5.1 ZIP**](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.1/DeskBridge-2.5.1-Windows-x64.zip) · [Setup and upgrades](docs/SETUP.md) | Build `2.5.1-endpoint.1`. One unsigned, self-contained executable for Host and Client. Use the same build on both PCs. |
| Apple Silicon Mac, macOS 14+ | [**Mac 2.5.0 DMG**](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.0/DeskBridge-Mac-2.5.0-238-arm64.dmg) · [Installation and permissions](docs/MAC.md) | Menu-bar Client, build 238. Ad-hoc signed, without Developer ID or Apple notarization. Gatekeeper may block first launch. |
| Android 12+ | [Android 24003 ZIP](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc14-review.2/DeskBridge-Android-24003.zip) · [Install and pair](docs/ANDROID.md) | Signed 2.4.0-mobilefiles.2 APK. Foreground controller and file access. No desktop tile. |

[2.5.1 release](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.5.1) · [SHA-256 checksums](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.1/SHA256SUMS-2.5.1.txt) · [Windows 2.5.0 rollback](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.0/DeskBridge-2.5.0-Windows-x64.zip) · [Changelog and evidence](docs/RELEASE.md) · [Windows RC16 rollback](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.4.0-portfolio.rc16) · [Mac 236 rollback](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc14-review.2/DeskBridge-Mac-2.3.0-236-arm64.zip)

**What's new in Windows 2.5.1**

- Turn on **Floating Capture & Paste** from the Windows tray for **Capture**, **Paste**, **Page Up** and **Page Down** on each local display. The toolbar can appear in screen viewers and captures. Paste and page actions stop if the intended window cannot be verified.
- The Windows TCP port field no longer changes on mouse-wheel scroll. Host and Client retain separate connection preferences; changing a saved destination or port requires confirmation.
- Mac build 238 and Android 24003 remain unchanged. [Windows 2.5.0 remains available](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.0/DeskBridge-2.5.0-Windows-x64.zip) if the 2.5.1 assets have not been published or you need to roll back.

**Also available from Windows 2.5.0**

- Collect up to **20 screenshots** across Windows and Mac desktops. The default remains **15**. Update every participating desktop before raising the limit.
- Right-click a display in the Host layout to scale its representation from **25% to 400%** and align it horizontally or vertically. Physical resolution stays unchanged.
- The Windows settings window avoids repeated idle repainting and unnecessary layout work during resize. This protects input responsiveness when the UI is busy.

[See the controls](docs/USAGE.md). Verify the download before opening it and respect device policy. For lost Mac control after updating, see [refresh Mac permissions](docs/MAC.md#restore-control-and-screenshots-after-upgrading-to-238). Native iOS and the browser controller (PWA) are on hold and excluded from this release.

## Connect your first two devices

Use only devices you have permission to control, on a trusted local network. DeskBridge works without a hosted DeskBridge service. Keep the firewall enabled and never forward its ports to the internet. Login screens, UAC prompts and other protected desktops are outside the supported workflow.

1. On the PC with the keyboard and mouse, extract the Windows ZIP and open **DeskBridge.exe**. In **Pairing**, choose **Host**. Identify displays, check the private LAN and TCP port, save settings and select **Connect**. Keep firewall protection enabled.
2. Add one peer. On the second Windows PC choose **Client** and enter the Host address, Windows port and copied Windows code. On Mac use **DB → Host and Mac pairing…** with the separate Mac code. Transfer codes privately using a trusted password manager or encrypted channel. Never post them.
3. For Android, enable Mobile on the Host, save and connect. Choose **Pair Mobile Device**. On the phone choose **Pairing → Scan QR Code**. Compare the controller ID and approve only the expected device. An existing valid pairing can reconnect directly.
4. On the Host, open **Displays**, drag the remote screens against the appropriate local edges and **Apply layout**. Move across an unobstructed shared edge with buttons up. Check the target before typing and cross back to return.

![Host settings showing two Windows screens, a Surface and a Mac](docs/images/host-dark.png)

*The app rendered this example using synthetic displays and connection state.* [View the Client, Shared Files and screenshot collection](docs/USAGE.md).

## Daily controls

- Enable clipboard sharing on participating Windows machines. Ordinary **Ctrl+V** pastes the clipboard. The default Host shortcuts **Ctrl+Alt+Shift+F9** and **F10** with the same modifiers capture and paste screenshots. Keep focus steady and check the result before clearing.
- Open **Shared Files…** on the Host and grant a paired device access separately. Start with **Allow Once**. Only share material you want authorized peers to access. Pool deletions affect everyone. Check **Exit cleanup** and keep your own backups.
- Find DeskBridge near the Windows clock, including hidden tray icons. Right-click for **Disconnect** or **Exit**. Minimize for background operation. Finish transfers and check file retention before quitting. See [tray and recovery](docs/TRAY.md).
- If control sticks, release physical keys and buttons and press **Ctrl+Alt+F12** on the Host by default. Sharing may stop and require a fresh connection.

## Learn more

[Security and trust](SECURITY.md) · [Known limitations](docs/LIMITS.md) · [Troubleshooting](docs/SUPPORT.md) · [Portable AI setup guide](docs/AI-SUPPORT/START-HERE.md)

[Architecture](docs/ARCHITECTURE.md) · [Build and test](docs/BUILD.md) · [Release evidence](docs/RELEASE.md)

## License and expectations

DeskBridge is a free personal project provided as-is. It was developed through AI-assisted engineering and real-world testing. It is shared for anyone who finds it useful or educational. There is no warranty or guarantee of support, security maintenance, future updates or compatibility with future operating systems. Test your own changes before relying on them.

You may use, study, modify and redistribute DeskBridge under MIT, including for commercial purposes. Keep the copyright and license notice with copies or substantial portions. Third-party components retain their own terms.

[MIT license](LICENSE) · [Copyright and scope](COPYRIGHT.md) · [Third-party terms](docs/THIRD-PARTY.md)
