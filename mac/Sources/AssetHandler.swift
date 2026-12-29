import Foundation
import WebKit

final class AssetHandler: NSObject, WKURLSchemeHandler {
    static let scheme = "photodesk"
    static let origin = "photodesk://app/"

    private static let policy = "default-src 'none'; img-src 'self' data: https://tile.openstreetmap.org; script-src 'self'; style-src 'self' 'unsafe-inline'; base-uri 'none'; frame-ancestors 'none'"
    private static let staticTypes: [String: String] = [
        "desk.js": "text/javascript; charset=utf-8",
        "home.js": "text/javascript; charset=utf-8",
        "selection.js": "text/javascript; charset=utf-8",
        "gear-art.js": "text/javascript; charset=utf-8",
        "film-art.js": "text/javascript; charset=utf-8",
        "film.js": "text/javascript; charset=utf-8",
        "gear.js": "text/javascript; charset=utf-8",
        "map.js": "text/javascript; charset=utf-8",
        "map-data.js": "text/javascript; charset=utf-8",
        "thumbnail-size.js": "text/javascript; charset=utf-8",
        "frames.js": "text/javascript; charset=utf-8",
        "editors.js": "text/javascript; charset=utf-8",
        "settings.js": "text/javascript; charset=utf-8",
        "tags.js": "text/javascript; charset=utf-8",
        "rolls.js": "text/javascript; charset=utf-8",
        "desktop.js": "text/javascript; charset=utf-8",
        "map.css": "text/css; charset=utf-8",
        "desk.css": "text/css; charset=utf-8",
        "desktop.css": "text/css; charset=utf-8",
        "home.css": "text/css; charset=utf-8"
    ]

    private let assetsDir: String
    private let hub: PreviewHub
    private let store: PreviewStore
    private let decodeQueue = DispatchQueue(label: "photodesk.decode", qos: .userInitiated, attributes: .concurrent)
    private let gate = DispatchSemaphore(value: 4)
    // WKURLSchemeHandler callbacks and task completion run on the main queue.
    private var active = Set<ObjectIdentifier>()
    private var indexData: Data?

    init(assetsDir: String, hub: PreviewHub, store: PreviewStore) {
        self.assetsDir = assetsDir
        self.hub = hub
        self.store = store
    }

    func webView(_ webView: WKWebView, start urlSchemeTask: WKURLSchemeTask) {
        if !Thread.isMainThread {
            DispatchQueue.main.async { [weak self] in self?.start(urlSchemeTask) }
            return
        }
        start(urlSchemeTask)
    }

    func webView(_ webView: WKWebView, stop urlSchemeTask: WKURLSchemeTask) {
        let id = ObjectIdentifier(urlSchemeTask)
        if !Thread.isMainThread {
            DispatchQueue.main.async { [weak self] in self?.active.remove(id) }
            return
        }
        active.remove(id)
    }

    private func start(_ task: WKURLSchemeTask) {
        let taskId = ObjectIdentifier(task)
        active.insert(taskId)
        guard let url = task.request.url, url.scheme == AssetHandler.scheme, url.host == "app" else {
            respond(task, taskId: taskId, status: 404, type: "text/plain; charset=utf-8", data: Data(), policy: false)
            return
        }
        let path = url.path
        let parts = path.split(separator: "/", omittingEmptySubsequences: true).map(String.init)
        if parts.count == 3, parts[0] == "thumb" || parts[0] == "large" {
            servePreview(task, taskId: taskId, kind: parts[0], id: parts[1], version: parts[2])
            return
        }
        let name = path == "/" || parts.isEmpty ? "index.html" : parts.joined(separator: "/")
        if name == "index.html" {
            if indexData == nil { indexData = buildIndex() }
            respond(task, taskId: taskId, status: 200, type: "text/html; charset=utf-8",
                    data: indexData ?? Data(), policy: true)
            return
        }
        guard parts.count == 1, let type = AssetHandler.staticTypes[name],
              let data = FileManager.default.contents(atPath: assetsDir + "/" + name) else {
            respond(task, taskId: taskId, status: 404, type: "text/plain; charset=utf-8", data: Data(), policy: false)
            return
        }
        respond(task, taskId: taskId, status: 200, type: type, data: data, policy: false)
    }

    private func servePreview(_ task: WKURLSchemeTask, taskId: ObjectIdentifier, kind: String, id: String, version: String) {
        guard let entry = hub.photo(id: id, version: version) else {
            respond(task, taskId: taskId, status: 404, type: "text/plain; charset=utf-8", data: Data(), policy: false)
            return
        }
        let photo = entry.photo
        let edge: Int
        if kind == "thumb" {
            edge = entry.isFrame ? 192 : 512
        } else {
            edge = entry.isFrame ? 1536 : 3072
        }
        let store = self.store
        decodeQueue.async { [weak self] in
            self?.gate.wait()
            defer { self?.gate.signal() }
            var bytes: Data?
            var status = 200
            do {
                bytes = try store.data(for: photo, edge: edge)
            } catch {
                status = 404
            }
            let type = Media.previewFormat(for: photo) == "png" ? "image/png" : "image/jpeg"
            DispatchQueue.main.async {
                guard let self, self.active.contains(taskId) else { return }
                if let bytes, status == 200 {
                    self.respond(task, taskId: taskId, status: 200, type: type, data: bytes, policy: false)
                } else {
                    self.respond(task, taskId: taskId, status: 404, type: "text/plain; charset=utf-8", data: Data(), policy: false)
                }
            }
        }
    }

    private func respond(_ task: WKURLSchemeTask, taskId: ObjectIdentifier, status: Int,
                         type: String, data: Data, policy: Bool) {
        guard active.remove(taskId) != nil else { return }
        guard let url = task.request.url,
              let response = HTTPURLResponse(url: url, statusCode: status, httpVersion: "HTTP/1.1", headerFields: [
                  "Content-Type": type,
                  "Content-Length": String(data.count),
                  "Cache-Control": "no-store",
                  "X-Content-Type-Options": "nosniff",
                  "Content-Security-Policy": AssetHandler.policy
              ]) else { return }
        task.didReceive(response)
        task.didReceive(data)
        task.didFinish()
    }

    private func buildIndex() -> Data {
        let fm = FileManager.default
        guard let templateData = fm.contents(atPath: assetsDir + "/index.html"),
              var html = String(data: templateData, encoding: .utf8) else {
            return Data("<!doctype html><meta charset=\"utf-8\"><title>选片台</title>".utf8)
        }
        if let homeData = fm.contents(atPath: assetsDir + "/home.html"),
           let home = String(data: homeData, encoding: .utf8) {
            html = html.replacingOccurrences(of: "<body>", with: "<body>\n" + home)
        }
        html = html
            .replacingOccurrences(of: "<script src=\"desk.js\"></script>",
                                  with: "<script src=\"home.js\"></script>\n<script src=\"desktop.js\"></script>")
            .replacingOccurrences(of: "选片台设计稿", with: "选片台")
            .replacingOccurrences(of: "</head>",
                                  with: "<link rel=\"stylesheet\" href=\"desktop.css\">\n<link rel=\"stylesheet\" href=\"home.css\">\n</head>")
        return Data(html.utf8)
    }
}
