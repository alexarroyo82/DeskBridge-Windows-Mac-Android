# Distribution inventory

DeskBridge project material is available under the [MIT license](../LICENSE). Retain its license and each applicable dependency notice with redistributed copies. Third-party licenses remain with their respective components.

| Material | Distribution details |
|---|---|
| Windows application and DeskBridge.Core | The RC14 single-file dependency manifest identifies the project, its core library, two runtime packs and QRCoder. The executable embeds DeskBridge's own monitor-and-pointer artwork derived from the Android project icon. The four UI pictures use the app's disposable render fixture. |
| Microsoft.NETCore.App.Runtime.win-x64 and Microsoft.WindowsDesktop.App.Runtime.win-x64 10.0.15 | Preserve runtime and desktop MIT texts and the runtime third-party notices inside the Windows ZIP. [Runtime license](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT). Windows supplies native OS components, including SQLite through the Windows API. |
| QRCoder 1.9.0 | MIT. [Retained notices](../windows/QR-LICENSES.txt). Package license and bundled notices travel with the Windows executable. |
| Gradle 9.3.1 wrapper | Unmodified wrapper JAR with Apache License 2.0 text under `META-INF/LICENSE`. [Apache 2.0 terms](https://www.apache.org/licenses/LICENSE-2.0). Wrapper SHA-256 `b3a875ddc1f044746e1b1a55f645584505f4a10438c1afea9f15e92a7c42ec13` and distribution pin checked against [Gradle's registry](https://gradle.org/release-checksums/#9.3.1). No Gradle distribution or Android SDK is shipped. |
| Android dependencies | [Runtime inventory, hashes, licenses and notices](android-notices/THIRD-PARTY-NOTICES.txt) accompany the unchanged APK. The original offline release classpath returned 61 entries, including two identical AndroidX Core 1.16.0 rows. Deduplicating and adding the flat [ZXing Core 3.5.4](https://github.com/zxing/zxing/blob/zxing-3.5.4/LICENSE) JAR gives 61 distinct artifacts. All identified Apache 2.0 through module or parent POMs. The separate test and build tools are excluded. |
| Apple frameworks | Mac 236 links 34 system framework and library entries under /System/Library or /usr/lib. The package contains only the project executable, Info.plist and signature resource seal. No bundled Apple framework, SDK, signing key or third-party library. |

For the signed package, all 48 embedded version files matched the resolved inputs. All four native libraries matched Google's AndroidX graphics-path 1.0.1 archive byte for byte across the packaged ABIs. Its AAR SHA-256 is `8ca4032b6d79b351f0b59ad4b580eddbb9423e1652f7c958830687f1eee2ec03`. The APK notice includes the ZXing project NOTICE, Kotlin attributions, Apache 2.0 and supplementary native terms. These checks reconcile the retained inputs and the available APK evidence. They cannot retrospectively prove a bit-reproducible build.

This review covers the published packages listed here. A change to dependencies, artifact scope or distribution audience needs another notice check.
