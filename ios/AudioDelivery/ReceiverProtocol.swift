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
}

private func newLinkID() -> String {
    UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased()
}

private struct PairedSource: Codable {
    let id: String
    let name: String
    let secret: Data
    var key: SymmetricKey { SymmetricKey(data: secret) }
}

private struct SourceDirectory: Codable {
    let receiverID: String
    var pairs: [PairedSource]
}

protocol ReceiverStorage {
    func loadDirectory() throws -> Data?
    func saveDirectory(_ data: Data) throws
    func volume(_ id: String) -> Int
    func setVolume(_ id: String, _ value: Int?)
}

/// One atomic record. This service is separate from the outgoing pairing in DeliveryClient.
private struct KeychainReceiverStorage: ReceiverStorage {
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

/// A fresh ephemeral key for each JOIN. Generate it away from audio packets already in flight.
private final class PairingKey {
    private let lock = NSLock()
    private var generating = false
    private var next: SecKey?

    func prepare() {
        lock.lock()
        defer { lock.unlock() }
        guard !generating, next == nil else { return }
        generating = true
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let settings: [String: Any] = [kSecAttrKeyType as String: kSecAttrKeyTypeRSA,
                                           kSecAttrKeySizeInBits as String: 2048]
            let key = SecKeyCreateRandomKey(settings as CFDictionary, nil)
            guard let self = self else { return }
            self.lock.lock()
            self.next = key
            self.generating = false
            self.lock.unlock()
        }
    }

    func take() -> SecKey? {
        lock.lock()
        defer { lock.unlock() }
        let key = next
        next = nil
        return key
    }
}

private struct PairingOffer {
    let host: String
    let id: String
    let name: String
    let commitment: String
    let request: String
    let text: String
    let key: SecKey
    var expires: TimeInterval
    var source: PairedSource?
    var opened: String?
    var wait: Data?
    var approved = false

    init?(host: String, receiver: String, label: String, request: String,
          fields: [String], key: SecKey, now: TimeInterval) {
        guard let bytes = Data(base64Encoded: fields[3]), (1...120).contains(bytes.count),
              let decoded = String(data: bytes, encoding: .utf8),
              let pub = SecKeyCopyPublicKey(key),
              let representation = SecKeyCopyExternalRepresentation(pub, nil) else { return nil }
        // The inverse of DeliveryClient.encryptSecret: PKCS#1 RSAPublicKey (2048 bits, 65537).
        let der = representation as Data
        guard der.count == 270, der.starts(with: [0x30, 0x82, 0x01, 0x0a, 0x02, 0x82, 0x01, 0x01, 0]),
              der.suffix(5).elementsEqual([0x02, 0x03, 1, 0, 1]) else { return nil }
        let modulus = der.subdata(in: 9..<265).base64EncodedString()
        let nonce = randomKey(.bits128).base64EncodedString()
        let link = newLinkID()
        let name = decoded.components(separatedBy: .controlCharacters).joined().trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty else { return nil }
        self.host = host
        self.id = link
        self.request = request
        self.name = name
        self.key = key
        self.commitment = fields[2]
        self.text = ["KEY", receiver, label, link, fields[2], fields[3], nonce, modulus, "AQAB"].joined(separator: "|")
        self.expires = now + 6
    }

    mutating func open(_ ciphertext: String, now: TimeInterval) -> ReceiverInvite? {
        guard let bytes = Data(base64Encoded: ciphertext), bytes.count == 256,
              let clear = SecKeyCreateDecryptedData(key, .rsaEncryptionOAEPSHA1, bytes as CFData, nil) else { return nil }
        let secret = clear as Data
        guard secret.count == 32, Data(SHA256.hash(data: secret)).base64EncodedString() == commitment else { return nil }
        let sender = PairedSource(id: id, name: name, secret: secret)
        let value = mac(sender.key, "compare|" + text).prefix(4).reduce(UInt32(0)) { ($0 << 8) | UInt32($1) }
        source = sender
        opened = ciphertext
        wait = Data(("WAIT|" + mac(sender.key, "wait|" + text).base64EncodedString()).utf8)
        expires = now + 45
        return ReceiverInvite(id: id, name: name, code: String(format: "%06u", value % 1_000_000))
    }
}

private struct SourceChallenge {
    let host: String
    let prefix: String
    let nonce: String
    let finish: String
    let expires: TimeInterval
    var finished = false
    var transcript: String { prefix + "|" + nonce }
}

/// All entry points and callbacks run on the receiver's serial network queue.
/// The sender's handshake and media ports may differ, so use the host and verify every tag.
final class ReceiverProtocol {
    var onPCM: ((String, Int, Data) -> Void)?
    var onEnd: ((String) -> Void)?
    private(set) var invite: ReceiverInvite?
    private let storage: ReceiverStorage
    private var directory: SourceDirectory?
    private var label = ""
    private let keys = PairingKey()
    private var offer: PairingOffer?
    private var challenges: [String: SourceChallenge] = [:]
    private var sessions: [String: ReceivedStream] = [:]

    convenience init() { self.init(storage: KeychainReceiverStorage()) }

    init(storage: ReceiverStorage) { self.storage = storage }

    var receiverID: String? { directory?.receiverID }
    var streamStats: [String: StreamStats] { sessions.mapValues { $0.stats } }

    var sources: [ReceiverSource] {
        guard let pairs = directory?.pairs else { return [] }
        return pairs.map { source in
            let session = sessions[source.id]
            let duplicate = pairs.contains { $0.name == source.name && $0.id != source.id }
            let name = duplicate ? source.name + " · " + source.id.prefix(4).uppercased() : source.name
            return ReceiverSource(id: source.id, name: name, volume: storage.volume(source.id),
                                  connected: session != nil)
        }
    }

    func playing(at now: TimeInterval) -> Set<String> {
        Set(sessions.compactMap { id, session -> String? in
            guard let stamp = session.lastAudio, now - stamp < 1.5 else { return nil }
            return id
        })
    }

    func load() throws {
        let saved: SourceDirectory
        if let bytes = try storage.loadDirectory() {
            guard let decoded = try? PropertyListDecoder().decode(SourceDirectory.self, from: bytes),
                  validID(decoded.receiverID),
                  decoded.pairs.allSatisfy({ validID($0.id) && $0.secret.count == 32 }),
                  Set(decoded.pairs.map(\.id)).count == decoded.pairs.count else {
                throw DeliveryError("Не удалось прочитать данные сопряжения источников.")
            }
            saved = decoded
        } else {
            saved = SourceDirectory(receiverID: newLinkID(), pairs: [])
            try storage.saveDirectory(PropertyListEncoder().encode(saved))
        }
        directory = saved
        label = Data(("iPhone · " + saved.receiverID.prefix(4).uppercased()).utf8).base64EncodedString()
    }

    func reset() {
        offer = nil
        invite = nil
        challenges.removeAll()
        for id in Array(sessions.keys) { end(id) }
    }

    func tick(now: TimeInterval) {
        expireOffer(now)
        challenges = challenges.filter { $0.value.expires > now }
        for (id, session) in sessions where now - session.lastSeen > 10 { end(id) }
    }

    private func expireOffer(_ now: TimeInterval) {
        if let pending = offer, pending.expires <= now {
            offer = nil
            invite = nil
        }
    }

    private func end(_ id: String) {
        if sessions.removeValue(forKey: id) != nil { onEnd?(id) }
    }

    func decide(id: String, allow: Bool, now: TimeInterval) throws {
        expireOffer(now)
        guard invite?.id == id, let sender = offer?.source, var updated = directory else { return }
        if allow {
            updated.pairs.append(sender)
            try storage.saveDirectory(PropertyListEncoder().encode(updated))
            directory = updated
            // Handle an OPEN retry if WAIT was lost before the user tapped "Allow".
            offer?.approved = true
            offer?.expires = now + 5
        } else {
            offer = nil
        }
        invite = nil
    }

    func forget(id: String) throws {
        guard var updated = directory, let index = updated.pairs.firstIndex(where: { $0.id == id }) else { return }
        let source = updated.pairs.remove(at: index)
        try storage.saveDirectory(PropertyListEncoder().encode(updated))
        directory = updated
        storage.setVolume(source.id, nil)
        if offer?.id == id { offer = nil; invite = nil }
        challenges[id] = nil
        end(id)
    }

    func setVolume(id: String, percent: Int) throws {
        guard directory?.pairs.contains(where: { $0.id == id }) == true else { return }
        storage.setVolume(id, min(100, max(0, percent)))
    }

    func handle(_ packet: Data, host: String, now: TimeInterval, reply: (Data) -> Void) {
        if packet.count == 992 || packet.count == 1016 || (packet.count == 21 && packet.first == 80) {
            for (id, session) in sessions where session.host == host && now - session.lastSeen <= 10 {
                if session.accept(packet, now: now, reply: reply, deliver: { number, pcm in
                    self.onPCM?(id, number, pcm)
                }) { return }
            }
            return
        }
        guard let stored = directory, !packet.isEmpty, packet.count <= 768,
              let text = String(data: packet, encoding: .ascii) else { return }
        let fields = text.components(separatedBy: "|")
        expireOffer(now)
        switch fields[0] {
        case "NEAR":
            guard fields.count == 2, Data(base64Encoded: fields[1])?.count == 16 else { return }
            reply(Data("PC|\(fields[1])|\(stored.receiverID)|\(label)".utf8))
            keys.prepare()
        case "JOIN":
            guard fields.count == 4, fields[1] == stored.receiverID,
                  Data(base64Encoded: fields[2])?.count == 32 else { return }
            if offer?.approved == true && offer?.request != text { offer = nil }
            if offer == nil {
                // All senders retransmit JOIN until KEY arrives.
                guard let key = keys.take() else { keys.prepare(); return }
                offer = PairingOffer(host: host, receiver: stored.receiverID, label: label,
                                     request: text, fields: fields, key: key, now: now)
            }
            if let pending = offer, pending.host == host, pending.request == text {
                reply(Data(pending.text.utf8))
            }
        case "OPEN":
            guard fields.count == 3, var pending = offer, pending.host == host, pending.id == fields[1] else { return }
            if pending.opened == nil {
                guard let request = pending.open(fields[2], now: now) else { return }
                offer = pending
                invite = request
            }
            if pending.opened == fields[2], let wait = pending.wait { reply(wait) }
        case "H", "F":
            guard fields.count == 6, let sender = stored.pairs.first(where: { $0.id == fields[1] }),
                  authentic(fields[5], sender.key, fields.prefix(5).joined(separator: "|")) else { return }
            let id = sender.id
            if fields[0] == "H" {
                guard Data(base64Encoded: fields[2])?.count == 16,
                      fields[3] == "play" || fields[3] == "pair" else { return }
                let prefix = fields[1...4].joined(separator: "|")
                let challenge: SourceChallenge
                if let saved = challenges[id], saved.prefix == prefix, saved.host == host, saved.expires > now {
                    challenge = saved
                } else {
                    let nonce = randomKey(.bits128).base64EncodedString()
                    let finish = ["F", id, fields[2], nonce, fields[3]].joined(separator: "|")
                    challenge = SourceChallenge(host: host, prefix: prefix, nonce: nonce, finish: finish, expires: now + 5)
                    challenges[id] = challenge
                }
                let body = "C|" + challenge.transcript
                reply(Data((body + "|" + mac(sender.key, body).base64EncodedString()).utf8))
            } else {
                guard let challenge = challenges[id], challenge.expires > now, challenge.host == host,
                      challenge.finish == fields.prefix(5).joined(separator: "|") else { return }
                if fields[4] == "play" {
                    if challenge.finished {
                        guard sessions[id]?.transcript == challenge.transcript else { return }
                    } else {
                        end(id)
                        sessions[id] = ReceivedStream(host: host, key: sender.key, transcript: challenge.transcript, now: now)
                    }
                }
                challenges[id]?.finished = true
                let tag = mac(sender.key, "OK|" + challenge.transcript).base64EncodedString()
                reply(Data(("OK|" + tag).utf8))
            }
        default: break
        }
    }
}
