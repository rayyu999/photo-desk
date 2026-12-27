import Foundation
import AppKit
import WebKit

final class ScriptBridge: NSObject, WKScriptMessageHandler {
    weak var engine: Engine?

    func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage) {
        guard let body = message.body as? [String: Any] else { return }
        engine?.receive(body)
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate, WKNavigationDelegate, WKUIDelegate, NSWindowDelegate {
    private var window: NSWindow!
    private var webView: WKWebView!
    private var engine: Engine!
    private var bridge: ScriptBridge!
    private var handler: AssetHandler!
    private var smokeMode = false
    private var smokeStarted = false

    private static let shim = """
    (function () {
      window.photoDeskMac = true;
      var listeners = [];
      window.__photoDeskListeners = listeners;
      function post(msg) {
        try { window.webkit.messageHandlers.photoDesk.postMessage(msg); } catch (e) {}
      }
      window.chrome = window.chrome || {};
      window.chrome.webview = {
        postMessage: post,
        addEventListener: function (type, fn) {
          if (type === 'message' && typeof fn === 'function' && listeners.indexOf(fn) < 0) listeners.push(fn);
        },
        removeEventListener: function (type, fn) {
          if (type !== 'message') return;
          var i = listeners.indexOf(fn);
          if (i >= 0) listeners.splice(i, 1);
        }
      };
      window.__photoDeskReceive = function (json) {
        var msg;
        try { msg = JSON.parse(json); } catch (e) { return; }
        var copy = listeners.slice();
        for (var i = 0; i < copy.length; i++) {
          try { copy[i]({ data: msg }); } catch (e) { if (window.console && console.error) console.error(e); }
        }
      };
      document.addEventListener('contextmenu', function (e) { e.preventDefault(); }, true);
      function markPlatform() {
        if (document.documentElement) document.documentElement.dataset.platform = 'mac';
      }
      if (document.documentElement) markPlatform();
      document.addEventListener('DOMContentLoaded', markPlatform, true);
    })();
    """

    static func resolveHome(_ args: [String]) -> String {
        if let env = ProcessInfo.processInfo.environment["PHOTODESK_HOME"], !env.isEmpty {
            return canonicalPath(env)
        }
        if let index = args.firstIndex(of: "--home"), index + 1 < args.count {
            return canonicalPath(args[index + 1])
        }
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first?.path
            ?? (NSHomeDirectory() + "/Library/Application Support")
        return canonicalPath(base + "/PhotoDesk")
    }

    private static func jsLiteral(_ text: String) -> String {
        if let data = try? JSONSerialization.data(withJSONObject: text, options: .fragmentsAllowed),
           let out = String(data: data, encoding: .utf8) {
            return out
        }
        return "\"\""
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        let args = CommandLine.arguments
        smokeMode = args.contains("--smoke-test")
        let home = AppDelegate.resolveHome(args)
        let assetsDir = (Bundle.main.resourcePath ?? "") + "/assets"
        let hub = PreviewHub()
        let previews = PreviewStore(home: home)
        handler = AssetHandler(assetsDir: assetsDir, hub: hub, store: previews)
        do {
            engine = try Engine(home: home, previews: previews, hub: hub)
        } catch {
            let alert = NSAlert()
            alert.alertStyle = .critical
            alert.messageText = "无法启动选片台"
            alert.informativeText = errorText(of: error)
            alert.addButton(withTitle: "退出")
            alert.runModal()
            NSApp.terminate(nil)
            return
        }

        bridge = ScriptBridge()
        bridge.engine = engine
        let config = WKWebViewConfiguration()
        config.setURLSchemeHandler(handler, forURLScheme: AssetHandler.scheme)
        let controller = WKUserContentController()
        controller.addUserScript(WKUserScript(source: AppDelegate.shim, injectionTime: .atDocumentStart, forMainFrameOnly: true))
        controller.add(bridge, name: "photoDesk")
        config.userContentController = controller

        let frame = NSRect(x: 0, y: 0, width: 1280, height: 840)
        window = NSWindow(contentRect: frame,
                          styleMask: [.titled, .closable, .miniaturizable, .resizable],
                          backing: .buffered, defer: false)
        window.title = "选片台"
        window.minSize = NSSize(width: 860, height: 600)
        window.appearance = NSAppearance(named: .aqua)
        window.tabbingMode = .disallowed
        window.collectionBehavior = [.fullScreenPrimary]
        window.center()
        window.delegate = self

        webView = WKWebView(frame: window.contentView!.bounds, configuration: config)
        webView.autoresizingMask = [.width, .height]
        webView.navigationDelegate = self
        webView.uiDelegate = self
        webView.allowsMagnification = false
        webView.allowsBackForwardNavigationGestures = false
        if #available(macOS 13.3, *) { webView.isInspectable = false }
        window.contentView = webView

        engine.send = { [weak self] payload in
            guard let self, !self.engine.closed else { return }
            let literal = AppDelegate.jsLiteral(jsonString(payload))
            self.webView.evaluateJavaScript("window.__photoDeskReceive && window.__photoDeskReceive(\(literal));",
                                            completionHandler: nil)
        }
        engine.pickFolder = { [weak self] initial, completion in
            self?.pickFolder(initial: initial, completion: completion)
        }
        engine.pickFiles = { [weak self] completion in
            self?.pickFiles(completion: completion)
        }
        engine.pickApp = { [weak self] completion in
            self?.pickApp(completion: completion)
        }
        engine.requestQuit = {
            NSApp.terminate(nil)
        }

        buildMenu()
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        webView.load(URLRequest(url: URL(string: AssetHandler.origin + "index.html")!))
        if smokeMode {
            DispatchQueue.main.asyncAfter(deadline: .now() + 1.0) { [weak self] in self?.beginSmokeTest() }
        }
    }

    private func buildMenu() {
        let main = NSMenu()
        let appItem = NSMenuItem()
        main.addItem(appItem)
        let appMenu = NSMenu()
        appMenu.addItem(withTitle: "关于选片台", action: #selector(NSApplication.orderFrontStandardAboutPanel(_:)), keyEquivalent: "")
        appMenu.addItem(.separator())
        appMenu.addItem(withTitle: "隐藏选片台", action: #selector(NSApplication.hide(_:)), keyEquivalent: "h")
        let hideOthers = appMenu.addItem(withTitle: "隐藏其他", action: #selector(NSApplication.hideOtherApplications(_:)), keyEquivalent: "h")
        hideOthers.keyEquivalentModifierMask = [.command, .option]
        appMenu.addItem(withTitle: "全部显示", action: #selector(NSApplication.unhideAllApplications(_:)), keyEquivalent: "")
        appMenu.addItem(.separator())
        appMenu.addItem(withTitle: "退出选片台", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        appItem.submenu = appMenu

        let editItem = NSMenuItem()
        main.addItem(editItem)
        let editMenu = NSMenu(title: "编辑")
        editMenu.addItem(withTitle: "剪切", action: #selector(NSText.cut(_:)), keyEquivalent: "x")
        editMenu.addItem(withTitle: "复制", action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        editMenu.addItem(withTitle: "粘贴", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        editItem.submenu = editMenu

        let windowItem = NSMenuItem()
        main.addItem(windowItem)
        let windowMenu = NSMenu(title: "窗口")
        windowMenu.addItem(withTitle: "最小化", action: #selector(NSWindow.performMiniaturize(_:)), keyEquivalent: "m")
        windowMenu.addItem(withTitle: "缩放", action: #selector(NSWindow.performZoom(_:)), keyEquivalent: "")
        windowItem.submenu = windowMenu
        NSApp.mainMenu = main
        NSApp.windowsMenu = windowMenu
    }

    // MARK: - Pickers

    private func present(_ panel: NSOpenPanel, completion: @escaping (NSApplication.ModalResponse) -> Void) {
        if let window, window.isVisible {
            panel.beginSheetModal(for: window) { response in completion(response) }
        } else {
            completion(panel.runModal())
        }
    }

    private func pickFolder(initial: String?, completion: @escaping (String?) -> Void) {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = false
        panel.canCreateDirectories = true
        panel.prompt = "选择"
        panel.message = "选择文件夹"
        if let initial, !initial.isEmpty, isDirectoryPath(initial) {
            panel.directoryURL = URL(fileURLWithPath: initial, isDirectory: true)
        }
        present(panel) { response in
            completion(response == .OK ? panel.url?.path : nil)
        }
    }

    private func pickFiles(completion: @escaping ([String]) -> Void) {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = false
        panel.canChooseFiles = true
        panel.allowsMultipleSelection = true
        panel.prompt = "添加"
        panel.message = "选择要添加到相框的图片（可多选）"
        panel.allowedContentTypes = [.image, .rawImage]
        present(panel) { response in
            completion(response == .OK ? panel.urls.map { $0.path } : [])
        }
    }

    private func pickApp(completion: @escaping (String?) -> Void) {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = false
        panel.canChooseFiles = true
        panel.allowsMultipleSelection = false
        panel.prompt = "添加"
        panel.message = "选择修图软件（.app）"
        panel.allowedContentTypes = [.application]
        if isDirectoryPath("/Applications") {
            panel.directoryURL = URL(fileURLWithPath: "/Applications", isDirectory: true)
        }
        present(panel) { response in
            completion(response == .OK ? panel.url?.path : nil)
        }
    }

    // MARK: - Navigation delegates

    func webView(_ webView: WKWebView, decidePolicyFor navigationAction: WKNavigationAction,
                 decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        guard let url = navigationAction.request.url else {
            decisionHandler(.allow)
            return
        }
        if url.scheme == AssetHandler.scheme {
            decisionHandler(.allow)
            return
        }
        if url.scheme == "about", navigationAction.navigationType == .other {
            decisionHandler(.allow)
            return
        }
        if navigationAction.navigationType == .linkActivated,
           let scheme = url.scheme?.lowercased(), ["http", "https", "mailto"].contains(scheme) {
            NSWorkspace.shared.open(url)
        }
        decisionHandler(.cancel)
    }

    func webView(_ webView: WKWebView, createWebViewWith configuration: WKWebViewConfiguration,
                 for navigationAction: WKNavigationAction, windowFeatures: WKWindowFeatures) -> WKWebView? {
        if let url = navigationAction.request.url, let scheme = url.scheme?.lowercased(),
           ["http", "https"].contains(scheme) {
            NSWorkspace.shared.open(url)
        }
        return nil
    }

    // MARK: - Lifecycle

    func windowWillClose(_ notification: Notification) {
        engine?.shutdown()
    }

    func applicationWillTerminate(_ notification: Notification) {
        engine?.shutdown()
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        true
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        if !flag { window?.makeKeyAndOrderFront(nil) }
        return true
    }

    // MARK: - Smoke test hook

    private func beginSmokeTest() {
        guard smokeMode, !smokeStarted else { return }
        smokeStarted = true
        runSmokeTest(on: self, webView: webView, engine: engine)
    }
}
