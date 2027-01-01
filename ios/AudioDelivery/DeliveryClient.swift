import Foundation
import Darwin
import Network
import Security
import CryptoKit
import CommonCrypto

enum DeliveryEvent {
    case command(DeckCommand)
    case ready([SavedReceiver], String?)
    case names([SavedReceiver])
    case metrics(SenderStats)
    case code(String)
    case renewalOffered(NearbyReceiver)
    case connecting
    case connected(SavedReceiver)
    case streaming
    case failed(String)
}

struct DeliveryError: LocalizedError {
    let message: String
    init(_ message: String) { self.message = message }
    var errorDescription: String? { message }
}

func validID(_ value: String) -> Bool {
    value.utf8.count == 32 && value.utf8.allSatisfy { (48...57).contains($0) || (97...102).contains($0) }
}

/// The interface address and mask are in host byte order. Do not bind a receiver
/// to cellular, loopback or a VPN even when one of them is the default route.
struct LocalLAN: Equatable {
    let name: String
    let ip: UInt32
    let mask: UInt32

    var address: String { Self.format(ip) }

    static func format(_ value: UInt32) -> String {
        "\(value >> 24).\((value >> 16) & 255).\((value >> 8) & 255).\(value & 255)"
    }

    func accepts(_ value: UInt32) -> Bool {
        guard mask != 0, value != ip, value >> 24 > 0, value >> 24 < 224,
              value >> 24 != 127, (value & mask) == (ip & mask) else { return false }
        let hosts = ~mask
        return hosts <= 1 || (value != (ip & mask) && value != (ip | hosts))
    }

    static func available() -> [LocalLAN] {
        var list: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&list) == 0, let head = list else { return [] }
        defer { freeifaddrs(head) }
        var result: [LocalLAN] = []
        var cursor: UnsafeMutablePointer<ifaddrs>? = head
        while let pointer = cursor {
            let item = pointer.pointee
            cursor = item.ifa_next
            guard item.ifa_flags & UInt32(IFF_UP) != 0,
                  let local = item.ifa_addr, local.pointee.sa_family == sa_family_t(AF_INET),
                  let netmask = item.ifa_netmask else { continue }
            let name = String(cString: item.ifa_name)
            guard name == "en0" || name == "bridge100" else { continue }
            func read(_ pointer: UnsafeMutablePointer<sockaddr>) -> UInt32 {
                pointer.withMemoryRebound(to: sockaddr_in.self, capacity: 1) {
                    UInt32(bigEndian: $0.pointee.sin_addr.s_addr)
                }
            }
            let lan = LocalLAN(name: name, ip: read(local), mask: read(netmask))
            if lan.ip != 0 && lan.mask != 0 && !result.contains(lan) { result.append(lan) }
        }
        return result.sorted { $0.name < $1.name }
    }
}

private func localAddress(_ host: String) throws -> (IPv4Address, LocalLAN) {
    let octets = host.split(separator: ".", omittingEmptySubsequences: false)
    guard octets.count == 4,
          octets.allSatisfy({ (1...3).contains($0.utf8.count) && $0.utf8.allSatisfy { (48...57).contains($0) } }),
          let address = IPv4Address(host),
          let first = address.rawValue.first, first > 0, first < 224, first != 127 else {
        throw DeliveryError("Введите IPv4-адрес приёмника в сети Wi-Fi.")
    }
    let target = address.rawValue.reduce(UInt32(0)) { ($0 << 8) | UInt32($1) }
    if let lan = LocalLAN.available().first(where: { $0.accepts(target) }) {
        return (address, lan)
    }
    throw DeliveryError("Подключите iPhone и приёмник к одной сети Wi-Fi и проверьте IP-адрес.")
}

func localConnection(_ host: String) throws -> NWConnection {
    let (address, lan) = try localAddress(host)
    let parameters = NWParameters.udp
    if lan.name == "en0" {
        parameters.requiredInterfaceType = .wifi
    } else if let source = IPv4Address(lan.address) {
        parameters.requiredLocalEndpoint = .hostPort(host: .ipv4(source), port: .any)
        parameters.prohibitedInterfaceTypes = [.cellular]
    }
    return NWConnection(host: .ipv4(address), port: 43781, using: parameters)
}

func randomKey(_ size: SymmetricKeySize) -> Data {
    SymmetricKey(size: size).withUnsafeBytes { Data($0) }
}

func mac(_ key: SymmetricKey, _ text: String) -> Data {
    Data(HMAC<SHA256>.authenticationCode(for: Data(text.utf8), using: key))
}

func authentic(_ tag: String, _ key: SymmetricKey, _ text: String) -> Bool {
    guard let bytes = Data(base64Encoded: tag) else { return false }
    return HMAC<SHA256>.isValidAuthenticationCode(bytes, authenticating: Data(text.utf8), using: key)
}

func encryptSecret(_ secret: Data, modulus: Data, exponent: Data) throws -> String {
    guard modulus.count == 256, modulus[0] >= 128, exponent == Data([1, 0, 1]) else {
        throw DeliveryError("Некорректный ключ приёмника.")
    }
    // PKCS#1 RSAPublicKey for a 2048-bit modulus and exponent 65537.
    var der = Data([0x30, 0x82, 0x01, 0x0a, 0x02, 0x82, 0x01, 0x01, 0])
    der.append(modulus)
    der.append(contentsOf: [0x02, 0x03, 1, 0, 1])
    let attributes: [String: Any] = [kSecAttrKeyType as String: kSecAttrKeyTypeRSA,
                                      kSecAttrKeyClass as String: kSecAttrKeyClassPublic]
    guard let key = SecKeyCreateWithData(der as CFData, attributes as CFDictionary, nil),
          let cipher = SecKeyCreateEncryptedData(key, .rsaEncryptionOAEPSHA1, secret as CFData, nil) else {
        throw DeliveryError("Не удалось защитить ключ сопряжения.")
    }
    return (cipher as Data).base64EncodedString()
}

extension Data {
    mutating func appendBigEndian<T: FixedWidthInteger>(_ value: T) {
        Swift.withUnsafeBytes(of: value.bigEndian) { append(contentsOf: $0) }
    }
}

final class AudioLink {
    let media: MediaChannel
    let names: LiveNames
    private let encryptionKey: Data
    private let signingKey: SymmetricKey
    private var sequence: UInt32 = 0
    private var probe: UInt32 = 0
    private var lastProbe = -1
    private var lastAck = -1
    private var lastResponse = ProcessInfo.processInfo.systemUptime
    private var awaitingAudio: TimeInterval?
    var nextProbe: TimeInterval = 0
    private var lastProbeTime: TimeInterval = 0
    private var roundTripMs: Int?
    private let repair = SenderRecovery()

    var stats: SenderStats {
        SenderStats(roundTripMs: roundTripMs, sent: Int(sequence), protection: repair.enabled,
                    extra: repair.extra, repeated: repair.repeated)
    }

    func protection(for packet: Data) -> Data? {
        repair.protect(packet, number: Int(sequence) - 1).map { signed($0) }
    }

    init(pair: ReceiverPair, transcript: String, advertised: String = DeviceNames.encoded) {
        media = MediaChannel(key: pair.key, transcript: transcript)
        names = LiveNames(key: pair.key, transcript: transcript, sender: true, advertised: advertised)
        encryptionKey = mac(pair.key, "enc|" + transcript)
        signingKey = SymmetricKey(data: mac(pair.key, "mac|" + transcript))
    }

    func expired(at now: TimeInterval) -> Bool {
        now - lastResponse > 6 || (awaitingAudio.map { now - $0 > 6 } ?? false)
    }

    private func signed(_ data: Data) -> Data {
        var packet = data
        packet.append(contentsOf: HMAC<SHA256>.authenticationCode(for: data, using: signingKey).prefix(16))
        return packet
    }

    func ping(at now: TimeInterval) -> Data {
        var packet = Data([80])
        packet.appendBigEndian(probe)
        lastProbeTime = now
        probe += 1
        nextProbe = now + 0.7
        return signed(packet)
    }

    // Only the first fresh 'K' proves that audio reached the receiver.
    func acknowledge(_ packet: Data, at now: TimeInterval, resend: (Data) -> Void) -> Bool {
        guard let type = packet.first,
              (packet.count == 21 && [75, 81, 82, 83].contains(type)) ||
              (packet.count == 25 && type == 78) else { return false }
        let tag = HMAC<SHA256>.authenticationCode(for: packet.dropLast(16), using: signingKey)
        var mismatch: UInt8 = 0
        for (a, b) in zip(tag.prefix(16), packet.suffix(16)) { mismatch |= a ^ b }
        guard mismatch == 0 else { return false }
        let number = packet.dropFirst().prefix(4).reduce(0) { ($0 << 8) | Int($1) }
        if type == 78 {
            let mask = packet.dropFirst(5).prefix(4).reduce(UInt32(0)) { ($0 << 8) | UInt32($1) }
            repair.requested(first: number, mask: mask, sent: Int(sequence), send: resend)
            return false
        }
        if type == 82 || type == 83 {
            if number < Int(probe) { repair.negotiate(type) }
            return false
        }
        if type == 81 {
            guard number > lastProbe, number < Int(probe) else { return false }
            if number + 1 == Int(probe) {
                roundTripMs = max(0, Int(((now - lastProbeTime) * 1000).rounded()))
            }
            lastProbe = number
            lastResponse = now
            return false
        }
        guard number > lastAck, number < Int(sequence) else { return false }
        let first = lastAck < 0
        lastAck = number
        lastResponse = now
        awaitingAudio = nil
        return first
    }

    func seal(_ pcm: Data, at now: TimeInterval) throws -> Data {
        guard sequence < UInt32(Int32.max) else { throw DeliveryError("Требуется новый сеанс.") }
        // Android and Windows use sequence (big endian) followed by 12 zero bytes.
        var iv = Data()
        iv.appendBigEndian(sequence)
        iv.append(Data(count: 12))
        var cryptor: CCCryptorRef?
        let status = encryptionKey.withUnsafeBytes { key in
            iv.withUnsafeBytes { vector in
                CCCryptorCreateWithMode(CCOperation(kCCEncrypt), CCMode(kCCModeCTR),
                    CCAlgorithm(kCCAlgorithmAES), CCPadding(ccNoPadding), vector.baseAddress,
                    key.baseAddress, key.count, nil, 0, 0, CCModeOptions(kCCModeOptionCTR_BE), &cryptor)
            }
        }
        guard status == kCCSuccess, let context = cryptor else {
            throw DeliveryError("Не удалось начать шифрование звука.")
        }
        defer { CCCryptorRelease(context) }
        var packet = Data("AD2P".utf8)
        packet.appendBigEndian(UInt64(now * 1000))
        packet.appendBigEndian(sequence)
        packet.append(Data(count: pcm.count))
        var written = 0
        let result = pcm.withUnsafeBytes { source in
            packet.withUnsafeMutableBytes { destination in
                CCCryptorUpdate(context, source.baseAddress, source.count,
                                destination.baseAddress?.advanced(by: 16), source.count, &written)
            }
        }
        guard result == kCCSuccess, written == pcm.count else {
            throw DeliveryError("Не удалось зашифровать звук.")
        }
        if sequence % 40 == 0 && awaitingAudio == nil { awaitingAudio = now }
        sequence += 1
        return signed(packet)
    }
}

final class DeliveryClient {
    var onEvent: ((DeliveryEvent) -> Void)?

    private enum Reply {
        case discovery(String)
        case offer(id: String, name: String, secret: Data, commitment: String, sentLabel: String)
        case wait(ReceiverPair, String)
        case challenge(ReceiverPair, prefix: String, mode: String)
        case approval(ReceiverPair, transcript: String, mode: String)
    }

    private let queue = DispatchQueue(label: "local.audiodelivery.udp", qos: .userInitiated)
    private let lock = NSLock()
    private var generation = 0
    private var operation = 0
    private var connection: NWConnection?
    private var timer: DispatchSourceTimer?
    private var host = ""
    private var playing: ReceiverPair?
    private var directory = SenderLibrary()
    private var requiredID: String?
    private var renewing = false
    private var verifyingSaved: NearbyReceiver?
    private var monitor: NWPathMonitor?
    private var search: PeerSearch?
    private var nextSearch: TimeInterval = 0
    private var hasConnected = false
    private var started: TimeInterval = 0
    private var reconnections = 0
    private var reportAt: TimeInterval = 0
    private var interface: LocalLAN?
    private var attemptedHosts = Set<String>()
    private var session: AudioLink?
    private var helloLabel = ""
    private var expected: Reply?
    private var request = Data()
    private var deadline: TimeInterval = 0
    private var nextSend: TimeInterval = 0
    private var checkRouteAt: TimeInterval = 0
    private var retries = 0
    private var inFlight = 0
    private var now: TimeInterval { ProcessInfo.processInfo.systemUptime }

    deinit {
        timer?.cancel()
        connection?.cancel()
        monitor?.cancel()
        let old = search
        DispatchQueue.main.async { old?.stop() }
    }

    private func ready() {
        emit(.ready(directory.summaries, directory.selected))
    }

    func namesChanged() {
        queue.async {
            self.session?.names.update(DeviceNames.encoded)
            self.emit(.names(self.directory.summaries))
        }
    }

    private func learnName(_ name: String) {
        guard var pair = playing, pair.name != name else { return }
        pair.name = name
        do {
            try updateLibrary { book in
                guard book.active?.link == pair.link else { throw DeliveryError("Приёмник изменился.") }
                book.remember(pair)
            }
            playing = pair
            emit(.names(directory.summaries))
        } catch {
            // A name can be refreshed on reconnect. Keep the active audio session.
        }
    }

    func restore() {
        perform { client in
            client.directory = try SenderLibrary.load()
            client.ready()
        }
    }

    private func updateLibrary(_ change: (inout SenderLibrary) throws -> Void) throws {
        // Never overwrite an unreadable Keychain item with an empty list.
        var next = try SenderLibrary.load()
        let previous = next.pairs
        try change(&next)
        try next.save()
        directory = next
        for old in previous where !next.pairs.contains(where: { $0.link == old.link }) {
            let replacement = next.pairs.first { old.receiverID != nil && $0.receiverID == old.receiverID }
            DeviceNames.retire(old.link, replacingWith: replacement?.link)
        }
    }

    func select(_ link: String) {
        perform { client in
            try client.updateLibrary { try $0.select(link) }
            client.ready()
        }
    }

    func forget(_ link: String) {
        perform { client in
            try client.updateLibrary { $0.remove(link) }
            client.ready()
        }
    }

    func pair(host: String, id: String?, renew: Bool = false) {
        perform { client in
            client.directory = try SenderLibrary.load()
            client.host = host.trimmingCharacters(in: .whitespacesAndNewlines)
            client.requiredID = id
            client.renewing = renew && id != nil
            try client.open()
            client.startTimer()
        }
    }

    func updateAddress(_ host: String) {
        perform { client in
            guard var saved = client.directory.active else {
                throw DeliveryError("Сначала подключите приёмник.")
            }
            client.host = host.trimmingCharacters(in: .whitespacesAndNewlines)
            saved.host = client.host
            try client.open(confirming: saved)
            client.startTimer()
        }
    }

    func start() {
        perform { client in
            guard let pair = client.directory.active else {
                throw DeliveryError("Сначала подключите приёмник.")
            }
            client.host = pair.host
            client.playing = pair
            client.started = client.now
            client.emit(.connecting)
            client.startTimer()
            client.watchNetwork()
            do { try client.open() } catch { client.retry(error.localizedDescription) }
        }
    }

    func stop() { perform { _ in } }

    func publish(_ info: TrackInfo?, to receiver: String) {
        queue.async { [weak self] in
            guard let self, self.playing?.link == receiver, let link = self.session,
                  let socket = self.connection, case .ready = socket.state,
                  let packet = link.media.seal(info?.encoded ?? TrackInfo.clear, as: .info) else { return }
            // Metadata is optional. Its delivery must never trigger an audio restart.
            socket.send(content: packet, completion: .idempotent)
        }
    }

    func send(_ pcm: Data) {
        guard pcm.count == 960 else { return }
        let captured = now
        queue.async { [weak self] in
            guard let self = self, let session = self.session, self.now - captured < 0.1,
                  self.inFlight < 16 else { return }
            do {
                let packet = try session.seal(pcm, at: self.now)
                self.transmit(packet)
                if self.inFlight < 16, let extra = session.protection(for: packet) {
                    self.transmit(extra)
                }
            }
            catch { self.retry(error.localizedDescription) }
        }
    }

    // Invalidate queued UI notifications synchronously when the user cancels or starts over.
    private func perform(_ action: @escaping (DeliveryClient) throws -> Void) {
        lock.lock()
        generation &+= 1
        let ticket = generation
        queue.async {
            self.operation = ticket
            self.reset()
            do { try action(self) }
            catch { self.fail(error.localizedDescription) }
        }
        lock.unlock()
    }

    private func emit(_ event: DeliveryEvent) {
        let ticket = operation
        DispatchQueue.main.async { [weak self] in
            guard let self = self else { return }
            self.lock.lock()
            let current = self.generation == ticket
            self.lock.unlock()
            if current { self.onEvent?(event) }
        }
    }

    private func closeSocket() {
        connection?.cancel()
        connection = nil
        inFlight = 0
        expected = nil
        request = Data()
        session = nil
    }

    private func reset() {
        timer?.cancel()
        timer = nil
        closeSocket()
        monitor?.cancel()
        monitor = nil
        stopSearch()
        playing = nil
        requiredID = nil
        renewing = false
        verifyingSaved = nil
        hasConnected = false
        attemptedHosts.removeAll()
        nextSearch = 0
        reportAt = 0
        reconnections = 0
        retries = 0
    }

    private func fail(_ message: String) {
        reset()
        emit(.failed(message))
    }

    private func watchNetwork() {
        let path = NWPathMonitor()
        monitor = path
        path.pathUpdateHandler = { [weak self, weak path] _ in
            guard let self, let path, self.monitor === path, let pair = self.playing else { return }
            if self.connection != nil, let bound = self.interface,
               LocalLAN.available().contains(bound) { return }
            if self.session != nil { self.emit(.connecting) }
            self.closeSocket()
            self.stopSearch()
            self.host = pair.host
            self.attemptedHosts.removeAll()
            self.nextSend = self.now
            self.nextSearch = 0
            self.rediscover()
        }
        path.start(queue: queue)
    }

    private func stopSearch() {
        guard let old = search else { return }
        search = nil
        DispatchQueue.main.async { old.stop() }
    }

    private func rediscover() {
        guard let pair = playing, session == nil, now >= nextSearch else { return }
        stopSearch()
        nextSearch = now + (retries < 4 ? 7 : 12)
        attemptedHosts.removeAll()
        let ticket = operation
        let browser = PeerSearch(matching: pair.receiverID) { [weak self] item in
            self?.queue.async { [weak self] in
                guard let self, self.operation == ticket, self.session == nil, self.playing != nil,
                      !self.attemptedHosts.contains(item.host),
                      item.host != self.host || self.connection == nil else { return }
                // A migrated pairing may have no receiver ID. In that case the
                // advertised name is only a hint; the handshake still needs its key.
                guard pair.receiverID != nil || pair.name == item.name else { return }
                if case .approval? = self.expected { return }
                self.attemptedHosts.insert(item.host)
                self.closeSocket()
                self.host = item.host
                var candidate = pair
                candidate.receiverID = item.id
                candidate.host = item.host
                self.playing = candidate
                do { try self.open() } catch { self.retry(error.localizedDescription) }
            }
        }
        search = browser
        DispatchQueue.main.async { browser.start() }
    }

    private func retry(_ reason: String) {
        guard let pair = playing else { fail(reason); return }
        if !hasConnected && now - started > 15 { fail(reason); return }
        if session != nil { emit(.connecting) }
        closeSocket()
        retries += 1
        if let saved = directory.active, pair.host != saved.host {
            playing = saved
            host = saved.host
        }
        rediscover()
        nextSend = now + min(6, Double(retries) * 0.6)
    }

    private func open(confirming candidate: ReceiverPair? = nil) throws {
        let socket = try localConnection(host)
        interface = try localAddress(host).1
        connection = socket
        checkRouteAt = now + 1
        socket.stateUpdateHandler = { [weak self, weak socket] state in
            guard let self = self, let socket = socket, socket === self.connection else { return }
            switch state {
            case .ready: self.nextSend = 0
            case .failed: self.retry("Приёмник недоступен. Проверьте Wi-Fi и доступ к локальной сети.")
            default: break
            }
        }
        socket.start(queue: queue)
        receive(socket)
        if let candidate {
            hello(candidate, mode: "pair", timeout: 5)
        } else if let pair = playing, pair.receiverID != nil {
            hello(pair, mode: "play", timeout: 2.5)
        } else {
            let nonce = randomKey(.bits128).base64EncodedString()
            ask("NEAR|" + nonce, expecting: .discovery(nonce), timeout: playing == nil ? 8 : 2.5)
        }
    }

    private func startTimer() {
        let timer = DispatchSource.makeTimerSource(queue: queue)
        timer.schedule(deadline: .now(), repeating: .milliseconds(150), leeway: .milliseconds(15))
        timer.setEventHandler { [weak self] in self?.tick() }
        self.timer = timer
        timer.resume()
    }

    private func tick() {
        let time = now
        guard let socket = connection else {
            if playing != nil && time >= nextSend {
                do { try open() } catch { retry(error.localizedDescription) }
            }
            return
        }
        if time >= checkRouteAt {
            guard let current = try? localAddress(host), current.1 == interface else {
                retry("Сеть изменилась. Проверяем приёмник.")
                return
            }
            checkRouteAt = time + 1
        }
        if let session = session {
            if session.expired(at: time) { retry("Связь с приёмником потеряна."); return }
            if case .ready = socket.state, let packet = session.names.packet(at: time) {
                socket.send(content: packet, completion: .idempotent)
            }
            if time >= reportAt {
                reportAt = time + 1
                var stats = session.stats
                stats.reconnections = reconnections
                emit(.metrics(stats))
            }
            if time >= session.nextProbe { transmit(session.ping(at: time)) }
        } else if time >= deadline {
            if let device = verifyingSaved, case .challenge(_, _, "pair")? = expected {
                reset()
                emit(.renewalOffered(device))
            } else if case .challenge(_, _, "pair")? = expected {
                fail("Сопряжение не подтверждено на приёмнике.")
            } else {
                retry("Приёмник не ответил. Проверьте его IP, приём звука и доступ к локальной сети.")
            }
        } else if time >= nextSend, case .ready = socket.state {
            transmit(request)
            nextSend = time + 0.4
        }
    }

    private func transmit(_ data: Data) {
        guard let socket = connection, case .ready = socket.state else { return }
        inFlight += 1
        socket.send(content: data, completion: .contentProcessed { [weak self, weak socket] error in
            guard let self = self, let socket = socket, socket === self.connection else { return }
            self.inFlight -= 1
            if error != nil { self.retry("Ошибка отправки. Проверьте доступ к локальной сети.") }
        })
    }

    private func receive(_ socket: NWConnection) {
        socket.receiveMessage { [weak self, weak socket] data, _, _, error in
            guard let self = self, let socket = socket, socket === self.connection else { return }
            if error != nil { self.retry("Соединение с приёмником прервано."); return }
            if let data = data {
                if let session = self.session {
                    if data.starts(with: MediaChannel.Kind.receiverName.rawValue.utf8) {
                        if let name = session.names.read(data) { self.learnName(name) }
                    } else if data.count >= 56, let body = session.media.open(data, as: .command),
                       let command = DeckCommand.parse(body) {
                        self.emit(.command(command))
                    } else if session.acknowledge(data, at: self.now, resend: { packet in
                        if self.inFlight < 16 { self.transmit(packet) }
                    }) { self.emit(.streaming) }
                } else if data.count < 1024, let text = String(data: data, encoding: .ascii) {
                    do { try self.handle(text) } catch { self.fail(error.localizedDescription) }
                }
            }
            if socket === self.connection { self.receive(socket) }
        }
    }

    private func ask(_ text: String, expecting reply: Reply, timeout: TimeInterval = 4) {
        expected = reply
        request = Data(text.utf8)
        deadline = now + timeout
        nextSend = now + 0.4
        transmit(request)
    }

    private func hello(_ pair: ReceiverPair, mode: String, timeout: TimeInterval? = nil) {
        let nonce = randomKey(.bits128).base64EncodedString()
        helloLabel = DeviceNames.encoded
        let prefix = "\(pair.link)|\(nonce)|\(mode)|\(NameHandshake.marker)\(helloLabel)"
        let body = "H|" + prefix
        ask(body + "|" + mac(pair.key, body).base64EncodedString(),
            expecting: .challenge(pair, prefix: prefix, mode: mode), timeout: timeout ?? (mode == "pair" ? 45 : 4))
    }

    private func handle(_ text: String) throws {
        guard let expected = expected else { return }
        let fields = text.components(separatedBy: "|")
        switch expected {
        case .discovery(let nonce):
            guard fields.count == 4, fields[0] == "PC", fields[1] == nonce, validID(fields[2]),
                  DeviceNames.decode(fields[3]) != nil,
                  requiredID == nil || fields[2] == requiredID else { return }
            if var pair = playing {
                pair.receiverID = fields[2]
                hello(pair, mode: "play", timeout: 2.5)
                return
            }
            if !renewing, var known = directory.pairs.first(where: { $0.receiverID == fields[2] }) {
                known.host = host
                verifyingSaved = NearbyReceiver(id: fields[2], name: known.summary().name, host: host)
                hello(known, mode: "pair", timeout: 5)
                return
            }
            let secret = randomKey(.bits256)
            let commitment = Data(SHA256.hash(data: secret)).base64EncodedString()
            let label = DeviceNames.encoded
            ask("JOIN|\(fields[2])|\(commitment)|\(label)",
                expecting: .offer(id: fields[2], name: fields[3], secret: secret, commitment: commitment, sentLabel: label))

        case .offer(let id, let encodedName, let secret, let commitment, let label):
            guard fields.count == 9, fields[0] == "KEY", fields[1] == id, fields[2] == encodedName,
                  validID(fields[3]), fields[4] == commitment, fields[5] == label,
                  Data(base64Encoded: fields[6])?.count == 16,
                  let name = DeviceNames.decode(encodedName),
                  let modulus = Data(base64Encoded: fields[7]), let exponent = Data(base64Encoded: fields[8])
            else { return }
            let cipher = try encryptSecret(secret, modulus: modulus, exponent: exponent)
            let pair = ReceiverPair(name: name, host: host, link: fields[3], secret: secret, receiverID: id)
            ask("OPEN|\(pair.link)|\(cipher)", expecting: .wait(pair, text))

        case .wait(let pair, let offer):
            guard fields.count == 2, fields[0] == "WAIT", authentic(fields[1], pair.key, "wait|" + offer)
            else { return }
            let value = mac(pair.key, "compare|" + offer).prefix(4).reduce(UInt32(0)) { ($0 << 8) | UInt32($1) }
            emit(.code(String(format: "%06u", value % 1_000_000)))
            hello(pair, mode: "pair")

        case .challenge(let pair, let prefix, let mode):
            guard fields.count == 7, text.hasPrefix("C|" + prefix + "|"),
                  Data(base64Encoded: fields[5])?.count == 16 else { return }
            let transcript = prefix + "|" + fields[5]
            guard authentic(fields[6], pair.key, "C|" + transcript) else { return }
            let finish = "F|\(pair.link)|\(fields[2])|\(fields[5])|\(mode)"
            ask(finish + "|" + mac(pair.key, finish).base64EncodedString(),
                expecting: .approval(pair, transcript: transcript, mode: mode))

        case .approval(var pair, let transcript, let mode):
            guard let name = NameHandshake.approvedName(fields, key: pair.key, transcript: transcript,
                                                        previous: pair.name) else { return }
            pair.name = name
            if mode == "pair" {
                try updateLibrary { $0.remember(pair) }
                reset()
                ready()
            } else {
                self.expected = nil
                request = Data()
                retries = 0
                stopSearch()
                if directory.active?.host != pair.host || directory.active?.receiverID != pair.receiverID
                    || directory.active?.name != pair.name {
                    try updateLibrary { $0.remember(pair) }
                }
                playing = pair
                if hasConnected { reconnections += 1 }
                hasConnected = true
                session = AudioLink(pair: pair, transcript: transcript, advertised: helloLabel)
                // A user may have changed the public name while waiting for approval.
                session?.names.update(DeviceNames.encoded)
                let items = directory.summaries
                emit(.names(items))
                emit(.connected(items.first { $0.id == pair.link } ?? pair.summary()))
            }
        }
    }
}
