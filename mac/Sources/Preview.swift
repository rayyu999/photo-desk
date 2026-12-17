import Foundation

final class PreviewHub {
    private let lock = NSLock()
    private var frames: [String: Photo] = [:]
    private var catalogPhotos: [String: Photo] = [:]

    func setCatalog(_ photos: [String: Photo]) {
        lock.lock()
        catalogPhotos = photos
        lock.unlock()
    }

    func addFrame(_ photo: Photo) {
        lock.lock()
        frames[photo.id] = photo
        lock.unlock()
    }

    func removeFrame(_ id: String) {
        lock.lock()
        frames.removeValue(forKey: id)
        lock.unlock()
    }

    func photo(id: String, version: String) -> (photo: Photo, isFrame: Bool)? {
        lock.lock()
        defer { lock.unlock() }
        if let frame = frames[id] {
            return frame.version == version ? (frame, true) : nil
        }
        if let photo = catalogPhotos[id], photo.version == version {
            return (photo, false)
        }
        return nil
    }
}

final class PreviewStore {
    let cacheDir: String
    private let lock = NSLock()
    private var removed = Set<String>()
    private let cleanupQueue = DispatchQueue(label: "photodesk.preview.cleanup", qos: .utility)

    init(home: String) {
        cacheDir = FrameExport.cacheDirectory(home: home)
        try? FileManager.default.createDirectory(atPath: cacheDir, withIntermediateDirectories: true)
        cleanupQueue.async { [cacheDir] in PreviewStore.trim(cacheDir) }
    }

    private func isRemoved(_ id: String) -> Bool {
        lock.lock()
        defer { lock.unlock() }
        return removed.contains(id)
    }

    func remove(_ id: String) {
        lock.lock()
        removed.insert(id)
        lock.unlock()
        let dir = cacheDir
        let prefix = "pd1.\(id)."
        cleanupQueue.async {
            guard let items = try? FileManager.default.contentsOfDirectory(atPath: dir) else { return }
            for name in items where name.hasPrefix(prefix) {
                try? FileManager.default.removeItem(atPath: dir + "/" + name)
            }
        }
    }

    func data(for photo: Photo, edge: Int) throws -> Data {
        if isRemoved(photo.id) { throw fail("照片已变化或离线") }
        if photo.id.hasPrefix("frame-") {
            let bytes = try Media.decodePreview(photo: photo, edge: edge)
            if isRemoved(photo.id) { throw fail("照片已变化或离线") }
            return bytes
        }
        let format = Media.previewFormat(for: photo)
        let path = cacheDir + "/pd1.\(photo.id).\(photo.version).\(edge).\(format)"
        if let saved = try? Data(contentsOf: URL(fileURLWithPath: path)), !saved.isEmpty {
            return saved
        }
        let bytes = try Media.decodePreview(photo: photo, edge: edge)
        if isRemoved(photo.id) { throw fail("照片已变化或离线") }
        try? FileManager.default.createDirectory(atPath: cacheDir, withIntermediateDirectories: true)
        try? bytes.write(to: URL(fileURLWithPath: path), options: .atomic)
        return bytes
    }

    private static func trim(_ dir: String) {
        let fm = FileManager.default
        guard let items = try? fm.contentsOfDirectory(atPath: dir) else { return }
        var files: [(String, Int64, Date)] = []
        var total: Int64 = 0
        for name in items where name.hasPrefix("pd1.") {
            let path = dir + "/" + name
            guard let attrs = try? fm.attributesOfItem(atPath: path),
                  let size = (attrs[.size] as? NSNumber)?.int64Value,
                  let date = attrs[.modificationDate] as? Date else { continue }
            if size == 0 {
                try? fm.removeItem(atPath: path)
                continue
            }
            files.append((path, size, date))
            total += size
        }
        let limit: Int64 = 1024 * 1024 * 1024
        if total <= limit { return }
        for item in files.sorted(by: { $0.2 < $1.2 }) {
            if total <= limit { break }
            if (try? fm.removeItem(atPath: item.0)) != nil { total -= item.1 }
        }
    }
}
