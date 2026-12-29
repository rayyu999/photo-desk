import Foundation
import AppKit

final class Engine {
    struct ProbeResult {
        var kind: String
        var offline: Bool
        var uncertain: Bool
    }

    private struct BinTask {
        var kind: String
        var before: Photo
        var plan: TrashPlan?
        var opId: String?
    }

    private struct BinTaskResult {
        var task: BinTask
        var kind: String
        var after: Photo?
        var offline: Bool
        var uncertain: Bool
        var reason: String
    }

    private struct UndoEntry {
        var batch: String
        var items: [Ticket]
    }

    let home: String
    let catalog: Catalog
    let previews: PreviewStore
    let hub: PreviewHub
    let updates: Updates

    var send: (([String: Any]) -> Void)?
    var pickFolder: ((String?, @escaping (String?) -> Void) -> Void)?
    var pickFiles: ((@escaping ([String]) -> Void) -> Void)?
    var pickApp: ((@escaping (String?) -> Void) -> Void)?
    var requestQuit: (() -> Void)?

    private(set) var closed = false
    private var scanJob: ScanJob?
    private var frameJob: ScanJob?
    private var scanBaseRead = 0
    private var scanBaseSkipped = 0
    private var scanBaseUnsupported = 0
    private var scanIssues: [Issue] = []
    private var choosing = false
    private var chosen: String?
    private var refreshing = false
    private var recycling = false
    private var checkingUpdate = false
    private var downloadingUpdate = false
    private var statusCache: [String: String] = [:]
    private var undo: [String: UndoEntry] = [:]
    private var frameSources: [String: Photo] = [:]
    private var cachedDetectedEditors: [ExternalEditorEntry]?
    private let startupInterrupted: Int

    init(home: String, previews: PreviewStore, hub: PreviewHub, updates: Updates = Updates()) throws {
        self.home = canonicalPath(home)
        self.catalog = try Catalog(home: home)
        self.previews = previews
        self.hub = hub
        self.updates = updates
        self.startupInterrupted = catalog.interrupted
    }

    func shutdown() {
        closed = true
        scanJob?.cancel()
        frameJob?.cancel()
        updates.cancelDownload()
    }

    // MARK: - Inbound

    func receive(_ message: [String: Any]) {
        if !Thread.isMainThread {
            DispatchQueue.main.async { [weak self] in self?.receive(message) }
            return
        }
        handle(message)
    }

    private func handle(_ message: [String: Any]) {
        guard !closed, let action = message["action"] as? String else { return }
        if action == "checkUpdate" {
            startUpdateCheck(includePrerelease: message["includePrerelease"] as? Bool ?? false)
            return
        }
        if action == "downloadUpdate" { startUpdateDownload(); return }
        if action == "cancelDownload" { updates.cancelDownload(); return }
        if action == "installUpdate" {
            triggerInstallDownloaded()
            return
        }
        if action == "openRelease" {
            if !updates.openRelease() {
                post("releaseError", "无法打开默认浏览器，请检查 macOS 的默认应用设置。")
            }
            return
        }
        if action == "stop" { scanJob?.cancel(); frameJob?.cancel(); return }
        if action == "stopFrames" { frameJob?.cancel(); return }
        if action == "mapLicense" {
            if let url = URL(string: "https://www.openstreetmap.org/copyright") { NSWorkspace.shared.open(url) }
            return
        }
        if action == "cancelEditor" { return }
        do {
            switch action {
            case "pickFrames", "exportFrames", "exportContactSheet", "removeFrames", "setFrameFolder", "frameInfo":
                handleFrame(action, message)
                return
            case "listEditors", "addEditor", "removeEditor", "openEditor":
                try handleEditor(action, message)
                return
            default:
                break
            }
            if refreshing { throw fail("正在核对回收记录，请稍后重试") }
            if scanJob != nil && action != "edit" { throw fail("请先等待扫描完成或停止扫描") }
            switch action {
            case "ready":
                handleReady()
            case "choose":
                try handleChoose()
            case "import":
                try handleImport(message)
            case "refreshBin":
                refreshBin(inspectAll: true, completion: nil)
            case "refresh":
                refreshBin(inspectAll: true) { [weak self] ok in
                    guard let self, ok else { return }
                    self.startScan(self.catalog.folders, imported: false)
                }
            case "detach":
                if let path = message["path"] as? String {
                    try catalog.detach(path: path)
                    postLibrary()
                }
            case "edit":
                handleEdit(message)
            case "recycle", "restore", "undoBatch", "purge", "emptyBin", "forgetMissing":
                handleBin(action, message)
            default:
                break
            }
        } catch {
            postLibrary()
            post("error", errorText(of: error))
        }
    }

    private func post(_ type: String, _ data: Any) {
        guard !closed else { return }
        let payload: [String: Any] = ["type": type, "data": data]
        if !Thread.isMainThread {
            DispatchQueue.main.async { [weak self] in
                guard let self, !self.closed else { return }
                self.send?(payload)
            }
            return
        }
        send?(payload)
    }

    func postError(_ text: String) {
        postLibrary()
        post("error", text)
    }

    // MARK: - Payloads

    private func foldersPayload() -> [[String: Any]] {
        catalog.folders.map { ["path": $0.path, "recursive": $0.recursive] }
    }

    private func frameFoldersPayload() -> [String: Any] {
        let f = catalog.frameFolders
        return ["pinned": f.pinned ?? NSNull(), "last": f.last ?? NSNull(), "preferLast": f.preferLast]
    }

    private func issueDict(_ issue: Issue) -> [String: Any] {
        ["path": issue.path, "reason": issue.reason]
    }

    private func infoDict(_ d: Details) -> [String: Any] {
        var info: [String: Any] = [
            "width": d.width,
            "height": d.height,
            "orientation": d.orientation,
            "date": d.date,
            "camera": d.camera ?? NSNull(),
            "lens": d.lens ?? NSNull(),
            "film": d.film ?? NSNull(),
            "roll": d.roll ?? NSNull(),
            "fromExif": d.fromExif,
            "location": d.location.map { ["lat": $0.lat, "lon": $0.lon] } ?? NSNull(),
            "locationChecked": d.locationChecked,
            "metaVersion": d.metaVersion
        ]
        if d.location == nil { info["location"] = NSNull() }
        return info
    }

    private func binStatusNow(_ p: Photo) -> String {
        if p.trashed && catalog.isReserved(p.path) { return "unverified" }
        if let saved = statusCache[p.id] { return saved }
        let status = TrashOps.binStatus(p, reserved: false)
        statusCache[p.id] = status
        return status
    }

    func show(_ p: Photo) -> [String: Any] {
        let status = p.trashed ? binStatusNow(p) : nil
        let offline = p.trashed ? status != "ok" : p.offline
        var info = infoDict(p.info)
        if let cam = p.cameraOverride { info["camera"] = cam.isEmpty ? NSNull() : cam }
        if let lens = p.lensOverride { info["lens"] = lens.isEmpty ? NSNull() : lens }
        if let film = p.filmOverride { info["film"] = film.isEmpty ? NSNull() : film }
        if let roll = p.rollOverride { info["roll"] = roll.isEmpty ? NSNull() : roll }
        return [
            "id": p.id,
            "path": p.path,
            "version": p.version,
            "stars": p.stars,
            "tags": p.tags,
            "exifCamera": p.info.camera ?? NSNull(),
            "exifLens": p.info.lens ?? NSNull(),
            "exifFilm": p.info.film ?? NSNull(),
            "exifRoll": p.info.roll ?? NSNull(),
            "cameraOverride": p.cameraOverride ?? NSNull(),
            "lensOverride": p.lensOverride ?? NSNull(),
            "filmOverride": p.filmOverride ?? NSNull(),
            "rollOverride": p.rollOverride ?? NSNull(),
            "trashed": p.trashed,
            "trashRoot": p.trashRoot ?? NSNull(),
            "trashPath": p.trashPath ?? NSNull(),
            "trashBatch": p.trashBatch ?? NSNull(),
            "trashAt": p.trashAt ?? NSNull(),
            "binStatus": status ?? NSNull(),
            "offline": offline,
            "info": info,
            "bytes": p.stamp.bytes,
            "file": fileName(p.path),
            "directory": dirName(p.path)
        ]
    }

    func syncPreviewHub() {
        var map: [String: Photo] = [:]
        for p in catalog.photos.values where p.trashed || catalog.active(p) {
            map[p.id] = p
        }
        hub.setCatalog(map)
    }

    func postLibrary() {
        syncPreviewHub()
        let shows: [[String: Any]] = catalog.photos.values
            .filter { $0.trashed || catalog.active($0) }
            .sorted { $0.path < $1.path }
            .map { show($0) }
        post("library", ["folders": foldersPayload(), "photos": shows])
    }

    // MARK: - Ready / folder selection

    private func handleReady() {
        post("appVersion", Updates.current)
        post("frameFolders", frameFoldersPayload())
        refreshBin(inspectAll: false) { [weak self] ok in
            guard let self, ok else { return }
            if self.startupInterrupted > 0 {
                self.post("message", "上次回收中断，已停止操作，请重新核对文件。")
            }
            self.startScan(self.catalog.folders, imported: false)
        }
    }

    private func handleChoose() throws {
        if choosing { return }
        guard let pickFolder else { throw fail("无法打开目录选择器") }
        choosing = true
        pickFolder(nil) { [weak self] path in
            guard let self else { return }
            self.choosing = false
            guard !self.closed, let path else { return }
            let canonical = canonicalPath(path)
            self.chosen = canonical
            self.post("chosen", canonical)
        }
    }

    private func handleImport(_ message: [String: Any]) throws {
        guard let path = chosen else { return }
        chosen = nil
        let recursive = (message["recursive"] as? Bool) ?? true
        let folder = try catalog.register(folder: Folder(path: path, recursive: recursive))
        startScan([folder], imported: true)
    }

    // MARK: - Scanning

    private func startScan(_ roots: [Folder], imported: Bool) {
        let job = ScanJob()
        scanJob = job
        scanBaseRead = 0
        scanBaseSkipped = 0
        scanBaseUnsupported = 0
        scanIssues = []
        let cacheDir = catalog.cacheDir
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            guard let self else { return }
            if roots.isEmpty {
                DispatchQueue.main.async { self.finishScan(job) }
                return
            }
            for (index, root) in roots.enumerated() {
                if job.cancelled { break }
                var known: [String: Photo] = [:]
                DispatchQueue.main.sync {
                    guard !self.closed, self.scanJob === job else { return }
                    known = self.catalog.activePathSnapshot()
                    self.post("scanning", ["path": root.path, "imported": imported && index == 0,
                                           "folders": self.foldersPayload()])
                }
                let summary = FolderScanner.scan(root: root, cacheDir: cacheDir, known: known, job: job) { progress in
                    DispatchQueue.main.sync {
                        guard !self.closed else { return }
                        self.mergeScanChunk(progress, job: job)
                    }
                }
                DispatchQueue.main.sync {
                    guard !self.closed else { return }
                    self.finishRootScan(root: root, summary: summary, job: job)
                }
                if job.cancelled { break }
            }
            DispatchQueue.main.async {
                guard !self.closed else { return }
                self.finishScan(job)
            }
        }
    }

    private func mergeScanChunk(_ progress: ScanProgress, job: ScanJob) {
        guard scanJob === job, !closed else { return }
        do {
            let changed = progress.files.isEmpty ? [] : try catalog.mergeFound(progress.files)
            if !changed.isEmpty { syncPreviewHub() }
            post("batch", [
                "photos": changed.map(show),
                "count": scanBaseRead + progress.seenCount,
                "skipped": scanBaseSkipped + progress.skipped,
                "unsupported": scanBaseUnsupported + progress.unsupported
            ])
        } catch {
            job.cancel()
            postLibrary()
            post("error", errorText(of: error))
        }
    }

    private func finishRootScan(root: Folder, summary: ScanSummary, job: ScanJob) {
        guard scanJob === job, !closed else { return }
        if !job.cancelled {
            do {
                let missing = try catalog.markMissing(folder: root, seen: summary.seen)
                if !missing.isEmpty {
                    syncPreviewHub()
                    post("batch", ["photos": missing.map(show)])
                }
            } catch {
                job.cancel()
                postLibrary()
                post("error", errorText(of: error))
            }
        }
        scanBaseRead += summary.seen.count
        scanBaseSkipped += summary.skipped
        scanBaseUnsupported += summary.unsupported
        scanIssues.append(contentsOf: summary.issues)
    }

    private func finishScan(_ job: ScanJob) {
        guard scanJob === job, !closed else { return }
        scanJob = nil
        post("done", [
            "read": scanBaseRead,
            "skipped": scanBaseSkipped,
            "unsupported": scanBaseUnsupported,
            "issues": scanIssues.map(issueDict),
            "cancelled": job.cancelled
        ])
    }

    // MARK: - Edits

    private func intValue(_ any: Any?) -> Int? {
        guard let number = any as? NSNumber, CFGetTypeID(number) != CFBooleanGetTypeID() else { return nil }
        let d = number.doubleValue
        guard d.isFinite, d == d.rounded(), d >= Double(Int.min), d <= Double(Int.max) else { return nil }
        return Int(d)
    }

    private func editId(_ message: [String: Any]) -> Any {
        if let n = message["editId"] as? NSNumber, CFGetTypeID(n) != CFBooleanGetTypeID() { return n.int64Value }
        return 0
    }

    private func parseEditFields(_ dict: [String: Any]) throws -> (stars: Int?, tags: [String]?, hasCamera: Bool, camera: String?, hasLens: Bool, lens: String?, hasFilm: Bool, film: String?, hasRoll: Bool, roll: String?) {
        var stars: Int?
        if dict["stars"] != nil && !(dict["stars"] is NSNull) {
            guard let n = intValue(dict["stars"]) else { throw fail("无效的评分") }
            stars = n
        }
        var tags: [String]?
        if dict["tags"] != nil && !(dict["tags"] is NSNull) {
            guard let arr = dict["tags"] as? [Any], arr.allSatisfy({ $0 is String }) else { throw fail("无效的标签") }
            tags = arr.compactMap { $0 as? String }
        }
        var hasCamera = false
        var camera: String? = nil
        if let rawCam = dict["camera"] {
            hasCamera = true
            if !(rawCam is NSNull) {
                guard let text = rawCam as? String else { throw fail("无效的设备名称") }
                camera = text
            }
        }
        var hasLens = false
        var lens: String? = nil
        if let rawLens = dict["lens"] {
            hasLens = true
            if !(rawLens is NSNull) {
                guard let text = rawLens as? String else { throw fail("无效的镜头名称") }
                lens = text
            }
        }
        var hasFilm = false
        var film: String? = nil
        if let rawFilm = dict["film"] {
            hasFilm = true
            if !(rawFilm is NSNull) {
                guard let text = rawFilm as? String else { throw fail("无效的胶片名称") }
                film = text
            }
        }
        var hasRoll = false
        var roll: String? = nil
        if let rawRoll = dict["roll"] {
            hasRoll = true
            if !(rawRoll is NSNull) {
                guard let text = rawRoll as? String else { throw fail("无效的胶片卷名称") }
                roll = text
            }
        }
        return (stars, tags, hasCamera, camera, hasLens, lens, hasFilm, film, hasRoll, roll)
    }

    private func handleEdit(_ message: [String: Any]) {
        let editId = editId(message)
        let writeFile = (message["writeFile"] as? Bool) ?? false
        if message["items"] != nil {
            let rawItems = message["items"] as? [Any] ?? []
            var ids: [String] = []
            var seenIds = Set<String>()
            for raw in rawItems {
                if let dict = raw as? [String: Any], let id = dict["id"] as? String, seenIds.insert(id).inserted {
                    ids.append(id)
                }
            }
            var committedAny = false
            do {
                guard !rawItems.isEmpty else { throw fail("无效的批量操作") }
                var edits: [PhotoEdit] = []
                for raw in rawItems {
                    guard let dict = raw as? [String: Any], let id = dict["id"] as? String,
                          let version = dict["version"] as? String else { throw fail("无效的批量操作") }
                    let fields = try parseEditFields(dict)
                    edits.append(PhotoEdit(id: id, version: version, stars: fields.stars, tags: fields.tags,
                                           hasCamera: fields.hasCamera, camera: fields.camera,
                                           hasLens: fields.hasLens, lens: fields.lens,
                                           hasFilm: fields.hasFilm, film: fields.film,
                                           hasRoll: fields.hasRoll, roll: fields.roll))
                }
                var prepared: [(edit: PhotoEdit, photo: Photo)] = []
                for e in edits {
                    let hasStars = e.stars != nil
                    let hasTags = e.tags != nil
                    let photo = try catalog.prepareEdit(ticket: Ticket(id: e.id, version: e.version),
                                                        stars: e.stars, tags: e.tags,
                                                        hasStars: hasStars, hasTags: hasTags,
                                                        hasCamera: e.hasCamera, camera: e.camera,
                                                        hasLens: e.hasLens, lens: e.lens,
                                                        hasFilm: e.hasFilm, film: e.film,
                                                        hasRoll: e.hasRoll, roll: e.roll)
                    if writeFile && (e.hasCamera || e.hasLens || e.hasFilm || e.hasRoll || hasStars || hasTags) {
                        try PhotoMetadata.verifyWritable(photoPath: photo.path)
                    }
                    prepared.append((e, photo))
                }
                if writeFile && prepared.contains(where: { $0.edit.hasCamera || $0.edit.hasLens || $0.edit.hasFilm || $0.edit.hasRoll || $0.edit.stars != nil || $0.edit.tags != nil }) {
                    var summary = FileWriteSummary()
                    var written: [Photo] = []
                    for (e, photo) in prepared {
                        let hasStars = e.stars != nil
                        let hasTags = e.tags != nil
                        if e.hasCamera || e.hasLens || e.hasFilm || e.hasRoll || hasStars || hasTags {
                            let res = try PhotoMetadata.writePhotoGear(photo: photo,
                                                                       hasCamera: e.hasCamera, camera: e.camera,
                                                                       hasLens: e.hasLens, lens: e.lens,
                                                                       hasFilm: e.hasFilm, film: e.film,
                                                                       hasStars: hasStars, stars: photo.stars,
                                                                       hasTags: hasTags, tags: photo.tags,
                                                                       hasRoll: e.hasRoll, roll: e.roll)
                            written.append(res.photo)
                            if res.kind == "exif" { summary.exif += 1 } else { summary.xmp += 1 }
                            try catalog.commitEdits([res.photo])
                            committedAny = true
                        } else {
                            written.append(photo)
                            try catalog.commitEdits([photo])
                            committedAny = true
                        }
                    }
                    syncPreviewHub()
                    post("editResult", [
                        "editId": editId,
                        "photos": written.map(show),
                        "fileWrite": summary.dict
                    ])
                } else {
                    try catalog.commitEdits(prepared.map(\.photo))
                    post("editResult", ["editId": editId])
                }
            } catch {
                if committedAny { syncPreviewHub() }
                var corrections: [[String: Any]] = []
                for id in ids {
                    if let p = catalog.photos[id], catalog.active(p) { corrections.append(show(p)) }
                }
                var payload: [String: Any] = ["editId": editId, "error": errorText(of: error), "photos": corrections]
                if committedAny { payload["partial"] = true }
                post("editResult", payload)
            }
        } else {
            let id = (message["id"] as? String) ?? ""
            do {
                guard let version = message["version"] as? String else { throw fail("照片已变化，请刷新图库后重试") }
                let fields = try parseEditFields(message)
                let hasStars = message["stars"] != nil && !(message["stars"] is NSNull)
                let hasTags = message["tags"] != nil && !(message["tags"] is NSNull)
                let changed = try catalog.prepareEdit(ticket: Ticket(id: id, version: version),
                                                      stars: fields.stars, tags: fields.tags,
                                                      hasStars: hasStars, hasTags: hasTags,
                                                      hasCamera: fields.hasCamera, camera: fields.camera,
                                                      hasLens: fields.hasLens, lens: fields.lens,
                                                      hasFilm: fields.hasFilm, film: fields.film,
                                                      hasRoll: fields.hasRoll, roll: fields.roll)
                if writeFile && (fields.hasCamera || fields.hasLens || fields.hasFilm || fields.hasRoll || hasStars || hasTags) {
                    try PhotoMetadata.verifyWritable(photoPath: changed.path)
                    let res = try PhotoMetadata.writePhotoGear(photo: changed,
                                                               hasCamera: fields.hasCamera, camera: fields.camera,
                                                               hasLens: fields.hasLens, lens: fields.lens,
                                                               hasFilm: fields.hasFilm, film: fields.film,
                                                               hasStars: hasStars, stars: changed.stars,
                                                               hasTags: hasTags, tags: changed.tags,
                                                               hasRoll: fields.hasRoll, roll: fields.roll)
                    try catalog.commitEdits([res.photo])
                    syncPreviewHub()
                    var summary = FileWriteSummary()
                    if res.kind == "exif" { summary.exif = 1 } else { summary.xmp = 1 }
                    post("editResult", [
                        "editId": editId,
                        "photo": show(res.photo),
                        "fileWrite": summary.dict
                    ])
                } else {
                    try catalog.commitEdits([changed])
                    post("editResult", ["editId": editId])
                }
            } catch {
                let current: Any
                if let p = catalog.photos[id], catalog.active(p) { current = show(p) } else { current = NSNull() }
                post("editResult", ["editId": editId, "error": errorText(of: error), "photo": current])
            }
        }
    }

    // MARK: - Refresh and reconciliation

    static func probePending(_ op: PendingOp) -> ProbeResult {
        let valid: Bool
        if op.action == "trash" {
            valid = op.after.map { (try? TrashOps.validate($0)) != nil } ?? false
        } else {
            valid = (try? TrashOps.validate(op.before)) != nil
        }
        if !valid {
            return ProbeResult(kind: "interrupted", offline: true, uncertain: true)
        }
        let sourcePath = op.action == "trash" ? op.before.path : (op.before.trashPath ?? "")
        let source = sourcePath.isEmpty ? "missing" : probeFile(sourcePath, expected: op.before.stamp)
        var target = "missing"
        if let after = op.after, op.action == "trash" || op.action == "restore" {
            let tp = after.readPath
            target = tp.isEmpty ? "missing" : probeFile(tp, expected: after.stamp)
        }
        if source == "missing" && (op.action == "purge" || target == "ok") {
            let kind = op.action == "trash" ? "trashed" : op.action == "restore" ? "restored" : "purged"
            return ProbeResult(kind: kind, offline: false, uncertain: false)
        }
        if source == "ok" && op.action != "purge" {
            return ProbeResult(kind: "cancelled", offline: false, uncertain: false)
        }
        let uncertain = source == "offline" || target == "offline" || (source == "changed" && target == "ok")
        return ProbeResult(kind: "interrupted", offline: source != "ok", uncertain: uncertain)
    }

    private func refreshBin(inspectAll: Bool, completion: ((Bool) -> Void)?) {
        refreshing = true
        let journal = catalog.journal
        let trash = catalog.photos.values.filter { $0.trashed }
        let reserved = catalog.reservedPaths()
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            guard let self else { return }
            var statuses: [String: String] = [:]
            if inspectAll {
                for p in trash {
                    statuses[p.id] = reserved.contains(p.path) ? "unverified" : TrashOps.binStatus(p, reserved: false)
                }
            }
            var outcomes: [String: ProbeResult] = [:]
            for op in journal { outcomes[op.op] = Engine.probePending(op) }
            DispatchQueue.main.async {
                guard !self.closed else { return }
                do {
                    try self.applyReconciliation(outcomes: outcomes)
                    if inspectAll { self.statusCache = statuses }
                    self.refreshing = false
                    self.postLibrary()
                    completion?(true)
                } catch {
                    self.refreshing = false
                    self.postLibrary()
                    self.post("error", errorText(of: error))
                    completion?(false)
                }
            }
        }
    }

    private func applyReconciliation(outcomes: [String: ProbeResult]) throws {
        var removeIds: [String] = []
        var updates: [Photo] = []
        var newJournal: [PendingOp] = []
        for op in catalog.journal {
            guard let probe = outcomes[op.op] else { newJournal.append(op); continue }
            switch probe.kind {
            case "trashed", "restored":
                guard let after = op.after else { newJournal.append(op); continue }
                updates.append(after)
                if let stale = catalog.idsByPath[after.path], stale != after.id { removeIds.append(stale) }
            case "purged":
                removeIds.append(op.before.id)
            case "cancelled":
                var p = op.before
                p.offline = false
                updates.append(p)
            default:
                var p = op.before
                p.offline = probe.offline
                updates.append(p)
                if probe.uncertain { newJournal.append(op) }
            }
        }
        if updates.isEmpty && removeIds.isEmpty && newJournal == catalog.journal { return }
        try catalog.applyLibraryAndJournal(removeIds: removeIds, updates: updates, newJournal: newJournal)
        for id in removeIds + updates.map({ $0.id }) {
            statusCache.removeValue(forKey: id)
        }
        for id in removeIds { previews.remove(id) }
    }

    // MARK: - Bin operations

    private func parseTicket(_ any: Any?) -> Ticket? {
        guard let dict = any as? [String: Any], let id = dict["id"] as? String,
              let version = dict["version"] as? String else { return nil }
        return Ticket(id: id, version: version)
    }

    private func handleBin(_ action: String, _ message: [String: Any]) {
        if recycling { return }
        recycling = true
        do {
            try startBin(action, message)
        } catch {
            recycling = false
            postLibrary()
            post("error", errorText(of: error))
        }
    }

    private func startBin(_ action: String, _ message: [String: Any]) throws {
        var issues: [Issue] = []
        var selection: [Photo] = []
        var keep: Set<String>? = nil
        var batchId: String? = nil

        if action == "undoBatch" {
            guard let token = message["token"] as? String, let entry = undo[token] else {
                throw fail("撤销已过期，请打开回收站查看")
            }
            undo.removeValue(forKey: token)
            for ticket in entry.items {
                if let p = catalog.photos[ticket.id], p.version == ticket.version,
                   p.trashed, p.trashBatch == entry.batch {
                    selection.append(p)
                } else {
                    issues.append(Issue(path: catalog.photos[ticket.id]?.path ?? "",
                                        reason: "已恢复、已清理或批次已变化，已跳过"))
                }
            }
        } else if action == "recycle" {
            if message["selected"] != nil { throw fail("回收清单无效，请重新选择照片") }
            guard let rawItems = message["items"] as? [Any], !rawItems.isEmpty else {
                throw fail("回收清单无效，请重新选择照片")
            }
            let tickets = rawItems.compactMap(parseTicket)
            guard tickets.count == rawItems.count, Set(tickets.map { $0.id }).count == tickets.count else {
                throw fail("回收清单无效，请重新选择照片")
            }
            selection = try tickets.map { try catalog.require($0) }
            batchId = TrashOps.newBatch()
        } else if action == "emptyBin" {
            guard let rawItems = message["items"] as? [Any], !rawItems.isEmpty else {
                throw fail("回收站清单已变化，请重新确认")
            }
            let tickets = rawItems.compactMap(parseTicket)
            guard tickets.count == rawItems.count, Set(tickets.map { $0.id }).count == tickets.count,
                  tickets.count == catalog.currentTrashCount() else {
                throw fail("回收站清单已变化，请重新确认")
            }
            selection = try tickets.map { try catalog.requireTrash($0) }
            keep = Set((message["keep"] as? [Any])?.compactMap { $0 as? String } ?? [])
        } else {
            guard let ticket = parseTicket(message["item"]) else {
                throw fail("回收站记录已变化，请刷新后重试")
            }
            selection = [try catalog.requireTrash(ticket)]
            if action == "purge" { keep = [] }
        }

        if action == "emptyBin" || action == "purge" {
            var approved: [Photo] = []
            for p in selection {
                if binStatusNow(p) == "ok" && keep?.contains(p.id) != true {
                    approved.append(p)
                } else {
                    issues.append(Issue(path: p.trashPath ?? p.path,
                                        reason: "复核时文件缺失、已变化或无法核实，请刷新并重新确认"))
                }
            }
            selection = approved
        }

        var tasks: [BinTask] = []
        for p in selection {
            do {
                if action == "forgetMissing" {
                    let known = binStatusNow(p)
                    let fresh = TrashOps.binStatus(p, reserved: false)
                    statusCache[p.id] = fresh
                    guard known == "missing" && fresh == "missing" else {
                        throw fail("无法确认文件缺失，请刷新回收站")
                    }
                    tasks.append(BinTask(kind: "forget", before: p, plan: nil, opId: nil))
                    continue
                }
                if p.trashed {
                    let status = TrashOps.binStatus(p, reserved: catalog.isReserved(p.path))
                    statusCache[p.id] = status
                    guard status == "ok" else {
                        throw fail("回收文件缺失、已变化或无法核实，请刷新回收站")
                    }
                } else if catalog.isReserved(p.path) {
                    throw fail("照片已变化或上次操作尚未核实，请刷新后重试")
                }
                let plan: TrashPlan
                switch action {
                case "recycle":
                    plan = try TrashOps.planRecycle(p, folders: catalog.folders, batch: batchId!)
                case "restore", "undoBatch":
                    plan = try TrashOps.planRestore(p)
                case "purge", "emptyBin":
                    plan = try TrashOps.planPurge(p)
                default:
                    throw fail("未知回收操作")
                }
                tasks.append(BinTask(kind: plan.action, before: p, plan: plan, opId: nil))
            } catch {
                issues.append(Issue(path: p.path, reason: errorText(of: error)))
            }
        }

        if tasks.isEmpty {
            finishBin(action: action, batchId: batchId, tasks: [], results: [], issues: issues, warnings: [])
            return
        }

        var ops: [PendingOp] = []
        for i in tasks.indices {
            guard let plan = tasks[i].plan else { continue }
            let opId = uuidHex()
            tasks[i].opId = opId
            ops.append(PendingOp(op: opId, action: plan.action, before: plan.before, after: plan.after))
        }
        if !ops.isEmpty {
            try catalog.transaction { catalog.journal.append(contentsOf: ops) }
        }

        let snapshot = tasks
        let initialIssues = issues
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            guard let self else { return }
            var results: [BinTaskResult] = []
            var moved: [Photo] = []
            for task in snapshot {
                if task.kind == "forget" {
                    results.append(BinTaskResult(task: task, kind: "success", after: nil, offline: false,
                                                 uncertain: false, reason: ""))
                    continue
                }
                guard let plan = task.plan, let opId = task.opId else { continue }
                do {
                    try TrashOps.execute(plan)
                    let after = plan.action == "purge" ? nil : plan.after
                    results.append(BinTaskResult(task: task, kind: "success", after: after, offline: false,
                                                 uncertain: false, reason: ""))
                    if plan.action == "trash", let after { moved.append(after) }
                } catch let error {
                    let reason = errorText(of: error)
                    let probe = Engine.probePending(PendingOp(op: opId, action: plan.action,
                                                              before: plan.before, after: plan.after))
                    if probe.kind == "trashed" || probe.kind == "restored" || probe.kind == "purged" {
                        let after = plan.action == "purge" ? nil : plan.after
                        results.append(BinTaskResult(task: task, kind: "success", after: after, offline: false,
                                                     uncertain: false, reason: ""))
                        if plan.action == "trash", let after { moved.append(after) }
                    } else if probe.kind == "cancelled" {
                        results.append(BinTaskResult(task: task, kind: "cancelled", after: nil, offline: false,
                                                     uncertain: false, reason: reason))
                    } else {
                        results.append(BinTaskResult(task: task, kind: "interrupted", after: nil,
                                                     offline: probe.offline, uncertain: probe.uncertain,
                                                     reason: reason.isEmpty ? "暂时无法核实删除结果，请刷新回收站" : reason))
                    }
                }
            }
            let warnings = TrashOps.writeManifests(moved)
            DispatchQueue.main.async {
                guard !self.closed else { return }
                self.finishBin(action: action, batchId: batchId, tasks: snapshot, results: results,
                               issues: initialIssues, warnings: warnings)
            }
        }
    }

    private func finishBin(action: String, batchId: String?, tasks: [BinTask],
                           results: [BinTaskResult], issues: [Issue], warnings: [Issue]) {
        var updates: [Photo] = []
        var removeIds: [String] = []
        var newJournal = catalog.journal
        var resultIssues = issues
        var count = 0
        var movedTickets: [Ticket] = []
        for result in results {
            let task = result.task
            let before = task.before
            if let opId = task.opId, let idx = newJournal.firstIndex(where: { $0.op == opId }) {
                switch result.kind {
                case "success":
                    newJournal.remove(at: idx)
                    if let after = result.after {
                        updates.append(after)
                        if let stale = catalog.idsByPath[after.path], stale != after.id { removeIds.append(stale) }
                        if action == "recycle" {
                            movedTickets.append(Ticket(id: after.id, version: after.version))
                        }
                    } else {
                        removeIds.append(before.id)
                    }
                    count += 1
                case "cancelled":
                    newJournal.remove(at: idx)
                    var p = before
                    p.offline = false
                    updates.append(p)
                    resultIssues.append(Issue(path: p.path, reason: result.reason))
                default:
                    if !result.uncertain { newJournal.remove(at: idx) }
                    var p = before
                    p.offline = result.offline
                    updates.append(p)
                    resultIssues.append(Issue(path: p.path, reason: result.reason))
                }
            } else if task.kind == "forget" {
                removeIds.append(before.id)
                count += 1
            }
        }
        do {
            if !updates.isEmpty || !removeIds.isEmpty || newJournal != catalog.journal {
                try catalog.applyLibraryAndJournal(removeIds: removeIds, updates: updates, newJournal: newJournal)
            }
        } catch {
            recycling = false
            postLibrary()
            post("error", errorText(of: error))
            return
        }
        for id in Set(removeIds) { previews.remove(id) }
        for id in removeIds + updates.map({ $0.id }) { statusCache.removeValue(forKey: id) }

        var tokenOut: String? = nil
        if action == "recycle", !movedTickets.isEmpty, let batchId {
            let token = uuidHex()
            undo[token] = UndoEntry(batch: batchId, items: movedTickets)
            tokenOut = token
        }
        var data: [String: Any] = [
            "action": action,
            "count": count,
            "issues": resultIssues.map(issueDict),
            "warnings": warnings.map(issueDict)
        ]
        if let tokenOut { data["token"] = tokenOut }
        if let batchId { data["batch"] = batchId }
        recycling = false
        postLibrary()
        post("binResult", data)
    }

    // MARK: - Frames

    private func handleFrame(_ action: String, _ message: [String: Any]) {
        switch action {
        case "removeFrames":
            let ids = (message["ids"] as? [Any])?.compactMap { $0 as? String } ?? []
            for id in ids {
                frameSources.removeValue(forKey: id)
                hub.removeFrame(id)
            }
        case "frameInfo":
            guard let id = message["id"] as? String, let version = message["version"] as? String else { return }
            if let p = frameSources[id] ?? catalog.photos[id], p.version == version {
                post("frameInfo", ["id": id, "version": version, "info": infoDict(p.info)])
            }
        default:
            runFrameJob(action, message)
        }
    }

    private func frameResultPayload(added: [[String: Any]], saved: [String], issues: [Issue],
                                    directory: String?, dismissed: Bool, folderError: Bool,
                                    warning: String?, cancelled: Bool) -> [String: Any] {
        [
            "added": added,
            "saved": saved,
            "directory": directory ?? NSNull(),
            "issues": issues.map(issueDict),
            "dismissed": dismissed,
            "folderError": folderError,
            "warning": warning ?? NSNull(),
            "cancelled": cancelled
        ]
    }

    private func finishFrameJob(_ job: ScanJob, added: [[String: Any]] = [], saved: [String] = [],
                                directory: String? = nil, issues: [Issue] = [], dismissed: Bool = false,
                                folderError: Bool = false, warning: String? = nil, cancelled: Bool? = nil) {
        if frameJob === job { frameJob = nil }
        var warn = warning
        if !saved.isEmpty, let directory {
            do {
                var f = catalog.frameFolders
                f.last = directory
                try catalog.saveFrameFolders(f)
            } catch {
                warn = "本次已导出，但未能记住此目录。"
            }
        }
        guard !closed else { return }
        let wasCancelled = cancelled ?? job.cancelled
        post("frameFolders", frameFoldersPayload())
        post("frameResult", frameResultPayload(added: added, saved: saved, issues: issues,
                                               directory: directory, dismissed: dismissed,
                                               folderError: folderError, warning: warn,
                                               cancelled: wasCancelled))
    }

    private func runFrameJob(_ action: String, _ message: [String: Any]) {
        frameJob?.cancel()
        let job = ScanJob()
        frameJob = job

        if action == "setFrameFolder" {
            let mode = message["mode"] as? String ?? ""
            if mode == "pick" {
                guard let pickFolder else {
                    finishFrameJob(job, issues: [Issue(path: "", reason: "无法打开目录选择器")])
                    return
                }
                pickFolder(catalog.frameFolders.last ?? catalog.frameFolders.pinned) { [weak self] path in
                    guard let self, !self.closed else { return }
                    if job.cancelled { self.finishFrameJob(job); return }
                    guard let path else { self.finishFrameJob(job, dismissed: true); return }
                    do {
                        let dest = try FrameExport.destination(path, home: self.home)
                        var f = self.catalog.frameFolders
                        f.pinned = dest
                        f.preferLast = false
                        try self.catalog.saveFrameFolders(f)
                        self.finishFrameJob(job, dismissed: true)
                    } catch {
                        self.finishFrameJob(job, issues: [Issue(path: path, reason: errorText(of: error))])
                    }
                }
                return
            }
            do {
                var f = catalog.frameFolders
                switch mode {
                case "pinned":
                    guard f.pinned != nil else { throw fail("请重新选择导出位置") }
                    f.preferLast = false
                case "last":
                    f.preferLast = true
                case "clear":
                    f = FrameFolders()
                default:
                    throw fail("请重新选择导出位置")
                }
                try catalog.saveFrameFolders(f)
                finishFrameJob(job, dismissed: true)
            } catch {
                finishFrameJob(job, issues: [Issue(path: "", reason: errorText(of: error))])
            }
            return
        }

        if action == "pickFrames" {
            guard let pickFiles else {
                finishFrameJob(job, issues: [Issue(path: "", reason: "无法打开文件选择器")])
                return
            }
            pickFiles { [weak self] paths in
                guard let self, !self.closed else { return }
                if job.cancelled { self.finishFrameJob(job); return }
                if paths.isEmpty { self.finishFrameJob(job, dismissed: true); return }
                let home = self.home
                let total = paths.count
                DispatchQueue.global(qos: .userInitiated).async {
                    var added: [[String: Any]] = []
                    var issues: [Issue] = []
                    for (i, path) in paths.enumerated() {
                        if job.cancelled { break }
                        do {
                            let photo = try FrameExport.open(path: path, home: home)
                            DispatchQueue.main.sync {
                                guard !self.closed else { return }
                                self.frameSources[photo.id] = photo
                                self.hub.addFrame(photo)
                                added.append(self.show(photo))
                            }
                        } catch {
                            if job.cancelled { break }
                            issues.append(Issue(path: path, reason: errorText(of: error)))
                        }
                        DispatchQueue.main.async {
                            guard !self.closed else { return }
                            self.post("frameProgress", ["current": i + 1, "total": total])
                        }
                    }
                    let wasCancelled = job.cancelled
                    DispatchQueue.main.async {
                        guard !self.closed else { return }
                        self.finishFrameJob(job, added: added, issues: issues, dismissed: false,
                                            cancelled: wasCancelled)
                    }
                }
            }
            return
        }

        if action == "exportFrames" {
            var issues: [Issue] = []
            let options: FrameOptions
            do {
                guard let dict = message["options"] as? [String: Any],
                      let size = intValue(dict["size"]), let margin = intValue(dict["margin"]),
                      let border = intValue(dict["border"]), let background = dict["background"] as? String,
                      let borderAt = dict["borderAt"] as? String, let format = dict["format"] as? String else {
                    throw fail("无效的相框设置，请重新选择")
                }
                options = FrameOptions(
                    size: size, margin: margin, border: border, background: background,
                    borderAt: borderAt, format: format, quality: intValue(dict["quality"]),
                    frameMode: (dict["frameMode"] as? String) ?? "classic",
                    filmStock: (dict["filmStock"] as? String) ?? "auto",
                    filmFallback: (dict["filmFallback"] as? String) ?? "kodak-portra-400",
                    filmMount: (dict["filmMount"] as? String) ?? "mounted",
                    filmNumbers: (dict["filmNumbers"] as? String) ?? "auto",
                    filmStart: intValue(dict["filmStart"]) ?? 14,
                    filmNotch: (dict["filmNotch"] as? Bool) ?? false
                )
                try options.validate()
                let rawItems = message["items"] as? [Any] ?? []
                let parsed = rawItems.compactMap(parseTicket)
                guard !rawItems.isEmpty, parsed.count == rawItems.count,
                      Set(parsed.map { $0.id }).count == parsed.count else {
                    throw fail("请重新选择要导出的照片")
                }
                let choose = (message["chooseFolder"] as? Bool) ?? false
                let remembered = catalog.frameFolders.current
                if remembered == nil || choose {
                    guard let pickFolder else { throw fail("无法打开目录选择器") }
                    pickFolder(remembered) { [weak self] path in
                        guard let self, !self.closed else { return }
                        if job.cancelled { self.finishFrameJob(job, cancelled: true); return }
                        guard let path else { self.finishFrameJob(job, dismissed: true); return }
                        do {
                            let dest = try FrameExport.destination(path, home: self.home)
                            self.startFrameExport(job, options: options, tickets: parsed, directory: dest)
                        } catch {
                            self.finishFrameJob(job, issues: [Issue(path: "", reason: errorText(of: error))],
                                                folderError: true)
                        }
                    }
                    return
                }
                let dest = try FrameExport.destination(remembered!, home: home)
                startFrameExport(job, options: options, tickets: parsed, directory: dest)
            } catch {
                issues.append(Issue(path: "", reason: errorText(of: error)))
                finishFrameJob(job, issues: issues)
            }
            return
        }

        if action == "exportContactSheet" {
            var issues: [Issue] = []
            do {
                guard let dict = message["options"] as? [String: Any] else {
                    throw fail("无效的全览图设置，请重新选择")
                }
                let options = ContactSheetOptions(
                    title: (dict["title"] as? String) ?? "",
                    subtitle: (dict["subtitle"] as? String) ?? "",
                    filmStock: (dict["filmStock"] as? String) ?? "auto",
                    filmFallback: (dict["filmFallback"] as? String) ?? "kodak-portra-400",
                    paper: (dict["paper"] as? String) ?? "black",
                    columns: intValue(dict["columns"]) ?? 6,
                    width: intValue(dict["width"]) ?? 3840,
                    showHeader: (dict["showHeader"] as? Bool) ?? true,
                    showNumbers: (dict["showNumbers"] as? Bool) ?? true,
                    startNumber: intValue(dict["startNumber"]) ?? 1,
                    notch: (dict["notch"] as? Bool) ?? false,
                    format: (dict["format"] as? String) ?? "jpg",
                    quality: intValue(dict["quality"]),
                    camera: dict["camera"] as? String,
                    lens: dict["lens"] as? String,
                    film: dict["film"] as? String,
                    roll: dict["roll"] as? String
                )
                try options.validate()
                let rawItems = message["items"] as? [Any] ?? []
                let parsed = rawItems.compactMap(parseTicket)
                guard !rawItems.isEmpty, parsed.count == rawItems.count,
                      Set(parsed.map { $0.id }).count == parsed.count else {
                    throw fail("请重新选择要导出全览图的照片")
                }
                let choose = (message["chooseFolder"] as? Bool) ?? false
                let remembered = catalog.frameFolders.current
                if remembered == nil || choose {
                    guard let pickFolder else { throw fail("无法打开目录选择器") }
                    pickFolder(remembered) { [weak self] path in
                        guard let self, !self.closed else { return }
                        if job.cancelled { self.finishFrameJob(job, cancelled: true); return }
                        guard let path else { self.finishFrameJob(job, dismissed: true); return }
                        do {
                            let dest = try FrameExport.destination(path, home: self.home)
                            self.startContactSheetExport(job, options: options, tickets: parsed, directory: dest)
                        } catch {
                            self.finishFrameJob(job, issues: [Issue(path: "", reason: errorText(of: error))],
                                                folderError: true)
                        }
                    }
                    return
                }
                let dest = try FrameExport.destination(remembered!, home: home)
                startContactSheetExport(job, options: options, tickets: parsed, directory: dest)
            } catch {
                issues.append(Issue(path: "", reason: errorText(of: error)))
                finishFrameJob(job, issues: issues)
            }
        }
    }

    private func startContactSheetExport(_ job: ScanJob, options: ContactSheetOptions, tickets: [Ticket], directory: String) {
        var resolved: [Photo] = []
        var issues: [Issue] = []
        for (i, ticket) in tickets.enumerated() {
            let source = frameSources[ticket.id] ?? catalog.photos[ticket.id]
            let valid = source != nil && source!.version == ticket.version &&
                (frameSources[ticket.id] != nil || catalog.active(source!))
            if valid, let source {
                resolved.append(source)
            } else {
                let path = source?.path ?? "第 \(i + 1) 张"
                issues.append(Issue(path: path, reason: "原图已变化或移出图库，已跳过"))
            }
        }
        if resolved.isEmpty {
            finishFrameJob(job, directory: directory, issues: issues.isEmpty ? [Issue(path: "", reason: "没有可导出的有效照片")] : issues)
            return
        }
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            guard let self else { return }
            var saved: [String] = []
            var exportIssues = issues
            var folderError = false
            do {
                let output = try ContactSheet.write(
                    photos: resolved,
                    directory: directory,
                    options: options,
                    progress: { current, total in
                        DispatchQueue.main.async {
                            guard !self.closed else { return }
                            self.post("frameProgress", ["current": current, "total": total])
                        }
                    },
                    cancel: { job.cancelled }
                )
                saved.append(output)
            } catch {
                if !job.cancelled {
                    exportIssues.append(Issue(path: directory, reason: errorText(of: error)))
                    if error is FrameDirectoryError { folderError = true }
                }
            }
            let wasCancelled = job.cancelled
            DispatchQueue.main.async {
                guard !self.closed else { return }
                self.finishFrameJob(job, saved: saved, directory: directory, issues: exportIssues,
                                    dismissed: false, folderError: folderError, cancelled: wasCancelled)
            }
        }
    }

    private func startFrameExport(_ job: ScanJob, options: FrameOptions, tickets: [Ticket], directory: String) {
        var resolved: [(photo: Photo?, preIssue: Issue?)] = []
        for (i, ticket) in tickets.enumerated() {
            let source = frameSources[ticket.id] ?? catalog.photos[ticket.id]
            let valid = source != nil && source!.version == ticket.version &&
                (frameSources[ticket.id] != nil || catalog.active(source!))
            if valid {
                resolved.append((source, nil))
            } else {
                let path = source?.path ?? "第 \(i + 1) 张"
                resolved.append((source, Issue(path: path, reason: "原图已变化或移出图库，请重新添加")))
            }
        }
        let total = resolved.count
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            guard let self else { return }
            var saved: [String] = []
            var issues: [Issue] = []
            var folderError = false
            for (i, item) in resolved.enumerated() {
                if job.cancelled { break }
                if let pre = item.preIssue {
                    issues.append(pre)
                } else if let photo = item.photo {
                    do {
                        let output = try FrameExport.write(photo: photo, directory: directory,
                                                           options: options, frameIndex: i, cancel: { job.cancelled })
                        saved.append(output)
                    } catch {
                        if job.cancelled { break }
                        issues.append(Issue(path: photo.path, reason: errorText(of: error)))
                        if error is FrameDirectoryError && saved.isEmpty {
                            folderError = true
                            break
                        }
                    }
                }
                DispatchQueue.main.async {
                    guard !self.closed else { return }
                    self.post("frameProgress", ["current": i + 1, "total": total])
                }
            }
            let wasCancelled = job.cancelled
            DispatchQueue.main.async {
                guard !self.closed else { return }
                self.finishFrameJob(job, saved: saved, directory: directory, issues: issues,
                                    dismissed: false, folderError: folderError, cancelled: wasCancelled)
            }
        }
    }

    // MARK: - Editors

    private func loadEditors(refresh: Bool) -> [ExternalEditorEntry] {
        if refresh || cachedDetectedEditors == nil {
            cachedDetectedEditors = ExternalEditors.detectInstalled()
        }
        return ExternalEditors.merge(detected: cachedDetectedEditors ?? [], prefs: catalog.editorPrefs)
    }

    private func postEditorsList(addedId: String? = nil, dismissed: Bool = false) {
        let list = loadEditors(refresh: false)
        var payload: [String: Any] = [
            "platform": "mac",
            "lastEditorId": catalog.editorPrefs.lastEditorId ?? NSNull(),
            "dismissed": dismissed,
            "editors": list.map { e -> [String: Any] in
                ["id": e.id, "name": e.name, "detail": e.detail, "source": e.source,
                 "supportsMultiple": e.supportsMultiple, "installed": e.installed]
            }
        ]
        if let addedId { payload["addedId"] = addedId }
        post("editorsList", payload)
    }

    private func editorResultPayload(ok: Bool, launched: Int, skipped: Int, issues: [Issue],
                                     editorName: String? = nil, lastEditorId: String? = nil,
                                     error: String? = nil) -> [String: Any] {
        var d: [String: Any] = ["ok": ok, "launched": launched, "skipped": skipped,
                                "issues": issues.map(issueDict), "lastEditorId": lastEditorId ?? NSNull()]
        if let editorName { d["editorName"] = editorName }
        if let error { d["error"] = error }
        return d
    }

    private func handleEditor(_ action: String, _ message: [String: Any]) throws {
        switch action {
        case "listEditors":
            postEditorsList()
        case "addEditor":
            if choosing { return }
            guard let pickApp else { throw fail("当前环境不支持添加外部程序") }
            choosing = true
            pickApp { [weak self] path in
                guard let self else { return }
                self.choosing = false
                guard !self.closed else { return }
                guard let path, !path.isEmpty else {
                    self.postEditorsList(dismissed: true)
                    return
                }
                do {
                    let full = canonicalPath(path)
                    guard full.lowercased().hasSuffix(".app"), isDirectoryPath(full) else {
                        throw fail("请选择有效的 macOS 应用程序（.app）。")
                    }
                    let list = self.loadEditors(refresh: true)
                    if let existing = list.first(where: {
                        canonicalPath($0.appPath).caseInsensitiveCompare(full) == .orderedSame
                    }) {
                        self.postEditorsList(addedId: existing.id)
                        return
                    }
                    let id = "custom:" + String(uuidHex().prefix(12))
                    var prefs = self.catalog.editorPrefs
                    prefs.custom.append(CustomEditor(id: id, name: ExternalEditors.friendlyName(full), path: full))
                    try self.catalog.saveEditorPrefs(prefs)
                    self.postEditorsList(addedId: id)
                } catch {
                    self.postError(errorText(of: error))
                }
            }
        case "removeEditor":
            let id = message["id"] as? String ?? ""
            var prefs = catalog.editorPrefs
            prefs.custom.removeAll { $0.id == id }
            if prefs.lastEditorId == id { prefs.lastEditorId = nil }
            try catalog.saveEditorPrefs(prefs)
            postEditorsList()
        case "openEditor":
            handleOpenEditor(message)
        default:
            break
        }
    }

    private func handleOpenEditor(_ message: [String: Any]) {
        let editorId = message["editorId"] as? String ?? ""
        let rawItems = message["items"] as? [Any] ?? []
        if rawItems.isEmpty {
            post("editorResult", editorResultPayload(ok: false, launched: 0, skipped: 0, issues: [],
                                                     error: "请先选择照片"))
            return
        }
        var validPaths: [String] = []
        var issues: [Issue] = []
        var seen = Set<String>()
        for raw in rawItems {
            guard let ticket = parseTicket(raw) else { continue }
            if !seen.insert(ticket.id).inserted { continue }
            guard let photo = catalog.photos[ticket.id], photo.version == ticket.version,
                  catalog.active(photo) else {
                issues.append(Issue(path: catalog.photos[ticket.id]?.path ?? ticket.id,
                                    reason: "照片已变化或已移入回收站"))
                continue
            }
            guard pathKind(photo.path).kind == S_IFREG else {
                issues.append(Issue(path: photo.path, reason: "文件离线或不存在"))
                continue
            }
            validPaths.append(photo.path)
        }
        if validPaths.isEmpty {
            post("editorResult", editorResultPayload(ok: false, launched: 0, skipped: issues.count, issues: issues,
                                                     lastEditorId: catalog.editorPrefs.lastEditorId,
                                                     error: "所选照片离线或已变化，请刷新图库后重试"))
            return
        }
        if editorId == "reveal" {
            if validPaths.count == 1 {
                ExternalEditors.reveal(path: validPaths[0], selectFile: true)
            } else {
                let dirs = Set(validPaths.map { dirName($0) })
                if dirs.count == 1, let dir = dirs.first {
                    ExternalEditors.reveal(path: dir, selectFile: false)
                } else {
                    ExternalEditors.reveal(path: validPaths[0], selectFile: true)
                }
            }
            post("editorResult", editorResultPayload(ok: true, launched: validPaths.count, skipped: issues.count,
                                                     issues: issues, editorName: "访达",
                                                     lastEditorId: catalog.editorPrefs.lastEditorId))
            return
        }
        if editorId == "openWith" {
            if validPaths.count > 1 {
                post("editorResult", editorResultPayload(ok: false, launched: 0, skipped: issues.count,
                                                         issues: issues,
                                                         lastEditorId: catalog.editorPrefs.lastEditorId,
                                                         error: "系统「打开方式」仅支持单张照片，请直接选择修图软件或单选照片"))
                return
            }
            do {
                try ExternalEditors.openDefault(filePath: validPaths[0])
                post("editorResult", editorResultPayload(ok: true, launched: 1, skipped: issues.count,
                                                         issues: issues, editorName: "系统打开方式",
                                                         lastEditorId: catalog.editorPrefs.lastEditorId))
            } catch {
                post("editorResult", editorResultPayload(ok: false, launched: 0, skipped: issues.count,
                                                         issues: issues,
                                                         lastEditorId: catalog.editorPrefs.lastEditorId,
                                                         error: errorText(of: error)))
            }
            return
        }
        let editors = loadEditors(refresh: false)
        guard let target = editors.first(where: { $0.id == editorId }), target.installed else {
            post("editorResult", editorResultPayload(ok: false, launched: 0, skipped: issues.count, issues: issues,
                                                     lastEditorId: catalog.editorPrefs.lastEditorId,
                                                     error: "未找到该修图软件，可能已被移动或卸载"))
            return
        }
        do {
            try ExternalEditors.launch(appPath: target.appPath, files: validPaths) { [weak self] error in
                guard let self, !self.closed else { return }
                if let error {
                    self.post("editorResult", self.editorResultPayload(ok: false, launched: 0,
                                                                        skipped: issues.count, issues: issues,
                                                                        editorName: target.name,
                                                                        lastEditorId: self.catalog.editorPrefs.lastEditorId,
                                                                        error: errorText(of: error)))
                    return
                }
                var prefs = self.catalog.editorPrefs
                prefs.lastEditorId = target.id
                try? self.catalog.saveEditorPrefs(prefs)
                self.post("editorResult", self.editorResultPayload(ok: true, launched: validPaths.count,
                                                                    skipped: issues.count, issues: issues,
                                                                    editorName: target.name,
                                                                    lastEditorId: target.id))
            }
        } catch {
            post("editorResult", editorResultPayload(ok: false, launched: 0, skipped: issues.count, issues: issues,
                                                     editorName: target.name,
                                                     lastEditorId: catalog.editorPrefs.lastEditorId,
                                                     error: errorText(of: error)))
        }
    }

    // MARK: - Updates

    private func startUpdateCheck(includePrerelease: Bool = false) {
        if checkingUpdate || downloadingUpdate || closed { return }
        checkingUpdate = true
        updates.check(includePrerelease: includePrerelease) { [weak self] result in
            guard let self else { return }
            self.checkingUpdate = false
            guard !self.closed else { return }
            let latest: Any = result.latest ?? NSNull()
            self.post("updateResult", ["state": result.state, "latest": latest, "canDownload": result.canDownload])
        }
    }

    private func startUpdateDownload() {
        if downloadingUpdate || closed { return }
        downloadingUpdate = true
        updates.download(
            progress: { [weak self] event in
                guard let self, !self.closed else { return }
                self.post("updateDownload", event)
            },
            completion: { [weak self] result in
                guard let self else { return }
                self.downloadingUpdate = false
                guard !self.closed else { return }
                self.post("updateDownload", result)
                if (result["state"] as? String) == "ready" {
                    self.triggerInstallDownloaded()
                }
            }
        )
    }

    private func triggerInstallDownloaded() {
        if recycling {
            post("updateDownload", [
                "state": "ready",
                "message": "新版本已下载并校验完成，请等待回收站操作结束后点击立即安装。",
                "actionLabel": "立即安装"
            ])
            return
        }
        if let file = updates.downloadedFile,
           file.pathExtension.lowercased() == "dmg",
           Updates.canInstallInPlace(bundleURL: Bundle.main.bundleURL) {
            post("updateDownload", [
                "state": "installing",
                "message": "正在安装新版本，完成后将自动重启 Photo Desk…"
            ])
        }
        updates.installDownloadedInPlace { [weak self] willRelaunch, openedFallback, msg, err in
            guard let self, !self.closed else { return }
            if willRelaunch {
                self.post("updateDownload", [
                    "state": "installing",
                    "message": msg ?? "新版本已就绪，正在自动更新并重启…"
                ])
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.15) { [weak self] in
                    self?.requestQuit?()
                }
            } else if openedFallback {
                self.post("updateDownload", [
                    "state": "ready",
                    "message": msg ?? "安装镜像已打开，请将 Photo Desk 拖入「应用程序」完成更新。",
                    "actionLabel": "再次打开安装包"
                ])
            } else {
                self.post("releaseError", err ?? "安装包不可用，请重新下载。")
            }
        }
    }
}
