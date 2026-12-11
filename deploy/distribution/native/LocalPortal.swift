import AppKit
import Darwin
import Security
import WebKit

private enum PortalError: Error { case origin, anchor, contentRules }

private struct LoopbackOrigin {
    let port: Int
    let page: URL

    init(_ input: String) throws {
        guard let components = URLComponents(string: input),
              let port = components.port, (1024...65535).contains(port),
              input == "https://127.0.0.1:\(port)/",
              let page = URL(string: input + "console")
        else { throw PortalError.origin }
        self.port = port
        self.page = page
    }

    func allows(_ url: URL?) -> Bool {
        guard let url, let parts = URLComponents(url: url, resolvingAgainstBaseURL: false) else { return false }
        return parts.scheme == "https" && parts.host == "127.0.0.1" &&
            parts.port == port && parts.user == nil && parts.password == nil
    }

    var rules: String {
        """
        [
          {"trigger":{"url-filter":".*"},"action":{"type":"block"}},
          {"trigger":{"url-filter":"^https://127\\\\.0\\\\.0\\\\.1:\(port)/"},"action":{"type":"ignore-previous-rules"}}
        ]
        """
    }
}

private func readAnchor(_ path: String) throws -> SecCertificate {
    // The guided launcher always uses the exact owner-private anchor for this local installation.
    let user = geteuid()
    guard user != 0, let account = getpwuid(user) else { throw PortalError.anchor }
    let home = String(cString: account.pointee.pw_dir)
    let directory = home + "/.confluxor-local/profile"
    guard path == directory + "/management-ca.pem" else { throw PortalError.anchor }
    let directoryFd = open(directory, O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC)
    guard directoryFd >= 0 else { throw PortalError.anchor }
    defer { close(directoryFd) }
    var parent = stat()
    guard fstat(directoryFd, &parent) == 0, parent.st_uid == user, parent.st_mode & 0o7777 == 0o700
    else { throw PortalError.anchor }
    let descriptor = openat(directoryFd, "management-ca.pem", O_RDONLY | O_NOFOLLOW | O_NONBLOCK | O_CLOEXEC)
    guard descriptor >= 0 else { throw PortalError.anchor }
    let file = FileHandle(fileDescriptor: descriptor, closeOnDealloc: true)
    defer { try? file.close() }
    var metadata = stat()
    guard fstat(descriptor, &metadata) == 0, metadata.st_uid == user, metadata.st_nlink == 1,
          metadata.st_mode & S_IFMT == S_IFREG, [0o400, 0o600].contains(metadata.st_mode & 0o7777),
          metadata.st_size > 0, metadata.st_size <= 32768
    else { throw PortalError.anchor }

    let length = Int(metadata.st_size)
    var pem = Data()
    while pem.count < length + 1 {
        guard let data = try file.read(upToCount: length + 1 - pem.count), !data.isEmpty else { break }
        pem.append(data)
    }
    guard pem.count == length, let text = String(data: pem, encoding: .ascii) else { throw PortalError.anchor }
    let lines = text.split(separator: "\n", omittingEmptySubsequences: true)
    guard lines.count >= 3, lines.first == "-----BEGIN CERTIFICATE-----", lines.last == "-----END CERTIFICATE-----",
          let der = Data(base64Encoded: lines.dropFirst().dropLast().joined()),
          let certificate = SecCertificateCreateWithData(nil, der as CFData)
    else { throw PortalError.anchor }
    return certificate
}

@MainActor
private final class Portal: NSObject, NSApplicationDelegate, WKNavigationDelegate {
    private let origin: LoopbackOrigin
    private let anchor: SecCertificate
    private let rulesDirectory: URL
    private var contentRuleStore: WKContentRuleListStore?
    private var window: NSWindow?
    private var displayedPage = false
    private(set) var failed = false

    init(origin: LoopbackOrigin, anchor: SecCertificate, rulesDirectory: URL) {
        self.origin = origin
        self.anchor = anchor
        self.rulesDirectory = rulesDirectory
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        guard let store = WKContentRuleListStore(url: rulesDirectory) else { return fail() }
        contentRuleStore = store
        store.compileContentRuleList(forIdentifier: "ConfluxorLocalOrigin", encodedContentRuleList: origin.rules) { [weak self] list, _ in
            guard let self else { return }
            guard let list else { return self.fail() }
            self.open(list)
        }
    }

    private func open(_ rules: WKContentRuleList) {
        let configuration = WKWebViewConfiguration()
        configuration.websiteDataStore = .nonPersistent()
        configuration.userContentController.add(rules)
        configuration.preferences.javaScriptCanOpenWindowsAutomatically = false
        let view = WKWebView(frame: .zero, configuration: configuration)
        view.navigationDelegate = self
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 1200, height: 800),
            styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
        self.window = window
        window.isReleasedWhenClosed = false
        window.title = "Confluxor"
        window.contentView = view
        window.center()
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        view.load(URLRequest(url: origin.page, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 15))
    }

    private func fail() {
        failed = true
        stop()
    }

    private func stop() {
        NSApp.stop(nil)
        let wake = NSEvent.otherEvent(with: .applicationDefined, location: .zero, modifierFlags: [],
            timestamp: 0, windowNumber: 0, context: nil, subtype: 0, data1: 0, data2: 0)
        if let wake { NSApp.postEvent(wake, atStart: false) }
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        stop()
        return false
    }

    func webView(_ view: WKWebView, decidePolicyFor action: WKNavigationAction,
                 decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        decisionHandler(action.targetFrame != nil && origin.allows(action.request.url) && !action.shouldPerformDownload ? .allow : .cancel)
    }

    func webView(_ view: WKWebView, decidePolicyFor response: WKNavigationResponse,
                 decisionHandler: @escaping (WKNavigationResponsePolicy) -> Void) {
        decisionHandler(origin.allows(response.response.url) && response.canShowMIMEType ? .allow : .cancel)
    }

    func webView(_ view: WKWebView, didReceive challenge: URLAuthenticationChallenge,
                 completionHandler: @escaping (URLSession.AuthChallengeDisposition, URLCredential?) -> Void) {
        let space = challenge.protectionSpace
        guard challenge.previousFailureCount == 0, !space.isProxy(), space.protocol == "https",
              space.host == "127.0.0.1", space.port == origin.port,
              space.authenticationMethod == NSURLAuthenticationMethodServerTrust, let trust = space.serverTrust,
              SecTrustSetPolicies(trust, SecPolicyCreateSSL(true, "127.0.0.1" as CFString)) == errSecSuccess,
              SecTrustSetAnchorCertificates(trust, [anchor] as CFArray) == errSecSuccess,
              SecTrustSetAnchorCertificatesOnly(trust, true) == errSecSuccess,
              SecTrustSetNetworkFetchAllowed(trust, false) == errSecSuccess,
              SecTrustEvaluateWithError(trust, nil)
        else {
            completionHandler(.cancelAuthenticationChallenge, nil)
            return
        }
        completionHandler(.useCredential, URLCredential(trust: trust))
    }

    func webView(_ view: WKWebView, didFinish navigation: WKNavigation!) {
        displayedPage = true
    }

    func webView(_ view: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: Error) {
        if !displayedPage { fail() }
    }
}

@MainActor
private func run() throws -> Int32 {
    let arguments = CommandLine.arguments
    guard arguments.count == 3 else { throw PortalError.origin }
    let origin = try LoopbackOrigin(arguments[1])
    let anchor = try readAnchor(arguments[2])
    let directory = FileManager.default.temporaryDirectory.appendingPathComponent("confluxor-portal-" + UUID().uuidString)
    try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false,
        attributes: [.posixPermissions: 0o700])
    defer { try? FileManager.default.removeItem(at: directory) }

    let app = NSApplication.shared
    let portal = Portal(origin: origin, anchor: anchor, rulesDirectory: directory)
    app.setActivationPolicy(.regular)
    app.delegate = portal
    app.run()
    return portal.failed ? 2 : 0
}

MainActor.assumeIsolated {
    do {
        let status = try run()
        if status != 0 { throw PortalError.contentRules }
    } catch {
        FileHandle.standardError.write(Data("The Confluxor local portal could not open with verified loopback TLS.\n".utf8))
        exit(2)
    }
}
