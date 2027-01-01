import SwiftUI
import AVFAudio
@preconcurrency import MediaPlayer

/// iOS exposes the Music app's library player, not arbitrary third-party sessions.
/// Only inspect it while this sender is capturing for a consenting receiver.
final class MusicSharing: ObservableObject {
    @Published private(set) var shared = false
    @Published private(set) var controls = false
    @Published private(set) var denied = false
    @Published private(set) var requesting = false
    var publish: ((TrackInfo?, String) -> Void)?
    private var link: String?
    private var live = false
    private var previous: TrackInfo?
    private var activeItem: MPMediaEntityPersistentID?
    private var identifier = 0
    private var sentAt: TimeInterval = 0
    private var now: TimeInterval { ProcessInfo.processInfo.systemUptime }

    func select(_ receiver: String?) {
        guard link != receiver else { return }
        stop()
        link = receiver
        denied = false
        requesting = false
        let saved = receiver.map { UserDefaults.standard.integer(forKey: "music." + $0) } ?? 0
        shared = saved > 0 && MPMediaLibrary.authorizationStatus() == .authorized
        controls = shared && saved == 2
    }

    func forget(_ receiver: String) {
        UserDefaults.standard.removeObject(forKey: "music." + receiver)
        if receiver == link { select(nil) }
    }

    func allowSharing(_ enabled: Bool) {
        guard let link else { return }
        denied = false
        if !enabled {
            configure(share: false, control: false)
        } else {
            requesting = true
            MPMediaLibrary.requestAuthorization { [weak self] result in
                DispatchQueue.main.async {
                    guard let self, self.link == link else { return }
                    self.requesting = false
                    self.denied = result != .authorized
                    self.configure(share: result == .authorized, control: false)
                }
            }
        }
    }

    func allowControl(_ enabled: Bool) {
        configure(share: shared, control: enabled && shared)
    }

    private func configure(share: Bool, control: Bool) {
        guard let link else { return }
        shared = share
        controls = control
        UserDefaults.standard.set(control ? 2 : (share ? 1 : 0), forKey: "music." + link)
        clear()
        refresh()
    }

    func stop() {
        live = false
        previous = nil
        activeItem = nil
    }

    func start() {
        stop()
        live = true
        refresh()
    }

    private func clear() {
        if live, previous != nil, let link { publish?(nil, link) }
        activeItem = nil
        previous = nil
    }

    private func milliseconds(_ seconds: TimeInterval) -> Int {
        guard seconds.isFinite, seconds > 0, seconds < Double(Int32.max) / 1000 else { return 0 }
        return Int(seconds * 1000)
    }

    // Called on the main queue by the existing one-second connection statistics pulse.
    func refresh() {
        guard live, shared, let link else { return }
        guard MPMediaLibrary.authorizationStatus() == .authorized else {
            denied = true
            configure(share: false, control: false)
            return
        }
        let player = MPMusicPlayerController.systemMusicPlayer
        let playing = player.playbackState == .playing
        guard let item = player.nowPlayingItem, item.persistentID != 0,
              let name = item.title, !name.isEmpty,
              playing || (player.playbackState == .paused && activeItem == item.persistentID
                          && !AVAudioSession.sharedInstance().isOtherAudioPlaying)
        else { clear(); return }
        if activeItem != item.persistentID || previous?.title != name {
            identifier = Int.random(in: 1...Int(Int32.max))
            activeItem = item.persistentID
        }
        let duration = milliseconds(item.playbackDuration)
        var flags = playing ? 1 : 0
        if controls {
            flags |= playing ? DeckAction.pause.mask : DeckAction.play.mask
            if duration > 0 { flags |= DeckAction.seek.mask }
            // Music owns its queue and decides how to handle the last item.
            if player.indexOfNowPlayingItem != NSNotFound {
                flags |= DeckAction.previous.mask | DeckAction.next.mask
            }
        }
        let info = TrackInfo(track: identifier, flags: flags,
                             position: milliseconds(player.currentPlaybackTime), duration: duration,
                             title: name, artist: item.artist ?? "", app: "Музыка")
        if previous?.track != info.track || previous?.flags != flags || now - sentAt >= 1.8 {
            publish?(info, link)
            previous = info
            sentAt = now
        }
    }

    func execute(_ command: DeckCommand) {
        guard live, shared, controls, previous?.permits(command) == true, now - sentAt < 6 else { return }
        refresh()
        guard controls, previous?.permits(command) == true else { return }
        let player = MPMusicPlayerController.systemMusicPlayer
        guard let activeItem, player.nowPlayingItem?.persistentID == activeItem else { return }
        switch command.action {
        case .play: player.play()
        case .pause: player.pause()
        case .previous: player.skipToPreviousItem()
        case .next: player.skipToNextItem()
        case .seek: player.currentPlaybackTime = Double(command.value) / 1000
        }
        sentAt = -.infinity
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.25) { [weak self] in self?.refresh() }
    }
}

struct MusicPermissions: View {
    @ObservedObject var sharing: MusicSharing
    let receiver: String

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Toggle("Делиться названием трека", isOn: Binding(get: { sharing.shared }, set: sharing.allowSharing))
                .disabled(sharing.requesting)
            if sharing.shared {
                Divider()
                Toggle("Разрешить управление", isOn: Binding(get: { sharing.controls }, set: sharing.allowControl))
            }
            Text(sharing.denied
                 ? "Разрешите доступ к медиатеке в настройках iPhone. Звук можно передавать и без него."
                 : "Только для «\(receiver)» и доступных треков из медиатеки приложения «Музыка».")
                .font(.footnote).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        }
        .card()
    }
}
