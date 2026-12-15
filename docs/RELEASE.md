# DeskBridge • private cross-platform review

**Verified release reference • 2.4.0-portfolio.rc14**. The owner reported initial Windows acceptance after the original trial was sealed. This supersedes the trial's pending physical status only for that observation. No binaries were rebuilt for publication.

[Private release and downloads](https://github.com/alexarroyo82/deskbridge-windows-personal/releases/tag/v2.4.0-portfolio.rc14-review.2) · [Setup and rollback](SETUP.md)

## Chain of custody

| Evidence | Identifier |
|---|---|
| Original engineering commit | `7f3edea82b63a2540c9a948b278c5eadf20d875e` |
| Original Windows Git tree | `e84f62f3f6277265ebb4aba5ce94e696c4d0ba78` |
| Original Windows git archive tar SHA-256 | `4c6da5817e6a731ec7e738979061bb04305b0429a66ff0c4991d39dfab7147c4` |
| DeskBridge.exe · unsigned win-x64 · 119,128,392 bytes | `a1d17fb100555ada8f0149d900818d93cdc26ac631976fd63be81ca90896236a` |
| Original owner ZIP, retained privately | `916d8390c8e225d78fd74bf36f5feeae2f5223b37a0a69361ae8b8e4a5cb97d0` |
| RC9 fallback ZIP, retained privately | `516771ed58aa3171d0558f7eb6e38e9de589e75062451fa0e300c30cd796d10f` |

All 28 locally referenced qualification receipts matched the retained SHA-256 manifest. The private evaluation ZIP repackages the original executable with notices and reviewer instructions. Its ZIP hash differs. Use **SHA256SUMS.txt** with the release assets. The publication tag identifies the curated import. Its Windows subtree can be compared with `git rev-parse HEAD:windows`. The engineering tar hash includes the original commit metadata. Rebuilding from the import can change embedded revision metadata.

## Evidence ledger

| Evidence class | Result | Scope |
|---|---|---|
| Owner report | Same RC14 build on Windows Host and Surface. Window interruption appears resolved. | Initial physical Windows acceptance. No claim of every device or long-duration success. |
| Unified receiver | 59 checks passed, including genuine minimize callbacks, same-peer input and intentional safety controls. | Separate Windows processes, private desktop, TLS loopback, synthetic input source and receiver adapter. |
| Window pressure | Host main 54/54, Host Files 56/56, Client main 54/54, Client Files 56/56. | 156 overlapping connected checkpoints verified fresh input and identity. Cleanup included process handles and job membership. |
| Routing and compatibility | 12 topology, 33 clipboard pipeline and 16 mobile network checks passed. | Synthetic dual displays, portrait, negative coordinates, Windows controllers and protocol surrogates. No physical Mac or Android test in these counts. |
| Pool | 71 passed, 2 pending. Loaded transfers progressed while input continued. | Dedicated junction and native symlink cases unavailable. Loaded uploads were intentionally aborted. Publication and hashes tested separately. |
| Conflicting three-device run | 39/39 then 35/39. | First interrupted-paste sequence investigated with separate message pumps. See case study. Original failure retained. |
| Publication smoke | Self checks 108/108. Initial recorder run 8/11 with three denied socket opens. Same executable with loopback permitted passed 108/108 and 11/11. | Local isolated runs. The failing run is an environment result. No changes to checks or application. |

These are separate test scopes. Do not sum counts into a coverage metric. See `WindowProcessTests.cs`, `WindowContinuityTests.cs`, `FlightTests.cs`, `PoolQualification.cs` and [tests/windows_smoke.py](../tests/windows_smoke.py). Original receipts, including failures, remain private.

## Platform evidence and download map

The **review.2** suffix identifies a documentation and packaging update. All three platform source trees and the Windows executable are unchanged from publication `7446815cdfc8a89c5435bbc9348c540a99a4018d`. No Windows, Android or Mac application was rebuilt for this edition. Use the private release's **SHA256SUMS.txt** for transport ZIPs and both support editions. The app hashes below are independent of ZIP compression.

| Named asset | What it contains | Instructions |
|---|---|---|
| DeskBridge-RC14-Windows-x64.zip | One accepted Windows executable, both roles, notices and guides | [Setup](SETUP.md) |
| DeskBridge-Android-24003.zip | Original signed APK and runtime notices | [Android](ANDROID.md) |
| DeskBridge-Mac-237-SOURCE.zip | All 14 Mac source, build and test files. Requires an Apple Silicon build. | [Mac](MAC.md) |
| DeskBridge-RC14-Support.md and DeskBridge-RC14-Support.zip | Single reference and illustrated folder from this same revision | [AI support](AI-SUPPORT/START-HERE.md) |

### Mac • native artifact blocked

- **Latest source.** 2.3.0 build 237, engineering commit `cd635c2fdb72cdad9f038dbec0ba893dae584f62` on Dec 9, 2026. Git subtree `25206cb43b9e36d13b677c0187ebe9cfbbff2d76`. Relative to 236, only the menu client, plist and build script changed. The new Identify action uses the Host protocol. Target arm64, macOS 14+. No Intel claim.
- **Prior reference.** Build 236 source kit dated Nov 23, SHA-256 `d0011bc194d27332b9cd276e2e8efdad73eec34721bcdcb24b0ff769f93e3c87`. All 14 tracked files agree with the Dec 8 baseline `c3db7a61febb6439a06c7d06b2c4663f4a99c4f6`, Mac tree `d252cbfdb6600a835922bf184f77940986a6af89`. These identifiers describe source. Native app hash, build date, signer and exact installed build remain unverified.
- **Native evidence.** The owner reported a built, running 2.0 client, a later 2.3.0 compilation and signing success followed by failed self-tests, and subsequently working 2.3.0 three-desktop transfers. Continued Mac operation was reported during Windows portfolio work. Prior handoffs identify 236 as the working reference. No exact passing 236 or 237 bundle receipt ties that usage to a signed binary. Neither the earlier directory error nor the build 235 process kill and log error qualifies as a pass.
- **Recovery search.** No complete native Mach-O application or verified installable archive in the retained project builds, downloads and release evidence. Six app-shaped directories were five packaging fixtures with shell substitutes and one missing an executable. No approved Apple Silicon builder here. The local script uses ad-hoc signing with identifier `local.deskbridge.mac2`. A distributable signed, Gatekeeper-assessed app would require independent native verification and a suitable distribution identity and notarization workflow. No native acceptance of 237 is implied.
- **Interoperability.** The Mac wire and file paths remain at the prior protocol, with Identify support in RC14. Check menu, permissions, keyboard, scrolling, files, clipboard, screenshots, disconnect, quit and account transitions with the [native guide](MAC.md). Surrogates cannot establish those results.

### Android • signed controller available

- **Latest feature source and retained successful build.** `local.deskbridge.mobile`, `2.4.0-mobilefiles.2` code 24003, API 31 minimum and target 37. The original release output and owner-review APK match byte for byte. The output timestamp is Nov 26, 2026 at 10:36 Central. This is a filesystem observation, without an independently signed build timestamp. A higher-numbered 24004 rollback artifact in the older 2.1.3 line does not supersede this feature set and can prevent an in-place downgrade.
- **Provenance.** The retained pre-import source ZIP has SHA-256 `28356ea9bb398cca1883fcb165000e16b361999a1fc08466d014839c41a5723e`. All 19 main and 15 test files agree with the published Android source. The later Dec 8 engineering import `c3db7a61febb6439a06c7d06b2c4663f4a99c4f6` has Android tree `f712090697e829a58cad8b2ab5c8adbcdbb2c7f4`. It separates debug identity and external signing and resolves ZXing through Maven. The original JAR matches the published Core 3.5.4 bytes. This is retrospective source correspondence. There is no originating Git build attestation.
- **Integrity.** APK SHA-256 `c9218b59a6d96e3d4cf95a9df0b5755f67f6747434daa81694942d165c440fdb`. APK signature v2 verified, one signer, DeskBridge Personal Test (Local Personal Utility). Certificate SHA-256 `4de252e80977627a4d5352a33d63b2dd97e41a7e8ea696f99307ad70a5e02a21` also verified on retained 2.1.3 code 21006. Internet, local network, camera and a signature-scoped receiver permission. No unrestricted storage permission. See [notices](THIRD-PARTY.md).
- **Evidence limits.** The owner reported use of the 2.1 series including 2.1.2 navigation, a later 2.1.3-era incident and ongoing paired phone use. The exact installed version, certificate and latest physically accepted APK hash were not established. The retained mobilefiles.2 record includes 98 JVM/Robolectric checks and lint with eight warnings and no errors. The Host qualification exercised QR decoding, TLS enrollment decisions and pool transfers with fixtures. Nine relevant enrollment, mobile and file authorization source files agree with the RC14 line after line-ending normalization. Transport heartbeat handling and optional display data evolved. RC14 compatibility checks support the protocol path. They do not verify a real phone's camera, picker, update, LAN policy or a complete physical RC14 pairing.

The earlier mobilefiles.2 qualification retained failures too. A concurrent desktop consent test exposed conflicting temporary settings writes. Two corrected runs including reload passed after serialized Host updates. A separate mobile test parked the controller before a grant observation. The fixture added a handshake and retained the retirement checks. Keep transfers foregrounded and verify the destination after interruptions. A document provider crash during publication can leave a partial copy.

The publication checks used local artifacts. Hosted Actions remain disabled. Review access is private and does not grant onward distribution rights.
