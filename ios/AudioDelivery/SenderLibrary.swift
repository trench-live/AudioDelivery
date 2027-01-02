import Foundation
import Security
import CryptoKit

struct SavedReceiver: Identifiable, Equatable {
    let id: String
    let receiverID: String?
    let name: String
    let originalName: String
    let host: String
}

struct ReceiverPair: Codable {
    var name: String
    var host: String
    let link: String
    let secret: Data
    var receiverID: String? = nil

    var key: SymmetricKey { SymmetricKey(data: secret) }
    func summary(label: String? = nil) -> SavedReceiver {
        SavedReceiver(id: link, receiverID: receiverID, name: label ?? DeviceNames.alias(link) ?? name,
                      originalName: name, host: host)
    }
}

/// Keep selection and all outgoing pairings in the original Keychain item.
/// An update from 0.1/0.2 works without asking the receiver for a new code.
struct SenderLibrary: Codable {
    private(set) var pairs: [ReceiverPair] = []
    private(set) var selected: String?
    var active: ReceiverPair? { pairs.first { $0.link == selected } }

    var summaries: [SavedReceiver] {
        let labels = DeviceNames.labels(pairs.map { ($0.link, $0.name) })
        return pairs.map { $0.summary(label: labels[$0.link]) }
    }

    mutating func select(_ link: String) throws {
        guard pairs.contains(where: { $0.link == link }) else {
            throw DeliveryError("Приёмник уже удалён.")
        }
        selected = link
    }

    mutating func remove(_ link: String) {
        pairs.removeAll { $0.link == link }
        if selected == link { selected = pairs.first?.link }
    }

    mutating func remember(_ pair: ReceiverPair) {
        if let index = pairs.firstIndex(where: { $0.link == pair.link ||
            (pair.receiverID != nil && $0.receiverID == pair.receiverID) }) {
            pairs[index] = pair
        } else {
            pairs.append(pair)
        }
        selected = pair.link
    }

    static func decode(_ data: Data) throws -> Self {
        let decoder = JSONDecoder()
        var book = Self()
        if let saved = try? decoder.decode(Self.self, from: data) {
            book = saved
        } else if let legacy = try? decoder.decode(ReceiverPair.self, from: data) {
            book.remember(legacy)
        } else {
            throw DeliveryError("Не удалось прочитать список приёмников.")
        }
        guard book.pairs.allSatisfy({ validID($0.link) && $0.secret.count == 32 &&
                  ($0.receiverID.map(validID) ?? true) }),
              Set(book.pairs.map(\.link)).count == book.pairs.count,
              book.pairs.isEmpty || book.active != nil else {
            throw DeliveryError("Данные приёмников повреждены.")
        }
        return book
    }

    private static var query: [String: Any] {
        [kSecClass as String: kSecClassGenericPassword,
         kSecAttrService as String: "local.audiodelivery.receiver",
         kSecAttrAccount as String: "paired"]
    }

    static func load() throws -> Self {
        var attributes = query
        attributes[kSecReturnData as String] = true
        var item: CFTypeRef?
        let status = SecItemCopyMatching(attributes as CFDictionary, &item)
        if status == errSecItemNotFound { return Self() }
        guard status == errSecSuccess, let bytes = item as? Data else {
            throw DeliveryError("Не удалось прочитать сопряжение в связке ключей.")
        }
        return try decode(bytes)
    }

    func save() throws {
        if pairs.isEmpty { try Self.forget(); return }
        let attributes: [String: Any] = [
            kSecValueData as String: try JSONEncoder().encode(self),
            kSecAttrAccessible as String: kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        ]
        var status = SecItemUpdate(Self.query as CFDictionary, attributes as CFDictionary)
        if status == errSecItemNotFound {
            let item = Self.query.merging(attributes) { _, new in new }
            status = SecItemAdd(item as CFDictionary, nil)
        }
        guard status == errSecSuccess else {
            throw DeliveryError("Не удалось сохранить сопряжение в связке ключей.")
        }
    }

    private static func forget() throws {
        let status = SecItemDelete(query as CFDictionary)
        guard status == errSecSuccess || status == errSecItemNotFound else {
            throw DeliveryError("Не удалось удалить сопряжение.")
        }
    }
}
