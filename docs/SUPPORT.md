# Symptom-first support

Start with platform, role, version on both ends, intended destination, last successful action and the exact status text with personal details removed. Record local time and timezone. Use a harmless text editor or synthetic file. Stop immediately if control goes to an unintended machine. Keep one local input device available.

## First decision

1. **Can the local application respond?** If missing, check the tray. If unresponsive, use the recovery branch below. An unusable window does not by itself prove a network failure.
2. **Is the same authenticated peer present?** A new handshake or changed peer generation indicates replacement. A Connected label alone is insufficient. Without metadata, record identity as unknown.
3. **Which authority failed first?** Check pause/lock, active destination, first stop reason, heartbeat and file grant separately. If only one command failed, check destination focus or permissions before changing anything.
4. **Can you recover safely?** Release holds. Use the smallest action below. Stop after one discriminating check if it fails. Preserve the first failure before retrying. For a regression after an update, follow [closed-profile rollback](SETUP.md) only with approval.

## Windows 2.5.1 toolbar and endpoint checks

- **Toolbar missing:** From the regular Windows tray icon, turn on **Floating Capture & Paste**. Check the local display and whether the viewer is showing it. The toolbar is not a Mac or Android overlay. See [daily use](USAGE.md#floating-windows-toolbar).
- **Paste or page action refused:** Check the intended window, display and active route. Refocus the destination and release held modifiers. Check what already arrived before repeating a paste. A refusal does not by itself show a disconnect.
- **Wrong or missing Client port:** Compare the Client field with the actual Windows listener on the Host. Enter the verified port deliberately and confirm only the intended destination. Do not reset trusted pairing or substitute a default to make Connect proceed.

## Connection and control

Each middle column names a boundary and possible causes. Treat them as hypotheses unless confirmed by the observation. The last column gives the escalation trigger and minimum useful evidence.

| Symptom | Check and safe recovery | Escalate with |
|---|---|---|
| Host waiting, Windows Client cannot connect | Host listens, Client initiates. Check roles, private physical LAN, Host address and Windows port. Confirm the Host is unpaused. Try Connect once after correcting an entry. | Continued offline peer, build pair and redacted listener or transport error. Never open public access. |
| Pairing rejected | Verify the correct slot, entire copied field and intended Host. For QR verify invitation lifetime and Host approval. Stop on unexpected identity change. | Which role rejected, manual or QR and whether an intentional rotation occurred. Never send the code or delete saved trust. |
| Connected but no crossing | Distinguish peer availability from active route. Identify, release holds and check the applied shared edge. Return local and reenter slowly at its center. | Persistent failure with ready peer, direction and anonymized relative layout. Do not relax ownership checks. |
| Second monitor behaves differently | Check physical versus virtual order, orientation, scale, gaps and local neighbors. Compare Host and read-only Client maps. Correct only intended remote placement and apply. | Repeatable seam, fast versus slow crossing and versions. Preserve real Windows geometry. |
| Mac ready but input absent | Check active unlocked account and **Permissions…**. Verify Accessibility for the exact app, then return local and cross again. Check modifier mapping separately. | Still blocked in an ordinary editor, permission state and whether motion or keys fail. No broad disk permissions or Keychain reset. |
| Mac capture alone fails | Check screen capture authorization and active account. Follow normal system prompts for this app only. | Continued failure with permission available and operation type. Never upload the screen. |
| Mac control stopped after upgrading | Quit the app. [Remove and re-add the installed app in all three permission lists](MAC.md#restore-control-and-screenshots-after-upgrading-to-238). Toggling alone failed in the physical trial. | Keep pairing intact. Report the app build and which checks fail. |
| Sharing stopped with `UiExpired` | Release held controls, confirm the desktop is unlocked and check both authenticated peers. An unsafe or unverified release can prevent automatic recovery. Use Connect once safe. | Record time, role, build and stop reason only. Never repeatedly reconnect into an unresolved fault. |
| Mac 238 won't open | [Check DMG digest, signature and the exact warning](MAC.md). Ad-hoc builds can be refused. Follow only the documented per-app decision if permitted. | Stop for damage, malware, identity mismatch or managed policy. |
| Mac 238 build fails | Review the failed stage. Never use an intermediate bundle after a failed test. | Sanitized stage and error only. |
| Android installer rejects update | [Check application ID, digest, signer, existing version and device policy](ANDROID.md). Preserve the old app and data. | Installer message without account details. Stop on policy or signer conflict. |
| Android offline | Verify enabled Mobile listener, unlocked foreground, network permission, same LAN and mobile port. Use Retry with the existing pairing. | Failure after returning to foreground, version, manual versus QR and phase. Avoid reinstalling or re-pairing as a test. |
| Windows Client stalls on minimize or restore | Compare real input during the action with status, original peer and route. A later touchscreen wake alone proves neither disconnect nor continuity. Safely return local and restore once. | Windows version on each PC, window and action, first status change and whether a new session appeared. |
| Peer heartbeat lost | Reader progress timed out. Network loss, remote sleep or processing delay remain possible. Check which endpoint reported first. Restore normal availability and let ordinary recovery finish. | Repeated loss, first endpoint, receive age and peer change. Never extend the timeout. |
| InputExpired | A freshness check failed. Distinguish Host physical queue from local broker output by observer. Release all controls and confirm correct destination before fresh Connect if stopped. | Observer, route, age, depth and input category only. Stop on stuck holds. Never replay an expired release. |
| UiExpired or BrokerExpired | Identify the failed progress owner. A stale UI lease differs from broker exit or delay. Stop sharing independently if necessary. Resume only after healthy state is confirmed. | First reason, UI progress, window operation and broker age. Do not infer a specific app or driver. |
| Unexpected reconnect | Check lock, sleep, session replacement, explicit stop and grant loss in order. Verify existing trust before resuming. | Repeated replacement or unexplained identity change with redacted timeline. No forced automatic rearm. |
| Elevated app alone rejects input | Try a normal editor. If only protected targets fail, use local physical controls there. | Failure in an ordinary unlocked application. Never elevate DeskBridge or disable UAC to work around this. |

## Content, files and lifecycle

| Symptom | Check and safe recovery | Escalate with |
|---|---|---|
| Clipboard stops syncing | Check sharing preference, pause and current peer. Try harmless plain text before an image. A local clipboard owner or unsupported format can interfere. | Direction, format category and whether plain text works. No clipboard contents. |
| Screenshot missing or paste interrupted | Press once and check capture reservation, selected collection, receiver focus and route. A retained count can include previously issued items. Allow the final cleanup period to finish. Compare dispatch count to items visible in the destination. Use Prepare resume or an explicit retry point only after checking duplicates. | First missing position, pending count, route change and receipt state. Never blindly replay a batch. |
| Files inaccessible but input works | Check the Host's device menu. Session-only approval can end on disconnect or suspension. Verify eligibility and current grant, then Refresh. Treat remembered approval separately. | Grant state, session change and whether only the data channel failed. No automatic reauthorization. |
| Transfer stalls or cancellation lingers | Check capacity, destination space, duplicate name and concurrent work. Cancel once and wait. Verify published files before retrying a small sample in a new location. | Transfer phase, approximate size and whether another device was using the pool. Avoid concurrent destructive actions. |
| Cleanup pending | Canceled data can be detached yet still consume disk space. Stop new work, wait, refresh and check capacity. Preserve independent copies. | Persistent pending status, operation and elapsed time. Never modify SQLite, clear the pool or force exit to free space. |
| Window missing | Check the hidden-icons caret and distinguish the main and recovery tooltips. Double-click the main icon or choose Open Settings. | Missing main icon with Recovery still present, displayed phase. Never launch a second copy on suspicion. |
| App unresponsive or cannot exit | Confirm local control and pending work. Use Recovery → Stop Sharing if needed. Check retention before planned exit. Use normal Exit if safe. If exit is uncertain, leave state intact. | Role, version, time, recovery message and whether exit was verified. Never kill by PID, delete the ledger or assume a request completed. |

## Minimal evidence

Open **Diagnostics… → Refresh** from the application or Recovery. If needed use **Export Diagnostics** locally. Windows writes a separate ZIP under `%LOCALAPPDATA%\DeskBridge22\diagnostic-exports`. Export filters records and may skip older rows. Check coverage around the event before claiming absence. Preserve the original privately. Share only reviewed, redacted fields with the owner through an authorized channel. Do not send an AI the ZIP, a memory snapshot, device names, addresses, screenshots, clipboard contents, file paths or authentication data. No elevated commands are needed.
