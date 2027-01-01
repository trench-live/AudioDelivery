import Foundation

// swiftc ios/AudioDelivery/PlaybackBuffer.swift tests/PlaybackBufferTest.swift -o playback-test
@main
struct PlaybackBufferTest {
    private static func packet(_ left: Int16, _ right: Int16) -> Data {
        var samples = [Int16]()
        for _ in 0..<PlaybackBuffer.frames {
            samples.append(left.littleEndian)
            samples.append(right.littleEndian)
        }
        return samples.withUnsafeBytes { Data($0) }
    }

    private static func render(_ tracks: [PlaybackBuffer], at time: TimeInterval) -> [Float] {
        let count = PlaybackBuffer.frames
        var left = [Float](repeating: 0, count: count)
        var right = left
        for track in tracks { track.mix(left: &left, right: &right, at: time) }
        return [left[0], left[count - 1], right[0], right[count - 1]]
    }

    static func main() {
        let a = PlaybackBuffer(), b = PlaybackBuffer()
        let first = packet(16_384, -8_192)
        let second = packet(8_192, 16_384)
        // A short sound must play even when there are fewer than 16 packets.
        a.push(first, sequence: 10, at: 2)
        precondition(!a.ready(at: 2.01) && a.ready(at: 2.1))
        precondition(render([a], at: 2.01) == [0, 0, 0, 0])
        let one = render([a], at: 2.1)
        precondition(abs(one[1] - 0.5) < 0.0001 && abs(one[3] + 0.25) < 0.0001)
        // Late replay cannot overwrite the next packet. A single missing
        // packet blends its neighbours, in the same left/right order.
        a.push(second, sequence: 10, at: 2.11)
        a.push(second, sequence: 12, at: 2.11)
        precondition(a.stats.bufferMs == 5 && a.stats.skipped == 0)
        precondition(render([a], at: 2.12) == [0.5, 0.25, -0.25, 0.5])
        precondition(render([a], at: 2.13) == [0.25, 0.25, 0.5, 0.5])
        a.push(second, sequence: 11, at: 2.13)
        precondition(a.stats == PlaybackStats(bufferMs: 0, skipped: 1, stalls: 0))

        b.volume = 50
        for i in (0..<16).reversed() {
            a.push(first, sequence: i + 13, at: 2.14)
            b.push(second, sequence: i, at: 2.14)
        }
        precondition(b.ready(at: 2.14))
        _ = render([a, b], at: 2.14)
        precondition(render([a, b], at: 2.15) == [0.625, 0.625, 0, 0])
        a.volume = 0
        _ = render([a, b], at: 2.16)
        precondition(render([a, b], at: 2.17) == [0.125, 0.125, 0.25, 0.25])

        // A large jump must not replay old data or insert seconds of silence.
        b.push(first, sequence: 100_000, at: 2.2)
        precondition(!b.ready(at: 2.2))
        let afterJump = render([b], at: 2.31)
        precondition(abs(afterJump[1] - 0.25) < 0.0001 && afterJump[3] < 0)
        precondition(render([b], at: 2.32)[1] == 0)
        precondition(render([b], at: 2.33) == [0, 0, 0, 0])

        // Empty callbacks do not repeatedly count one stall or manufacture packet loss.
        let c = PlaybackBuffer()
        c.push(first, sequence: 20, at: 3)
        _ = render([c], at: 3.1)
        for _ in 0..<4 { _ = render([c], at: 3.12) }
        precondition(c.stats == PlaybackStats())
        c.push(second, sequence: 23, at: 3.15)
        _ = render([c], at: 3.26)
        precondition(c.stats == PlaybackStats(bufferMs: 0, skipped: 2, stalls: 1))
        c.push(first, sequence: 24, at: 3.27)
        c.discardPending()
        c.push(first, sequence: 24, at: 3.28)
        precondition(c.stats == PlaybackStats(bufferMs: 0, skipped: 2, stalls: 1))

        // Two independent streams. After a gap, a stale repair must not make
        // the second stream replay 115 ms of holes or stall the healthy one.
        let steady = PlaybackBuffer(), burst = PlaybackBuffer()
        for i in 0..<16 {
            steady.push(first, sequence: i, at: 4)
            burst.push(second, sequence: i, at: 4)
        }
        for i in 0..<40 {
            let now = 4 + Double(i) * 0.005
            steady.push(first, sequence: i + 16, at: now)
            let mix = render([steady, burst], at: now)
            if i > 16 { precondition(mix[1] == 0.5) }
        }
        precondition(burst.progress.firstUseful == 16)
        burst.push(second, sequence: 40, at: 4.2)
        burst.push(first, sequence: 16, at: 4.2)
        for i in 41...58 { burst.push(second, sequence: i, at: 4.2) }
        let joined = render([steady, burst], at: 4.2)
        precondition(abs(joined[1] - 0.75) < 0.0001)
        precondition(burst.stats.resyncs == 1 && burst.stats.skipped == 24)
        precondition(burst.progress.firstUseful == 41 && burst.stats.bufferMs == 90)
        precondition(steady.stats.stalls == 0 && steady.stats.skipped == 0)
        burst.push(second, sequence: 39, at: 4.205)
        precondition(burst.stats.bufferMs == 90)

        // Drain excess queued silence only. Never cut the nonzero packet after it.
        let d = PlaybackBuffer()
        let silence = packet(0, 0)
        // Keep the source active throughout the 15 s stability window.
        d.volume = 0
        for i in 0..<3016 {
            let time = 5 + Double(i) * 0.005
            d.push((3000...3001).contains(i) ? silence : first, sequence: i, at: time)
            if (15..<3015).contains(i) { _ = render([d], at: time) }
        }
        d.volume = 100
        _ = render([d], at: 20.08)
        precondition(d.stats.bufferMs == 70 && d.stats.skipped == 0)
        precondition(render([d], at: 20.09)[1] == 0.5)

        // A hardware pause can outlive one sender while another is still live.
        let old = PlaybackBuffer(), fresh = PlaybackBuffer()
        for i in 0..<16 {
            old.push(first, sequence: i, at: 30)
            fresh.push(second, sequence: i, at: 31)
        }
        precondition(!old.ready(at: 31))
        let mixed = render([old, fresh], at: 31)
        precondition(abs(mixed[1] - 0.25) < 0.0001 && abs(mixed[3] - 0.5) < 0.0001)
        precondition(old.stats.bufferMs == 0)
        old.push(first, sequence: 50, at: 31.01)
        old.push(second, sequence: 49, at: 31.02) // stale repair from the previous window
        precondition(old.stats.bufferMs == 5)
        let resumed = render([old], at: 31.10)
        precondition(abs(resumed[1] - 0.5) < 0.0001 && resumed[3] < 0 && old.stats.skipped == 0)

        var limiter = StereoLimiter()
        var left: [Float] = [2, -2, 0]
        var right: [Float] = [1, -1, 0]
        limiter.process(left: &left, right: &right, count: 3)
        precondition(left == [1, -1, 0] && right == [0.5, -0.5, 0])
        print("Playback buffer tests passed")
    }
}
