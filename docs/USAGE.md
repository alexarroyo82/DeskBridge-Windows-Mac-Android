# Daily use

The pictures here are direct RC14 control renders from `UiFeatureTests.Render`. Names, counts, network status and displays are samples. The layout is the same as the Host view in the README.

## Move between computers

![Read-only Client layout in light mode](images/client-light.png)

The Windows Host owns the map. Use **Displays → Identify** to correlate Windows numbers, **S** for Surface and supported Mac overlays. The Windows Client can request the shared labels. An older peer may offer only local identification. On the Host drag remote tiles until they touch the correct local edge, then **Apply layout**. **Reset layout** changes the proposed arrangement. Check before applying. Client display edits are unavailable.

### Resize or align a display

In **Displays** on the Windows Host, right-click the tile and set **Virtual size (%)** between **25 and 400**. Use **100** for its reference size. Set **Left (X)** and **Top (Y)** directly or pick another display as a reference. For example, place a Surface with **Touch left**, then **Center vertically**. For a Mac above the Host, try **Touch above** and **Center horizontally**. Choose **Update preview**, check the shared edge and select **Apply layout**. The preview changes the logical map only. Windows and macOS keep their existing resolutions, orientation and system scaling. The Windows Client shows the Host's map read-only.

A physical seam between two local monitors stays local. Enter a remote tile through a shared segment with no intervening local screen. Move back across the return edge to release the route. Check the active device before typing. Disconnect or pause before handling sensitive information. On Mac, check **Swap Windows Ctrl / Win for Mac** and match the Host Mobile swap preference when used.

Use **Follow system**, **Light** or **Dark** independently on Windows. **Preferences** controls clipboard sharing, emergency key, mouse shortcuts, recognized software shortcuts and wheel-button paste while remote. Save after editing. Keep the three reserved shortcut keys distinct. See [Tray operations](TRAY.md) for connect, pause, startup and exit.

On Android use the foreground touchpad, scroll strip, click buttons, page controls, **Show Keyboard**, keyboard dictation where available, **Capture** and **Paste**. Check the displayed target. **Cancel drag** releases the gesture. The phone drives the desktop route. It never becomes a fourth desktop. Unlock and foreground the controller before resuming after a switch.

## Clipboard and screenshots

Enable **Share clipboard (text and images)** on the participating Windows machines. Try a short non-sensitive string, then a small image in a compatible editor. Physical **Ctrl+V** is ordinary clipboard paste. The routed paste action can instead deliver the selected screenshot batch. Avoid copying credentials while sharing. Clipboard history and other applications may retain copies.

![Collection panel with five captured items and one pending](images/screenshot-collection.png)

**Choose the batch limit on the Windows Host.** Set **Images** to 5–20 and select **Save settings**. The default is 15. For batches larger than 15 use compatible Windows builds (2.5.0 or later) on both PCs and build 238 on a participating Mac. Keep 15 or fewer with any earlier desktop. The cache budget can fill before you reach the count limit. Android can trigger actions on a desktop but cannot receive the collection.

1. With Host shortcuts enabled, **Ctrl+Alt+Shift+F9** captures the target screen by default. Check the active device first. Captures keep their reserved order. A pending reservation is still in progress.
2. Open **Screenshots**. Check the collection count, selection and status. **Copy Selected** prepares one image for ordinary paste. Return focus to the receiving application first.
3. Focus an image-capable field. Use **Ctrl+Alt+Shift+F10** by default for routed paste. Keep the route and receiving focus stable. You can configure the keys, collection, cache size, paste spacing and auto-clear behavior on the Host.
4. Queued means waiting. A dispatch receipt means the paste command was issued. Only the destination can confirm that content appeared. Verify the actual document before clearing anything.
5. **Cancel Batch** stops further work. Crossing screens or changing focus before the last command can interrupt delivery. Starting with RC15, once the Host records every command issued, crossing screens allows cleanup to finish. Wait for completion before starting another batch. Auto-clear requires a completed result. Check what actually landed. **Prepare resume** checks receipts and prepares the remainder. Return to the original target and deliberately paste again. If confirmation is uncertain, compare items and use **Set retry point** at the first missing one. Avoid duplicating accepted content. **Restore Last Batch** is available only while retained. **Clear Collection** removes the collection after confirmation.

## Floating Windows toolbar

![DeskBridge toolbar with Capture, Paste, Page Up and Page Down](images/floating-toolbar.png)

In Windows 2.5.1, enable **Floating Capture & Paste** from the DeskBridge tray. The bar appears once per active local physical monitor, not for a virtual layout tile or an Android device. Drag the grip to place each bar. A screen viewer may show the bar, and screen captures may include it. Hide it before a capture if you do not want it visible. No viewer-specific integration is needed.

- **Capture** uses the selected display and existing screenshot workflow; it does not create a separate collection.
- **Paste** uses the existing paste action. Focus the intended window on that display before clicking. If focus, display or route cannot be confirmed, refocus and try only after checking what has already been delivered.
- **Page Up / Page Down** send a local page action to the verified destination. Release held navigation keys and modifiers first. The toolbar will not force delivery to an ineligible desktop or ambiguous window.
- Use matching Windows 2.5.1 builds for routed toolbar behavior. The Mac remains a Client and the Android remains a controller; neither gains Windows floating toolbars.

## Shared Files

![Shared Files with synthetic files and capacity](images/shared-files-dark.png)

1. On the Host open **Shared Files…**, select the authenticated device's menu and approve access only for that peer. **Allow Once** covers the current eligible session. **Always Allow This Device** remembers approval for the pairing. **Revoke File Access** removes the remembered decision and active permission. A new pairing needs new approval.
2. Open **Shared Files…** on a desktop or **Files** on Android. Navigate folders, **Up**, pages and **Refresh**. Use **New folder** as needed. On Windows use **Upload files** or **Upload folder**. **Download selected** and **Copy All** create local copies. Choose an empty destination, check duplicate names and verify the copies.
3. On Android choose **Choose files** for documents or images, or use Android Share → DeskBridge from a screenshot. Confirm the pool folder and **Upload … here**. For downloads **Choose download folder**, select the files and **Download selected**. The system picker grants access to selected content. Switching activities can suspend control. Return unlocked and allow reauthentication if needed. No always-on transfer service.
4. Watch progress. Use **Cancel** and wait for final status before retrying. Refresh after another user's change or a network interruption. Avoid conflicting operations. Check free space at both ends and the Host's **Capacity…** setting. A failed operation can leave cleanup pending.
5. **Delete selected** removes pool items. **Clear All** deletes completed contents for everyone after confirmation. Neither is a troubleshooting step. Independently downloaded copies remain separate. Downloading leaves originals in the pool. On the Host **Exit cleanup… → Yes** requests pool clearing on normal quit. Select **No** to retain it and verify success. Keep backups outside the pool.
