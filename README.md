# DeskBridge — Windows · macOS · Android

Move the pointer across a screen edge to control a second Windows PC or a Mac with the same keyboard and mouse. Share text, images and files over a trusted local network. A paired Android phone can also control the desk.

**[Quick start](docs/SETUP.md)** · [Daily use](docs/USAGE.md) · [QA case study](docs/CASE-STUDY.md) · [Development history](docs/HISTORY.md)

DeskBridge is a free, open-source personal project. The owner defined the requirements, tested builds on physical devices and decided when to release or roll back. AI coding agents assisted with implementation, testing, investigation and documentation.

## Free downloads

| Your device | What to get | What it does |
|---|---|---|
| Windows 11 x64 | [**Windows 2.5.1 ZIP**](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.1/DeskBridge-2.5.1-Windows-x64.zip) · [Setup and upgrades](docs/SETUP.md) | Build `2.5.1-endpoint.1`. One unsigned, self-contained executable for Host and Client. |
| Apple Silicon Mac, macOS 14+ | [**Mac 2.5.0 DMG**](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.0/DeskBridge-Mac-2.5.0-238-arm64.dmg) · [Installation and permissions](docs/MAC.md) | Menu-bar Client, build 238. Ad-hoc signed, without Developer ID or Apple notarization. Gatekeeper may block first launch. |
| Android 12+ | [Android 24003 ZIP](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc14-review.2/DeskBridge-Android-24003.zip) · [Install and pair](docs/ANDROID.md) | Signed 2.4.0-mobilefiles.2 APK. Foreground controller and file access. No desktop tile. |

[Windows 2.5.1 release](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.5.1) · [SHA-256 checksums](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.1/SHA256SUMS-2.5.1.txt) · [Changelog](docs/RELEASE.md) · [Upgrade and rollback](docs/SETUP.md#safe-switch-and-rollback)

Verify the download before opening it. Use the same Windows ZIP on both PCs. The [Windows 2.5.0 ZIP](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.0/DeskBridge-2.5.0-Windows-x64.zip) remains available for rollback. Native iOS and browser control are on hold.

## What's new in Windows 2.5.1

![Floating Windows toolbar with Capture, Paste, Page Up and Page Down](docs/images/floating-toolbar.png)

- **Use the mouse when shortcuts get intercepted.** Right-click the DeskBridge tray icon and select **Floating Capture & Paste**. Each local display gets a [draggable toolbar](docs/USAGE.md#floating-windows-toolbar). Paste and page commands check the target before acting. The bar can appear in screen viewers and screenshots.
- **Keep connection settings stable.** Scrolling over the port or mode field no longer changes it. Host and Client remember their own connection preferences. DeskBridge asks before saving a different destination or port.

The current desktops support ordered batches of up to **20 screenshots** (15 by default). On the Host you can also [resize and align display tiles](docs/USAGE.md#resize-or-align-a-display) from 25% to 400% without changing display resolution. Mac build 238 and Android 24003 are unchanged. See [Mac permission recovery](docs/MAC.md#restore-control-and-screenshots-after-upgrading-to-238) if control stops after a Mac upgrade.

## Connect your first two devices

Use only devices you have permission to control, on a trusted local network. DeskBridge works without a hosted DeskBridge service. Keep the firewall enabled and never forward its ports to the internet. Login screens, UAC prompts and other protected desktops are outside the supported workflow.

1. On the PC with the keyboard and mouse, extract the Windows ZIP and open **DeskBridge.exe**. In **Pairing**, choose **Host**. Identify displays, check the private LAN and TCP port, save settings and select **Connect**. Keep firewall protection enabled.
2. Add one peer. On the second Windows PC choose **Client** and enter the Host address, Windows port and copied Windows code. On Mac use **DB → Host and Mac pairing…** with the separate Mac code. Transfer codes privately using a trusted password manager or encrypted channel. Never post them.
3. For Android, enable Mobile on the Host, save and connect. Choose **Pair Mobile Device**. On the phone choose **Pairing → Scan QR Code**. Compare the controller ID and approve only the expected device. An existing valid pairing can reconnect directly.
4. On the Host, open **Displays**, drag the remote screens against the appropriate local edges and **Apply layout**. Move across an unobstructed shared edge with buttons up. Check the target before typing and cross back to return.

![Host settings showing two Windows screens, a Surface and a Mac](docs/images/host-dark.png)

*The app rendered this example using synthetic displays and connection state.* [View the Client, Shared Files and screenshot collection](docs/USAGE.md).

## Daily controls

- Enable clipboard sharing on participating Windows machines. Ordinary **Ctrl+V** pastes the clipboard. The default Host shortcuts **Ctrl+Alt+Shift+F9** and **Ctrl+Alt+Shift+F10** capture and paste screenshots. Keep focus steady and check the result before clearing.
- Open **Shared Files…** on the Host and grant a paired device access separately. Start with **Allow Once**. Only share material you want authorized peers to access. Pool deletions affect everyone. Check **Exit cleanup** and keep your own backups.
- Find DeskBridge near the Windows clock, including hidden tray icons. Right-click for **Disconnect** or **Exit**. Minimize for background operation. Finish transfers and check file retention before quitting. See [tray and recovery](docs/TRAY.md).
- If control sticks, release physical keys and buttons and press **Ctrl+Alt+F12** on the Host by default. Sharing may stop and require a fresh connection.

## Engineering and QA

A Client could show **Connected** while the user could no longer type or scroll. The [QA case study](docs/CASE-STUDY.md) follows how physical testing exposed that gap, how the team separated heartbeat traffic from input delivery, and why a passing simulation could still lead to a rollback.

For the latest release, compare the [owner’s observations](docs/HISTORY.md#december-31-2026--windows-251) with the [checks on the public executable](docs/RELEASE.md#verification-and-rollout). The two builds share a version label and have different checksums.

## Learn more

[Security and trust](SECURITY.md) · [Known limitations](docs/LIMITS.md) · [Troubleshooting](docs/SUPPORT.md) · [Portable AI setup guide](docs/AI-SUPPORT/START-HERE.md)

[Architecture](docs/ARCHITECTURE.md) · [Build and test](docs/BUILD.md) · [Release evidence](docs/RELEASE.md)

## License and expectations

DeskBridge is a free personal project provided as-is. It was developed through AI-assisted engineering and real-world testing. It is shared for anyone who finds it useful or educational. There is no warranty or guarantee of support, security maintenance, future updates or compatibility with future operating systems. Test your own changes before relying on them.

You may use, study, modify and redistribute DeskBridge under MIT, including for commercial purposes. Keep the copyright and license notice with copies or substantial portions. Third-party components retain their own terms.

[MIT license](LICENSE) · [Copyright and scope](COPYRIGHT.md) · [Third-party terms](docs/THIRD-PARTY.md)
