import CryptoKit
import Darwin
import Foundation
import Network
import Security

// The managed host runs the HTTP state machine. This process terminates TLS
// and forwards bounded chunks only to a private socket of the same service UID.
private let chunk = 16 * 1024
private let maximumConnections = 16
private let compatibilityConnectionSeconds = 40
// The managed host supplies the provider duration plus 10 s; the provider duration is at most 900 s.
private let maximumConnectionSeconds = 910
private let queue = DispatchQueue(label: "org.confluxor.subscription-ingress")

struct Refused: Error {}
struct IdentityRefused: Error { let stage: String }

enum StartupPhase: String {
    case invocation, identity, socketCustody, listener
}


func readIdentity(pin: String) throws -> sec_identity_t {
    let input = FileHandle.standardInput
    func read(_ count: Int) throws -> Data {
        var bytes = Data()
        while bytes.count < count {
            guard let part = try input.read(upToCount: count - bytes.count), !part.isEmpty else {
                throw IdentityRefused(stage: "bounded identity frame")
            }
            bytes.append(part)
        }
        return bytes
    }
    let header = try read(8)
    let length = header.prefix(4).reduce(0) { ($0 << 8) | Int($1) }
    let passwordLength = header.suffix(4).reduce(0) { ($0 << 8) | Int($1) }
    guard length > 0, length <= 32 * 1024, passwordLength > 0, passwordLength <= 256 else {
        throw IdentityRefused(stage: "frame size")
    }
    var encoded = try read(length)
    defer { encoded.resetBytes(in: 0..<encoded.count) }
    var passwordBytes = try read(passwordLength)
    defer { passwordBytes.resetBytes(in: 0..<passwordBytes.count) }
    guard let password = String(data: passwordBytes, encoding: .utf8), !password.contains("\0"),
          #available(macOS 15.0, *) else { throw Refused() }
    var items: CFArray?
    let imported = SecPKCS12Import(encoded as CFData, [
        kSecImportExportPassphrase: password,
        kSecImportToMemoryOnly: true,
    ] as CFDictionary, &items)
    guard imported == errSecSuccess else { throw IdentityRefused(stage: "memory-only import OSStatus \(imported)") }
    guard let entries = items as? [[String: Any]], entries.count == 1,
          let value = entries.first?[kSecImportItemIdentity as String],
          CFGetTypeID(value as CFTypeRef) == SecIdentityGetTypeID() else { throw IdentityRefused(stage: "imported identity") }
    let identity = value as! SecIdentity
    var certificate: SecCertificate?
    guard SecIdentityCopyCertificate(identity, &certificate) == errSecSuccess, let certificate,
          SHA256.hash(data: SecCertificateCopyData(certificate) as Data).map({ String(format: "%02X", $0) }).joined() == pin,
          let local = sec_identity_create(identity) else { throw IdentityRefused(stage: "certificate pin or identity binding") }
    return local
}

struct PrivatePeer {
    let path: String
    let parent: String
    let parentInode: ino_t
    let parentDevice: dev_t
    let uid: uid_t

    init(_ path: String) throws {
        self.path = path
        parent = (path as NSString).deletingLastPathComponent
        uid = geteuid()
        var status = stat()
        let valid = path == parent + "/receiver.sock" && parent.hasPrefix("/") &&
            path.utf8.count < MemoryLayout.size(ofValue: sockaddr_un().sun_path) && Self.isPhysical(parent) &&
            uid != 0 && lstat(parent, &status) == 0 &&
            status.st_mode == 0o40700 && status.st_uid == uid
        guard valid, Self.hasPrivateAcl(parent) else { throw Refused() }
        parentInode = status.st_ino
        parentDevice = status.st_dev
    }

    func connectSocket() throws -> Int32 {
        var directory = stat()
        var entry = stat()
        guard lstat(parent, &directory) == 0, directory.st_ino == parentInode,
              directory.st_dev == parentDevice, directory.st_uid == uid, directory.st_mode == 0o40700,
              Self.hasPrivateAcl(parent), lstat(path, &entry) == 0, entry.st_uid == uid,
              (entry.st_mode & S_IFMT) == S_IFSOCK else { throw Refused() }
        let fd = socket(AF_UNIX, SOCK_STREAM, 0)
        guard fd >= 0 else { throw Refused() }
        do {
            var address = sockaddr_un()
            address.sun_family = sa_family_t(AF_UNIX)
            address.sun_len = UInt8(MemoryLayout<sockaddr_un>.size)
            let bytes = Array(path.utf8) + [0]
            withUnsafeMutableBytes(of: &address.sun_path) { output in output.copyBytes(from: bytes) }
            guard fcntl(fd, F_SETFD, FD_CLOEXEC) == 0, fcntl(fd, F_SETFL, O_NONBLOCK) == 0 else { throw Refused() }
            var noSignal: Int32 = 1
            guard setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &noSignal, socklen_t(MemoryLayout<Int32>.size)) == 0 else { throw Refused() }
            let addressSize = socklen_t(address.sun_len)
            let connected = withUnsafePointer(to: &address) {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { Darwin.connect(fd, $0, addressSize) }
            }
            var peer: uid_t = 0
            var group: gid_t = 0
            var current = stat()
            guard connected == 0, getpeereid(fd, &peer, &group) == 0, peer == uid,
                  lstat(path, &current) == 0, current.st_ino == entry.st_ino, current.st_dev == entry.st_dev else { throw Refused() }
            return fd
        } catch { close(fd); throw error }
    }

    private static func isPhysical(_ path: String) -> Bool {
        guard let resolved = realpath(path, nil) else { return false }
        defer { free(resolved) }
        return String(cString: resolved) == path
    }

    private static func hasPrivateAcl(_ path: String) -> Bool {
        let descriptor = open(path, O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC)
        guard descriptor >= 0 else { return false }
        defer { close(descriptor) }
        if let acl = acl_get_fd_np(descriptor, ACL_TYPE_EXTENDED) {
            defer { acl_free(UnsafeMutableRawPointer(acl)) }
            var entry: acl_entry_t?
            return acl_get_entry(acl, Int32(ACL_FIRST_ENTRY.rawValue), &entry) == -1 && errno == ENOENT
        }
        return errno == ENOENT
    }
}

final class Connection: @unchecked Sendable {
    let network: NWConnection
    let peer: PrivatePeer
    let onClose: (UUID) -> Void
    let lifetime: DispatchTimeInterval
    let id = UUID()
    private var backend: Int32 = -1
    private var reader: DispatchSourceRead?
    private var writer: DispatchSourceWrite?
    private var pausedRead = false
    private var pausedWrite = true
    private var pending = Data()
    private var clientFinished = false
    private var ended = false
    private var sourceCount = 0

    init(_ network: NWConnection, _ peer: PrivatePeer, lifetime: DispatchTimeInterval, onClose: @escaping (UUID) -> Void) {
        self.network = network
        self.peer = peer
        self.lifetime = lifetime
        self.onClose = onClose
    }

    func start() {
        network.stateUpdateHandler = { [weak self] state in
            guard let self else { return }
            switch state {
            case .ready: openBackend()
            case .waiting, .failed, .cancelled: finish()
            default: break
            }
        }
        queue.asyncAfter(deadline: .now() + lifetime) { [weak self] in self?.finish() }
        network.start(queue: queue)
    }

    private func openBackend() {
        guard !ended, backend == -1 else { return }
        do { backend = try peer.connectSocket() }
        catch { finish(); return }

        let read = DispatchSource.makeReadSource(fileDescriptor: backend, queue: queue)
        let write = DispatchSource.makeWriteSource(fileDescriptor: backend, queue: queue)
        reader = read
        writer = write
        sourceCount = 2
        read.setCancelHandler { [self] in sourceEnded() }
        write.setCancelHandler { [self] in sourceEnded() }
        read.setEventHandler { [weak self] in self?.sendToClient() }
        write.setEventHandler { [weak self] in self?.sendToBackend() }
        read.resume()
        receiveFromClient()
    }

    private func receiveFromClient() {
        guard !ended else { return }
        network.receive(minimumIncompleteLength: 1, maximumLength: chunk) { [weak self] data, _, complete, error in
            guard let self, !ended else { return }
            guard error == nil else { finish(); return }
            clientFinished = complete
            pending = data ?? Data()
            sendToBackend()
        }
    }

    private func sendToBackend() {
        guard !ended else { return }
        while !pending.isEmpty {
            let count = pending.withUnsafeBytes { Darwin.write(backend, $0.baseAddress, $0.count) }
            if count > 0 { pending.removeFirst(count); continue }
            if count < 0 && errno == EINTR { continue }
            if count < 0 && (errno == EAGAIN || errno == EWOULDBLOCK) {
                if pausedWrite { writer?.resume(); pausedWrite = false }
                return
            }
            finish()
            return
        }
        if !pausedWrite { writer?.suspend(); pausedWrite = true }
        if clientFinished { _ = shutdown(backend, SHUT_WR) }
        else { receiveFromClient() }
    }

    private func sendToClient() {
        guard !ended, !pausedRead else { return }
        var bytes = [UInt8](repeating: 0, count: chunk)
        let count = Darwin.read(backend, &bytes, bytes.count)
        if count < 0 {
            if errno != EINTR && errno != EAGAIN && errno != EWOULDBLOCK { finish() }
            return
        }
        pausedRead = true
        reader?.suspend()
        let content = count == 0 ? nil : Data(bytes.prefix(count))
        network.send(content: content, contentContext: count == 0 ? .finalMessage : .defaultMessage,
                     isComplete: true, completion: .contentProcessed { [weak self] error in
            guard let self, !ended else { return }
            if error != nil || count == 0 { finish(); return }
            pausedRead = false
            reader?.resume()
        })
    }

    private func finish() {
        guard !ended else { return }
        ended = true
        network.cancel()
        if let reader {
            if pausedRead { reader.resume() }
            reader.cancel()
        }
        if let writer {
            if pausedWrite { writer.resume() }
            writer.cancel()
        }
        onClose(id)
    }

    private func sourceEnded() {
        sourceCount -= 1
        if sourceCount == 0 {
            close(backend)
            backend = -1
            reader = nil
            writer = nil
        }
    }
}

final class Ingress: @unchecked Sendable {
    let listener: NWListener
    let peer: PrivatePeer
    let lifetime: DispatchTimeInterval
    private var connections: [UUID: Connection] = [:]

    init(port: NWEndpoint.Port, identity: sec_identity_t, peer: PrivatePeer, connectionSeconds: Int) throws {
        self.peer = peer
        lifetime = .seconds(connectionSeconds)
        let tls = NWProtocolTLS.Options()
        sec_protocol_options_set_local_identity(tls.securityProtocolOptions, identity)
        sec_protocol_options_set_min_tls_protocol_version(tls.securityProtocolOptions, .TLSv13)
        sec_protocol_options_set_max_tls_protocol_version(tls.securityProtocolOptions, .TLSv13)
        sec_protocol_options_set_tls_resumption_enabled(tls.securityProtocolOptions, false)
        let parameters = NWParameters(tls: tls, tcp: NWProtocolTCP.Options())
        parameters.requiredLocalEndpoint = .hostPort(host: "127.0.0.1", port: port)
        listener = try NWListener(using: parameters)
    }

    func run() {
        let parent = getppid()
        guard parent > 1 else { exit(1) }
        let supervisor = DispatchSource.makeProcessSource(identifier: parent, eventMask: .exit, queue: queue)
        supervisor.setEventHandler { exit(1) }
        supervisor.resume()
        listener.stateUpdateHandler = { state in
            switch state {
            case .ready: FileHandle.standardOutput.write(Data("READY\n".utf8))
            case .waiting, .failed, .cancelled: exit(1)
            default: break
            }
        }
        listener.newConnectionHandler = { [weak self] network in
            guard let self, getppid() == parent, connections.count < maximumConnections else { network.cancel(); return }
            let connection = Connection(network, peer, lifetime: lifetime) { [weak self] id in self?.connections.removeValue(forKey: id) }
            connections[connection.id] = connection
            connection.start()
        }
        listener.start(queue: queue)
        withExtendedLifetime(supervisor) { dispatchMain() }
    }
}

var phase = StartupPhase.invocation
do {
    let args = CommandLine.arguments
    guard args.count == 4 || args.count == 5, let value = UInt16(args[1]), value >= 1024,
          let port = NWEndpoint.Port(rawValue: value), args[3].count == 64 else { throw Refused() }
    var connectionSeconds = compatibilityConnectionSeconds
    if args.count == 5 {
        guard let supplied = Int(args[4]), String(supplied) == args[4],
              supplied > compatibilityConnectionSeconds, supplied <= maximumConnectionSeconds else { throw Refused() }
        connectionSeconds = supplied
    }
    phase = .identity
    let tls = try readIdentity(pin: args[3])
    phase = .socketCustody
    let peer = try PrivatePeer(args[2])
    phase = .listener
    let ingress = try Ingress(port: port, identity: tls, peer: peer, connectionSeconds: connectionSeconds)
    ingress.run()
} catch {
    let stage = (error as? IdentityRefused)?.stage ?? phase.rawValue
    FileHandle.standardError.write(Data("Dedicated subscription native TLS ingress refused startup at \(stage).\n".utf8))
    exit(1)
}
