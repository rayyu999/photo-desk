import Foundation

final class Catalog {
    let home: String
    let cacheDir: String
    let fileURL: URL

    var folders: [Folder] = []
    var photos: [String: Photo] = [:]
    var idsByPath: [String: String] = [:]
    var frameFolders = FrameFolders()
    var editorPrefs = EditorPrefs()
    var journal: [PendingOp] = []
    var interrupted = 0

    init(home: String) throws {
        let normalizedHome = canonicalPath(home)
        self.home = normalizedHome
        self.cacheDir = FrameExport.cacheDirectory(home: normalizedHome)
        self.fileURL = URL(fileURLWithPath: normalizedHome + "/library.json")
        try FileManager.default.createDirectory(atPath: normalizedHome, withIntermediateDirectories: true)
        try FileManager.default.createDirectory(atPath: cacheDir, withIntermediateDirectories: true)
        if FileManager.default.fileExists(atPath: fileURL.path) {
            let data = try Data(contentsOf: fileURL)
            let decoder = JSONDecoder()
            let saved: PersistedLibrary
            do {
                saved = try decoder.decode(PersistedLibrary.self, from: data)
            } catch {
                throw fail("无法读取图库数据：\(error.localizedDescription)")
            }
            folders = saved.folders
            frameFolders = saved.frameFolders
            editorPrefs = saved.editorPrefs
            journal = saved.journal
            for photo in saved.photos { remember(photo) }
        }
        if !journal.isEmpty {
            interrupted = journal.count
        }
    }

    private func remember(_ photo: Photo) {
        photos[photo.id] = photo
        if !photo.trashed {
            idsByPath[photo.path] = photo.id
        } else if idsByPath[photo.path] == photo.id {
            idsByPath.removeValue(forKey: photo.path)
        }
    }

    func save() throws {
        let saved = PersistedLibrary(version: 1, folders: folders,
                                     photos: photos.values.sorted { $0.id < $1.id },
                                     frameFolders: frameFolders, editorPrefs: editorPrefs, journal: journal)
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys]
        let data = try encoder.encode(saved)
        try data.write(to: fileURL, options: [.atomic])
    }

    func transaction(_ body: () throws -> Void) throws {
        let backupPhotos = photos
        let backupByPath = idsByPath
        let backupJournal = journal
        let backupFolders = folders
        let backupFrames = frameFolders
        let backupEditors = editorPrefs
        do {
            try body()
            try save()
        } catch {
            photos = backupPhotos
            idsByPath = backupByPath
            journal = backupJournal
            folders = backupFolders
            frameFolders = backupFrames
            editorPrefs = backupEditors
            throw error
        }
    }

    func reservedPaths() -> Set<String> { Set(journal.map { $0.before.path }) }
    func isReserved(_ path: String) -> Bool { journal.contains { $0.before.path == path } }

    func active(_ p: Photo) -> Bool {
        !p.trashed && !isExcluded(p.path, cacheDir) && folders.contains { $0.contains(p.path) }
    }

    func activeByPath(_ path: String) -> Photo? {
        guard let id = idsByPath[path], let photo = photos[id], !photo.trashed else { return nil }
        return photo
    }

    func activePathSnapshot() -> [String: Photo] {
        var out: [String: Photo] = [:]
        out.reserveCapacity(idsByPath.count)
        for (path, id) in idsByPath {
            if let photo = photos[id], !photo.trashed { out[path] = photo }
        }
        return out
    }

    func require(_ ticket: Ticket) throws -> Photo {
        guard let photo = photos[ticket.id], photo.version == ticket.version, active(photo) else {
            throw fail("照片已变化，请刷新图库后重试")
        }
        return photo
    }

    func requireTrash(_ ticket: Ticket) throws -> Photo {
        guard let photo = photos[ticket.id], photo.version == ticket.version, photo.trashed else {
            throw fail("回收站记录已变化，请刷新后重试")
        }
        return photo
    }

    func requirePreview(_ ticket: Ticket) throws -> Photo {
        guard let photo = photos[ticket.id], photo.version == ticket.version,
              photo.trashed || active(photo) else {
            throw fail("照片已变化，请刷新图库后重试")
        }
        return photo
    }

    @discardableResult
    func register(folder: Folder) throws -> Folder {
        let path = canonicalPath(folder.path)
        if inCache(path, cacheDir) { throw fail("不能导入选片台的预览缓存目录") }
        guard isDirectoryPath(path) else { throw fail("请选择有效的照片目录") }
        if isExcluded(path, cacheDir) { throw fail("不能导入系统或回收目录") }
        var registered = Folder(path: path, recursive: folder.recursive)
        try transaction {
            if let index = folders.firstIndex(where: { $0.path.caseInsensitiveCompare(path) == .orderedSame }) {
                registered = Folder(path: folders[index].path, recursive: folder.recursive)
                folders[index] = registered
            } else {
                folders.append(registered)
            }
        }
        return registered
    }

    func detach(path: String) throws {
        guard folders.contains(where: { $0.path == path }) else { return }
        try transaction { folders.removeAll { $0.path == path } }
    }

    func mergeFound(_ files: [ScannedFile]) throws -> [Photo] {
        let reserved = reservedPaths()
        var updated: [Photo] = []
        var seenPaths = Set<String>()
        for file in files {
            if reserved.contains(file.path) || inCache(file.path, cacheDir) { continue }
            if !seenPaths.insert(file.path).inserted { continue }
            let old = activeByPath(file.path)
            let same = file.stamp.sameFile(old?.stamp)
            let unchanged = file.stamp.matches(old?.stamp)
            if let old {
                let nextStars = file.xmpRating ?? (same ? old.stars : 0)
                let nextTags = file.xmpTags ?? (same ? old.tags : [])
                if unchanged && old.info == file.info && !old.offline && old.stars == nextStars && old.tags == nextTags { continue }
                updated.append(Photo(id: old.id, path: file.path, stamp: file.stamp, info: file.info,
                                     version: unchanged ? old.version : uuidHex(),
                                     stars: nextStars, offline: false, trashed: false,
                                     tags: nextTags,
                                     cameraOverride: same ? old.cameraOverride : nil,
                                     lensOverride: same ? old.lensOverride : nil,
                                     filmOverride: same ? old.filmOverride : nil,
                                     rollOverride: same ? old.rollOverride : nil))
            } else {
                updated.append(Photo(id: uuidHex(), path: file.path, stamp: file.stamp, info: file.info,
                                     version: uuidHex(),
                                     stars: file.xmpRating ?? 0,
                                     tags: file.xmpTags ?? []))
            }
        }
        if !updated.isEmpty {
            try transaction { for photo in updated { remember(photo) } }
        }
        return updated
    }

    func markMissing(folder: Folder, seen: Set<String>) throws -> [Photo] {
        let reserved = reservedPaths()
        var updated: [Photo] = []
        for photo in photos.values {
            if photo.trashed || photo.offline || reserved.contains(photo.path) || !folder.contains(photo.path) ||
                isExcluded(photo.path, cacheDir) || seen.contains(photo.path) { continue }
            var next = photo
            next.offline = true
            updated.append(next)
        }
        if !updated.isEmpty {
            try transaction { for photo in updated { remember(photo) } }
        }
        return updated
    }

    func prepareEdit(ticket: Ticket, stars: Int?, tags: [String]?, hasStars: Bool, hasTags: Bool,
                     hasCamera: Bool = false, camera: String? = nil,
                     hasLens: Bool = false, lens: String? = nil,
                     hasFilm: Bool = false, film: String? = nil,
                     hasRoll: Bool = false, roll: String? = nil) throws -> Photo {
        guard let photo = photos[ticket.id], photo.version == ticket.version, active(photo) else {
            throw fail("照片已变化，请刷新图库后重试")
        }
        if isReserved(photo.path) { throw fail("上次操作尚未核实，请刷新图库") }
        if !hasStars && !hasTags && !hasCamera && !hasLens && !hasFilm && !hasRoll { throw fail("没有要保存的更改") }
        if let stars, !(0...5).contains(stars) { throw fail("无效的评分") }
        if photo.offline { throw fail("文件离线，请刷新图库") }
        guard let stamp = fileStamp(photo.path) else { throw fail("文件离线，请刷新图库") }
        guard stamp.matches(photo.stamp) else { throw fail("照片已修改或被替换，请刷新图库") }
        var changed = photo
        if hasStars, let stars { changed.stars = stars }
        if hasTags { changed.tags = try TagRules.normalize(tags ?? []) }
        if hasCamera { changed.cameraOverride = try GearRules.normalize(camera) }
        if hasLens { changed.lensOverride = try GearRules.normalize(lens) }
        if hasFilm { changed.filmOverride = try GearRules.normalize(film) }
        if hasRoll { changed.rollOverride = try GearRules.normalize(roll) }
        return changed
    }

    func commitEdits(_ changes: [Photo]) throws {
        if changes.isEmpty { return }
        try transaction { for photo in changes { remember(photo) } }
    }

    func removeRecord(_ id: String) {
        if let photo = photos[id], idsByPath[photo.path] == id { idsByPath.removeValue(forKey: photo.path) }
        photos.removeValue(forKey: id)
    }

    func applyLibraryAndJournal(removeIds: [String], updates: [Photo], newJournal: [PendingOp]) throws {
        try transaction {
            for id in removeIds { removeRecord(id) }
            for photo in updates { remember(photo) }
            journal = newJournal
        }
    }

    func saveFrameFolders(_ next: FrameFolders) throws {
        if next == frameFolders { return }
        try transaction { frameFolders = next }
    }

    func saveEditorPrefs(_ next: EditorPrefs) throws {
        if next == editorPrefs { return }
        try transaction { editorPrefs = next }
    }

    func currentTrashCount() -> Int { photos.values.filter { $0.trashed }.count }
}
