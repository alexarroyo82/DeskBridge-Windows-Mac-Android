# DeskBridge releases

## [Windows 2.5.1](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.5.1) · December 31, 2026

[**Windows 11 x64 ZIP**](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.1/DeskBridge-2.5.1-Windows-x64.zip) · [SHA-256 checksums](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.1/SHA256SUMS-2.5.1.txt) · [Installation and upgrades](SETUP.md) · [Windows 2.5.0 rollback](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.0/DeskBridge-2.5.0-Windows-x64.zip)

Use the same **DeskBridge.exe** for the Host and Windows Client. The Windows download is unsigned and self-contained. Install it only where local policy permits. The [Mac 238 DMG](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.0/DeskBridge-Mac-2.5.0-238-arm64.dmg) and [Android 24003 ZIP](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc14-review.2/DeskBridge-Android-24003.zip) remain on their original releases.

### What's new in Windows 2.5.1

- **Floating Capture & Paste.** Enable the [four-button toolbar](USAGE.md#floating-windows-toolbar) from the Windows tray. Each local display remembers its own position. Capture and Paste use the existing screenshot collection. Page Up and Page Down act on the focused application. If DeskBridge cannot verify the target, it refuses the paste or page command. The bar can appear in screen viewers and screenshots.
- **Connection settings.** Scrolling over the TCP port or mode control no longer changes its value. Host and Client retain separate ports, pairing credentials and automatic connection preferences. DeskBridge asks before saving a different destination or listening port. A missing Client port requires an explicit choice.

### Verification and rollout

The owner reported reliable daily use of the Windows trial. The published executable was rebuilt to remove private compiler paths and omit application debug symbols. It reports the same version as the trial but has a different SHA-256. The only subsequent Windows source changes were to two synthetic test files. Application logic and safety deadlines stayed unchanged.

All **11 isolated Windows suites** passed on the published executable. These were local runs on an inactive desktop with disposable data.

| Area | Recorded result |
|---|---|
| Application and endpoint checks | 116 self-checks and 35 connection settings checks passed. |
| Toolbar and windows | 45 toolbar checks, 64 visibility samples, seven layout checks and 17 window continuity checks passed. |
| Input during screenshot delivery | One session delivered 20 images in order, all 3,052 movements and all 763 wheel events. No stale input or safety stop was recorded. |
| Recovery | Missing release proof kept sharing stopped. Verified release allowed a fresh authenticated route. |
| Wheel retirement and Flight Recorder | Five retirement cases passed. The recorder distinguished two completed timing samples from a separate, safely interrupted operation. |

The physical trial and isolated tests cover different conditions. The earlier overnight UI expiry remains unexplained. See [known limitations](LIMITS.md) and the [release preparation record](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/pull/1).

### Download verification

| Item | Identity |
|---|---|
| Windows build | `2.5.1-endpoint.1` |
| Windows ZIP SHA-256 | `5eef332ad9fb370803896c9ac134971fd2fcf79d560090050e79161f5c6d5051` |
| Published EXE SHA-256 | `4d195e9bbb7a509f52e11c818f2b874632d812bb219f317fc891a3680d5771ef` |
| [Tagged source](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/tree/v2.5.1) | `48f6f8ae5629845a566d98ac1fd76c9d25ac7401` |
| Windows source tree | `982b279995fa241c5a3aba2c9599a8a49a26a8dc` |

For the offline guides, choose the [single Markdown document](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.1/DeskBridge-2.5.1-Support.md) or [illustrated ZIP](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.1/DeskBridge-2.5.1-Support.zip). The packaged guides reflect the release snapshot. Use the [current setup instructions](SETUP.md#safe-switch-and-rollback) for upgrades and rollback. Preserve pairing and back up closed profiles and the Shared Files pool. Older Windows versions may discard the inactive role’s preferences when saving settings.

## [2.5.0](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.5.0) · December 26, 2026

[**Windows 11 x64 ZIP**](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.0/DeskBridge-2.5.0-Windows-x64.zip) · [**Apple Silicon DMG**](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.0/DeskBridge-Mac-2.5.0-238-arm64.dmg) · [**Android 24003 ZIP**](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc14-review.2/DeskBridge-Android-24003.zip) · [SHA-256 checksums](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.0/SHA256SUMS-2.5.0.txt)

Use the same Windows executable on the Host and Client. Update participating desktops before increasing the screenshot limit. Android users can keep their existing app.

### What's new

- **Screenshot batches.** The Windows Host still defaults to 15 images. In **Screenshots**, set **Images** to 5–20 and save settings. Windows and Mac build 238 support 20 in order, subject to the cache budget. Paste, cancellation, receipt-based resume and completed-batch cleanup remain available. Check the destination before retrying an interrupted paste. A dispatched command cannot guarantee that the receiving app accepted an image.
- **A more flexible display map.** Right-click a tile in the Host's **Displays** view, choose a virtual size from **25% to 400%** and align edges or centers horizontally and vertically. Select **Update preview**, then **Apply layout**. The Windows Client follows the Host's arrangement. Physical resolutions and system scaling stay unchanged.
- **Mac installation.** Build 238 supports 20 images and comes in a drag-and-drop disk image. It retains the app identifier and account-based Keychain storage.
- **Android.** The original signed 24003 distribution remains a foreground controller with separately authorized Shared Files access. It can trigger capture or paste on the active desktop. It cannot receive a desktop screenshot collection. Native iOS and the PWA remain on hold.

### Why the Windows settings window could interrupt sharing

Physical testing exposed repeated `UiExpired` stops. Even with no user activity, a maximized settings window could repeatedly repaint its child controls. Under contention, the UI thread could miss its progress deadline. The safety monitor then retired sharing and the authenticated sessions. Windows now buffers the scrolling panel locally, avoids repainting the whole control tree and waits for resize activity to settle before sizing the viewport and fitting its contents together.

| Controlled Windows comparison | Previous behavior | Corrected behavior |
|---|---:|---:|
| Idle child paint callbacks in about two seconds | 3,496 | 0 |
| Host UI thread CPU time over the same interval | 1,547 ms | 16 ms |
| Maximum observed UI heartbeat gap under matched contention | 656 ms | 31 ms |
| Original authenticated session in that test | Lost | Preserved |

The idle comparison used a maximized 1920 × 1009 client area at 96 DPI. The contention comparison used a real WinForms message loop, authenticated loopback and competing work on one logical CPU. These measurements describe this UI workload. They cannot predict total Windows CPU savings or guarantee recovery under every load.

The 250 ms input freshness limit and 650 ms safety lease remain in force. Automatic recovery is bounded and requires safe retirement, verified input release where required and fresh authentication. Ambiguous ownership or a genuine stall can still stop sharing and require manual Connect.

### Install and upgrade

- **Windows** · [Setup and rollback](SETUP.md). Verify the ZIP, then extract it into a new folder on each PC. The self-contained unsigned executable reports `2.5.0-expansion.6`. Before switching, finish transfers, confirm Shared Files exit cleanup is off, exit both old copies and back up each closed profile privately.
- **macOS 14+ on Apple Silicon** · [Mac installation and pairing](MAC.md). Quit the old Client, keep a backup, open the verified DMG and drag **DeskBridge Mac** to **Applications**. Replace the old copy if upgrading, eject and reopen from Applications under the same account. Keep the existing pairing. The app is **ad-hoc signed, without Developer ID or Apple notarization**. Default Gatekeeper assessment rejected the app. For an unidentified-developer warning only, if you verified the hash, trust this build and policy permits, follow [Apple's per-app Open Anyway procedure](https://support.apple.com/en-us/102445). Stop for malware, damage or policy warnings. Never disable Gatekeeper.
- **Android 12+** · [Install and pair the unchanged controller](ANDROID.md).

### If mouse or keyboard control fails after a Mac upgrade

Quit DeskBridge Mac. In **System Settings → Privacy & Security**, remove the old DeskBridge entry from **each** list below. Add the updated `/Applications/DeskBridge Mac.app` back to each list and enable it. Relaunch and test control and capture.

1. Screen & System Audio Recording
2. Input Monitoring
3. Device Control & Data Access

Simply toggling the old entries failed on the tested Mac. Removing and re-adding all three restored control. The client checks permission to post input events (Accessibility) and screen capture access for screenshots. It does not independently check Input Monitoring. The combined result cannot establish that every Mac requires it. Labels vary by macOS version.

### Verification and rollback

The owner reported reliable use of the tested Windows build so far, verified virtual resizing and tested 20-image capture and paste with Mac 238. Windows fixture results and physical observations have different scopes. [Source revision](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/commit/c2c6d68175c1d9c2527ae2afd405fb24d8ae87d3) · [MIT license](../LICENSE)

Preserve unfinished batches and return the limit to 15 before using older desktops. Use [Windows RC16](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.4.0-portfolio.rc16) on both PCs for public rollback or restore [Mac 236](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc14-review.2/DeskBridge-Mac-2.3.0-236-arm64.zip) under the original account. Keep backups and pairing data private.

#### Artifact identities

| Item | SHA-256 |
|---|---|
| DeskBridge.exe · 119,265,602 bytes | `afc77970b9f961aab3cb2308986acf5a7a522fbe08f1aa24941e1f26f0de0b4f` |
| Mac 238 disk image | `9f732fd1e9010d84d099c201047678388dde940a971d0736409049b73c0fa085` |
| DeskBridgeMac executable inside the app | `9d6fcc55641baf385b5fbd56b558eee63a2f8c7bd4c95fe10cbab0d554c78923` |
| Existing Android ZIP | `f8fb43fdc9e109001f3a69caa71753d05bde1927b40e56729307fa5f3ef807d5` |

The public Windows ZIP includes updated public guides and notices around the unchanged tested executable. Use the [download manifest](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.5.0/SHA256SUMS-2.5.0.txt) for the archive digests. The Mac DMG is byte-identical to the tested image. The Android link serves the existing archive.

#### What the checks covered

The matched comparison above isolated the repaint mechanism. Two preliminary message-loop controls timed out. A first change to panel buffering alone still failed a separate connected resize trial and lost motion under pressure. The final build also defers viewport layout. The controlled failure demonstrates a cause of UI starvation. Individual field stops lacked exact UI stacks.

- Windows 2.5.0-expansion.6 passed 59/59 two-process checks. The original peers, broker and route survived all 41 connected checkpoints. A 20-image run pasted in order with 3,052 moves and 763 scrolls delivered and a peak observed UI gap of 93 ms. Release checks refused automatic recovery with missing proof or held controls.
- Other Windows results included 17/17 window continuity, 12/12 presentation, 7/7 layout, 116/116 built-in checks and 40/40 three-device checks. These used isolated windows, test input and capture adapters and a protocol stand-in for the Mac.
- The native arm64 app and the mounted DMG copy passed strict signature checks and offline self-tests. Native verification and the owner's physical observations do not imply Apple distribution approval. See [limits](LIMITS.md).

## Windows RC16 · rollback · December 17, 2026

[Download Windows x64](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc16/DeskBridge-RC16-Windows-x64.zip) · [SHA-256 list](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc16/SHA256SUMS-RC16.txt) · [Setup and rollback](SETUP.md) · [Release notes](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.4.0-portfolio.rc16)

Use the same self-contained, unsigned executable for Windows Host and Client. The owner reported normal use on physical hardware with no recurrence of the unexpected mouse returns or other significant issues before approving release. The public ZIP contains the tested executable and updated guides.

| Release identity | Value |
|---|---|
| Product version | `2.4.0-portfolio.rc16` |
| Application source | [c9c3f9f](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/commit/c9c3f9f0cac76551ede0e57885c42022a43cdfda) |
| Windows source tree | `37527eb910e7356a010faba959b46f93baa62c42` |
| DeskBridge.exe SHA-256 | `03d4b16d626d40750fe8b44ea443ba0175a592d5ede8f5270b27f11f4c10d7b7` |

### Changelog

- **Screenshot retransmission.** The Windows Host no longer sends an unsolicited copy of a captured image back to the exact Surface connection that supplied it. The Surface already cached the image before upload. This avoids unnecessary traffic that could fill the Client receive queue and force a return to the Host. The Host still validates and stores the image, acknowledges the upload and sends it to other eligible peers. Explicit copy and paste staging still transfer and require acknowledgement.
- **Input during screenshot updates.** The Windows Client queues upload acknowledgements with bounded collection updates. Once the collection state is applied, fresh key and button presses can proceed in order while the view redraws. Existing freshness checks, held-input cleanup and ordering barriers for clipboard and batch commands remain.

RC16 retains the RC15 paste initiation and final cleanup fixes. In isolated tests, the same large screenshot workload that disconnected RC14 and RC15 preserved the original route and authenticated connection on RC16. All five focused capture and route scenarios, ten batch recovery cases and 59 two-process Windows checks passed. Input and clipboard adapters simulated device activity. The Host records establish Surface reconnects around captures. The precise cause of each field interruption remains unconfirmed.

## Windows RC15 · rollback · December 16, 2026

[Download Windows x64](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc15/DeskBridge-RC15-Windows-x64.zip) · [SHA-256 list](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc15/SHA256SUMS-RC15.txt) · [Setup and rollback](SETUP.md) · [Release notes](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.4.0-portfolio.rc15)

Use the same unsigned `DeskBridge.exe` for Host and Client on Windows 11 x64. The owner tested this executable on physical hardware, reported significantly improved screenshot paste reliability and approved publication. The public ZIP includes updated guides and notices. Its executable matches the owner trial byte for byte.

| Release identity | Value |
|---|---|
| Product version | `2.4.0-portfolio.rc15` |
| Application source | [a383ef2](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/commit/a383ef21c55d510c4fdfe746ab9dd10316fc287b) |
| Windows source tree | `a39a39eb44f408c7fe44f69139edf77ec71a8b23` |
| DeskBridge.exe SHA-256 | `209ac08b741ae6aeda1f5b636d434aaae436c3ca8abf355d823eef53936c8fc5` |

### Changelog

- **Paste initiation.** A slow Surface display update could delay the focus request until it expired. The Host now requests focus before sending that batch's waiting display update. The receiver still checks freshness and focus. A physical middle click and a mouse utility's keyboard chord can both request paste. The field recorder does not identify every missed click.
- **Screen crossings.** After the Host records all commands issued, moving to another screen allows the original batch to finish cleanup. Earlier crossings still cancel unfinished delivery. Auto-clear requires a completed result. Check the receiving app before retrying because dispatch alone cannot confirm acceptance.

The isolated Windows run passed 109 self-checks, 10 batch recovery cases, 13 input expiry checks, 33 clipboard pipeline cases and 39 three-device cases. Tests used synthetic input, clipboard and focus adapters, authenticated loopback sessions and a Mac protocol surrogate. The two targeted regressions first failed with RC14 logic, including a controlled 350 ms presentation delay. The initial sandboxed fixture timed out during connection setup. No change to safety deadlines or automatic replay policy was needed.

## Windows RC14 · rollback

[Previous Windows download and checksums](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.4.0-portfolio.rc14) · [Setup and rollback](SETUP.md)

The following evidence describes the original RC14 qualification. The owner later reported initial physical acceptance on Windows.

## RC14 chain of custody

| Evidence | Identifier |
|---|---|
| Original engineering commit | `7f3edea82b63a2540c9a948b278c5eadf20d875e` |
| Original Windows Git tree | `e84f62f3f6277265ebb4aba5ce94e696c4d0ba78` |
| Original Windows git archive tar SHA-256 | `4c6da5817e6a731ec7e738979061bb04305b0429a66ff0c4991d39dfab7147c4` |
| DeskBridge.exe · unsigned win-x64 · 119,128,392 bytes | `a1d17fb100555ada8f0149d900818d93cdc26ac631976fd63be81ca90896236a` |
| Original owner ZIP, retained privately | `916d8390c8e225d78fd74bf36f5feeae2f5223b37a0a69361ae8b8e4a5cb97d0` |
| RC9 fallback ZIP, retained privately | `516771ed58aa3171d0558f7eb6e38e9de589e75062451fa0e300c30cd796d10f` |

All 28 locally referenced qualification receipts matched the retained SHA-256 manifest. The RC14 ZIP repackages the original executable with notices and setup instructions. Its ZIP hash differs. For the cross-platform downloads use **SHA256SUMS-Cross-Platform.txt**. The Windows archive release also has **SHA256SUMS.txt**. The publication tag identifies the curated import. Its Windows subtree can be compared with `git rev-parse HEAD:windows`. The engineering tar hash includes the original commit metadata. Rebuilding from the import can change embedded revision metadata.

## RC14 evidence ledger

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

## Historical 2.4.0 download map and evidence

The [RC16](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.4.0-portfolio.rc16) release preserves the previous Windows build and its guides. The [Mac and Android release](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/tag/v2.4.0-portfolio.rc14-review.2) retains the existing packages and [their checksums](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc14-review.2/SHA256SUMS-Cross-Platform.txt). Its Windows download and bundled guides are historical RC14 copies. For the Mac ZIP the license is outside the signed bundle. The original extracted app passed native offline tests. The repack check compared every bundle file and mode without a fresh native launch.

| Named asset | What it contains | Instructions |
|---|---|---|
| [DeskBridge-RC16-Windows-x64.zip](https://github.com/alexarroyo82/DeskBridge-Windows-Mac-Android/releases/download/v2.4.0-portfolio.rc16/DeskBridge-RC16-Windows-x64.zip) | RC16 for both Windows roles, notices and guides | [Setup](SETUP.md) |
| DeskBridge-Android-24003.zip | Original signed APK and runtime notices | [Android](ANDROID.md) |
| DeskBridge-Mac-2.3.0-236-arm64.zip | Original menu-bar Client for Apple Silicon macOS 14+, ad-hoc signed and unnotarized | [Installation and first launch](MAC.md) |
| DeskBridge-Mac-237-SOURCE.zip | All 14 Mac source, build and test files. Requires an Apple Silicon build. | [Mac](MAC.md) |
| DeskBridge-RC16-Support.md and DeskBridge-RC16-Support.zip | Single reference and illustrated folder from the RC16 revision | [AI support](AI-SUPPORT/START-HERE.md) |

### Mac • recovered app, December 15, 2026

| Check | Result |
|---|---|
| Running app | Two user sessions reported the same application executable under /Applications. Launch Services registration and the executable file identity were corroborated for the accessible account. Both original processes remained running. |
| Identity | DeskBridge Mac.app · local.deskbridge.mac2 · 2.3.0 build 236 · arm64 only. Mach-O and plist both specify macOS 14.0 minimum. Executable file dated Nov 23, 2026. |
| ZIP SHA-256 | `1a74a0411deeb054b2d9d3a472f5d61bc39986efe4fab6c5d122050d9db770a1` |
| Executable SHA-256 | `c331901b0b29929f016b1095d02a722aed5f2351c058f4359bfb7b5a633cb5d0` |
| Signature | Original ad-hoc signature, CDHash `8b7fad3a723276acbe39a13e51c6675c7660c915`, no team or embedded entitlements. No available Developer ID Application identity in the authorized build context. |
| Packaging | A metadata-preserving copy was staged separately. The archive allowlist includes only the executable, Info.plist and CodeResources. Private per-machine attributes and account state are excluded. All three files and their modes matched the installation after extraction. |
| Native checks | On Apple Silicon macOS 27.2.1 with Xcode 27.2, plist lint, strict deep signature verification and offline self-test passed on the staged bundle and again after native extraction. Covered pairing validation, frame and PNG vectors, key mapping, session eligibility, file publication, collision, digest, cancellation, retirement and upload negotiation. |
| Distribution | Gatekeeper enabled. `spctl` rejected automatic execution approval (3). `syspolicy_check distribution` failed (70), reporting ad-hoc signing and no stapled notarization ticket. No notarization workflow applied. Launch only where local policy permits per-app approval. No downloaded Finder launch or new account permission changes tested. |
| Windows RC14 | Build 236 and the RC14 tree use identical protocol vectors. Native vectors passed. The retained 236 and 237 sources share wire, file and input implementations. Host protocol fixtures and prior owner use support compatibility. No fresh authenticated RC14-to-236 hardware test or proof of every GUI workflow. |

**Source distinction.** The original published app is the original installed executable, without a rebuild or re-signing. Its plist matches the retained 236 source. These checks establish artifact identity, without claiming a reproducible binary build.

- **Historical source.** 2.3.0 build 237, engineering commit `cd635c2fdb72cdad9f038dbec0ba893dae584f62` on Dec 9, 2026. Git subtree `25206cb43b9e36d13b677c0187ebe9cfbbff2d76`. Relative to 236, only the menu client, plist and build script changed. The new Identify action uses the Host protocol. Target arm64, macOS 14+. No Intel claim.
- **Prior reference.** Build 236 source kit dated Nov 23, SHA-256 `d0011bc194d27332b9cd276e2e8efdad73eec34721bcdcb24b0ff769f93e3c87`. All 14 tracked files agree with the Dec 8 baseline `c3db7a61febb6439a06c7d06b2c4663f4a99c4f6`, Mac tree `d252cbfdb6600a835922bf184f77940986a6af89`. These identifiers describe source. The earlier build 235 kill remains unexplained. Its failure does not count as a pass for either build.

### Android • signed controller available

- **Latest feature source and retained successful build.** `local.deskbridge.mobile`, `2.4.0-mobilefiles.2` code 24003, API 31 minimum and target 37. The original release output and owner-review APK match byte for byte. The output timestamp is Nov 26, 2026 at 10:36 Central. This is a filesystem observation, without an independently signed build timestamp. A higher-numbered 24004 rollback artifact in the older 2.1.3 line does not supersede this feature set and can prevent an in-place downgrade.
- **Provenance.** The retained pre-import source ZIP has SHA-256 `28356ea9bb398cca1883fcb165000e16b361999a1fc08466d014839c41a5723e`. All 19 main and 15 test files agree with the published Android source. The later Dec 8 engineering import `c3db7a61febb6439a06c7d06b2c4663f4a99c4f6` has Android tree `f712090697e829a58cad8b2ab5c8adbcdbb2c7f4`. It separates debug identity and external signing and resolves ZXing through Maven. The original JAR matches the published Core 3.5.4 bytes. This is retrospective source correspondence. There is no originating Git build attestation.
- **Integrity.** APK SHA-256 `c9218b59a6d96e3d4cf95a9df0b5755f67f6747434daa81694942d165c440fdb`. APK signature v2 verified, one signer, DeskBridge Personal Test (Local Personal Utility). Certificate SHA-256 `4de252e80977627a4d5352a33d63b2dd97e41a7e8ea696f99307ad70a5e02a21` also verified on retained 2.1.3 code 21006. Internet, local network, camera and a signature-scoped receiver permission. No unrestricted storage permission. See [notices](THIRD-PARTY.md).
- **Evidence limits.** The owner reported use of the 2.1 series including 2.1.2 navigation, a later 2.1.3-era incident and ongoing paired phone use. The exact installed version, certificate and latest physically accepted APK hash were not established. The retained mobilefiles.2 record includes 98 JVM/Robolectric checks and lint with eight warnings and no errors. The Host qualification exercised QR decoding, TLS enrollment decisions and pool transfers with fixtures. Nine relevant enrollment, mobile and file authorization source files agree with the RC14 line after line-ending normalization. Transport heartbeat handling and optional display data evolved. RC14 compatibility checks support the protocol path. They do not verify a real phone's camera, picker, update, LAN policy or a complete physical RC14 pairing.

The earlier mobilefiles.2 qualification retained failures too. A concurrent desktop consent test exposed conflicting temporary settings writes. Two corrected runs including reload passed after serialized Host updates. A separate mobile test parked the controller before a grant observation. The fixture added a handshake and retained the retirement checks. Keep transfers foregrounded and verify the destination after interruptions. A document provider crash during publication can leave a partial copy.

The publication checks used local artifacts. Hosted Actions remain disabled. See [license scope](../COPYRIGHT.md) for redistribution.
