import Foundation
import CryptoKit

// macOS command-line test: no sockets, user preferences, Keychain entries or Apple account.
private final class MemoryStorage: ReceiverStorage {
    var directory: Data?
    var rejectWrite = false
    var levels: [String: Int] = [:]
    func loadDirectory() throws -> Data? { directory }
    func saveDirectory(_ data: Data) throws {
        if rejectWrite { throw DeliveryError("Simulated storage error") }
        directory = data
    }
    func volume(_ id: String) -> Int { levels[id] ?? 100 }
    func setVolume(_ id: String, _ value: Int?) { levels[id] = value }
}

private func signed(_ data: Data, _ key: SymmetricKey) -> Data {
    data + Data(HMAC<SHA256>.authenticationCode(for: data, using: key).prefix(16))
}

private func audio(_ number: Int, _ key: SymmetricKey) -> Data {
    var packet = Data("AD2P".utf8)
    packet.appendBigEndian(UInt64(number * 5))
    packet.appendBigEndian(UInt32(number))
    packet.append(Data(count: 960))
    return signed(packet, key)
}

private func parity(base: Int, stride: Int, key: SymmetricKey) -> Data {
    var packet = Data((stride == 4 ? "ADF2" : "ADF1").utf8)
    packet.appendBigEndian(UInt32(base))
    packet.append(Data(count: 992))
    for row in 0..<3 {
        let frame = audio(base + row * stride, key)
        for i in frame.indices { packet[i + 8] ^= frame[i] }
    }
    return signed(packet, key)
}

private func testRemoteDeck() {
    let root = SymmetricKey(data: Data((0..<32).map { UInt8($0) }))
    let deck = RemoteDeck(key: root, transcript: "media-test")
    let sender = MediaChannel(key: root, transcript: "media-test")
    // Independent Python cryptography fixtures used by the desktop and Android tests.
    let packet = Data(base64Encoded: "QURNNQAAAAEAAQIDBAUGBwgJCgsMDQ4PvwRmprEjwUZducgsJtzQkaPSQjod/TeZ2tnQjaHtUqcYueJ43A5VL6QtHqDGheDLw5F+Z8+DLJZhhiDHM+wqTsIXJWSf5rhi+vbzZM3Yd74=")!
    let request = Data(base64Encoded: "QURDNQAAAAEAAQIDBAUGBwgJCgsMDQ4PBGreEmvKBDI2XhmstCPX6/lk5iJ85RpHflxjli/ewLI=")!
    var changed = packet
    changed[30] ^= 1
    precondition(!deck.accept(changed, at: 1) && !deck.accept(request, at: 1))
    precondition(deck.accept(packet, at: 1) && !deck.accept(packet, at: 2))
    let current = deck.current(at: 2)!
    precondition(current.position(at: 2) == 13000 && current.info.artist == "Artist")
    precondition(current.info.title == "Тест | 🎧" && current.info.app == "Player")
    precondition(TrackInfo.parse(current.info.encoded) == current.info)
    precondition(TrackInfo.parse("1|99|0|0|||") == nil && TrackInfo.parse("1|1|0|0|*||") == nil)
    let seek = DeckCommand(track: 7, action: .seek, value: 34000)
    let reference = MediaChannel(key: root, transcript: "media-test")
    precondition(reference.open(request, as: .command) == seek.encoded)
    precondition(DeckCommand.parse("7|N|1") == nil && DeckCommand.parse("7|S|-1") == nil)
    deck.enqueue(seek, session: UUID(), at: 2)
    for bad in ["7|S|180001", "8|N|0", "7|P|0"] {
        deck.enqueue(DeckCommand.parse(bad)!, session: current.session, at: 2)
    }
    deck.flush(at: 2) { _ in fatalError("Unknown, stale or forbidden command") }
    let thumb = SeekPreview(target: 34000, at: 2)
    precondition(thumb.position(for: current, at: 3.5) == 35500)
    precondition(thumb.position(for: current, at: 5) == nil)
    let ack = RemoteTrack(session: current.session, info: TrackInfo.parse("7|33|34300|180000|||")!, received: 2.3)
    precondition(thumb.position(for: ack, at: 2.4) == nil)
    deck.enqueue(DeckCommand(track: 7, action: .seek, value: 500), session: current.session, at: 2)
    deck.enqueue(seek, session: current.session, at: 2)
    var commands: [Data] = []
    deck.flush(at: 2.4) { commands.append($0) }
    precondition(commands.count == 1 && sender.open(commands[0], as: .command) == seek.encoded)
    deck.flush(at: 2.41) { _ in fatalError("Too early to retry") }
    deck.flush(at: 2.46) { commands.append($0) }
    precondition(commands.count == 2 && commands[0] == commands[1])
    precondition(sender.open(commands[1], as: .command) == nil)
    deck.flush(at: 2.52) { _ in fatalError("Excess seek retries") }
    precondition(deck.current(at: 7) == nil)
    _ = sender.seal(current.info.encoded, as: .info)
    let update = sender.seal(current.info.encoded, as: .info)!
    precondition(deck.accept(update, at: 8))
    deck.enqueue(seek, session: current.session, at: 8)
    deck.flush(at: 8.01) { commands.append($0) }
    deck.enqueue(seek, session: current.session, at: 8.02)
    precondition(deck.accept(sender.seal(TrackInfo.clear, as: .info)!, at: 8.1))
    deck.flush(at: 8.2) { _ in fatalError("Sent command after revocation") }
    precondition(deck.current(at: 8.2) == nil)
    print("PASS: media interoperability, permissions, stale targets, seek, expiry, revocation")
}

private func testStream() {
    let root = SymmetricKey(data: Data((0..<32).map { UInt8($0) }))
    let key = SymmetricKey(data: mac(root, "mac|test"))
    let stream = ReceivedStream(host: "192.0.2.1", key: root, transcript: "test", now: 0)
    var frames: [Int: Data] = [:]
    var replies: [Data] = []
    @discardableResult
    func send(_ packet: Data, at time: TimeInterval = 1) -> Bool {
        replies.removeAll()
        return stream.accept(packet, now: time, reply: { replies.append($0) }, deliver: { n, pcm in
            precondition(frames[n] == nil && pcm.count == 960)
            frames[n] = pcm
        })
    }

    let probe = signed(Data([80, 0, 0, 0, 0]), key)
    precondition(send(probe))
    for type in [UInt8(81), 83, 82] {
        precondition(replies.contains(signed(Data([type, 0, 0, 0, 0]), key)))
    }
    precondition(!send(probe))
    var damaged = audio(0, key)
    damaged[123] ^= 1
    precondition(!send(damaged) && frames.isEmpty)
    precondition(send(audio(0, key)))
    precondition(replies == [signed(Data([75, 0, 0, 0, 0]), key)])
    precondition(!send(audio(0, key)))
    send(audio(2, key))
    send(parity(base: 0, stride: 1, key: key))
    precondition(!send(audio(1, key)))
    // Independent AES-CTR reference vector from Python cryptography, sequence 1.
    let expected = Data([62,223,94,155,225,175,225,156,202,50,192,4,171,208,70,28,
                         25,164,199,181,168,42,90,43,150,223,227,79,233,18,88,138])
    guard let recovered = frames[1] else { fatalError("Missing ADF1 repair") }
    precondition(Data(recovered.prefix(16)) + Data(recovered.suffix(16)) == expected)

    // Interleaved parity arrives first. Its third original later fills the gap.
    send(parity(base: 12, stride: 4, key: key))
    send(audio(12, key))
    precondition(replies.isEmpty)
    send(audio(20, key), at: 1.01)
    precondition(replies == [signed(Data([78, 0, 0, 0, 3, 0, 0, 0, 15]), key)])
    precondition(stream.stats.requested == 4)
    precondition(frames[16] != nil)
    precondition(stream.stats.recovered == 2 && stream.stats.received == frames.count)
    precondition(stream.stats.lastSignal != nil)
    stream.progress.advance(to: 21)
    send(audio(21, key), at: 1.06)
    precondition(replies.isEmpty && stream.stats.requested == 4)
    send(audio(150, key), at: 1.36)
    precondition(replies.isEmpty && stream.stats.maxGapMs == 300)
    precondition(stream.stats.senderGapMs == 645 && stream.stats.gapPackets == 128)
    precondition(!send(audio(19, key), at: 1.36))
    precondition(send(audio(149, key), at: 1.36))
    print("PASS: authenticated audio, probes, ACK, replay window, CTR vector, ADF1/ADF2 and NACK")
}

private struct TestSender {
    let host: String
    let secret = randomKey(.bits256)
    var key: SymmetricKey { SymmetricKey(data: secret) }
    var label: String { Data("Phone".utf8).base64EncodedString() }

    func request(_ receiver: ReceiverProtocol, _ text: String) -> String? {
        var response: String?
        receiver.handle(Data(text.utf8), host: host, now: 1) { response = String(data: $0, encoding: .ascii) }
        return response
    }

    func authenticated(_ body: String) -> String {
        body + "|" + mac(key, body).base64EncodedString()
    }

    func pair(_ receiver: ReceiverProtocol, allow: Bool = true, replacing: String? = nil,
              complete: Bool = true, candidates: Set<String>? = nil) throws -> String {
        let nonce = randomKey(.bits128).base64EncodedString()
        let near = request(receiver, "NEAR|" + nonce)!.components(separatedBy: "|")
        precondition(near.count == 4 && near[0] == "PC" && near[1] == nonce && validID(near[2]))
        let commitment = Data(SHA256.hash(data: secret)).base64EncodedString()
        let join = ["JOIN", near[2], commitment, label].joined(separator: "|")
        let deadline = ProcessInfo.processInfo.systemUptime + 5
        var answer: String?
        repeat {
            answer = request(receiver, join)
            if answer == nil { Thread.sleep(forTimeInterval: 0.02) }
        } while answer == nil && ProcessInfo.processInfo.systemUptime < deadline
        guard let offer = answer else { fatalError("No KEY") }
        let fields = offer.components(separatedBy: "|")
        precondition(fields.count == 9 && fields[0] == "KEY" && fields[1] == near[2] && fields[2] == near[3])
        precondition(fields[4] == commitment && fields[5] == label && validID(fields[3]))
        precondition(request(receiver, join) == offer)
        let cipher = try encryptSecret(secret, modulus: Data(base64Encoded: fields[7])!,
                                       exponent: Data(base64Encoded: fields[8])!)
        let link = fields[3]
        let open = "OPEN|" + link + "|" + cipher
        let wait = "WAIT|" + mac(key, "wait|" + offer).base64EncodedString()
        precondition(request(receiver, open) == wait && request(receiver, open) == wait)
        let digits = mac(key, "compare|" + offer).prefix(4).reduce(UInt32(0)) { ($0 << 8) | UInt32($1) }
        precondition(receiver.invite?.code == String(format: "%06u", digits % 1_000_000))
        let hello = authenticated(["H", link, nonce, "pair", label].joined(separator: "|"))
        precondition(request(receiver, hello) == nil)
        if let candidates {
            precondition(Set(receiver.invite!.replacements.map(\.id)) == candidates)
        }
        let before = receiver.sources
        try receiver.decide(id: link, allow: allow, replacing: replacing, now: 1)
        precondition(before == receiver.sources)
        precondition(receiver.invite == nil)
        if allow && complete {
            _ = connect(receiver, link: link, mode: "pair")
        } else if !allow {
            precondition(request(receiver, hello) == nil)
        }
        return link
    }

    func connect(_ receiver: ReceiverProtocol, link: String, mode: String,
                 shouldCommit: Bool = true) -> SymmetricKey {
        let nonce = randomKey(.bits128).base64EncodedString()
        let prefix = [link, nonce, mode, label].joined(separator: "|")
        let hello = authenticated("H|" + prefix)
        guard let challenge = request(receiver, hello) else { fatalError("No challenge") }
        precondition(request(receiver, hello) == challenge)
        let fields = challenge.components(separatedBy: "|")
        let transcript = prefix + "|" + fields[5]
        precondition(challenge == authenticated("C|" + transcript))
        let finish = authenticated(["F", link, nonce, fields[5], mode].joined(separator: "|"))
        let ok = "OK|" + mac(key, "OK|" + transcript).base64EncodedString()
        let expected = shouldCommit ? ok : nil
        precondition(request(receiver, finish) == expected && request(receiver, finish) == expected)
        return SymmetricKey(data: mac(key, "mac|" + transcript))
    }
}

private func testLiveNames() throws {
    let key = SymmetricKey(data: Data((0..<32).map { UInt8($0) }))
    let source = LiveNames(key: key, transcript: "media-test", sender: true, advertised: "")
    let receiver = LiveNames(key: key, transcript: "media-test", sender: false, advertised: "")
    // Same independent fixtures as Android and Windows.
    let up = Data(base64Encoded: "QUROMQAAAAEAAQIDBAUGBwgJCgsMDQ4PKpueC7Jy0H/q+5Qbf4ksmX7UapxpfdMvHgOeAhd9zgjjROr6kEgRijDSQWr7M+jK")!
    let down = Data(base64Encoded: "QUROMgAAAAEAAQIDBAUGBwgJCgsMDQ4PKpueC7Jy0H/q+5Qbf4ksmX7UapxpfdMvHgOeAhd9zgh3nfDpZO1gVGFMPh4QBSec")!
    precondition(source.read(up) == nil && receiver.read(down) == nil)
    precondition(source.read(down) == "Phone | 🎧" && receiver.read(up) == "Phone | 🎧")
    precondition(source.read(down) == nil && receiver.read(up) == nil)

    let storage = MemoryStorage()
    let rx = ReceiverProtocol(storage: storage)
    try rx.load()
    func connect() throws -> (String, AudioLink) {
        let sender = TestSender(host: "192.0.2.11")
        let link = try sender.pair(rx)
        let nonce = randomKey(.bits128).base64EncodedString()
        let prefix = [link, nonce, "play", "N1:" + sender.label].joined(separator: "|")
        let challenge = sender.request(rx, sender.authenticated("H|" + prefix))!
        let salt = challenge.components(separatedBy: "|")[5]
        let finish = sender.authenticated(["F", link, nonce, salt, "play"].joined(separator: "|"))
        precondition(sender.request(rx, finish)?.hasPrefix("OKN|") == true)
        let pair = ReceiverPair(name: "Speaker", host: sender.host, link: link, secret: sender.secret)
        return (link, AudioLink(pair: pair, transcript: prefix + "|" + salt, advertised: sender.label))
    }
    let (a, first) = try connect()
    let (b, second) = try connect()
    try rx.setVolume(id: a, percent: 42)
    DeviceNames.setAlias("Personal", for: a)
    rx.namesChanged()
    func send(_ packet: Data, at time: TimeInterval) -> Data? {
        var update: Data?
        rx.handle(packet, host: "192.0.2.11", now: time) {
            if $0.starts(with: "ADN2".utf8) { update = $0 }
        }
        return update
    }
    precondition(send(first.ping(at: 1), at: 1) == nil)
    first.names.update(Data("Old".utf8).base64EncodedString())
    let old = first.names.packet(at: 1)!
    first.names.update(Data("Телефон | 🎧".utf8).base64EncodedString())
    let latest = first.names.packet(at: 1.1)!
    var changed = latest
    changed[30] ^= 1
    _ = send(changed, at: 1.1)
    precondition(rx.sources.last?.originalName == "Phone")
    precondition(first.names.packet(at: 1.2) == nil)
    let retry = first.names.packet(at: 1.5)!
    precondition(retry == latest)
    var changes = 0
    rx.onPairingChange = { changes += 1 }
    for update in [retry, old, latest] { _ = send(update, at: 1.5) }
    precondition(changes == 1 && rx.sources.map(\.id) == [b, a])
    precondition(rx.sources.last?.name == "Personal" && rx.sources.first?.originalName == "Phone")
    precondition(rx.sources.last?.originalName == "Телефон | 🎧" && rx.sources.last?.volume == 42)
    precondition(first.names.packet(at: 2.2) == latest && first.names.packet(at: 4.3) == latest)
    precondition(first.names.packet(at: 8) == nil)
    DeviceNames.setOwn("Машина")
    rx.namesChanged()
    let x = send(first.ping(at: 2), at: 2)!
    let y = send(second.ping(at: 2), at: 2)!
    precondition(first.names.read(y) == nil && second.names.read(x) == nil)
    precondition(first.names.read(x) == "Машина" && second.names.read(y) == "Машина")
    DeviceNames.setOwn("")
    rx.namesChanged()
    let reset = send(first.ping(at: 2.1), at: 2.1)!
    precondition(first.names.read(reset) == DeviceNames.defaultName)
    let pcm = Data(count: 960)
    _ = send(try first.seal(pcm, at: 3), at: 3)
    _ = send(try second.seal(pcm, at: 3), at: 3)
    precondition(rx.playing(at: 3) == Set([a, b]))
    DeviceNames.setAlias("", for: a)
    let restored = ReceiverProtocol(storage: storage)
    try restored.load()
    precondition(restored.sources.last?.name == "Телефон | 🎧")
    print("PASS: live names in both directions, multiple sources, retries, ordering, aliases and audio")
}

private func testNames() throws {
    let store = MemoryStorage()
    let rx = ReceiverProtocol(storage: store)
    try rx.load()
    let own = "Машина 🚗"
    let alias = "Саша"
    let actual = "Новый телефон"
    let sender = TestSender(host: "192.0.2.12")
    let link = try sender.pair(rx)
    try rx.setVolume(id: link, percent: 31)
    DeviceNames.setOwn(own)
    DeviceNames.setAlias(alias, for: link)
    precondition(DeviceNames.valid(String(repeating: "я", count: 32)))
    precondition(!DeviceNames.valid(String(repeating: "я", count: 33)))
    precondition(!DeviceNames.valid("a\u{202e}b") && !DeviceNames.valid(" \n"))
    precondition(!DeviceNames.valid(String(repeating: "🚗", count: 31)))
    precondition(DeviceNames.decode("AA==") == nil)
    let nonce = randomKey(.bits128).base64EncodedString()
    let ownLabel = Data(own.utf8).base64EncodedString()
    let discovered = sender.request(rx, "NEAR|" + nonce)
    precondition(discovered == "PC|" + nonce + "|" + rx.receiverID! + "|" + ownLabel)
    let announced = "N1:" + Data(actual.utf8).base64EncodedString()
    let prefix = [link, nonce, "play", announced].joined(separator: "|")
    let challenge = sender.request(rx, sender.authenticated("H|" + prefix))!
    let salt = challenge.components(separatedBy: "|")[5]
    let transcript = prefix + "|" + salt
    precondition(rx.sources.first?.originalName == "Phone")
    let finish = sender.authenticated(["F", link, nonce, salt, "play"].joined(separator: "|"))
    let response = sender.request(rx, finish)!
    let tag = mac(sender.key, "OKN|" + transcript + "|" + ownLabel).base64EncodedString()
    precondition(response == "OKN|" + ownLabel + "|" + tag)
    precondition(sender.request(rx, finish) == response)
    func verified(_ text: String) -> String? {
        NameHandshake.approvedName(text.components(separatedBy: "|"), key: sender.key,
                                   transcript: transcript, previous: "Saved")
    }
    precondition(verified(response) == own && verified("OKN|U2F2ZWQ=|" + tag) == nil)
    precondition(verified("OK|" + mac(sender.key, "OK|" + transcript).base64EncodedString()) == "Saved")
    precondition(rx.sources.first?.name == alias && rx.sources.first?.originalName == actual)
    precondition(rx.sources.first?.connected == true && rx.sources.first?.volume == 31)
    let restored = ReceiverProtocol(storage: store)
    try restored.load()
    precondition(restored.sources.first?.name == alias)
    DeviceNames.setAlias("", for: link)
    precondition(restored.sources.first?.name == actual)
    DeviceNames.setAlias(alias, for: link)
    try restored.forget(id: link)
    precondition(DeviceNames.alias(link) == nil)
    DeviceNames.setOwn("")
    precondition(DeviceNames.own == DeviceNames.defaultName)
    print("PASS: authenticated name refresh, private override, volume, reset, legacy reply and forgetting")
}

private func testRenewal() throws {
    let storage = MemoryStorage()
    let receiver = ReceiverProtocol(storage: storage)
    try receiver.load()
    let first = TestSender(host: "192.0.2.10")
    let second = TestSender(host: "192.0.2.11")
    let replacement = TestSender(host: first.host)
    let a = try first.pair(receiver, candidates: [])
    try receiver.setVolume(id: a, percent: 42)
    let b = try second.pair(receiver, candidates: [a])
    precondition(receiver.sources.map(\.id) == [b, a])
    _ = second.connect(receiver, link: b, mode: "play")
    try receiver.move(SourceMove(ids: [b], before: nil))
    let original = receiver.sources
    precondition(original.map(\.id) == [a, b] && original[1].connected)
    let restoredOrder = ReceiverProtocol(storage: storage)
    try restoredOrder.load()
    precondition(restoredOrder.sources.map(\.id) == [a, b])
    storage.rejectWrite = true
    // Cancelled, stale and unchanged moves must not even attempt a write.
    try receiver.move(SourceMove(ids: [a], before: b))
    try receiver.move(SourceMove(ids: [b], before: newLinkID()))
    try receiver.move(SourceMove(ids: [newLinkID()], before: a))
    try receiver.move(SourceMove(ids: [b], before: b))
    do {
        try receiver.move(SourceMove(ids: [b], before: a))
        fatalError("Move unexpectedly persisted")
    } catch { precondition(receiver.sources == original) }
    storage.rejectWrite = false
    // Cancelled sender and late packets must not create a ghost or evict the previous pair.
    let abandoned = try replacement.pair(receiver, replacing: a, complete: false, candidates: [a])
    let nonce = randomKey(.bits128).base64EncodedString()
    let play = replacement.authenticated("H|\(abandoned)|\(nonce)|play|\(replacement.label)")
    precondition(replacement.request(receiver, play) == nil)
    receiver.tick(now: 12)
    precondition(receiver.sources.map(\.id) == [a,b])
    let failed = try replacement.pair(receiver, replacing: a, complete: false, candidates: [a,b])
    var errors = 0
    receiver.onPairingError = { _ in errors += 1 }
    storage.rejectWrite = true
    _ = replacement.connect(receiver, link: failed, mode: "pair", shouldCommit: false)
    storage.rejectWrite = false
    precondition(errors == 1 && storage.levels[a] == 42)
    // The old device may resume between confirmation and final handshake.
    let race = try replacement.pair(receiver, replacing: a, complete: false)
    _ = first.connect(receiver, link: a, mode: "play")
    _ = replacement.connect(receiver, link: race, mode: "pair", shouldCommit: false)
    precondition(errors == 2 && receiver.sources.first?.connected == true)
    receiver.tick(now: 12)
    DeviceNames.setAlias("Personal", for: a)
    let renewed = try replacement.pair(receiver, replacing: a, candidates: [a,b])
    let restored = ReceiverProtocol(storage: storage)
    try restored.load()
    precondition(restored.sources.map(\.id) == [renewed,b])
    precondition(restored.sources.first?.name == "Personal" && DeviceNames.alias(a) == nil)
    precondition(restored.sources.map(\.volume) == [42,100] && storage.levels[a] == nil)
    let old = first.authenticated("H|\(a)|\(nonce)|play|\(first.label)")
    precondition(first.request(restored, old) == nil)
    _ = second.connect(restored, link: b, mode: "play")
    print("PASS: explicit replacement, same names, active device, cancelled handshake, storage failure, retry and volume")
}

private func testUpgrade() throws {
    let link = String(repeating: "a", count: 32)
    let legacy = ReceiverPair(name: "Saved", host: "192.0.2.1", link: link, secret: Data(count: 32))
    var book = try SenderLibrary.decode(JSONEncoder().encode(legacy))
    precondition(book.active?.link == link && book.active?.receiverID == nil)
    var first = legacy
    first.host = "192.0.2.2"
    first.receiverID = String(repeating: "b", count: 32)
    book.remember(first)
    let second = ReceiverPair(name: "Saved", host: "192.0.2.3",
                              link: String(repeating: "c", count: 32), secret: Data(count: 32),
                              receiverID: String(repeating: "d", count: 32))
    book.remember(second)
    try book.select(link)
    let updated = try SenderLibrary.decode(JSONEncoder().encode(book))
    precondition(updated.pairs.count == 2 && updated.active?.host == "192.0.2.2")
    precondition(updated.summaries[0].name != updated.summaries[1].name)
    DeviceNames.setAlias("Колонка", for: link)
    precondition(updated.summaries[0].name == "Колонка" && updated.active?.name == "Saved")
    precondition(updated.summaries[1].name == "Saved")
    DeviceNames.setAlias("", for: link)
    var repaired = updated
    let replacement = ReceiverPair(name: second.name, host: second.host,
        link: String(repeating: "f", count: 32), secret: randomKey(.bits256), receiverID: second.receiverID)
    repaired.remember(replacement)
    precondition(repaired.pairs.map(\.link) == [link,replacement.link] && repaired.selected == replacement.link)
    book.remove(link)
    precondition(book.active?.link == second.link)
    let info = Data(("PC|nonce|" + second.receiverID! + "|U2F2ZWQ=").utf8)
    precondition(NearbyReceiver.parse(info, nonce: "nonce", host: second.host)?.name == second.name)
    precondition(NearbyReceiver.parse(info, nonce: "other", host: second.host) == nil)
    print("PASS: upgrade, receiver selection, address change and discovery response")
}

private func testSender() throws {
    let pair = ReceiverPair(name: "Speaker", host: "192.0.2.4",
                            link: String(repeating: "e", count: 32), secret: randomKey(.bits256))
    let tx = AudioLink(pair: pair, transcript: "roundtrip")
    let rx = ReceivedStream(host: pair.host, key: pair.key, transcript: "roundtrip", now: 0)
    let ping = tx.ping(at: 1)
    var delivered: [Int: Data] = [:]
    var replies: [Data] = []
    func receive(_ data: Data, at time: TimeInterval) {
        _ = rx.accept(data, now: time, reply: { replies.append($0) },
                      deliver: { n, pcm in delivered[n] = pcm })
    }
    receive(ping, at: 1)
    for reply in replies {
        _ = tx.acknowledge(reply, at: 1.012) { _ in fatalError("Unexpected resend") }
    }
    precondition(tx.stats.protection && tx.stats.roundTripMs == 12)
    let key = SymmetricKey(data: mac(pair.key, "mac|roundtrip"))
    var packets: [Data] = []
    for number in 0..<16 {
        let time = 2 + Double(number) * 0.005
        let packet = try tx.seal(Data(repeating: UInt8(number), count: 960), at: time)
        packets.append(packet)
        if !(4...7).contains(number) { receive(packet, at: time) }
        if let extra = tx.protection(for: packet) { receive(extra, at: time) }
    }
    precondition(rx.stats.received == 16 && rx.stats.recovered == 4 && tx.stats.extra == 4)
    precondition(delivered[5] == Data(repeating: 5, count: 960))
    let retry = signed(Data([78, 0, 0, 0, 3, 0, 0, 0, 1]), key)
    var repeated: [Data] = []
    for _ in 0..<3 { _ = tx.acknowledge(retry, at: 2.1) { repeated.append($0) } }
    precondition(repeated == [packets[3], packets[3]] && tx.stats.repeated == 2)
    print("PASS: iPhone-to-iPhone audio, four consecutive losses, capped retries and RTT")
}

@main
struct IOSReceiverTest {
    static func main() throws {
        defer { UserDefaults.standard.removePersistentDomain(forName: DeviceNames.testSuite) }
        try testNames()
        try testLiveNames()
        try testUpgrade()
        try testRenewal()
        try testSender()
        let hotspot = LocalLAN(name: "bridge100", ip: 0xac140a01, mask: 0xfffffff0)
        precondition(hotspot.address == "172.20.10.1")
        precondition(hotspot.accepts(0xac140a02) && hotspot.accepts(0xac140a0e))
        precondition(!hotspot.accepts(hotspot.ip) && !hotspot.accepts(0xac140a00))
        precondition(!hotspot.accepts(0xac140a0f) && !hotspot.accepts(0xac140a12))
        testRemoteDeck()
        testStream()
        let store = MemoryStorage()
        let original = ReceiverProtocol(storage: store)
        try original.load()
        let a = TestSender(host: "192.0.2.10")
        let b = TestSender(host: "192.0.2.11")
        _ = try a.pair(original, allow: false)
        precondition(original.sources.isEmpty)
        let first = try a.pair(original)
        let second = try b.pair(original)
        try original.setVolume(id: first, percent: 35)
        let receiver = ReceiverProtocol(storage: store)
        try receiver.load()
        precondition(receiver.sources.map(\.id) == [second, first])
        precondition(receiver.sources.map(\.volume) == [100, 35])
        var ended: [String] = []
        var played: [String] = []
        receiver.onEnd = { ended.append($0) }
        receiver.onPCM = { id, _, _, _ in played.append(id) }
        let keyA = a.connect(receiver, link: first, mode: "play")
        let keyB = b.connect(receiver, link: second, mode: "play")
        precondition(receiver.sources.map(\.id) == [second, first])
        try receiver.move(SourceMove(ids: [first], before: second))
        precondition(receiver.sources.map(\.id) == [first, second])
        precondition(receiver.sources.map(\.volume) == [35, 100])
        precondition(ended.isEmpty && receiver.sources.allSatisfy { $0.connected })
        receiver.handle(audio(0, keyA), host: b.host, now: 2) { _ in fatalError("Wrong host accepted") }
        receiver.handle(audio(0, keyA), host: a.host, now: 2) { _ in }
        receiver.handle(audio(0, keyB), host: b.host, now: 2) { _ in }
        precondition(played == [first, second])
        precondition(receiver.playing(at: 2) == Set([first, second]))
        precondition(receiver.playing(at: 4).isEmpty)
        try receiver.forget(id: first)
        receiver.handle(audio(1, keyA), host: a.host, now: 3) { _ in }
        precondition(played.count == 2 && ended == [first] && store.levels[first] == nil)
        receiver.tick(now: 13)
        precondition(ended == [first, second])
        let reloaded = ReceiverProtocol(storage: store)
        try reloaded.load()
        precondition(reloaded.sources.map(\.id) == [second])
        print("PASS: pairing, newest first, persistent reordering, two senders, levels, expiry, revocation")
    }
}
