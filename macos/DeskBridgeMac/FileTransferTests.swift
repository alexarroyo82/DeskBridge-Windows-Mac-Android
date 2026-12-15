import Foundation
import Darwin

// Offline tests use a fresh, account-owned temporary directory and a local
// request closure. They exercise the same copy methods used by Finder and the UI.
enum FileTransferTests {
    private static func requireFailure(_ expected: String, _ operation: () throws -> Void) throws {
        do { try operation() }
        catch let error as WireError where error.description == expected { return }
        throw WireError("Expected transfer refusal: " + expected)
    }

    // Foundation can shorten /private/var back to /var. Use the physical
    // spelling only for the existing directory chosen by this offline fixture.
    private static func physicalDirectory(_ url: URL) throws -> URL {
        let resolved = url.withUnsafeFileSystemRepresentation { path in
            path.flatMap { Darwin.realpath($0, nil) }
        }
        guard let resolved else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
        defer { Darwin.free(resolved) }
        return URL(fileURLWithFileSystemRepresentation: resolved, isDirectory: true, relativeTo: nil)
    }

    static func run() throws {
        var stage = "file frame round trip"
        func begin(_ name: String) {
            stage = name
            fputs("Self-test: " + name + "\n", stderr)
        }
        begin(stage)
        do { try run(begin: begin) }
        catch {
            fputs("File transfer self-test failed during \(stage)\n", stderr)
            throw error
        }
    }

    private static func run(begin: (String) -> Void) throws {
        let maximum = Data(repeating: 255, count: 393_216)
        let packet = Message("pool-query", ["Id": UUID().uuidString, "Text": #"{"Op":"write","Id":1,"Offset":0}"#, "Payload": maximum.base64EncodedString()])
        let frame = try packet.encoded(sequence: 1)
        let decoded = try Message(data: Data(frame.dropFirst(4)))
        guard frame.count - 4 <= 528_384, Data(base64Encoded: decoded.string("Payload")) == maximum else {
            throw WireError("Maximum upload frame exceeds Host limit or fails round trip")
        }
        let fm = FileManager.default
        begin("creating the private temporary directory")
        let parent = try physicalDirectory(fm.temporaryDirectory)
        let root = parent.appendingPathComponent("DeskBridge-self-test-" + UUID().uuidString, isDirectory: true)
        guard mkdir(root.path, 0o700) == 0 else { throw WireError("Cannot create self-test directory") }
        defer { try? fm.removeItem(at: root) }
        let reply = FilesReply(Id: 0, Used: 0, Reserved: 0, Limit: 0, Available: 0, Items: nil, Error: "", MaxWrite: nil)
        let data = Data("DeskBridge file test".utf8)
        let item = PoolEntry(Id: 1, Name: "one", Directory: false, Size: Int64(data.count), Hash: WireCrypto.digest(data))
        let output = root.appendingPathComponent("one")
        let permit = TransferPermit { true }
        let copy = FileCopies(permit: permit) { op, _, _ in
            guard op == "read" else { throw WireError("Unexpected self-test request") }
            return (reply, data)
        }
        begin("first file download and exclusive publication")
        try copy.download(item, to: output)
        guard try Data(contentsOf: output) == data else { throw WireError("Published bytes differ") }
        begin("collision and checksum checks")
        try requireFailure("Destination exists or publication failed") { try copy.download(item, to: output) }
        let invalid = PoolEntry(Id: item.Id, Name: "bad", Directory: false, Size: item.Size, Hash: String(repeating: "0", count: 64))
        try requireFailure("Checksum mismatch") { try copy.download(invalid, to: root.appendingPathComponent("bad")) }

        begin("cancellation and partial-file cleanup")
        let cancelled = FileCopies(permit: permit) { _, _, _ in (reply, data) }
        cancelled.progress = { _ in permit.retire() }
        try requireFailure("File permission ended") { try cancelled.download(item, to: root.appendingPathComponent("late")) }
        let empty = PoolEntry(Id: 2, Name: "empty", Directory: false, Size: 0, Hash: WireCrypto.digest(Data()))
        try requireFailure("File permission ended") { try cancelled.download(empty, to: root.appendingPathComponent("empty")) }
        guard try fm.contentsOfDirectory(atPath: root.path) == ["one"] else { throw WireError("Unexpected download residue") }

        begin("temporary path alias and strict download traversal")
        let actual = root.appendingPathComponent("physical", isDirectory: true)
        let alias = root.appendingPathComponent("alias", isDirectory: false)
        guard mkdir(actual.path, 0o700) == 0,
              symlink(actual.path, alias.path) == 0 else {
            throw WireError("Cannot prepare temporary alias fixture")
        }
        let physical = try physicalDirectory(alias)
        let filename = "alias-test"
        let aliasCopy = FileCopies(permit: TransferPermit { true }) { op, _, _ in
            guard op == "read" else { throw WireError("Unexpected alias test request") }
            return (reply, data)
        }
        do {
            try aliasCopy.download(item, to: alias.appendingPathComponent(filename))
            throw WireError("Download accepted a symlinked directory")
        } catch let error as POSIXError where error.code == .ENOTDIR || error.code == .ELOOP {}
        guard try fm.contentsOfDirectory(atPath: actual.path).isEmpty else { throw WireError("Unexpected file through alias") }
        let direct = physical.appendingPathComponent(filename)
        try aliasCopy.download(item, to: direct)
        guard try Data(contentsOf: actual.appendingPathComponent(filename)) == data else { throw WireError("Physical directory publication differs") }

        begin("retirement before rename")
        let shared = root.appendingPathComponent("shared")
        // Simulate permission loss while the final eligibility callback runs.
        // Use only this test's private directory, with no live account or Finder access.
        var latePermit: TransferPermit!
        var publishChecks = 0
        latePermit = TransferPermit(publicationEligible: {
            publishChecks += 1
            if publishChecks == 2 { latePermit.retire() }
            return true
        }, eligible: { true })
        let lateCopy = FileCopies(permit: latePermit) { _, _, _ in (reply, data) }
        let lateDestination = root.appendingPathComponent("retired-before-rename")
        try requireFailure("File permission ended") { try lateCopy.download(item, to: lateDestination) }
        latePermit = nil
        guard publishChecks == 2, !fm.fileExists(atPath: lateDestination.path) else { throw WireError("Retired publication succeeded") }

        // Change only the fixture directory's mode after staging, before the final rename.
        begin("directory permissions changing before rename")
        let changing = root.appendingPathComponent("changing")
        guard mkdir(changing.path, 0o700) == 0 else { throw WireError("Cannot prepare private folder") }
        let changeCopy = FileCopies(permit: TransferPermit { true }) { _, _, _ in
            guard chmod(changing.path, 0o770) == 0 else { throw WireError("Mode transition failed") }
            return (reply, data)
        }
        let final = changing.appendingPathComponent("final")
        try requireFailure("Destination permissions or staged file changed") { try changeCopy.download(item, to: final) }
        guard !fm.fileExists(atPath: final.path), chmod(changing.path, 0o700) == 0 else { throw WireError("Unsafe publication after mode change") }

        begin("staging file identity and destination permissions")
        let dirFD = open(root.path, O_RDONLY | O_DIRECTORY | O_CLOEXEC)
        guard dirFD >= 0 else { throw WireError("Cannot open test directory") }
        defer { close(dirFD) }
        let openFD = db_openat(dirFD,"identity-a",O_CREAT | O_EXCL | O_WRONLY | O_CLOEXEC,0o600)
        guard openFD >= 0 else { throw WireError("Cannot create identity fixture") }
        defer { close(openFD) }
        try data.write(to: root.appendingPathComponent("identity-b"), options: .withoutOverwriting)
        guard db_owns_partial(dirFD,"identity-a",openFD) != 0, db_owns_partial(dirFD,"identity-b",openFD) == 0 else {
            throw WireError("Staging identity check differs")
        }
        guard mkdir(shared.path, 0o700) == 0, chmod(shared.path, 0o770) == 0 else { throw WireError("Cannot prepare mode test") }
        let guarded = FileCopies(permit: TransferPermit { true }) { _, _, _ in (reply, data) }
        try requireFailure("Choose a local folder owned by this account with private write access and no additional ACL grants") {
            try guarded.download(empty, to: shared.appendingPathComponent("denied"))
        }
        guard try fm.contentsOfDirectory(atPath: shared.path).isEmpty else { throw WireError("Unexpected shared directory residue") }

        begin("upload fixture creation")
        let upload = root.appendingPathComponent("upload")
        let uploadBytes = Data(repeating: 37, count: 395_000)
        try uploadBytes.write(to: upload)
        func uploadTest(_ capability: Int?, badAck: Bool) throws {
            var offset = 0, largest = 0, committed = false, aborted = false
            func result(_ id: Int64, _ maxWrite: Int? = nil) throws -> FilesReply {
                var fields: [String:Any] = ["Id":id, "Used":0, "Reserved":0, "Limit":0, "Available":0, "Error":""]
                if let maxWrite { fields["MaxWrite"] = maxWrite }
                return try JSONDecoder().decode(FilesReply.self, from: JSONSerialization.data(withJSONObject: fields))
            }
            let sender = FileCopies(permit: TransferPermit { true }) { op, fields, bytes in
                switch op {
                case "begin": return (try result(1, capability), nil)
                case "write":
                    guard let bytes, !bytes.isEmpty, bytes.count <= uploadBytes.count - offset,
                          fields["Offset"] as? Int64 == Int64(offset),
                          bytes == uploadBytes.subdata(in: offset..<(offset + bytes.count)) else { throw WireError("Upload block differs") }
                    offset += bytes.count
                    largest = max(largest, bytes.count)
                    return (try result(Int64(badAck ? 0 : offset)), nil)
                case "commit":
                    guard (fields["Hash"] as? String)?.uppercased() == WireCrypto.digest(uploadBytes) else { throw WireError("Upload hash differs") }
                    committed = true
                case "abort": aborted = true
                default: throw WireError("Unexpected upload operation")
                }
                return (reply, nil)
            }
            if badAck {
                try requireFailure("Incorrect upload acknowledgment") { try sender.upload(upload, parent: 1) }
                guard aborted, !committed else { throw WireError("Bad upload acknowledgment was accepted") }
            } else {
                try sender.upload(upload, parent: 1)
                let expected = capability == 393_216 ? 393_216 : 49_152
                guard committed, !aborted, offset == uploadBytes.count, largest == expected else { throw WireError("Upload negotiation differs") }
            }
        }
        begin("upload block negotiation")
        try uploadTest(nil, badAck: false)
        try uploadTest(393_216, badAck: false)
        try uploadTest(524_288, badAck: false)
        begin("incorrect upload acknowledgment")
        try uploadTest(393_216, badAck: true)
    }
}
