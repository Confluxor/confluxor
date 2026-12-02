import Foundation
import Security

let accounts = [
    "app": "orchestrator_app",
    "migrator": "orchestrator_migrator",
    "test": "orchestrator_test",
    "test-migrator": "orchestrator_test_migrator"
]
let arguments = CommandLine.arguments
guard arguments.count == 3, let account = accounts[arguments[2]] else { exit(1) }
let operation = arguments[1]
let service = "engineering-orchestrator.postgresql." + arguments[2]

var keychain: SecKeychain?
guard SecKeychainCopyDefault(&keychain) == errSecSuccess, let keychain else { exit(1) }
// This process may fail with a locked Keychain or an ACL that requires interaction.
guard SecKeychainSetUserInteractionAllowed(false) == errSecSuccess else { exit(1) }

func isPipe(_ descriptor: Int32) -> Bool {
    var attributes = stat()
    return fstat(descriptor, &attributes) == 0 &&
        (attributes.st_mode & mode_t(S_IFMT)) == mode_t(S_IFIFO)
}

let query: [String: Any] = [
    kSecClass as String: kSecClassGenericPassword,
    kSecAttrService as String: service
]
var search = query
search[kSecMatchSearchList as String] = [keychain]
var metadata = search
metadata[kSecMatchLimit as String] = kSecMatchLimitAll
metadata[kSecReturnAttributes as String] = true

switch operation {
case "get":
    guard isPipe(STDOUT_FILENO) else { exit(1) }
    var result: CFTypeRef?
    let status = SecItemCopyMatching(metadata as CFDictionary, &result)
    if status == errSecItemNotFound { exit(3) }
    guard status == errSecSuccess, let items = result as? [[String: Any]], items.count == 1,
          let existingAccount = items[0][kSecAttrAccount as String] as? String else { exit(1) }
    search[kSecAttrAccount as String] = existingAccount
    search[kSecMatchLimit as String] = kSecMatchLimitOne
    search[kSecReturnData as String] = true
    result = nil
    guard SecItemCopyMatching(search as CFDictionary, &result) == errSecSuccess,
          let data = result as? Data, data.count == 64 else { exit(1) }
    FileHandle.standardOutput.write(data)
case "add":
    guard isPipe(STDIN_FILENO) else { exit(1) }
    var data = Data()
    do {
        while data.count < 65 {
            guard let chunk = try FileHandle.standardInput.read(upToCount: 65 - data.count),
                  !chunk.isEmpty else { break }
            data.append(chunk)
        }
    } catch { exit(1) }
    guard data.count == 64,
          data.allSatisfy({ (48...57).contains($0) || (65...70).contains($0) || (97...102).contains($0) })
    else { exit(1) }
    var existing: CFTypeRef?
    let lookup = SecItemCopyMatching(metadata as CFDictionary, &existing)
    if lookup == errSecSuccess { exit(4) }
    guard lookup == errSecItemNotFound else { exit(1) }
    var item = query
    item[kSecAttrAccount as String] = account
    item[kSecUseKeychain as String] = keychain
    item[kSecValueData as String] = data
    let status = SecItemAdd(item as CFDictionary, nil)
    if status == errSecDuplicateItem { exit(4) }
    guard status == errSecSuccess else { exit(1) }
default:
    exit(1)
}
