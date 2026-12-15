import Foundation
import CryptoKit
import Security

enum Secrets {
    static func load(_ account: String) -> Data? {
        let query: [String: Any] = [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: "DeskBridgeMac2", kSecAttrAccount as String: account, kSecReturnData as String: true, kSecMatchLimit as String: kSecMatchLimitOne]
        var item: CFTypeRef?; guard SecItemCopyMatching(query as CFDictionary, &item) == errSecSuccess else { return nil }; return item as? Data
    }
    static func save(_ account: String, _ data: Data) throws {
        let key: [String: Any] = [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: "DeskBridgeMac2", kSecAttrAccount as String: account]
        let result = SecItemUpdate(key as CFDictionary, [kSecValueData as String: data] as CFDictionary)
        if result == errSecItemNotFound { var insert = key; insert[kSecValueData as String] = data; insert[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
            guard SecItemAdd(insert as CFDictionary, nil) == errSecSuccess else { throw WireError("Keychain save failed") }
        } else if result != errSecSuccess { throw WireError("Keychain update failed") }
    }
}

final class ClientStore {
    let folder: URL
    private let key: SymmetricKey
    private var owned = [String: Int]()
    init() throws {
        folder = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("DeskBridgeMac2", isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        let data: Data
        if let saved = Secrets.load("cache-key") { data = saved } else { data = try WireCrypto.random(32); try Secrets.save("cache-key", data) }
        guard data.count == 32 else { throw WireError("Invalid protected cache key") }; key = SymmetricKey(data: data)
        if let index = try? load("owned-index") { owned = (try? JSONSerialization.jsonObject(with: index)) as? [String: Int] ?? [:] }
    }
    private func path(_ name: String) throws -> URL {
        guard name == "owned-index" || name == "receipts" || UUID(uuidString: name) != nil else { throw WireError("Invalid cache identifier") }
        return folder.appendingPathComponent(name.lowercased() + ".encrypted")
    }
    func save(_ name: String, _ data: Data) throws {
        let sealed = try AES.GCM.seal(data, using: key); guard let bytes = sealed.combined else { throw WireError("Cache encryption failed") }
        try bytes.write(to: path(name), options: .atomic)
    }
    func load(_ name: String) throws -> Data { try AES.GCM.open(AES.GCM.SealedBox(combined: Data(contentsOf: path(name))), using: key) }
    func image(_ id: String) -> Data? { guard UUID(uuidString: id) != nil else { return nil }; return try? load(id) }
    func saveImage(_ id: String, _ data: Data) throws {
        guard data.count <= 32 * 1024 * 1024, owned.filter({ $0.key != id }).values.reduce(0, +) + data.count <= 512 * 1024 * 1024 else { throw WireError("Bounded image cache full; existing images retained") }
        owned[id] = data.count; try save("owned-index", JSONSerialization.data(withJSONObject: owned)); try save(id, data)
    }
    func retain(_ identifiers: Set<String>) {
        // Only exact IDs in our protected ownership index may be removed.
        for id in Array(owned.keys) where !identifiers.contains(id) { if let file = try? path(id) { try? FileManager.default.removeItem(at: file) }; owned.removeValue(forKey: id) }
        if let data = try? JSONSerialization.data(withJSONObject: owned) { try? save("owned-index", data) }
    }
}
