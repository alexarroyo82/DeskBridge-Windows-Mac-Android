# DeskBridge — Windows · macOS · Android

**One keyboard and mouse across a Windows desk and a Mac.** Move through a display edge, paste text or an image, collect screenshots, or exchange files over a trusted local network. A paired Android phone can drive the same desk.

[Private downloads](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.4.0-portfolio.rc14-review.2) · [First setup](docs/SETUP.md) · [QA case study](docs/CASE-STUDY.md) · [AI-Assisted Setup & Technical Support](docs/AI-SUPPORT/START-HERE.md)

![Windows Host in dark mode showing a Surface to the left of two local displays and a Mac above](docs/images/host-dark.png)

*RC14 WinForms controls rendered by the application with a disposable layout and synthetic connection state.* [Compare the Client, Shared Files and screenshot collection](docs/USAGE.md).

## What you can run

| Application | Role | Review status |
|---|---|---|
| Windows 11 x64 | Host or Windows Client | One self-contained **2.4.0-portfolio.rc14** executable for both. Initial owner acceptance on two PCs. |
| macOS 14+ on Apple Silicon | Menu-bar Client | [2.3.0 build 236 app](docs/MAC.md) for private evaluation. Ad-hoc signed, no notarization. Separate build 237 source kit. |
| Android 12+ | Foreground controller and file participant | [Signed 2.4.0-mobilefiles.2 APK](docs/ANDROID.md) with notices, code 24003. |
| iOS | Unsupported | No build. |

Download the current [Windows ZIP](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc14-review.2/DeskBridge-RC14-Windows-x64.zip), [Mac 236 ZIP](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc14-review.2/DeskBridge-Mac-2.3.0-236-arm64-private.zip) or [Android ZIP](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc14-review.2/DeskBridge-Android-24003.zip) and the [checksums](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc14-review.2/SHA256SUMS-Cross-Platform.txt). **Mac reviewers should read the [first-launch requirements](docs/MAC.md) before opening the app.** Default Gatekeeper assessment rejected the ad-hoc signature. Managed Macs may require a notarized build.

## Set up your first desk

1. [Install the Windows Host](docs/SETUP.md) from **DeskBridge-RC14-Windows-x64.zip**. Verify it, identify the local monitors, save and connect on your private LAN.
2. Prepare a secure way to copy the correct long pairing code. Use the Host's Copy controls or the phone invitation. Keep secrets out of support messages.
3. Add one destination at a time. [Use the same EXE on a Windows Client](docs/SETUP.md), [install the Mac 236 app without compiling](docs/MAC.md) or [install the signed controller from DeskBridge-Android-24003.zip](docs/ANDROID.md).
4. Connect, confirm the individual peer and arrange the desktop tiles on the Host. Apply the layout. Check pointer crossing, typing, release and return. Test Android in the foreground. File access requires separate approval.

## Why this project matters

On November 5, 2026 the owner asked for two Windows computers to share a keyboard, mouse and clipboard. By the next morning the owner was testing the first working build. The [development record](docs/HISTORY.md) follows 18 documented feedback dates through Mac and Android expansion, failed trials, recovery, and the later private portfolio review. The owner defined requirements and safety boundaries, commissioned independent review, tested on real devices and made release decisions. Coding agents assisted with implementation, investigation, tests and documentation.

A candidate passed automated checks yet crossed onto the Surface only about once in 50 attempts in use. Later, keeping the connection alive still left input stuck behind a minimized window. The [engineering case study](docs/CASE-STUDY.md) shows why the owner rejected the first result and required **fresh input on the original authenticated session** for the second.

## Inside the project

The Windows Host owns layout and routing. A broker handles physical input. Paired clients use encrypted connections. The Windows receiver separates network progress and ordered input from passive window updates. Shared Files uses a Host-managed pool with separate, revocable grants.

| Need | Start here |
|---|---|
| Operate the desk | [Daily controls and gallery](docs/USAGE.md) · [Windows tray and recovery](docs/TRAY.md) |
| Diagnose a problem | [Decision guide](docs/SUPPORT.md) · [Limitations](docs/LIMITS.md) |
| Evaluate the design | [Source map](docs/ARCHITECTURE.md) · [Trust and safety](SECURITY.md) |
| Check the release | [Evidence and hashes](docs/RELEASE.md) · [Build and test](docs/BUILD.md) · [Third-party notices](docs/THIRD-PARTY.md) |

This is a curated publication snapshot. Original development history and raw evidence remain private. [Proprietary private evaluation](COPYRIGHT.md). No public redistribution, commercial license, warranty or future support commitment.
