import SwiftUI

struct DiagnosticsView: View {
    @ObservedObject var sender: SenderModel
    @ObservedObject var receiver: ReceiverModel
    let receiving: Bool
    let accent: Color
    @Environment(\.dismiss) private var dismiss
    @Environment(\.scenePhase) private var phase

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 16) {
                    if receiving {
                        receivingReport
                    } else {
                        sendingReport
                    }
                    Text("AudioDelivery · " + (Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? ""))
                        .font(.footnote).foregroundStyle(.secondary).frame(maxWidth: .infinity)
                }.padding(18).frame(maxWidth: 560)
            }
            .background(Color(uiColor: .systemGroupedBackground))
            .navigationTitle("Диагностика")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Готово") { dismiss() } } }
        }
        .tint(accent)
        .onAppear { receiver.service.observe(receiving) }
        .onDisappear { receiver.service.observe(false) }
        .onChange(of: phase) { _, value in receiver.service.observe(receiving && value == .active) }
    }

    @ViewBuilder private var receivingReport: some View {
        let state = receiver.state
        VStack(alignment: .leading, spacing: 12) {
            Label(receiver.status, systemImage: "speaker.wave.2").font(.title3.bold()).foregroundStyle(accent)
            if !state.route.isEmpty { row("Аудиовыход", state.route) }
            if state.maxOutputGapMs > 0 { row("Макс. интервал вывода", "\(state.maxOutputGapMs) мс") }
            if state.enabled && !state.addresses.isEmpty {
                row("Поиск по сети", state.bonjourFailed ? "Недоступен" : "Включён")
            }
            if !state.audioIssue.isEmpty { note(state.audioIssue) }
            if !state.networkIssue.isEmpty { note(state.networkIssue) }
            if state.streams.isEmpty {
                note("После подключения здесь появятся показатели каждого источника.")
            }
        }.frame(maxWidth: .infinity, alignment: .leading).card()
        ForEach(state.sources) { source in
            if let link = state.streams[source.id] {
                sourceReport(source, stream: link, audio: state.playback[source.id])
            }
        }
        if !state.streams.isEmpty {
            note("Задержка на приёме включает очередь звука и аудиовыход. Захват на отправителе и время в сети в оценку не входят.")
        }
    }

    private func sourceReport(_ source: ReceiverSource, stream: StreamStats, audio: PlaybackStats?) -> some View {
        let active = receiver.state.playing.contains(source.id)
        let signal = active && receiver.state.sampledAt - (stream.lastSignal ?? -.infinity) < 1.5
        let status = !active ? "Ожидаем поток" : signal ? "Есть сигнал" : "Сейчас тишина"
        return VStack(alignment: .leading, spacing: 12) {
            Text(source.name).font(.title3.bold())
            Label(status, systemImage: signal ? "waveform" : "waveform.slash")
                .font(.subheadline.weight(.medium)).foregroundStyle(accent)
            if source.volume == 0 { note("Громкость этого источника выключена.") }
            if let audio {
                HStack(spacing: 10) {
                    metric("На приёме", receiver.state.outputMs > 0 ? "≈ \(audio.bufferMs + receiver.state.outputMs) мс" : "—")
                    metric("В буфере", "\(audio.bufferMs) мс")
                }
                row("Пропущено при выводе", "\(audio.skipped)")
                row("Пауз из-за нехватки данных", "\(audio.stalls)")
                if audio.resyncs > 0 { row("Сбросов отставания", "\(audio.resyncs)") }
            }
            Divider()
            row("Принято фрагментов", "\(stream.received)")
            row("Из них восстановлено", "\(stream.recovered)")
            if stream.requested > 0 { row("Запрошено повторов", "\(stream.requested)") }
            row("Колебания задержки", "\(stream.jitterMs) мс")
            row("Самый долгий разрыв", "\(stream.maxGapMs) мс")
            if let gap = stream.senderGapMs, stream.maxGapMs >= 50 {
                row("Интервал на отправителе", "\(gap) мс")
                row("Пропусков между пакетами", "\(stream.gapPackets)")
            }
            if stream.received > 0, let audio, audio.skipped > 0 || audio.stalls > 0 {
                note("Часть звука не успела к воспроизведению. Счётчики относятся к текущему подключению.")
            }
        }.card()
    }

    private var sendingReport: some View {
        let stats = sender.stats
        return VStack(alignment: .leading, spacing: 14) {
            Label(sender.status, systemImage: "antenna.radiowaves.left.and.right")
                .font(.title3.bold()).foregroundStyle(accent)
            if let device = sender.active { row("Приёмник", device.name) }
            if let error = sender.error { note(error) }
            if sender.phase == .idle {
                note("Во время передачи здесь видны время отклика и восстановление связи.")
            } else {
                HStack(spacing: 10) {
                    metric("Отклик", stats.roundTripMs.map { "\($0) мс" } ?? "—")
                    metric("Переподключения", "\(stats.reconnections)")
                }
                row("Фрагментов отправлено", "\(stats.sent)")
                row("Защита от потерь", stats.protection ? "Включена" : "Нет подтверждения")
                row("Резервных пакетов", "\(stats.extra)")
                row("Повторно отправлено", "\(stats.repeated)")
                note("Отклик — время пути до приёмника и обратно. Счётчики пакетов относятся к текущему соединению.")
            }
        }.frame(maxWidth: .infinity, alignment: .leading).card()
    }

    private func row(_ title: String, _ value: String) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 12) {
            Text(title).foregroundStyle(.secondary)
            Spacer(minLength: 0)
            Text(value).monospacedDigit().fontWeight(.medium).multilineTextAlignment(.trailing)
        }.font(.subheadline)
    }

    private func metric(_ label: String, _ value: String) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(label).font(.caption).foregroundStyle(.secondary).lineLimit(1).minimumScaleFactor(0.75)
            Text(value).font(.title3.bold().monospacedDigit()).foregroundStyle(accent)
                .lineLimit(1).minimumScaleFactor(0.7)
        }.frame(maxWidth: .infinity, alignment: .leading).padding(12)
            .background(accent.opacity(0.065), in: RoundedRectangle(cornerRadius: 16))
    }

    private func note(_ text: String) -> some View {
        Text(text).font(.footnote).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }
}
