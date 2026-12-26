import Foundation
import Network
import Security
import CryptoKit
import Darwin

struct WireError: Error, CustomStringConvertible {
    let description: String
    init(_ text: String) { description = text }
}

struct Message {
    var values: [String: Any]
    init(_ kind: String, _ fields: [String: Any] = [:]) { values = fields; values["Kind"] = kind }
    init(data: Data) throws {
        guard data.count <= 1_204_096, let object = try JSONSerialization.jsonObject(with: data) as? [String: Any], object["Kind"] is String else { throw WireError("Invalid packet") }
        values = object
    }
    var kind: String { string("Kind") }
    func string(_ key: String) -> String { values[key] as? String ?? "" }
    func int(_ key: String) -> Int { (values[key] as? NSNumber)?.intValue ?? 0 }
    func number(_ key: String) -> Double { (values[key] as? NSNumber)?.doubleValue ?? 0 }
    func bool(_ key: String) -> Bool { (values[key] as? NSNumber)?.boolValue ?? false }
    func encoded(sequence: Int64 = 0) throws -> Data {
        var v = values; v["Sequence"] = sequence
        // A full upload group can contain 524,288 literal '/' characters in Base64.
        // Escaping each slash would make a legitimate file frame exceed the Host limit.
        let options: JSONSerialization.WritingOptions = kind == "pool-query" ? [.sortedKeys, .withoutEscapingSlashes] : [.sortedKeys]
        let body = try JSONSerialization.data(withJSONObject: v, options: options)
        guard body.count <= 1_204_096 else { throw WireError("Packet exceeds limit") }
        let length = UInt32(body.count)
        var result = Data([UInt8(length >> 24), UInt8((length >> 16) & 255), UInt8((length >> 8) & 255), UInt8(length & 255)])
        result.append(body); return result
    }
}

enum WireCrypto {
    static func hex(_ data: Data) -> String { data.map { String(format: "%02X", $0) }.joined() }
    static func unhex(_ text: String) throws -> Data {
        guard text.count % 2 == 0 else { throw WireError("Invalid hexadecimal value") }
        var result = Data(); var i = text.startIndex
        while i < text.endIndex { let j = text.index(i, offsetBy: 2); guard let byte = UInt8(text[i..<j], radix: 16) else { throw WireError("Invalid hexadecimal value") }; result.append(byte); i = j }
        return result
    }
    static func pairing(_ token: String) throws -> (Data, String) {
        let pieces = token.trimmingCharacters(in: .whitespacesAndNewlines).split(separator: ".", omittingEmptySubsequences: false)
        guard pieces.count == 3, pieces[0] == "DB1", pieces[1].count == 64, pieces[2].count == 64 else { throw WireError("Use the complete Mac pairing code from the Host") }
        let secret = try unhex(String(pieces[1])); _ = try unhex(String(pieces[2])); return (secret, String(pieces[2]).uppercased())
    }
    static func proof(_ secret: Data, _ role: String, _ nonce: String) -> String {
        hex(Data(HMAC<SHA256>.authenticationCode(for: Data("DeskBridge/1/\(role)/\(nonce)".utf8), using: SymmetricKey(data: secret))))
    }
    static func validProof(_ proof: String, _ secret: Data, _ role: String, _ nonce: String) -> Bool {
        guard let data = try? unhex(proof) else { return false }
        return HMAC<SHA256>.isValidAuthenticationCode(data, authenticating: Data("DeskBridge/1/\(role)/\(nonce)".utf8), using: SymmetricKey(data: secret))
    }
    static func digest(_ data: Data) -> String { hex(Data(SHA256.hash(data: data))) }
    static func random(_ count: Int) throws -> Data {
        var bytes = [UInt8](repeating: 0, count: count)
        guard SecRandomCopyBytes(kSecRandomDefault, count, &bytes) == errSecSuccess else { throw WireError("Random source unavailable") }; return Data(bytes)
    }
    static func privateIPv4(_ hostname: String) throws -> String {
        var hints = addrinfo(); hints.ai_family = AF_INET; hints.ai_socktype = SOCK_STREAM
        var result: UnsafeMutablePointer<addrinfo>?
        guard getaddrinfo(hostname, nil, &hints, &result) == 0 else { throw WireError("Host could not be resolved") }
        defer { if let result = result { freeaddrinfo(result) } }
        var current = result
        while let item = current {
            if let address = item.pointee.ai_addr {
                let ipv4 = UnsafeRawPointer(address).assumingMemoryBound(to: sockaddr_in.self).pointee
                var value = ipv4.sin_addr
                var text = [CChar](repeating: 0, count: Int(INET_ADDRSTRLEN))
                if inet_ntop(AF_INET, &value, &text, socklen_t(INET_ADDRSTRLEN)) != nil {
                    let ip = String(cString: text); let b = ip.split(separator: ".").compactMap { Int($0) }
                    if b.count == 4 && (b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && (16...31).contains(b[1]) || b[0] == 169 && b[1] == 254 || b[0] == 127) { return ip }
                }
            }
            current = item.pointee.ai_next
        }
        throw WireError("Host must resolve to a private IPv4 LAN address")
    }
}

private final class ImageProducer {
    let png: Data, id: String, epoch: String, prefix: String, hash: String
    let revision: Int64, width: Int, height: Int
    var offset = -1
    init(_ png: Data, id: String, revision: Int64, width: Int, height: Int, collection: String?) {
        self.png = png; self.id = id; self.revision = revision; self.width = width; self.height = height
        epoch = collection ?? ""; prefix = collection == nil ? "" : "collection-"; hash = WireCrypto.digest(png)
    }
    func next() -> Message? {
        let common: [String: Any] = ["Id": id, "Revision": revision]
        if offset == -1 { offset = 0; var f = common; f["Width"] = width; f["Height"] = height; f["TotalBytes"] = png.count; f["Hash"] = hash; if !epoch.isEmpty { f["Text"] = epoch }; return Message(prefix + "image-start", f) }
        if offset < png.count { var f = common; let end = min(offset + 32768, png.count); f["Code"] = offset; f["Payload"] = png.subdata(in: offset..<end).base64EncodedString(); offset = end; return Message(prefix + "image-chunk", f) }
        if offset == png.count { offset += 1; return Message(prefix + "image-end", common) }; return nil
    }
}

final class WireConnection {
    private let fileOnly: Bool
    private let callbacks: DispatchQueue
    init(fileOnly: Bool = false) { self.fileOnly = fileOnly; self.callbacks = fileOnly ? DispatchQueue(label:"DeskBridge.files.replies") : .main }
    var received: ((Message) -> Void)?
    var authenticated: (() -> Void)?
    var disconnected: ((String) -> Void)?
    private let queue = DispatchQueue(label: "DeskBridge.transport")
    private var connection: NWConnection?, timer: DispatchSourceTimer?
    private var buffer = Data(), controls = [Message](), bulk = [ImageProducer]()
    private var sending = false, ready = false, ending = false
    private var sequence: Int64 = 0, lastSequence: Int64 = 0
    private var lastReceive = Date(), secret = Data(), nonce = "", phase = 0
    private var sessionLease = ""
    func connect(host: String, port: UInt16, pairing: String) {
        queue.async { self.start(host: host, port: port, pairing: pairing) }
    }
    private func start(host: String, port: UInt16, pairing: String) {
        do {
            let pair = try WireCrypto.pairing(pairing); secret = pair.0
            let address = try WireCrypto.privateIPv4(host)
            let tls = NWProtocolTLS.Options()
            sec_protocol_options_set_min_tls_protocol_version(tls.securityProtocolOptions, .TLSv12)
            sec_protocol_options_set_max_tls_protocol_version(tls.securityProtocolOptions, .TLSv13)
            sec_protocol_options_set_tls_server_name(tls.securityProtocolOptions, "DeskBridge")
            sec_protocol_options_set_verify_block(tls.securityProtocolOptions, { _, trust, complete in
                let native = sec_trust_copy_ref(trust).takeRetainedValue()
                guard let certificate = SecTrustGetCertificateAtIndex(native, 0) else { complete(false); return }
                complete(WireCrypto.digest(SecCertificateCopyData(certificate) as Data) == pair.1)
            }, queue)
            let tcp = NWProtocolTCP.Options(); tcp.noDelay = true
            let parameters = NWParameters(tls: tls, tcp: tcp)
            let c = NWConnection(host: NWEndpoint.Host(address), port: NWEndpoint.Port(rawValue: port)!, using: parameters)
            connection = c; lastReceive = Date()
            c.stateUpdateHandler = { [weak self] state in
                guard let self = self else { return }
                switch state {
                case .ready: self.read()
                case .failed: self.fail("LAN/TLS connection failed; check Host address and Mac pairing code")
                case .cancelled: if !self.ending { self.fail("Disconnected") }
                default: break
                }
            }
            watch(); c.start(queue: queue)
        } catch { fail(String(describing: error)) }
    }
    func send(_ packet: Message) { queue.async { self.enqueue(packet) } }
    func image(_ data: Data, id: String, revision: Int64, width: Int, height: Int, collection: String? = nil) {
        queue.async {
            guard CollectionPolicy.canQueue(data.count, collection: collection != nil, pending: self.bulk.map { $0.png.count }) else { self.fail("Image upload limit reached"); return }
            self.bulk.append(ImageProducer(data, id: id, revision: revision, width: width, height: height, collection: collection)); self.pump()
        }
    }
    private func enqueue(_ packet: Message) {
        guard !ending else { return }
        guard controls.count < 2048 else { fail("Control queue exceeded; input released"); return }
        controls.append(packet); pump()
    }
    private func pump() {
        guard !sending, !ending, let c = connection else { return }
        var packet: Message?
        if !controls.isEmpty { packet = controls.removeFirst() }
        else if ready {
            while !bulk.isEmpty && packet == nil { packet = bulk[0].next(); if packet == nil { bulk.removeFirst() } }
        }
        guard let p = packet else { return }
        do {
            var envelope = p
            if ready && !sessionLease.isEmpty { envelope.values["Session"] = sessionLease }
            let data = try envelope.encoded(sequence: ready ? sequence + 1 : 0); if ready { sequence += 1 }
            sending = true
            c.send(content: data, completion: .contentProcessed { [weak self] error in
                guard let self = self else { return }; self.sending = false
                if error != nil { self.fail("Send failed") } else { self.pump() }
            })
        } catch { fail("Packet encoding failed") }
    }
    private func read() {
        connection?.receive(minimumIncompleteLength: 1, maximumLength: 65536) { [weak self] data, _, finished, error in
            guard let self = self, !self.ending else { return }
            do {
                if let data = data { self.buffer.append(data) }
                while self.buffer.count >= 4 {
                    let length = self.buffer.prefix(4).reduce(0) { ($0 << 8) | Int($1) }
                    let frameLimit = self.fileOnly ? 160 * 1024 : 1_204_096
                    guard length > 0, length <= frameLimit else { throw WireError("Invalid frame length") }
                    if self.buffer.count < length + 4 { break }
                    let packet = try Message(data: Data(self.buffer.dropFirst(4).prefix(length))); self.buffer.removeFirst(length + 4)
                    self.lastReceive = Date(); try self.accept(packet)
                }
                if error != nil || finished { self.fail("Connection interrupted") } else { self.read() }
            } catch { self.fail("Invalid protocol packet; connection closed") }
        }
    }
    private func accept(_ p: Message) throws {
        if !ready {
            if phase == 0 {
                guard p.kind == "challenge", p.string("Text").count == 64 else { throw WireError("Expected challenge") }
                _ = try WireCrypto.unhex(p.string("Text")); nonce = WireCrypto.hex(try WireCrypto.random(32))
                enqueue(Message("proof", ["Id": nonce, "Text": WireCrypto.proof(secret, "client", p.string("Text"))])); phase = 1
            } else {
                guard p.kind == "authenticated", WireCrypto.validProof(p.string("Text"), secret, "host", nonce) else { throw WireError("Authentication failed") }
                ready = true; lastSequence = 0; callbacks.async { self.authenticated?() }; pump()
            }
            return
        }
        let n = (p.values["Sequence"] as? NSNumber)?.int64Value ?? 0
        guard n > lastSequence else { throw WireError("Duplicate/out-of-order packet") }; lastSequence = n
        if !fileOnly && p.kind == "hello" && sessionLease.isEmpty {
            guard p.int("Code") == 10, p.string("Text") == "DB2:Mac", UUID(uuidString: p.string("Session")) != nil else { throw WireError("Session-aware DeskBridge Host required") }
            sessionLease = p.string("Session")
        }
        if fileOnly && p.kind != "ping" && p.kind != "pool-reply" { throw WireError("Unexpected transfer message") }; if !fileOnly && p.kind != "ping" { guard !sessionLease.isEmpty, p.string("Session") == sessionLease else { throw WireError("Stale Mac session lease") } }
        if p.kind != "ping" { callbacks.async { [weak self] in self?.received?(p) } }
    }
    private func watch() {
        let t = DispatchSource.makeTimerSource(queue: queue); timer = t
        t.schedule(deadline: .now() + .milliseconds(200), repeating: .milliseconds(200))
        t.setEventHandler { [weak self] in
            guard let self = self else { return }
            if Date().timeIntervalSince(self.lastReceive) > (self.ready ? 1.5 : 5) { self.fail("Heartbeat lost; local input state released") }
            else if self.ready { self.enqueue(Message("ping")) }
        }; t.resume()
    }
    func close() { queue.async { self.fail("Disconnected") } }
    private func fail(_ reason: String) {
        guard !ending else { return }; ending = true; timer?.cancel(); timer = nil; connection?.cancel(); connection = nil
        controls.removeAll(); bulk.removeAll(); buffer.removeAll(); callbacks.async { self.disconnected?(reason) }
    }
}
