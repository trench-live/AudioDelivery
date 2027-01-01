import SwiftUI
import AVKit

final class ReceiverModel: ObservableObject {
    @Published private(set) var state = ReceiverState()
    @Published private(set) var changing = false
    private var requested: Bool?
    let service = ReceiverService()

    init() {
        service.onState = { [weak self] value in
            guard let self else { return }
            self.state = value
            if self.requested == value.enabled || !value.issue.isEmpty {
                self.requested = nil
                self.changing = false
            }
        }
        service.restore()
    }

    func setEnabled(_ enabled: Bool) {
        guard !changing, enabled != state.enabled else { return }
        changing = true
        requested = enabled
        service.enable(enabled)
    }

    func move(_ change: SourceMove) {
        guard let reordered = change.applying(to: state.sources) else { return }
        state.sources = reordered
        service.move(change)
    }

    var status: String {
        if !state.enabled { return "Приём выключен" }
        if !state.audioIssue.isEmpty { return "Ошибка воспроизведения" }
        if !state.networkIssue.isEmpty { return "Проверьте сеть" }
        if state.addresses.isEmpty { return "Ждём Wi-Fi" }
        if state.playing.isEmpty { return "Ожидаем звук" }
        return state.route.isEmpty ? "Буферизация…" : "Принимаем звук"
    }
}

private struct RoutePicker: UIViewRepresentable {
    func makeUIView(context: Context) -> AVRoutePickerView {
        let picker = AVRoutePickerView(frame: .zero)
        picker.prioritizesVideoDevices = false
        picker.tintColor = .label
        picker.activeTintColor = .systemTeal
        return picker
    }
    func updateUIView(_ uiView: AVRoutePickerView, context: Context) {}
}

struct ReceiverControls: View {
    @ObservedObject var model: ReceiverModel
    let accent: Color
    let ownName: String
    let rename: (ReceiverSource) -> Void
    @State private var removing: ReceiverSource?
    private var state: ReceiverState { model.state }

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Toggle(isOn: Binding(get: { state.enabled }, set: model.setEnabled)) {
                Text("Принимать звук").font(.title3.bold())
            }
            .disabled(model.changing)

            if state.enabled {
                HStack(spacing: 12) {
                    Image(systemName: state.playing.isEmpty ? "antenna.radiowaves.left.and.right" : "waveform")
                        .foregroundStyle(accent).font(.title2).accessibilityHidden(true)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(model.status).font(.headline)
                        if !state.route.isEmpty {
                            Text(state.route).font(.subheadline).foregroundStyle(.secondary)
                        }
                    }
                    Spacer()
                    RoutePicker().frame(width: 44, height: 44)
                        .accessibilityLabel("Выбрать аудиовыход")
                }
                if !state.addresses.isEmpty {
                    Divider()
                    if state.bonjourFailed {
                        Text("Автопоиск недоступен. Подключитесь по IP-адресу.")
                            .font(.subheadline).foregroundStyle(.secondary)
                    } else if state.playing.isEmpty {
                        Text("Выберите «\(ownName)» на отправителе. Оставьте приложение открытым до начала воспроизведения.")
                            .font(.subheadline).foregroundStyle(.secondary)
                    }
                    DisclosureGroup("Адрес iPhone") {
                        ForEach(state.addresses, id: \.self) { address in
                            HStack {
                                Text(verbatim: address)
                                    .font(.system(.title2, design: .rounded).weight(.semibold))
                                    .monospacedDigit().foregroundStyle(accent)
                                    .textSelection(.enabled).lineLimit(1).minimumScaleFactor(0.7)
                                Spacer()
                                ShareLink(item: address) {
                                    Image(systemName: "square.and.arrow.up")
                                        .frame(width: 44, height: 36)
                                }
                                .accessibilityLabel("Поделиться адресом")
                            }
                        }
                    }.font(.subheadline)
                }
            } else {
                Text("Включите приём, чтобы слушать несколько устройств через iPhone или подключённую акустику.")
                    .font(.subheadline).foregroundStyle(.secondary)
            }
            issue(state.issue)
            issue(state.networkIssue)
            issue(state.audioIssue)
        }
        .card()
        .alert("Подключить источник?", isPresented: Binding(
            get: { state.invite != nil }, set: { _ in }
        ), presenting: state.invite) { invite in
            Button(invite.replacements.isEmpty ? "Подключить" : "Добавить отдельно") {
                model.service.decide(invite.id, allow: true)
            }
            ForEach(invite.replacements) { source in
                Button("Заменить «\(source.name)»", role: .destructive) {
                    model.service.decide(invite.id, allow: true, replacing: source.id)
                }
            }
            Button("Отклонить", role: .cancel) { model.service.decide(invite.id, allow: false) }
        } message: { invite in
            let hint = invite.replacements.isEmpty ? "" :
                "\n\nТакое имя уже есть. При замене старая связь перестанет работать, громкость сохранится."
            Text("\(invite.name)\n\n\(invite.code.prefix(3)) \(invite.code.suffix(3))\n\nСверьте код на обоих устройствах.\(hint)")
        }
        if !state.sources.isEmpty {
            VStack(alignment: .leading, spacing: 12) {
                Text("Источники").font(.title2.bold())
                ForEach(state.sources) { source in
                    SourceControl(source: source, playing: state.playing.contains(source.id), media: state.media[source.id],
                                  accent: accent, service: model.service, rename: { rename(source) }) {
                        removing = source
                    }
                }
                .reorderable()
            }
            .reorderContainer(for: ReceiverSource.self, isEnabled: state.sources.count > 1) { change in
                let anchor: String?
                switch change.destination.position {
                case .before(let id): anchor = id
                case .end: anchor = nil
                }
                model.move(SourceMove(ids: change.sources, before: anchor))
            }
            .confirmationDialog("Забыть источник?", isPresented: Binding(
                get: { removing != nil }, set: { if !$0 { removing = nil } }
            ), titleVisibility: .visible, presenting: removing) { source in
                Button("Забыть", role: .destructive) { model.service.forget(source.id) }
                Button("Отмена", role: .cancel) {}
            } message: { source in
                Text("Для подключения \(source.name) потребуется снова сверить код.")
            }
        }
    }

    @ViewBuilder private func issue(_ text: String) -> some View {
        if !text.isEmpty {
            Label(text, systemImage: "exclamationmark.circle").font(.subheadline)
                .foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
        }
    }
}

private struct SourceControl: View {
    let source: ReceiverSource
    let playing: Bool
    let media: RemoteTrack?
    let accent: Color
    let service: ReceiverService
    let rename: () -> Void
    let forget: () -> Void
    @State private var adjustment: Double?

    var body: some View {
        let value = adjustment ?? Double(source.volume)
        VStack(spacing: 12) {
            HStack(spacing: 12) {
                Image(systemName: value == 0 ? "speaker.slash.fill" : (playing ? "waveform" : "speaker.fill"))
                    .foregroundStyle(playing ? accent : Color.secondary)
                    .frame(width: 25).accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 3) {
                    Text(source.name).font(.headline).lineLimit(2)
                    Text(status)
                        .font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
                Menu {
                    Button("Переименовать", systemImage: "pencil", action: rename)
                    Button("Забыть устройство", role: .destructive, action: forget)
                } label: {
                    Image(systemName: "ellipsis.circle").font(.title2).frame(width: 44, height: 44)
                }.accessibilityLabel("Настройки источника")
            }
            if let media {
                RemotePlayerView(sourceID: source.id, track: media, service: service, accent: accent)
                    .id(media.session)
                Divider()
            }
            HStack {
                Image(systemName: value == 0 ? "speaker.slash.fill" : "speaker.wave.2.fill")
                    .font(.caption).foregroundStyle(.secondary).frame(width: 21).accessibilityHidden(true)
                Slider(value: Binding(get: { value }, set: { newValue in
                    adjustment = newValue
                    service.volume(source.id, percent: Int(newValue))
                }), in: 0...100, step: 1, onEditingChanged: { editing in
                    if !editing { adjustment = nil }
                })
                .accessibilityLabel("Громкость \(source.name)")
                .accessibilityValue("\(Int(value)) %")
                Text("\(Int(value)) %").font(.subheadline.monospacedDigit())
                    .frame(minWidth: 48, alignment: .trailing)
            }
        }
        .card()
    }

    private var status: String {
        guard source.connected else { return "Не в сети" }
        if let media { return media.info.playing ? "Воспроизведение" : "Пауза" }
        return playing ? "Название неизвестно" : "Подключено"
    }
}
