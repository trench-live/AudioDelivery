import Foundation

struct SenderStats: Equatable {
    var roundTripMs: Int?
    var sent = 0
    var protection = false
    var extra = 0
    var repeated = 0
    var reconnections = 0
}

/// ADF1/ADF2 and selective retries. Only the exact original sealed datagrams
/// are kept and repeated. The receiver has to authenticate its capabilities.
final class SenderRecovery {
    private struct Entry {
        let sequence: Int
        let packet: Data
        var retries = 0
    }
    private var history = [Entry?](repeating: nil, count: 128)
    private var stride = 0
    private(set) var extra = 0
    private(set) var repeated = 0
    var enabled: Bool { stride != 0 }

    func negotiate(_ type: UInt8) {
        if type == 83 { stride = 4 }
        if type == 82 && stride == 0 { stride = 1 }
    }

    func protect(_ packet: Data, number: Int) -> Data? {
        guard enabled, number >= 0, packet.count == 992 else { return nil }
        history[number % history.count] = Entry(sequence: number, packet: packet)
        let base = number - (stride == 4 ? 12 : 2)
        guard base >= 0, base % (stride * 3) < stride else { return nil }
        var result = Data((stride == 4 ? "ADF2" : "ADF1").utf8)
        result.appendBigEndian(UInt32(base))
        result.append(Data(count: 992))
        for row in 0..<3 {
            let n = base + row * stride
            guard let item = history[n % history.count], item.sequence == n else { return nil }
            result.withUnsafeMutableBytes { (out: UnsafeMutableRawBufferPointer) in
                item.packet.withUnsafeBytes { (src: UnsafeRawBufferPointer) in
                    for i in 0..<992 { out[i + 8] ^= src[i] }
                }
            }
        }
        extra += 1
        return result
    }

    func requested(first: Int, mask: UInt32, sent: Int, send: (Data) -> Void) {
        guard enabled, first >= 0, first < sent, sent - first <= history.count,
              mask.nonzeroBitCount <= 12 else { return }
        for bit in 0..<min(32, sent - first) where mask & (UInt32(1) << bit) != 0 {
            let number = first + bit
            let slot = number % history.count
            guard let item = history[slot], item.sequence == number, item.retries < 2 else { continue }
            history[slot]?.retries += 1
            repeated += 1
            send(item.packet)
        }
    }
}
