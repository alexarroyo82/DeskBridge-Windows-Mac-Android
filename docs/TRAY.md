# Windows tray and recovery

## Find the right icon

Near the Windows clock, open the **upward caret** for hidden icons. Hover to read each tooltip. Drag the DeskBridge icon to the visible notification area if Windows permits it. Pinning a taskbar launcher is separate and can leave an old path pointing to a different build.

**DeskBridge** belongs to the application window process in either mode. Right-click for the menu. Double-click opens Settings. There is no dedicated single-left-click command. **DeskBridge Recovery** belongs to the supervising process. Use its right-click menu. It has no dedicated left-click or double-click action. A separately visible **DeskBridge · Stop Sharing** icon, when enabled, belongs to the recovery coordinator.

## Choose the intended action

| Goal | Action and consequence |
|---|---|
| Work in the background | Minimize or cover the settings window. Restore from the taskbar or use **Open Settings**. Starting with Windows can run without a visible form. |
| Close a window | Closing **Shared Files** cancels its active work and closes that view. The main settings **X** in the supervised application requests exit. Use minimize for continuity. |
| Return to the Host | Move back through the configured edge with holds released. The active input route can end while the authenticated session stays up. |
| Pause | **Pause sharing** returns control locally and suspends sharing. Use **Resume sharing** once the desk is safe. Host pause invalidates active file grants. Check any session-only approvals. |
| End the connection | **Disconnect** stops that role's connection activity and turns off auto-connect. **Connect** starts it again and enables auto-connect. The app stays open. |
| Run at sign-in | **Start with Windows** toggles the current user's startup entry for this executable with background launch. **Connect automatically after launch** is a separate saved preference. Check both after a deliberate relocation. |
| Quit | Check pool retention and finish pending work first. **Exit** requests application-wide shutdown. Confirm exit before starting another copy. |

Both main menus also show read-only connection and collection status. **Clear Collection** asks for confirmation. **Cancel Batch** stops remaining dispatch. **Restore Last Batch** offers recovery when available. **Ordinary paste: physical Ctrl+V** is a reminder. Availability follows actual state. Use the Host for collection policy.

## Floating Capture & Paste

Right-click the regular **DeskBridge** tray icon and choose **Floating Capture & Paste**. This switches the toolbar on or off for the local Windows app. Drag the grip to reposition each bar. The bar close button hides the toolbar; it does not disconnect sharing or exit DeskBridge. See [toolbar controls and safe targeting](USAGE.md#floating-windows-toolbar).

## If control sticks

Release physical keys and buttons. Use the physical Host keyboard's **Ctrl+Alt+F12** by default. Check the emergency function key under Preferences before testing. In broker-controlled operation the emergency chord revokes sharing and may require **Connect**. Treat it as a safety stop. It does not authorize lock-screen or UAC access.

If the application window cannot respond, use **DeskBridge Recovery**. It displays process and diagnostic status. **Stop Sharing** requests independent input shutdown. **Stop DeskBridge** stops the managed application while retaining recovery. **Restart DeskBridge** requests a verified stop and replacement. When no child is owned, the action may read **Retry Host launch**. **Exit DeskBridge** or **Exit Recovery** ends supervision. Use the least disruptive action first. A blocked exit requires investigation, never killing a reused PID.

**Diagnostics…** opens routine diagnostics. **Arm one sensitive snapshot for this Host…** is a separate explicit opt-in for potentially private process memory. Leave it off for normal support. If armed, the menu can offer disarming. Keep sensitive records outside any support upload.

Implementation references under `windows/src/DeskBridge/` include `SettingsForm.cs`, `LifecycleWorker.cs`, `Program.cs`, `PhysicalInputOwner.cs`, `HostEngine.Recovery.cs` and `RecoverySession.cs`.
