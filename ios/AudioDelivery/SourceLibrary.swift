import Foundation
import Security
import CryptoKit

struct ReceiverSource: Identifiable, Equatable {
    let id: String
    let name: String
    let volume: Int
    let connected: Bool
}

struct ReceiverInvite: Identifiable, Equatable {
    let id: String
    let name: String
    let code: String
    var replacements: [ReceiverSource] = []
}

func newLinkID() -> String {
    UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased()
}

struct PairedSource: Codable, Identifiable {
    let id: String
    let name: String
    let secret: Data
    var key: SymmetricKey { SymmetricKey(data: secret) }
}

struct SourceDirectory: Codable {
    let receiverID: String
    var pairs: [PairedSource]
}

/// Apply the same move to the displayed cards and the latest saved pairings.
/// A new pairing can arrive during a drag, so never overwrite the directory
/// with a snapshot of the view or use stale row numbers.
struct SourceMove {
    let ids: [String]
    let before: String?

    func applying<T: Identifiable>(to items: [T]) -> [T]? where T.ID == String {
        let moving = Set(ids)
        guard !moving.isEmpty, moving.count == ids.count else { return nil }
        let byID = Dictionary(uniqueKeysWithValues: items.map { ($0.id, $0) })
        let selected = ids.compactMap { byID[$0] }
        guard selected.count == ids.count else { return nil }
        var result = items.filter { !moving.contains($0.id) }
        if let before {
            guard let index = result.firstIndex(where: { $0.id == before }) else { return nil }
            result.insert(contentsOf: selected, at: index)
        } else {
            result.append(contentsOf: selected)
        }
        return result.map(\.id) == items.map(\.id) ? nil : result
    }
}

protocol ReceiverStorage {
    func loadDirectory() throws -> Data?
    func saveDirectory(_ data: Data) throws
    func volume(_ id: String) -> Int
    func setVolume(_ id: String, _ value: Int?)
}

/// One atomic record. This service is separate from the outgoing pairing in DeliveryClient.
struct KeychainReceiverStorage: ReceiverStorage {
    private static var query: [String: Any] {
        [kSecClass as String: kSecClassGenericPassword,
         kSecAttrService as String: "local.audiodelivery.incoming",
         kSecAttrAccount as String: "sources"]
    }

    func loadDirectory() throws -> Data? {
        var attributes = Self.query
        attributes[kSecReturnData as String] = true
        var item: CFTypeRef?
        let status = SecItemCopyMatching(attributes as CFDictionary, &item)
        if status == errSecItemNotFound { return nil }
        guard status == errSecSuccess, let bytes = item as? Data else {
            throw DeliveryError("Не удалось прочитать список источников. Разблокируйте iPhone и повторите попытку.")
        }
        return bytes
    }

    func saveDirectory(_ data: Data) throws {
        let attributes: [String: Any] = [
            kSecValueData as String: data,
            kSecAttrAccessible as String: kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        ]
        var status = SecItemUpdate(Self.query as CFDictionary, attributes as CFDictionary)
        if status == errSecItemNotFound {
            let item = Self.query.merging(attributes) { _, value in value }
            status = SecItemAdd(item as CFDictionary, nil)
        }
        guard status == errSecSuccess else {
            throw DeliveryError("Не удалось сохранить список источников в связке ключей.")
        }
    }

    // Keep frequent slider changes off the Keychain.
    func volume(_ id: String) -> Int {
        let value = UserDefaults.standard.object(forKey: "incoming.volume." + id) as? Int ?? 100
        return min(100, max(0, value))
    }

    func setVolume(_ id: String, _ value: Int?) {
        UserDefaults.standard.set(value, forKey: "incoming.volume." + id)
    }
}

extension SourceDirectory {
    func validate() throws {
        guard validID(receiverID), pairs.allSatisfy({ validID($0.id) && $0.secret.count == 32 }),
              Set(pairs.map(\.id)).count == pairs.count else {
            throw DeliveryError("Не удалось прочитать данные сопряжения источников.")
        }
    }

    /// The name guides the choice in the confirmation dialog, never the deletion.
    /// Check the exact selected link again just before saving the new one.
    func replacementIndex(_ id: String, for source: PairedSource, active: Set<String>) throws -> Int {
        guard !active.contains(id),
              let index = pairs.firstIndex(where: { $0.id == id && $0.name == source.name }) else {
            throw DeliveryError("Источник уже подключён или удалён. Повторите сопряжение.")
        }
        return index
    }

    func displaySources(active: Set<String>, storage: ReceiverStorage) -> [ReceiverSource] {
        let counts = Dictionary(grouping: pairs, by: \.name)
        return pairs.map { source in
            let duplicate = (counts[source.name]?.count ?? 0) > 1
            let label = duplicate ? source.name + " · " + source.id.prefix(6).uppercased() : source.name
            return ReceiverSource(id: source.id, name: label, volume: storage.volume(source.id),
                                  connected: active.contains(source.id))
        }
    }

    func replacements(for name: String, active: Set<String>, storage: ReceiverStorage) -> [ReceiverSource] {
        let eligible = Set(pairs.filter { $0.name == name }.map(\.id))
        return displaySources(active: active, storage: storage).filter { eligible.contains($0.id) && !$0.connected }
    }
}
