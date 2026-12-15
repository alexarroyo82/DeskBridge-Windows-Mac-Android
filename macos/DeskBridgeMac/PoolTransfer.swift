import Foundation
import Darwin
import CryptoKit

struct PoolEntry: Decodable {
    let Id: Int64, Name: String, Directory: Bool, Size: Int64, Hash: String
}
struct FilesReply: Decodable {
    let Id: Int64, Used: Int64, Reserved: Int64, Limit: Int64, Available: Int64, Items: [PoolEntry]?, Error: String
    let MaxWrite: Int?
    var uploadBlockSize: Int { MaxWrite == 393_216 ? 393_216 : 49_152 }
}

// Each authenticated file window owns one permit. Retiring it is permanent,
// including for work already queued by Finder. Never wait for AppKit under lock.
final class TransferPermit {
    private let lock = NSLock()
    private let eligible: () -> Bool
    private let publicationEligible: () -> Bool
    private var retired = false

    init(publicationEligible: @escaping () -> Bool = { true }, eligible: @escaping () -> Bool) {
        self.publicationEligible = publicationEligible
        self.eligible = eligible
    }

    func retire() {
        lock.lock(); defer { lock.unlock() }
        retired = true
    }

    func check() throws { try withPermission(eligible()) {} }

    func perform<T>(_ publication: () throws -> T) throws -> T {
        try withPermission(eligible() && publicationEligible(), publication)
    }

    private func withPermission<T>(_ available: Bool, _ operation: () throws -> T) throws -> T {
        lock.lock(); defer { lock.unlock() }
        if !available { retired = true }
        guard !retired else { throw WireError("File permission ended") }
        return try operation()
    }
}

// The transfer worker waits on its own connection. Input and AppKit never wait here.
final class FilesPeer {
    let permit: TransferPermit
    private let wire = WireConnection(fileOnly: true)
    private let condition = NSCondition()
    private var ready = false, ended = false
    private var expected = "", reply: Message?
    init(_ grant: (String, UInt16, String), eligible: @escaping () -> Bool, sessionLost: @escaping () -> Void) {
        permit = TransferPermit(publicationEligible: {
            if Thread.isMainThread { return eligible() }
            return DispatchQueue.main.sync { eligible() }
        }) {
            if MacSession.consoleUserReady { return true }
            DispatchQueue.main.async { sessionLost() }
            return false
        }
        wire.authenticated = { [weak self] in self?.update { $0.ready = true } }
        wire.disconnected = { [weak self] _ in self?.end() }
        wire.received = { [weak self] p in self?.update { state in
            if p.kind == "pool-reply", !state.expected.isEmpty, p.string("Id") == state.expected, state.reply == nil {
                state.reply = p
            } else { state.ended = true; state.permit.retire() }
        } }
        wire.connect(host: grant.0, port: grant.1, pairing: grant.2)
    }
    private func update(_ body: (FilesPeer) -> Void) {
        condition.lock(); body(self); condition.broadcast(); condition.unlock()
    }
    private func end() { permit.retire(); update { $0.ended = true } }
    func stop() { end(); wire.close() }
    func call(_ op: String, _ fields: [String:Any] = [:], _ bytes: Data? = nil) throws -> (FilesReply, Data?) {
        try permit.check()
        condition.lock(); defer { condition.unlock() }
        let deadline = Date().addingTimeInterval(30)
        func wait() throws {
            guard !ended, condition.wait(until: deadline), !ended else { ended = true; permit.retire(); wire.close(); throw WireError("Shared Files disconnected") }
        }
        while !ready { try wait() }
        guard !ended, expected.isEmpty else { throw WireError("File session unavailable") }
        expected = UUID().uuidString; defer { expected = ""; reply = nil }
        var request = fields; request["Op"] = op
        let data = try JSONSerialization.data(withJSONObject: request)
        var headers: [String:Any] = ["Id":expected, "Text":String(decoding:data,as:UTF8.self)]
        if let bytes { headers["Payload"] = bytes.base64EncodedString() }
        wire.send(Message("pool-query",headers))
        while reply == nil { try wait() }
        guard !ended, let message = reply else { throw WireError("File session retired") }
        let result = try JSONDecoder().decode(FilesReply.self,from:Data(message.string("Text").utf8))
        guard result.Error.isEmpty else { throw WireError(result.Error) }
        if let encoded = message.values["Payload"] as? String {
            guard encoded.utf8.count <= 65536, let payload = Data(base64Encoded:encoded) else { throw WireError("Invalid data block") }
            return (result,payload)
        }
        return (result,nil)
    }
}

private final class Descriptor {
    let fd: Int32
    init(_ f: Int32) throws { guard f >= 0 else { throw POSIXError(POSIXErrorCode(rawValue:errno) ?? .EIO) }; fd = f }
    deinit { Darwin.close(fd) }
    static func directory(_ url: URL) throws -> Descriptor {
        guard url.isFileURL, url.path.hasPrefix("/") else { throw WireError("A local absolute file URL is required") }
        var current = try Descriptor(open("/",O_RDONLY|O_DIRECTORY|O_CLOEXEC))
        for name in url.pathComponents where name != "/" {
            guard name != ".", name != "..", !name.utf8.contains(0), !name.contains("/") else {
                throw WireError("Invalid local directory component")
            }
            current = try withExtendedLifetime(current) {
                try Descriptor(db_openat(current.fd,name,O_RDONLY|O_DIRECTORY|O_CLOEXEC|O_NOFOLLOW,0))
            }
        }
        return current
    }
}

final class FileCopies {
    typealias Request = (String, [String:Any], Data?) throws -> (FilesReply, Data?)
    private let permit: TransferPermit
    private let request: Request
    var progress: (Int64)->Void = {_ in}
    private var total: Int64 = 0, last = Date.distantPast
    convenience init(_ peer: FilesPeer) { self.init(permit: peer.permit, request: peer.call) }
    init(permit: TransferPermit, request: @escaping Request) {
        self.permit = permit
        self.request = request
    }
    private func call(_ op: String, _ fields: [String:Any], _ bytes: Data? = nil) throws -> (FilesReply, Data?) {
        try request(op, fields, bytes)
    }
    private func advance(_ bytes: Int) { total += Int64(bytes); if Date().timeIntervalSince(last)>0.15 { last=Date(); progress(total) } }
    static func component(_ s: String) throws -> String {
        guard !s.isEmpty, s != ".", s != "..", !s.contains("/"), !s.contains(":"), !s.contains("\\"), !s.utf8.contains(0) else { throw WireError("Invalid file name") }
        return s
    }
    func upload(_ url: URL, parent: Int64) throws {
        try permit.check()
        let dir = try Descriptor.directory(url.deletingLastPathComponent())
        try upload(dir,url.lastPathComponent,parent)
    }
    private func upload(_ dir: Descriptor,_ raw: String,_ parent: Int64) throws {
        defer { withExtendedLifetime(dir) {} }
        try permit.check()
        let name = try Self.component(raw)
        let file = try Descriptor(db_openat(dir.fd,name,O_RDONLY|O_NOFOLLOW|O_CLOEXEC|O_NONBLOCK,0))
        defer { withExtendedLifetime(file) {} }
        var info=stat(); guard fstat(file.fd,&info)==0 else { throw WireError("Cannot inspect source") }
        if (info.st_mode & S_IFMT)==S_IFDIR {
            let id = try call("mkdir",["Parent":parent,"Name":name]).0.Id
            let duplicate=dup(file.fd); guard duplicate>=0 else { throw WireError("Cannot list folder") }
            guard let stream=fdopendir(duplicate) else { Darwin.close(duplicate); throw WireError("Cannot list folder") }
            defer { closedir(stream) }
            while true {
                errno=0; guard let next=readdir(stream) else { if errno != 0 { throw WireError("Incomplete folder enumeration") };break }
                var entry=next.pointee
                let child=withUnsafeBytes(of:&entry.d_name){ String(validatingUTF8:$0.baseAddress!.assumingMemoryBound(to:CChar.self)) }
                guard let child else {throw WireError("Unsupported filename encoding")}
                if child != "." && child != ".." { try upload(file,child,id) }
            }
            return
        }
        guard (info.st_mode & S_IFMT)==S_IFREG, info.st_nlink==1 else {throw WireError("Ordinary single-link files only")}
        let begin = try call("begin",["Parent":parent,"Name":name,"Size":info.st_size]).0
        let id = begin.Id
        var hash=SHA256(), offset:Int64=0
        let input=FileHandle(fileDescriptor:file.fd,closeOnDealloc:false)
        do {
            while true {
                try permit.check()
                guard let bytes=try input.read(upToCount:begin.uploadBlockSize), !bytes.isEmpty else { break }
                let nextOffset = offset + Int64(bytes.count)
                let acknowledged = try call("write",["Id":id,"Offset":offset],bytes).0.Id
                guard acknowledged == nextOffset else { throw WireError("Incorrect upload acknowledgment") }
                hash.update(data:bytes);offset=nextOffset;advance(bytes.count)
            }
            _=try call("commit",["Id":id,"Hash":hash.finalize().map{String(format:"%02x",$0)}.joined()])
        } catch { _=try? call("abort",["Id":id]);throw error }
    }
    func each(_ parent:Int64,_ apply:(PoolEntry)throws->Void)throws{
        var after:Int64=0
        while true {
            guard let items=try call("list",["Parent":parent,"Offset":after]).0.Items,items.count<=32 else{throw WireError("Invalid listing")}
            for i in items {guard i.Id>after else{throw WireError("Invalid cursor")};try apply(i);after=i.Id}
            if items.count<32{return}
        }
    }
    func download(_ item:PoolEntry,to url:URL)throws{
        try permit.check()
        let parent=try Descriptor.directory(url.deletingLastPathComponent());try download(item,parent,try Self.component(url.lastPathComponent))
    }
    private func download(_ item:PoolEntry,_ dir:Descriptor,_ name:String)throws{
        defer { withExtendedLifetime(dir) {} }
        try permit.check()
        guard db_private_download_directory(dir.fd) != 0 else {
            throw WireError("Choose a local folder owned by this account with private write access and no additional ACL grants")
        }
        if item.Directory {
            try permit.perform {
                guard mkdirat(dir.fd,name,0o700)==0 else {throw WireError("Folder already exists or cannot be created")}
            }
            let child=try Descriptor(db_openat(dir.fd,name,O_DIRECTORY|O_RDONLY|O_NOFOLLOW|O_CLOEXEC,0))
            try each(item.Id){entry in try download(entry,child,try Self.component(entry.Name))};return
        }
        guard item.Size>=0,item.Hash.count==64 else{throw WireError("Invalid metadata")}
        let temp=".deskbridge-"+UUID().uuidString+".partial"
        let f = try permit.perform {
            try Descriptor(db_openat(dir.fd,temp,O_CREAT|O_EXCL|O_NOFOLLOW|O_WRONLY|O_CLOEXEC,0o600))
        }
        defer { withExtendedLifetime(f) {} }
        defer {
            if db_private_download_directory(dir.fd) != 0, db_owns_partial(dir.fd,temp,f.fd) != 0 {
                unlinkat(dir.fd,temp,0)
            }
        }
        let out=FileHandle(fileDescriptor:f.fd,closeOnDealloc:false)
        var hash=SHA256(),offset:Int64=0
        while offset<item.Size {
            guard let data=try call("read",["Id":item.Id,"Offset":offset]).1,!data.isEmpty,Int64(data.count)<=item.Size-offset else{throw WireError("Incomplete download")}
            try permit.check()
            try out.write(contentsOf:data);hash.update(data:data);offset+=Int64(data.count);advance(data.count)
        }
        guard hash.finalize().map({String(format:"%02x",$0)}).joined().uppercased()==item.Hash.uppercased() else{throw WireError("Checksum mismatch")}
        try out.synchronize()
        try permit.perform {
            guard db_private_download_directory(dir.fd) != 0, db_owns_partial(dir.fd,temp,f.fd) != 0 else {
                throw WireError("Destination permissions or staged file changed")
            }
            guard renameatx_np(dir.fd,temp,dir.fd,name,UInt32(RENAME_EXCL))==0 else{throw WireError("Destination exists or publication failed")}
        }
    }
}
