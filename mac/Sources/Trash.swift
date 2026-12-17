import Foundation
import Darwin

struct TrashPlan {
    var action: String
    var before: Photo
    var after: Photo?
    var root: String?
}

struct ManifestItem: Codable {
    var id: String
    var original: String
    var trash: String
    var stamp: Stamp
    var stars: Int
}

struct ManifestIndex: Codable {
    var batch: String
    var root: String
    var created: String
    var identity: String
    var items: [ManifestItem]
}

enum TrashOps {
    static let bin = ".photodesk-trash"
    static let manifest = "manifest.json"

    static func isoTimestamp(_ date: Date = Date()) -> String {
        let formatter = ISO8601DateFormatter()
        formatter.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        formatter.timeZone = TimeZone(secondsFromGMT: 0)
        return formatter.string(from: date)
    }

    static func newBatch() -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.calendar = Calendar(identifier: .gregorian)
        formatter.timeZone = .current
        formatter.dateFormat = "yyyyMMdd-HHmmss"
        let stamp = formatter.string(from: Date())
        let suffix = String(format: "%04x", Int.random(in: 0...0xffff))
        return stamp + "-" + suffix
    }

    static func destination(original: String, root: String, batch: String) throws -> String {
        guard batch.range(of: "^\\d{8}-\\d{6}-[0-9a-f]{4}$", options: .regularExpression) != nil,
              isSupportedPath(original), root == canonicalPath(root), original == canonicalPath(original),
              !isExcluded(root), Folder(path: root, recursive: true).contains(original), original != root else {
            throw fail("无效的回收路径或批次")
        }
        let prefix = root == "/" ? "/" : root + "/"
        guard original.hasPrefix(prefix) else { throw fail("照片不属于此根目录") }
        let relative = String(original.dropFirst(prefix.count))
        let parts = relative.split(separator: "/", omittingEmptySubsequences: false)
        guard !parts.isEmpty, !parts.contains(where: { $0.isEmpty || $0 == "." || $0 == ".." }) else {
            throw fail("照片不属于此根目录")
        }
        return root + "/" + bin + "/" + batch + "/" + relative
    }

    static func validate(_ photo: Photo) throws {
        guard photo.trashed, let root = photo.trashRoot, let batch = photo.trashBatch, photo.trashAt != nil,
              let trashPath = photo.trashPath,
              (try? destination(original: photo.path, root: root, batch: batch)) == trashPath else {
            throw fail("回收记录与路径不符")
        }
    }

    static func planRecycle(_ photo: Photo, folders: [Folder], batch: String, now: Date = Date()) throws -> TrashPlan {
        guard let root = folders.filter({ $0.contains(photo.path) }).max(by: { $0.path.count < $1.path.count })?.path else {
            throw fail("照片不属于导入目录")
        }
        if photo.trashed || photo.offline { throw fail("照片不在图库或已离线") }
        var after = photo
        after.trashed = true
        after.trashRoot = root
        after.trashBatch = batch
        after.trashAt = isoTimestamp(now)
        after.trashPath = try destination(original: photo.path, root: root, batch: batch)
        try validate(after)
        return TrashPlan(action: "trash", before: photo, after: after, root: root)
    }

    static func planRestore(_ photo: Photo) throws -> TrashPlan {
        try validate(photo)
        var after = photo
        after.trashed = false
        after.offline = false
        after.trashRoot = nil
        after.trashBatch = nil
        after.trashPath = nil
        after.trashAt = nil
        return TrashPlan(action: "restore", before: photo, after: after, root: nil)
    }

    static func planPurge(_ photo: Photo) throws -> TrashPlan {
        try validate(photo)
        return TrashPlan(action: "purge", before: photo, after: nil, root: nil)
    }

    static func finish(_ plan: TrashPlan) {
        switch plan.action {
        case "trash": return
        case "restore": return
        default: cleanup(plan.before)
        }
    }

    static func execute(_ plan: TrashPlan) throws {
        let source: String
        switch plan.action {
        case "trash":
            guard let after = plan.after else { throw fail("缺少回收目标") }
            try validate(after)
            source = plan.before.path
        case "restore", "purge":
            try validate(plan.before)
            source = plan.before.trashPath ?? ""
        default:
            throw fail("未知回收操作")
        }
        guard !source.isEmpty else { throw fail("回收路径缺失") }
        if readOnly(source) { throw fail("文件只读") }
        guard let current = fileStamp(source) else { throw fail("文件不存在或已离线") }
        guard current.matches(plan.before.stamp) else { throw fail("照片已修改或被替换，请刷新图库") }
        let fm = FileManager.default
        switch plan.action {
        case "trash":
            guard let after = plan.after, let root = after.trashRoot, let target = after.trashPath else {
                throw fail("缺少回收目标")
            }
            let binDir = root + "/" + bin
            let batchDir = binDir + "/" + after.trashBatch!
            do {
                try fm.createDirectory(atPath: batchDir, withIntermediateDirectories: true)
                var values = URLResourceValues()
                values.isHidden = true
                var binURL = URL(fileURLWithPath: binDir, isDirectory: true)
                try? binURL.setResourceValues(values)
                let targetParent = dirName(target)
                if targetParent != batchDir {
                    try fm.createDirectory(atPath: targetParent, withIntermediateDirectories: true)
                }
            } catch {
                throw fail("无法创建回收目录：\(error.localizedDescription)")
            }
            if pathKind(target).kind != 0 { throw fail("目标位置已存在同名文件") }
            guard try moveExclusive(from: source, to: target) else { throw fail("目标位置已存在同名文件") }
            guard let moved = fileStamp(target), moved.matches(plan.before.stamp) else {
                throw fail("移动后无法确认照片身份")
            }
        case "restore":
            guard let after = plan.after else { throw fail("缺少恢复目标") }
            do {
                try fm.createDirectory(atPath: dirName(after.path), withIntermediateDirectories: true)
            } catch {
                throw fail("无法创建原目录：\(error.localizedDescription)")
            }
            if pathKind(after.path).kind != 0 { throw fail("原位置已有同名文件") }
            guard try moveExclusive(from: source, to: after.path) else { throw fail("原位置已有同名文件") }
            guard let moved = fileStamp(after.path), moved.matches(plan.before.stamp) else {
                throw fail("移动后无法确认照片身份")
            }
            cleanup(plan.before)
        case "purge":
            try removeFile(at: source)
            cleanup(plan.before)
        default:
            throw fail("未知回收操作")
        }
    }

    static func binStatus(_ photo: Photo, reserved: Bool = false) -> String {
        if reserved { return "unverified" }
        do { try validate(photo) } catch { return "unverified" }
        guard let root = photo.trashRoot, isDirectoryPath(root) else { return "offline" }
        return probeFile(photo.trashPath ?? "", expected: photo.stamp)
    }

    static func writeManifests(_ moved: [Photo]) -> [Issue] {
        var warnings: [Issue] = []
        var groups: [String: [Photo]] = [:]
        for photo in moved {
            guard let root = photo.trashRoot, let batch = photo.trashBatch else { continue }
            groups[root + "\u{0}" + batch, default: []].append(photo)
        }
        for (_, group) in groups {
            guard let first = group.first, let root = first.trashRoot, let batch = first.trashBatch else { continue }
            do {
                for photo in group { try validate(photo) }
                let directory = root + "/" + bin + "/" + batch
                guard isDirectoryPath(directory) else { throw fail("回收目录不存在") }
                let temporary = directory + "/" + uuidHex() + ".tmp"
                let fd = open(temporary, O_WRONLY | O_CREAT | O_EXCL, 0o644)
                guard fd >= 0 else { throw fail(posixReason(errno)) }
                close(fd)
                let identity = fileStamp(temporary)?.identity ?? ""
                let items = group.map {
                    ManifestItem(id: $0.id, original: $0.path, trash: $0.trashPath ?? "", stamp: $0.stamp, stars: $0.stars)
                }
                let index = ManifestIndex(batch: batch, root: root, created: first.trashAt ?? isoTimestamp(),
                                          identity: identity, items: items)
                let data = try JSONEncoder().encode(index)
                let writer = open(temporary, O_WRONLY | O_TRUNC)
                guard writer >= 0 else { throw fail(posixReason(errno)) }
                var ok = true
                var code: Int32 = 0
                data.withUnsafeBytes { raw in
                    guard let base = raw.bindMemory(to: UInt8.self).baseAddress else { return }
                    var offset = 0
                    while offset < data.count {
                        let n = write(writer, base + offset, data.count - offset)
                        if n < 0 { if errno == EINTR { continue }; code = errno; ok = false; break }
                        offset += n
                    }
                }
                if ok && fsync(writer) != 0 { code = errno; ok = false }
                close(writer)
                if !ok { throw fail(posixReason(code)) }
                let target = directory + "/" + manifest
                guard try moveExclusive(from: temporary, to: target) else {
                    throw fail("回收清单已存在")
                }
            } catch {
                warnings.append(Issue(path: first.trashRoot ?? first.path, reason: "回收清单写入失败：\(errorText(of: error))"))
            }
        }
        return warnings
    }

    static func cleanup(_ photo: Photo) {
        guard let root = photo.trashRoot, let batch = photo.trashBatch, let trashPath = photo.trashPath else { return }
        let dir = root + "/" + bin + "/" + batch
        guard dirName(trashPath).hasPrefix(dir) else { return }
        let fm = FileManager.default
        var part = dirName(trashPath)
        var guardCount = 0
        while guardCount < 10000 {
            guardCount += 1
            if part == dir {
                let entries = (try? fm.contentsOfDirectory(atPath: dir)) ?? []
                if entries.count == 1 && entries[0] == manifest {
                    let manifestPath = dir + "/" + manifest
                    if let data = fm.contents(atPath: manifestPath),
                       let index = try? JSONDecoder().decode(ManifestIndex.self, from: data),
                       let identity = fileStamp(manifestPath)?.identity,
                       index.identity == identity, index.batch == batch, index.root == root,
                       index.items.contains(where: { $0.id == photo.id && $0.trash == trashPath }) {
                        try? fm.removeItem(atPath: manifestPath)
                    }
                }
                try? fm.removeItem(atPath: dir)
                break
            }
            do { try fm.removeItem(atPath: part) } catch { break }
            let parent = dirName(part)
            if parent == part || !parent.hasPrefix(dir) { break }
            part = parent
        }
    }
}
