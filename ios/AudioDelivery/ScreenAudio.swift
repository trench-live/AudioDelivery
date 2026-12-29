import AVFoundation
import CoreMedia
import Foundation
import ScreenCaptureKit

/// The system picker and stream lifecycle run on the main thread. Each capture
/// gets a fresh audio output so partial packets cannot cross session boundaries.
@available(iOS 27.0, *)
final class ScreenAudio: NSObject, SCContentSharingPickerObserver, SCStreamDelegate {
    var onPCM: ((Data) -> Void)?
    var onStarted: (() -> Void)?
    var onStopped: ((String?) -> Void)?

    private let picker = SCContentSharingPicker.shared
    private var selecting = false
    private var current: SCStream?
    private var output: StreamPCMOutput?
    private var volume: Float = 1

    override init() {
        super.init()
    }

    func setVolume(_ value: Float) {
        if !Thread.isMainThread {
            DispatchQueue.main.async { [weak self] in self?.setVolume(value) }
            return
        }
        volume = value.isFinite ? min(1, max(0, value)) : 0
        output?.setVolume(volume)
    }

    func start() {
        if !Thread.isMainThread {
            DispatchQueue.main.async { [weak self] in self?.start() }
            return
        }
        guard !selecting, current == nil else { return }
        guard picker.isAvailable else {
            onStopped?("Захват экрана недоступен на этом устройстве.")
            return
        }

        var options = SCContentSharingPickerConfiguration()
        options.showsMicrophoneControl = false
        options.showsCameraControl = false
        options.allowsChangingSelectedContent = false
        picker.defaultConfiguration = options
        selecting = true
        picker.add(self)
        picker.isActive = true
        picker.present(using: .display)
    }

    func stop() {
        if !Thread.isMainThread {
            DispatchQueue.main.async { [weak self] in self?.stop() }
            return
        }
        finish(nil)
    }

    func contentSharingPicker(_ picker: SCContentSharingPicker, didCancelFor stream: SCStream?) {
        DispatchQueue.main.async { [weak self] in
            guard let self, self.selecting, stream == nil else { return }
            self.finish(nil)
        }
    }

    func contentSharingPickerStartDidFailWithError(_ error: Error) {
        DispatchQueue.main.async { [weak self] in
            guard let self, self.selecting else { return }
            self.finish(self.reason(for: error))
        }
    }

    func contentSharingPicker(_ picker: SCContentSharingPicker,
                              didUpdateWith filter: SCContentFilter, for stream: SCStream?) {
        DispatchQueue.main.async { [weak self] in
            guard let self, self.selecting, stream == nil else { return }
            guard filter.style == .display else {
                self.finish("Для передачи звука других приложений выберите весь экран.")
                return
            }
            self.begin(filter)
        }
    }

    private func begin(_ filter: SCContentFilter) {
        let config = SCStreamConfiguration()
        config.capturesAudio = true
        config.captureMicrophone = false
        config.excludesCurrentProcessAudio = true
        config.sampleRate = 48_000
        config.channelCount = 2

        let stream = SCStream(filter: filter, configuration: config, delegate: self)
        let audio = StreamPCMOutput(volume: volume, send: onPCM) { [weak self, weak stream] in
            DispatchQueue.main.async {
                guard let self, let stream, self.current === stream else { return }
                self.finish("Не удалось преобразовать звук в стерео 48 кГц.")
            }
        }
        selecting = false
        current = stream
        output = audio
        do {
            // Register only system audio. No screen, recording, or microphone outputs.
            try stream.addStreamOutput(audio, type: .audio, sampleHandlerQueue: audio.queue)
        } catch {
            finish(reason(for: error), stopStream: false)
            return
        }
        stream.startCapture { [weak self] error in
            DispatchQueue.main.async {
                guard let self, self.current === stream else {
                    // Stop may have been pressed while the system started the capture.
                    if error == nil { stream.stopCapture(completionHandler: nil) }
                    return
                }
                if let error {
                    self.finish(self.reason(for: error), stopStream: false)
                } else {
                    self.onStarted?()
                }
            }
        }
    }

    func stream(_ stream: SCStream, didStopWithError error: Error) {
        DispatchQueue.main.async { [weak self] in
            guard let self, self.current === stream else { return }
            self.finish(self.reason(for: error), stopStream: false)
        }
    }

    private func reason(for error: Error) -> String? {
        if let captureError = error as? SCStreamError {
            switch captureError.code {
            case .userStopped, .systemStoppedStream, .userDeclined:
                return nil
            default:
                break
            }
        }
        return error.localizedDescription
    }

    private func finish(_ message: String?, stopStream: Bool = true) {
        guard selecting || current != nil else { return }
        selecting = false
        let stream = current
        current = nil
        picker.remove(self)
        picker.isActive = false
        if let output {
            output.invalidate()
            try? stream?.removeStreamOutput(output, type: .audio)
        }
        output = nil
        if stopStream { stream?.stopCapture(completionHandler: nil) }
        onStopped?(message)
    }
}

@available(iOS 27.0, *)
private final class StreamPCMOutput: NSObject, SCStreamOutput {
    let queue = DispatchQueue(label: "AudioDelivery.screen-audio", qos: .userInteractive)
    private let failed: () -> Void
    private var send: ((Data) -> Void)?
    private var converter: AVAudioConverter?
    private var converted: AVAudioPCMBuffer?
    private var gain: Float
    private var target: Float
    private var rampFrames = 0
    private static let framesPerPacket = 240
    private var packet = [Int16](repeating: 0, count: StreamPCMOutput.framesPerPacket * 2)
    private var offset = 0

    init(volume: Float, send: ((Data) -> Void)?, failed: @escaping () -> Void) {
        self.gain = volume
        self.target = volume
        self.send = send
        self.failed = failed
        super.init()
    }

    func setVolume(_ value: Float) {
        queue.async {
            self.target = value
            self.rampFrames = Self.framesPerPacket
        }
    }

    func invalidate() {
        queue.async { self.send = nil }
    }

    func stream(_ stream: SCStream, didOutputSampleBuffer sample: CMSampleBuffer,
                of type: SCStreamOutputType) {
        guard type == .audio, send != nil, sample.isValid, CMSampleBufferDataIsReady(sample),
              CMSampleBufferGetNumSamples(sample) > 0 else { return }
        do {
            guard let description = sample.formatDescription,
                  let asbd = CMAudioFormatDescriptionGetStreamBasicDescription(description),
                  asbd.pointee.mFormatID == kAudioFormatLinearPCM,
                  let format = AVAudioFormat(streamDescription: asbd) else { throw AudioError.format }

            try sample.withAudioBufferList { buffers, _ in
                guard let pcm = AVAudioPCMBuffer(pcmFormat: format,
                                                 bufferListNoCopy: buffers.unsafePointer) else {
                    throw AudioError.format
                }
                // Consume borrowed buffers synchronously, inside their Core Media lifetime.
                try append(stereo(pcm))
            }
        } catch {
            send = nil
            failed()
        }
    }

    private enum AudioError: Error { case format }

    private func stereo(_ input: AVAudioPCMBuffer) throws -> AVAudioPCMBuffer {
        let format = input.format
        if format.isStandard && !format.isInterleaved && format.channelCount == 2 && format.sampleRate == 48_000 {
            converter = nil
            return input
        }
        if converter?.inputFormat != format {
            guard let outputFormat = AVAudioFormat(standardFormatWithSampleRate: 48_000, channels: 2),
                  let next = AVAudioConverter(from: format, to: outputFormat) else { throw AudioError.format }
            converter = next
            converted = nil
        }
        guard let converter, format.sampleRate > 0 else { throw AudioError.format }
        let capacity = AVAudioFrameCount(ceil(Double(input.frameLength) * 48_000 / format.sampleRate)) + 64
        if (converted?.frameCapacity ?? 0) < capacity {
            converted = AVAudioPCMBuffer(pcmFormat: converter.outputFormat, frameCapacity: capacity)
        }
        guard let converted else { throw AudioError.format }
        converted.frameLength = 0
        var supplied = false
        let status = converter.convert(to: converted, error: nil) { _, state in
            if supplied {
                state.pointee = .noDataNow
                return nil
            }
            supplied = true
            state.pointee = .haveData
            return input
        }
        guard status != .error else { throw AudioError.format }
        return converted
    }

    private func append(_ pcm: AVAudioPCMBuffer) throws {
        guard let channels = pcm.floatChannelData else { throw AudioError.format }
        for frame in 0..<Int(pcm.frameLength) {
            if rampFrames > 0 {
                gain += (target - gain) / Float(rampFrames)
                rampFrames -= 1
            }
            for channel in 0..<2 {
                let value = channels[channel][frame] * gain
                let bounded = value.isFinite ? min(1, max(-1, value)) : 0
                packet[offset] = Int16(clamping: Int((bounded * 32_768).rounded())).littleEndian
                offset += 1
            }
            if offset == packet.count {
                send?(packet.withUnsafeBytes { Data($0) })
                offset = 0
            }
        }
    }
}
