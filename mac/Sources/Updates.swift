import Foundation
import AppKit
import CryptoKit

struct UpdateResult {
    var state: String
    var latest: String?
    var canDownload: Bool = false
}

final class Updates {
    static let releases = "https://github.com/rayyu999/photo-desk/releases/"
    static let latest = releases + "latest"
    static let tags = releases + "tag/"
    static let downloads = releases + "download/"
    static let releasesApi = "https://api.github.com/repos/rayyu999/photo-desk/releases?per_page=30"
    static let assetName = "PhotoDesk-macOS-arm64.dmg"
    static let assetCandidates = ["PhotoDesk-macOS-arm64.dmg", "PhotoDesk-macOS-arm64.zip"]
    static let checksumAsset = "SHA256SUMS.txt"
    static let maxDownloadBytes: Int64 = 256 * 1024 * 1024
    static let maxChecksumBytes = 65536
    static let maxReleasesBytes = 2 * 1024 * 1024
    static let maxRedirects = 5

    static var current: String {
        (Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String) ?? "0.15.0"
    }

    private let urlPolicy: (URL?) -> Bool
    private let downloadDirProvider: () -> URL
    private let revealHandler: ((URL) -> Bool)?

    private(set) var downloadPage = latest
    private(set) var latestTag: String?
    private(set) var latestVersion: String?
    private(set) var downloadedFile: URL?

    private let stateLock = NSLock()
    private var activeSession: URLSession?
    private var activeCancelled = false

    init(
        urlPolicy: @escaping (URL?) -> Bool = Updates.isAllowedDownloadURL,
        downloadDirProvider: @escaping () -> URL = Updates.defaultDownloadDirectory,
        revealHandler: ((URL) -> Bool)? = nil
    ) {
        self.urlPolicy = urlPolicy
        self.downloadDirProvider = downloadDirProvider
        self.revealHandler = revealHandler
    }

    static func defaultDownloadDirectory() -> URL {
        if let downloads = FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask).first {
            return downloads
        }
        return FileManager.default.temporaryDirectory
    }

    static func isAllowedDownloadURL(_ url: URL?) -> Bool {
        guard let url, url.scheme?.lowercased() == "https", let host = url.host?.lowercased() else {
            return false
        }
        return host == "github.com"
            || (host.hasSuffix(".githubusercontent.com") && host.count > ".githubusercontent.com".count)
    }

    static func parseSha256(_ text: String?, asset: String) -> String? {
        guard let text, !asset.isEmpty else { return nil }
        for rawLine in text.split(whereSeparator: \.isNewline) {
            let line = rawLine.trimmingCharacters(in: .whitespacesAndNewlines)
            guard line.count >= 66 else { continue }
            guard let spaceIdx = line.firstIndex(where: { $0 == " " || $0 == "\t" }) else { continue }
            let hash = String(line[..<spaceIdx])
            guard hash.count == 64, hash.allSatisfy({ $0.isHexDigit }) else { continue }
            var name = String(line[spaceIdx...]).trimmingCharacters(in: .whitespaces)
            if name.hasPrefix("*") { name.removeFirst() }
            let base = (name.replacingOccurrences(of: "\\", with: "/") as NSString).lastPathComponent
            if name == asset || base == asset {
                return hash.lowercased()
            }
        }
        return nil
    }

    private final class RedirectStop: NSObject, URLSessionTaskDelegate, URLSessionDataDelegate {
        var status: Int?
        var location: String?
        var done: ((Int?, String?, Error?) -> Void)?
        private var completed = false

        func complete(_ error: Error?) {
            if completed { return }
            completed = true
            let callback = done
            done = nil
            callback?(status, location, error)
        }

        func urlSession(_ session: URLSession, task: URLSessionTask,
                        willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest,
                        completionHandler: @escaping (URLRequest?) -> Void) {
            status = response.statusCode
            location = response.value(forHTTPHeaderField: "Location")
            completionHandler(nil)
        }

        func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive response: URLResponse,
                        completionHandler: @escaping (URLSession.ResponseDisposition) -> Void) {
            if let http = response as? HTTPURLResponse {
                status = http.statusCode
                location = http.value(forHTTPHeaderField: "Location") ?? location
            }
            completionHandler(.allow)
        }

        func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
            complete(error)
        }
    }

    private final class FileDownloadDelegate: NSObject, URLSessionDataDelegate, URLSessionTaskDelegate {
        let partURL: URL
        let maxBytes: Int64
        let urlPolicy: (URL?) -> Bool
        let onProgress: (Int64, Int64) -> Void
        var onComplete: ((Int?, Int64, Int64, String?, String?) -> Void)?

        private var redirectCount = 0
        private var statusCode: Int?
        private var totalBytes: Int64 = 0
        private var receivedBytes: Int64 = 0
        private var lastReport = Date.distantPast
        private var handle: FileHandle?
        private var hasher = SHA256()
        private var customError: String?
        private var finished = false

        init(partURL: URL, maxBytes: Int64, urlPolicy: @escaping (URL?) -> Bool,
             onProgress: @escaping (Int64, Int64) -> Void) {
            self.partURL = partURL
            self.maxBytes = maxBytes
            self.urlPolicy = urlPolicy
            self.onProgress = onProgress
        }

        private func finish(_ errorText: String?) {
            if finished { return }
            finished = true
            try? handle?.close()
            handle = nil
            let digestHex: String?
            if errorText == nil && customError == nil {
                let digest = hasher.finalize()
                digestHex = digest.map { String(format: "%02x", $0) }.joined()
            } else {
                digestHex = nil
            }
            let cb = onComplete
            onComplete = nil
            cb?(statusCode, receivedBytes, totalBytes, digestHex, customError ?? errorText)
        }

        func urlSession(_ session: URLSession, task: URLSessionTask,
                        willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest,
                        completionHandler: @escaping (URLRequest?) -> Void) {
            redirectCount += 1
            if redirectCount > Updates.maxRedirects {
                customError = "下载重定向次数过多。"
                completionHandler(nil)
                task.cancel()
                return
            }
            guard urlPolicy(request.url) else {
                customError = "下载地址不受信任。"
                completionHandler(nil)
                task.cancel()
                return
            }
            var clean = URLRequest(url: request.url!)
            clean.httpMethod = "GET"
            clean.cachePolicy = .reloadIgnoringLocalCacheData
            clean.setValue("PhotoDesk/\(Updates.current)", forHTTPHeaderField: "User-Agent")
            completionHandler(clean)
        }

        func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive response: URLResponse,
                        completionHandler: @escaping (URLSession.ResponseDisposition) -> Void) {
            guard let http = response as? HTTPURLResponse else {
                customError = "服务器响应无效。"
                completionHandler(.cancel)
                return
            }
            statusCode = http.statusCode
            guard http.statusCode == 200 else {
                completionHandler(.cancel)
                return
            }
            totalBytes = max(0, http.expectedContentLength)
            if totalBytes > maxBytes {
                customError = "文件体积超过 256 MB 限制。"
                completionHandler(.cancel)
                return
            }
            do {
                let fm = FileManager.default
                if fm.fileExists(atPath: partURL.path) { try fm.removeItem(at: partURL) }
                fm.createFile(atPath: partURL.path, contents: nil)
                handle = try FileHandle(forWritingTo: partURL)
                onProgress(0, totalBytes)
                completionHandler(.allow)
            } catch {
                customError = "无法写入本地临时文件。"
                completionHandler(.cancel)
            }
        }

        func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive data: Data) {
            guard customError == nil, let handle else { return }
            receivedBytes += Int64(data.count)
            if receivedBytes > maxBytes {
                customError = "文件体积超过 256 MB 限制。"
                dataTask.cancel()
                return
            }
            do {
                try handle.write(contentsOf: data)
                hasher.update(data: data)
                let now = Date()
                if now.timeIntervalSince(lastReport) >= 0.15 || (totalBytes > 0 && receivedBytes >= totalBytes) {
                    lastReport = now
                    onProgress(receivedBytes, totalBytes)
                }
            } catch {
                customError = "写入安装包失败，请检查磁盘空间。"
                dataTask.cancel()
            }
        }

        func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
            if let error {
                finish(customError ?? error.localizedDescription)
                return
            }
            finish(nil)
        }
    }

    private final class SmallDataDelegate: NSObject, URLSessionDataDelegate, URLSessionTaskDelegate {
        let maxBytes: Int
        let urlPolicy: (URL?) -> Bool
        var onComplete: ((Int?, Data?, String?) -> Void)?

        private var redirectCount = 0
        private var statusCode: Int?
        private var buffer = Data()
        private var customError: String?
        private var finished = false

        init(maxBytes: Int, urlPolicy: @escaping (URL?) -> Bool) {
            self.maxBytes = maxBytes
            self.urlPolicy = urlPolicy
        }

        private func finish(_ errorText: String?) {
            if finished { return }
            finished = true
            let cb = onComplete
            onComplete = nil
            cb?(statusCode, buffer, customError ?? errorText)
        }

        func urlSession(_ session: URLSession, task: URLSessionTask,
                        willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest,
                        completionHandler: @escaping (URLRequest?) -> Void) {
            redirectCount += 1
            if redirectCount > Updates.maxRedirects {
                customError = "校验文件重定向次数过多。"
                completionHandler(nil)
                task.cancel()
                return
            }
            guard urlPolicy(request.url) else {
                customError = "校验文件地址不受信任。"
                completionHandler(nil)
                task.cancel()
                return
            }
            var clean = URLRequest(url: request.url!)
            clean.httpMethod = "GET"
            clean.cachePolicy = .reloadIgnoringLocalCacheData
            clean.setValue("PhotoDesk/\(Updates.current)", forHTTPHeaderField: "User-Agent")
            completionHandler(clean)
        }

        func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive response: URLResponse,
                        completionHandler: @escaping (URLSession.ResponseDisposition) -> Void) {
            guard let http = response as? HTTPURLResponse else {
                customError = "校验文件响应无效。"
                completionHandler(.cancel)
                return
            }
            statusCode = http.statusCode
            guard http.statusCode == 200 else {
                completionHandler(.cancel)
                return
            }
            completionHandler(.allow)
        }

        func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive data: Data) {
            if buffer.count + data.count > maxBytes {
                customError = "校验文件过大。"
                dataTask.cancel()
                return
            }
            buffer.append(data)
        }

        func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
            if let error {
                finish(customError ?? error.localizedDescription)
                return
            }
            finish(nil)
        }
    }

    struct ParsedVersion {
        let core: [Int]
        let pre: [String]
    }

    static func isDigit(_ c: Character) -> Bool { c >= "0" && c <= "9" }

    static func isPreChar(_ c: Character) -> Bool {
        isDigit(c) || (c >= "A" && c <= "Z") || (c >= "a" && c <= "z") || c == "-"
    }

    static func splitVersion(_ text: String) -> ParsedVersion? {
        guard !text.isEmpty, text.count <= 64 else { return nil }
        let sections = text.split(separator: "-", maxSplits: 1, omittingEmptySubsequences: false)
        let coreParts = sections[0].split(separator: ".", omittingEmptySubsequences: false)
        guard coreParts.count == 3 else { return nil }
        var core: [Int] = []
        for part in coreParts {
            guard !part.isEmpty, part.count <= 6, part.allSatisfy(isDigit),
                  part == "0" || part.first != "0", let value = Int(part) else { return nil }
            core.append(value)
        }
        var pre: [String] = []
        if sections.count == 2 {
            let raw = sections[1]
            guard !raw.isEmpty, raw.count <= 32 else { return nil }
            let ids = raw.split(separator: ".", omittingEmptySubsequences: false).map(String.init)
            guard ids.allSatisfy({ !$0.isEmpty && $0.allSatisfy(isPreChar) }) else { return nil }
            pre = ids
        }
        return ParsedVersion(core: core, pre: pre)
    }

    static func isValidVersion(_ text: String) -> Bool { splitVersion(text) != nil }

    static func compareDigits(_ left: String, _ right: String) -> Int {
        let a = String(left.drop(while: { $0 == "0" }))
        let b = String(right.drop(while: { $0 == "0" }))
        if a.count != b.count { return a.count < b.count ? -1 : 1 }
        if a == b { return 0 }
        return a < b ? -1 : 1
    }

    static func compareIdentifiers(_ left: String, _ right: String) -> Int {
        let a = Array(left), b = Array(right)
        var i = 0, j = 0
        while i < a.count && j < b.count {
            let ad = isDigit(a[i]), bd = isDigit(b[j])
            var ae = i, be = j
            while ae < a.count && isDigit(a[ae]) == ad { ae += 1 }
            while be < b.count && isDigit(b[be]) == bd { be += 1 }
            let ar = String(a[i..<ae]), br = String(b[j..<be])
            if ad && bd {
                let diff = compareDigits(ar, br)
                if diff != 0 { return diff }
            } else if ad != bd {
                return ad ? -1 : 1
            } else if ar != br {
                return ar < br ? -1 : 1
            }
            i = ae
            j = be
        }
        if i == a.count && j == b.count { return 0 }
        return i == a.count ? -1 : 1
    }

    static func compare(_ left: String, _ right: String) -> Int {
        guard let a = splitVersion(left), let b = splitVersion(right) else { return 0 }
        for index in 0..<3 where a.core[index] != b.core[index] {
            return a.core[index] < b.core[index] ? -1 : 1
        }
        if a.pre.isEmpty || b.pre.isEmpty {
            return a.pre.isEmpty == b.pre.isEmpty ? 0 : (a.pre.isEmpty ? 1 : -1)
        }
        for index in 0..<min(a.pre.count, b.pre.count) {
            let diff = compareIdentifiers(a.pre[index], b.pre[index])
            if diff != 0 { return diff }
        }
        if a.pre.count == b.pre.count { return 0 }
        return a.pre.count < b.pre.count ? -1 : 1
    }

    static func parse(status: Int?, location: String?, current: String) -> (result: UpdateResult, page: String?, tag: String?) {
        if let status, [301, 302, 303, 307, 308].contains(status) {
            if let location, location.hasPrefix(Updates.tags) {
                let tag = String(location.dropFirst(Updates.tags.count))
                let version = tag.hasPrefix("v") ? String(tag.dropFirst()) : tag
                if Updates.isValidVersion(version), !version.contains("-") {
                    let diff = Updates.compare(version, current)
                    let state = diff > 0 ? "available" : diff == 0 ? "current" : "ahead"
                    let page = state == "available" ? Updates.tags + tag : nil
                    let avail = state == "available"
                    return (UpdateResult(state: state, latest: version, canDownload: avail), page, avail ? tag : nil)
                }
                return (UpdateResult(state: "invalid", latest: nil), nil, nil)
            }
            return (UpdateResult(state: "invalid", latest: nil), nil, nil)
        }
        return (UpdateResult(state: "unavailable", latest: nil), nil, nil)
    }

    static func parseReleases(data: Data, current: String) -> (result: UpdateResult, page: String?, tag: String?) {
        guard data.count <= Updates.maxReleasesBytes,
              let list = try? JSONSerialization.jsonObject(with: data) as? [[String: Any]] else {
            return (UpdateResult(state: "invalid", latest: nil), nil, nil)
        }
        var best: (version: String, tag: String)?
        for release in list {
            if (release["draft"] as? Bool) == true { continue }
            guard let tag = release["tag_name"] as? String else { continue }
            let version = tag.hasPrefix("v") ? String(tag.dropFirst()) : tag
            guard Updates.isValidVersion(version) else { continue }
            let names = (release["assets"] as? [[String: Any]])?.compactMap { $0["name"] as? String } ?? []
            guard names.contains(where: { Updates.assetCandidates.contains($0) }) else { continue }
            if let best, Updates.compare(version, best.version) <= 0 { continue }
            best = (version, tag)
        }
        guard let best else { return (UpdateResult(state: "invalid", latest: nil), nil, nil) }
        let diff = Updates.compare(best.version, current)
        let state = diff > 0 ? "available" : diff == 0 ? "current" : "ahead"
        let avail = state == "available"
        return (UpdateResult(state: state, latest: best.version, canDownload: avail),
                avail ? Updates.tags + best.tag : nil, avail ? best.tag : nil)
    }

    func setAvailableForTesting(tag: String, version: String) {
        latestTag = tag
        latestVersion = version
        downloadPage = Updates.tags + tag
    }

    func check(includePrerelease: Bool = false, completion: @escaping (UpdateResult) -> Void) {
        downloadPage = Updates.latest
        latestTag = nil
        latestVersion = nil
        downloadedFile = nil
        if includePrerelease {
            let config = URLSessionConfiguration.ephemeral
            config.timeoutIntervalForRequest = 10
            config.timeoutIntervalForResource = 10
            config.httpShouldSetCookies = false
            let session = URLSession(configuration: config)
            var request = URLRequest(url: URL(string: Updates.releasesApi)!)
            request.httpMethod = "GET"
            request.cachePolicy = .reloadIgnoringLocalCacheData
            request.setValue("PhotoDesk/\(Updates.current)", forHTTPHeaderField: "User-Agent")
            request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
            request.setValue("no-cache", forHTTPHeaderField: "Cache-Control")
            session.dataTask(with: request) { [weak self] data, response, error in
                session.invalidateAndCancel()
                var result = UpdateResult(state: "offline", latest: nil)
                if let http = response as? HTTPURLResponse, error == nil {
                    if http.statusCode == 200, let data {
                        let parsed = Updates.parseReleases(data: data, current: Updates.current)
                        result = parsed.result
                        if let page = parsed.page { self?.downloadPage = page }
                        if let tag = parsed.tag {
                            self?.latestTag = tag
                            self?.latestVersion = parsed.result.latest
                        }
                    } else {
                        result = UpdateResult(state: "unavailable", latest: nil)
                    }
                }
                DispatchQueue.main.async { completion(result) }
            }.resume()
            return
        }
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 10
        config.timeoutIntervalForResource = 10
        config.httpShouldSetCookies = false
        let delegate = RedirectStop()
        let session = URLSession(configuration: config, delegate: delegate, delegateQueue: nil)
        delegate.done = { [weak self] status, location, error in
            session.invalidateAndCancel()
            var result = UpdateResult(state: "offline", latest: nil)
            if error == nil {
                let parsed = Updates.parse(status: status, location: location, current: Updates.current)
                result = parsed.result
                if let page = parsed.page { self?.downloadPage = page }
                if let tag = parsed.tag {
                    self?.latestTag = tag
                    self?.latestVersion = parsed.result.latest
                }
            }
            DispatchQueue.main.async { completion(result) }
        }
        var request = URLRequest(url: URL(string: Updates.latest)!)
        request.httpMethod = "HEAD"
        request.cachePolicy = .reloadIgnoringLocalCacheData
        request.setValue("PhotoDesk/\(Updates.current)", forHTTPHeaderField: "User-Agent")
        request.setValue("no-cache", forHTTPHeaderField: "Cache-Control")
        session.dataTask(with: request).resume()
    }

    func download(
        assetURLOverride: URL? = nil,
        checksumURLOverride: URL? = nil,
        progress: @escaping ([String: Any]) -> Void,
        completion: @escaping ([String: Any]) -> Void
    ) {
        guard let tag = latestTag, let ver = latestVersion else {
            DispatchQueue.main.async {
                completion(["state": "failed", "message": "没有可下载的新版本，请先重新检查更新。"])
            }
            return
        }
        let checksumURL = checksumURLOverride ?? URL(string: Updates.downloads + tag + "/" + Updates.checksumAsset)!
        let candidates: [(name: String, url: URL)]
        if let assetURLOverride {
            candidates = [(Updates.assetName, assetURLOverride)]
        } else {
            candidates = Updates.assetCandidates.map { ($0, URL(string: Updates.downloads + tag + "/" + $0)!) }
        }

        downloadedFile = nil
        stateLock.lock()
        activeCancelled = false
        stateLock.unlock()

        let emitProgress: ([String: Any]) -> Void = { payload in
            DispatchQueue.main.async { progress(payload) }
        }
        let finish: ([String: Any]) -> Void = { [weak self] payload in
            self?.clearActiveSession()
            DispatchQueue.main.async { completion(payload) }
        }

        attemptDownload(
            candidates: candidates,
            index: 0,
            ver: ver,
            checksumURL: checksumURL,
            emitProgress: emitProgress,
            finish: finish
        )
    }

    private func attemptDownload(
        candidates: [(name: String, url: URL)],
        index: Int,
        ver: String,
        checksumURL: URL,
        emitProgress: @escaping ([String: Any]) -> Void,
        finish: @escaping ([String: Any]) -> Void
    ) {
        let candidate = candidates[index]
        guard urlPolicy(candidate.url) else {
            finish(["state": "failed",
                    "message": "直接下载失败，当前网络可能无法直连，可重试或前往 GitHub 手动下载。",
                    "detail": "下载地址不受信任。"])
            return
        }

        let dir = downloadDirProvider()
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let ext = candidate.name.hasSuffix(".dmg") ? "dmg" : "zip"
        let finalURL = dir.appendingPathComponent("PhotoDesk-v\(ver)-macOS-arm64.\(ext)")
        let partURL = dir.appendingPathComponent(".PhotoDesk-v\(ver)-macOS-arm64.\(ext).part")

        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 20
        config.timeoutIntervalForResource = 600
        config.httpShouldSetCookies = false

        let delegate = FileDownloadDelegate(
            partURL: partURL,
            maxBytes: Updates.maxDownloadBytes,
            urlPolicy: urlPolicy,
            onProgress: { rec, tot in
                emitProgress(["state": "downloading", "received": rec, "total": tot])
            }
        )
        let session = URLSession(configuration: config, delegate: delegate, delegateQueue: nil)
        setActiveSession(session)

        delegate.onComplete = { [weak self] status, received, total, digestHex, errorText in
            session.invalidateAndCancel()
            guard let self else {
                try? FileManager.default.removeItem(at: partURL)
                return
            }
            if self.isCancelled() {
                try? FileManager.default.removeItem(at: partURL)
                finish(["state": "cancelled"])
                return
            }
            if status == 404 && index + 1 < candidates.count {
                try? FileManager.default.removeItem(at: partURL)
                self.attemptDownload(
                    candidates: candidates,
                    index: index + 1,
                    ver: ver,
                    checksumURL: checksumURL,
                    emitProgress: emitProgress,
                    finish: finish
                )
                return
            }
            if let status, status != 200 {
                try? FileManager.default.removeItem(at: partURL)
                let msg = status == 404
                    ? "当前版本暂未提供 macOS 安装包，请前往 GitHub 查看。"
                    : "直接下载失败，当前网络可能无法直连，可重试或前往 GitHub 手动下载。"
                finish(["state": "failed", "message": msg, "detail": "服务器返回 HTTP \(status)。"])
                return
            }
            if let errorText {
                try? FileManager.default.removeItem(at: partURL)
                finish(["state": "failed",
                        "message": "直接下载失败，当前网络可能无法直连，可重试或前往 GitHub 手动下载。",
                        "detail": errorText])
                return
            }
            guard received > 0, total == 0 || received == total, let actualHash = digestHex else {
                try? FileManager.default.removeItem(at: partURL)
                finish(["state": "failed",
                        "message": "下载中断，文件不完整，可重试或前往 GitHub 手动下载。",
                        "detail": "文件下载不完整。"])
                return
            }

            emitProgress(["state": "verifying", "received": received, "total": total])
            self.verifyChecksum(
                checksumURL: checksumURL,
                assetName: candidate.name,
                actualHash: actualHash,
                partURL: partURL,
                finalURL: finalURL,
                ver: ver,
                received: received,
                total: total,
                finish: finish
            )
        }

        var request = URLRequest(url: candidate.url)
        request.httpMethod = "GET"
        request.cachePolicy = .reloadIgnoringLocalCacheData
        request.setValue("PhotoDesk/\(Updates.current)", forHTTPHeaderField: "User-Agent")
        request.setValue("no-cache", forHTTPHeaderField: "Cache-Control")
        session.dataTask(with: request).resume()
    }

    private func verifyChecksum(
        checksumURL: URL,
        assetName: String,
        actualHash: String,
        partURL: URL,
        finalURL: URL,
        ver: String,
        received: Int64,
        total: Int64,
        finish: @escaping ([String: Any]) -> Void
    ) {
        if isCancelled() {
            try? FileManager.default.removeItem(at: partURL)
            finish(["state": "cancelled"])
            return
        }
        guard urlPolicy(checksumURL) else {
            try? FileManager.default.removeItem(at: partURL)
            finish(["state": "failed",
                    "message": "无法校验安装包，可重试或前往 GitHub 手动下载。",
                    "detail": "校验文件地址不受信任。"])
            return
        }
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 12
        config.timeoutIntervalForResource = 20
        config.httpShouldSetCookies = false

        let delegate = SmallDataDelegate(maxBytes: Updates.maxChecksumBytes, urlPolicy: urlPolicy)
        let session = URLSession(configuration: config, delegate: delegate, delegateQueue: nil)
        setActiveSession(session)

        delegate.onComplete = { [weak self] status, data, errorText in
            session.invalidateAndCancel()
            guard let self else {
                try? FileManager.default.removeItem(at: partURL)
                return
            }
            if self.isCancelled() {
                try? FileManager.default.removeItem(at: partURL)
                finish(["state": "cancelled"])
                return
            }
            if status == 200, let data, let text = String(data: data, encoding: .utf8) {
                if let expected = Updates.parseSha256(text, asset: assetName),
                   expected.lowercased() != actualHash.lowercased() {
                    try? FileManager.default.removeItem(at: partURL)
                    finish(["state": "failed",
                            "message": "安装包校验失败，请重试或前往 GitHub 手动下载。",
                            "detail": "SHA-256 校验不匹配。"])
                    return
                }
            } else if status != 404 {
                try? FileManager.default.removeItem(at: partURL)
                let detail = status != nil ? "校验文件返回 HTTP \(status!)。" : (errorText ?? "无法获取校验文件。")
                finish(["state": "failed",
                        "message": "无法获取校验文件，可重试或前往 GitHub 手动下载。",
                        "detail": detail])
                return
            }

            do {
                let fm = FileManager.default
                if fm.fileExists(atPath: finalURL.path) { try fm.removeItem(at: finalURL) }
                try fm.moveItem(at: partURL, to: finalURL)
                self.downloadedFile = finalURL
                let isDmg = finalURL.pathExtension.lowercased() == "dmg"
                finish([
                    "state": "ready",
                    "received": received,
                    "total": total,
                    "message": isDmg
                        ? "新版本 v\(ver) 安装镜像已下载到「下载」文件夹并校验完成。"
                        : "新版本 v\(ver) 已下载到「下载」文件夹并校验完成。",
                    "actionLabel": isDmg ? "打开安装包" : "在访达中显示"
                ])
            } catch {
                try? FileManager.default.removeItem(at: partURL)
                finish(["state": "failed",
                        "message": "无法保存安装包，请检查磁盘空间后重试。",
                        "detail": error.localizedDescription])
            }
        }

        var request = URLRequest(url: checksumURL)
        request.httpMethod = "GET"
        request.cachePolicy = .reloadIgnoringLocalCacheData
        request.setValue("PhotoDesk/\(Updates.current)", forHTTPHeaderField: "User-Agent")
        request.setValue("no-cache", forHTTPHeaderField: "Cache-Control")
        session.dataTask(with: request).resume()
    }

    func cancelDownload() {
        stateLock.lock()
        activeCancelled = true
        let session = activeSession
        stateLock.unlock()
        session?.invalidateAndCancel()
    }

    private func setActiveSession(_ session: URLSession) {
        stateLock.lock()
        activeSession = session
        stateLock.unlock()
    }

    private func clearActiveSession() {
        stateLock.lock()
        activeSession = nil
        stateLock.unlock()
    }

    private func isCancelled() -> Bool {
        stateLock.lock()
        defer { stateLock.unlock() }
        return activeCancelled
    }

    static func canInstallInPlace(bundleURL: URL) -> Bool {
        let path = bundleURL.standardizedFileURL.path
        guard bundleURL.pathExtension.lowercased() == "app" else { return false }
        if path.hasPrefix("/Volumes/") || path.contains("/AppTranslocation/") { return false }
        let fm = FileManager.default
        let parent = bundleURL.deletingLastPathComponent().path
        return fm.isWritableFile(atPath: path) && fm.isWritableFile(atPath: parent)
    }

    static func findMountPoint(inPlistData data: Data) -> String? {
        guard let plist = try? PropertyListSerialization.propertyList(from: data, options: [], format: nil) as? [String: Any],
              let entities = plist["system-entities"] as? [[String: Any]] else {
            return nil
        }
        for entity in entities {
            if let mp = entity["mount-point"] as? String, !mp.isEmpty {
                return mp
            }
        }
        return nil
    }

    private static func runProcess(_ executable: String, _ args: [String]) -> (status: Int32, stdout: Data) {
        let task = Process()
        task.executableURL = URL(fileURLWithPath: executable)
        task.arguments = args
        let out = Pipe()
        task.standardOutput = out
        task.standardError = FileHandle.nullDevice
        task.standardInput = FileHandle.nullDevice
        do {
            try task.run()
            let data = out.fileHandleForReading.readDataToEndOfFile()
            task.waitUntilExit()
            return (task.terminationStatus, data)
        } catch {
            return (-1, Data())
        }
    }

    func installDownloaded() -> Bool {
        guard let url = downloadedFile, FileManager.default.fileExists(atPath: url.path) else {
            return false
        }
        if let revealHandler { return revealHandler(url) }
        if url.pathExtension.lowercased() == "dmg" {
            if NSWorkspace.shared.open(url) { return true }
        }
        NSWorkspace.shared.activateFileViewerSelecting([url])
        return true
    }

    func installDownloadedInPlace(
        bundleURL: URL = Bundle.main.bundleURL,
        completion: @escaping (_ willRelaunch: Bool, _ openedFallback: Bool, _ message: String?, _ error: String?) -> Void
    ) {
        guard let url = downloadedFile, FileManager.default.fileExists(atPath: url.path) else {
            DispatchQueue.main.async { completion(false, false, nil, "安装包不可用，请重新下载。") }
            return
        }
        if let revealHandler {
            let ok = revealHandler(url)
            DispatchQueue.main.async {
                completion(false, ok, ok ? "安装包已打开。" : nil, ok ? nil : "安装包不可用，请重新下载。")
            }
            return
        }
        let isDmg = url.pathExtension.lowercased() == "dmg"
        guard isDmg && Updates.canInstallInPlace(bundleURL: bundleURL) else {
            DispatchQueue.main.async {
                let opened = isDmg ? NSWorkspace.shared.open(url) : false
                if !opened { NSWorkspace.shared.activateFileViewerSelecting([url]) }
                let msg = isDmg
                    ? "新版本安装镜像已打开，请将 Photo Desk 拖入「应用程序」完成更新。"
                    : "新版本已在访达中显示。"
                completion(false, true, msg, nil)
            }
            return
        }

        DispatchQueue.global(qos: .userInitiated).async {
            let attach = Updates.runProcess("/usr/bin/hdiutil", ["attach", "-nobrowse", "-readonly", "-plist", url.path])
            guard attach.status == 0, let mountPoint = Updates.findMountPoint(inPlistData: attach.stdout) else {
                self.fallbackOpen(url: url, isDmg: true, reason: "无法自动挂载安装镜像，已为你打开安装包，请手动拖入「应用程序」。", completion: completion)
                return
            }
            defer {
                _ = Updates.runProcess("/usr/bin/hdiutil", ["detach", mountPoint, "-force"])
            }
            let sourceApp = URL(fileURLWithPath: mountPoint).appendingPathComponent("PhotoDesk.app")
            let infoPath = sourceApp.appendingPathComponent("Contents/Info.plist").path
            let execPath = sourceApp.appendingPathComponent("Contents/MacOS/PhotoDesk").path
            let fm = FileManager.default
            guard fm.fileExists(atPath: execPath),
                  let info = NSDictionary(contentsOfFile: infoPath) as? [String: Any],
                  (info["CFBundleIdentifier"] as? String) == "io.github.rayyu999.photodesk" else {
                self.fallbackOpen(url: url, isDmg: true, reason: "安装包内容校验未通过，已打开安装镜像供手动核对。", completion: completion)
                return
            }

            let targetPath = bundleURL.standardizedFileURL.path
            let parentDir = bundleURL.deletingLastPathComponent()
            let token = uuidHex().prefix(8)
            let stagedPath = parentDir.appendingPathComponent(".PhotoDesk-update-\(token).app").path
            let backupPath = parentDir.appendingPathComponent(".PhotoDesk-prev-\(token).app").path
            try? fm.removeItem(atPath: stagedPath)
            let copyRes = Updates.runProcess("/usr/bin/ditto", [sourceApp.path, stagedPath])
            guard copyRes.status == 0 else {
                try? fm.removeItem(atPath: stagedPath)
                self.fallbackOpen(url: url, isDmg: true, reason: "无法写入当前应用目录，已为你打开安装镜像，请手动拖入「应用程序」。", completion: completion)
                return
            }
            _ = Updates.runProcess("/usr/bin/xattr", ["-dr", "com.apple.quarantine", stagedPath])

            let script = """
            pid="$1"; target="$2"; staged="$3"; backup="$4"
            i=0
            while kill -0 "$pid" 2>/dev/null && [ "$i" -lt 150 ]; do
              /bin/sleep 0.1
              i=$((i + 1))
            done
            /bin/rm -rf "$backup"
            if /bin/mv "$target" "$backup"; then
              if /bin/mv "$staged" "$target"; then
                /bin/rm -rf "$backup"
                /usr/bin/open -n "$target" >/dev/null 2>&1 || /usr/bin/open "$target" >/dev/null 2>&1
                exit 0
              else
                /bin/mv "$backup" "$target" 2>/dev/null || true
              fi
            fi
            /bin/rm -rf "$staged"
            """
            let helper = Process()
            helper.executableURL = URL(fileURLWithPath: "/bin/sh")
            helper.arguments = ["-c", script, "photodesk-updater",
                                String(ProcessInfo.processInfo.processIdentifier),
                                targetPath, stagedPath, backupPath]
            helper.standardInput = FileHandle.nullDevice
            helper.standardOutput = FileHandle.nullDevice
            helper.standardError = FileHandle.nullDevice
            do {
                try helper.run()
                DispatchQueue.main.async {
                    completion(true, false, "新版本已就绪，正在自动更新并重启…", nil)
                }
            } catch {
                try? fm.removeItem(atPath: stagedPath)
                self.fallbackOpen(url: url, isDmg: true, reason: "无法启动更新替换流程，已为你打开安装镜像。", completion: completion)
            }
        }
    }

    private func fallbackOpen(
        url: URL,
        isDmg: Bool,
        reason: String,
        completion: @escaping (_ willRelaunch: Bool, _ openedFallback: Bool, _ message: String?, _ error: String?) -> Void
    ) {
        DispatchQueue.main.async {
            let opened = isDmg ? NSWorkspace.shared.open(url) : false
            if !opened { NSWorkspace.shared.activateFileViewerSelecting([url]) }
            completion(false, true, reason, nil)
        }
    }

    func openRelease() -> Bool {
        guard let url = URL(string: downloadPage) else { return false }
        return NSWorkspace.shared.open(url)
    }
}
