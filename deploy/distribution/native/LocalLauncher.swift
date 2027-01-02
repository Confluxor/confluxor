import AppKit

// The entry point of Confluxor.app. It drives the installed host's own local commands and nothing else: it opens the
// portal, and prepares or starts an installation only after the user agrees. A Mac without one gets a named profile.
struct HostResult: Sendable {
    let code: Int32
    let output: String
    let error: String
}

func hostCommand(_ host: URL, _ arguments: [String]) -> HostResult {
    // Files, not pipes: a long "local start" must never block on a full pipe.
    let folder = FileManager.default.temporaryDirectory.appendingPathComponent("confluxor-app-" + UUID().uuidString)
    defer { try? FileManager.default.removeItem(at: folder) }
    do {
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: false,
            attributes: [.posixPermissions: 0o700])
        let out = folder.appendingPathComponent("out"), err = folder.appendingPathComponent("err")
        for file in [out, err] {
            guard FileManager.default.createFile(atPath: file.path, contents: nil, attributes: [.posixPermissions: 0o600])
            else { throw CocoaError(.fileWriteUnknown) }
        }
        let process = Process()
        process.executableURL = host
        process.arguments = arguments
        process.standardInput = FileHandle.nullDevice
        process.standardOutput = try FileHandle(forWritingTo: out)
        process.standardError = try FileHandle(forWritingTo: err)
        try process.run()
        process.waitUntilExit()
        return HostResult(code: process.terminationStatus,
                          output: (try? String(contentsOf: out, encoding: .utf8)) ?? "",
                          error: (try? String(contentsOf: err, encoding: .utf8)) ?? "")
    } catch {
        return HostResult(code: 1, output: "", error: "Confluxor could not run its local host.")
    }
}

// A Mac with no default installation uses this named profile, prepared by the app on first launch.
private func openProfile(_ name: String, host: ([String]) -> HostResult, ask: (String, String, String) -> Bool) -> Int32 {
    let local = ["local", "--profile", name]
    while true {
        var result = host(local + ["status"])
        // Preparation that stopped early leaves a profile the same command can finish.
        let unprepared = result.code != 0 &&
            ["PROFILE_NOT_FOUND", "CONFIGURATION_INCOMPLETE"].contains { result.error.contains($0) }
        if unprepared {
            guard ask("Set up Confluxor?", "This creates a private database in your home folder with PostgreSQL 17, " +
                      "then starts Confluxor using your macOS account.", "Set Up") else { return 0 }
            result = host(local + ["prepare"])
            if result.code == 0 { result = host(local + ["start"]) }
        } else if result.code == 0 && result.output.contains("prepared and stopped") {
            guard ask("Confluxor is not running.", "Start it using your macOS account?", "Start") else { return 0 }
            result = host(local + ["start"])
        }
        if result.code == 0 { result = host(local + ["portal"]) }
        if result.code == 0 { return 0 }
        let message = result.error.trimmingCharacters(in: .whitespacesAndNewlines)
        // Local Setup opens the default profile, so a named one is retried here instead.
        guard ask(message.isEmpty ? "Confluxor could not open." : message, "Fix the problem, then try again.",
                  "Try Again") else { return result.code }
    }
}

func openConfluxor(host: ([String]) -> HostResult, ask: (String, String, String) -> Bool, openSetup: () -> Void,
                   firstLaunchProfile: String? = nil) -> Int32 {
    func isMissing(_ message: String) -> Bool {
        ["No local installation exists", "PROFILE_NOT_FOUND"].contains { message.contains($0) }
    }
    func report(_ result: HostResult) -> Int32 {
        let message = result.error.trimmingCharacters(in: .whitespacesAndNewlines)
        // A first launch is not a failure, so it gets its own headline instead of the command's words.
        if ask(isMissing(message) ? "Confluxor is not set up yet." : message.isEmpty ? "Confluxor could not open." : message,
               "Local Setup prepares, starts and checks your installation.", "Open Local Setup") { openSetup() }
        return result.code
    }

    let status = host(["local", "status"])
    if let name = firstLaunchProfile, status.code != 0, isMissing(status.error) {
        return openProfile(name, host: host, ask: ask)
    }
    if status.code != 0 { return report(status) }
    if status.output.contains("prepared and stopped") {
        guard ask("Confluxor is not running.", "Start it using your macOS account?", "Start") else { return 0 }
        let start = host(["local", "start"])
        if start.code != 0 { return report(start) }
    }
    let portal = host(["local", "portal"])
    return portal.code == 0 ? 0 : report(portal)
}

@MainActor
private final class Launcher: NSObject, NSApplicationDelegate {
    // Confluxor.app sits inside the runtime directory, beside host/.
    private let runtime = Bundle.main.bundleURL.deletingLastPathComponent()

    func applicationDidFinishLaunching(_ notification: Notification) {
        let host = runtime.appendingPathComponent("host/ConfluxorHost")
        let setup = runtime.appendingPathComponent("local-setup.command")
        // The portal command lasts as long as its window, so it runs away from the main thread.
        DispatchQueue.global().async {
            let status = openConfluxor(
                host: { hostCommand(host, $0) },
                ask: { message, detail, button in DispatchQueue.main.sync { confirm(message, detail, button) } },
                openSetup: { DispatchQueue.main.sync { _ = NSWorkspace.shared.open(setup) } },
                firstLaunchProfile: "personal")
            exit(status)
        }
    }

    // Opening the app again brings the existing portal window forward instead of starting a second one.
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        guard let identifier = Bundle.main.bundleIdentifier else { return false }
        for running in NSRunningApplication.runningApplications(withBundleIdentifier: identifier)
        where running.processIdentifier != ProcessInfo.processInfo.processIdentifier {
            running.activate()
        }
        return false
    }
}

@MainActor
private func confirm(_ message: String, _ detail: String, _ button: String) -> Bool {
    NSApp.activate(ignoringOtherApps: true)
    let alert = NSAlert()
    alert.messageText = message
    alert.informativeText = detail
    alert.addButton(withTitle: button)
    alert.addButton(withTitle: "Cancel")
    return alert.runModal() == .alertFirstButtonReturn
}

MainActor.assumeIsolated {
    let app = NSApplication.shared
    let launcher = Launcher()
    app.setActivationPolicy(.accessory)
    app.delegate = launcher
    app.run()
}
