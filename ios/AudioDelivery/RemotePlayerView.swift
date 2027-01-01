import SwiftUI
import UIKit

struct RemotePlayerView: View {
    let sourceID: String
    let track: RemoteTrack
    let service: ReceiverService
    let accent: Color
    @State private var expanded = true
    private var info: TrackInfo { track.info }

    private var title: String {
        if info.title.isEmpty { return "Название неизвестно" }
        return info.artist.isEmpty ? info.title : "\(info.artist) — \(info.title)"
    }

    private var expandable: Bool { info.duration > 0 || info.flags & 30 != 0 }

    var body: some View {
        VStack(spacing: 8) {
            Button {
                withAnimation(.easeOut(duration: 0.18)) { expanded.toggle() }
            } label: {
                HStack(spacing: 10) {
                    VStack(alignment: .leading, spacing: 3) {
                        Text(verbatim: title)
                            .font(info.title.isEmpty ? .subheadline : .subheadline.weight(.semibold))
                            .foregroundStyle(info.title.isEmpty ? Color.secondary : Color.primary)
                            .lineLimit(2).multilineTextAlignment(.leading)
                        if !info.app.isEmpty {
                            Text(verbatim: info.app).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                        }
                    }
                    Spacer(minLength: 0)
                    if expandable {
                        Image(systemName: expanded ? "chevron.up" : "chevron.down")
                            .font(.caption.bold()).foregroundStyle(.secondary)
                    }
                }
                .frame(minHeight: 40).contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .disabled(!expandable)
            if expanded && expandable {
                if info.duration > 0 {
                    TrackPosition(track: track) { send(.seek, $0) }
                        .id(info.track)
                }
                if info.flags & 30 != 0 {
                    HStack(spacing: 24) {
                        if info.supports(.previous) {
                            key(.previous, "backward.end.fill", "Предыдущий трек")
                        }
                        if info.playing && info.supports(.pause) {
                            key(.pause, "pause.fill", "Пауза", true)
                        } else if !info.playing && info.supports(.play) {
                            key(.play, "play.fill", "Воспроизвести", true)
                        }
                        if info.supports(.next) {
                            key(.next, "forward.end.fill", "Следующий трек")
                        }
                    }
                }
            }
        }
    }

    private func key(_ action: DeckAction, _ icon: String, _ label: String, _ primary: Bool = false) -> some View {
        Button { send(action) } label: {
            Image(systemName: icon)
                .font(.title3.weight(.semibold))
                .frame(width: 44, height: 44)
                .background(accent.opacity(primary ? 0.11 : 0), in: Circle())
                .contentShape(Circle())
        }
        .accessibilityLabel(label)
    }

    private func send(_ action: DeckAction, _ value: Int = 0) {
        let command = DeckCommand(track: info.track, action: action, value: value)
        service.send(command, to: sourceID, session: track.session)
    }
}

private struct TrackPosition: View {
    let track: RemoteTrack
    let seek: (Int) -> Void
    @State private var draft: Int?
    @State private var preview: SeekPreview?

    var body: some View {
        TimelineView(.periodic(from: .now, by: 1)) { _ in
            let now = ProcessInfo.processInfo.systemUptime
            let end = Double(track.info.duration)
            let current = preview?.position(for: track, at: now) ?? track.position(at: now)
            let value = min(end, Double(draft ?? current))
            VStack(spacing: 1) {
                if track.info.supports(.seek) {
                    PlaybackSlider(value: value, end: end, label: clock(value), draft: $draft) { target in
                        draft = nil
                        preview = SeekPreview(target: target, at: ProcessInfo.processInfo.systemUptime)
                        seek(target)
                    }
                    .frame(height: 36)
                    .onDisappear {
                        draft = nil
                        preview = nil
                    }
                    .onChange(of: track) { _, latest in
                        if preview?.position(for: latest, at: ProcessInfo.processInfo.systemUptime) == nil {
                            preview = nil
                        }
                    }
                } else {
                    ProgressView(value: value, total: end).padding(.vertical, 9)
                }
                HStack {
                    Text(clock(value))
                    Spacer()
                    Text(clock(end))
                }
                .font(.caption.monospacedDigit()).foregroundStyle(.secondary)
            }
        }
    }

    private func clock(_ ms: Double) -> String {
        let sec = Int(ms) / 1000
        return sec >= 3600 ? String(format: "%d:%02d:%02d", sec / 3600, sec / 60 % 60, sec % 60)
                           : String(format: "%d:%02d", sec / 60, sec % 60)
    }
}

/// Read the final position from the control itself, before the next timeline
/// tick or metadata refresh can overwrite it. No deferred SwiftUI editing task.
private struct PlaybackSlider: UIViewRepresentable {
    let value: Double
    let end: Double
    let label: String
    @Binding var draft: Int?
    let commit: (Int) -> Void

    func makeUIView(context: Context) -> Scrubber {
        let slider = Scrubber()
        slider.accessibilityLabel = "Позиция воспроизведения"
        slider.setContentHuggingPriority(.defaultLow, for: .horizontal)
        slider.addTarget(slider, action: #selector(Scrubber.changed), for: .valueChanged)
        return slider
    }

    func updateUIView(_ slider: Scrubber, context: Context) {
        slider.onPreview = { draft = $0 }
        slider.onCommit = { commit(min(Int(end), max(0, $0))) }
        slider.accessibilityValue = label
        guard !slider.scrubbing else { return }
        slider.maximumValue = Float(end)
        slider.value = Float(value)
    }

    final class Scrubber: UISlider {
        var onPreview: ((Int?) -> Void)?
        var onCommit: ((Int) -> Void)?
        private(set) var scrubbing = false
        private var position: Int { Int(value.rounded()) }

        override func beginTracking(_ touch: UITouch, with event: UIEvent?) -> Bool {
            scrubbing = true
            let point = touch.location(in: self)
            let track = trackRect(forBounds: bounds)
            let thumb = thumbRect(forBounds: bounds, trackRect: track, value: value)
            let previous = value
            if track.width > thumb.width, !thumb.insetBy(dx: -6, dy: -10).contains(point) {
                let part = (point.x - track.minX - thumb.width / 2) / (track.width - thumb.width)
                value = maximumValue * Float(min(1, max(0, part)))
            }
            guard super.beginTracking(touch, with: event) else {
                value = previous
                scrubbing = false
                return false
            }
            onPreview?(position)
            return true
        }

        @objc func changed() {
            if scrubbing { onPreview?(position) }
            else { onCommit?(position) } // VoiceOver / keyboard
        }

        override func endTracking(_ touch: UITouch?, with event: UIEvent?) {
            super.endTracking(touch, with: event)
            guard scrubbing else { return }
            scrubbing = false
            onCommit?(position)
        }

        override func cancelTracking(with event: UIEvent?) {
            super.cancelTracking(with: event)
            scrubbing = false
            onPreview?(nil)
        }
    }
}
