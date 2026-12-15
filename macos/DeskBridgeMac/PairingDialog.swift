import AppKit

enum PairingField: Equatable { case host, port, code }

struct PairingValidationError: LocalizedError {
    let field: PairingField
    let message: String
    var errorDescription: String? { message }
}

struct PairingValues {
    let host: String, port: String, code: String
    static func validate(host: String, port: String, code: String) throws -> PairingValues {
        let host = host.trimmingCharacters(in: .whitespacesAndNewlines)
        let port = port.trimmingCharacters(in: .whitespacesAndNewlines)
        let code = code.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !host.isEmpty, host.utf8.count <= 253,
              !host.unicodeScalars.contains(where: { CharacterSet.whitespacesAndNewlines.contains($0) || CharacterSet.controlCharacters.contains($0) }),
              !host.contains("/"), !host.contains(":"), !host.contains("\\") else {
            throw PairingValidationError(field: .host, message: "Enter the Windows Host's hostname or private IPv4 address, without a URL or port.")
        }
        guard !port.isEmpty, port.utf8.allSatisfy({ (48...57).contains($0) }),
              let number = UInt16(port), number >= 1024 else {
            throw PairingValidationError(field: .port, message: "Enter a TCP port from 1024 to 65535. The Mac port defaults to 24872.")
        }
        do { _ = try WireCrypto.pairing(code) }
        catch { throw PairingValidationError(field: .code, message: "Paste the complete Mac-specific DB1 pairing code from the Windows Host's Copy Mac code button.") }
        return PairingValues(host: host, port: String(number), code: code)
    }
}

// NSAlert measures its accessory by its frame. Keep that outer boundary framed;
// constrain every child inside it in AppKit points, independent of backing pixels.
final class PairingForm: NSView {
    let host: NSTextField, port: NSTextField, code: NSSecureTextField
    private let formWidth: CGFloat
    static let formHeight: CGFloat = 196
    override var isFlipped: Bool { true }
    override var intrinsicContentSize: NSSize { NSSize(width: formWidth, height: Self.formHeight) }

    init(host: String, port: String, code: String, width: CGFloat = 460) {
        formWidth = width
        self.host = NSTextField(string: host)
        self.port = NSTextField(string: port.isEmpty ? "24872" : port)
        self.code = NSSecureTextField(string: code)
        super.init(frame: NSRect(x: 0, y: 0, width: width, height: Self.formHeight))
        translatesAutoresizingMaskIntoConstraints = true
        self.host.placeholderString = "Windows Host hostname or private IPv4 address"
        self.port.placeholderString = "24872"
        self.code.placeholderString = "Complete Mac-specific DB1 pairing code"
        let fields: [NSTextField] = [self.host, self.port, self.code]
        let titles = ["Host Address", "TCP Port", "Mac Pairing Code"]
        var previous: NSView?
        for (index, field) in fields.enumerated() {
            let label = NSTextField(labelWithString: titles[index])
            label.font = .systemFont(ofSize: NSFont.systemFontSize, weight: .medium)
            label.translatesAutoresizingMaskIntoConstraints = false
            field.translatesAutoresizingMaskIntoConstraints = false
            field.font = .systemFont(ofSize: NSFont.systemFontSize)
            field.isEditable = true; field.isSelectable = true; field.isEnabled = true
            field.isBezeled = true; field.drawsBackground = true
            field.usesSingleLineMode = true
            field.setAccessibilityLabel(titles[index])
            addSubview(label); addSubview(field)
            NSLayoutConstraint.activate([
                label.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 8),
                label.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -8),
                label.topAnchor.constraint(equalTo: previous?.bottomAnchor ?? topAnchor, constant: previous == nil ? 8 : 12),
                label.heightAnchor.constraint(equalToConstant: 20),
                field.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 8),
                field.topAnchor.constraint(equalTo: label.bottomAnchor, constant: 4),
                field.heightAnchor.constraint(equalToConstant: 28)
            ])
            if index == 1 { field.widthAnchor.constraint(equalToConstant: 120).isActive = true }
            else { field.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -8).isActive = true }
            previous = field
        }
        self.code.bottomAnchor.constraint(equalTo: bottomAnchor, constant: -8).isActive = true
        layoutSubtreeIfNeeded()
    }
    required init?(coder: NSCoder) { fatalError("PairingForm is created programmatically") }

    func field(_ which: PairingField) -> NSTextField {
        switch which { case .host: return host; case .port: return port; case .code: return code }
    }
    func validated() throws -> PairingValues { try PairingValues.validate(host: host.stringValue, port: port.stringValue, code: code.stringValue) }

    func alert() -> NSAlert {
        let alert = NSAlert()
        alert.messageText = "DeskBridge 2.0 Mac client"
        alert.informativeText = "Enter the Windows Host address, its Mac TCP port and the separate Mac pairing code. No Apple account is required."
        alert.accessoryView = self
        let save = alert.addButton(withTitle: "Save and Connect")
        let cancel = alert.addButton(withTitle: "Cancel")
        save.keyEquivalent = "\r"; cancel.keyEquivalent = "\u{1b}"
        alert.layout()
        let window = alert.window
        window.isReleasedWhenClosed = false
        window.autorecalculatesKeyViewLoop = false
        host.nextKeyView = port; port.nextKeyView = code
        code.nextKeyView = save; save.nextKeyView = cancel; cancel.nextKeyView = host
        window.initialFirstResponder = host
        return alert
    }
}

enum PairingDialogTests {
    // Pure validation: safe for the normal build self-test, with no application,
    // window, network, Keychain or saved preferences accessed.
    static func validation() throws {
        let code = "DB1." + String(repeating: "A", count: 64) + "." + String(repeating: "B", count: 64)
        let valid = try PairingValues.validate(host: " desktop.local\n", port: " 24872 ", code: code + "\n")
        guard valid.host == "desktop.local", valid.port == "24872", valid.code == code else { throw WireError("Pairing whitespace regression") }
        for port in ["1024", "65535"] { _ = try PairingValues.validate(host: "192.168.1.20", port: port, code: code) }
        let cases: [(String, String, String, PairingField)] = [
            ("", "24872", code, .host), ("  ", "24872", code, .host),
            ("https://desktop.local", "24872", code, .host), ("desktop:24872", "24872", code, .host),
            ("desk top", "24872", code, .host), ("desktop", "", code, .port),
            ("desktop", "1023", code, .port), ("desktop", "65536", code, .port),
            ("desktop", "abc", code, .port), ("desktop", "24872", "", .code),
            ("desktop", "24872", "DB1.invalid", .code),
            ("desktop", "24872", "DB1." + String(repeating: "Z", count: 64) + "." + String(repeating: "B", count: 64), .code)
        ]
        for row in cases {
            do { _ = try PairingValues.validate(host: row.0, port: row.1, code: row.2) }
            catch let error as PairingValidationError { guard error.field == row.3 else { throw WireError("Wrong pairing field validation") }; continue }
            throw WireError("Invalid pairing form accepted")
        }
    }

    // Opt-in native layout regression. The owner runs this locally on the Mac.
    // NSAlert.layout creates a hidden window; no runModal, activation or key input.
    @MainActor static func layout(directory: String) throws {
        precondition(Thread.isMainThread, "AppKit layout must run on the main thread")
        _ = NSApplication.shared; NSApp.setActivationPolicy(.accessory)
        try validation()
        var reports = [[String: Any]]()
        for width in [CGFloat(360), CGFloat(460)] {
            let form = PairingForm(host: "desktop.local", port: "", code: "", width: width)
            let alert = form.alert(); let window = alert.window
            window.contentView?.layoutSubtreeIfNeeded(); form.layoutSubtreeIfNeeded()
            let fields: [NSTextField] = [form.host, form.port, form.code]
            guard !window.isVisible, form.bounds.width >= width - 1, form.bounds.height >= 196,
                  window.initialFirstResponder === form.host, form.port.stringValue == "24872",
                  form.host.nextKeyView === form.port, form.port.nextKeyView === form.code,
                  form.code.nextKeyView === alert.buttons[0] else { throw WireError("Pairing accessory size/focus regression") }
            guard let content = window.contentView, form.window === window,
                  content.bounds.insetBy(dx: -1, dy: -1).contains(form.convert(form.bounds, to: content)) else { throw WireError("Pairing accessory extends outside its dialog") }
            for field in fields {
                guard field.superview === form, field.frame.width >= 110, field.frame.height >= 26,
                      form.bounds.contains(field.frame), !field.isHidden, field.isEditable,
                      !field.hasAmbiguousLayout else { throw WireError("Collapsed or ambiguous pairing input") }
            }
            let labels = form.subviews.compactMap { $0 as? NSTextField }.filter { item in !fields.contains(where: { $0 === item }) }
            guard labels.map({ $0.stringValue }) == ["Host Address", "TCP Port", "Mac Pairing Code"],
                  labels.allSatisfy({ form.bounds.contains($0.frame) && $0.frame.height >= 20 }) else { throw WireError("Missing or clipped pairing labels") }
            guard !fields[0].frame.intersects(fields[1].frame), !fields[1].frame.intersects(fields[2].frame) else { throw WireError("Overlapping pairing fields") }
            reports.append(["WidthPoints": width, "HeightPoints": form.bounds.height, "Fields": fields.map { ["X": $0.frame.minX, "Y": $0.frame.minY, "Width": $0.frame.width, "Height": $0.frame.height] }, "WindowShown": false])
        }
        try FileManager.default.createDirectory(atPath: directory, withIntermediateDirectories: true)
        let result: [String: Any] = ["Passed": true, "Layouts": reports, "Scope": "Native hidden AppKit layout and pure validation. No visual, keyboard, permissions, connection or account-switch acceptance."]
        try JSONSerialization.data(withJSONObject: result, options: [.prettyPrinted, .sortedKeys]).write(to: URL(fileURLWithPath: directory).appendingPathComponent("pairing-layout.json"))
        print("PASS: pairing validation and hidden AppKit layout at 360/460 logical points. No foreground window shown.")
    }
}
