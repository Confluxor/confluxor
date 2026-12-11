import CryptoKit
import Darwin
import Foundation
import LocalAuthentication
import Security
import os

private enum Refused: Error { case request, custody, authorization }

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

private func openCustody(_ path: String) throws -> Int32 {
    let parts = path.split(separator: "/", omittingEmptySubsequences: false)
    guard path.utf8.count <= 1024, parts.count >= 3, parts.first == "", parts.last == "identity-key",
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

private func readBlob(in directory: Int32) throws -> Data {
    let descriptor = openat(directory, "identity-key", O_RDONLY | O_NOFOLLOW | O_NONBLOCK | O_CLOEXEC)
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

private func requireAbsent(in directory: Int32) throws {
    var existing = stat()
    guard fstatat(directory, "identity-key", &existing, AT_SYMLINK_NOFOLLOW) == -1, errno == ENOENT
    else { throw Refused.custody }
}

private func saveBlob(_ data: Data, in directory: Int32) throws {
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
    guard denyOnlyACL(descriptor), renameatx_np(directory, temporary, directory, "identity-key", UInt32(RENAME_EXCL)) == 0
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
    default:
        throw Refused.request
    }
    FileHandle.standardOutput.write(Data((base64url(output) + "\n").utf8))
} catch {
    FileHandle.standardError.write(Data("Confluxor local identity operation refused.\n".utf8))
    switch error {
    case Refused.request: exit(2)
    case Refused.custody: exit(3)
    default: exit(4)
    }
}
