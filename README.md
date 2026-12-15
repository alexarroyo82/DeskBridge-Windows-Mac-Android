# DeskBridge

**One keyboard and mouse across a Windows desk and a Mac.** Move through a display edge, paste text or an image, collect screenshots, or exchange files over a trusted local network. A paired Android phone can drive the same desk.

[Windows x64 download](https://github.com/alexarroyo82/deskbridge-windows-personal/releases/tag/v2.4.0-portfolio.rc14) · [First setup](docs/SETUP.md) · [QA case study](docs/CASE-STUDY.md) · [AI-Assisted Setup & Technical Support](docs/AI-SUPPORT/START-HERE.md)

![Windows Host in dark mode showing a Surface to the left of two local displays and a Mac above](docs/images/host-dark.png)

*RC14 WinForms controls rendered by the application with a disposable layout and synthetic connection state.* [Compare the Client, Shared Files and screenshot collection](docs/USAGE.md).

## What you can run

| Application | Role | Review status |
|---|---|---|
| Windows 11 x64 | Host or Windows Client | One self-contained **2.4.0-portfolio.rc14** executable for both. Initial owner acceptance on two PCs. |
| macOS 14+ on Apple Silicon | Menu-bar Client | Build 237 source. Previous 236 client retained privately. No verified app download. |
| Android 12+ | Foreground controller and file participant | 2.4.0-mobilefiles.2 source. Signed owner APK withheld. |
| iOS | Unsupported | No build. |

Start with the **Host** on a trusted private network. Extract the release ZIP, run DeskBridge normally, select Host and connect. Plan a secure way to copy the long pairing code **before** setting up the second PC. Use the very same executable there in Client mode. Arrange the connected displays on the Host and apply the layout. File access needs its own approval.

## Why this project matters

The owner built a daily workflow around several physical computers, then directed a separate portfolio-readiness effort. The owner defined requirements and safety boundaries, commissioned independent review, tested on real devices and made release decisions. Coding agents assisted with implementation, investigation, tests and documentation.

A candidate passed automated checks yet crossed onto the Surface only about once in 50 attempts in use. Later, keeping the connection alive still left input stuck behind a minimized window. The [engineering timeline](docs/CASE-STUDY.md) shows why the owner rejected the first result and required **fresh input on the original authenticated session** for the second.

## Inside the project

The Windows Host owns layout and routing. A broker handles physical input. Paired clients use encrypted connections. The Windows receiver separates network progress and ordered input from passive window updates. Shared Files uses a Host-managed pool with separate, revocable grants.

| Need | Start here |
|---|---|
| Operate the desk | [Daily controls and gallery](docs/USAGE.md) · [Windows tray and recovery](docs/TRAY.md) |
| Diagnose a problem | [Decision guide](docs/SUPPORT.md) · [Limitations](docs/LIMITS.md) |
| Evaluate the design | [Source map](docs/ARCHITECTURE.md) · [Trust and safety](SECURITY.md) |
| Check the release | [Evidence and hashes](docs/RELEASE.md) · [Build and test](docs/BUILD.md) · [Third-party notices](docs/THIRD-PARTY.md) |

This is a curated publication snapshot. Original development history and raw evidence remain private. [Proprietary private evaluation](COPYRIGHT.md). No public redistribution, commercial license, warranty or future support commitment.
