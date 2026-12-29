import Foundation

struct DeskError: Error {
    let message: String
    init(_ message: String) { self.message = message }
}

func fail(_ message: String) -> DeskError { DeskError(message) }
func errorText(of error: Error) -> String { (error as? DeskError)?.message ?? error.localizedDescription }

func canonicalPath(_ path: String) -> String {
    var value = URL(fileURLWithPath: path).standardizedFileURL.path
    while value.count > 1 && value.hasSuffix("/") { value.removeLast() }
    return value
}

func dirName(_ path: String) -> String { (path as NSString).deletingLastPathComponent }
func fileName(_ path: String) -> String { (path as NSString).lastPathComponent }
func extName(_ path: String) -> String { (path as NSString).pathExtension.lowercased() }

let ignoredDirectoryNames: Set<String> = [
    ".photodesk-trash", "$recycle.bin", "@eadir", "#recycle", "#snapshot", "@recycle",
    ".trash", ".trashes", ".spotlight-v100", ".fseventsd", ".temporaryitems",
    ".documentrevisions-v100", ".mobilebackups"
]

func isRawPath(_ path: String) -> Bool {
    [".raf", ".arw", ".nef", ".nrw", ".cr2", ".cr3", ".dng", ".orf", ".rw2", ".pef"].contains(".\(extName(path))")
}

func isSupportedPath(_ path: String) -> Bool {
    [".jpg", ".jpeg", ".png", ".heic", ".heif", ".webp"].contains(".\(extName(path))") || isRawPath(path)
}

func inCache(_ path: String, _ cacheDirectory: String?) -> Bool {
    guard let cache = cacheDirectory else { return false }
    return path == cache || path.hasPrefix(cache == "/" ? "/" : cache + "/")
}

func isExcluded(_ path: String, _ cacheDirectory: String? = nil) -> Bool {
    if inCache(path, cacheDirectory) { return true }
    return path.split(separator: "/").contains { part in
        ignoredDirectoryNames.contains(part.trimmingCharacters(in: CharacterSet(charactersIn: " .")).lowercased()) ||
            ignoredDirectoryNames.contains(part.lowercased())
    }
}

struct Folder: Codable, Equatable {
    var path: String
    var recursive: Bool

    func contains(_ file: String) -> Bool {
        if dirName(file) == path { return true }
        guard recursive else { return false }
        let prefix = path == "/" ? "/" : path + "/"
        return file.hasPrefix(prefix)
    }
}

struct Stamp: Codable, Equatable {
    var identity: String
    var bytes: Int64
    var written: Int64

    func sameFile(_ other: Stamp?) -> Bool {
        guard let other, !identity.isEmpty else { return false }
        return other.identity == identity
    }

    func matches(_ other: Stamp?) -> Bool {
        guard let other else { return false }
        return sameFile(other) && other.bytes == bytes && other.written == written
    }
}

struct GeoPoint: Codable, Equatable {
    var lat: Double
    var lon: Double
}

let metaVersion = 2

struct Details: Codable, Equatable {
    var width: Int
    var height: Int
    var orientation: Int
    var date: String
    var camera: String?
    var lens: String?
    var film: String? = nil
    var roll: String? = nil
    var fromExif: Bool
    var location: GeoPoint?
    var locationChecked: Bool
    var metaVersion: Int
    var xmpStamp: String? = nil
}

struct Photo: Codable, Equatable {
    var id: String
    var path: String
    var stamp: Stamp
    var info: Details
    var version: String
    var stars: Int = 0
    var offline: Bool = false
    var trashed: Bool = false
    var trashRoot: String?
    var trashPath: String?
    var trashBatch: String?
    var trashAt: String?
    var tags: [String] = []
    var cameraOverride: String? = nil
    var lensOverride: String? = nil
    var filmOverride: String? = nil
    var rollOverride: String? = nil

    var readPath: String { trashed ? (trashPath ?? "") : path }
}

struct Issue: Codable {
    var path: String
    var reason: String
}

struct FrameFolders: Codable, Equatable {
    var pinned: String?
    var last: String?
    var preferLast: Bool = false
    var current: String? { preferLast ? last : pinned ?? last }
}

struct CustomEditor: Codable, Equatable {
    var id: String
    var name: String
    var path: String
}

struct EditorPrefs: Codable, Equatable {
    var custom: [CustomEditor] = []
    var lastEditorId: String?
}

struct PendingOp: Codable, Equatable {
    var op: String
    var action: String
    var before: Photo
    var after: Photo?
}

struct PersistedLibrary: Codable {
    var version: Int = 1
    var folders: [Folder] = []
    var photos: [Photo] = []
    var frameFolders: FrameFolders = FrameFolders()
    var editorPrefs: EditorPrefs = EditorPrefs()
    var journal: [PendingOp] = []
}

struct Ticket {
    var id: String
    var version: String
}

struct PhotoEdit {
    var id: String
    var version: String
    var stars: Int?
    var tags: [String]?
    var hasCamera: Bool = false
    var camera: String? = nil
    var hasLens: Bool = false
    var lens: String? = nil
    var hasFilm: Bool = false
    var film: String? = nil
    var hasRoll: Bool = false
    var roll: String? = nil
}

enum GearRules {
    static let maxLength = 80

    static func normalize(_ raw: String?) throws -> String? {
        guard let raw else { return nil }
        let text = raw.components(separatedBy: .whitespacesAndNewlines).filter { !$0.isEmpty }.joined(separator: " ")
        if text.utf16.count > maxLength { throw fail("设备或镜头名称不能超过 \(maxLength) 个字") }
        if text.unicodeScalars.contains(where: { CharacterSet.controlCharacters.contains($0) }) {
            throw fail("设备或镜头名称包含无效字符")
        }
        return text
    }
}

enum TagRules {
    static let maxCount = 30
    static let maxLength = 32

    static func normalize(_ raw: [String]) throws -> [String] {
        var list: [String] = []
        var seen = Set<String>()
        for item in raw {
            if item.unicodeScalars.contains(where: { CharacterSet.controlCharacters.contains($0) }) {
                throw fail("标签包含无效字符")
            }
            let text = item.components(separatedBy: .whitespacesAndNewlines).filter { !$0.isEmpty }.joined(separator: " ")
            if text.isEmpty { throw fail("标签不能为空") }
            if text.utf16.count > maxLength { throw fail("标签不能超过 \(maxLength) 个字") }
            if seen.insert(text.lowercased()).inserted { list.append(text) }
        }
        if list.count > maxCount { throw fail("每张照片最多 \(maxCount) 个标签") }
        return list
    }
}

func uuidHex() -> String { UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased() }

struct FrameOptions {
    var size: Int
    var margin: Int
    var border: Int
    var background: String
    var borderAt: String
    var format: String
    var quality: Int?
    var frameMode: String = "classic"
    var filmStock: String = "auto"
    var filmFallback: String = "kodak-portra-400"
    var filmMount: String = "mounted"
    var filmNumbers: String = "auto"
    var filmStart: Int = 14
    var filmNotch: Bool = false

    var original: Bool { size == 0 }
    var isFilm: Bool { frameMode == "film" }
    var stroke: Int { !isFilm && background == "white" ? border : 0 }

    func canvasSize(longEdge: Int) throws -> Int {
        if !original { return size }
        let framed = Int64(longEdge) + Int64(2 * stroke)
        let denominator = Int64(100 - 2 * margin)
        let gap = (framed * Int64(margin) + denominator / 2) / denominator
        let size = framed + 2 * gap
        if longEdge <= 0 || size > 12247 {
            throw fail("原图画布过大，请减小边距或选择固定尺寸")
        }
        return Int(size)
    }

    func validate() throws {
        guard [0, 1080, 2048, 4096].contains(size), (0...25).contains(margin), (0...80).contains(border),
              quality == nil || (60...100).contains(quality!), ["white", "black"].contains(background),
              ["photo", "canvas"].contains(borderAt), ["jpg", "png"].contains(format),
              ["classic", "film"].contains(frameMode),
              ["mounted", "raw"].contains(filmMount),
              ["auto", "hide"].contains(filmNumbers),
              (0...99).contains(filmStart) else {
            throw fail("无效的相框设置，请重新选择")
        }
        if isFilm {
            guard (filmStock == "auto" || FilmBorder.stock(id: filmStock) != nil),
                  FilmBorder.stock(id: filmFallback) != nil else {
                throw fail("无效的胶片边框型号，请重新选择")
            }
        }
    }
}

struct ContactSheetOptions {
    var title: String = ""
    var subtitle: String = ""
    var filmStock: String = "auto"
    var filmFallback: String = "kodak-portra-400"
    var paper: String = "black"
    var columns: Int = 6
    var width: Int = 3840
    var showHeader: Bool = true
    var showNumbers: Bool = true
    var startNumber: Int = 1
    var notch: Bool = false
    var format: String = "jpg"
    var quality: Int? = 95
    var camera: String? = nil
    var lens: String? = nil
    var film: String? = nil
    var roll: String? = nil

    func validate() throws {
        guard [2400, 3840, 5400].contains(width),
              ["black", "white"].contains(paper),
              (3...6).contains(columns),
              ["jpg", "png"].contains(format),
              quality == nil || (60...100).contains(quality!),
              (0...99).contains(startNumber),
              (filmStock == "auto" || FilmBorder.stock(id: filmStock) != nil),
              FilmBorder.stock(id: filmFallback) != nil else {
            throw fail("无效的全览图设置，请重新选择")
        }
    }
}

struct ScannedFile {
    var path: String
    var stamp: Stamp
    var info: Details
    var xmpRating: Int? = nil
    var xmpTags: [String]? = nil
}

func jsonData(_ object: Any) -> Data {
    (try? JSONSerialization.data(withJSONObject: object, options: [])) ?? Data("{}".utf8)
}

func jsonString(_ object: Any) -> String {
    String(data: jsonData(object), encoding: .utf8) ?? "{}"
}

class ScanJob {
    private let lock = NSLock()
    private var stopped = false
    var cancelled: Bool {
        lock.lock(); defer { lock.unlock() }
        return stopped
    }
    func cancel() {
        lock.lock(); stopped = true; lock.unlock()
    }
}
