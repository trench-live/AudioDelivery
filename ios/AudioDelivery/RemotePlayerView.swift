import SwiftUI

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
    @State private var dragging = false

    var body: some View {
        TimelineView(.periodic(from: .now, by: 1)) { _ in
            let now = ProcessInfo.processInfo.systemUptime
            let end = Double(track.info.duration)
            let current = preview?.position(for: track, at: now) ?? track.position(at: now)
            let value = min(end, Double(draft ?? current))
            VStack(spacing: 1) {
                if track.info.supports(.seek) {
                    Slider(value: Binding(get: { value }, set: { draft = Int($0.rounded()) }),
                           in: 0...end, onEditingChanged: { dragging = $0 })
                    .accessibilityLabel("Позиция воспроизведения")
                    .accessibilityValue(clock(value))
                    // A setter may run on either side of the editing callbacks.
                    // Coalesce both orders, including taps and VoiceOver, into one seek.
                    .task(id: dragging ? nil : draft) {
                        guard !dragging, let target = draft else { return }
                        do { try await Task.sleep(nanoseconds: 45_000_000) } catch { return }
                        guard !Task.isCancelled, !dragging, draft == target else { return }
                        draft = nil
                        preview = SeekPreview(target: target, at: ProcessInfo.processInfo.systemUptime)
                        seek(target)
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
