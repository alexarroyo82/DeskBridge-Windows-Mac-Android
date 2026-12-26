import AppKit
import CoreGraphics
import ScreenCaptureKit
import ImageIO
import UniformTypeIdentifiers
import ApplicationServices

enum MacScreens {
    private static var captureTail: Task<Void, Never>?
    private static var captureEpoch = 0
    private static var jobs = [UUID: Task<Void, Never>]()
    static func cancelPending() { captureEpoch += 1; for job in jobs.values { job.cancel() }; jobs.removeAll(); captureTail = nil }
    static func identifiers() -> [CGDirectDisplayID] {
        var count: UInt32 = 0
        guard CGGetActiveDisplayList(0, nil, &count) == .success else { return [] }
        var ids = [CGDirectDisplayID](repeating: 0, count: Int(count))
        guard CGGetActiveDisplayList(count, &ids, &count) == .success else { return [] }; return Array(ids.prefix(Int(count)))
    }
    static func hello(profile: String) -> Message {
        let displays: [[String: Any]] = identifiers().prefix(2).enumerated().map { i, id in
            let b = CGDisplayBounds(id)
            return ["Id": String(id), "Name": "Mac · Display \(i + 1)", "Bounds": ["X": b.origin.x, "Y": b.origin.y, "Width": b.width, "Height": b.height], "DpiX": 96, "DpiY": 96, "Primary": id == CGMainDisplayID()]
        }
        return Message("hello", ["CollectionCapacity": CollectionPolicy.maximum, "FilesVersion": 1, "Code": 10, "Text": "DB2:Mac", "Id": profile, "Displays": displays])
    }
    static func geometry() -> String {
        let value = hello(profile: "").values["Displays"] ?? []
        return (try? JSONSerialization.data(withJSONObject: value, options: [.sortedKeys]).base64EncodedString()) ?? ""
    }
    static func capture(_ id: CGDirectDisplayID, completion: @escaping (Result<Data, Error>) -> Void) {
        guard MacSession.available else { completion(.failure(WireError("Mac session unavailable"))); return }
        guard CGPreflightScreenCaptureAccess() else {
            _ = CGRequestScreenCaptureAccess(); completion(.failure(WireError("Allow DeskBridge in Screen & System Audio Recording, then retry"))); return
        }
        let previous = captureTail
        let epoch = captureEpoch, jobID = UUID()
        captureTail = Task {
            await previous?.value
            do {
                try Task.checkCancellation()
                guard await MainActor.run(body: { epoch == captureEpoch && MacSession.available }) else { throw WireError("Capture session changed") }
                let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
                guard let display = content.displays.first(where: { $0.displayID == id }) else { throw WireError("Selected Mac display is unavailable") }
                let filter = SCContentFilter(display: display, excludingWindows: [])
                let config = SCStreamConfiguration()
                config.width = Int((filter.contentRect.width * CGFloat(filter.pointPixelScale)).rounded())
                config.height = Int((filter.contentRect.height * CGFloat(filter.pointPixelScale)).rounded())
                guard config.width > 0, config.height > 0, config.width <= 16384, config.height <= 16384, Int64(config.width) * Int64(config.height) <= 20_000_000 else { throw WireError("Screen exceeds existing 20 megapixel limit; no resize was performed") }
                config.showsCursor = false; config.capturesAudio = false
                try Task.checkCancellation()
                guard await MainActor.run(body: { epoch == captureEpoch && MacSession.available }) else { throw WireError("Capture session changed") }
                let image = try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: config)
                try Task.checkCancellation()
                let data = NSMutableData()
                guard let writer = CGImageDestinationCreateWithData(data as CFMutableData, UTType.png.identifier as CFString, 1, nil) else { throw WireError("PNG encoder unavailable") }
                CGImageDestinationAddImage(writer, image, nil)
                guard CGImageDestinationFinalize(writer), data.length <= 32 * 1024 * 1024 else { throw WireError("PNG exceeds existing 32 MiB limit") }
                DispatchQueue.main.async { jobs.removeValue(forKey: jobID); if epoch == captureEpoch && MacSession.available { completion(.success(data as Data)) } else { completion(.failure(WireError("Capture session changed"))) } }
            } catch { DispatchQueue.main.async { jobs.removeValue(forKey: jobID); completion(.failure(error)) } }
        }
        jobs[jobID] = captureTail
    }
}

final class MacInput {
    var active = false
    var display = CGMainDisplayID()
    var swapControlCommand = false
    private var keys = [Int: CGKeyCode](), buttons = Set<Int>()
    private var point = CGPoint.zero
    private var lastDown: (Int, Date, CGPoint)?
    private var clickCount = 0
    private let source = CGEventSource(stateID: .privateState)
    private func post(_ event: CGEvent?) { guard MacSession.available else { return }; event?.post(tap: .cgSessionEventTap) }
    static let map: [Int: CGKeyCode] = [
        65:0,83:1,68:2,70:3,72:4,71:5,90:6,88:7,67:8,86:9,66:11,81:12,87:13,69:14,82:15,89:16,84:17,
        49:18,50:19,51:20,52:21,54:22,53:23,187:24,57:25,55:26,189:27,56:28,48:29,221:30,79:31,85:32,219:33,73:34,80:35,
        13:36,76:37,74:38,222:39,75:40,186:41,220:42,188:43,191:44,78:45,77:46,190:47,9:48,32:49,192:50,8:51,27:53,
        91:55,92:54,16:56,160:56,161:60,20:57,18:58,164:58,165:61,17:59,162:59,163:62,
        96:82,97:83,98:84,99:85,100:86,101:87,102:88,103:89,104:91,105:92,106:67,107:69,109:78,110:65,111:75,144:71,
        112:122,113:120,114:99,115:118,116:96,117:97,118:98,119:100,120:101,121:109,122:103,123:111,124:105,125:107,126:113,127:106,128:64,129:79,130:80,131:90,
        45:114,36:115,33:116,46:117,35:119,34:121,37:123,39:124,40:125,38:126]
    private func code(_ windows: Int, extended: Bool) -> CGKeyCode? {
        if windows == 13 && extended { return 76 }
        var key = Self.map[windows]
        if swapControlCommand {
            if windows == 17 || windows == 162 { key = 55 }; if windows == 163 { key = 54 }
            if windows == 91 { key = 59 }; if windows == 92 { key = 62 }
        }
        return key
    }
    private var flags: CGEventFlags {
        var result: CGEventFlags = []
        for key in keys.values {
            switch key { case 54,55: result.insert(.maskCommand); case 56,60: result.insert(.maskShift); case 58,61: result.insert(.maskAlternate); case 59,62: result.insert(.maskControl); default: break }
        }; return result
    }
    func receive(_ p: Message) throws {
        if p.kind == "release" || p.kind == "suspend" { release(); return }
        try MacSession.require()
        guard CGPreflightPostEventAccess() else { release(); throw WireError("Accessibility control is not allowed") }
        if p.kind == "enter" { release(); active = true }
        guard active else { return }
        if p.kind == "enter" || p.kind == "move" {
            if !p.string("Text").isEmpty { guard let id = UInt32(p.string("Text")), MacScreens.identifiers().contains(id) else { throw WireError("Unknown destination display") }; display = id }
            let b = CGDisplayBounds(display); let x = p.number("X"), y = p.number("Y")
            guard x.isFinite, y.isFinite, (0...1).contains(x), (0...1).contains(y) else { throw WireError("Invalid pointer position") }
            point = CGPoint(x: b.minX + x * max(1, b.width - 1), y: b.minY + y * max(1, b.height - 1))
            let type: CGEventType = buttons.contains(1) ? .leftMouseDragged : buttons.contains(2) ? .rightMouseDragged : buttons.isEmpty ? .mouseMoved : .otherMouseDragged
            let button = buttons.contains(1) ? 0 : buttons.contains(2) ? 1 : (buttons.first ?? 3) - 1
            guard let e = CGEvent(mouseEventSource: source, mouseType: type, mouseCursorPosition: point, mouseButton: button == 0 ? .left : button == 1 ? .right : .center) else { throw WireError("Mouse event creation failed") }; e.setIntegerValueField(.mouseEventButtonNumber, value: Int64(button)); e.flags = flags; post(e)
        } else if p.kind == "key" {
            let vk = p.int("Code"), down = p.bool("Down")
            if down {
                guard let translated = code(vk, extended: p.int("Flags") == 1) else { return }
                let repeated = keys[vk] != nil; keys[vk] = translated
                guard let e = CGEvent(keyboardEventSource: source, virtualKey: translated, keyDown: true) else { throw WireError("Key event creation failed") }
                e.flags = flags; e.setIntegerValueField(.keyboardEventAutorepeat, value: repeated ? 1 : 0); post(e)
            } else if let translated = keys.removeValue(forKey: vk) { let e = CGEvent(keyboardEventSource: source, virtualKey: translated, keyDown: false); e?.flags = flags; post(e) }
        } else if p.kind == "button" {
            let button = p.int("Code"); guard (1...5).contains(button) else { throw WireError("Invalid mouse button") }
            if p.bool("Down") { if buttons.insert(button).inserted { mouse(button, true) } }
            else if buttons.remove(button) != nil { mouse(button, false) }
        } else if p.kind == "wheel" {
            guard (0...1).contains(p.int("Code")), (-32768...32767).contains(p.int("Data")) else { throw WireError("Invalid scroll event") }
            let delta = Int32(p.int("Data"))
            // Windows horizontal wheel is positive to the right; Quartz axis 2
            // uses the opposite sign. Vertical wheel retains its sign.
            let e = CGEvent(scrollWheelEvent2Source: source, units: .pixel, wheelCount: 2, wheel1: p.int("Code") == 0 ? delta : 0, wheel2: p.int("Code") == 1 ? -delta : 0, wheel3: 0)
            e?.flags = flags; post(e)
        }
    }
    private func mouse(_ button: Int, _ down: Bool, cleanup: Bool = false) {
        let type: CGEventType = button == 1 ? (down ? .leftMouseDown : .leftMouseUp) : button == 2 ? (down ? .rightMouseDown : .rightMouseUp) : (down ? .otherMouseDown : .otherMouseUp)
        let event = CGEvent(mouseEventSource: source, mouseType: type, mouseCursorPosition: point, mouseButton: button == 1 ? .left : button == 2 ? .right : .center)
        if down {
            if let last = lastDown, last.0 == button, Date().timeIntervalSince(last.1) <= NSEvent.doubleClickInterval, abs(last.2.x - point.x) < 4, abs(last.2.y - point.y) < 4 { clickCount = min(3, clickCount + 1) } else { clickCount = 1 }
            lastDown = (button, Date(), point)
        }
        event?.setIntegerValueField(.mouseEventClickState, value: Int64(clickCount))
        event?.flags = flags; event?.setIntegerValueField(.mouseEventButtonNumber, value: Int64(button - 1))
        if cleanup { if MacSession.consoleReady { event?.post(tap: .cgSessionEventTap) } } else { post(event) }
    }
    func release() {
        active = false
        let held = keys; keys.removeAll()
        if MacSession.consoleReady {
            for key in held.values { guard MacSession.consoleReady else { break }; let e = CGEvent(keyboardEventSource: source, virtualKey: key, keyDown: false); e?.flags = []; e?.post(tap: .cgSessionEventTap) }
            for button in buttons { guard MacSession.consoleReady else { break }; mouse(button, false, cleanup: true) }
        }
        buttons.removeAll()
    }
    func shortcut(_ action: Int) throws {
        try MacSession.require()
        guard active, CGPreflightPostEventAccess() else { throw WireError("Mac is not active or Accessibility is denied") }
        guard (2...4).contains(action) else { throw WireError("Invalid native shortcut") }
        let key: CGKeyCode = action == 2 ? 9 : action == 3 ? 33 : 30 // Command-V, Command-[, Command-]
        func modifier(_ code: CGKeyCode) -> CGEventFlags {
            switch code { case 54,55: return .maskCommand; case 56,60: return .maskShift; case 58,61: return .maskAlternate; case 59,62: return .maskControl; default: return [] }
        }
        // Neutralize only our forwarded modifiers, issue a full Command chord,
        // then restore them. The physical key-up ledger remains unchanged.
        let held = Set(keys.values.filter { !modifier($0).isEmpty }).sorted()
        var plan: [(CGKeyCode, Bool, CGEventFlags)] = held.map { ($0, false, []) }
        plan += [(55, true, .maskCommand), (key, true, .maskCommand), (key, false, .maskCommand), (55, false, [])]
        var restored: CGEventFlags = []
        for code in held { restored.formUnion(modifier(code)); plan.append((code, true, restored)) }
        let events = try plan.map { item -> CGEvent in
            guard let event = CGEvent(keyboardEventSource: source, virtualKey: item.0, keyDown: item.1) else { throw WireError("Shortcut creation failed") }; event.flags = item.2; return event
        }
        for event in events { try MacSession.require(); post(event) }
    }
}

struct MacFocus {
    let pid: pid_t
    let element: AXUIElement?
    static func current() throws -> MacFocus {
        try MacSession.require()
        guard let app = NSWorkspace.shared.frontmostApplication, app.processIdentifier != getpid() else { throw WireError("Refocus the destination application") }
        let ax = AXUIElementCreateApplication(app.processIdentifier); var object: CFTypeRef?
        let result = AXUIElementCopyAttributeValue(ax, kAXFocusedUIElementAttribute as CFString, &object)
        let element: AXUIElement? = result == .success && object != nil && CFGetTypeID(object!) == AXUIElementGetTypeID() ? (object as! AXUIElement) : nil
        return MacFocus(pid: app.processIdentifier, element: element)
    }
    func matches() -> Bool {
        guard let now = try? Self.current(), now.pid == pid else { return false }
        if let expected = element { guard let current = now.element else { return false }; return CFEqual(expected, current) }; return true
    }
}

enum MacClipboard {
    static let marker = NSPasteboard.PasteboardType("org.deskbridge.publication.v2")
    static func png(_ data: Data) throws -> (Int, Int) {
        guard data.count >= 33, data.count <= 32 * 1024 * 1024, data.prefix(8) == Data([137,80,78,71,13,10,26,10]), let source = CGImageSourceCreateWithData(data as CFData, nil), let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any], let width = properties[kCGImagePropertyPixelWidth] as? Int, let height = properties[kCGImagePropertyPixelHeight] as? Int, width > 0, height > 0, width <= 16384, height <= 16384, Int64(width) * Int64(height) <= 20_000_000, CGImageSourceCreateImageAtIndex(source, 0, nil) != nil else { throw WireError("Invalid or oversized PNG") }
        return (width, height)
    }
    @discardableResult static func write(text: String? = nil, image: Data? = nil, token: String = UUID().uuidString) throws -> Int {
        try MacSession.require()
        let pb = NSPasteboard.general; let item = NSPasteboardItem()
        if let image = image { _ = try png(image); item.setData(image, forType: .png)
            if let tiff = NSImage(data: image)?.tiffRepresentation { item.setData(tiff, forType: .tiff) }
        } else { item.setString(text ?? "", forType: .string) }
        item.setString(token, forType: marker); try MacSession.require(); pb.prepareForNewContents(with: .currentHostOnly)
        guard pb.writeObjects([item]) else { throw WireError("Pasteboard publication failed") }; return pb.changeCount
    }
    static func current() throws -> (String?, Data?) {
        try MacSession.require()
        let pb = NSPasteboard.general
        if #available(macOS 15.4, *), pb.accessBehavior == .alwaysDeny { throw WireError("Allow pasteboard access for DeskBridge in System Settings") }
        if pb.types?.contains(.fileURL) == true { return (nil, nil) }
        if let png = pb.data(forType: .png) { _ = try self.png(png); return (nil, png) }
        if let data = pb.data(forType: .tiff), let rep = NSBitmapImageRep(data: data), let png = rep.representation(using: .png, properties: [:]) { _ = try self.png(png); return (nil, png) }
        return (pb.string(forType: .string), nil)
    }
    static func owns(_ token: String, count: Int) -> Bool { MacSession.available && NSPasteboard.general.changeCount == count && NSPasteboard.general.string(forType: marker) == token }
    static func clear(_ token: String, count: Int) -> Bool {
        guard owns(token, count: count) else { return false }; NSPasteboard.general.clearContents(); return true
    }
}
