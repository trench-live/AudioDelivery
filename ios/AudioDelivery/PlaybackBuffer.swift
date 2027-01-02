import Foundation

struct PlaybackStats: Equatable {
    var bufferMs = 0
    var skipped = 0
    var stalls = 0
    var resyncs = 0
}

/// One per negotiated stream. Only read on a gap, never on a hardware callback.
/// The network worker must not ask a sender for samples already mixed into output.
final class PlaybackProgress {
    private let lock = NSLock()
    private var floor = 0

    var firstUseful: Int {
        lock.lock()
        defer { lock.unlock() }
        return floor
    }

    func advance(to sequence: Int) {
        lock.lock()
        floor = max(floor, sequence)
        lock.unlock()
    }
}

/// One independent timeline per sender. The mixer calls this on its worker queue,
/// never from an audio render callback. Each packet holds 5 ms of 48 kHz stereo.
final class PlaybackBuffer {
    static let frames = 240
    static let packetBytes = frames * 4
    private static let silence = Data(count: packetBytes)
    private static let initialLead = 16
    private static let maxSpan = 48
    private static let staleAfter: TimeInterval = 0.4

    private var packets: [Int: Data] = [:]
    private var lead = PlaybackBuffer.initialLead
    private var highest = -1
    private var next = 0
    private var priming = true
    private var played = false
    private var starved = false
    private var skipped = 0
    private var stalls = 0
    private var resyncs = 0
    private var adjustAt: TimeInterval = 0
    private var startedWaiting: TimeInterval = 0
    private var previous: Data?
    private var gain: Float = 0
    private(set) var lastArrival: TimeInterval = 0
    var volume: Int = 100
    let progress: PlaybackProgress
    init(progress: PlaybackProgress = PlaybackProgress()) { self.progress = progress }

    var stats: PlaybackStats {
        PlaybackStats(bufferMs: packets.count * 5, skipped: skipped, stalls: stalls, resyncs: resyncs)
    }

    /// Keep the session's counters and sequence fence across changes of hardware.
    func discardPending() {
        packets.removeAll(keepingCapacity: true)
        next = highest + 1
        progress.advance(to: next)
        priming = true
        played = false
        starved = false
        previous = nil
        gain = 0
        lead = Self.initialLead
        adjustAt = 0
    }

    func push(_ pcm: Data, sequence: Int, at now: TimeInterval) {
        guard pcm.count == Self.packetBytes, sequence >= next, sequence <= Int(Int32.max),
              sequence > highest - Self.maxSpan, packets[sequence] == nil else { return }
        if highest >= 0 && now - lastArrival > Self.staleAfter {
            // A stalled source shouldn't play old audio when the link comes back.
            guard sequence > highest else { return }
            discardPending()
            // Delayed repairs from the gap must not move the new start backwards.
            next = sequence
        }
        if starved {
            // Count a run of empty render calls once, and only if a live
            // source resumed. A stopped stream is not a buffer underrun.
            stalls += 1
            lead = min(28, lead + 4)
            starved = false
            adjustAt = 0
        }
        if adjustAt == 0 { adjustAt = now + 15 }
        if packets.isEmpty { startedWaiting = now }
        lastArrival = now
        highest = max(sequence, highest)
        packets[sequence] = pcm
        let first = priming ? (packets.keys.min() ?? sequence) : next
        if highest - first >= Self.maxSpan {
            // Jump forward instead of playing a backlog faster than real time.
            let resume = highest - lead + 1
            if played {
                skipped += max(0, resume - next)
                resyncs += 1
            }
            next = resume
            progress.advance(to: next)
            packets = packets.filter { $0.key >= next }
            startedWaiting = now
            adjustAt = now + 15
            priming = true
            previous = nil
            gain = 0
        }
    }

    func ready(at now: TimeInterval) -> Bool {
        guard !packets.isEmpty, now - lastArrival <= Self.staleAfter else { return false }
        // Bound startup for brief alerts shorter than the normal pre-roll.
        return !priming || packets.count >= lead || now - startedWaiting >= Double(lead) * 0.005
    }

    /// Only after an underrun. An old retransmission can precede a fresh run
    /// by hundreds of ms. Don't replay the entire hole while the other track
    /// plays live. Preserve small, repairable holes and normal startup.
    private func restartSequence(earliest: Int) -> Int {
        guard played, highest > earliest else { return earliest }
        let lower = max(earliest, highest - lead - 3)
        var first = highest
        for n in stride(from: highest - 1, through: lower, by: -1) {
            if first - n > 4 { break }
            if packets[n] != nil { first = n }
        }
        // A single out-of-order packet ahead of a playable run is not a new run.
        if highest - first < 3 && highest - earliest < lead + 4 { return earliest }
        return first
    }

    /// Add one packet into the current output slice. Never hold up other sources.
    func mix(left: UnsafeMutablePointer<Float>, right: UnsafeMutablePointer<Float>, at now: TimeInterval) {
        // A second source can keep the engine running through a hardware pause.
        // Expire only this source, even if it has stopped sending altogether.
        if now - lastArrival > Self.staleAfter {
            if !packets.isEmpty || previous != nil { discardPending() }
            return
        }
        if priming {
            guard ready(at: now), let earliest = packets.keys.min() else { return }
            let first = restartSequence(earliest: earliest)
            if first > earliest {
                packets = packets.filter { $0.key >= first }
                resyncs += 1
            }
            if played { skipped += max(0, first - next) }
            next = first
            priming = false
            played = true
        }
        if packets.isEmpty {
            // We ran out of actual packets. Fade out once and wait for fresh data.
            // Keep the cursor here so the next valid packet is not counted as lost.
            bridge(previous, nil, left: left, right: right)
            previous = nil
            gain = 0
            priming = true
            starved = true
            return
        }
        let packet = packets.removeValue(forKey: next)
        next += 1
        defer {
            previous = packet
            progress.advance(to: next)
        }
        guard let packet else {
            skipped += 1
            adjustAt = now + 15
            bridge(previous, packets[next], left: left, right: right)
            return
        }
        if now >= adjustAt && packet == Self.silence {
            // Retire excess latency only across contiguous digital silence.
            // Keep at least 50 ms queued in addition to the player's 30 ms.
            lead = max(Self.initialLead, lead - 4)
            let extra = min(4, max(0, packets.count - (lead - 6)))
            for _ in 0..<extra {
                guard packets[next] == Self.silence else { break }
                packets.removeValue(forKey: next)
                next += 1
            }
            adjustAt = now + 2
        }
        // A short ramp suppresses clicks on initial playback, unmute and volume changes.
        let target = Float(max(0, min(100, volume))) / (100 * 32_768)
        if gain == 0 && target == 0 { return }
        let step = (target - gain) / Float(Self.frames)
        var level = gain
        packet.withUnsafeBytes { (bytes: UnsafeRawBufferPointer) in
            for i in 0..<Self.frames {
                level += step
                left[i] += Self.sample(bytes, i * 4) * level
                right[i] += Self.sample(bytes, i * 4 + 2) * level
            }
        }
        gain = target
    }

    // Mirror adjacent samples across an isolated missing packet and crossfade.
    // If the gap is longer, the absent side of each crossfade contributes silence.
    private func bridge(_ before: Data?, _ after: Data?, left: UnsafeMutablePointer<Float>,
                        right: UnsafeMutablePointer<Float>) {
        guard gain != 0, before != nil || after != nil else { return }
        let last = Self.frames - 1
        (before ?? Self.silence).withUnsafeBytes { (a: UnsafeRawBufferPointer) in
            (after ?? Self.silence).withUnsafeBytes { (b: UnsafeRawBufferPointer) in
                for i in 0...last {
                    let offset = (last - i) * 4
                    let newer = gain * Float(i) / Float(last)
                    let older = gain - newer
                    left[i] += Self.sample(a, offset) * older + Self.sample(b, offset) * newer
                    right[i] += Self.sample(a, offset + 2) * older + Self.sample(b, offset + 2) * newer
                }
            }
        }
    }

    @inline(__always)
    private static func sample(_ bytes: UnsafeRawBufferPointer, _ offset: Int) -> Float {
        Float(Int16(littleEndian: bytes.loadUnaligned(fromByteOffset: offset, as: Int16.self)))
    }
}

/// Preserve unity gain for normal playback. When streams overlap, limit both
/// channels together to preserve the stereo image and release over ~200 ms.
struct StereoLimiter {
    private var level: Float = 1

    mutating func process(left: UnsafeMutablePointer<Float>, right: UnsafeMutablePointer<Float>, count: Int) {
        for i in 0..<count {
            let peak = max(abs(left[i]), abs(right[i]))
            level = min(1, level + 1 / 9_600.0)
            if level * peak > 1 { level = 1 / peak }
            left[i] *= level
            right[i] *= level
        }
    }
}
