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
    private var interrupted = false
    private var ownsSession = false
    private var retryAt: TimeInterval = 0
    private var lastRender: TimeInterval = 0
    private var route = ""
    private var errorText = ""
    private var now: TimeInterval { ProcessInfo.processInfo.systemUptime }

    func push(id: String, sequence: Int, pcm: Data, volume: Int) {
        // A slow route activation must not block UDP acknowledgements or retain
        // an arbitrary amount of incoming data while iOS switches hardware.
        guard pcm.count == PlaybackBuffer.packetBytes, pending.wait(timeout: .now()) == .success else { return }
        let arrival = now
        worker.async {
            defer { self.pending.signal() }
            guard !self.interrupted, self.now - arrival < 0.3 else { return }
            let track = self.tracks[id] ?? PlaybackBuffer()
            self.tracks[id] = track
            track.volume = volume
            track.push(pcm, sequence: sequence, at: arrival)
            if self.monitor == nil { self.beginMonitoring() }
            if self.output == nil && track.ready(at: arrival) { self.startIfReady() }
        }
    }

    func setVolume(id: String, percent: Int) {
        worker.async { self.tracks[id]?.volume = percent }
    }

    func remove(id: String) {
        worker.async {
            self.tracks.removeValue(forKey: id)
            if self.tracks.isEmpty && !self.interrupted { self.close() }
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
        let timer = DispatchSource.makeTimerSource(queue: worker)
        timer.schedule(deadline: .now() + .milliseconds(100), repeating: .milliseconds(100),
                       leeway: .milliseconds(10))
        timer.setEventHandler { [weak self] in self?.checkOutput() }
        monitor = timer
        timer.resume()

        let center = NotificationCenter.default
        observers.append(center.addObserver(forName: AVAudioSession.interruptionNotification,
                                            object: nil, queue: nil) { [weak self] note in
            guard let raw = note.userInfo?[AVAudioSessionInterruptionTypeKey] as? UInt,
                  let type = AVAudioSession.InterruptionType(rawValue: raw) else { return }
            let flags = note.userInfo?[AVAudioSessionInterruptionOptionKey] as? UInt ?? 0
            let resume = AVAudioSession.InterruptionOptions(rawValue: flags).contains(.shouldResume)
            self?.worker.async { [weak self] in self?.interruption(type, resume: resume) }
        })
        observers.append(center.addObserver(forName: AVAudioSession.routeChangeNotification,
                                            object: nil, queue: nil) { [weak self] _ in
            self?.worker.async { [weak self] in
                guard let self, let output = self.output else { return }
                if output.routeID != AVAudioSession.sharedInstance().currentRoute.outputs.first?.uid {
                    self.rebuild()
                }
            }
        })
        observers.append(center.addObserver(forName: AVAudioSession.mediaServicesWereResetNotification,
                                            object: nil, queue: nil) { [weak self] _ in
            self?.worker.async { [weak self] in
                guard let self, self.monitor != nil else { return }
                self.ownsSession = false
                self.rebuild()
            }
        })
    }

    private func interruption(_ type: AVAudioSession.InterruptionType, resume: Bool) {
        guard monitor != nil else { return }
        if type == .began {
            guard ownsSession else { return }
            interrupted = true
            ownsSession = false
            rebuild()
            report("Воспроизведение приостановлено iOS.")
        } else if type == .ended && interrupted {
            interrupted = !resume
            if resume {
                close()
            } else {
                report("Воспроизведение приостановлено. Выключите и включите приём.")
            }
        }
    }

    private func checkOutput() {
        guard !interrupted else { return }
        let time = now
        tracks = tracks.filter { time - $0.value.lastArrival < 0.5 }
        // Only a live stream can hold the audio session. A receiver waiting
        // for guests should not interrupt other apps or play idle silence.
        guard !tracks.isEmpty else { close(); return }
        if let output {
            if !output.engine.isRunning || time - lastRender > 0.5 { rebuild() }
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
            graph.player.play()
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
                self.lastRender = self.now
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
        tracks.removeAll()
        retryAt = now + 0.08
    }

    private func releaseSession() {
        if ownsSession {
            try? AVAudioSession.sharedInstance().setActive(false, options: [.notifyOthersOnDeactivation])
            ownsSession = false
        }
    }

    private func close() {
        monitor?.cancel()
        monitor = nil
        for observer in observers { NotificationCenter.default.removeObserver(observer) }
        observers.removeAll()
        detach()
        releaseSession()
        interrupted = false
        tracks.removeAll()
        retryAt = 0
        report("")
    }

    private enum PlaybackError: Error { case unavailable }

    private final class Output {
        let engine = AVAudioEngine()
        let player = AVAudioPlayerNode()
        let routeID = AVAudioSession.sharedInstance().currentRoute.outputs.first?.uid
        var buffers: [AVAudioPCMBuffer] = []

        init() throws {
            let hardware = engine.outputNode.outputFormat(forBus: 0)
            guard hardware.channelCount > 0, hardware.sampleRate > 0,
                  let format = AVAudioFormat(standardFormatWithSampleRate: 48_000, channels: 2)
            else { throw PlaybackError.unavailable }
            // The main mixer handles sample-rate and channel conversion for each route.
            engine.attach(player)
            engine.connect(player, to: engine.mainMixerNode, format: format)
            let capacity = AVAudioFrameCount(2 * PlaybackBuffer.frames)
            for _ in 0..<4 {
                guard let block = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: capacity)
                else { throw PlaybackError.unavailable }
                block.frameLength = capacity
                buffers.append(block)
            }
            engine.prepare()
        }
    }
}
