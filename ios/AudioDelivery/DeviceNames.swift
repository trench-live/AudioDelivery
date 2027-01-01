import Foundation
import CryptoKit

extension Notification.Name {
    static let deviceNamesChanged = Notification.Name("AudioDelivery.deviceNamesChanged")
}

/// Local aliases are presentation only. The protocol reads only the shared name.
enum DeviceNames {
#if os(macOS)
    // The command-line test executable must never touch a real pairing's preferences.
    static let testSuite = "AudioDeliveryTests." + UUID().uuidString
    private static let prefs = UserDefaults(suiteName: testSuite)!
#else
    private static let prefs = UserDefaults.standard
#endif
    private static let ownKey = "names.shared"
    private static let defaultKey = "names.default"
    private static func aliasKey(_ link: String) -> String { "names.local." + link }

    static var defaultName: String { prefs.string(forKey: defaultKey) ?? "iPhone" }
    static var own: String { prefs.string(forKey: ownKey) ?? defaultName }
    static var encoded: String { Data(own.utf8).base64EncodedString() }

    static func useDefault(for receiverID: String) {
        let name = "iPhone · " + receiverID.prefix(4).uppercased()
        if defaultName != name { save(name, key: defaultKey) }
    }

    static func valid(_ name: String) -> Bool {
        guard !name.isEmpty, name.utf8.count <= 120, name.unicodeScalars.count <= 32,
              name == name.trimmingCharacters(in: .whitespacesAndNewlines) else { return false }
        return safeText(name)
    }

    private static func safeText(_ name: String) -> Bool {
        !name.unicodeScalars.contains {
            switch $0.value {
            case 0...31, 127...159, 0x061C, 0x200E...0x200F, 0x2028...0x202E, 0x2066...0x2069: return true
            default: return false
            }
        }
    }

    // Older releases may advertise longer system model or computer names.
    static func decode(_ encoded: String) -> String? {
        guard encoded.utf8.count <= 160, let bytes = Data(base64Encoded: encoded),
              (1...120).contains(bytes.count), let value = String(data: bytes, encoding: .utf8),
              safeText(value), !value.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return nil }
        return value
    }

    private static func save(_ name: String, key: String) {
        let value = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard value.isEmpty || valid(value) else { return }
        let newValue = value.isEmpty ? nil : value
        guard prefs.string(forKey: key) != newValue else { return }
        prefs.set(newValue, forKey: key)
        NotificationCenter.default.post(name: .deviceNamesChanged, object: nil)
    }

    static func setOwn(_ name: String) { save(name, key: ownKey) }
    static func alias(_ link: String) -> String? { prefs.string(forKey: aliasKey(link)) }
    static func setAlias(_ name: String, for link: String) { save(name, key: aliasKey(link)) }

    /// Call only after a removal or an explicit replacement has been saved.
    static func retire(_ old: String, replacingWith new: String? = nil) {
        guard let value = alias(old), old != new else { return }
        if let new { prefs.set(value, forKey: aliasKey(new)) }
        prefs.removeObject(forKey: aliasKey(old))
    }

    static func labels(_ items: [(id: String, name: String)]) -> [String: String] {
        let names = items.map { ($0.id, alias($0.id) ?? $0.name) }
        let grouped = Dictionary(grouping: names, by: { $0.1 })
        return Dictionary(uniqueKeysWithValues: names.map { id, name in
            let suffix = (grouped[name]?.count ?? 0) > 1 ? " · " + id.prefix(6).uppercased() : ""
            return (id, name + suffix)
        })
    }
}

/// 0.5.2 echoes the fourth transcript field unchanged and replies with OK.
/// A capable peer authenticates its name with the full, fresh transcript.
enum NameHandshake {
    static let marker = "N1:"

    static func reply(key: SymmetricKey, transcript: String, label: String) -> String {
        let tag = mac(key, "OKN|" + transcript + "|" + label).base64EncodedString()
        return "OKN|" + label + "|" + tag
    }

    static func approvedName(_ fields: [String], key: SymmetricKey, transcript: String, previous: String) -> String? {
        if fields.count == 2, fields[0] == "OK", authentic(fields[1], key, "OK|" + transcript) { return previous }
        guard fields.count == 3, fields[0] == "OKN",
              authentic(fields[2], key, "OKN|" + transcript + "|" + fields[1]) else { return nil }
        return DeviceNames.decode(fields[1])
    }
}
