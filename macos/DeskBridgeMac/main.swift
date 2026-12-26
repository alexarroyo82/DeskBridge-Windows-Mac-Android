import AppKit

// The executable entry is actor-isolated, including diagnostic/UI modes.
// No task scheduling, synchronous dispatch or actor-isolation bypass is needed.
@main
struct DeskBridgeEntry {
    @MainActor static func main() {
        if CommandLine.arguments.contains("--pairing-layout-test") {
            do {
                guard let flag = CommandLine.arguments.firstIndex(of: "--pairing-layout-test"), flag + 1 < CommandLine.arguments.count else { throw WireError("Pass a local output directory after --pairing-layout-test") }
                try PairingDialogTests.layout(directory: CommandLine.arguments[flag + 1]); exit(0)
            } catch { fputs("FAIL: \(error)\n", stderr); exit(1) }
        }

        if CommandLine.arguments.contains("--self-test") {
            do {
                fputs("Self-test: entered Swift main, pairing validation\n", stderr)
                try PairingDialogTests.validation()
                try CollectionPolicy.selfTest()
                try FileTransferTests.run()
                fputs("Self-test: Shared Files listing and wire checks\n", stderr)
                let reply = Data(#"{"Id":0,"Used":4,"Reserved":0,"Limit":10000000000,"Available":9999900000,"Items":[{"Id":2,"Name":"Résumé","Directory":false,"Size":4,"Hash":"AB"}],"Error":""}"#.utf8)
                let listing = try JSONDecoder().decode(FilesReply.self, from: reply)
                guard listing.Limit == 10_000_000_000, listing.Items?.first?.Name == "Résumé",
                      try FileCopies.component("notes.txt") == "notes.txt" else {
                    throw WireError("Shared Files listing or filename regression")
                }
                for component in ["", ".", "..", "../escape", "/absolute", "a:b", "a\\b"] {
                    if (try? FileCopies.component(component)) != nil {
                        throw WireError("Unsafe Shared Files component accepted")
                    }
                }
                let bytes = Data("DeskBridge Unicode 日本語\nline 2".utf8)
                let frame = try Message("clip", ["Id": UUID().uuidString, "Text": String(data: bytes, encoding: .utf8)!]).encoded(sequence: 1)
                let decoded = try Message(data: Data(frame.dropFirst(4)))
                guard decoded.kind == "clip", decoded.string("Text").data(using: .utf8) == bytes else { throw WireError("Unicode framing regression") }
                let secret = Data(repeating: 42, count: 32), nonce = String(repeating: "A", count: 64)
                guard WireCrypto.validProof(WireCrypto.proof(secret, "client", nonce), secret, "client", nonce), !WireCrypto.validProof(WireCrypto.proof(secret, "client", nonce), secret, "host", nonce) else { throw WireError("HMAC regression") }
                guard MacInput.map[65] == 0, MacInput.map[162] == 59, MacInput.map[91] == 55 else { throw WireError("US key mapping regression") }
                guard MacSession.eligible(workspace: true, sleeping: false, configuring: false, console: true),
                      !MacSession.eligible(workspace: false, sleeping: false, configuring: false, console: true),
                      !MacSession.eligible(workspace: true, sleeping: true, configuring: false, console: true),
                      !MacSession.eligible(workspace: true, sleeping: false, configuring: true, console: true),
                      !MacSession.eligible(workspace: true, sleeping: false, configuring: false, console: false) else { throw WireError("Session eligibility regression") }
                fputs("Self-test: protocol vectors and PNG\n", stderr)
                guard CommandLine.arguments.count >= 3, let vector = try JSONSerialization.jsonObject(with: Data(contentsOf: URL(fileURLWithPath: CommandLine.arguments[2]))) as? [String: Any], let secretHex = vector["SecretHex"] as? String, let vectorNonce = vector["Nonce"] as? String, let encodedFrame = vector["FrameBase64"] as? String, let encodedPNG = vector["PngBase64"] as? String, let frame = Data(base64Encoded: encodedFrame), let png = Data(base64Encoded: encodedPNG) else { throw WireError("Pass Tests/ProtocolVectors.json after --self-test") }
                let key = try WireCrypto.unhex(secretHex)
                guard WireCrypto.proof(key, "client", vectorNonce) == vector["ClientProof"] as? String, WireCrypto.proof(key, "host", vectorNonce) == vector["HostProof"] as? String, frame.count > 4, frame.prefix(4).reduce(0, { ($0 << 8) | Int($1) }) == frame.count - 4 else { throw WireError("Shared HMAC/frame vector differs") }
                let packet = try Message(data: Data(frame.dropFirst(4)))
                guard packet.string("Text") == vector["Text"] as? String, WireCrypto.digest(png) == vector["PngHash"] as? String, try MacClipboard.png(png) == (2, 2) else { throw WireError("Shared Unicode/PNG vector differs") }
                print("PASS: pairing validation, wire/PNG vectors, key mapping, session eligibility, offline file publication, cancellation and upload negotiation."); exit(0)
            } catch { fputs("FAIL: \(error)\n", stderr); exit(1) }
        }
        let application = NSApplication.shared
        let delegate = MacClient()
        application.delegate = delegate
        withExtendedLifetime(delegate) { application.run() }
    }
}
