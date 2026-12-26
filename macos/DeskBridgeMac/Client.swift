import AppKit
import CoreGraphics
import ApplicationServices
import ServiceManagement

private final class IncomingImage {
    let id: String, hash: String, collection: String
    let revision: Int64, total: Int, width: Int, height: Int
    var bytes = Data(), changed = Date()
    init(_ p: Message) throws {
        id = p.string("Id"); hash = p.string("Hash"); collection = p.string("Text"); revision = (p.values["Revision"] as? NSNumber)?.int64Value ?? 0
        total = p.int("TotalBytes"); width = p.int("Width"); height = p.int("Height")
        guard UUID(uuidString: id) != nil, hash.count == 64, revision > 0, total >= 33, total <= 32 * 1024 * 1024, width > 0, height > 0, width <= 16384, height <= 16384, Int64(width) * Int64(height) <= 20_000_000 else { throw WireError("Invalid image metadata") }
        bytes.reserveCapacity(total)
    }
    func append(_ p: Message) throws {
        guard p.string("Id") == id, p.int("Code") == bytes.count, let data = Data(base64Encoded: p.string("Payload")), !data.isEmpty, data.count <= 32768, bytes.count + data.count <= total else { throw WireError("Invalid image chunk ordering") }
        bytes.append(data); changed = Date()
    }
    func finish(_ p: Message) throws -> Data {
        guard p.string("Id") == id, bytes.count == total, WireCrypto.digest(bytes) == hash else { throw WireError("Image checksum mismatch") }
        let size = try MacClipboard.png(bytes); guard size == (width, height) else { throw WireError("Image dimensions differ") }; return bytes
    }
}

final class MacClient: NSObject, NSApplicationDelegate {
    private var status: NSStatusItem!, statusLine: NSMenuItem!, connectItem: NSMenuItem!
    private var wire: WireConnection?, store: ClientStore!
    private let input = MacInput()
    private var reconnect: Timer?, clipboardTimer: Timer?
    private var shouldConnect = false, connected = false, hostPaused = false
    private var sessionSuspended = true
    private var sessionLease = "", profileID = ""
    private var hostIdentifiesDisplays = false
    private var lastIdentify = Date.distantPast
    private var configurationPrompted = false
    private var connectionEpoch = 0, revision: Int64 = 0, clipboardCount = 0, geometry = ""
    private var expectedClipboard: String?, ordinaryImage: IncomingImage?
    private var ordinaryRevision: Int64 = 0
    private var committed = Set<String>(), committedOrder = [String]()
    private var collectionID = "", authority = "", stateRevision: Int64 = -1, lastCapture: Int64 = 0
    private var useScreenshots = false, count = 0, pasteDelay = 1000, busy = false
    private var entries = [String: [String: Any]](), images = [String: IncomingImage](), captureJobs = Set<String>(), pendingUploads = Set<String>()
    private var prepared = [String: MacFocus](), receipts = [String: [String: Any]]()
    private var nativeBatch: String?, batchCancel = false, batchToken = "", batchClipboardCount = 0
    private var captureMirror: (String, Int)?
    private var manualMirror: (String, Int64)?
    private var pastePrepared = 0, pasteIssued = 0, batchTotal = 0
    private var seenActions = Set<String>()
    private var pendingActions = [Int]()
    private var filePool: SharedFilesWindow?
    private var fileGrant: (String, UInt16, String)?
    private func retireFiles() { fileGrant = nil; filePool?.retire(); filePool = nil }
    @objc private func openFiles() {
        guard MacSession.available, !hostPaused, connected, let grant = fileGrant else {
            update("Ask the Host to allow Shared Files for this session"); return
        }
        if filePool == nil || filePool?.closed == true {
            filePool = SharedFilesWindow(grant, eligible: { [weak self] in
                guard let self else { return false }
                guard MacSession.available else { self.deactivateSession(); return false }
                return self.connected && !self.sessionSuspended && !self.hostPaused && self.fileGrant?.2 == grant.2
            }, sessionLost: { [weak self] in
                guard let self, self.fileGrant?.2 == grant.2 else { return }
                self.deactivateSession()
            })
        }
        filePool?.present()
    }
    private var loginItem: NSMenuItem!, swapItem: NSMenuItem!
    func applicationWillFinishLaunching(_ notification: Notification) {
        let center = NSWorkspace.shared.notificationCenter
        center.addObserver(self, selector: #selector(frontmostApplicationChanged(_:)), name: NSWorkspace.didActivateApplicationNotification, object: nil)
        for name in [NSWorkspace.sessionDidResignActiveNotification, NSWorkspace.willSleepNotification, NSWorkspace.screensDidSleepNotification, NSWorkspace.willPowerOffNotification] {
            center.addObserver(self, selector: #selector(sessionUnavailable(_:)), name: name, object: nil)
        }
        for name in [NSWorkspace.sessionDidBecomeActiveNotification, NSWorkspace.didWakeNotification, NSWorkspace.screensDidWakeNotification] {
            center.addObserver(self, selector: #selector(sessionAvailable(_:)), name: name, object: nil)
        }
    }
    @objc private func frontmostApplicationChanged(_ notification: Notification) {
        if fileGrant != nil && !MacSession.available { deactivateSession() }
    }
    func applicationDidFinishLaunching(_ notification: Notification) {
        do { store = try ClientStore() } catch { NSAlert(error: error).runModal(); NSApp.terminate(nil); return }
        if let data = try? store.load("receipts"), let values = (try? JSONSerialization.jsonObject(with: data)) as? [String: [String: Any]] {
            receipts = values.mapValues { value in var p = value; if ["Waiting", "Staging", "Pasting"].contains(p["State"] as? String ?? "") { p["State"] = "Uncertain"; p["Detail"] = "Client restarted; no automatic replay" }; return p }
        }
        NSApp.setActivationPolicy(.accessory); status = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        let menu = NSMenu(); statusLine = NSMenuItem(title: "Disconnected", action: nil, keyEquivalent: ""); menu.addItem(statusLine)
        connectItem = NSMenuItem(title: "Connect", action: #selector(toggleConnection), keyEquivalent: ""); menu.addItem(connectItem)
        menu.addItem(NSMenuItem(title: "Host and Mac pairing…", action: #selector(configure), keyEquivalent: ""))
        menu.addItem(NSMenuItem(title: "Shared Files…", action: #selector(openFiles), keyEquivalent: ""))
        menu.addItem(NSMenuItem(title: "Identify Displays", action: #selector(requestIdentification), keyEquivalent: ""))
        menu.addItem(NSMenuItem(title: "Permissions…", action: #selector(permissions), keyEquivalent: ""))
        swapItem = NSMenuItem(title: "Swap Windows Ctrl / Win for Mac", action: #selector(swapModifiers), keyEquivalent: ""); menu.addItem(swapItem)
        loginItem = NSMenuItem(title: "Start at login", action: #selector(toggleLogin), keyEquivalent: ""); menu.addItem(loginItem)
        menu.addItem(.separator()); menu.addItem(NSMenuItem(title: "Quit", action: #selector(quit), keyEquivalent: "q")); for item in menu.items { item.target = self }; status.menu = menu
        input.swapControlCommand = UserDefaults.standard.bool(forKey: "swapModifiers"); swapItem.state = input.swapControlCommand ? .on : .off
        loginItem.state = SMAppService.mainApp.status == .enabled ? .on : SMAppService.mainApp.status == .requiresApproval ? .mixed : .off
        if let saved = UserDefaults.standard.string(forKey: "deskbridgeProfileID"), UUID(uuidString: saved) != nil { profileID = saved }
        else { profileID = UUID().uuidString; UserDefaults.standard.set(profileID, forKey: "deskbridgeProfileID") }
        if MacSession.available { clipboardCount = NSPasteboard.general.changeCount }
        clipboardTimer = Timer.scheduledTimer(withTimeInterval: 0.2, repeats: true) { [weak self] _ in self?.tick() }
        shouldConnect = true; reconcileSession()
    }
    private func update(_ text: String) { status?.button?.title = "DB · \(count)"; statusLine?.title = text; connectItem?.title = shouldConnect ? "Disconnect" : "Connect" }
    @objc private func configure() {
        guard MacSession.available else { update("Activate and unlock this Mac account first"); return }
        configurationPrompted = true; MacSession.configuring = true; deactivateSession()
        defer { MacSession.configuring = false; reconcileSession() }
        NSApp.activate(ignoringOtherApps: true)
        let form = PairingForm(host: UserDefaults.standard.string(forKey: "host") ?? "",
                               port: UserDefaults.standard.string(forKey: "port") ?? "24872",
                               code: Secrets.load("pairing").flatMap { String(data: $0, encoding: .utf8) } ?? "")
        let alert = form.alert()
        var focus: NSTextField = form.host
        while true {
            alert.window.initialFirstResponder = focus
            // NSAlert may finish arranging controls when its modal loop begins.
            // Request the intended field after presentation, without changing Tab order.
            let initial = focus
            DispatchQueue.main.async { if alert.window.isVisible { alert.window.makeFirstResponder(initial) } }
            guard alert.runModal() == .alertFirstButtonReturn else { return }
            do {
                let values = try form.validated()
                try Secrets.save("pairing", Data(values.code.utf8)); UserDefaults.standard.set(values.host, forKey: "host"); UserDefaults.standard.set(values.port, forKey: "port")
                disconnect(); shouldConnect = true; connect()
                return
            } catch {
                if let invalid = error as? PairingValidationError { focus = form.field(invalid.field) }
                NSAlert(error: error).runModal()
            }
        }
    }
    @objc private func permissions() {
        NSApp.activate(ignoringOtherApps: true)
        _ = AXIsProcessTrustedWithOptions([kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: true] as CFDictionary)
        let accessibility = CGPreflightPostEventAccess() ? "Allowed" : "Needs approval"
        let capture = CGPreflightScreenCaptureAccess() ? "Allowed" : "Needs approval"
        let alert = NSAlert(); alert.messageText = "DeskBridge permissions for this account"
        alert.informativeText = "OS: \(ProcessInfo.processInfo.operatingSystemVersionString)\nAccessibility: \(accessibility)\nScreen capture: \(capture)\n\nCheck these in EACH account. Allow Local Network and pasteboard access if prompted; enable Start at login separately in both accounts. Input Monitoring and Full Disk Access are not requested. Secure input, login/lock screens and inactive sessions are unsupported."
        alert.runModal()
    }
    @objc private func swapModifiers() { let wasActive = input.active; input.release(); input.active = wasActive; input.swapControlCommand.toggle(); UserDefaults.standard.set(input.swapControlCommand, forKey: "swapModifiers"); swapItem.state = input.swapControlCommand ? .on : .off }
    @objc private func toggleLogin() {
        guard MacSession.available else { update("Activate and unlock this account first"); return }
        do {
            if SMAppService.mainApp.status == .enabled { try SMAppService.mainApp.unregister() } else { try SMAppService.mainApp.register() }
            let state = SMAppService.mainApp.status
            loginItem.state = state == .enabled ? .on : state == .requiresApproval ? .mixed : .off
            if state == .requiresApproval { update("Approve DeskBridge in this account's Login Items settings") }
        } catch { update("Login setting requires approval in this account's System Settings") }
    }
    @objc private func toggleConnection() { if shouldConnect { shouldConnect = false; disconnect() } else { shouldConnect = true; connect() } }
    private func connect() {
        guard shouldConnect, MacSession.available, !sessionSuspended, wire == nil, let host = UserDefaults.standard.string(forKey: "host"), let data = Secrets.load("pairing"), let pairing = String(data: data, encoding: .utf8), let port = UInt16(UserDefaults.standard.string(forKey: "port") ?? "24872") else { return }
        connectionEpoch += 1; let epoch = connectionEpoch; let c = WireConnection(); wire = c; update("Connecting…")
        c.authenticated = { [weak self, weak c] in
            guard let self = self, epoch == self.connectionEpoch, c === self.wire, MacSession.available else { return }
            self.connected = true; self.hostPaused = false; self.revision = 0; self.ordinaryRevision = 0; self.expectedClipboard = nil; self.committed.removeAll(); self.committedOrder.removeAll(); self.authority = ""; self.stateRevision = -1
            self.sessionLease = ""; self.hostIdentifiesDisplays = false; self.update("Authenticated · awaiting Mac session lease")
        }
        c.received = { [weak self, weak c] p in guard let self = self, epoch == self.connectionEpoch, c === self.wire, self.connected, MacSession.available, !self.sessionSuspended else { return }; self.receive(p) }
        c.disconnected = { [weak self] reason in
            guard let self = self, epoch == self.connectionEpoch else { return }; self.retireFiles(); self.connected = false; self.sessionLease = ""; self.wire = nil; self.pendingActions.removeAll(); self.input.release(); self.cancelBatch("Connection interrupted"); self.images.removeAll(); self.ordinaryImage = nil; self.prepared.removeAll(); self.update(reason)
            if self.shouldConnect && MacSession.available { self.reconnect?.invalidate(); self.reconnect = Timer.scheduledTimer(withTimeInterval: 2, repeats: false) { [weak self] _ in self?.connect() } }
        }
        c.connect(host: host, port: port, pairing: pairing)
    }
    private func disconnect() { retireFiles(); connectionEpoch += 1; reconnect?.invalidate(); reconnect = nil; wire?.close(); wire = nil; connected = false; sessionLease = ""; pendingActions.removeAll(); input.release(); cancelBatch("Disconnected"); images.removeAll(); ordinaryImage = nil; expectedClipboard = nil; prepared.removeAll(); update("Disconnected") }
    private func deactivateSession() {
        sessionSuspended = true; MacScreens.cancelPending(); disconnect(); captureJobs.removeAll()
        update("Inactive, locked or protected session · sharing suspended")
    }
    @objc private func sessionUnavailable(_ notification: Notification) {
        if notification.name == NSWorkspace.sessionDidResignActiveNotification { MacSession.workspaceActive = false }
        else { MacSession.sleeping = true }
        deactivateSession()
    }
    @objc private func sessionAvailable(_ notification: Notification) {
        if notification.name == NSWorkspace.sessionDidBecomeActiveNotification { MacSession.workspaceActive = true }
        else { MacSession.sleeping = false }
        reconcileSession()
    }
    private func reconcileSession() {
        guard MacSession.available else { if !sessionSuspended || wire != nil { deactivateSession() }; return }
        if sessionSuspended { sessionSuspended = false; clipboardCount = NSPasteboard.general.changeCount }
        if UserDefaults.standard.string(forKey: "host")?.isEmpty != false || Secrets.load("pairing") == nil {
            if !configurationPrompted { configure() }; return
        }
        if shouldConnect && wire == nil && reconnect?.isValid != true { connect() }
    }
    @objc private func quit() { shouldConnect = false; disconnect(); NSApp.terminate(nil) }
    func applicationWillTerminate(_ notification: Notification) { input.release(); clipboardTimer?.invalidate(); wire?.close() }
    private func send(_ kind: String, _ fields: [String: Any] = [:]) { guard MacSession.available, !sessionSuspended, !sessionLease.isEmpty else { return }; wire?.send(Message(kind, fields)) }
    private func tick() {
        reconcileSession()
        guard MacSession.available, !sessionSuspended else { return }
        if connected && !sessionLease.isEmpty {
            let now = MacScreens.geometry()
            if now != geometry { input.release(); cancelBatch("Display geometry changed"); geometry = now; wire?.send(MacScreens.hello(profile: profileID)) }
            for (id, transfer) in images where Date().timeIntervalSince(transfer.changed) > 30 { images.removeValue(forKey: id); send("collection-fail", ["Id": id, "Text": "Image transfer timed out"]) }
            pollClipboard()
        }
    }
    private func remember(_ id: String) { if committed.insert(id).inserted { committedOrder.append(id); if committedOrder.count > 256 { committed.remove(committedOrder.removeFirst()) } } }
    private func pollClipboard() {
        guard MacSession.available, !sessionSuspended, connected, !sessionLease.isEmpty else { return }
        let current = NSPasteboard.general.changeCount; guard current != clipboardCount else { return }; clipboardCount = current
        if nativeBatch != nil && pasteIssued < batchTotal { cancelBatch("New external clipboard content") }
        guard connected, !hostPaused, !sessionSuspended else { return }
        do {
            let content = try MacClipboard.current(); let id = UUID().uuidString
            expectedClipboard = nil; ordinaryImage = nil; useScreenshots = false; revision += 1
            send("clip-intent", ["Id": id, "Revision": lastCapture])
            if let png = content.1 { let size = try MacClipboard.png(png); wire?.image(png, id: id, revision: revision, width: size.0, height: size.1) }
            else if let text = content.0 { guard text.utf16.count <= 200_000 else { throw WireError("Text exceeds existing clipboard limit") }; send("clip", ["Id": id, "Revision": revision, "Text": text]) }
            else { send("clip-empty", ["Id": id]) }
        } catch { update(String(describing: error)) }
    }
    private func receive(_ p: Message) {
        guard MacSession.available, !sessionSuspended else { deactivateSession(); return }
        do {
            if p.kind != "hello" { guard !sessionLease.isEmpty, p.string("Session") == sessionLease else { throw WireError("Stale account session command") } }
            switch p.kind {
            case "pool-offer":
                retireFiles(); if p.int("Code") != 0, let port = UInt16(exactly:p.int("Code")), port >= 1024, !hostPaused, MacSession.available, let host = UserDefaults.standard.string(forKey:"host") { _ = try WireCrypto.pairing(p.string("Text")); fileGrant = (host,port,p.string("Text")) }
            case "hello":
                guard p.int("Code") == 10, p.string("Text") == "DB2:Mac", UUID(uuidString: p.string("Session")) != nil, sessionLease.isEmpty || sessionLease == p.string("Session") else { throw WireError("Session-aware Host required") }
                sessionLease = p.string("Session"); hostIdentifiesDisplays = p.int("IdentifyVersion") == 1
                wire?.send(MacScreens.hello(profile: profileID)); geometry = MacScreens.geometry(); update("Connected · active Mac account")
            case "enter", "move", "key", "button", "wheel", "release":
                if p.kind == "release" { pendingActions.removeAll(); input.release(); if nativeBatch != nil { cancelBatch("Host changed active computer") }; return }
                if !hostPaused && !sessionSuspended { try input.receive(p) }
            case "suspend": retireFiles(); hostPaused = true; input.release(); cancelBatch("Host paused")
            case "resume": hostPaused = false
            case "identify": identify()
            case "action":
                let id = p.string("Id"); guard UUID(uuidString: id) != nil, seenActions.insert(id).inserted, input.active, !hostPaused else { return }
                if seenActions.count > 256 { seenActions = [id] }
                if p.int("Code") == 1 { nativeCapture(id: id, sequence: lastCapture + 1, collection: nil) }
                else if !captureJobs.isEmpty { guard pendingActions.count < 16 else { throw WireError("Capture action queue is busy") }; pendingActions.append(p.int("Code")) }
                else { try input.shortcut(p.int("Code")) }
            case "clip-probe": pollClipboard(); send("clip-ready", ["Id": p.string("Id"), "Code": 1])
            case "clip-applied", "clip-ready": break
            case "clip-intent":
                let id = p.string("Id"); if committed.contains(id) { send("clip-applied", ["Id": id, "Code": 1]); return }
                if useScreenshots && Int64(p.int("Revision")) < lastCapture { send("clip-applied", ["Id": id, "Code": 0]); return }
                if expectedClipboard == id { return }
                expectedClipboard = id; ordinaryImage = nil; useScreenshots = false; if nativeBatch != nil && pasteIssued < batchTotal { cancelBatch("Ordinary copy superseded batch") }
            case "clip":
                guard p.string("Id") == expectedClipboard, p.int("Revision") > ordinaryRevision else { return }
                let text = p.string("Text"); guard text.utf16.count <= 200_000 else { throw WireError("Oversized clipboard text") }
                clipboardCount = try MacClipboard.write(text: text); ordinaryRevision = Int64(p.int("Revision")); commitClipboard(p.string("Id"))
            case "image-start", "image-chunk", "image-end": try ordinary(p)
            case "clip-empty": if p.string("Id") == expectedClipboard { expectedClipboard = nil }
            case "collection-state": try snapshot(p)
            case "collection-capture":
                guard p.string("Text") == collectionID, let entry = entries[p.string("Id")], entry["SourceProfile"] as? String == profileID, (entry["Sequence"] as? NSNumber)?.int64Value == Int64(p.int("Revision")) else { return }
                nativeCapture(id: p.string("Id"), sequence: Int64(p.int("Revision")), collection: collectionID)
            case "collection-query":
                guard p.string("Text") == collectionID, entries[p.string("Id")]?["SourceProfile"] as? String == profileID else { return }
                if let image = store.image(p.string("Id")) { try upload(image, id: p.string("Id"), sequence: Int64(p.int("Revision")), collection: collectionID) }
                else { send("collection-fail", ["Id": p.string("Id"), "Revision": p.int("Revision"), "Text": "No cached capture; no automatic recapture"]) }
            case "collection-image-start", "collection-image-chunk", "collection-image-end": try collectionImage(p)
            case "collection-ack": if p.int("Code") == 1 { pendingUploads.remove(p.string("Id")) }
            case "collection-copy": if nativeBatch == nil, let image = store.image(p.string("Id")) { manualMirror = (collectionID, lastCapture); clipboardCount = try MacClipboard.write(image: image) }
            case "collection-cleanup":
                if nativeBatch == nil, let data = p.string("Text").data(using: .utf8), let ids = try JSONSerialization.jsonObject(with: data) as? [String], let stamp = captureMirror, ids.contains(stamp.0) {
                    if MacClipboard.clear(stamp.0, count: stamp.1) { clipboardCount = NSPasteboard.general.changeCount }; captureMirror = nil
                }
            case "batch-prepare":
                let id = p.string("Id"); if let receipt = receipts[id] { progress(id, receipt); return }
                guard input.active, !hostPaused, !sessionSuspended, nativeBatch == nil else { send("batch-ready", ["Id": id, "Code": 0]); return }
                prepared[id] = try MacFocus.current(); send("batch-ready", ["Id": id, "Code": 1])
            case "batch-begin": try begin(p)
            case "batch-cancel": if p.string("Id") == nativeBatch { cancelBatch(p.string("Text")) }
            case "batch-status":
                let id = p.string("Id"); send("batch-receipt", ["Id": id, "Code": receipts[id] == nil ? 0 : 1, "Text": receipts[id].flatMap { try? String(data: JSONSerialization.data(withJSONObject: $0), encoding: .utf8) } ?? ""])
            case "batch-lease": break
            case "batch-release": prepared.removeValue(forKey: p.string("Id"))
            default: throw WireError("Unsupported packet kind")
            }
        } catch { update(String(describing: error)); if p.kind == "batch-begin" { progress(p.string("Id"), ["State": "Failed", "Issued": p.int("Code"), "Prepared": p.int("Code"), "Read": 0, "Detail": String(describing: error)]) }
            else if p.kind == "collection-capture" { send("collection-fail", ["Id": p.string("Id"), "Revision": p.int("Revision"), "Text": String(describing: error)]) }
            else if ["clip", "image-end"].contains(p.kind) { send("clip-applied", ["Id": p.string("Id"), "Code": 0]) }
            else if ["enter", "key", "button", "move", "wheel"].contains(p.kind) { input.release(); send("suspend") }
        }
    }
    private func commitClipboard(_ id: String) { remember(id); expectedClipboard = nil; send("clip-applied", ["Id": id, "Code": 1]) }
    private func ordinary(_ p: Message) throws {
        guard p.string("Id") == expectedClipboard else { return }
        if p.kind == "image-start" { guard p.int("Revision") > ordinaryRevision else { return }; ordinaryImage = try IncomingImage(p) }
        else if let image = ordinaryImage {
            if p.kind == "image-chunk" { try image.append(p) }
            else { let png = try image.finish(p); clipboardCount = try MacClipboard.write(image: png); ordinaryRevision = image.revision; ordinaryImage = nil; commitClipboard(image.id) }
        }
    }
    private func snapshot(_ p: Message) throws {
        guard let data = p.string("Text").data(using: .utf8), data.count <= 100_000, let state = try JSONSerialization.jsonObject(with: data) as? [String: Any], let rows = state["Entries"] as? [[String: Any]], rows.count <= CollectionPolicy.maximum else { throw WireError("Invalid Host collection snapshot") }
        let limit = try CollectionPolicy.limit(state["Limit"], slots: rows.count)
        let session = state["AuthoritySession"] as? String ?? ""; let rev = (state["StateRevision"] as? NSNumber)?.int64Value ?? 0
        if session == authority && rev <= stateRevision { return }; authority = session; stateRevision = rev
        collectionID = state["CollectionId"] as? String ?? ""; guard UUID(uuidString: collectionID) != nil else { throw WireError("Invalid collection ID") }
        var validated = [String: [String: Any]]()
        for row in rows { guard let id = row["Id"] as? String, UUID(uuidString: id) != nil, validated[id] == nil else { throw WireError("Invalid or duplicate capture ID") }; validated[id] = row }
        entries = validated
        count = rows.filter { $0["State"] as? String == "Captured" }.count; useScreenshots = state["UseScreenshots"] as? Bool ?? false; lastCapture = (state["LastCaptureSequence"] as? NSNumber)?.int64Value ?? 0
        pasteDelay = min(10000, max(500, state["PasteDelayMs"] as? Int ?? 1000)); busy = ["Waiting", "Staging", "Pasting"].contains((state["Batch"] as? [String: Any])?["State"] as? String ?? "")
        pendingUploads.formIntersection(Set(entries.keys))
        var retained = Set(entries.keys); retained.formUnion(pendingUploads); retained.formUnion(captureJobs)
        if let recovery = state["Recovery"] as? [String: Any], let list = recovery["Entries"] as? [[String: Any]] { for row in list { if let id = row["Id"] as? String { retained.insert(id) } } }
        store.retain(retained); update("Connected · Screenshots \(count)/\(limit)")
    }
    private func nativeCapture(id: String, sequence: Int64, collection: String?) {
        guard !hostPaused, !sessionSuspended, nativeBatch == nil else { send("collection-fail", ["Id": id, "Text": "Mac unavailable"]); return }
        if let cached = store.image(id), let collection = collection { try? upload(cached, id: id, sequence: sequence, collection: collection); return }
        guard captureJobs.count < CollectionPolicy.maximum else { send("collection-fail", ["Id": id, "Text": "Capture queue busy"]); return }
        guard captureJobs.insert(id).inserted else { return }; let epoch = connectionEpoch
        MacScreens.capture(input.display) { result in
            self.captureJobs.remove(id)
            do {
                guard epoch == self.connectionEpoch, MacSession.available, !self.sessionSuspended else { return }
                if let collection = collection, collection != self.collectionID { return }
                let png = try result.get(); try self.store.saveImage(id, png)
                if let collection = collection {
                    self.pendingUploads.insert(id)
                    if epoch == self.connectionEpoch && collection == self.collectionID { try self.upload(png, id: id, sequence: sequence, collection: collection) }
                } else { let change = UUID().uuidString; let size = try MacClipboard.png(png); self.revision += 1; self.send("clip-intent", ["Id": change, "Revision": self.lastCapture]); self.wire?.image(png, id: change, revision: self.revision, width: size.0, height: size.1) }
                let manuallySelected = self.manualMirror.map { $0.0 == self.collectionID && sequence <= $0.1 } ?? false
                if epoch == self.connectionEpoch && !self.sessionSuspended && !self.busy && self.nativeBatch == nil && (collection == nil || self.useScreenshots) && !manuallySelected && sequence >= self.lastCapture { self.clipboardCount = try MacClipboard.write(image: png, token: id); self.captureMirror = (id, self.clipboardCount) }
                if self.captureJobs.isEmpty && epoch == self.connectionEpoch && self.input.active && !self.sessionSuspended && !self.hostPaused { let actions = self.pendingActions; self.pendingActions.removeAll(); for action in actions { try self.input.shortcut(action) } }
            } catch { guard epoch == self.connectionEpoch, MacSession.available else { return }; self.pendingActions.removeAll(); self.send("collection-fail", ["Id": id, "Revision": sequence, "Text": String(describing: error)]); self.update(String(describing: error)) }
        }
    }
    private func upload(_ png: Data, id: String, sequence: Int64, collection: String) throws { try MacSession.require(); guard !sessionSuspended, !sessionLease.isEmpty else { throw WireError("No active account lease") }; let size = try MacClipboard.png(png); wire?.image(png, id: id, revision: sequence, width: size.0, height: size.1, collection: collection) }
    private func collectionImage(_ p: Message) throws {
        let id = p.string("Id"); guard let entry = entries[id], (entry["Sequence"] as? NSNumber)?.int64Value == Int64(p.int("Revision")) else { return }
        if p.kind == "collection-image-start" {
            guard p.string("Text") == collectionID else { return }
            if let cached = store.image(id), WireCrypto.digest(cached) == p.string("Hash") { images.removeValue(forKey: id); send("collection-ack", ["Id": id, "Code": 1]); return }
            guard images.filter({ $0.key != id }).values.reduce(0, { $0 + $1.total }) + p.int("TotalBytes") <= 256 * 1024 * 1024 else { throw WireError("Incoming collection exceeds 256 MiB") }
            images[id] = try IncomingImage(p)
        } else if let image = images[id] {
            if p.kind == "collection-image-chunk" { try image.append(p) }
            else { let png = try image.finish(p); try store.saveImage(id, png); images.removeValue(forKey: id); send("collection-ack", ["Id": id, "Code": 1])
                let manuallySelected = manualMirror.map { $0.0 == collectionID && image.revision <= $0.1 } ?? false
                if useScreenshots && image.revision == lastCapture && !busy && nativeBatch == nil && !manuallySelected { clipboardCount = try MacClipboard.write(image: png, token: id); captureMirror = (id, clipboardCount) }
            }
        }
    }
    private func progress(_ id: String, _ value: [String: Any]) { guard let data = try? JSONSerialization.data(withJSONObject: value), let text = String(data: data, encoding: .utf8) else { return }; send("batch-progress", ["Id": id, "Text": text]) }
    private func receipt(_ id: String, _ state: String, _ detail: String, cleanup: String = "") throws {
        receipts[id] = ["State": state, "Issued": pasteIssued, "Prepared": pastePrepared, "Read": 0, "Detail": String(detail.prefix(1500)), "Cleanup": cleanup]
        while receipts.count > 64 { if let key = receipts.keys.first(where: { $0 != id }) { receipts.removeValue(forKey: key) } }
        try store.save("receipts", JSONSerialization.data(withJSONObject: receipts)); progress(id, receipts[id]!)
    }
    private func begin(_ p: Message) throws {
        let id = p.string("Id"); if let old = receipts[id] { progress(id, old); return }
        guard input.active, !hostPaused, nativeBatch == nil, let focus = prepared[id], let bytes = p.string("Text").data(using: .utf8), let batch = try JSONSerialization.jsonObject(with: bytes) as? [String: Any], batch["Id"] as? String == id, batch["TargetProfile"] as? String == profileID, let ids = batch["Entries"] as? [String], !ids.isEmpty, ids.count <= CollectionPolicy.maximum, Set(ids).count == ids.count else { throw WireError("Unprepared batch") }
        let start = batch["StartIndex"] as? Int ?? 0; guard start >= 0, start < ids.count else { throw WireError("Invalid retry offset") }
        let sequences = try ids.map { key -> Int64 in guard let row = entries[key], let n = row["Sequence"] as? NSNumber, store.image(key) != nil else { throw WireError("Batch image not staged") }; return n.int64Value }
        guard sequences == sequences.sorted(), Set(sequences).count == sequences.count else { throw WireError("Batch is not FIFO") }
        nativeBatch = id; batchCancel = false; batchTotal = ids.count; pasteIssued = start; pastePrepared = start
        do { try receipt(id, "Pasting", "Batch staged; native paste not yet issued") }
        catch { nativeBatch = nil; prepared.removeValue(forKey: id); throw error }
        step(id: id, ids: ids, index: start, focus: focus)
    }
    private func step(id: String, ids: [String], index: Int, focus: MacFocus, attempt: Int = 0) {
        guard nativeBatch == id else { return }
        var issuing = false
        do {
            guard !batchCancel, input.active, !hostPaused, connected, focus.matches() else { throw WireError("Batch cancelled or destination changed") }
            guard let png = store.image(ids[index]) else { throw WireError("Staged screenshot unavailable") }
            batchToken = UUID().uuidString
            do { batchClipboardCount = try MacClipboard.write(image: png, token: batchToken); clipboardCount = batchClipboardCount }
            catch {
                if attempt < 20 { DispatchQueue.main.asyncAfter(deadline: .now() + .milliseconds(75)) { self.step(id: id, ids: ids, index: index, focus: focus, attempt: attempt + 1) }; return }
                throw error
            }
            pastePrepared = index + 1; try receipt(id, "Pasting", "Paste \(index + 1)/\(ids.count) prepared; acceptance unknown")
            guard focus.matches(), MacClipboard.owns(batchToken, count: batchClipboardCount), let current = NSPasteboard.general.data(forType: .png), current == png else { throw WireError("Publication changed before Paste") }
            issuing = true; try input.shortcut(2); pasteIssued = index + 1; try receipt(id, "Pasting", "Pasting: \(pasteIssued)/\(ids.count). Application acceptance unverified")
            let final = index == ids.count - 1; let token = batchToken; let sequence = batchClipboardCount
            DispatchQueue.main.asyncAfter(deadline: .now() + .milliseconds(final ? max(3000, pasteDelay) : pasteDelay)) {
                guard self.nativeBatch == id else { return }
                if final {
                    let cleared = MacClipboard.clear(token, count: sequence); if cleared { self.clipboardCount = NSPasteboard.general.changeCount }
                    do { try self.receipt(id, "Completed", "Delivery sequence completed; application acceptance unverified", cleanup: cleared ? "Cleared" : "PreservedNewer") }
                    catch { self.update("Receipt persistence failed; outcome uncertain") }
                    self.nativeBatch = nil; self.prepared.removeValue(forKey: id)
                } else { self.step(id: id, ids: ids, index: index + 1, focus: focus) }
            }
        } catch {
            if !issuing { pastePrepared = pasteIssued }
            let state = pasteIssued > 0 || pastePrepared > pasteIssued ? "Uncertain" : "Failed"
            try? receipt(id, state, String(describing: error) + ". Host collection retained; no automatic retry")
            nativeBatch = nil; prepared.removeValue(forKey: id); update("Paste stopped; recovery on Host")
        }
    }
    private func cancelBatch(_ reason: String) {
        guard let id = nativeBatch else { return }; batchCancel = true
        try? receipt(id, pasteIssued > 0 || pastePrepared > pasteIssued ? "Uncertain" : "Cancelled", reason + ". No automatic replay")
        nativeBatch = nil; prepared.removeValue(forKey: id)
    }
    @objc private func requestIdentification() {
        guard MacSession.available, !sessionSuspended else { return }
        if connected && !sessionLease.isEmpty && hostIdentifiesDisplays && !hostPaused {
            send("identify")
        } else {
            identify()
        }
    }
    private func identify() {
        let now = Date()
        guard now.timeIntervalSince(lastIdentify) >= 2.5 else { return }
        lastIdentify = now
        for (i, screen) in NSScreen.screens.enumerated() {
            let rect = NSRect(x: screen.frame.midX - 150, y: screen.frame.midY - 60, width: 300, height: 120)
            let panel = NSPanel(contentRect: rect, styleMask: [.borderless], backing: .buffered, defer: false); panel.backgroundColor = NSColor.systemBlue; panel.level = .floating; panel.ignoresMouseEvents = true
            let label = NSTextField(labelWithString: "Mac · Display \(i + 1)"); label.font = .systemFont(ofSize: 28); label.textColor = .white; label.alignment = .center; label.frame = NSRect(x: 0, y: 35, width: 300, height: 50); panel.contentView?.addSubview(label); panel.orderFrontRegardless()
            DispatchQueue.main.asyncAfter(deadline: .now() + 2.5) { panel.orderOut(nil) }
        }
    }
}
