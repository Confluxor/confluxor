import CryptoKit
import Darwin
import Foundation

// Replaces the owner, the Secure Enclave, the browser and the clocks in the checks. The product build never compiles
// this file. The checks steer it with environment variables, which the product does not read.
enum ApprovalDevice {
    struct Dismissed: Error {}
    private static let steer = ProcessInfo.processInfo.environment
    nonisolated(unsafe) private static var prompted = false

    private static func number(_ name: String) -> Int64 { Int64(steer[name] ?? "") ?? 0 }
    private static func note(_ line: String) {
        guard let path = steer["STAND_IN_NOTES"], let file = FileHandle(forWritingAtPath: path) else { exit(99) }
        file.seekToEndOfFile()
        file.write(Data((line + "\n").utf8))
        try? file.close()
    }

    // The account that must own the installed settings. Zero shows what happens to a file that is not root's.
    static let administrator: uid_t = steer["STAND_IN_ADMINISTRATOR"].flatMap(uid_t.init) ?? geteuid()

    // The checks have one account, so the kernel's true answer is replaced only when it is that account.
    static func account(_ user: uid_t) -> uid_t { user == geteuid() ? uid_t(number("STAND_IN_PEER")) : 0 }

    static func now() -> (clock: Int64, running: Int64) {
        let clock = Int64(Date().timeIntervalSince1970 * 1000)
        let running = Int64(clock_gettime_nsec_np(CLOCK_MONOTONIC_RAW) / 1_000_000)
        return prompted ? (clock + number("STAND_IN_CLOCK_MOVES"), running + number("STAND_IN_TIME_PASSES")) : (clock, running)
    }

    static func create(_ reason: String) throws -> (blob: Data, publicKey: Data) {
        note("prompt " + reason)
        if steer["STAND_IN_OWNER"] == "dismisses" { throw Dismissed() }
        let key = P256.Signing.PrivateKey(compactRepresentable: false)
        return (key.rawRepresentation, key.publicKey.x963Representation)
    }

    static func sign(_ payload: Data, blob: Data, reason: String) throws -> Data {
        note("prompt " + reason)
        prompted = true
        if steer["STAND_IN_OWNER"] == "dismisses" { throw Dismissed() }
        return try P256.Signing.PrivateKey(rawRepresentation: blob).signature(for: payload).rawRepresentation
    }

    static func open(_ link: URL) -> Bool {
        note("BROWSER " + link.absoluteString)
        return steer["STAND_IN_BROWSER"] != "missing"
    }
}
