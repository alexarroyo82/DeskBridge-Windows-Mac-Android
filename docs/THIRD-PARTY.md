# Distribution inventory

DeskBridge is privately owned. Review access grants no permission to republish the project or distribute builds. Third-party licenses remain with their respective components.

| Material | Review action |
|---|---|
| Windows application and DeskBridge.Core | The RC14 single-file dependency manifest identifies the project, its core library, two runtime packs and QRCoder. The executable embeds DeskBridge's own monitor-and-pointer artwork derived from the Android project icon. The four UI pictures use the app's disposable render fixture. |
| Microsoft.NETCore.App.Runtime.win-x64 and Microsoft.WindowsDesktop.App.Runtime.win-x64 10.0.15 | Preserve runtime and desktop MIT texts and the runtime third-party notices inside the Windows ZIP. [Runtime license](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT). Windows supplies native OS components, including SQLite through the Windows API. |
| QRCoder 1.9.0 | MIT. [Retained notices](../windows/QR-LICENSES.txt). Package license and bundled notices travel with the Windows executable. |
| Gradle 9.3.1 wrapper | Unmodified wrapper JAR with Apache License 2.0 text under `META-INF/LICENSE`. [Apache 2.0 terms](https://www.apache.org/licenses/LICENSE-2.0). Wrapper SHA-256 `b3a875ddc1f044746e1b1a55f645584505f4a10438c1afea9f15e92a7c42ec13` and distribution pin checked against [Gradle's registry](https://gradle.org/release-checksums/#9.3.1). No Gradle distribution or Android SDK is shipped. |
| Android dependencies | Kotlin, coroutines, AndroidX, Compose, [ZXing Core 3.5.4](https://github.com/zxing/zxing/blob/zxing-3.5.4/LICENSE) and test dependencies resolve during builds under upstream terms. The signed APK includes AndroidX native graphics libraries across four ABIs and multiple transitive components. The retained license entries do not establish complete notice coverage for the resolved release graph. Reconcile all required texts and attributions, including native components, before binary redistribution. No APK or signing material is supplied. |
| Apple frameworks | Apple platform frameworks are linked by the native build. No SDK, signing identity, Apple framework binaries or Mac app are supplied. |

This review covers the private evaluation materials listed here. A change to dependencies, artifact scope or distribution audience needs another notice check.
