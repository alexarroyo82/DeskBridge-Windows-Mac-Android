# Architecture and source map

DeskBridge coordinates a trusted local desk. The Windows Host owns the map, desktop sessions, controller admission and pool. Each destination enforces local eligibility. There is no cloud account or remote desktop video stream.

In Windows 2.5.1, `CaptureBar.cs` manages per-display toolbar presentation and `ToolbarCommands.cs` binds a command to the eligible display, destination and route. Capture and paste still use the shared collection and clipboard pipeline. `Settings.cs` and `SettingsForm.cs` separate Host and Client connection preferences in the existing protected profile and validate endpoint changes before saving.

```mermaid
flowchart LR
    K[Physical input] --> B[Windows broker]
    B <--> H[Windows Host]
    R[Recovery supervisor] --> H
    A[Android controller] <-->|TLS| H
    H <-->|TLS| C[Windows Client]
    H <-->|TLS| M[Mac Client]
    H --> S[Shared Files pool]
    H --> V[Screenshot vault]
```

## Follow a single input

All Windows component names below are under [windows/src/DeskBridge](../windows/src/DeskBridge) or [DeskBridge.Core](../windows/src/DeskBridge.Core). Both roles use C# and .NET 10 WinForms.

1. `Program.cs` selects the supervised application lifecycle. `LifecycleWorker.cs` and `HostLifecycle.cs` track actual processes. `SettingsForm.cs` owns the configuration view. `Controller.cs` delegates Host mode to `HostEngine.cs` and implements the Windows receiver.
2. `PhysicalInputOwner.cs` processes physical hooks, tracks held state and exchanges bounded input with the Host through `RecoveryChannel.cs`. `HostEngine.Recovery.cs` checks age and route. `WheelSender.cs` handles ordered local wheel submission so the broker can pump hooks. This is separate from remote desktop delivery.
3. `Input.cs` and Core `Geometry.cs` / `DeviceRouting.cs` reconcile Windows virtual coordinates with applied placement. Physical screen bounds can start below zero. A portal is an eligible exposed edge segment. Crossing enters a remote route, while moving across a real local seam stays local. `LayoutView.cs` provides a negotiated presentation model. Screen identities and placement are distinct from rendering scale.
4. `HostSession.cs` tracks a desktop peer. `Transport.cs` frames messages over authenticated TLS and checks ordered sequence and receive progress. A transport can be live while no route is active. Host route generations fence old physical work. Enter and release plus the authenticated session delimit remote authority.
5. In Windows Client mode the reader updates heartbeat activity independently from the ordered consumer. Dispatch validates ownership and uses the receiver lock for input injection and cleanup. Collection and layout snapshots queue bounded presentation work. Enter, motion, wheel, release and up transitions can proceed past passive rendering. Screenshot upload receipts join that bounded presentation queue. For a preceding collection update, key and button presses can proceed after collection state is applied while its display is still updating. Clipboard, batch and file commands retain ordering barriers. The receiver does not create an unbounded task per event.
6. Suspension, replacement or invalid authority stops delivery. Owned keys and buttons need explicit cleanup. A genuine failure can terminate a session. The sender cannot infer successful release just from enqueuing a message.

## Other paths

| Area | Where to follow it | Behavior |
|---|---|---|
| Mobile | `HostEngine.Mobile.cs`, `MobileListener.cs`, `MobileEnrollment.cs`, Core `MobileInput.cs` | Opt-in foreground controller. Local output returns through the broker. Remote commands use the selected authenticated desktop. |
| Clipboard | `Controller.Clipboard.cs`, `ClipboardSnapshotReader.cs`, `ClipboardImageCodec.cs` | Text and bounded images, publication identity and loop suppression. Clipboard ownership can change independently of a network acknowledgement. |
| Screenshots | `Controller.Collection.cs`, `ScreenshotVault.cs`, `BatchDelivery.cs` and Core `ScreenshotCollection.cs` | Reservations, capture IDs, protected local state, focus-bound dispatch and receipts. For Surface uploads the Host skips the unsolicited transfer back to the originating connection. Explicit staging and copy requests still transfer and require acknowledgement. A route exit can cancel unfinished batch delivery. |
| Shared Files | `PoolIntegration.cs`, `PoolNetwork.cs`, `RememberedFileAccess.cs`, `LanMonitor.cs`, `PoolStore.cs` and `PoolDatabase.cs` | Separate data connection with a negotiated port. Remote item IDs, quota reservations, chunked content, integrity checks and publication inside one Host pool. Aborted material is detached before bounded reclamation. |
| Recovery | `RecoverySession.cs`, `GenerationLedger.cs`, `ProcessBirth.cs`, `FlightRecorder.cs`, `DiagnosticBundle.cs` | Lease authority, generation and process checks, bounded metadata and restricted diagnostic export. A successful termination request still requires exit verification. |

### Other applications

[macos/DeskBridgeMac](../macos/DeskBridgeMac) uses Swift, AppKit, Network, Security, CryptoKit, CoreGraphics and ScreenCaptureKit. `Client.swift` runs the status menu and session. `Wire.swift` handles protocol, `Native.swift` native interaction, `Storage.swift` account-local state and `PoolTransfer.swift` transfers. Build 238 retains the session-aware protocol and display identification. `CollectionPolicy.swift` describes the 20-image limits.

[Android source](../android/app/src/main/java/local/deskbridge/mobile) uses Kotlin, Jetpack Compose, coroutines, Android Keystore, the document picker and ZXing Core. Start at `MainActivity.kt`, `EnrollmentControl.kt`, `PairingStore.kt` and `PoolScreen.kt`. Foreground restrictions remain in force. The picker can suspend controller authority and retire active file credentials while preserving a bounded session opportunity. Returning from lock or a lost session requires renewed eligibility.

[Security and data](../SECURITY.md) · [Build](BUILD.md) · [Failure analysis](CASE-STUDY.md)
