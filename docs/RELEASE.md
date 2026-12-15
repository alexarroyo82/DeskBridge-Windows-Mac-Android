# RC14 • private Windows evaluation

**Verified release reference • 2.4.0-portfolio.rc14**. The owner reported initial Windows acceptance after the original trial was sealed. This supersedes the trial's pending physical status only for that observation. No binaries were rebuilt for publication.

[Private release and downloads](https://github.com/alexarroyo82/deskbridge-windows-personal/releases/tag/v2.4.0-portfolio.rc14) · [Setup and rollback](SETUP.md)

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

## Other platforms

- **Mac.** Working reference 2.3.0 build 236 per prior records. Source here is build 237 with menu-initiated Identify. No verified Apple Silicon app archive, distribution signature or notarization in the release inputs. No Mac binary attached.
- **Android.** Retained APK `local.deskbridge.mobile`, version `2.4.0-mobilefiles.2` code 24003, SHA-256 `c9218b59a6d96e3d4cf95a9df0b5755f67f6747434daa81694942d165c440fdb`. Signature verified locally. Certificate SHA-256 `4de252e80977627a4d5352a33d63b2dd97e41a7e8ea696f99307ad70a5e02a21` matches the prior owner package receipt. The 19 main and 15 test files match the retained source archive. Build configuration separates debug identity and external signing. Minimum API 31, target 37. Internet, local network, camera and app-scoped dynamic receiver permission are declared. No unrestricted storage permission. The APK is withheld pending complete third-party notice reconciliation. No assertion about a particular installed phone.
- **Verification.** Source and packaging checks are local. Hosted Actions are disabled. There is no hosted Windows, Mac or Android CI pass. The portable support edition carries the same evidence limits.
