import Foundation
import Network
import Darwin

struct NearbyReceiver: Identifiable, Equatable {
    let id: String
    let name: String
    let host: String

    static func parse(_ data: Data, nonce: String, host: String) -> Self? {
        guard data.count <= 256, let text = String(data: data, encoding: .ascii) else { return nil }
        let fields = text.components(separatedBy: "|")
        guard fields.count == 4, fields[0] == "PC", fields[1] == nonce, validID(fields[2]),
              let bytes = Data(base64Encoded: fields[3]), (1...120).contains(bytes.count),
              let label = String(data: bytes, encoding: .utf8) else { return nil }
        let name = label.components(separatedBy: .controlCharacters).joined().trimmingCharacters(in: .whitespaces)
        guard !name.isEmpty else { return nil }
        return Self(id: fields[2], name: name, host: host)
    }
}

private let serviceType = "_audiodelivery._udp."

/// Publish the port already bound by ReceiverSocket. Do not start a second listener.
final class ReceiverAdvertisement: NSObject, NetServiceDelegate {
    private var service: NetService?
    private var instance = ""
    var onFailure: ((Bool) -> Void)?

    func update(_ id: String?) {
        DispatchQueue.main.async { [weak self] in self?.apply(id) }
    }

    private func apply(_ id: String?) {
        let name = id.map { "AD-" + $0 } ?? ""
        guard instance != name || (service == nil && !name.isEmpty) else { return }
        service?.delegate = nil
        service?.stop()
        service = nil
        instance = name
        guard !name.isEmpty else { return }
        let entry = NetService(domain: "local.", type: serviceType, name: name, port: 43781)
        service = entry
        entry.delegate = self
        entry.publish()
    }

    func netServiceDidPublish(_ sender: NetService) {
        if sender === service { onFailure?(false) }
    }

    func netService(_ sender: NetService, didNotPublish errorDict: [String: NSNumber]) {
        guard sender === service else { return }
        sender.stop()
        service = nil
        onFailure?(true)
    }

    deinit {
        let old = service
        DispatchQueue.main.async { old?.stop() }
    }
}

/// Each search is short-lived. Bonjour only supplies candidate addresses.
/// Resolve before connecting to enforce the same local-only rule as manual entry.
final class PeerSearch: NSObject, NetServiceBrowserDelegate, NetServiceDelegate {
    private let browser = NetServiceBrowser()
    private var services: [String: NetService] = [:]
    private var probes: [String: NWConnection] = [:]
    private let matchID: String?
    private let found: (NearbyReceiver) -> Void
    private let finished: (Bool) -> Void
    private var running = false

    init(matching id: String? = nil, found: @escaping (NearbyReceiver) -> Void,
         finished: @escaping (Bool) -> Void = { _ in }) {
        matchID = id
        self.found = found
        self.finished = finished
    }

    func start() {
        guard !running else { return }
        running = true
        browser.delegate = self
        browser.searchForServices(ofType: serviceType, inDomain: "local.")
        DispatchQueue.main.asyncAfter(deadline: .now() + 6) { [weak self] in self?.finish(false) }
    }

    func stop() {
        guard running else { return }
        running = false
        browser.delegate = nil
        browser.stop()
        for service in services.values { service.delegate = nil; service.stop() }
        for connection in probes.values { connection.cancel() }
        services.removeAll()
        probes.removeAll()
    }

    private func finish(_ failed: Bool) {
        guard running else { return }
        stop()
        finished(failed)
    }

    func netServiceBrowser(_ browser: NetServiceBrowser, didNotSearch errorDict: [String: NSNumber]) {
        finish(true)
    }

    func netServiceBrowser(_ browser: NetServiceBrowser, didFind service: NetService, moreComing: Bool) {
        let name = service.name
        guard running, name.hasPrefix("AD-"), name.count >= 35, services.count < 48,
              services[name] == nil else { return }
        let id = String(name.dropFirst(3).prefix(32)).lowercased()
        guard validID(id), matchID == nil || id == matchID else { return }
        services[name] = service
        service.delegate = self
        service.resolve(withTimeout: 4)
    }

    func netServiceBrowser(_ browser: NetServiceBrowser, didRemove service: NetService, moreComing: Bool) {
        let old = services.removeValue(forKey: service.name)
        old?.delegate = nil
        old?.stop()
    }

    func netServiceDidResolveAddress(_ sender: NetService) {
        guard running, sender.port == 43781, let addresses = sender.addresses else { return }
        let id = String(sender.name.dropFirst(3).prefix(32)).lowercased()
        for bytes in addresses.prefix(16) {
            guard bytes.count >= MemoryLayout<sockaddr_in>.size else { continue }
            let peer = bytes.withUnsafeBytes { $0.loadUnaligned(as: sockaddr_in.self) }
            guard peer.sin_family == sa_family_t(AF_INET) else { continue }
            let host = LocalLAN.format(UInt32(bigEndian: peer.sin_addr.s_addr))
            guard probes.count < 48, probes[host] == nil,
                  let socket = try? localConnection(host) else { continue }
            probes[host] = socket
            let nonce = randomKey(.bits128).base64EncodedString()
            let request = Data(("NEAR|" + nonce).utf8)
            socket.stateUpdateHandler = { [weak self, weak socket] state in
                guard case .ready = state, let self, self.running, let socket else { return }
                self.read(socket, host: host, id: id, nonce: nonce)
                for delay in [0.0, 0.45, 1.15] {
                    DispatchQueue.main.asyncAfter(deadline: .now() + delay) { [weak socket] in
                        guard let socket, case .ready = socket.state else { return }
                        socket.send(content: request, completion: .idempotent)
                    }
                }
            }
            socket.start(queue: .main)
        }
    }

    private func read(_ socket: NWConnection, host: String, id: String, nonce: String) {
        socket.receiveMessage { [weak self, weak socket] data, _, _, error in
            guard let self, self.running, let socket, error == nil, let data else { return }
            if let item = NearbyReceiver.parse(data, nonce: nonce, host: host), item.id == id {
                socket.cancel()
                self.found(item)
            } else {
                self.read(socket, host: host, id: id, nonce: nonce)
            }
        }
    }
}
