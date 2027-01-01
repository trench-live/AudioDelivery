import SwiftUI

struct DiscoveryPanel: View {
    @ObservedObject var model: SenderModel
    let accent: Color
    @Environment(\.scenePhase) private var scenePhase
    @State private var found: [NearbyReceiver] = []
    @State private var search: PeerSearch?
    @State private var unavailable = false
    @State private var manual = false
    @State private var address = ""

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text("Рядом").font(.headline)
                Spacer()
                if search != nil {
                    ProgressView().controlSize(.small)
                } else {
                    Button { scan() } label: {
                        Label("Обновить", systemImage: "arrow.clockwise").font(.subheadline)
                    }
                }
            }
            if found.isEmpty {
                Text(message).font(.subheadline).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            ForEach(found) { device in
                let saved = model.saved.first { $0.receiverID == device.id }
                let alias = saved.flatMap { DeviceNames.alias($0.id) }
                Button {
                    stop()
                    model.pair(host: device.host, id: device.id)
                } label: {
                    HStack(spacing: 12) {
                        Image(systemName: "hifispeaker.2").font(.title3)
                        VStack(alignment: .leading, spacing: 3) {
                            Text(alias ?? device.name).font(.headline).multilineTextAlignment(.leading)
                            Text(device.host).font(.caption.monospacedDigit()).foregroundStyle(.secondary)
                        }
                        Spacer()
                        if saved != nil {
                            Image(systemName: "checkmark.circle").accessibilityLabel("Уже сопряжён")
                        } else { Image(systemName: "plus.circle") }
                    }.padding(14).background(accent.opacity(0.06), in: RoundedRectangle(cornerRadius: 16))
                }
            }
            DisclosureGroup("По IP-адресу", isExpanded: $manual) {
                HStack {
                    TextField("Адрес приёмника", text: $address)
                        .keyboardType(.numbersAndPunctuation).autocorrectionDisabled().textFieldStyle(.roundedBorder)
                    Button("Подключить") {
                        stop()
                        model.pair(host: address, id: nil)
                    }.disabled(address.isEmpty)
                }.padding(.top, 8)
            }.font(.subheadline)
        }
        .onAppear { scan() }
        .onDisappear { stop() }
        .onChange(of: scenePhase) { _, phase in
            if phase == .active { scan() }
            else if phase == .background { stop() }
        }
    }

    private var message: String {
        if unavailable { return "Проверьте доступ к локальной сети в настройках iPhone или введите IP-адрес." }
        if search != nil { return "Ищем приёмники в вашей сети…" }
        return "Пока никого. Включите приём на другом устройстве и подключитесь к одной сети. Для старых версий укажите IP-адрес."
    }

    private func scan() {
        stop()
        found = []
        unavailable = false
        let browser = PeerSearch(found: { item in
            found.removeAll { $0.id == item.id }
            found.append(item)
            found.sort { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
        }, finished: { failed in
            unavailable = failed
            search = nil
        })
        search = browser
        browser.start()
    }

    private func stop() {
        search?.stop()
        search = nil
    }
}
