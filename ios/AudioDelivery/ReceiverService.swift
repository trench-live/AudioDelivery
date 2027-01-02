import Darwin
import Foundation
import Network

/// A connected NWConnection per sender would discard the peer's next UDP port
/// after pairing. Keep the same local port, reply to the actual source of each packet.
private final class ReceiverSocket {
    let lan: LocalLAN
    private let descriptor: Int32
    private let reader: DispatchSourceRead
    private var bytes = [UInt8](repeating: 0, count: 1600)
    private var previousIP: UInt32 = 0
    private var previousHost = ""

    init(_ lan: LocalLAN, on queue: DispatchQueue,
         process: @escaping (Data, String, (Data) -> Void) -> Void,
         failure: @escaping () -> Void) throws {
        self.lan = lan
        let fd = Darwin.socket(AF_INET, SOCK_DGRAM, Int32(IPPROTO_UDP))
        guard fd >= 0 else { throw DeliveryError("Не удалось открыть UDP.") }
        var size: Int32 = 256 * 1024
        _ = setsockopt(fd, SOL_SOCKET, SO_RCVBUF, &size, socklen_t(MemoryLayout<Int32>.size))
        var local = sockaddr_in()
        local.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        local.sin_family = sa_family_t(AF_INET)
        local.sin_port = UInt16(43781).bigEndian
        local.sin_addr.s_addr = lan.ip.bigEndian
        let status = withUnsafePointer(to: &local) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                Darwin.bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        guard status == 0 else {
            Darwin.close(fd)
            throw DeliveryError("Не удалось открыть порт 43781. Проверьте подключение к Wi-Fi.")
        }
        descriptor = fd
        reader = DispatchSource.makeReadSource(fileDescriptor: fd, queue: queue)
        reader.setEventHandler { [weak self] in self?.drain(process, failure) }
        reader.setCancelHandler { _ = Darwin.close(fd) }
        reader.resume()
    }

    deinit { reader.cancel() }

    private func drain(_ process: (Data, String, (Data) -> Void) -> Void, _ failure: () -> Void) {
        // Bound each pass so timers, volume changes and shutdown get their turn.
        for _ in 0..<64 {
            var peer = sockaddr_in()
            var length = socklen_t(MemoryLayout<sockaddr_in>.size)
            let count = bytes.withUnsafeMutableBytes { buf in
                withUnsafeMutablePointer(to: &peer) { ptr in
                    ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                        Darwin.recvfrom(descriptor, buf.baseAddress, buf.count, MSG_DONTWAIT, $0, &length)
                    }
                }
            }
            if count < 0 {
                let code = errno
                if code == EINTR { continue }
                if code != EAGAIN && code != EWOULDBLOCK { failure() }
                return
            }
            let ip = UInt32(bigEndian: peer.sin_addr.s_addr)
            guard count > 0, count < bytes.count, peer.sin_port != 0, lan.accepts(ip) else { continue }
            if ip != previousIP {
                previousIP = ip
                previousHost = LocalLAN.format(ip)
            }
            process(Data(bytes.prefix(count)), previousHost) { packet in
                packet.withUnsafeBytes { buf in
                    withUnsafePointer(to: &peer) { ptr in
                        ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                            _ = Darwin.sendto(descriptor, buf.baseAddress, buf.count, MSG_DONTWAIT, $0, length)
                        }
                    }
                }
            }
        }
    }
}

struct ReceiverState: Equatable {
    var enabled = false
    var addresses: [String] = []
    var invite: ReceiverInvite?
    var sources: [ReceiverSource] = []
    var playing: Set<String> = []
    var route = ""
    var issue = ""
    var audioIssue = ""
    var networkIssue = ""
    var bonjourFailed = false
    var streams: [String: StreamStats] = [:]
    var media: [String: RemoteTrack] = [:]
    var playback: [String: PlaybackStats] = [:]
    var outputMs = 0
    var maxOutputGapMs = 0
    var sampledAt: TimeInterval = 0
}

/// Session state, control packets and incoming audio always use one serial queue.
/// Only changes that affect the view are published to the main thread.
final class ReceiverService {
    private let queue = DispatchQueue(label: "local.audiodelivery.receive", qos: .userInitiated)
    private let server = ReceiverProtocol()
    private let mixer = PlaybackMixer()
    private let advertisement = ReceiverAdvertisement()
    private var observing = false
    private var sampling = false
    private var sampleGeneration = 0
    private var sockets: [ReceiverSocket] = []
    private var monitor: NWPathMonitor?
    private var timer: DispatchSourceTimer?
    private var state = ReceiverState()
    private var previous: ReceiverState?
    private var nextCheck: TimeInterval = 0
    private var loaded = false
    private var now: TimeInterval { ProcessInfo.processInfo.systemUptime }
    var onState: ((ReceiverState) -> Void)?

    init() {
        server.onPairingChange = { [weak self] in
            guard let self else { return }
            self.reloadLevels()
            self.publish()
        }
        server.onPairingError = { [weak self] message in
            self?.state.issue = message
            self?.publish()
        }
        advertisement.onFailure = { [weak self] failed in
            self?.queue.async { [weak self] in
                guard let self, self.state.enabled else { return }
                self.state.bonjourFailed = failed
                self.publish()
            }
        }
        server.onPCM = { [weak self] id, sequence, pcm, progress in
            guard let self, self.state.enabled else { return }
            self.mixer.push(id: id, sequence: sequence, pcm: pcm, volume: self.levels[id] ?? 100,
                            progress: progress)
        }
        server.onEnd = { [weak self] id in self?.mixer.remove(id: id) }
        mixer.onRoute = { [weak self] route in
            self?.queue.async { [weak self] in
                guard let self, self.state.enabled else { return }
                self.state.route = route
                self.publish()
            }
        }
        mixer.onError = { [weak self] message in
            self?.queue.async { [weak self] in
                guard let self, self.state.enabled else { return }
                self.state.audioIssue = message
                self.publish()
            }
        }
    }

    deinit {
        monitor?.cancel()
        timer?.cancel()
        mixer.stop()
    }

    private var levels: [String: Int] = [:]
    private func reloadLevels() {
        levels = Dictionary(uniqueKeysWithValues: server.sources.map { ($0.id, $0.volume) })
    }

    private func load() throws {
        guard !loaded else { return }
        try server.load()
        loaded = true
        reloadLevels()
    }

    func restore() {
        queue.async {
            do { try self.load() } catch { self.state.issue = error.localizedDescription }
            self.publish()
        }
    }

    func namesChanged() {
        queue.async {
            self.server.namesChanged()
            self.publish()
        }
    }

    func enable(_ enabled: Bool) {
        queue.async {
            // Always finish a toggle, even when a repeated attempt yields the same error.
            self.previous = nil
            self.state.issue = ""
            if enabled && !self.state.enabled {
                do {
                    try self.load()
                    self.start()
                } catch { self.state.issue = error.localizedDescription }
            } else if !enabled {
                self.stop()
            }
            self.publish()
        }
    }

    func foreground() {
        queue.async {
            guard self.state.enabled else { return }
            self.mixer.foreground()
            self.server.tick(now: self.now)
            self.checkNetwork()
        }
    }

    func send(_ command: DeckCommand, to source: String, session: UUID) {
        queue.async {
            guard self.state.enabled else { return }
            self.server.send(command, to: source, session: session, at: self.now)
        }
    }

    func observe(_ active: Bool) {
        queue.async {
            self.observing = active
            if active { self.sample(force: true) }
        }
    }

    private func sample(force: Bool = false) {
        guard observing, state.enabled, !sampling,
              force || now - state.sampledAt >= 1 else { return }
        sampling = true
        let generation = sampleGeneration
        mixer.snapshot { [weak self] tracks, outputMs, maxGap in
            self?.queue.async { [weak self] in
                guard let self, self.sampleGeneration == generation else { return }
                self.sampling = false
                guard self.observing, self.state.enabled else { return }
                self.state.streams = self.server.streamStats
                self.state.playback = tracks
                self.state.outputMs = outputMs
                self.state.maxOutputGapMs = maxGap
                self.state.sampledAt = self.now
                self.publish()
            }
        }
    }

    func decide(_ id: String, allow: Bool, replacing: String? = nil) {
        queue.async {
            guard self.state.enabled, self.server.invite?.id == id else { return }
            self.state.issue = ""
            do {
                try self.server.decide(id: id, allow: allow, replacing: replacing, now: self.now)
            } catch {
                try? self.server.decide(id: id, allow: false, now: self.now)
                self.state.issue = error.localizedDescription
            }
            self.publish()
        }
    }

    func volume(_ id: String, percent: Int) {
        queue.async {
            guard self.levels[id] != nil else { return }
            let value = min(100, max(0, percent))
            self.state.issue = ""
            do {
                try self.server.setVolume(id: id, percent: value)
                self.levels[id] = value
                self.mixer.setVolume(id: id, percent: value)
            } catch { self.state.issue = error.localizedDescription }
            self.publish()
        }
    }

    func move(_ change: SourceMove) {
        queue.async {
            self.state.issue = ""
            do { try self.server.move(change) }
            catch { self.state.issue = error.localizedDescription }
            // Reconcile the immediate UI move even on a failed or stale drop.
            self.previous = nil
            self.publish()
        }
    }

    func forget(_ id: String) {
        queue.async {
            self.state.issue = ""
            do {
                try self.server.forget(id: id)
                self.levels.removeValue(forKey: id)
            } catch { self.state.issue = error.localizedDescription }
            self.publish()
        }
    }

    private func start() {
        state.enabled = true
        let path = NWPathMonitor()
        monitor = path
        path.pathUpdateHandler = { [weak self, weak path] _ in
            guard let self, let path, self.monitor === path else { return }
            self.checkNetwork()
        }
        path.start(queue: queue)
        let clock = DispatchSource.makeTimerSource(queue: queue)
        clock.schedule(deadline: .now(), repeating: .milliseconds(350), leeway: .milliseconds(45))
        clock.setEventHandler { [weak self] in
            guard let self, self.state.enabled else { return }
            self.server.tick(now: self.now)
            self.sample()
            if self.now >= self.nextCheck { self.checkNetwork() }
            else { self.publish() }
        }
        timer = clock
        clock.resume()
    }

    private func resetStreams() {
        // A pending mixer snapshot belongs to the old sessions, even when the
        // same devices reconnect before the next diagnostics refresh.
        sampleGeneration &+= 1
        sampling = false
        server.reset()
        state.streams.removeAll()
        state.playback.removeAll()
        state.outputMs = 0
        state.maxOutputGapMs = 0
        state.sampledAt = 0
    }

    private func stop() {
        state.enabled = false
        advertisement.update(nil)
        state.bonjourFailed = false
        monitor?.cancel()
        monitor = nil
        timer?.cancel()
        timer = nil
        sockets.removeAll()
        resetStreams()
        mixer.stop()
        state.audioIssue = ""
        state.networkIssue = ""
        state.route = ""
    }

    private func checkNetwork() {
        guard state.enabled else { return }
        let networks = LocalLAN.available()
        let hadSockets = !sockets.isEmpty
        sockets.removeAll { !networks.contains($0.lan) }
        // A hotspot and Wi-Fi can coexist. Losing one interface must not drop
        // streams on the other. The usual heartbeat expires unreachable senders.
        if hadSockets && sockets.isEmpty { resetStreams() }
        state.networkIssue = ""
        for lan in networks where !sockets.contains(where: { $0.lan == lan }) {
            do {
                let socket = try ReceiverSocket(lan, on: queue, process: { [weak self] data, host, reply in
                    guard let self, self.state.enabled else { return }
                    self.server.handle(data, host: host, now: self.now, reply: reply)
                }, failure: { [weak self] in
                    self?.socketFailed(lan)
                })
                sockets.append(socket)
            } catch { if sockets.isEmpty { state.networkIssue = error.localizedDescription } }
        }
        if !sockets.isEmpty { state.networkIssue = "" }
        advertisement.update(sockets.isEmpty ? nil : server.receiverID)
        nextCheck = now + (sockets.isEmpty ? 2 : 5)
        publish()
    }

    private func socketFailed(_ lan: LocalLAN) {
        sockets.removeAll { $0.lan == lan }
        if sockets.isEmpty {
            advertisement.update(nil)
            resetStreams()
            state.networkIssue = "Восстанавливаем приём…"
        }
        nextCheck = now + 1
        publish()
    }

    private func publish() {
        state.invite = server.invite
        state.addresses = sockets.map { $0.lan.address }
        state.sources = server.sources
        state.playing = server.playing(at: now)
        state.media = server.media(at: now)
        guard previous != state else { return }
        previous = state
        let snapshot = state
        DispatchQueue.main.async { [weak self] in self?.onState?(snapshot) }
    }
}
