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

private func validProfileName(_ name: String) -> Bool {
    let bytes = name.utf8
    func letter(_ value: UInt8) -> Bool { (97...122).contains(value) }
    func digit(_ value: UInt8) -> Bool { (48...57).contains(value) }

    guard name != "default", (1...32).contains(bytes.count), let first = bytes.first, let last = bytes.last,
          letter(first), letter(last) || digit(last), !name.contains("--")
    else { return false }
    return bytes.allSatisfy { letter($0) || digit($0) || $0 == 45 }
}

private func hasNoGrantingACL(_ descriptor: Int32) -> Bool {
    guard let acl = acl_get_fd_np(descriptor, ACL_TYPE_EXTENDED) else { return errno == ENOENT }
    defer { _ = acl_free(UnsafeMutableRawPointer(acl)) }
    var selector = ACL_FIRST_ENTRY
    var entry: acl_entry_t?
    while acl_get_entry(acl, selector.rawValue, &entry) == 0 {
        var tag = ACL_UNDEFINED_TAG
        guard acl_get_tag_type(entry, &tag) == 0, tag == ACL_EXTENDED_DENY else { return false }
        selector = ACL_NEXT_ENTRY
    }
    return errno == EINVAL
}

private func openAnchorDirectory(home: String, name: String?, path: String, owner: uid_t) throws -> Int32 {
    let flags = O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC
    let components: [String]
    if let name {
        guard validProfileName(name) else { throw PortalError.anchor }
        components = [".confluxor-local-profiles", name, "profile"]
    } else {
        components = [".confluxor-local", "profile"]
    }
    let expectedPath = home + "/" + components.joined(separator: "/") + "/management-ca.pem"
    guard path == expectedPath else { throw PortalError.anchor }

    var parent = open(home, flags)
    guard parent >= 0 else { throw PortalError.anchor }
    var homeMetadata = stat()
    guard fstat(parent, &homeMetadata) == 0, homeMetadata.st_uid == owner,
          homeMetadata.st_mode & 0o022 == 0, hasNoGrantingACL(parent)
    else { close(parent); throw PortalError.anchor }
    for component in components {
        let child = openat(parent, component, flags)
        close(parent)
        guard child >= 0 else { throw PortalError.anchor }
        var metadata = stat()
        guard fstat(child, &metadata) == 0, metadata.st_uid == owner, metadata.st_mode & 0o7777 == 0o700,
              hasNoGrantingACL(child)
        else { close(child); throw PortalError.anchor }
        parent = child
    }
    return parent
}

private func readPrivateProfileFile(_ fileName: String, anchorPath: String, name: String?, limit: Int) throws -> Data {
    // Bind the selected profile to the logged-in account's real home and its private anchor.
    let user = geteuid()
    guard user != 0, let account = getpwuid(user) else { throw PortalError.anchor }
    let home = String(cString: account.pointee.pw_dir)
    let directoryFd = try openAnchorDirectory(home: home, name: name, path: anchorPath, owner: user)
    defer { close(directoryFd) }
    var parent = stat()
    guard fstat(directoryFd, &parent) == 0, parent.st_uid == user, parent.st_mode & 0o7777 == 0o700
    else { throw PortalError.anchor }
    let descriptor = openat(directoryFd, fileName, O_RDONLY | O_NOFOLLOW | O_NONBLOCK | O_CLOEXEC)
    guard descriptor >= 0 else { throw PortalError.anchor }
    let file = FileHandle(fileDescriptor: descriptor, closeOnDealloc: true)
    defer { try? file.close() }
    var metadata = stat()
    guard fstat(descriptor, &metadata) == 0, metadata.st_uid == user, metadata.st_nlink == 1,
          metadata.st_mode & S_IFMT == S_IFREG, [0o400, 0o600].contains(metadata.st_mode & 0o7777),
          metadata.st_size > 0, metadata.st_size <= limit, hasNoGrantingACL(descriptor)
    else { throw PortalError.anchor }

    let length = Int(metadata.st_size)
    var pem = Data()
    while pem.count < length + 1 {
        guard let data = try file.read(upToCount: length + 1 - pem.count), !data.isEmpty else { break }
        pem.append(data)
    }
    guard pem.count == length else { throw PortalError.anchor }
    return pem
}

private func readAnchor(_ path: String, name: String?) throws -> SecCertificate {
    let pem = try readPrivateProfileFile("management-ca.pem", anchorPath: path, name: name, limit: 32768)
    guard let text = String(data: pem, encoding: .ascii) else { throw PortalError.anchor }
    let lines = text.split(separator: "\n", omittingEmptySubsequences: true)
    guard lines.count >= 3, lines.first == "-----BEGIN CERTIFICATE-----", lines.last == "-----END CERTIFICATE-----",
          let der = Data(base64Encoded: lines.dropFirst().dropLast().joined()),
          let certificate = SecCertificateCreateWithData(nil, der as CFData)
    else { throw PortalError.anchor }
    return certificate
}

private func credentialForLoopback(_ challenge: URLAuthenticationChallenge, port: Int,
                                   anchor: SecCertificate) -> URLCredential? {
    let space = challenge.protectionSpace
    guard challenge.previousFailureCount == 0, !space.isProxy(), space.protocol == "https",
          space.host == "127.0.0.1", space.port == port,
          space.authenticationMethod == NSURLAuthenticationMethodServerTrust, let trust = space.serverTrust,
          SecTrustSetPolicies(trust, SecPolicyCreateSSL(true, "127.0.0.1" as CFString)) == errSecSuccess,
          SecTrustSetAnchorCertificates(trust, [anchor] as CFArray) == errSecSuccess,
          SecTrustSetAnchorCertificatesOnly(trust, true) == errSecSuccess,
          SecTrustSetNetworkFetchAllowed(trust, false) == errSecSuccess,
          SecTrustEvaluateWithError(trust, nil)
    else { return nil }
    return URLCredential(trust: trust)
}

private final class LocalSessionTransport: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
    private let port: Int
    private let anchor: SecCertificate

    init(port: Int, anchor: SecCertificate) {
        self.port = port
        self.anchor = anchor
    }

    func urlSession(_ session: URLSession, didReceive challenge: URLAuthenticationChallenge,
                    completionHandler: @escaping @Sendable (URLSession.AuthChallengeDisposition, URLCredential?) -> Void) {
        if let credential = credentialForLoopback(challenge, port: port, anchor: anchor) {
            completionHandler(.useCredential, credential)
        } else {
            completionHandler(.cancelAuthenticationChallenge, nil)
        }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest, completionHandler: @escaping @Sendable (URLRequest?) -> Void) {
        completionHandler(nil)
    }
}

@MainActor
private final class Portal: NSObject, NSApplicationDelegate, WKNavigationDelegate, WKScriptMessageHandlerWithReply {
    private let origin: LoopbackOrigin
    private let anchor: SecCertificate
    private let rulesDirectory: URL
    private let anchorPath: String
    private let profileName: String?
    private var contentRuleStore: WKContentRuleListStore?
    private var window: NSWindow?
    private var displayedPage = false
    private(set) var failed = false

    init(origin: LoopbackOrigin, anchor: SecCertificate, rulesDirectory: URL, anchorPath: String, profileName: String?) {
        self.origin = origin
        self.anchor = anchor
        self.rulesDirectory = rulesDirectory
        self.anchorPath = anchorPath
        self.profileName = profileName
    }

    func applicationWillFinishLaunching(_ notification: Notification) {
        NSApp.mainMenu = mainMenu()
    }

    // AppKit supplies no menu to a bare executable, so Quit, the editing shortcuts and Window need one.
    private func mainMenu() -> NSMenu {
        let bar = NSMenu()
        func add(_ title: String, _ items: [NSMenuItem]) -> NSMenu {
            let menu = NSMenu(title: title)
            items.forEach(menu.addItem)
            let top = NSMenuItem(title: title, action: nil, keyEquivalent: "")
            top.submenu = menu
            bar.addItem(top)
            return menu
        }
        func item(_ title: String, _ action: String, _ key: String = "",
                  _ modifiers: NSEvent.ModifierFlags = .command) -> NSMenuItem {
            let entry = NSMenuItem(title: title, action: NSSelectorFromString(action), keyEquivalent: key)
            entry.keyEquivalentModifierMask = modifiers
            return entry
        }

        _ = add("Confluxor", [
            item("About Confluxor", "orderFrontStandardAboutPanel:"), .separator(),
            item("Hide Confluxor", "hide:", "h"),
            item("Hide Others", "hideOtherApplications:", "h", [.command, .option]),
            item("Show All", "unhideAllApplications:"), .separator(),
            item("Quit Confluxor", "terminate:", "q")
        ])
        _ = add("Edit", [
            item("Undo", "undo:", "z"), item("Redo", "redo:", "z", [.command, .shift]), .separator(),
            item("Cut", "cut:", "x"), item("Copy", "copy:", "c"), item("Paste", "paste:", "v"),
            item("Select All", "selectAll:", "a")
        ])
        NSApp.windowsMenu = add("Window", [
            item("Minimize", "performMiniaturize:", "m"), item("Zoom", "performZoom:"),
            item("Close", "performClose:", "w"), .separator(), item("Bring All to Front", "arrangeInFront:")
        ])
        return bar
    }

    // Quit ends the process without returning from run(), so its cleanup happens here.
    func applicationWillTerminate(_ notification: Notification) {
        try? FileManager.default.removeItem(at: rulesDirectory)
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
        configuration.userContentController.addScriptMessageHandler(self, contentWorld: .page, name: "confluxorAccount")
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

    func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage,
                               replyHandler: @escaping (Any?, String?) -> Void) {
        let frame = message.frameInfo
        let securityOrigin = frame.securityOrigin
        guard message.name == "confluxorAccount", frame.isMainFrame,
              securityOrigin.protocol == "https", securityOrigin.host == "127.0.0.1", securityOrigin.port == origin.port,
              let page = frame.request.url, origin.allows(page),
              (page.path == "/console" || page.path.hasPrefix("/console/")) && page.path != "/console/callback",
              let purpose = message.body as? String, purpose == "session" || purpose == "bootstrap"
        else { replyHandler(nil, "The personal session request was denied."); return }

        Task { @MainActor in
            do {
                let bytes = try readPrivateProfileFile(".confluxor-account-proof", anchorPath: anchorPath,
                                                       name: profileName, limit: 64)
                guard bytes.count == 64, bytes.allSatisfy({ (48...57).contains($0) || (97...102).contains($0) }),
                      let proof = String(data: bytes, encoding: .ascii),
                      let url = URL(string: "https://127.0.0.1:\(origin.port)/api/v1/local-identity")
                else { throw PortalError.anchor }
                var request = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 10)
                request.httpMethod = "POST"
                request.setValue("application/json", forHTTPHeaderField: "Content-Type")
                request.setValue(proof, forHTTPHeaderField: "X-Confluxor-Account-Proof")
                request.httpBody = try JSONSerialization.data(withJSONObject: ["purpose": purpose])
                let configuration = URLSessionConfiguration.ephemeral
                configuration.httpShouldSetCookies = false
                configuration.urlCredentialStorage = nil
                configuration.urlCache = nil
                configuration.connectionProxyDictionary = [:]
                let session = URLSession(configuration: configuration,
                    delegate: LocalSessionTransport(port: origin.port, anchor: anchor), delegateQueue: nil)
                defer { session.finishTasksAndInvalidate() }
                let (body, response) = try await session.data(for: request)
                guard let http = response as? HTTPURLResponse, http.statusCode == 200, http.url == url, body.count <= 1024,
                      let grant = try JSONSerialization.jsonObject(with: body) as? [String: Any],
                      grant.count == 2, let bearer = grant["accessToken"] as? String, bearer.count == 43,
                      let expires = grant["expiresIn"] as? Int, (1...(purpose == "session" ? 600 : 60)).contains(expires)
                else { throw PortalError.anchor }
                replyHandler(["accessToken": bearer, "expiresIn": expires], nil)
            } catch {
                replyHandler(nil, "The personal session could not be established. Check Local status and reopen the portal.")
            }
        }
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
        if let credential = credentialForLoopback(challenge, port: origin.port, anchor: anchor) {
            completionHandler(.useCredential, credential)
        } else {
            completionHandler(.cancelAuthenticationChallenge, nil)
        }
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
    guard arguments.count == 3 || arguments.count == 4 else { throw PortalError.origin }
    let origin = try LoopbackOrigin(arguments[1])
    let name = arguments.count == 4 ? arguments[3] : nil
    let anchor = try readAnchor(arguments[2], name: name)
    let directory = FileManager.default.temporaryDirectory.appendingPathComponent("confluxor-portal-" + UUID().uuidString)
    try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false,
        attributes: [.posixPermissions: 0o700])
    defer { try? FileManager.default.removeItem(at: directory) }

    let app = NSApplication.shared
    let portal = Portal(origin: origin, anchor: anchor, rulesDirectory: directory, anchorPath: arguments[2], profileName: name)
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
