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
        precondition(render([a], at: 2.12) == [0.5, 0.25, -0.25, 0.5])
        precondition(render([a], at: 2.13) == [0.25, 0.25, 0.5, 0.5])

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

        var limiter = StereoLimiter()
        var left: [Float] = [2, -2, 0]
        var right: [Float] = [1, -1, 0]
        limiter.process(left: &left, right: &right, count: 3)
        precondition(left == [1, -1, 0] && right == [0.5, -0.5, 0])
        print("Playback buffer tests passed")
    }
}
