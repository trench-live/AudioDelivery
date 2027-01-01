import AVFoundation
import Foundation

/// Network input and playback use different queues. All track state, mixing and
/// AVFoundation control live on the worker. The audio callback only posts work.
final class PlaybackMixer {
    var onError: ((String) -> Void)?
    var onRoute: ((String) -> Void)?

    private let worker = DispatchQueue(label: "local.audiodelivery.playback", qos: .userInteractive)
    private let pending = DispatchSemaphore(value: 192)
    private var tracks = [String: PlaybackBuffer]()
    private var output: Output?
    private var limiter = StereoLimiter()
    private var observers: [NSObjectProtocol] = []
    private var configObserver: NSObjectProtocol?
    private var monitor: DispatchSourceTimer?
    private var monitorGeneration = 0
    private var acceptAfter: TimeInterval = 0
    private var interrupted = false
    private var ownsSession = false
    private var retryAt: TimeInterval = 0
    private var lastRender: TimeInterval = 0
    private var maxOutputGapMs = 0
    private var route = ""
    private var errorText = ""
    private var now: TimeInterval { ProcessInfo.processInfo.systemUptime }

    func push(id: String, sequence: Int, pcm: Data, volume: Int, progress: PlaybackProgress) {
        // A slow route activation must not block UDP acknowledgements or retain
        // an arbitrary amount of incoming data while iOS switches hardware.
        guard pcm.count == PlaybackBuffer.packetBytes, pending.wait(timeout: .now()) == .success else { return }
        let arrival = now
        worker.async {
            defer { self.pending.signal() }
            guard !self.interrupted, arrival >= self.acceptAfter, self.now - arrival < 0.3 else { return }
            let track: PlaybackBuffer
            if let active = self.tracks[id], active.progress === progress {
                track = active
            } else {
                track = PlaybackBuffer(progress: progress)
                self.tracks[id] = track
            }
            track.volume = volume
            track.push(pcm, sequence: sequence, at: arrival)
            if self.monitor == nil { self.beginMonitoring() }
            if self.output == nil && track.ready(at: arrival) { self.startIfReady() }
        }
    }

    func setVolume(id: String, percent: Int) {
        worker.async { self.tracks[id]?.volume = percent }
    }

    /// Low-rate observation only. Never synchronously wait on audio from the UI or UDP queue.
    func snapshot(_ receive: @escaping ([String: PlaybackStats], Int, Int) -> Void) {
        worker.async {
            var outputMs = 0
            if let graph = self.output, graph.engine.isRunning {
                // Scheduled audio plus the downstream route estimate. Capture and
                // transit are not measurable from the receiver's clock alone.
                let latency = graph.player.outputPresentationLatency
                outputMs = graph.buffers.count * 10
                if latency.isFinite && latency > 0 && latency < 30 {
                    outputMs += Int((latency * 1000).rounded())
                }
            }
            receive(self.tracks.mapValues { $0.stats }, outputMs, self.maxOutputGapMs)
        }
    }

    func foreground() {
        worker.async {
            guard self.monitor != nil, !self.interrupted else { return }
            self.retryAt = 0
            self.checkOutput(checkRoute: true)
        }
    }

    func remove(id: String) {
        worker.async {
            self.tracks.removeValue(forKey: id)
            if self.tracks.isEmpty { self.close() }
        }
    }

    func stop() { worker.async { self.close() } }

    deinit { close() }

    private func report(_ message: String) {
        guard errorText != message else { return }
        errorText = message
        onError?(message)
    }

    private func setRoute(_ value: String) {
        guard route != value else { return }
        route = value
        onRoute?(value)
    }

    private func beginMonitoring() {
        // Removing a notification observer does not cancel work already queued
        // on the mixer. An old interruption must not stop a new session.
        let generation = monitorGeneration
        let timer = DispatchSource.makeTimerSource(queue: worker)
        timer.schedule(deadline: .now() + .milliseconds(100), repeating: .milliseconds(100),
                       leeway: .milliseconds(10))
        timer.setEventHandler { [weak self] in
            guard let self, self.monitorGeneration == generation else { return }
            self.checkOutput()
        }
        monitor = timer
        timer.resume()

        let center = NotificationCenter.default
        observers.append(center.addObserver(forName: AVAudioSession.didBecomeInactiveNotification,
                                            object: nil, queue: nil) { [weak self] note in
            guard let context = note.userInfo?[AVAudioSession.deactivationContextKey]
                    as? AVAudioSession.DeactivationContext, context.source == .system else { return }
            let wasInterrupted = context.interruptionContext != nil
            self?.worker.async { [weak self] in
                guard let self, self.monitorGeneration == generation, self.ownsSession else { return }
                self.ownsSession = false
                self.rebuild()
                // A system deactivation without an interruption has no matching
                // resume recommendation to wait for. Reopen on fresh audio.
                guard wasInterrupted else { return }
                self.interrupted = true
                self.report("Воспроизведение приостановлено iOS.")
            }
        })
        observers.append(center.addObserver(forName: AVAudioSession.resumptionRecommendationNotification,
                                            object: nil, queue: nil) { [weak self] note in
            guard let context = note.userInfo?[AVAudioSession.resumptionContextKey]
                    as? AVAudioSession.ResumptionContext else { return }
            let resume = context.recommendation == .shouldResume
            self?.worker.async { [weak self] in
                guard let self, self.monitorGeneration == generation, self.interrupted else { return }
                if resume {
                    self.interrupted = false
                    self.acceptAfter = self.now
                    self.retryAt = 0
                    self.report("")
                } else {
                    self.report("Воспроизведение приостановлено. Выключите и включите приём.")
                }
            }
        })
        observers.append(center.addObserver(forName: AVAudioSession.routeChangeNotification,
                                            object: nil, queue: nil) { [weak self] _ in
            self?.worker.async { [weak self] in
                guard let self, self.monitorGeneration == generation, let output = self.output else { return }
                if output.routeChanged { self.rebuild() }
            }
        })
        observers.append(center.addObserver(forName: AVAudioSession.mediaServicesWereResetNotification,
                                            object: nil, queue: nil) { [weak self] _ in
            self?.worker.async { [weak self] in
                guard let self, self.monitorGeneration == generation else { return }
                self.ownsSession = false
                self.rebuild()
            }
        })
    }

    private func checkOutput(checkRoute: Bool = false) {
        guard !interrupted else { return }
        let time = now
        // Only a live stream can hold the audio session. A receiver waiting
        // for guests should not interrupt other apps or play idle silence.
        guard tracks.values.contains(where: { time - $0.lastArrival < 0.5 }) else {
            close(keepStats: true)
            return
        }
        if let output {
            if !output.engine.isRunning || time - lastRender > 0.5 || (checkRoute && output.routeChanged) {
                rebuild()
            }
        } else {
            startIfReady()
        }
    }

    private func startIfReady() {
        let time = now
        guard !interrupted, output == nil, time >= retryAt,
              tracks.values.contains(where: { $0.ready(at: time) }) else { return }
        do {
            let session = AVAudioSession.sharedInstance()
            if !ownsSession {
                // Playback follows the user's system media route, including car
                // audio and A2DP, without selecting a telephony microphone.
                try session.setCategory(.playback, mode: .default, options: [.mixWithOthers])
                try? session.setPreferredIOBufferDuration(0.01)
                try session.setActive(true)
                ownsSession = true
            }
            let graph = try Output()
            try graph.engine.start()
            guard graph.engine.isRunning else { throw PlaybackError.unavailable }
            output = graph
            configObserver = NotificationCenter.default.addObserver(
                forName: .AVAudioEngineConfigurationChange, object: graph.engine, queue: nil
            ) { [weak self, weak graph] _ in
                self?.worker.async { [weak self, weak graph] in
                    guard let self, let graph, self.output === graph else { return }
                    self.rebuild()
                }
            }
            lastRender = now
            for index in graph.buffers.indices { submit(index, to: graph) }
            try graph.player.playAudio()
            setRoute(session.currentRoute.outputs.first?.portName ?? "Аудиовыход iPhone")
            report("")
        } catch {
            detach()
            releaseSession()
            retryAt = now + 1
            report("Не удалось запустить аудиовыход. Проверьте устройство воспроизведения.")
        }
    }

    private func submit(_ index: Int, to graph: Output) {
        let block = graph.buffers[index]
        guard let channels = block.floatChannelData else { return }
        let count = Int(block.frameLength)
        let left = channels[0], right = channels[1]
        left.update(repeating: 0, count: count)
        right.update(repeating: 0, count: count)
        let time = now
        for offset in stride(from: 0, to: count, by: PlaybackBuffer.frames) {
            for track in tracks.values {
                track.mix(left: left + offset, right: right + offset, at: time)
            }
        }
        limiter.process(left: left, right: right, count: count)
        graph.player.scheduleBuffer(block, at: nil, options: [], completionCallbackType: .dataRendered) {
            [weak self, weak graph] _ in
            self?.worker.async { [weak self, weak graph] in
                // Stopping the old player also completes its scheduled buffers.
                guard let self, let graph, self.output === graph else { return }
                let stamp = self.now
                self.maxOutputGapMs = max(self.maxOutputGapMs, Int(((stamp - self.lastRender) * 1000).rounded()))
                self.lastRender = stamp
                self.submit(index, to: graph)
            }
        }
    }

    private func detach() {
        if let configObserver { NotificationCenter.default.removeObserver(configObserver) }
        configObserver = nil
        let old = output
        output = nil
        old?.player.stop()
        old?.engine.stop()
        limiter = StereoLimiter()
        setRoute("")
    }

    private func rebuild() {
        detach()
        for track in tracks.values { track.discardPending() }
        // Discard packets queued on the worker during a blocking hardware switch.
        acceptAfter = now
        retryAt = acceptAfter + 0.04
    }

    private func releaseSession() {
        if ownsSession {
            try? AVAudioSession.sharedInstance().setActive(false, options: [.notifyOthersOnDeactivation])
            ownsSession = false
        }
    }

    private func close(keepStats: Bool = false) {
        monitorGeneration &+= 1
        monitor?.cancel()
        monitor = nil
        for observer in observers { NotificationCenter.default.removeObserver(observer) }
        observers.removeAll()
        detach()
        releaseSession()
        interrupted = false
        if keepStats {
            for track in tracks.values { track.discardPending() }
        } else {
            tracks.removeAll()
            maxOutputGapMs = 0
        }
        retryAt = 0
        report("")
    }

    private enum PlaybackError: Error { case unavailable }

    private final class Output {
        let engine = AVAudioEngine()
        let player = AVAudioPlayerNode()
        private let routeID = AVAudioSession.sharedInstance().currentRoute.outputs.first?.uid
        var routeChanged: Bool { routeID != AVAudioSession.sharedInstance().currentRoute.outputs.first?.uid }
        var buffers: [AVAudioPCMBuffer] = []

        init() throws {
            let hardware = engine.outputNode.outputFormat(forBus: 0)
            guard hardware.channelCount > 0, hardware.sampleRate > 0,
                  let format = AVAudioFormat(standardFormatWithSampleRate: 48_000, channels: 2)
            else { throw PlaybackError.unavailable }
            // The main mixer handles sample-rate and channel conversion for each route.
            engine.attach(player)
            try engine.connectNode(player, to: engine.mainMixerNode, format: format)
            let capacity = AVAudioFrameCount(2 * PlaybackBuffer.frames)
            // Leave two 10 ms blocks of headroom after a hardware render cycle.
            // Short routes get an extra 10 ms for late packets and repairs.
            let period = AVAudioSession.sharedInstance().ioBufferDuration
            let count = min(6, max(3, Int((period * 100).rounded(.up)) + 2))
            for _ in 0..<count {
                guard let block = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: capacity)
                else { throw PlaybackError.unavailable }
                block.frameLength = capacity
                buffers.append(block)
            }
            engine.prepare()
        }
    }
}
