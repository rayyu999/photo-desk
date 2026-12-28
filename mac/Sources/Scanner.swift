import Foundation

struct ScanProgress {
    var files: [ScannedFile]
    var seenCount: Int
    var skipped: Int
    var unsupported: Int
}

struct ScanSummary {
    var seen: Set<String>
    var skipped: Int
    var unsupported: Int
    var issues: [Issue]
    var cancelled: Bool
}

enum FolderScanner {
    static func scan(root: Folder, cacheDir: String, known: [String: Photo] = [:], job: ScanJob,
                     readInfo: ((String, Stamp) throws -> Details)? = nil,
                     deliver: (ScanProgress) -> Void) -> ScanSummary {
        let fm = FileManager.default
        var seen = Set<String>()
        var skipped = 0
        var unsupported = 0
        var issues: [Issue] = []
        var pending: [ScannedFile] = []
        var lastFlush = Date()
        var firstFlush = false
        var processed = 0

        func addIssue(_ path: String, _ reason: String) {
            if issues.count < 100 { issues.append(Issue(path: path, reason: reason)) }
        }
        func flush() {
            let files = pending
            pending = []
            processed = 0
            lastFlush = Date()
            firstFlush = true
            deliver(ScanProgress(files: files, seenCount: seen.count, skipped: skipped, unsupported: unsupported))
        }
        func shouldFlush() -> Bool {
            if pending.count >= 24 || (!firstFlush && seen.count >= 12) { return true }
            return processed > 0 && Date().timeIntervalSince(lastFlush) >= 0.1
        }

        var stack = [root.path]
        while let dir = stack.popLast() {
            if job.cancelled { break }
            let entries: [String]
            do {
                entries = try fm.contentsOfDirectory(atPath: dir)
            } catch {
                skipped += 1
                addIssue(dir, error.localizedDescription)
                continue
            }
            let sortedEntries = entries.sorted()
            var xmpByLower: [String: String] = [:]
            for name in sortedEntries where extName(name) == "xmp" {
                xmpByLower[name.lowercased()] = dir == "/" ? "/" + name : dir + "/" + name
            }
            for name in sortedEntries {
                if job.cancelled { break }
                let path = dir == "/" ? "/" + name : dir + "/" + name
                var st = stat()
                if lstat(path, &st) != 0 {
                    skipped += 1
                    addIssue(path, posixReason(errno))
                    processed += 1
                } else {
                    let type = st.st_mode & S_IFMT
                    if type == S_IFLNK {
                        skipped += 1
                        addIssue(path, "已跳过链接或特殊文件")
                        processed += 1
                    } else if type == S_IFDIR {
                        if !root.recursive { continue }
                        let lower = name.lowercased()
                        if ignoredDirectoryNames.contains(lower) || inCache(path, cacheDir) { continue }
                        stack.append(path)
                        continue
                    } else if type != S_IFREG {
                        skipped += 1
                        addIssue(path, "已跳过链接或特殊文件")
                        processed += 1
                    } else if !isSupportedPath(name) {
                        unsupported += 1
                        processed += 1
                    } else if isExcluded(path, cacheDir) {
                        continue
                    } else {
                        let sec = Int64(st.st_mtimespec.tv_sec)
                        let nsec = Int64(st.st_mtimespec.tv_nsec)
                        let stamp = Stamp(identity: "i:\(st.st_dev)-\(st.st_ino)", bytes: Int64(st.st_size),
                                          written: sec * 1_000_000_000 + nsec)
                        let currentXmpStamp: String?
                        if !PhotoMetadata.isJpegPath(name) {
                            let stem = (name as NSString).deletingPathExtension.lowercased()
                            let xmpPath = xmpByLower[stem + ".xmp"] ?? xmpByLower[name.lowercased() + ".xmp"]
                            currentXmpStamp = xmpPath.flatMap { PhotoMetadata.sidecarStamp($0) }
                        } else {
                            currentXmpStamp = nil
                        }
                        if let old = known[path],
                           old.stamp == stamp,
                           old.info.locationChecked,
                           old.info.metaVersion == metaVersion,
                           old.info.xmpStamp == currentXmpStamp {
                            seen.insert(path)
                            if old.offline {
                                pending.append(ScannedFile(path: path, stamp: stamp, info: old.info))
                            }
                        } else {
                            do {
                                if let readInfo {
                                    let info = try readInfo(path, stamp)
                                    seen.insert(path)
                                    pending.append(ScannedFile(path: path, stamp: stamp, info: info))
                                } else {
                                    let scanned = try Media.readScanData(path: path, stamp: stamp)
                                    seen.insert(path)
                                    pending.append(ScannedFile(path: path, stamp: stamp, info: scanned.info,
                                                               xmpRating: scanned.xmpRating, xmpTags: scanned.xmpTags))
                                }
                            } catch {
                                skipped += 1
                                addIssue(path, errorText(of: error))
                            }
                        }
                        processed += 1
                    }
                }
                if shouldFlush() { flush() }
            }
        }
        if !pending.isEmpty || processed > 0 || !firstFlush {
            flush()
        }
        return ScanSummary(seen: seen, skipped: skipped, unsupported: unsupported, issues: issues,
                           cancelled: job.cancelled)
    }
}
