import Foundation
import AppKit

struct UpdateResult {
    var state: String
    var latest: String?
}

final class Updates {
    static let releases = "https://github.com/rayyu999/photo-desk/releases/"
    static let latest = releases + "latest"
    static let tags = releases + "tag/"
    static var current: String {
        (Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String) ?? "0.14.0"
    }

    private(set) var downloadPage = latest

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

    static func compare(_ left: String, _ right: String) -> Int {
        let a = left.split(separator: ".").compactMap { Int($0) }
        let b = right.split(separator: ".").compactMap { Int($0) }
        for index in 0..<3 {
            let diff = (a[index]) - (b[index])
            if diff != 0 { return diff }
        }
        return 0
    }

    static func parse(status: Int?, location: String?, current: String) -> (result: UpdateResult, page: String?) {
        if let status, [301, 302, 303, 307, 308].contains(status) {
            if let location, location.hasPrefix(Updates.tags) {
                let tag = String(location.dropFirst(Updates.tags.count))
                let version = tag.hasPrefix("v") ? String(tag.dropFirst()) : tag
                let parts = version.split(separator: ".", omittingEmptySubsequences: false)
                if parts.count == 3, parts.allSatisfy({ !$0.isEmpty && $0.allSatisfy(\.isNumber) && Int($0) != nil }) {
                    let diff = Updates.compare(version, current)
                    let state = diff > 0 ? "available" : diff == 0 ? "current" : "ahead"
                    let page = state == "available" ? Updates.tags + tag : nil
                    return (UpdateResult(state: state, latest: version), page)
                }
                return (UpdateResult(state: "invalid", latest: nil), nil)
            }
            return (UpdateResult(state: "invalid", latest: nil), nil)
        }
        return (UpdateResult(state: "unavailable", latest: nil), nil)
    }

    func check(completion: @escaping (UpdateResult) -> Void) {
        downloadPage = Updates.latest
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

    func openRelease() -> Bool {
        guard let url = URL(string: downloadPage) else { return false }
        return NSWorkspace.shared.open(url)
    }
}
