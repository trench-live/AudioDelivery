import SwiftUI
import Combine

@main
struct AudioDeliveryApp: App {
    @StateObject private var model = SenderModel()
    @StateObject private var input = ReceiverModel()

    var body: some Scene {
        WindowGroup { DeliveryView(model: model, input: input) }
    }
}

final class SenderModel: ObservableObject {
    enum Phase { case loading, idle, finding, verifying, connecting, choosing, waiting, playing }

    @Published private(set) var phase: Phase = .loading
    @Published private(set) var saved: [SavedReceiver] = []
    @Published private(set) var selected: String?
    @Published private(set) var stats = SenderStats()
    var active: SavedReceiver? { saved.first { $0.id == selected } }
    var receiver: String? { active?.name }
    @Published private(set) var digits = ""
    @Published private(set) var error: String?
    @Published var renewal: NearbyReceiver?
    @Published var volume = UserDefaults.standard.object(forKey: "volume") as? Double ?? 100 {
        didSet {
            UserDefaults.standard.set(volume, forKey: "volume")
            capture?.setVolume(Float(volume / 100))
        }
    }

    private let client = DeliveryClient()
    let music = MusicSharing()
    private var capture: ScreenAudio?
    private var capturing = false

    init() {
        client.onEvent = { [weak self] event in self?.update(event) }
        music.publish = { [weak client] info, receiver in client?.publish(info, to: receiver) }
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
        guard active != nil else { return }
        error = nil
        stats = SenderStats()
        phase = .connecting
        client.start()
    }

    func pair(host: String, id: String?, renew: Bool = false) {
        guard phase == .idle else { return }
        error = nil
        phase = .finding
        client.pair(host: host, id: id, renew: renew)
    }

    func select(_ link: String) {
        guard phase == .idle else { return }
        error = nil
        phase = .loading
        client.select(link)
    }

    func forget() {
        guard phase == .idle, let selected else { return }
        music.forget(selected)
        error = nil
        phase = .loading
        client.forget(selected)
    }

    func changeAddress(_ host: String) {
        guard phase == .idle, receiver != nil else { return }
        error = nil
        phase = .connecting
        client.updateAddress(host)
    }

    func namesChanged() { client.namesChanged() }

    private func stop(_ message: String? = nil) {
        music.stop()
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
        case .ready(let items, let link):
            saved = items
            selected = link
            music.select(link)
            phase = .idle
            digits = ""
            stats = SenderStats()
        case .names(let items):
            saved = items
        case .metrics(let snapshot):
            stats = snapshot
            music.refresh()
        case .command(let command):
            music.execute(command)
        case .renewalOffered(let device):
            phase = .idle
            renewal = device
        case .code(let value):
            digits = String(value.prefix(3)) + " " + String(value.suffix(3))
            phase = .verifying
        case .connecting:
            music.stop()
            if receiver != nil && phase != .idle { phase = .connecting }
        case .connected(let pair):
            guard phase == .connecting else { return }
            if let index = saved.firstIndex(where: { $0.id == pair.id }) { saved[index] = pair }
            if capture == nil { chooseSource() }
            else {
                if capturing { music.start() }
                phase = capturing ? .waiting : .choosing
            }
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
            self.music.start()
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

private struct DeliveryView: View {
    @ObservedObject var model: SenderModel
    @ObservedObject var input: ReceiverModel
    @AppStorage("showReceiver") private var showReceiver = false
    @Environment(\.scenePhase) private var scenePhase
    @State private var adding = false
    @State private var diagnostics = false
    @State private var editingName: DeviceNameEdit?
    @State private var confirmForget = false
    @State private var editAddress = false
    @State private var newAddress = ""
    @Environment(\.colorScheme) private var scheme
    private let pine = Color(red: 0.09, green: 0.24, blue: 0.20)
    private let mint = Color(red: 0.75, green: 0.96, blue: 0.81)
    private var accent: Color { scheme == .dark ? mint : pine }
    private var idle: Bool { model.phase == .idle }
    private var pairing: Bool { model.phase == .finding || model.phase == .verifying }

    var body: some View {
        let ownName = DeviceNames.own
        ScrollView {
            VStack(alignment: .leading, spacing: 22) {
                HStack(spacing: 12) {
                    Image("Brand").resizable().frame(width: 46, height: 46).accessibilityHidden(true)
                    Button { editingName = DeviceNameEdit() } label: {
                        VStack(alignment: .leading, spacing: 2) {
                            Text("AudioDelivery").font(.title.bold()).lineLimit(1).minimumScaleFactor(0.7)
                            HStack(spacing: 5) {
                                Text(ownName).font(.subheadline).lineLimit(1)
                                Image(systemName: "pencil").font(.caption.weight(.semibold))
                            }.foregroundStyle(.secondary)
                        }
                        .frame(maxWidth: .infinity, minHeight: 44, alignment: .leading)
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel("Изменить имя этого iPhone")
                    .accessibilityValue(ownName)
                    Button { diagnostics = true } label: {
                        Image(systemName: "chart.bar.xaxis").font(.title3.weight(.semibold))
                            .frame(width: 44, height: 44)
                            .background(accent.opacity(0.08), in: Circle())
                    }
                    .accessibilityLabel("Диагностика")
                }
                .padding(.vertical, 12)

                Picker("Режим работы", selection: $showReceiver) {
                    Text("Передача").tag(false)
                    Text("Приём").tag(true)
                }
                .pickerStyle(.segmented)
                .disabled(!idle || input.state.enabled || input.changing)

                if showReceiver {
                    ReceiverControls(model: input, accent: accent, ownName: ownName) { source in
                        editingName = DeviceNameEdit(link: source.id, original: source.originalName)
                    }
                } else {
                    sender
                }
            }
            .padding(20).frame(maxWidth: 540)
        }
        .scrollDismissesKeyboard(.interactively)
        .background(accent.opacity(0.045).ignoresSafeArea())
        .tint(accent)
        .onChange(of: scenePhase) { _, phase in
            if phase == .active { input.service.foreground() }
        }
        .onReceive(NotificationCenter.default.publisher(for: .deviceNamesChanged).receive(on: RunLoop.main)) { _ in
            model.namesChanged()
            input.service.namesChanged()
        }
        .sheet(item: $editingName) { edit in
            DeviceNameEditor(edit: edit, accent: accent)
        }
        .sheet(isPresented: $diagnostics) {
            DiagnosticsView(sender: model, receiver: input, receiving: showReceiver, accent: accent)
        }
        .onChange(of: model.selected) { _, _ in adding = false }
        .alert("Сопрячь заново?", isPresented: Binding(
            get: { model.renewal != nil }, set: { if !$0 { model.renewal = nil } }
        ), presenting: model.renewal) { device in
            Button("Сверить новый код") {
                model.pair(host: device.host, id: device.id, renew: true)
            }
            Button("Отмена", role: .cancel) {}
        } message: { device in
            Text("«\(device.name)» не подтвердил сохранённую связь. Если на приёмнике забыли этот iPhone, подключите его заново. Старая запись сохранится до подтверждения кода.")
        }
        .alert("Новый адрес приёмника", isPresented: $editAddress) {
            TextField("IP-адрес", text: $newAddress).keyboardType(.numbersAndPunctuation)
            Button("Проверить") { model.changeAddress(newAddress) }
            Button("Отмена", role: .cancel) {}
        } message: {
            Text("Включите приём на том же устройстве. После проверки адрес обновится без нового сопряжения.")
        }
        .confirmationDialog("Забыть приёмник?", isPresented: $confirmForget, titleVisibility: .visible) {
            Button("Забыть", role: .destructive) { model.forget() }
            Button("Отмена", role: .cancel) {}
        }
    }

    @ViewBuilder private var sender: some View {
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
            if model.phase == .verifying {
                Text(model.digits).font(.system(size: 42, weight: .semibold, design: .rounded))
                    .monospacedDigit().foregroundStyle(accent).frame(maxWidth: .infinity)
                hint("Сверьте цифры и подтвердите подключение на приёмнике.")
            } else if let device = model.active, !pairing {
                HStack(spacing: 12) {
                    Image(systemName: "hifispeaker.fill").font(.title2).foregroundStyle(accent)
                    VStack(alignment: .leading, spacing: 3) {
                        Text(device.name).font(.headline).lineLimit(2)
                        Text(device.host).font(.subheadline.monospacedDigit()).foregroundStyle(.secondary)
                    }
                    Spacer()
                    Menu {
                        renameAction(device)
                        Button("Изменить IP-адрес") {
                            newAddress = device.host
                            editAddress = true
                        }
                        .disabled(!idle)
                        Button("Забыть устройство", role: .destructive) { confirmForget = true }.disabled(!idle)
                    } label: {
                        Image(systemName: "ellipsis.circle").font(.title2).frame(width: 44, height: 44)
                    }
                    .accessibilityLabel("Настройки приёмника")
                }
            }
            if let message = model.error {
                Label(message, systemImage: "exclamationmark.circle").font(.subheadline)
                    .foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
            }
            if model.phase != .loading && (model.active != nil || !idle) {
                Button { model.performAction() } label: {
                    Label(idle ? "Передавать звук" : (pairing ? "Отменить" : "Остановить"),
                          systemImage: idle ? "play.fill" : "stop.fill")
                        .font(.headline).frame(maxWidth: .infinity, minHeight: 54)
                        .background(accent, in: RoundedRectangle(cornerRadius: 17))
                        .foregroundStyle(scheme == .dark ? pine : mint)
                }
                .buttonStyle(.plain)
            }
            if idle && model.active != nil {
                if model.saved.count > 1 {
                    Divider()
                    Text("Другие приёмники").font(.subheadline).foregroundStyle(.secondary)
                    ForEach(model.saved.filter { $0.id != model.selected }) { device in
                        Button { model.select(device.id) } label: {
                            HStack {
                                Text(device.name).font(.headline).multilineTextAlignment(.leading)
                                Spacer()
                                Text(device.host).font(.caption.monospacedDigit()).foregroundStyle(.secondary)
                                Image(systemName: "chevron.right").font(.caption)
                            }.frame(minHeight: 36)
                        }
                        .contextMenu { renameAction(device) }
                        .accessibilityAction(named: "Переименовать") { rename(device) }
                    }
                }
                Button { adding.toggle() } label: {
                    Label(adding ? "Закрыть поиск" : "Добавить приёмник",
                          systemImage: adding ? "xmark" : "plus.circle").frame(maxWidth: .infinity, minHeight: 40)
                }
            }
            if idle && (adding || model.active == nil) {
                DiscoveryPanel(model: model, accent: accent)
            }
        }
        .card()

        if model.active != nil && !pairing && !adding {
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
            if let receiver = model.receiver {
                MusicPermissions(sharing: model.music, receiver: receiver)
            }
            hint("В системном окне выберите весь экран. AudioDelivery отправляет только звук, без изображения и микрофона.")
        }
    }

    private func rename(_ device: SavedReceiver) {
        editingName = DeviceNameEdit(link: device.id, original: device.originalName)
    }

    private func renameAction(_ device: SavedReceiver) -> some View {
        Button("Переименовать", systemImage: "pencil") { rename(device) }
    }

    private func hint(_ text: String) -> some View {
        Text(text).font(.subheadline).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }
}

extension View {
    func card() -> some View {
        padding(20)
            .background(Color(uiColor: .secondarySystemGroupedBackground), in: RoundedRectangle(cornerRadius: 26))
    }
}
