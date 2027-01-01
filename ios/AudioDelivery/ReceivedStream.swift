import Foundation
import CryptoKit
import CommonCrypto

/// Counts belong to one authenticated stream. FEC is a subset of received.
struct StreamStats: Equatable {
    var received = 0
    var recovered = 0
    var jitterMs = 0
    var maxGapMs = 0
    var senderGapMs: Int?
    var gapPackets = 0
    var requested = 0
    var lastSignal: TimeInterval?
}

/// One negotiated stream. Packet formats match SecureLink, PacketRepair and PcAudioLink.
final class ReceivedStream {
    let host: String
    let transcript: String
    let deck: RemoteDeck
    let names: LiveNames
    let progress = PlaybackProgress()
    private(set) var lastSeen: TimeInterval
    private(set) var lastAudio: TimeInterval?
    private(set) var stats = StreamStats()
    private static let silence = Data(count: 960)
    private var lastArrival: TimeInterval?
    private var lastSent: UInt64 = 0
    private var lastSequence = -1
    private var jitter: Double = 0

    private let encryptionKey: Data
    private let signingKey: SymmetricKey
    private var probe = -1
    private var highest = -1
    private var firstMissing = -1
    private static let history = 128
    private static let audioSize = 992
    private var received = Array(repeating: -1, count: ReceivedStream.history)
    private var packets = Array(repeating: Data(), count: ReceivedStream.history)
    private var parity = Array(repeating: Data(), count: ReceivedStream.history)
    private var gotParity = false

    private struct Retry {
        var number = -1
        var attempts = 0
        var after: TimeInterval = 0
    }

    private var retries = Array(repeating: Retry(), count: ReceivedStream.history)
    private var requestAfter: TimeInterval = 0

    init(host: String, key: SymmetricKey, transcript: String, now: TimeInterval,
         advertised: String = DeviceNames.encoded) {
        self.host = host
        self.transcript = transcript
        deck = RemoteDeck(key: key, transcript: transcript)
        names = LiveNames(key: key, transcript: transcript, sender: false, advertised: advertised)
        lastSeen = now
        encryptionKey = mac(key, "enc|" + transcript)
        signingKey = SymmetricKey(data: mac(key, "mac|" + transcript))
    }

    /// Return true only if this datagram belongs to this session and was accepted.
    func accept(_ packet: Data, now: TimeInterval, reply: (Data) -> Void, deliver: (Int, Data) -> Void) -> Bool {
        switch packet.count {
        case 21:
            let n = word(packet, 1)
            guard packet.first == 80, n > probe, n <= Int(Int32.max), verify(packet) else { return false }
            probe = n
            lastSeen = now
            reply(response(81, n)) // Q
            if !gotParity {
                reply(response(83, n)) // S: interleaved recovery
                reply(response(82, n)) // R: compatible with older senders
            }
        case Self.audioSize:
            let n = word(packet, 12)
            guard acceptAudio(packet, number: n, now: now, reply: reply, deliver: deliver) else { return false }
            if gotParity {
                // Parity may have arrived before its last surviving data packet.
                for stride in [1, 4] {
                    recover(base: n - (n / stride % 3) * stride, now: now, reply: reply, deliver: deliver)
                }
                requestMissing(now: now, reply: reply)
            }
        case Self.audioSize + 24:
            let magic = word(packet, 0)
            let base = word(packet, 4)
            guard magic == 0x41444631 || magic == 0x41444632 else { return false }
            let stride = magic == 0x41444632 ? 4 : 1
            guard base < Int(Int32.max) - 2 * stride, (base / stride) % 3 == 0,
                  highest - base < Self.history, base <= highest + Self.history, verify(packet) else { return false }
            gotParity = true
            parity[base % Self.history] = packet
            recover(base: base, now: now, reply: reply, deliver: deliver)
        default: return false
        }
        return true
    }

    private func word(_ packet: Data, _ offset: Int) -> Int {
        packet.dropFirst(offset).prefix(4).reduce(0) { ($0 << 8) | Int($1) }
    }

    private func verify(_ packet: Data) -> Bool {
        let tag = HMAC<SHA256>.authenticationCode(for: packet.dropLast(16), using: signingKey)
        var mismatch: UInt8 = 0
        for (a, b) in zip(tag.prefix(16), packet.suffix(16)) { mismatch |= a ^ b }
        return mismatch == 0
    }

    private func response(_ type: UInt8, _ number: Int, mask: UInt32? = nil) -> Data {
        var body = Data([type])
        body.appendBigEndian(UInt32(number))
        if let mask = mask { body.appendBigEndian(mask) }
        let tag = HMAC<SHA256>.authenticationCode(for: body, using: signingKey)
        body.append(contentsOf: tag.prefix(16))
        return body
    }

    private func acceptAudio(_ packet: Data, number n: Int, now: TimeInterval, recovered: Bool = false,
                             reply: (Data) -> Void, deliver: (Int, Data) -> Void) -> Bool {
        let slot = n % Self.history
        guard n < Int(Int32.max), highest - n < Self.history, received[slot] != n,
              word(packet, 0) == 0x41443250, verify(packet), let pcm = decrypt(packet, number: n) else {
            return false
        }
        stats.received += 1
        if pcm != Self.silence { stats.lastSignal = now }
        if recovered {
            stats.recovered += 1
        } else if n > highest {
            // Compare intervals, never absolute clocks. Recovered and out-of-order
            // data do not describe the original sender's network jitter.
            let sent = packet.withUnsafeBytes { (bytes: UnsafeRawBufferPointer) in
                UInt64(bigEndian: bytes.loadUnaligned(fromByteOffset: 4, as: UInt64.self))
            }
            if let lastArrival {
                let gap = max(0, now - lastArrival) * 1000
                if Int(gap.rounded()) > stats.maxGapMs {
                    stats.maxGapMs = Int(gap.rounded())
                    stats.senderGapMs = lastSent > 0 && sent >= lastSent ? Int(clamping: sent - lastSent) : nil
                    stats.gapPackets = max(0, n - lastSequence - 1)
                }
                // After a stall the player starts a fresh queue. Don't request
                // an entire window of audio it has already discarded.
                if gap > 400 { firstMissing = n }
                if lastSent > 0 && sent >= lastSent {
                    let delta = abs(gap - Double(sent - lastSent))
                    jitter += (min(1000, delta) - jitter) / 16
                    stats.jitterMs = Int(jitter.rounded())
                }
            }
            lastSent = sent
            lastSequence = n
            lastArrival = now
        }
        received[slot] = n
        packets[slot] = packet
        highest = max(highest, n)
        firstMissing = max(firstMissing < 0 ? n : firstMissing, highest - Self.history + 1)
        while firstMissing <= highest && received[firstMissing % Self.history] == firstMissing {
            firstMissing += 1
        }
        lastSeen = now
        lastAudio = now
        if n % 40 == 0 { reply(response(75, n)) } // K
        deliver(n, pcm)
        return true
    }

    private func decrypt(_ packet: Data, number: Int) -> Data? {
        // AD2P uses the big-endian sequence number followed by twelve zero bytes.
        var iv = Data()
        iv.appendBigEndian(UInt32(number))
        iv.append(Data(count: 12))
        var cryptor: CCCryptorRef?
        let status = encryptionKey.withUnsafeBytes { key in
            iv.withUnsafeBytes { vector in
                CCCryptorCreateWithMode(CCOperation(kCCDecrypt), CCMode(kCCModeCTR),
                    CCAlgorithm(kCCAlgorithmAES), CCPadding(ccNoPadding), vector.baseAddress,
                    key.baseAddress, key.count, nil, 0, 0, CCModeOptions(kCCModeOptionCTR_BE), &cryptor)
            }
        }
        guard status == kCCSuccess, let context = cryptor else { return nil }
        defer { CCCryptorRelease(context) }
        var pcm = Data(count: 960)
        var written = 0
        let result = packet.withUnsafeBytes { (source: UnsafeRawBufferPointer) in
            pcm.withUnsafeMutableBytes { (output: UnsafeMutableRawBufferPointer) in
                CCCryptorUpdate(context, source.baseAddress?.advanced(by: 16), output.count,
                                output.baseAddress, output.count, &written)
            }
        }
        return result == kCCSuccess && written == pcm.count ? pcm : nil
    }

    /// ADF1 protects three adjacent sealed packets; ADF2 protects n, n+4, n+8.
    /// Recovered audio must still pass the original AD2P authentication and replay check.
    private func recover(base: Int, now: TimeInterval, reply: (Data) -> Void, deliver: (Int, Data) -> Void) {
        let slot = base % Self.history
        let repair = parity[slot]
        guard !repair.isEmpty, word(repair, 4) == base else { return }
        let stride = word(repair, 0) == 0x41444632 ? 4 : 1
        var missing: Int?
        for row in 0..<3 {
            let number = base + row * stride
            if received[number % Self.history] != number {
                if missing != nil { return }
                missing = number
            }
        }
        parity[slot] = Data()
        guard let n = missing else { return }
        var restored = Data(repair.dropFirst(8).prefix(Self.audioSize))
        restored.withUnsafeMutableBytes { (target: UnsafeMutableRawBufferPointer) in
            for row in 0..<3 {
                let number = base + row * stride
                if number == n { continue }
                packets[number % Self.history].withUnsafeBytes { (source: UnsafeRawBufferPointer) in
                    for index in 0..<Self.audioSize { target[index] ^= source[index] }
                }
            }
        }
        guard word(restored, 12) == n else { return }
        _ = acceptAudio(restored, number: n, now: now, recovered: true, reply: reply, deliver: deliver)
    }

    /// Let reordered originals arrive first. Bound bursts of repairs, especially
    /// when several senders share a congested wireless link.
    private func requestMissing(now: TimeInterval, reply: (Data) -> Void) {
        guard firstMissing >= 0, firstMissing < highest, now >= requestAfter else { return }
        // Don't request history after a render or a jump to live playback.
        // The largest target pre-roll is 28 packets. Leave two frames for transit.
        let floor = progress.firstUseful
        let start = max(firstMissing, highest - 28, floor > 0 ? floor + 2 : 0)
        guard start < highest else { return }
        var base = -1
        var mask: UInt32 = 0
        for n in start..<highest {
            let slot = n % Self.history
            if received[slot] == n { continue }
            if retries[slot].number != n {
                retries[slot] = Retry(number: n, after: now + 0.006)
                continue
            }
            guard retries[slot].attempts < 2, now >= retries[slot].after else { continue }
            if mask.nonzeroBitCount >= 4 { break }
            if base < 0 { base = n }
            retries[slot].attempts += 1
            retries[slot].after = now + 0.035
            mask |= UInt32(1) << (n - base)
        }
        if base >= 0 {
            requestAfter = now + 0.015
            stats.requested += mask.nonzeroBitCount
            reply(response(78, base, mask: mask)) // N
        }
    }
}
