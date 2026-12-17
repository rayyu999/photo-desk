import Foundation
import AppKit

struct ExternalEditorEntry {
    var id: String
    var name: String
    var detail: String
    var source: String
    var appPath: String
    var supportsMultiple: Bool
    var installed: Bool
}

enum ExternalEditors {
    struct KnownSpec {
        var id: String
        var name: String
        var keywords: [String]
        var bundlePrefixes: [String]
    }

    static let known: [KnownSpec] = [
        KnownSpec(id: "detected:lightroom-classic", name: "Adobe Lightroom Classic", keywords: ["lightroom classic"], bundlePrefixes: ["com.adobe.lightroomclassic"]),
        KnownSpec(id: "detected:lightroom", name: "Adobe Lightroom", keywords: ["adobe lightroom"], bundlePrefixes: ["com.adobe.lightroomcc", "com.adobe.lrcc"]),
        KnownSpec(id: "detected:photoshop", name: "Adobe Photoshop", keywords: ["adobe photoshop"], bundlePrefixes: ["com.adobe.photoshop"]),
        KnownSpec(id: "detected:capture-one", name: "Capture One", keywords: ["capture one"], bundlePrefixes: ["com.captureone"]),
        KnownSpec(id: "detected:affinity-photo", name: "Affinity Photo", keywords: ["affinity photo"], bundlePrefixes: ["com.seriflabs.affinityphoto"]),
        KnownSpec(id: "detected:xingtu", name: "醒图", keywords: ["醒图", "xingtu", "hypic"], bundlePrefixes: []),
        KnownSpec(id: "detected:pixelmator-pro", name: "Pixelmator Pro", keywords: ["pixelmator pro"], bundlePrefixes: ["com.pixelmatorteam.pixelmator.x"]),
        KnownSpec(id: "detected:dxo-photolab", name: "DxO PhotoLab", keywords: ["dxo photolab"], bundlePrefixes: ["com.dxo.photolab"]),
        KnownSpec(id: "detected:luminar-neo", name: "Luminar Neo", keywords: ["luminar neo"], bundlePrefixes: ["com.skylum.luminarne"]),
        KnownSpec(id: "detected:darktable", name: "darktable", keywords: ["darktable"], bundlePrefixes: ["org.darktable"]),
        KnownSpec(id: "detected:rawtherapee", name: "RawTherapee", keywords: ["rawtherapee"], bundlePrefixes: []),
        KnownSpec(id: "detected:gimp", name: "GIMP", keywords: ["gimp"], bundlePrefixes: ["org.gimp"])
    ]

    struct AppInfo {
        var path: String
        var name: String
        var bundleId: String
    }

    static func scanApps() -> [AppInfo] {
        let fm = FileManager.default
        let directories = ["/Applications", "/Applications/Utilities", NSHomeDirectory() + "/Applications"]
        var result: [AppInfo] = []
        var seen = Set<String>()
        for directory in directories {
            guard let items = try? fm.contentsOfDirectory(atPath: directory) else { continue }
            for item in items.sorted() where item.hasSuffix(".app") {
                let path = canonicalPath(directory + "/" + item)
                if !seen.insert(path).inserted { continue }
                let bundle = Bundle(path: path)
                let info = bundle?.infoDictionary
                let display = (info?["CFBundleDisplayName"] as? String) ?? (info?["CFBundleName"] as? String) ?? (item as NSString).deletingPathExtension
                let bundleId = bundle?.bundleIdentifier ?? ""
                result.append(AppInfo(path: path, name: display, bundleId: bundleId))
            }
        }
        return result
    }

    static func detectInstalled() -> [ExternalEditorEntry] {
        let apps = scanApps()
        var result: [ExternalEditorEntry] = []
        var seenPaths = Set<String>()
        for spec in known {
            var best: AppInfo?
            for app in apps where !seenPaths.contains(app.path) {
                let haystack = (app.name + " " + fileName(app.path)).lowercased()
                let bundle = app.bundleId.lowercased()
                let matchesKeyword = spec.keywords.contains { haystack.contains($0) }
                let matchesBundle = spec.bundlePrefixes.contains { bundle.hasPrefix($0) }
                guard matchesKeyword || matchesBundle else { continue }
                if spec.id == "detected:lightroom" && haystack.contains("classic") { continue }
                if spec.id == "detected:lightroom-classic" && !haystack.contains("classic") && !matchesBundle { continue }
                if best == nil || app.path > best!.path { best = app }
            }
            if let app = best, seenPaths.insert(app.path).inserted {
                result.append(ExternalEditorEntry(id: spec.id, name: spec.name, detail: fileName(app.path),
                                                  source: "detected", appPath: app.path, supportsMultiple: true, installed: true))
            }
        }
        return result
    }

    static func merge(detected: [ExternalEditorEntry], prefs: EditorPrefs) -> [ExternalEditorEntry] {
        var list: [ExternalEditorEntry] = []
        var seenPaths = Set<String>()
        for item in detected {
            seenPaths.insert(item.appPath)
            list.append(item)
        }
        for custom in prefs.custom {
            let full = canonicalPath(custom.path)
            if full.isEmpty || seenPaths.contains(full) { continue }
            seenPaths.insert(full)
            let exists = isDirectoryPath(full) && full.hasSuffix(".app")
            let name = custom.name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
                ? (fileName(full) as NSString).deletingPathExtension : custom.name.trimmingCharacters(in: .whitespacesAndNewlines)
            list.append(ExternalEditorEntry(id: custom.id, name: name, detail: exists ? fileName(full) : "程序文件不存在",
                                            source: "custom", appPath: full, supportsMultiple: true, installed: exists))
        }
        if let last = prefs.lastEditorId, let index = list.firstIndex(where: { $0.id == last && $0.installed }), index > 0 {
            let item = list.remove(at: index)
            list.insert(item, at: 0)
        }
        return list
    }

    static func friendlyName(_ appPath: String) -> String {
        if let bundle = Bundle(path: appPath) {
            let info = bundle.infoDictionary
            for key in ["CFBundleDisplayName", "CFBundleName"] {
                if let text = (info?[key] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines),
                   !text.isEmpty, text.count <= 64 { return text }
            }
        }
        return (fileName(appPath) as NSString).deletingPathExtension
    }

    static func launch(appPath: String, files: [String], completion: @escaping (Error?) -> Void) throws {
        guard isDirectoryPath(appPath) else {
            throw fail("找不到修图软件程序，请确认已安装或重新添加。")
        }
        let appURL = URL(fileURLWithPath: appPath, isDirectory: true)
        let configuration = NSWorkspace.OpenConfiguration()
        configuration.activates = true
        NSWorkspace.shared.open(files.map { URL(fileURLWithPath: $0) }, withApplicationAt: appURL,
                                configuration: configuration) { _, error in
            DispatchQueue.main.async { completion(error) }
        }
    }

    static func openDefault(filePath: String) throws {
        guard NSWorkspace.shared.open(URL(fileURLWithPath: filePath)) else {
            throw fail("无法用系统默认应用打开照片")
        }
    }

    static func reveal(path: String, selectFile: Bool) {
        let url = URL(fileURLWithPath: path)
        if selectFile {
            NSWorkspace.shared.activateFileViewerSelecting([url])
        } else {
            NSWorkspace.shared.open(url)
        }
    }
}
