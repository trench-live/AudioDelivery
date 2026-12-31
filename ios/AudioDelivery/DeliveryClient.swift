import Foundation
import Darwin
import Network
import Security
import CryptoKit
import CommonCrypto

enum DeliveryEvent {
    case paired(name: String, host: String)
    case unpaired
    case code(String)
    case connecting
    case connected
    case streaming
    case failed(String)
}

struct DeliveryError: LocalizedError {
    let message: String
    init(_ message: String) { self.message = message }
    var errorDescription: String? { message }
}

private struct ReceiverPair: Codable {
    let name: String
    let host: String
    let link: String
    let secret: Data

    var key: SymmetricKey { SymmetricKey(data: secret) }

    private static var query: [String: Any] {
        [kSecClass as String: kSecClassGenericPassword,
         kSecAttrService as String: "local.audiodelivery.receiver",
         kSecAttrAccount as String: "paired"]
    }

    static func load() throws -> ReceiverPair? {
        var attributes = query
        attributes[kSecReturnData as String] = true
        var item: CFTypeRef?
        let status = SecItemCopyMatching(attributes as CFDictionary, &item)
        if status == errSecItemNotFound { return nil }
        guard status == errSecSuccess, let bytes = item as? Data,
              let pair = try? JSONDecoder().decode(Self.self, from: bytes),
              pair.secret.count == 32, validID(pair.link) else {
            throw DeliveryError("Не удалось прочитать сопряжение в связке ключей.")
        }
        return pair
    }

    func save() throws {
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

    static func forget() throws {
        let status = SecItemDelete(query as CFDictionary)
        guard status == errSecSuccess || status == errSecItemNotFound else {
            throw DeliveryError("Не удалось удалить сопряжение.")
        }
    }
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

private func localAddress(_ host: String) throws -> IPv4Address {
    let octets = host.split(separator: ".", omittingEmptySubsequences: false)
    guard octets.count == 4,
          octets.allSatisfy({ (1...3).contains($0.utf8.count) && $0.utf8.allSatisfy { (48...57).contains($0) } }),
          let address = IPv4Address(host),
          let first = address.rawValue.first, first > 0, first < 224, first != 127 else {
        throw DeliveryError("Введите IPv4-адрес приёмника в сети Wi-Fi.")
    }
    let target = address.rawValue.reduce(UInt32(0)) { ($0 << 8) | UInt32($1) }
    if LocalLAN.available().contains(where: { $0.name == "en0" && $0.accepts(target) }) {
        return address
    }
    throw DeliveryError("Подключите iPhone и приёмник к одной сети Wi-Fi и проверьте IP-адрес.")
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

private final class AudioLink {
    private let encryptionKey: Data
    private let signingKey: SymmetricKey
    private var sequence: UInt32 = 0
    private var probe: UInt32 = 0
    private var lastProbe = -1
    private var lastAck = -1
    private var lastResponse = ProcessInfo.processInfo.systemUptime
    private var awaitingAudio: TimeInterval?
    var nextProbe: TimeInterval = 0

    init(pair: ReceiverPair, transcript: String) {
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
        probe += 1
        nextProbe = now + 0.7
        return signed(packet)
    }

    // Only the first fresh 'K' proves that audio reached the receiver.
    func acknowledge(_ packet: Data, at now: TimeInterval) -> Bool {
        guard packet.count == 21, packet.first == 75 || packet.first == 81 else { return false }
        let tag = HMAC<SHA256>.authenticationCode(for: packet.prefix(5), using: signingKey)
        var mismatch: UInt8 = 0
        for (a, b) in zip(tag.prefix(16), packet.suffix(16)) { mismatch |= a ^ b }
        guard mismatch == 0 else { return false }
        let number = packet.dropFirst().prefix(4).reduce(0) { ($0 << 8) | Int($1) }
        if packet.first == 81 {
            guard number > lastProbe, number < Int(probe) else { return false }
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
        case offer(id: String, name: String, secret: Data, commitment: String)
        case wait(ReceiverPair, String)
        case challenge(ReceiverPair, prefix: String, mode: String)
        case approval(ReceiverPair, transcript: String, mode: String)
    }

    private let queue = DispatchQueue(label: "local.audiodelivery.udp", qos: .userInitiated)
    private let lock = NSLock()
    private var generation = 0
    private var operation = 0
    private let label = Data("iPhone".utf8).base64EncodedString()
    private var connection: NWConnection?
    private var timer: DispatchSourceTimer?
    private var host = ""
    private var playing: ReceiverPair?
    private var session: AudioLink?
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
    }

    func restore() {
        perform { client in
            if let pair = try ReceiverPair.load() {
                client.emit(.paired(name: pair.name, host: pair.host))
            } else {
                client.emit(.unpaired)
            }
        }
    }

    func forget() {
        perform { client in
            try ReceiverPair.forget()
            client.emit(.unpaired)
        }
    }

    func pair(host: String) {
        perform { client in
            client.host = host.trimmingCharacters(in: .whitespacesAndNewlines)
            client.emit(.connecting)
            try client.open()
            client.startTimer()
        }
    }

    // On another Wi-Fi network the same receiver may have a different IP.
    // Save the new address only once the receiver proves it is the paired one.
    func updateAddress(_ host: String) {
        perform { client in
            guard let saved = try ReceiverPair.load() else {
                throw DeliveryError("Сначала подключите приёмник.")
            }
            client.host = host.trimmingCharacters(in: .whitespacesAndNewlines)
            let candidate = ReceiverPair(name: saved.name, host: client.host,
                                         link: saved.link, secret: saved.secret)
            try client.open(confirming: candidate)
            client.startTimer()
        }
    }

    func start() {
        perform { client in
            guard let pair = try ReceiverPair.load() else {
                throw DeliveryError("Сначала подключите приёмник.")
            }
            client.host = pair.host
            client.playing = pair
            client.emit(.connecting)
            try client.open()
            client.startTimer()
        }
    }

    func stop() { perform { _ in } }

    func send(_ pcm: Data) {
        guard pcm.count == 960 else { return }
        let captured = now
        queue.async { [weak self] in
            guard let self = self, let session = self.session, self.now - captured < 0.1,
                  self.inFlight < 16 else { return }
            do { self.transmit(try session.seal(pcm, at: self.now)) }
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
        playing = nil
        retries = 0
    }

    private func fail(_ message: String) {
        reset()
        emit(.failed(message))
    }

    private func retry(_ reason: String) {
        guard playing != nil, retries < 6 else { fail(reason); return }
        if session != nil { emit(.connecting) }
        closeSocket()
        retries += 1
        nextSend = now + min(3, Double(retries) * 0.5)
    }

    private func open(confirming candidate: ReceiverPair? = nil) throws {
        let address = try localAddress(host)
        let parameters = NWParameters.udp
        parameters.requiredInterfaceType = .wifi
        let socket = NWConnection(host: .ipv4(address), port: 43781, using: parameters)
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
        } else if let pair = playing {
            hello(pair, mode: "play")
        } else {
            let nonce = randomKey(.bits128).base64EncodedString()
            ask("NEAR|" + nonce, expecting: .discovery(nonce), timeout: 10)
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
            do { _ = try localAddress(host) } catch { retry(error.localizedDescription); return }
            checkRouteAt = time + 1
        }
        if let session = session {
            if session.expired(at: time) { retry("Связь с приёмником потеряна."); return }
            if time >= session.nextProbe { transmit(session.ping(at: time)) }
        } else if time >= deadline {
            if case .challenge(_, _, "pair")? = expected {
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
                    if session.acknowledge(data, at: self.now) { self.emit(.streaming) }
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
        let prefix = "\(pair.link)|\(nonce)|\(mode)|\(label)"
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
                  let bytes = Data(base64Encoded: fields[3]), (1...120).contains(bytes.count),
                  String(data: bytes, encoding: .utf8) != nil else { return }
            let secret = randomKey(.bits256)
            let commitment = Data(SHA256.hash(data: secret)).base64EncodedString()
            ask("JOIN|\(fields[2])|\(commitment)|\(label)",
                expecting: .offer(id: fields[2], name: fields[3], secret: secret, commitment: commitment))

        case .offer(let id, let encodedName, let secret, let commitment):
            guard fields.count == 9, fields[0] == "KEY", fields[1] == id, fields[2] == encodedName,
                  validID(fields[3]), fields[4] == commitment, fields[5] == label,
                  Data(base64Encoded: fields[6])?.count == 16,
                  let bytes = Data(base64Encoded: encodedName), let name = String(data: bytes, encoding: .utf8),
                  let modulus = Data(base64Encoded: fields[7]), let exponent = Data(base64Encoded: fields[8])
            else { return }
            let cipher = try encryptSecret(secret, modulus: modulus, exponent: exponent)
            let pair = ReceiverPair(name: name, host: host, link: fields[3], secret: secret)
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

        case .approval(let pair, let transcript, let mode):
            guard fields.count == 2, fields[0] == "OK", authentic(fields[1], pair.key, "OK|" + transcript)
            else { return }
            if mode == "pair" {
                try pair.save()
                reset()
                emit(.paired(name: pair.name, host: pair.host))
            } else {
                self.expected = nil
                request = Data()
                retries = 0
                session = AudioLink(pair: pair, transcript: transcript)
                emit(.connected)
            }
        }
    }
}
