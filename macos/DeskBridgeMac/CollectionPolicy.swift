import Foundation

enum CollectionPolicy {
    static let maximum = 20
    // A lower new admission limit never discards an older active batch.
    static func limit(_ value: Any?, slots: Int) throws -> Int {
        guard (0...maximum).contains(slots) else { throw WireError("Too many screenshots") }
        guard let value else { return 15 }
        guard let n = value as? Int, (1...maximum).contains(n) else { throw WireError("Invalid collection limit") }
        return n
    }
    static func canQueue(_ bytes: Int, collection: Bool, pending: [Int]) -> Bool {
        // Keep the pre-expansion upper bound of 16 x 32 MiB across all producers.
        (0...(32*1024*1024)).contains(bytes) && pending.count < (collection ? maximum : 16)
            && pending.reduce(bytes, +) <= 512*1024*1024
    }
    static func selfTest() throws {
        let largest = 32*1024*1024
        guard canQueue(1024, collection: true, pending: Array(repeating: 1024, count: 19)),
              !canQueue(1, collection: true, pending: Array(repeating: largest, count: 16)),
              !canQueue(1, collection: true, pending: Array(repeating: 1024, count: 20)),
              !canQueue(1, collection: false, pending: Array(repeating: 1024, count: 16))
        else { throw WireError("Image queue bound tests failed") }
        guard try limit(nil, slots: 15) == 15, try limit(20, slots: 20) == 20,
              try limit(1, slots: 20) == 1, (try? limit(20, slots: 21)) == nil,
              (try? limit(0, slots: 0)) == nil, (try? limit(21, slots: 0)) == nil
        else { throw WireError("Collection limit tests failed") }
    }
}
