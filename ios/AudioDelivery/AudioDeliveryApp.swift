import SwiftUI

@main
struct AudioDeliveryApp: App {
    @StateObject private var model = SenderModel()

    var body: some Scene {
        WindowGroup { SenderView(model: model) }
    }
}

final class SenderModel: ObservableObject {
    enum Phase { case loading, idle, finding, verifying, connecting, choosing, waiting, playing }

    @Published private(set) var phase: Phase = .loading
    @Published private(set) var receiver: String?
    @Published private(set) var digits = ""
    @Published private(set) var error: String?
    @Published var address = ""
    @Published var volume = UserDefaults.standard.object(forKey: "volume") as? Double ?? 100 {
        didSet {
            UserDefaults.standard.set(volume, forKey: "volume")
            capture?.setVolume(Float(volume / 100))
        }
    }

    private let client = DeliveryClient()
    private var capture: ScreenAudio?
    private var capturing = false

    init() {
        client.onEvent = { [weak self] event in self?.update(event) }
        client.restore()
    }

    var status: String {
        switch phase {
        case .loading: return "Загрузка…"
        case .idle: return receiver == nil ? "Добавить приёмник" : "Готово к передаче"
        case .finding: return "Ищем приёмник…"
        case .verifying: return "Подтвердите код"
        case .connecting: return capture == nil ? "Подключение…" : "Восстанавливаем связь…"
        case .choosing: return "Выберите весь экран"
        case .waiting: return "Ожидаем аудио"
        case .playing: return "Передача активна"
        }
    }

    func performAction() {
        if phase != .idle { stop(); return }
        error = nil
        if receiver == nil {
            address = address.trimmingCharacters(in: .whitespacesAndNewlines)
            phase = .finding
            client.pair(host: address)
        } else {
            phase = .connecting
            client.start()
        }
    }

    func forget() {
        stop()
        phase = .loading
        client.forget()
    }

    private func stop(_ message: String? = nil) {
        let current = capture
        capture = nil
        capturing = false
        current?.stop()
        client.stop()
        digits = ""
        phase = .idle
        error = message
    }

    private func update(_ event: DeliveryEvent) {
        switch event {
        case .unpaired:
            receiver = nil
            address = ""
            phase = .idle
        case .paired(let name, let host):
            receiver = name
            address = host
            phase = .idle
            digits = ""
        case .code(let value):
            digits = String(value.prefix(3)) + " " + String(value.suffix(3))
            phase = .verifying
        case .connecting:
            if receiver != nil && phase != .idle { phase = .connecting }
        case .connected:
            guard phase == .connecting else { return }
            if capture == nil { chooseSource() }
            else { phase = capturing ? .waiting : .choosing }
        case .streaming:
            if capture != nil { phase = .playing }
        case .failed(let reason):
            stop(reason)
        }
    }

    private func chooseSource() {
        phase = .choosing
        let audio = ScreenAudio()
        capture = audio
        audio.setVolume(Float(volume / 100))
        audio.onPCM = { [weak client] pcm in client?.send(pcm) }
        audio.onStarted = { [weak self, weak audio] in
            guard let self, let audio, self.capture === audio else { return }
            self.capturing = true
            if self.phase == .choosing { self.phase = .waiting }
        }
        audio.onStopped = { [weak self, weak audio] message in
            guard let self, let audio, self.capture === audio else { return }
            self.capture = nil
            self.stop(message)
        }
        audio.start()
    }
}

private struct SenderView: View {
    @ObservedObject var model: SenderModel
    @FocusState private var editing: Bool
    @State private var confirmForget = false
    @Environment(\.colorScheme) private var scheme
    private let pine = Color(red: 0.09, green: 0.24, blue: 0.20)
    private let mint = Color(red: 0.75, green: 0.96, blue: 0.81)
    private var accent: Color { scheme == .dark ? mint : pine }
    private var idle: Bool { model.phase == .idle }
    private var pairing: Bool { model.receiver == nil }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 22) {
                HStack(spacing: 12) {
                    Image("Brand").resizable().frame(width: 46, height: 46).accessibilityHidden(true)
                    Text("AudioDelivery").font(.title.bold()).minimumScaleFactor(0.7)
                }
                .padding(.vertical, 12)

                VStack(alignment: .leading, spacing: 20) {
                    HStack {
                        Text(model.status).font(.title2.bold())
                        Spacer()
                        if model.phase == .playing {
                            Image(systemName: "waveform").foregroundStyle(accent).font(.title2)
                        } else if [.finding, .connecting, .loading].contains(model.phase) {
                            ProgressView()
                        }
                    }
                    if let receiver = model.receiver {
                        HStack(spacing: 12) {
                            Image(systemName: "hifispeaker.fill").font(.title2).foregroundStyle(accent)
                            VStack(alignment: .leading, spacing: 3) {
                                Text(receiver).font(.headline).lineLimit(2)
                                Text(model.address).font(.subheadline.monospacedDigit()).foregroundStyle(.secondary)
                            }
                            Spacer()
                            Menu {
                                Button("Забыть устройство", role: .destructive) { confirmForget = true }
                            } label: {
                                Image(systemName: "ellipsis.circle").font(.title2).frame(width: 44, height: 44)
                            }
                            .accessibilityLabel("Настройки приёмника")
                            .disabled(!idle)
                        }
                    } else if model.phase == .verifying {
                        Text(model.digits).font(.system(size: 42, weight: .semibold, design: .rounded))
                            .monospacedDigit().foregroundStyle(accent).frame(maxWidth: .infinity)
                        hint("Сверьте цифры на обоих устройствах. Если они совпадают, подтвердите подключение на приёмнике.")
                    } else if model.phase != .loading {
                        hint("Включите приём в AudioDelivery на ПК или Android. Подключите iPhone к той же сети.")
                        TextField("IP-адрес приёмника", text: $model.address)
                            .focused($editing).keyboardType(.numbersAndPunctuation).autocorrectionDisabled()
                            .font(.title3.monospacedDigit()).padding(15)
                            .background(accent.opacity(0.07), in: RoundedRectangle(cornerRadius: 14))
                            .disabled(!idle)
                    }
                    if let message = model.error {
                        Label(message, systemImage: "exclamationmark.circle").font(.subheadline)
                            .foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
                    }
                    Button {
                        editing = false
                        model.performAction()
                    } label: {
                        Label(idle ? (pairing ? "Подключить" : "Передавать звук") :
                                (pairing ? "Отменить" : "Остановить"),
                              systemImage: idle ? (pairing ? "link" : "play.fill") : "stop.fill")
                            .font(.headline).frame(maxWidth: .infinity, minHeight: 54)
                            .background(accent, in: RoundedRectangle(cornerRadius: 17))
                            .foregroundStyle(scheme == .dark ? pine : mint)
                    }
                    .buttonStyle(.plain)
                    .disabled(model.phase == .loading || (pairing && idle && model.address.isEmpty))
                }
                .card()

                if !pairing {
                    VStack(spacing: 14) {
                        HStack {
                            Text("Громкость передачи").font(.headline)
                            Spacer()
                            Text("\(Int(model.volume)) %").monospacedDigit().foregroundStyle(accent)
                        }
                        Slider(value: $model.volume, in: 0...100, step: 1)
                            .accessibilityLabel("Громкость передачи")
                            .accessibilityValue("\(Int(model.volume)) %")
                    }
                    .card()
                    hint("В системном окне выберите весь экран. AudioDelivery отправляет только звук, без изображения и микрофона.")
                }
            }
            .padding(20).frame(maxWidth: 540)
        }
        .scrollDismissesKeyboard(.interactively)
        .background(accent.opacity(0.045).ignoresSafeArea())
        .tint(accent)
        .confirmationDialog("Забыть приёмник?", isPresented: $confirmForget, titleVisibility: .visible) {
            Button("Забыть", role: .destructive) { model.forget() }
            Button("Отмена", role: .cancel) {}
        }
    }

    private func hint(_ text: String) -> some View {
        Text(text).font(.subheadline).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }
}

private extension View {
    func card() -> some View {
        padding(20)
            .background(Color(uiColor: .secondarySystemGroupedBackground), in: RoundedRectangle(cornerRadius: 26))
    }
}
