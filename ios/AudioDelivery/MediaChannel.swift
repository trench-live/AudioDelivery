import Foundation
import CryptoKit
import CommonCrypto

enum DeckAction: String, CaseIterable {
    case play = "P", pause = "A", previous = "B", next = "N", seek = "S"

    var mask: Int {
        switch self {
        case .play: return 2
        case .pause: return 4
        case .previous: return 8
        case .next: return 16
        case .seek: return 32
        }
    }
}

private func number(_ text: String) -> Int? {
    guard !text.isEmpty, text.utf8.count <= 10,
          text.utf8.allSatisfy({ (48...57).contains($0) }), let n = Int(text),
          n <= Int(Int32.max) else { return nil }
    return n
}

struct DeckCommand: Equatable {
    let track: Int
    let action: DeckAction
    let value: Int
    var encoded: String { "\(track)|\(action.rawValue)|\(value)" }

    static func parse(_ text: String) -> DeckCommand? {
        let f = text.components(separatedBy: "|")
        guard f.count == 3, let track = number(f[0]), track > 0, let action = DeckAction(rawValue: f[1]),
              let value = number(f[2]), action == .seek || value == 0 else { return nil }
        return DeckCommand(track: track, action: action, value: value)
    }
}

struct TrackInfo: Equatable {
    let track: Int
    let flags: Int
    let position: Int
    let duration: Int
    let title: String
    let artist: String
    let app: String
    var playing: Bool { flags & 1 != 0 }
    func supports(_ action: DeckAction) -> Bool {
        flags & action.mask != 0 && (action != .seek || duration > 0)
    }
    func permits(_ command: DeckCommand) -> Bool {
        track > 0 && command.track == track && supports(command.action)
            && (command.action == .seek ? (0...duration).contains(command.value) : command.value == 0)
    }

    private static func clean(_ s: String) -> String {
        String(s.unicodeScalars.filter {
            !CharacterSet.controlCharacters.contains($0) && !CharacterSet.newlines.contains($0)
        }).trimmingCharacters(in: .whitespaces)
    }

    static let clear = "0|0|0|0|||"
    var encoded: String {
        func field(_ value: String, _ limit: Int) -> String {
            var bytes = Data()
            for scalar in Self.clean(value).unicodeScalars {
                let part = String(scalar).utf8
                guard bytes.count + part.count <= limit else { break }
                bytes.append(contentsOf: part)
            }
            return bytes.base64EncodedString()
        }
        return ["\(track)", "\(flags)", "\(position)", "\(duration)",
                field(title, 320), field(artist, 180), field(app, 96)].joined(separator: "|")
    }

    static func parse(_ text: String) -> TrackInfo? {
        func decode(_ value: String, _ limit: Int) -> String? {
            guard let bytes = Data(base64Encoded: value), bytes.count <= limit,
                  let s = String(data: bytes, encoding: .utf8) else { return nil }
            return clean(s)
        }
        let f = text.components(separatedBy: "|")
        guard f.count == 7, let id = number(f[0]), id > 0,
              let flags = number(f[1]), flags <= 63, let pos = number(f[2]), let end = number(f[3]),
              let title = decode(f[4], 320), let artist = decode(f[5], 180), let app = decode(f[6], 96)
        else { return nil }
        return TrackInfo(track: id, flags: flags, position: end > 0 ? min(end, pos) : pos, duration: end,
                         title: title, artist: artist, app: app)
    }
}

/// A separate, optional authenticated channel scoped to one play handshake.
/// The audio/FEC packet sizes, sequence numbers and keys remain unchanged.
final class MediaChannel {
    enum Kind: String {
        case info = "ADM5", command = "ADC5"
        case sourceName = "ADN1", receiverName = "ADN2"
    }
    private let cipherKey: Data
    private let tagKey: SymmetricKey
    private var outgoing: UInt32 = 0
    private var received: UInt32 = 0

    init(key: SymmetricKey, transcript: String) {
        cipherKey = mac(key, "media-enc|" + transcript)
        tagKey = SymmetricKey(data: mac(key, "media-mac|" + transcript))
    }

    private func crypt(_ input: Data, iv: Data, operation: CCOperation) -> Data? {
        let capacity = input.count + kCCBlockSizeAES128
        var output = Data(count: capacity)
        var used = 0
        let result = output.withUnsafeMutableBytes { dst in
            input.withUnsafeBytes { src in
                cipherKey.withUnsafeBytes { key in
                    iv.withUnsafeBytes { nonce in
                        CCCrypt(operation, CCAlgorithm(kCCAlgorithmAES), CCOptions(kCCOptionPKCS7Padding),
                                key.baseAddress, key.count, nonce.baseAddress, src.baseAddress, src.count,
                                dst.baseAddress, capacity, &used)
                    }
                }
            }
        }
        guard result == kCCSuccess else { return nil }
        return output.prefix(used)
    }

    func seal(_ text: String, as kind: Kind) -> Data? {
        let iv = randomKey(.bits128)
        guard outgoing < UInt32(Int32.max), let input = text.data(using: .ascii), input.count < 912,
              let body = crypt(input, iv: iv, operation: CCOperation(kCCEncrypt)) else { return nil }
        outgoing += 1
        var packet = Data(kind.rawValue.utf8)
        packet.appendBigEndian(outgoing)
        packet.append(iv)
        packet.append(body)
        let tag = HMAC<SHA256>.authenticationCode(for: packet, using: tagKey)
        packet.append(contentsOf: tag.prefix(16))
        return packet
    }

    func open(_ packet: Data, as kind: Kind) -> String? {
        guard (56...952).contains(packet.count), (packet.count - 40) % 16 == 0,
              packet.starts(with: kind.rawValue.utf8) else { return nil }
        let serial = packet.dropFirst(4).prefix(4).reduce(UInt32(0)) { ($0 << 8) | UInt32($1) }
        guard serial > received, serial <= UInt32(Int32.max) else { return nil }
        let tag = HMAC<SHA256>.authenticationCode(for: packet.dropLast(16), using: tagKey)
        var difference: UInt8 = 0
        for (a, b) in zip(tag.prefix(16), packet.suffix(16)) { difference |= a ^ b }
        guard difference == 0,
              let clear = crypt(Data(packet.dropFirst(24).dropLast(16)),
                                iv: Data(packet.dropFirst(8).prefix(16)), operation: CCOperation(kCCDecrypt)),
              let value = String(data: clear, encoding: .ascii) else { return nil }
        received = serial
        return value
    }
}

struct RemoteTrack: Equatable {
    let session: UUID
    let info: TrackInfo
    let received: TimeInterval

    func position(at time: TimeInterval) -> Int {
        let elapsed = info.playing ? Int(min(6, max(0, time - received)) * 1000) : 0
        return min(info.duration, info.position + elapsed)
    }
}

/// Keep the thumb at the requested position while the sender is seeking.
/// A fresh report near the target wins immediately, otherwise fall back to
/// the real position after one normal two-second metadata refresh.
struct SeekPreview {
    let target: Int
    let at: TimeInterval

    func position(for track: RemoteTrack, at time: TimeInterval) -> Int? {
        guard time < at + 2.5, track.info.supports(.seek) else { return nil }
        func estimate(_ stamp: TimeInterval) -> Int {
            let elapsed = track.info.playing ? Int(max(0, stamp - at) * 1000) : 0
            return min(track.info.duration, target + elapsed)
        }
        if track.received >= at && abs(track.info.position - estimate(track.received)) < 1200 {
            return nil
        }
        return estimate(time)
    }
}

/// Commands go back on the next verified audio packet or heartbeat from that source.
/// No stored sender port or open command server is needed.
final class RemoteDeck {
    private let channel: MediaChannel
    private let id = UUID()
    private var state: RemoteTrack?
    private var pending: [(DeckCommand, TimeInterval)] = []
    private var retry: (command: DeckCommand, bytes: Data, sent: TimeInterval)?

    init(key: SymmetricKey, transcript: String) {
        channel = MediaChannel(key: key, transcript: transcript)
    }

    func current(at time: TimeInterval) -> RemoteTrack? {
        guard let state, time - state.received < 6 else { return nil }
        return state
    }

    func accept(_ packet: Data, at time: TimeInterval) -> Bool {
        guard let value = channel.open(packet, as: .info) else { return false }
        if value == TrackInfo.clear {
            state = nil
            pending.removeAll()
            retry = nil
        } else if let info = TrackInfo.parse(value) {
            state = RemoteTrack(session: id, info: info, received: time)
            if let retry, !info.permits(retry.command) { self.retry = nil }
        }
        return true
    }

    func enqueue(_ command: DeckCommand, session: UUID, at time: TimeInterval) {
        guard id == session, current(at: time)?.info.permits(command) == true else { return }
        retry = nil
        pending.removeAll { time - $0.1 > 1 || ($0.0.action == .seek && command.action == .seek) }
        if pending.count < 4 { pending.append((command, time)) }
    }

    func flush(at time: TimeInterval, reply: (Data) -> Void) {
        if let retry, time - retry.sent >= 0.045 {
            self.retry = nil
            if time - retry.sent < 0.2 && current(at: time)?.info.permits(retry.command) == true {
                reply(retry.bytes)
            }
        }
        guard !pending.isEmpty else { return }
        for (command, sent) in pending where time - sent <= 1 {
            if current(at: time)?.info.permits(command) == true,
               let packet = channel.seal(command.encoded, as: .command) {
                // Repeat a seek once using exactly the same serial and ciphertext.
                // All senders reject duplicate serials before dispatching commands.
                retry = command.action == .seek ? (command, packet, time) : nil
                reply(packet)
            }
        }
        pending.removeAll(keepingCapacity: true)
    }
}
