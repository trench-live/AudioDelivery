import Foundation
import Security
import CryptoKit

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
    var replacing: String?

    init?(host: String, receiver: String, label: String, request: String,
          fields: [String], key: SecKey, now: TimeInterval) {
        guard let name = DeviceNames.decode(fields[3]),
              let pub = SecKeyCopyPublicKey(key),
              let representation = SecKeyCopyExternalRepresentation(pub, nil) else { return nil }
        // The inverse of DeliveryClient.encryptSecret: PKCS#1 RSAPublicKey (2048 bits, 65537).
        let der = representation as Data
        guard der.count == 270, der.starts(with: [0x30, 0x82, 0x01, 0x0a, 0x02, 0x82, 0x01, 0x01, 0]),
              der.suffix(5).elementsEqual([0x02, 0x03, 1, 0, 1]) else { return nil }
        let modulus = der.subdata(in: 9..<265).base64EncodedString()
        let nonce = randomKey(.bits128).base64EncodedString()
        let link = newLinkID()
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
    let announcedName: String?
    let expires: TimeInterval
    var approval: Data?
    var finished: Bool { approval != nil }
    var transcript: String { prefix + "|" + nonce }
}

/// All entry points and callbacks run on the receiver's serial network queue.
/// The sender's handshake and media ports may differ, so use the host and verify every tag.
final class ReceiverProtocol {
    var onPCM: ((String, Int, Data, PlaybackProgress) -> Void)?
    var onEnd: ((String) -> Void)?
    var onPairingChange: (() -> Void)?
    var onPairingError: ((String) -> Void)?
    private(set) var invite: ReceiverInvite?
    private let storage: ReceiverStorage
    private var directory: SourceDirectory?
    private var label: String { DeviceNames.encoded }
    private let keys = PairingKey()
    private var offer: PairingOffer?
    private var challenges: [String: SourceChallenge] = [:]
    private var sessions: [String: ReceivedStream] = [:]

    convenience init() { self.init(storage: KeychainReceiverStorage()) }

    init(storage: ReceiverStorage) { self.storage = storage }

    var receiverID: String? { directory?.receiverID }
    var streamStats: [String: StreamStats] { sessions.mapValues { $0.stats } }

    func namesChanged() {
        let current = label
        for session in sessions.values { session.names.update(current) }
    }

    func media(at time: TimeInterval) -> [String: RemoteTrack] {
        sessions.compactMapValues { $0.deck.current(at: time) }
    }

    func send(_ command: DeckCommand, to source: String, session: UUID, at time: TimeInterval) {
        sessions[source]?.deck.enqueue(command, session: session, at: time)
    }

    var sources: [ReceiverSource] {
        directory?.displaySources(active: Set(sessions.keys), storage: storage) ?? []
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
            guard let decoded = try? PropertyListDecoder().decode(SourceDirectory.self, from: bytes) else {
                throw DeliveryError("Не удалось прочитать данные сопряжения источников.")
            }
            try decoded.validate()
            saved = decoded
        } else {
            saved = SourceDirectory(receiverID: newLinkID(), pairs: [])
            try storage.saveDirectory(PropertyListEncoder().encode(saved))
        }
        directory = saved
        DeviceNames.useDefault(for: saved.receiverID)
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
            challenges[pending.id] = nil
            offer = nil
            invite = nil
        }
    }

    private func end(_ id: String) {
        if sessions.removeValue(forKey: id) != nil { onEnd?(id) }
    }

    func decide(id: String, allow: Bool, replacing: String? = nil, now: TimeInterval) throws {
        expireOffer(now)
        guard let invite, invite.id == id, let sender = offer?.source, let directory else { return }
        if allow {
            if let replacing {
                guard invite.replacements.contains(where: { $0.id == replacing }) else {
                    throw DeliveryError("Выберите отключённый источник из списка.")
                }
                _ = try directory.replacementIndex(replacing, for: sender, active: Set(sessions.keys))
            }
            // Keep the offer in memory until the sender proves it is still here.
            offer?.approved = true
            offer?.replacing = replacing
            offer?.expires = now + 10
        } else {
            offer = nil
        }
        self.invite = nil
    }

    private func commit(_ sender: PairedSource, replacing: String?) throws {
        guard var updated = directory else { throw DeliveryError("Список источников недоступен.") }
        if let replacing {
            let index = try updated.replacementIndex(replacing, for: sender, active: Set(sessions.keys))
            updated.pairs[index] = sender
        } else {
            updated.pairs.insert(sender, at: 0)
        }
        try updated.validate()
        try storage.saveDirectory(PropertyListEncoder().encode(updated))
        directory = updated
        if let replacing {
            storage.setVolume(sender.id, storage.volume(replacing))
            storage.setVolume(replacing, nil)
            DeviceNames.retire(replacing, replacingWith: sender.id)
            challenges[replacing] = nil
        }
        offer = nil
        onPairingChange?()
    }

    func move(_ change: SourceMove) throws {
        guard var updated = directory, let pairs = change.applying(to: updated.pairs) else { return }
        updated.pairs = pairs
        try storage.saveDirectory(PropertyListEncoder().encode(updated))
        directory = updated
    }

    func forget(id: String) throws {
        guard var updated = directory, let index = updated.pairs.firstIndex(where: { $0.id == id }) else { return }
        let source = updated.pairs.remove(at: index)
        try storage.saveDirectory(PropertyListEncoder().encode(updated))
        directory = updated
        storage.setVolume(source.id, nil)
        DeviceNames.retire(source.id)
        if offer?.id == id || offer?.replacing == id {
            if let pending = offer { challenges[pending.id] = nil }
            offer = nil
            invite = nil
        }
        challenges[id] = nil
        end(id)
    }

    func setVolume(id: String, percent: Int) throws {
        guard directory?.pairs.contains(where: { $0.id == id }) == true else { return }
        storage.setVolume(id, min(100, max(0, percent)))
    }

    private func learnName(_ name: String, for id: String) {
        guard var updated = directory, let index = updated.pairs.firstIndex(where: { $0.id == id }),
              updated.pairs[index].name != name else { return }
        updated.pairs[index] = PairedSource(id: id, name: name, secret: updated.pairs[index].secret)
        do {
            try storage.saveDirectory(PropertyListEncoder().encode(updated))
            directory = updated
            onPairingChange?()
        } catch {
            // A cosmetic update can wait for the next connection. Don't stop playback.
            onPairingError?("Не удалось сохранить новое имя устройства.")
        }
    }

    func handle(_ packet: Data, host: String, now: TimeInterval, reply: (Data) -> Void) {
        if packet.count == 992 || packet.count == 1016 || (packet.count == 21 && packet.first == 80) {
            for (id, session) in sessions where session.host == host && now - session.lastSeen <= 10 {
                if session.accept(packet, now: now, reply: reply, deliver: { number, pcm in
                    self.onPCM?(id, number, pcm, session.progress)
                }) {
                    session.deck.flush(at: now, reply: reply)
                    if let update = session.names.packet(at: now) { reply(update) }
                    return
                }
            }
            return
        }
        if packet.starts(with: MediaChannel.Kind.sourceName.rawValue.utf8) {
            for (id, session) in sessions where session.host == host && now - session.lastSeen <= 10 {
                if let name = session.names.read(packet) {
                    learnName(name, for: id)
                    return
                }
            }
            return
        }
        if packet.starts(with: MediaChannel.Kind.info.rawValue.utf8) {
            for session in sessions.values where session.host == host && now - session.lastSeen <= 10 {
                if session.deck.accept(packet, at: now) { return }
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
                guard var request = pending.open(fields[2], now: now) else { return }
                request.replacements = stored.replacements(for: request.name, active: Set(sessions.keys), storage: storage)
                offer = pending
                invite = request
            }
            if pending.opened == fields[2], let wait = pending.wait { reply(wait) }
        case "H", "F":
            guard fields.count == 6 else { return }
            let pending = offer.flatMap { $0.approved && $0.id == fields[1] && $0.host == host ? $0 : nil }
            if pending != nil && (fields[0] == "H" ? fields[3] : fields[4]) != "pair" { return }
            guard let sender = pending?.source ?? stored.pairs.first(where: { $0.id == fields[1] }),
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
                    var announced: String?
                    if fields[4].hasPrefix(NameHandshake.marker) {
                        guard let name = DeviceNames.decode(String(fields[4].dropFirst(NameHandshake.marker.count)))
                        else { return }
                        announced = name
                    }
                    let nonce = randomKey(.bits128).base64EncodedString()
                    let finish = ["F", id, fields[2], nonce, fields[3]].joined(separator: "|")
                    challenge = SourceChallenge(host: host, prefix: prefix, nonce: nonce, finish: finish,
                                                announcedName: announced, expires: now + 5)
                    challenges[id] = challenge
                }
                let body = "C|" + challenge.transcript
                reply(Data((body + "|" + mac(sender.key, body).base64EncodedString()).utf8))
            } else {
                guard let challenge = challenges[id], challenge.expires > now, challenge.host == host,
                      challenge.finish == fields.prefix(5).joined(separator: "|") else { return }
                if let pending {
                    do { try commit(sender, replacing: pending.replacing) }
                    catch {
                        challenges[id] = nil
                        offer = nil
                        onPairingError?(error.localizedDescription)
                        return
                    }
                }
                let advertised = label
                if fields[4] == "play" {
                    if challenge.finished {
                        guard sessions[id]?.transcript == challenge.transcript else { return }
                    } else {
                        end(id)
                        sessions[id] = ReceivedStream(host: host, key: sender.key, transcript: challenge.transcript,
                                                      now: now, advertised: advertised)
                    }
                }
                if let approval = challenge.approval { reply(approval); return }
                let response: String
                if let name = challenge.announcedName {
                    learnName(name, for: id)
                    response = NameHandshake.reply(key: sender.key, transcript: challenge.transcript, label: advertised)
                } else {
                    response = "OK|" + mac(sender.key, "OK|" + challenge.transcript).base64EncodedString()
                }
                let approval = Data(response.utf8)
                challenges[id]?.approval = approval
                reply(approval)
            }
        default: break
        }
    }
}
