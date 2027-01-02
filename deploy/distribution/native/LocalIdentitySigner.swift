import CoreServices
import CryptoKit
import Darwin
import Foundation
import LocalAuthentication
import Security
import os

private enum Refused: Error { case request, custody, authorization, guardian, browser }

private enum Purpose: String {
    case session, bootstrap, exception, withdraw

    var prompt: String {
        switch self {
        case .session: return "Sign in to Confluxor on this Mac"
        case .bootstrap: return "Confirm ownership of the Confluxor personal workspace on this Mac"
        case .exception: return "Authorize a Confluxor guardrail exception operation on this Mac"
        case .withdraw: return "Withdraw the Confluxor local owner identity on this Mac"
        }
    }
}

private let maximumBlobSize = 4096
private let owner = geteuid()

private func base64url(_ data: Data) -> String {
    data.base64EncodedString()
        .replacingOccurrences(of: "+", with: "-")
        .replacingOccurrences(of: "/", with: "_")
        .replacingOccurrences(of: "=", with: "")
}

private func readChallenge() throws -> Data {
    let input = FileHandle.standardInput
    var frame = Data()
    while frame.count < 45 {
        guard let part = try input.read(upToCount: 45 - frame.count), !part.isEmpty else { break }
        frame.append(part)
    }
    guard frame.count == 44, frame.removeLast() == 10,
          frame.allSatisfy({ (65...90).contains($0) || (97...122).contains($0) ||
                             (48...57).contains($0) || $0 == 45 || $0 == 95 }),
          let encoded = String(data: frame, encoding: .ascii),
          let decoded = Data(base64Encoded: encoded.replacingOccurrences(of: "-", with: "+")
              .replacingOccurrences(of: "_", with: "/") + "="),
          decoded.count == 32, base64url(decoded) == encoded
    else { throw Refused.request }
    // CryptoKit hashes these canonical ASCII bytes. The API verifies the same bytes.
    return frame
}

private func denyOnlyACL(_ descriptor: Int32) -> Bool {
    guard let acl = acl_get_fd_np(descriptor, ACL_TYPE_EXTENDED) else { return errno == ENOENT }
    defer { acl_free(UnsafeMutableRawPointer(acl)) }
    var entry: acl_entry_t?
    var selector = ACL_FIRST_ENTRY
    while acl_get_entry(acl, Int32(selector.rawValue), &entry) == 0 {
        var tag = ACL_UNDEFINED_TAG
        guard let entry, acl_get_tag_type(entry, &tag) == 0, tag == ACL_EXTENDED_DENY else { return false }
        selector = ACL_NEXT_ENTRY
    }
    return errno == EINVAL
}

private func verifiedDirectory(_ descriptor: Int32, privateLeaf: Bool) -> Bool {
    var metadata = stat()
    var filesystem = statfs()
    guard fstat(descriptor, &metadata) == 0,
          metadata.st_mode & S_IFMT == S_IFDIR,
          metadata.st_uid == 0 || metadata.st_uid == owner,
          metadata.st_mode & 0o022 == 0,
          !privateLeaf || (metadata.st_uid == owner && metadata.st_mode & 0o7777 == 0o700),
          fstatfs(descriptor, &filesystem) == 0,
          filesystem.f_flags & UInt32(MNT_IGNORE_OWNERSHIP) == 0,
          denyOnlyACL(descriptor)
    else { return false }
    let type = withUnsafeBytes(of: &filesystem.f_fstypename) { String(bytes: $0.prefix { $0 != 0 }, encoding: .ascii) }
    return type == "apfs"
}

private func openCustody(_ path: String, name: String = "identity-key") throws -> Int32 {
    let parts = path.split(separator: "/", omittingEmptySubsequences: false)
    guard path.utf8.count <= 1024, parts.count >= 3, parts.first == "", parts.last == name[...],
          parts.dropFirst().allSatisfy({ !$0.isEmpty && $0 != "." && $0 != ".." &&
              !$0.utf8.contains(where: { $0 < 32 || $0 == 127 || $0 == 92 }) })
    else { throw Refused.custody }
    let flags = O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC
    var directory = open("/", flags)
    guard directory >= 0 else { throw Refused.custody }
    do {
        guard verifiedDirectory(directory, privateLeaf: false) else { throw Refused.custody }
        for index in 1..<(parts.count - 1) {
            let next = openat(directory, String(parts[index]), flags)
            guard next >= 0 else { throw Refused.custody }
            close(directory)
            directory = next
            guard verifiedDirectory(directory, privateLeaf: index == parts.count - 2)
            else { throw Refused.custody }
        }
        return directory
    } catch {
        close(directory)
        throw error
    }
}

private func readBlob(in directory: Int32, name: String = "identity-key") throws -> Data {
    let descriptor = openat(directory, name, O_RDONLY | O_NOFOLLOW | O_NONBLOCK | O_CLOEXEC)
    guard descriptor >= 0 else { throw Refused.custody }
    let file = FileHandle(fileDescriptor: descriptor, closeOnDealloc: true)
    defer { try? file.close() }
    var metadata = stat()
    guard fstat(descriptor, &metadata) == 0, metadata.st_mode & S_IFMT == S_IFREG,
          metadata.st_uid == owner, metadata.st_nlink == 1,
          [0o400, 0o600].contains(metadata.st_mode & 0o7777), denyOnlyACL(descriptor),
          metadata.st_size > 0, metadata.st_size <= maximumBlobSize
    else { throw Refused.custody }
    let length = Int(metadata.st_size)
    var data = Data()
    while data.count < length + 1 {
        guard let part = try file.read(upToCount: length + 1 - data.count), !part.isEmpty else { break }
        data.append(part)
    }
    guard data.count == length else { throw Refused.custody }
    return data
}

private func requireAbsent(in directory: Int32, name: String = "identity-key") throws {
    var existing = stat()
    guard fstatat(directory, name, &existing, AT_SYMLINK_NOFOLLOW) == -1, errno == ENOENT
    else { throw Refused.custody }
}

private func saveBlob(_ data: Data, in directory: Int32, name: String = "identity-key") throws {
    guard !data.isEmpty, data.count <= maximumBlobSize else { throw Refused.custody }
    let temporary = ".new-identity-" + UUID().uuidString
    let descriptor = openat(directory, temporary, O_WRONLY | O_CREAT | O_EXCL | O_NOFOLLOW | O_CLOEXEC, 0o600)
    guard descriptor >= 0 else { throw Refused.custody }
    let file = FileHandle(fileDescriptor: descriptor, closeOnDealloc: true)
    defer {
        try? file.close()
        unlinkat(directory, temporary, 0)
    }
    try file.write(contentsOf: data)
    try file.synchronize()
    guard denyOnlyACL(descriptor), renameatx_np(directory, temporary, directory, name, UInt32(RENAME_EXCL)) == 0
    else { throw Refused.custody }
}

private func authorizingContext(_ reason: String) throws -> LAContext {
    guard SecureEnclave.isAvailable else { throw Refused.authorization }
    let context = LAContext()
    context.localizedReason = reason
    context.localizedCancelTitle = "Cancel Confluxor authorization"
    context.touchIDAuthenticationAllowableReuseDuration = 0
    let accepted = OSAllocatedUnfairLock(initialState: false)
    let completed = DispatchSemaphore(value: 0)
    context.evaluatePolicy(.deviceOwnerAuthentication, localizedReason: reason) { success, _ in
        accepted.withLock { $0 = success }
        completed.signal()
    }
    guard completed.wait(timeout: .now() + 50) == .success, accepted.withLock({ $0 }) else {
        context.invalidate()
        throw Refused.authorization
    }
    return context
}

private func enroll(_ path: String) throws -> Data {
    let directory = try openCustody(path)
    defer { close(directory) }
    try requireAbsent(in: directory)
    let context = try authorizingContext("Enroll the Confluxor local owner on this Mac")
    defer { context.invalidate() }
    guard let access = SecAccessControlCreateWithFlags(nil, kSecAttrAccessibleWhenUnlockedThisDeviceOnly,
            [.privateKeyUsage, .userPresence], nil)
    else { throw Refused.authorization }
    let key = try SecureEnclave.P256.Signing.PrivateKey(compactRepresentable: false, accessControl: access,
        authenticationContext: context)
    var challenge = Data(count: 32)
    guard challenge.withUnsafeMutableBytes({ bytes in
        SecRandomCopyBytes(kSecRandomDefault, bytes.count, bytes.baseAddress!)
    }) == errSecSuccess else { throw Refused.authorization }
    let signature = try key.signature(for: challenge)
    guard key.publicKey.isValidSignature(signature, for: challenge) else { throw Refused.authorization }
    try saveBlob(key.dataRepresentation, in: directory)
    return key.publicKey.x963Representation
}

private func sign(_ path: String, purpose: Purpose, challenge: Data) throws -> Data {
    let directory = try openCustody(path)
    defer { close(directory) }
    let blob = try readBlob(in: directory)
    let context = try authorizingContext(purpose.prompt)
    defer { context.invalidate() }
    let key = try SecureEnclave.P256.Signing.PrivateKey(dataRepresentation: blob, authenticationContext: context)
    return try key.signature(for: challenge).rawRepresentation
}

// ChatGPT approvals. The format is in docs/implementation/personal-owner-approval-v1.md. They use a key of their own,
// so the commands above cannot sign an approval and an approval cannot sign in to Confluxor.

private let approvalKey = "chatgpt-approval-key"

#if !CONFLUXOR_STAND_IN
// Everything that needs the owner, the Secure Enclave, the browser or root. The checks bring their own version.
private enum ApprovalDevice {
    static let administrator: uid_t = 0

    static func account(_ user: uid_t) -> uid_t { user }

    // The second counter ignores changes of the clock and runs on while the Mac sleeps.
    static func now() -> (clock: Int64, running: Int64) {
        (Int64(Date().timeIntervalSince1970 * 1000), Int64(clock_gettime_nsec_np(CLOCK_MONOTONIC_RAW) / 1_000_000))
    }

    static func create(_ reason: String) throws -> (blob: Data, publicKey: Data) {
        let context = try authorizingContext(reason)
        defer { context.invalidate() }
        guard let access = SecAccessControlCreateWithFlags(nil, kSecAttrAccessibleWhenUnlockedThisDeviceOnly,
                [.privateKeyUsage, .userPresence], nil)
        else { throw Refused.authorization }
        let key = try SecureEnclave.P256.Signing.PrivateKey(compactRepresentable: false, accessControl: access,
            authenticationContext: context)
        let probe = Data(UUID().uuidString.utf8)
        guard key.publicKey.isValidSignature(try key.signature(for: probe), for: probe) else { throw Refused.authorization }
        return (key.dataRepresentation, key.publicKey.x963Representation)
    }

    static func sign(_ payload: Data, blob: Data, reason: String) throws -> Data {
        let context = try authorizingContext(reason)
        defer { context.invalidate() }
        let key = try SecureEnclave.P256.Signing.PrivateKey(dataRepresentation: blob, authenticationContext: context)
        return try key.signature(for: payload).rawRepresentation
    }

    // No other program is started, so the link is never in a program's arguments.
    static func open(_ link: URL) -> Bool { LSOpenCFURLRef(link as CFURL, nil) == noErr }
}
#endif

private func isIdentifier(_ text: String) -> Bool {
    text == UUID(uuidString: text)?.uuidString.lowercased() && text.contains { $0 != "0" && $0 != "-" }
}

/// A whole number in JSON. Foundation would also turn true and 1.0 into 1.
private func integer(_ value: Any?) -> Int64? {
    guard let number = value as? NSNumber, CFGetTypeID(number) != CFBooleanGetTypeID(), !CFNumberIsFloatType(number) else { return nil }
    return value as? Int64
}

private enum Approval: String {
    case signIn = "sign-in", confirm

    // Another meaning needs another text version, in the format too.
    func prompt(_ email: String?) -> String {
        switch self {
        case .signIn: return "start a new ChatGPT sign-in for Confluxor. After you approve, the OpenAI page opens in your browser"
        case .confirm: return "record that you checked your ChatGPT settings: the app limit for Confluxor is 10% and using credits is off. " +
            "ChatGPT account: \(email ?? "")"
        }
    }
}

private struct ApprovalChallenge {
    static let longest: Int64 = 120_000
    let payload: Data
    let nonce: String
    let email: String?
    let issued: Int64
    let expires: Int64

    init?(_ payload: Data, for approval: Approval) {
        guard let fields = (try? JSONSerialization.jsonObject(with: payload)) as? [String: Any],
              let installation = fields["installation"] as? String, isIdentifier(installation),
              let nonce = fields["nonce"] as? String,
              let random = Data(base64Encoded: nonce.replacingOccurrences(of: "-", with: "+").replacingOccurrences(of: "_", with: "/") + "="),
              random.count == 32, base64url(random) == nonce,
              let issued = integer(fields["issuedUnixMs"]), let expires = integer(fields["expiresUnixMs"]),
              issued > 0, expires > issued, expires - issued <= Self.longest
        else { return nil }
        let account = fields["account"] as? String
        let email = fields["email"] as? String
        if let account {
            guard account.utf8.count == 64, account.utf8.allSatisfy({ (48...57).contains($0) || (65...70).contains($0) }) else { return nil }
        }
        if let email { // Nothing that could change the prompt or need an escape.
            guard (1...254).contains(email.utf8.count), email.utf8.allSatisfy({ (33...126).contains($0) && $0 != 34 && $0 != 92 }) else { return nil }
        }
        guard approval == .confirm ? account != nil && email != nil : email == nil else { return nil }
        func quoted(_ text: String?) -> String { text.map { "\"\($0)\"" } ?? "null" }
        // Only these exact bytes are signed: no other field, order, spelling, purpose or text version.
        let exact = "{\"version\":1,\"purpose\":\"confluxor-chatgpt-owner-approval-v1\",\"approval\":\"\(approval.rawValue)\"," +
            "\"installation\":\"\(installation)\",\"account\":\(quoted(account)),\"email\":\(quoted(email)),\"text\":1," +
            "\"nonce\":\"\(nonce)\",\"issuedUnixMs\":\(issued),\"expiresUnixMs\":\(expires)}"
        guard payload == Data(exact.utf8) else { return nil }
        self.payload = payload
        self.nonce = nonce
        self.email = email
        self.issued = issued
        self.expires = expires
    }
}

/// The installed guard, found through settings that only an administrator can change.
private struct CredentialGuard {
    private static let maximumMessage = 32 * 1024
    private let account: uid_t
    private let socketPath: String

    init(settings path: String) throws {
        let parts = path.split(separator: "/", omittingEmptySubsequences: false)
        guard path.utf8.count <= 1024, parts.count >= 3, parts.first == "",
              parts.dropFirst().allSatisfy({ !$0.isEmpty && $0 != "." && $0 != ".." }) else { throw Refused.custody }
        func trusted(_ descriptor: Int32, _ type: mode_t) -> stat? {
            var entry = stat()
            var volume = statfs()
            // As for the key's folder: elsewhere the owner that macOS reports may not be the real one.
            guard fstat(descriptor, &entry) == 0, entry.st_mode & S_IFMT == type, entry.st_mode & 0o022 == 0,
                  fstatfs(descriptor, &volume) == 0, volume.f_flags & UInt32(MNT_IGNORE_OWNERSHIP) == 0,
                  withUnsafeBytes(of: &volume.f_fstypename, { $0.prefix { $0 != 0 }.elementsEqual("apfs".utf8) }),
                  entry.st_uid == ApprovalDevice.administrator || type == S_IFDIR && entry.st_uid == 0, denyOnlyACL(descriptor)
            else { return nil }
            return entry
        }
        var current = open("/", O_RDONLY | O_DIRECTORY | O_CLOEXEC)
        defer { if current >= 0 { close(current) } }
        for (index, part) in parts.enumerated().dropFirst() {
            guard current >= 0, trusted(current, S_IFDIR) != nil else { throw Refused.custody }
            let kind = index == parts.count - 1 ? O_NONBLOCK : O_DIRECTORY
            let next = openat(current, String(part), O_RDONLY | O_NOFOLLOW | O_CLOEXEC | kind)
            close(current)
            current = next
        }
        guard current >= 0, let entry = trusted(current, S_IFREG), entry.st_nlink == 1, entry.st_size <= 4096,
              let bytes = try FileHandle(fileDescriptor: current, closeOnDealloc: false).read(upToCount: 4097), bytes.count <= 4096,
              let fields = (try? JSONSerialization.jsonObject(with: bytes)) as? [String: Any], integer(fields["version"]) == 1,
              integer(fields["ownerUserId"]) == Int64(owner),
              let account = integer(fields["guardUserId"]).flatMap(uid_t.init(exactly:)), account != 0, account != owner,
              let folder = fields["socketDirectory"] as? String, folder.hasPrefix("/"),
              (folder + "/guard.sock").utf8.count < MemoryLayout.size(ofValue: sockaddr_un().sun_path)
        else { throw Refused.custody }
        self.account = account
        socketPath = folder + "/guard.sock"
    }

    /// Sends one request and returns the answer's details. Any other answer is an error.
    func ask(_ operation: String, _ details: [String: Any]) throws -> [String: Any] {
        let descriptor = socket(AF_UNIX, SOCK_STREAM, 0)
        guard descriptor >= 0 else { throw Refused.guardian }
        defer { close(descriptor) }
        var address = sockaddr_un()
        address.sun_family = sa_family_t(AF_UNIX)
        address.sun_len = UInt8(MemoryLayout<sockaddr_un>.size)
        withUnsafeMutableBytes(of: &address.sun_path) { $0.copyBytes(from: Array(socketPath.utf8) + [0]) }
        var noSignal: Int32 = 1
        var limit = timeval(tv_sec: 10, tv_usec: 0)
        let connected = withUnsafePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { connect(descriptor, $0, socklen_t(MemoryLayout<sockaddr_un>.size)) }
        }
        var user: uid_t = 0
        var group: gid_t = 0
        // The kernel names the account behind the socket. Nothing is sent to any other program.
        guard connected == 0, getpeereid(descriptor, &user, &group) == 0, ApprovalDevice.account(user) == account,
              setsockopt(descriptor, SOL_SOCKET, SO_NOSIGPIPE, &noSignal, socklen_t(MemoryLayout<Int32>.size)) == 0,
              setsockopt(descriptor, SOL_SOCKET, SO_RCVTIMEO, &limit, socklen_t(MemoryLayout<timeval>.size)) == 0,
              setsockopt(descriptor, SOL_SOCKET, SO_SNDTIMEO, &limit, socklen_t(MemoryLayout<timeval>.size)) == 0
        else { throw Refused.guardian }

        let message = try JSONSerialization.data(withJSONObject:
            ["version": 1, "provider": "chatgpt", "operation": operation, "details": details] as [String: Any])
        var frame = withUnsafeBytes(of: UInt32(message.count).bigEndian) { Data($0) } + message
        while !frame.isEmpty {
            let count = frame.withUnsafeBytes { send(descriptor, $0.baseAddress, $0.count, 0) }
            guard count > 0 else { throw Refused.guardian }
            frame = Data(frame.dropFirst(count))
        }
        func receive(_ count: Int) throws -> Data {
            var data = Data()
            var buffer = [UInt8](repeating: 0, count: count)
            while data.count < count {
                let got = recv(descriptor, &buffer, count - data.count, 0)
                guard got > 0 else { throw Refused.guardian }
                data.append(contentsOf: buffer[0..<got])
            }
            return data
        }
        let length = try receive(4).reduce(0) { $0 << 8 | Int($1) }
        guard length > 0, length <= Self.maximumMessage,
              let answer = (try? JSONSerialization.jsonObject(with: receive(length))) as? [String: Any],
              integer(answer["version"]) == 1, answer.keys.allSatisfy({ $0 == "version" || $0 == "details" }),
              let fields = (answer["details"] ?? [String: Any]()) as? [String: Any]
        else { throw Refused.guardian }
        return fields
    }
}

/// Only OpenAI's sign-in page, and only when the browser then returns to this Mac. Every name is written plainly and
/// appears once, so that no second return address can hide behind another spelling.
private func signInLink(_ text: String) -> URL? {
    let start = "https://auth.openai.com/api/accounts/authorize?"
    guard text.utf8.count <= 8192, text.hasPrefix(start) else { return nil }
    var fields: [Substring: Substring] = [:]
    for part in text.dropFirst(start.count).split(separator: "&", omittingEmptySubsequences: false) {
        guard let match = part.wholeMatch(of: #/([a-z_]+)=((?:[A-Za-z0-9._~-]|%[0-9A-F]{2})*)/#),
              fields.updateValue(match.2, forKey: match.1) == nil else { return nil }
    }
    guard let back = fields["redirect_uri"]?.wholeMatch(of: #/http%3A%2F%2F127\.0\.0\.1%3A([1-9][0-9]{0,4})%2Fauth%2Fcallback/#),
          UInt16(back.1) != nil, let link = URL(string: text), link.absoluteString == text else { return nil }
    return link
}

private func enrollApprovals(_ path: String) throws -> Data {
    let directory = try openCustody(path, name: approvalKey)
    defer { close(directory) }
    try requireAbsent(in: directory, name: approvalKey)
    let key = try ApprovalDevice.create("create the key for your ChatGPT approvals in Confluxor")
    try saveBlob(key.blob, in: directory, name: approvalKey)
    return key.publicKey
}

private func approve(_ path: String, settings: String, approval: Approval, operation: String) throws {
    let directory = try openCustody(path, name: approvalKey)
    defer { close(directory) }
    let blob = try readBlob(in: directory, name: approvalKey)
    let guardian = try CredentialGuard(settings: settings)

    let asked = ApprovalDevice.now()
    let answer = try guardian.ask("challenge", ["approval": approval.rawValue, "operation": operation])
    let received = ApprovalDevice.now()
    guard answer.count == 1, let encoded = answer["payload"] as? String, let payload = Data(base64Encoded: encoded),
          let challenge = ApprovalChallenge(payload, for: approval),
          received.clock >= challenge.issued, received.clock < challenge.expires else { throw Refused.guardian }

    let signature: Data
    do {
        signature = try ApprovalDevice.sign(challenge.payload, blob: blob, reason: approval.prompt(challenge.email))
        let now = ApprovalDevice.now()
        guard now.clock >= challenge.issued, now.clock < challenge.expires,
              now.running - asked.running < challenge.expires - received.clock else { throw Refused.authorization }
    } catch {
        _ = try? guardian.ask("decline", ["nonce": challenge.nonce]) // The challenge would also end by itself.
        throw Refused.authorization
    }
    let result = try guardian.ask("approve", ["version": 1, "algorithm": "ES256",
        "payload": challenge.payload.base64EncodedString(), "signature": signature.base64EncodedString()])
    switch approval {
    case .confirm:
        guard result.isEmpty else { throw Refused.guardian }
    case .signIn:
        guard result.count == 1, let link = (result["link"] as? String).flatMap(signInLink) else { throw Refused.guardian }
        guard ApprovalDevice.open(link) else { throw Refused.browser }
    }
}

do {
    guard owner != 0 else { throw Refused.request }
    let arguments = CommandLine.arguments
    let output: Data
    switch (arguments.count, arguments.dropFirst().first) {
    case (3, "enroll"):
        output = try enroll(arguments[2])
    case (4, "sign"):
        guard let purpose = Purpose(rawValue: arguments[3]) else { throw Refused.request }
        output = try sign(arguments[2], purpose: purpose, challenge: readChallenge())
    case (3, "chatgpt-enroll"):
        output = try enrollApprovals(arguments[2])
    case (6, "chatgpt-approve"):
        guard let approval = Approval(rawValue: arguments[4]), isIdentifier(arguments[5]) else { throw Refused.request }
        try approve(arguments[2], settings: arguments[3], approval: approval, operation: arguments[5])
        FileHandle.standardOutput.write(Data("approved\n".utf8))
        exit(0)
    default:
        throw Refused.request
    }
    FileHandle.standardOutput.write(Data((base64url(output) + "\n").utf8))
} catch {
    FileHandle.standardError.write(Data("Confluxor local identity operation refused.\n".utf8))
    switch error {
    case Refused.request: exit(2)
    case Refused.custody: exit(3)
    case Refused.guardian: exit(5)
    case Refused.browser: exit(6)
    default: exit(4)
    }
}
