import Foundation
import CoreGraphics
import ImageIO
import UniformTypeIdentifiers

private var failures: [String] = []

private func check(_ condition: Bool, _ name: String, _ detail: @autoclosure () -> String = "") {
    if condition {
        print("ok - \(name)")
    } else {
        let extra = detail()
        failures.append(name + (extra.isEmpty ? "" : " (\(extra))"))
        print("FAIL - \(name)" + (extra.isEmpty ? "" : " — \(extra)"))
    }
}

private func makeImage(width: Int, height: Int, r: CGFloat, g: CGFloat, b: CGFloat, a: CGFloat = 1) -> CGImage {
    let space = CGColorSpace(name: CGColorSpace.sRGB)!
    let ctx = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
                        space: space, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    ctx.setFillColor(red: r, green: g, blue: b, alpha: a)
    ctx.fill(CGRect(x: 0, y: 0, width: width, height: height))
    return ctx.makeImage()!
}

@discardableResult
private func writeImage(path: String, image: CGImage, format: String = "jpg", props: [CFString: Any] = [:]) -> Bool {
    let type = (format == "png" ? UTType.png.identifier : UTType.jpeg.identifier) as CFString
    guard let dest = CGImageDestinationCreateWithURL(URL(fileURLWithPath: path) as CFURL, type, 1, nil) else {
        return false
    }
    CGImageDestinationAddImage(dest, image, props as CFDictionary)
    return CGImageDestinationFinalize(dest)
}

private func imageSize(of data: Data) -> (Int, Int)? {
    guard let source = CGImageSourceCreateWithData(data as CFData, nil),
          let props = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [String: Any],
          let w = (props[kCGImagePropertyPixelWidth as String] as? NSNumber)?.intValue,
          let h = (props[kCGImagePropertyPixelHeight as String] as? NSNumber)?.intValue else { return nil }
    return (w, h)
}

private func waitUntil(_ timeout: TimeInterval, _ condition: () -> Bool) -> Bool {
    let deadline = Date().addingTimeInterval(timeout)
    while Date() < deadline {
        if condition() { return true }
        RunLoop.main.run(until: Date().addingTimeInterval(0.02))
    }
    return condition()
}

private func testCore() {
    let fm = FileManager.default
    let root = canonicalPath(NSTemporaryDirectory() + "/photodesk-selftest-" + uuidHex())
    defer { try? fm.removeItem(atPath: root) }
    do {
        let home = root + "/home"
        let photosDir = root + "/photos"
        let subDir = photosDir + "/sub"
        let hiddenDir = photosDir + "/.Trash"
        try fm.createDirectory(atPath: subDir, withIntermediateDirectories: true)
        try fm.createDirectory(atPath: hiddenDir, withIntermediateDirectories: true)
        let aPath = photosDir + "/a.jpg"
        let bPath = photosDir + "/b.png"
        let metaPath = photosDir + "/meta.jpg"
        let dPath = subDir + "/d.jpg"
        let textPath = photosDir + "/c.txt"
        let linkPath = photosDir + "/link.jpg"
        let hiddenPath = hiddenDir + "/ignored.jpg"
        let jpegProps: [CFString: Any] = [kCGImageSourceShouldCacheImmediately: true]
        _ = jpegProps
        guard writeImage(path: aPath, image: makeImage(width: 80, height: 60, r: 0.9, g: 0.1, b: 0.1)),
              writeImage(path: bPath, image: makeImage(width: 40, height: 80, r: 0.1, g: 0.2, b: 0.9, a: 0.5), format: "png"),
              writeImage(path: dPath, image: makeImage(width: 64, height: 48, r: 0.1, g: 0.8, b: 0.2)),
              writeImage(path: hiddenPath, image: makeImage(width: 20, height: 20, r: 0.5, g: 0.5, b: 0.5)) else {
            check(false, "generate sample images")
            return
        }
        let metaProps: [CFString: Any] = [
            kCGImagePropertyTIFFDictionary: [kCGImagePropertyTIFFModel: "X-T5"],
            kCGImagePropertyExifDictionary: [
                kCGImagePropertyExifLensMake: "FUJIFILM",
                kCGImagePropertyExifLensModel: "XF 35mm F1.4 R",
                kCGImagePropertyExifDateTimeOriginal: "2026:05:06 07:08:09"
            ],
            kCGImagePropertyGPSDictionary: [
                kCGImagePropertyGPSLatitude: 31.2,
                kCGImagePropertyGPSLatitudeRef: "N",
                kCGImagePropertyGPSLongitude: 121.5,
                kCGImagePropertyGPSLongitudeRef: "E"
            ]
        ]
        check(writeImage(path: metaPath, image: makeImage(width: 80, height: 60, r: 0.3, g: 0.4, b: 0.5), props: metaProps),
              "write meta sample")
        try Data("notes".utf8).write(to: URL(fileURLWithPath: textPath))
        try fm.createSymbolicLink(atPath: linkPath, withDestinationPath: aPath)

        // Scanner
        let catalog = try Catalog(home: home)
        let folder = try catalog.register(folder: Folder(path: photosDir + "/", recursive: true))
        check(folder.path == canonicalPath(photosDir), "register canonical folder")
        let job = ScanJob()
        var progressCalls = 0
        let summary = FolderScanner.scan(root: folder, cacheDir: catalog.cacheDir, job: job) { _ in progressCalls += 1 }
        check(summary.seen.count == 4, "scan sees supported regular files", "\(summary.seen.count)")
        check(summary.unsupported == 1, "scan counts unsupported files", "\(summary.unsupported)")
        check(summary.skipped == 1, "scan skips symlink", "\(summary.skipped)")
        check(!summary.seen.contains(linkPath) && !summary.seen.contains(hiddenPath), "scan ignores symlink and .Trash")
        check(progressCalls >= 1, "scan delivers progress")
        let files = try summary.seen.sorted().map { try Media.readFound(path: $0) }
        let meta = files.first { $0.path == canonicalPath(metaPath) }
        check(meta?.info.width == 80 && meta?.info.height == 60, "metadata dimensions")
        check(meta?.info.camera == "X-T5", "metadata camera", "\(meta?.info.camera ?? "nil")")
        check(meta?.info.lens == "XF 35mm F1.4 R", "metadata lens", "\(meta?.info.lens ?? "nil")")
        check(meta?.info.date == "2026.05.06 07:08:09", "metadata exif date", "\(meta?.info.date ?? "nil")")
        check(meta?.info.fromExif == true, "metadata fromExif")
        check(abs((meta?.info.location?.lat ?? 0) - 31.2) < 0.001 &&
              abs((meta?.info.location?.lon ?? 0) - 121.5) < 0.001, "metadata gps")
        check(meta?.info.metaVersion == 2 && meta?.info.locationChecked == true, "metadata version")

        let merged = try catalog.mergeFound(files)
        check(merged.count == 4 && catalog.photos.count == 4, "catalog merge stores photos")
        let a = catalog.activeByPath(aPath)
        let b = catalog.activeByPath(bPath)
        check(a != nil && b != nil, "catalog indexes active paths")
        guard let photoA = a, let photoB = b else { return }

        // Orientation + previews
        let orientPath = root + "/orient.jpg"
        check(writeImage(path: orientPath, image: makeImage(width: 80, height: 60, r: 0.7, g: 0.2, b: 0.2),
                         props: [kCGImagePropertyOrientation: 6]), "write orientation sample")
        let orientFile = try Media.readFound(path: orientPath)
        check(orientFile.info.orientation == 6 && orientFile.info.width == 60 && orientFile.info.height == 80,
              "orientation swaps dimensions", "\(orientFile.info.width)x\(orientFile.info.height) o=\(orientFile.info.orientation)")
        let oriented = try Media.loadOriented(path: orientPath, maxPixel: 512)
        check(oriented.width == 60 && oriented.height == 80, "oriented decode", "\(oriented.width)x\(oriented.height)")

        let previews = PreviewStore(home: home)
        let jpegPreview = try previews.data(for: photoA, edge: 512)
        check(jpegPreview.count > 100 && jpegPreview[0] == 0xFF && jpegPreview[1] == 0xD8, "jpeg preview bytes")
        let pngPreview = try previews.data(for: photoB, edge: 512)
        check(pngPreview.count > 50 && pngPreview[0] == 0x89 && pngPreview[1] == 0x50, "png preview stays png")
        let cachedFiles = (try? fm.contentsOfDirectory(atPath: catalog.cacheDir)) ?? []
        check(cachedFiles.contains { $0.hasPrefix("pd1.\(photoA.id).\(photoA.version).512.") }, "preview cache file")
        previews.remove(photoA.id)
        check(waitUntil(1.0) { !((try? fm.contentsOfDirectory(atPath: catalog.cacheDir)) ?? [])
            .contains { $0.hasPrefix("pd1.\(photoA.id).") } }, "preview remove deletes cache")
        var removedThrew = false
        do { _ = try previews.data(for: photoA, edge: 512) } catch { removedThrew = true }
        check(removedThrew, "preview removed id rejected")

        // Edits, persistence, tags
        let editedA = try catalog.prepareEdit(ticket: Ticket(id: photoA.id, version: photoA.version),
                                              stars: 4, tags: [" 旅行 ", "旅行", "胶片"],
                                              hasStars: true, hasTags: true)
        check(editedA.tags == ["旅行", "胶片"], "tags normalized", "\(editedA.tags)")
        try catalog.commitEdits([editedA])
        check(catalog.photos[photoA.id]?.stars == 4 && catalog.photos[photoA.id]?.tags == ["旅行", "胶片"],
              "edit persisted in memory")
        let badVersion = (try? catalog.prepareEdit(ticket: Ticket(id: photoA.id, version: "wrong"),
                                                   stars: 2, tags: nil, hasStars: true, hasTags: false)) == nil
        check(badVersion, "edit rejects stale version")
        let emptyTag = (try? TagRules.normalize(["  "])) == nil
        check(emptyTag, "empty tag rejected")
        let longTag = (try? TagRules.normalize([String(repeating: "a", count: 33)])) == nil
        check(longTag, "long tag rejected")
        let manyTags = (try? TagRules.normalize((0..<31).map { "t\($0)" })) == nil
        check(manyTags, "tag count limit")
        let controlTag = (try? TagRules.normalize(["a\u{0001}b"])) == nil
        check(controlTag, "control tag rejected")
        let longGear = (try? GearRules.normalize(String(repeating: "A", count: 81))) == nil
        check(longGear, "long gear name rejected")
        let controlGear = (try? GearRules.normalize("Lens\u{0001}X")) == nil
        check(controlGear, "control char gear name rejected")
        let gearedA = try catalog.prepareEdit(ticket: Ticket(id: photoA.id, version: photoA.version),
                                              stars: nil, tags: nil, hasStars: false, hasTags: false,
                                              hasCamera: true, camera: "  Rolleiflex   3.5E2 ",
                                              hasLens: true, lens: " Planar 75mm f/3.5 ")
        check(gearedA.cameraOverride == "Rolleiflex 3.5E2" && gearedA.lensOverride == "Planar 75mm f/3.5",
              "gear override normalized")
        try catalog.commitEdits([gearedA])

        let reloaded = try Catalog(home: home)
        check(reloaded.photos[photoA.id]?.stars == 4 && reloaded.photos[photoA.id]?.tags == ["旅行", "胶片"] &&
              reloaded.photos[photoA.id]?.cameraOverride == "Rolleiflex 3.5E2" &&
              reloaded.photos[photoA.id]?.lensOverride == "Planar 75mm f/3.5",
              "edit and gear override survive reload")
        let clearedGear = try reloaded.prepareEdit(ticket: Ticket(id: photoA.id, version: photoA.version),
                                                   stars: nil, tags: nil, hasStars: false, hasTags: false,
                                                   hasLens: true, lens: "  ")
        check(clearedGear.lensOverride == "", "blank gear override clears to empty string")
        let restoredGear = try reloaded.prepareEdit(ticket: Ticket(id: photoA.id, version: photoA.version),
                                                    stars: nil, tags: nil, hasStars: false, hasTags: false,
                                                    hasCamera: true, camera: nil, hasLens: true, lens: nil)
        check(restoredGear.cameraOverride == nil && restoredGear.lensOverride == nil, "nil gear override restores EXIF")
        check(reloaded.folders == catalog.folders, "folders survive reload")
        let unchanged = try reloaded.mergeFound(files)
        check(unchanged.isEmpty, "unchanged rescan does not rewrite", "\(unchanged.count)")

        // Fast rescan skips Media.readInfo for unchanged photos
        var fastReads = 0
        var fastPending = 0
        let fastSummary = FolderScanner.scan(
            root: folder,
            cacheDir: reloaded.cacheDir,
            known: reloaded.activePathSnapshot(),
            job: ScanJob(),
            readInfo: { p, s in fastReads += 1; return try Media.readInfo(path: p, stamp: s) }
        ) { chunk in fastPending += chunk.files.count }
        check(fastReads == 0 && fastPending == 0 && fastSummary.seen.count == 4,
              "fast rescan skips unchanged files", "reads=\(fastReads) pending=\(fastPending) seen=\(fastSummary.seen.count)")

        // Missing file handling
        try fm.removeItem(atPath: dPath)
        let secondScan = FolderScanner.scan(root: folder, cacheDir: reloaded.cacheDir, job: ScanJob()) { _ in }
        let missing = try reloaded.markMissing(folder: folder, seen: secondScan.seen)
        check(missing.count == 1 && missing.first?.offline == true, "missing file marked offline")
        guard let offlinePhoto = missing.first else { return }
        let offlineEdit = (try? reloaded.prepareEdit(ticket: Ticket(id: offlinePhoto.id, version: offlinePhoto.version),
                                                     stars: 1, tags: nil, hasStars: true, hasTags: false)) == nil
        check(offlineEdit, "offline photo cannot be edited")
        try reloaded.applyLibraryAndJournal(removeIds: [offlinePhoto.id], updates: [], newJournal: [])

        // Frame export
        let frameSrc = root + "/frame-src"
        let frameOut = root + "/frame-out"
        try fm.createDirectory(atPath: frameSrc, withIntermediateDirectories: true)
        try fm.createDirectory(atPath: frameOut, withIntermediateDirectories: true)
        let srcPath = frameSrc + "/pic.jpg"
        check(writeImage(path: srcPath, image: makeImage(width: 80, height: 60, r: 0.8, g: 0.3, b: 0.2)), "write frame source")
        let sourceBytes = try Data(contentsOf: URL(fileURLWithPath: srcPath))
        let framePhoto = try FrameExport.open(path: srcPath, home: home)
        let fixed = FrameOptions(size: 1080, margin: 6, border: 20, background: "white",
                                 borderAt: "photo", format: "jpg", quality: 95)
        let out1 = try FrameExport.write(photo: framePhoto, directory: frameOut, options: fixed, cancel: { false })
        check(out1 == frameOut + "/pic-相框.jpg", "frame output name", out1)
        if let bytes = fm.contents(atPath: out1), let size = imageSize(of: bytes) {
            check(size.0 == 1080 && size.1 == 1080, "frame fixed canvas dimensions", "\(size)")
        } else {
            check(false, "frame output readable")
        }
        let out2 = try FrameExport.write(photo: framePhoto, directory: frameOut, options: fixed, cancel: { false })
        check(out2 == frameOut + "/pic-相框 (2).jpg", "frame avoids overwrite", out2)
        let original = FrameOptions(size: 0, margin: 10, border: 0, background: "black",
                                    borderAt: "canvas", format: "png", quality: nil)
        let out3 = try FrameExport.write(photo: framePhoto, directory: frameOut, options: original, cancel: { false })
        check(out3.hasSuffix(".png"), "frame png output", out3)
        if let bytes = fm.contents(atPath: out3) {
            check(bytes[0] == 0x89 && bytes[1] == 0x50, "frame png signature")
            if let size = imageSize(of: bytes) {
                check(size.0 == 100 && size.1 == 100, "original canvas math", "\(size)")
            }
        }
        let afterBytes = try Data(contentsOf: URL(fileURLWithPath: srcPath))
        check(afterBytes == sourceBytes, "frame export leaves original untouched")
        let badOptions = FrameOptions(size: 999, margin: 6, border: 0, background: "white",
                                      borderAt: "photo", format: "jpg", quality: 95)
        check((try? FrameExport.write(photo: framePhoto, directory: frameOut, options: badOptions, cancel: { false })) == nil,
              "frame rejects invalid options")
        check((try? FrameExport.destination(root + "/nope", home: home)) == nil, "frame rejects missing destination")
        let readOnlyDir = root + "/readonly"
        try fm.createDirectory(atPath: readOnlyDir, withIntermediateDirectories: true)
        try fm.setAttributes([.posixPermissions: 0o555], ofItemAtPath: readOnlyDir)
        var directoryError = false
        do {
            _ = try FrameExport.write(photo: framePhoto, directory: readOnlyDir, options: fixed, cancel: { false })
        } catch is FrameDirectoryError {
            directoryError = true
        } catch {
            directoryError = false
        }
        try? fm.setAttributes([.posixPermissions: 0o755], ofItemAtPath: readOnlyDir)
        check(directoryError, "frame reports directory errors")
        let cancelImmediately = (try? FrameExport.write(photo: framePhoto, directory: frameOut, options: fixed, cancel: { true })) == nil
        check(cancelImmediately, "frame respects cancel")
        try Data("changed!".utf8).write(to: URL(fileURLWithPath: srcPath))
        check((try? FrameExport.write(photo: framePhoto, directory: frameOut, options: fixed, cancel: { false })) == nil,
              "frame detects changed source")

        // Trash workflow
        let trashHome = root + "/trash-home"
        let trashRootDir = root + "/trash-root"
        let trashSub = trashRootDir + "/nested"
        try fm.createDirectory(atPath: trashSub, withIntermediateDirectories: true)
        let tPath = trashSub + "/t.jpg"
        let uPath = trashSub + "/u.jpg"
        check(writeImage(path: tPath, image: makeImage(width: 50, height: 40, r: 0.2, g: 0.5, b: 0.8)), "write trash sample")
        check(writeImage(path: uPath, image: makeImage(width: 40, height: 50, r: 0.8, g: 0.5, b: 0.2)), "write trash sample 2")
        let trashCatalog = try Catalog(home: trashHome)
        let trashFolder = try trashCatalog.register(folder: Folder(path: trashRootDir, recursive: true))
        let trashFiles = [try Media.readFound(path: canonicalPath(tPath)), try Media.readFound(path: canonicalPath(uPath))]
        _ = try trashCatalog.mergeFound(trashFiles)
        guard let tp = trashCatalog.activeByPath(canonicalPath(tPath)) else {
            check(false, "trash sample indexed")
            return
        }
        let batch = TrashOps.newBatch()
        let plan = try TrashOps.planRecycle(tp, folders: trashCatalog.folders, batch: batch)
        let op = PendingOp(op: uuidHex(), action: "trash", before: tp, after: plan.after)
        try trashCatalog.transaction { trashCatalog.journal.append(op) }
        try trashCatalog.applyLibraryAndJournal(removeIds: [], updates: [], newJournal: trashCatalog.journal)
        let reservedDuring = trashCatalog.isReserved(plan.before.path)
        check(reservedDuring, "pending op reserves path")
        try TrashOps.execute(plan)
        try trashCatalog.applyLibraryAndJournal(removeIds: [], updates: [plan.after!], newJournal: [])
        let trashed = trashCatalog.photos[tp.id]!
        check(trashed.trashed && !fm.fileExists(atPath: tPath), "recycle moved original")
        check(fm.fileExists(atPath: trashed.trashPath ?? ""), "trash file exists at destination")
        check(TrashOps.binStatus(trashed) == "ok", "trash status ok")
        let warnings = TrashOps.writeManifests([trashed])
        check(warnings.isEmpty, "manifest written", "\(warnings.map { $0.reason })")
        let batchDir = trashFolder.path + "/.photodesk-trash/" + batch
        if let manifestData = fm.contents(atPath: batchDir + "/manifest.json"),
           let index = try? JSONDecoder().decode(ManifestIndex.self, from: manifestData) {
            check(index.batch == batch && index.items.count == 1 && index.items[0].id == tp.id, "manifest contents")
        } else {
            check(false, "manifest readable")
        }
        let restoredPlan = try TrashOps.planRestore(trashed)
        try TrashOps.execute(restoredPlan)
        try trashCatalog.applyLibraryAndJournal(removeIds: [], updates: [restoredPlan.after!], newJournal: [])
        check(fm.fileExists(atPath: tPath) && !fm.fileExists(atPath: trashed.trashPath ?? ""), "restore moved back")
        check(!fm.fileExists(atPath: batchDir), "restore cleans empty batch and manifest")
        let restored = trashCatalog.photos[tp.id]!
        check(!restored.trashed && TrashOps.binStatus(restored) == "unverified", "restore clears trash state")
        // recycle + purge
        let batch2 = TrashOps.newBatch()
        let plan2 = try TrashOps.planRecycle(restored, folders: trashCatalog.folders, batch: batch2)
        try TrashOps.execute(plan2)
        try trashCatalog.applyLibraryAndJournal(removeIds: [], updates: [plan2.after!], newJournal: [])
        let trashed2 = trashCatalog.photos[tp.id]!
        _ = TrashOps.writeManifests([trashed2])
        let purgePlan = try TrashOps.planPurge(trashed2)
        try TrashOps.execute(purgePlan)
        try trashCatalog.applyLibraryAndJournal(removeIds: [tp.id], updates: [], newJournal: [])
        check(!fm.fileExists(atPath: trashed2.trashPath ?? ""), "purge deletes file")
        check(trashCatalog.photos[tp.id] == nil, "purge removes catalog record")
        check(!fm.fileExists(atPath: trashFolder.path + "/.photodesk-trash/" + batch2), "purge cleans batch dir")

        // Untouched sibling remains original
        let uBytes = try Data(contentsOf: URL(fileURLWithPath: uPath))
        check(uBytes.count > 100, "sibling file untouched")

        // Pending reconciliation probes
        let probeBase = try Media.readFound(path: canonicalPath(uPath))
        let probePhoto = Photo(id: "probe", path: probeBase.path, stamp: probeBase.stamp, info: probeBase.info, version: "v")
        let pBatch = TrashOps.newBatch()
        let pPlan = try TrashOps.planRecycle(probePhoto, folders: trashCatalog.folders, batch: pBatch)
        try TrashOps.execute(pPlan)
        let movedOp = PendingOp(op: "op1", action: "trash", before: probePhoto, after: pPlan.after)
        let probeMoved = Engine.probePending(movedOp)
        check(probeMoved.kind == "trashed" && !probeMoved.uncertain, "probe pending trash success", probeMoved.kind)
        let unsavedSource = trashRootDir + "/unsaved.jpg"
        check(writeImage(path: unsavedSource, image: makeImage(width: 30, height: 30, r: 0.5, g: 0.1, b: 0.1)), "write probe source")
        let unsavedFile = try Media.readFound(path: unsavedSource)
        let unsavedPhoto = Photo(id: "probe2", path: unsavedFile.path, stamp: unsavedFile.stamp, info: unsavedFile.info, version: "v")
        let unsavedPlan = try TrashOps.planRecycle(unsavedPhoto, folders: trashCatalog.folders, batch: TrashOps.newBatch())
        let probeCancel = Engine.probePending(PendingOp(op: "op2", action: "trash", before: unsavedPhoto, after: unsavedPlan.after))
        check(probeCancel.kind == "cancelled", "probe pending trash cancelled", probeCancel.kind)
        try? fm.removeItem(atPath: pPlan.after!.trashPath!)
        TrashOps.cleanup(pPlan.after!)

        // Update version parsing, URL allowlist and SHA-256 verification
        let avail = Updates.parse(status: 302, location: "https://github.com/rayyu999/photo-desk/releases/tag/v0.15.0", current: "0.14.0")
        check(avail.result.state == "available" && avail.result.latest == "0.15.0" && avail.result.canDownload && avail.tag == "v0.15.0" && avail.page?.hasSuffix("/v0.15.0") == true,
              "update available")
        let current = Updates.parse(status: 301, location: "https://github.com/rayyu999/photo-desk/releases/tag/v0.14.0", current: "0.14.0")
        check(current.result.state == "current" && !current.result.canDownload && current.tag == nil, "update current")
        let ahead = Updates.parse(status: 302, location: "https://github.com/rayyu999/photo-desk/releases/tag/0.13.9", current: "0.14.0")
        check(ahead.result.state == "ahead" && !ahead.result.canDownload, "update ahead")
        let invalid = Updates.parse(status: 302, location: "https://github.com/rayyu999/photo-desk/releases/tag/nightly", current: "0.14.0")
        check(invalid.result.state == "invalid", "update invalid tag")
        let unavailable = Updates.parse(status: 200, location: nil, current: "0.14.0")
        check(unavailable.result.state == "unavailable", "update unavailable")
        let preStable = Updates.parse(status: 302, location: "https://github.com/rayyu999/photo-desk/releases/tag/v0.19.0-rc2", current: "0.18.1")
        check(preStable.result.state == "invalid", "stable channel rejects prerelease tag")
        check(Updates.compare("0.19.0-rc1", "0.19.0-rc2") < 0, "prerelease order")
        check(Updates.compare("0.19.0-rc10", "0.19.0-rc2") > 0, "prerelease numeric order")
        check(Updates.compare("0.19.0-rc2", "0.19.0") < 0, "prerelease below stable")
        check(Updates.compare("0.19.0", "0.19.0-rc2") > 0, "stable above prerelease")
        check(Updates.compare("0.19.0-rc2", "0.18.1") > 0, "prerelease above older stable")
        let releasesJSON = """
        [
          {"tag_name":"v0.19.0-rc1","draft":false,"prerelease":true,"assets":[{"name":"PhotoDesk-macOS-arm64.dmg"}]},
          {"tag_name":"v0.19.0-rc2","draft":false,"prerelease":true,"assets":[{"name":"PhotoDesk-macOS-arm64.zip"}]},
          {"tag_name":"v0.19.0-rc3","draft":true,"prerelease":true,"assets":[{"name":"PhotoDesk-macOS-arm64.dmg"}]},
          {"tag_name":"v0.19.1-rc1","draft":false,"prerelease":true,"assets":[{"name":"Other.dmg"}]},
          {"tag_name":"v0.18.1","draft":false,"prerelease":false,"assets":[{"name":"PhotoDesk-macOS-arm64.dmg"}]}
        ]
        """.data(using: .utf8)!
        let preList = Updates.parseReleases(data: releasesJSON, current: "0.18.1")
        check(preList.result.state == "available" && preList.result.latest == "0.19.0-rc2" && preList.result.canDownload &&
              preList.page?.hasSuffix("/v0.19.0-rc2") == true, "prerelease list picks highest with asset")
        let preCurrent = Updates.parseReleases(data: releasesJSON, current: "0.19.0-rc2")
        check(preCurrent.result.state == "current" && !preCurrent.result.canDownload && preCurrent.tag == nil, "prerelease current")
        check(Updates.parseReleases(data: Data("{}".utf8), current: "0.18.1").result.state == "invalid", "reject malformed release list")
        check(Updates.isAllowedDownloadURL(URL(string: "https://github.com/rayyu999/photo-desk/releases/download/v0.15.0/PhotoDesk-macOS-arm64.dmg")), "allow github.com https")
        check(Updates.isAllowedDownloadURL(URL(string: "https://objects.githubusercontent.com/file")), "allow objects.githubusercontent.com")
        check(Updates.isAllowedDownloadURL(URL(string: "https://release-assets.githubusercontent.com/file")), "allow release-assets.githubusercontent.com")
        check(!Updates.isAllowedDownloadURL(URL(string: "http://github.com/rayyu999/photo-desk")), "reject http github")
        check(!Updates.isAllowedDownloadURL(URL(string: "https://githubusercontent.com/file")), "reject bare githubusercontent")
        check(!Updates.isAllowedDownloadURL(URL(string: "https://evil.example/file")), "reject untrusted host")
        let sumsText = """
        f7756a3fe2cbbc3d96fa04e431c1a4e3ed1cb64cd640a1364ff34d70a87fbbab  PhotoDesk-Windows-x64.exe
        f058027c7d88df1c3e30d8a0efb13b816d9e103a196b994110ff2ed83c706830 *dist/PhotoDesk-macOS-arm64.dmg
        """
        check(Updates.parseSha256(sumsText, asset: "PhotoDesk-macOS-arm64.dmg") == "f058027c7d88df1c3e30d8a0efb13b816d9e103a196b994110ff2ed83c706830", "parse sha256 match")
        check(Updates.parseSha256(sumsText, asset: "Missing.dmg") == nil, "parse sha256 missing")
        let fakeApp = URL(fileURLWithPath: root + "/FakeApp.app")
        try fm.createDirectory(at: fakeApp, withIntermediateDirectories: true)
        check(Updates.canInstallInPlace(bundleURL: fakeApp), "writable .app allows in-place update")
        check(!Updates.canInstallInPlace(bundleURL: URL(fileURLWithPath: "/Volumes/Photo Desk/PhotoDesk.app")), "rejects /Volumes in-place update")
        check(!Updates.canInstallInPlace(bundleURL: URL(fileURLWithPath: "/private/var/folders/x/AppTranslocation/abc/d/PhotoDesk.app")), "rejects AppTranslocation in-place update")
        let samplePlist = """
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0"><dict><key>system-entities</key><array>
          <dict><key>content-hint</key><string>GUID_partition_scheme</string></dict>
          <dict><key>mount-point</key><string>/Volumes/Photo Desk 1</string></dict>
        </array></dict></plist>
        """.data(using: .utf8)!
        check(Updates.findMountPoint(inPlistData: samplePlist) == "/Volumes/Photo Desk 1", "parse hdiutil mount-point plist")
    } catch {
        check(false, "self-test threw", errorText(of: error))
    }
}


private func testEngine() {
    let fm = FileManager.default
    let root = canonicalPath(NSTemporaryDirectory() + "/photodesk-engine-test-" + uuidHex())
    defer { try? fm.removeItem(atPath: root) }
    do {
        let home = root + "/home"
        let photosDir = root + "/photos"
        let subDir = photosDir + "/sub"
        let frameOut = root + "/frame-out"
        try fm.createDirectory(atPath: subDir, withIntermediateDirectories: true)
        try fm.createDirectory(atPath: frameOut, withIntermediateDirectories: true)
        let aPath = photosDir + "/a.jpg"
        let bPath = subDir + "/b.png"
        let cPath = photosDir + "/c.jpg"
        let textPath = photosDir + "/notes.txt"
        check(writeImage(path: aPath, image: makeImage(width: 80, height: 60, r: 0.9, g: 0.1, b: 0.1)), "engine sample a")
        check(writeImage(path: bPath, image: makeImage(width: 40, height: 60, r: 0.1, g: 0.2, b: 0.9), format: "png"), "engine sample b")
        check(writeImage(path: cPath, image: makeImage(width: 60, height: 60, r: 0.2, g: 0.8, b: 0.2)), "engine sample c")
        try Data("notes".utf8).write(to: URL(fileURLWithPath: textPath))

        let hub = PreviewHub()
        let previews = PreviewStore(home: home)
        let engine = try Engine(home: home, previews: previews, hub: hub)
        var sent: [[String: Any]] = []
        engine.send = { msg in sent.append(msg) }
        var folderPick: String? = photosDir
        var filePick: [String] = []
        var appPick: String? = nil
        engine.pickFolder = { _, completion in completion(folderPick) }
        engine.pickFiles = { completion in completion(filePick) }
        engine.pickApp = { completion in completion(appPick) }

        func typeOf(_ m: [String: Any]) -> String { m["type"] as? String ?? "" }
        func dataOf(_ m: [String: Any]?) -> [String: Any] { (m?["data"] as? [String: Any]) ?? [:] }
        func waitType(_ name: String, from index: Int, timeout: TimeInterval = 6) -> [String: Any]? {
            var found: [String: Any]?
            let ok = waitUntil(timeout) {
                if let m = sent.dropFirst(index).first(where: { typeOf($0) == name }) { found = m; return true }
                return false
            }
            return ok ? found : nil
        }
        func waitAction(_ name: String, from index: Int, timeout: TimeInterval = 6) -> [String: Any]? {
            var found: [String: Any]?
            let ok = waitUntil(timeout) {
                if let m = sent.dropFirst(index).first(where: {
                    ($0["type"] as? String) == "binResult" && (($0["data"] as? [String: Any])?["action"] as? String) == name
                }) { found = m; return true }
                return false
            }
            return ok ? found : nil
        }

        engine.receive(["action": "ready"])
        check(waitType("done", from: 0) != nil, "engine ready completes scan", "\(sent.map { typeOf($0) })")
        check(sent.contains { typeOf($0) == "appVersion" }, "engine posts appVersion")
        check(sent.contains { typeOf($0) == "frameFolders" }, "engine posts frameFolders")

        var mark = sent.count
        engine.receive(["action": "choose"])
        check(waitType("chosen", from: mark) != nil, "engine choose emits chosen")
        mark = sent.count
        engine.receive(["action": "import", "recursive": true])
        let importDone = waitType("done", from: mark)
        check(importDone != nil, "engine import scan completes", "\(sent.dropFirst(mark).map { typeOf($0) })")
        check(engine.catalog.folders.count == 1 && engine.catalog.photos.count == 3, "engine import indexes photos",
              "\(engine.catalog.photos.count)")
        let batchPhotos = sent.dropFirst(mark).filter { typeOf($0) == "batch" }
            .flatMap { (($0["data"] as? [String: Any])?["photos"] as? [[String: Any]]) ?? [] }
        check(batchPhotos.count == 3, "engine batch delivers photos", "\(batchPhotos.count)")
        let scanning = sent.dropFirst(mark).first { typeOf($0) == "scanning" }
        check((dataOf(scanning)["imported"] as? Bool) == true &&
              (dataOf(scanning)["path"] as? String) == canonicalPath(photosDir), "engine scanning payload")

        guard let a = engine.catalog.activeByPath(canonicalPath(aPath)),
              let b = engine.catalog.activeByPath(canonicalPath(bPath)),
              let c = engine.catalog.activeByPath(canonicalPath(cPath)) else {
            check(false, "engine photos active")
            return
        }
        let hubEntry = hub.photo(id: a.id, version: a.version)
        check(hubEntry != nil && !hubEntry!.isFrame, "engine syncs preview hub")
        let previewBytes = try previews.data(for: a, edge: 512)
        check(previewBytes.count > 100, "engine preview decodes")

        // Edits
        mark = sent.count
        engine.receive(["action": "edit", "id": a.id, "version": a.version, "stars": 5, "tags": ["旅行", "胶片"], "editId": 1])
        check(waitType("editResult", from: mark) != nil, "engine single edit result")
        check(engine.catalog.photos[a.id]?.stars == 5 && engine.catalog.photos[a.id]?.tags == ["旅行", "胶片"],
              "engine single edit applied")
        mark = sent.count
        engine.receive(["action": "edit", "id": a.id, "version": "stale", "stars": 1, "editId": 2])
        let staleResult = dataOf(waitType("editResult", from: mark))
        check((staleResult["error"] as? String) != nil && staleResult["photo"] is [String: Any],
              "engine stale edit returns correction", "\(staleResult)")
        mark = sent.count
        engine.receive(["action": "edit", "items": [
            ["id": a.id, "version": a.version, "stars": 3, "tags": []],
            ["id": b.id, "version": b.version, "stars": 2]
        ], "editId": 3])
        check(waitType("editResult", from: mark) != nil, "engine batch edit result")
        check(engine.catalog.photos[a.id]?.stars == 3 && engine.catalog.photos[a.id]?.tags == [], "engine batch edit a")
        check(engine.catalog.photos[b.id]?.stars == 2, "engine batch edit b")

        // Gear edits via Engine
        mark = sent.count
        engine.receive(["action": "edit", "id": a.id, "version": a.version,
                        "camera": "Konica Hexar AF", "lens": "Hexar 35mm F2", "editId": 4])
        check(waitType("editResult", from: mark) != nil, "engine gear edit result")
        let shownA = engine.show(engine.catalog.photos[a.id]!)
        let shownInfo = shownA["info"] as? [String: Any]
        check((shownInfo?["camera"] as? String) == "Konica Hexar AF" &&
              (shownInfo?["lens"] as? String) == "Hexar 35mm F2" &&
              (shownA["cameraOverride"] as? String) == "Konica Hexar AF",
              "engine show applies gear override", "\(shownA)")
        mark = sent.count
        engine.receive(["action": "edit", "items": [
            ["id": a.id, "version": a.version, "camera": NSNull(), "lens": ""],
            ["id": b.id, "version": b.version, "camera": "Minolta TC-1"]
        ], "editId": 5])
        check(waitType("editResult", from: mark) != nil, "engine batch gear edit result")
        let shownAfter = engine.show(engine.catalog.photos[a.id]!)
        check(engine.catalog.photos[a.id]?.cameraOverride == nil &&
              engine.catalog.photos[a.id]?.lensOverride == "" &&
              (shownAfter["info"] as? [String: Any])?["lens"] is NSNull &&
              engine.catalog.photos[b.id]?.cameraOverride == "Minolta TC-1",
              "engine batch gear clear and restore")

        // Frames
        let framePhoto = try FrameExport.open(path: cPath, home: home)
        filePick = [canonicalPath(cPath), canonicalPath(textPath), photosDir + "/missing.jpg"]
        mark = sent.count
        engine.receive(["action": "pickFrames"])
        let pickResult = dataOf(waitType("frameResult", from: mark))
        let addedShows = (pickResult["added"] as? [[String: Any]]) ?? []
        let pickIssues = (pickResult["issues"] as? [[String: Any]]) ?? []
        check(addedShows.count == 1 && pickIssues.count == 2, "engine pickFrames filters invalid",
              "added=\(addedShows.count) issues=\(pickIssues.count)")
        let frameId = addedShows.first?["id"] as? String ?? ""
        let frameVersion = addedShows.first?["version"] as? String ?? ""
        check(hub.photo(id: frameId, version: frameVersion)?.isFrame == true, "engine frame hub entry")
        let frameThumb = try previews.data(for: framePhoto, edge: 192)
        check(frameThumb.count > 50, "engine frame preview decodes")

        folderPick = frameOut
        mark = sent.count
        engine.receive(["action": "exportFrames", "items": [["id": frameId, "version": frameVersion]],
                        "options": ["size": 2048, "margin": 6, "border": 8, "background": "white",
                                    "borderAt": "photo", "format": "jpg", "quality": 92],
                        "chooseFolder": true])
        let exportResult = dataOf(waitType("frameResult", from: mark))
        let saved = (exportResult["saved"] as? [String]) ?? []
        check(saved.count == 1 && fm.fileExists(atPath: saved.first ?? ""), "engine frame export saves file",
              "\(exportResult)")
        check(engine.catalog.frameFolders.last == frameOut, "engine frame export remembers folder")
        let exportTypes = sent.dropFirst(mark).map { typeOf($0) }
        let foldersIndex = exportTypes.lastIndex(of: "frameFolders") ?? -1
        let resultIndex = exportTypes.lastIndex(of: "frameResult") ?? -1
        check(foldersIndex >= 0 && foldersIndex < resultIndex, "engine frameFolders posted before frameResult")

        mark = sent.count
        engine.receive(["action": "frameInfo", "id": frameId, "version": frameVersion])
        let frameInfo = dataOf(waitType("frameInfo", from: mark))
        check((frameInfo["info"] as? [String: Any])?["width"] as? Int == 60, "engine frameInfo payload")
        engine.receive(["action": "removeFrames", "ids": [frameId]])
        check(hub.photo(id: frameId, version: frameVersion) == nil, "engine removeFrames clears hub")

        folderPick = root + "/missing-out"
        mark = sent.count
        engine.receive(["action": "exportFrames", "items": [["id": c.id, "version": c.version]],
                        "options": ["size": 1080, "margin": 6, "border": 0, "background": "black",
                                    "borderAt": "photo", "format": "png"],
                        "chooseFolder": true])
        let folderErr = dataOf(waitType("frameResult", from: mark))
        check((folderErr["folderError"] as? Bool) == true && ((folderErr["issues"] as? [Any])?.count ?? 0) == 1,
              "engine export reports folder error", "\(folderErr)")

        folderPick = frameOut
        mark = sent.count
        engine.receive(["action": "setFrameFolder", "mode": "pick"])
        check((dataOf(waitType("frameResult", from: mark))["dismissed"] as? Bool) == true, "engine setFrameFolder pick")
        check(engine.catalog.frameFolders.pinned == frameOut, "engine frame pinned folder saved")
        mark = sent.count
        engine.receive(["action": "setFrameFolder", "mode": "clear"])
        check((dataOf(waitType("frameResult", from: mark))["dismissed"] as? Bool) == true, "engine setFrameFolder clear")
        check(engine.catalog.frameFolders.pinned == nil && engine.catalog.frameFolders.last == nil, "engine frame folders cleared")

        // Editors
        let appPath = root + "/TestEditor.app"
        try fm.createDirectory(atPath: appPath + "/Contents", withIntermediateDirectories: true)
        let plist: [String: Any] = ["CFBundleDisplayName": "测试修图", "CFBundleName": "TestEditor",
                                    "CFBundleIdentifier": "test.photodesk.editor"]
        let plistData = try PropertyListSerialization.data(fromPropertyList: plist, format: .xml, options: 0)
        try plistData.write(to: URL(fileURLWithPath: appPath + "/Contents/Info.plist"))
        mark = sent.count
        engine.receive(["action": "listEditors"])
        let listResult = dataOf(waitType("editorsList", from: mark))
        check((listResult["platform"] as? String) == "mac" && listResult["editors"] is [Any], "engine editorsList payload")
        appPick = appPath
        mark = sent.count
        engine.receive(["action": "addEditor"])
        let addedList = dataOf(waitType("editorsList", from: mark))
        let addedId = addedList["addedId"] as? String ?? ""
        let editorRows = (addedList["editors"] as? [[String: Any]]) ?? []
        check(!addedId.isEmpty && editorRows.contains { ($0["id"] as? String) == addedId && ($0["name"] as? String) == "测试修图" },
              "engine addEditor adds custom app", "\(addedList)")
        mark = sent.count
        engine.receive(["action": "removeEditor", "id": addedId])
        let removedList = dataOf(waitType("editorsList", from: mark))
        let afterRows = (removedList["editors"] as? [[String: Any]]) ?? []
        check(!afterRows.contains { ($0["id"] as? String) == addedId }, "engine removeEditor removes custom app")
        mark = sent.count
        engine.receive(["action": "openEditor", "editorId": "missing-editor",
                        "items": [["id": a.id, "version": "stale"]]])
        let badEditor = dataOf(waitType("editorResult", from: mark))
        check((badEditor["ok"] as? Bool) == false && (badEditor["error"] as? String) != nil,
              "engine openEditor reports stale items", "\(badEditor)")

        // Bin: recycle -> undo -> recycle -> purge
        mark = sent.count
        engine.receive(["action": "recycle", "items": [["id": a.id, "version": a.version]]])
        let recycle1 = waitAction("recycle", from: mark)
        let recycle1Data = dataOf(recycle1)
        let token = recycle1Data["token"] as? String ?? ""
        check((recycle1Data["count"] as? Int) == 1 && !token.isEmpty, "engine recycle returns undo token", "\(recycle1Data)")
        check(!fm.fileExists(atPath: canonicalPath(aPath)) && engine.catalog.photos[a.id]?.trashed == true,
              "engine recycle moves file and updates catalog")
        let recycleTypes = sent.dropFirst(mark).map { typeOf($0) }
        let libBefore = recycleTypes.lastIndex(of: "library") ?? -1
        let binIdx = recycleTypes.lastIndex(of: "binResult") ?? -1
        check(libBefore >= 0 && libBefore < binIdx, "engine library posted before binResult")
        let hubAfterTrash = hub.photo(id: a.id, version: a.version)
        check(hubAfterTrash?.photo.trashed == true, "engine preview hub follows trash state")
        check(recycle1 != nil, "engine recycle result")
        mark = sent.count
        engine.receive(["action": "undoBatch", "token": token])
        let undoData = dataOf(waitAction("undoBatch", from: mark))
        check((undoData["count"] as? Int) == 1 && fm.fileExists(atPath: canonicalPath(aPath)) &&
              engine.catalog.photos[a.id]?.trashed == false, "engine undoBatch restores photo")
        mark = sent.count
        engine.receive(["action": "recycle", "items": [["id": a.id, "version": a.version]]])
        _ = waitAction("recycle", from: mark)
        let trashedA = engine.catalog.photos[a.id]!
        check(trashedA.trashed, "engine second recycle")
        mark = sent.count
        engine.receive(["action": "purge", "item": ["id": a.id, "version": a.version]])
        let purgeData = dataOf(waitAction("purge", from: mark))
        check((purgeData["count"] as? Int) == 1 && engine.catalog.photos[a.id] == nil &&
              !fm.fileExists(atPath: trashedA.trashPath ?? "-"), "engine purge removes photo")

        // Bin: recycle two + emptyBin + forgetMissing behavior
        mark = sent.count
        engine.receive(["action": "recycle", "items": [["id": b.id, "version": b.version], ["id": c.id, "version": c.version]]])
        let recycle2Data = dataOf(waitAction("recycle", from: mark))
        check((recycle2Data["count"] as? Int) == 2, "engine batch recycle", "\(recycle2Data)")
        check(!fm.fileExists(atPath: canonicalPath(bPath)) && !fm.fileExists(atPath: canonicalPath(cPath)),
              "engine batch recycle moved files")
        // Simulate a missing trash file to check forgetMissing after refresh.
        let trashedB = engine.catalog.photos[b.id]!
        if let bp = trashedB.trashPath { try fm.removeItem(atPath: bp) }
        mark = sent.count
        engine.receive(["action": "refreshBin"])
        _ = waitType("library", from: mark)
        let bShow = (dataOf(sent.dropFirst(mark).first { typeOf($0) == "library" })["photos"] as? [[String: Any]])?
            .first { ($0["id"] as? String) == b.id }
        check((bShow?["binStatus"] as? String) == "missing", "engine refreshBin reports missing", "\(String(describing: bShow?["binStatus"]))")
        mark = sent.count
        engine.receive(["action": "forgetMissing", "item": ["id": b.id, "version": b.version]])
        let forgetData = dataOf(waitAction("forgetMissing", from: mark))
        check((forgetData["count"] as? Int) == 1 && engine.catalog.photos[b.id] == nil, "engine forgetMissing removes record", "\(forgetData)")
        // emptyBin with c + b? only c remains trashed (b forgotten).
        let cTrashed = engine.catalog.photos[c.id]!
        let trashCount = engine.catalog.currentTrashCount()
        mark = sent.count
        engine.receive(["action": "emptyBin", "items": [["id": c.id, "version": c.version]], "keep": []])
        let emptyData = dataOf(waitAction("emptyBin", from: mark))
        check(trashCount == 1 && (emptyData["count"] as? Int) == 1 && engine.catalog.photos[c.id] == nil &&
              !fm.fileExists(atPath: cTrashed.trashPath ?? "-"), "engine emptyBin purges verified file", "\(emptyData)")

        // Detach
        mark = sent.count
        engine.receive(["action": "detach", "path": canonicalPath(photosDir)])
        let detachLib = dataOf(waitType("library", from: mark))
        check((detachLib["folders"] as? [Any])?.isEmpty == true && (detachLib["photos"] as? [Any])?.isEmpty == true,
              "engine detach clears active library view")

        // Error path: commands rejected while refreshing is covered by state; verify stop/update actions do not crash.
        engine.receive(["action": "stop"])
        engine.receive(["action": "stopFrames"])
        engine.shutdown()
    } catch {
        check(false, "engine test threw", errorText(of: error))
    }
}

private func testPhotoMetadata() {
    let fm = FileManager.default
    let root = canonicalPath(NSTemporaryDirectory() + "/photodesk-meta-" + uuidHex())
    defer { try? fm.removeItem(atPath: root) }

    do {
        try fm.createDirectory(atPath: root, withIntermediateDirectories: true)
        // 1. JPEG without existing EXIF -> lossless EXIF write + ImageIO roundtrip + pixel scan preservation
        let bareJpgPath = root + "/bare.jpg"
        check(writeImage(path: bareJpgPath, image: makeImage(width: 120, height: 80, r: 0.3, g: 0.5, b: 0.7)), "meta bare sample")
        let bareBefore = try Data(contentsOf: URL(fileURLWithPath: bareJpgPath))
        let bareSosBefore = bareBefore.range(of: Data([0xFF, 0xDA]))!.lowerBound
        let bareScanBefore = bareBefore.subdata(in: bareSosBefore..<bareBefore.count)

        let patched1 = try PhotoMetadata.patchJpeg(data: bareBefore, hasCamera: true, camera: "FUJIFILM GFX 50R",
                                                   hasLens: true, lens: "Mitakon Speedmaster 65mm F1.4")
        let bareSosAfter = patched1.range(of: Data([0xFF, 0xDA]))!.lowerBound
        let bareScanAfter = patched1.subdata(in: bareSosAfter..<patched1.count)
        check(bareScanBefore == bareScanAfter, "jpeg lossless patch preserves entropy scan bytes verbatim")
        try patched1.write(to: URL(fileURLWithPath: bareJpgPath))
        let stamp1 = fileStamp(bareJpgPath)!
        let info1 = try Media.readInfo(path: bareJpgPath, stamp: stamp1)
        check(info1.camera == "FUJIFILM GFX 50R" && info1.lens == "Mitakon Speedmaster 65mm F1.4",
              "ImageIO reads patched camera & lens from JPEG", "cam=\(String(describing: info1.camera)) lens=\(String(describing: info1.lens))")

        // 2. Patch again preserving DateTimeOriginal, GPS, Orientation, and existing TIFF tags
        let withExifJpg = PhotoMetadata.injectFrameExif(jpeg: bareBefore, camera: "FUJIFILM X-T50",
                                                        lens: "XF16-55mmF2.8 R LM WR II",
                                                        date: "2026.12.27 14:30:00", fromExif: true,
                                                        location: GeoPoint(lat: 31.2304, lon: 121.4737))
        let withExifPath = root + "/rich.jpg"
        try withExifJpg.write(to: URL(fileURLWithPath: withExifPath))
        let richBefore = try Media.readInfo(path: withExifPath, stamp: fileStamp(withExifPath)!)
        check(richBefore.fromExif && richBefore.date == "2026.12.27 14:30:00" && richBefore.location != nil,
              "frame EXIF injection writes date and GPS", "date=\(richBefore.date) loc=\(String(describing: richBefore.location))")

        let repatched = try PhotoMetadata.patchJpeg(data: withExifJpg, hasCamera: false, camera: nil,
                                                    hasLens: true, lens: "GF50mmF3.5 R LM WR")
        try repatched.write(to: URL(fileURLWithPath: withExifPath))
        let richAfter = try Media.readInfo(path: withExifPath, stamp: fileStamp(withExifPath)!)
        check(richAfter.camera == "FUJIFILM X-T50" && richAfter.lens == "GF50mmF3.5 R LM WR" &&
              richAfter.fromExif && richAfter.date == "2026.12.27 14:30:00" && richAfter.location != nil,
              "re-patching lens preserves camera, DateTimeOriginal and GPS",
              "cam=\(String(describing: richAfter.camera)) lens=\(String(describing: richAfter.lens)) date=\(richAfter.date)")

        // Clear lens on JPEG
        let cleared = try PhotoMetadata.patchJpeg(data: repatched, hasCamera: false, camera: nil, hasLens: true, lens: "")
        try cleared.write(to: URL(fileURLWithPath: withExifPath))
        let clearedInfo = try Media.readInfo(path: withExifPath, stamp: fileStamp(withExifPath)!)
        check(clearedInfo.camera == "FUJIFILM X-T50" && clearedInfo.lens == nil,
              "clearing lens removes LensModel while keeping camera", "lens=\(String(describing: clearedInfo.lens))")

        // 3. XMP sidecar non-destructive merge (preserving Lightroom crs:* attributes)
        let lrXmp = """
        <?xpacket begin="\u{FEFF}" id="W5M0MpCehiHzreSzNTczkc9d"?>
        <x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="Adobe XMP Core 7.0">
         <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
          <rdf:Description rdf:about=""
            xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/"
            crs:Exposure2012="+0.50"
            crs:Contrast2012="+15"/>
         </rdf:RDF>
        </x:xmpmeta>
        <?xpacket end="w"?>
        """
        let mergedLr = try PhotoMetadata.mergeXmpData(Data(lrXmp.utf8), hasCamera: true, camera: "FUJIFILM GFX 50R",
                                                      hasLens: true, lens: "Mitakon Speedmaster 65mm F1.4",
                                                      embeddedCamera: nil, embeddedLens: nil)
        check(mergedLr != nil, "merging Lightroom XMP produces data")
        let mergedStr = String(data: mergedLr!, encoding: .utf8) ?? ""
        check(mergedStr.contains("Exposure2012") && mergedStr.contains("+0.50") && mergedStr.contains("Contrast2012"),
              "merging Lightroom XMP preserves crs:* develop settings", mergedStr)
        let parsedXmp = PhotoMetadata.readXmpData(mergedLr!)
        check(parsedXmp.hasCamera && parsedXmp.camera == "FUJIFILM GFX 50R" &&
              parsedXmp.hasLens && parsedXmp.lens == "Mitakon Speedmaster 65mm F1.4",
              "XMP reader parses merged camera and lens", "\(parsedXmp)")

        // 4. Engine end-to-end: JPEG writeFile + PNG(.xmp) writeFile + undo deletes empty Photo Desk XMP + fresh catalog reads both
        let libDir = root + "/lib"
        let home1 = root + "/home1"
        let home2 = root + "/home2"
        try fm.createDirectory(atPath: libDir, withIntermediateDirectories: true)
        let jpgFile = libDir + "/shot1.jpg"
        let pngFile = libDir + "/shot2.png"
        check(writeImage(path: jpgFile, image: makeImage(width: 160, height: 120, r: 0.7, g: 0.4, b: 0.2)), "meta engine jpg")
        check(writeImage(path: pngFile, image: makeImage(width: 160, height: 120, r: 0.2, g: 0.6, b: 0.8), format: "png"), "meta engine png")
        let pngBeforeBytes = try Data(contentsOf: URL(fileURLWithPath: pngFile))

        let hub1 = PreviewHub()
        let previews1 = PreviewStore(home: home1)
        let engine = try Engine(home: home1, previews: previews1, hub: hub1)
        var sent: [[String: Any]] = []
        engine.send = { msg in sent.append(msg) }
        func waitType(_ t: String, from start: Int) -> [String: Any]? {
            var found: [String: Any]?
            let ok = waitUntil(6) {
                if let m = sent.dropFirst(start).first(where: { ($0["type"] as? String) == t }) {
                    found = m["data"] as? [String: Any]
                    return true
                }
                return false
            }
            return ok ? found : nil
        }

        _ = try engine.catalog.register(folder: Folder(path: libDir, recursive: true))
        var mark = sent.count
        engine.receive(["action": "refresh"])
        _ = waitType("done", from: mark)

        let pJpg = engine.catalog.activeByPath(canonicalPath(jpgFile))!
        let pPng = engine.catalog.activeByPath(canonicalPath(pngFile))!

        mark = sent.count
        engine.receive([
            "action": "edit",
            "editId": 101,
            "writeFile": true,
            "items": [
                ["id": pJpg.id, "version": pJpg.version, "camera": "FUJIFILM GFX 50R", "lens": "Mitakon Speedmaster 65mm F1.4"],
                ["id": pPng.id, "version": pPng.version, "camera": "FUJIFILM GFX 50R", "lens": "Mitakon Speedmaster 65mm F1.4"]
            ]
        ])
        let editRes = waitType("editResult", from: mark)
        let fw = editRes?["fileWrite"] as? [String: Any]
        check(editRes?["error"] == nil && (fw?["exif"] as? Int) == 1 && (fw?["xmp"] as? Int) == 1,
              "engine batch writeFile reports 1 exif + 1 xmp", "\(String(describing: editRes))")
        let xmpFile = libDir + "/shot2.xmp"
        check(fm.fileExists(atPath: xmpFile), "non-JPEG writeFile creates .xmp sidecar")
        check((try Data(contentsOf: URL(fileURLWithPath: pngFile))) == pngBeforeBytes, "non-JPEG original bytes remain untouched")

        // Verify a second independent device/catalog immediately reads both updated files!
        let catalog2 = try Catalog(home: home2)
        let folder2 = try catalog2.register(folder: Folder(path: libDir, recursive: true))
        var scanned2: [ScannedFile] = []
        _ = FolderScanner.scan(root: folder2, cacheDir: catalog2.cacheDir, job: ScanJob()) { scanned2.append(contentsOf: $0.files) }
        _ = try catalog2.mergeFound(scanned2)
        let pJpg2 = catalog2.activeByPath(canonicalPath(jpgFile))!
        let pPng2 = catalog2.activeByPath(canonicalPath(pngFile))!
        check(pJpg2.info.camera == "FUJIFILM GFX 50R" && pJpg2.info.lens == "Mitakon Speedmaster 65mm F1.4",
              "fresh catalog reads written JPEG EXIF", "\(pJpg2.info)")
        check(pPng2.info.camera == "FUJIFILM GFX 50R" && pPng2.info.lens == "Mitakon Speedmaster 65mm F1.4",
              "fresh catalog reads written .xmp sidecar", "\(pPng2.info)")

        // Undo clears JPEG EXIF and deletes empty Photo-Desk-owned .xmp
        mark = sent.count
        engine.receive([
            "action": "edit",
            "editId": 102,
            "writeFile": true,
            "items": [
                ["id": pJpg.id, "version": pJpg.version, "camera": "", "lens": ""],
                ["id": pPng.id, "version": pPng.version, "camera": "", "lens": ""]
            ]
        ])
        let undoRes = waitType("editResult", from: mark)
        check(undoRes?["error"] == nil, "undo writeFile succeeds", "\(String(describing: undoRes))")
        check(!fm.fileExists(atPath: xmpFile), "clearing Photo Desk XMP deletes empty sidecar cleanly")

        // FrameExport carries updated camera, lens & film into exported framed JPEG
        let exportDir = root + "/export"
        try fm.createDirectory(atPath: exportDir, withIntermediateDirectories: true)
        var exportPhoto = engine.catalog.photos[pJpg.id]!
        exportPhoto.cameraOverride = "Rolleiflex 3.5E2"
        exportPhoto.lensOverride = "Planar 75mm F3.5"
        exportPhoto.filmOverride = "Kodak Portra 400 (120)"
        let exportedPath = try FrameExport.write(photo: exportPhoto, directory: exportDir,
                                                 options: FrameOptions(size: 1080, margin: 6, border: 0,
                                                                       background: "white", borderAt: "photo",
                                                                       format: "jpg", quality: 92),
                                                 cancel: { false })
        let exportedInfo = try Media.readInfo(path: exportedPath, stamp: fileStamp(exportedPath)!)
        check(exportedInfo.camera == "Rolleiflex 3.5E2" && exportedInfo.lens == "Planar 75mm F3.5" &&
              exportedInfo.film == "Kodak Portra 400 (120)",
              "FrameExport JPEG carries effective camera, lens and film metadata",
              "cam=\(String(describing: exportedInfo.camera)) lens=\(String(describing: exportedInfo.lens)) film=\(String(describing: exportedInfo.film))")

        // 5. Film stock JPEG XMP + RAW .xmp roundtrip + FilmBorder native rendering
        let filmJpgPath = libDir + "/film-shot.jpg"
        let filmPngPath = libDir + "/film-shot.png"
        check(writeImage(path: filmJpgPath, image: makeImage(width: 180, height: 120, r: 0.5, g: 0.4, b: 0.3)), "film jpg sample")
        check(writeImage(path: filmPngPath, image: makeImage(width: 120, height: 180, r: 0.3, g: 0.5, b: 0.6), format: "png"), "film portrait png sample")
        let filmJpgBytes = try Data(contentsOf: URL(fileURLWithPath: filmJpgPath))
        let filmSosBefore = filmJpgBytes.range(of: Data([0xFF, 0xDA]))!.lowerBound
        let filmPatched = try PhotoMetadata.patchJpeg(data: filmJpgBytes, hasCamera: false, camera: nil,
                                                      hasLens: false, lens: nil, hasFilm: true, film: "Kodak Portra 400")
        let filmSosAfter = filmPatched.range(of: Data([0xFF, 0xDA]))!.lowerBound
        check(filmJpgBytes.subdata(in: filmSosBefore..<filmJpgBytes.count) == filmPatched.subdata(in: filmSosAfter..<filmPatched.count),
              "film-only JPEG XMP write preserves entropy scan verbatim")
        try filmPatched.write(to: URL(fileURLWithPath: filmJpgPath))
        let filmJpgInfo = try Media.readInfo(path: filmJpgPath, stamp: fileStamp(filmJpgPath)!)
        check(filmJpgInfo.film == "Kodak Portra 400", "JPEG XMP film roundtrip", "\(String(describing: filmJpgInfo.film))")

        // Film-only PNG .xmp roundtrip & delete on clear
        let filmPngObj = Photo(id: "fp1", path: canonicalPath(filmPngPath), stamp: fileStamp(filmPngPath)!,
                               info: try Media.readInfo(path: filmPngPath, stamp: fileStamp(filmPngPath)!), version: "1")
        let writtenFilmPng = try PhotoMetadata.writePhotoGear(photo: filmPngObj, hasCamera: false, camera: nil,
                                                              hasLens: false, lens: nil, hasFilm: true, film: "Ilford HP5 Plus 400")
        check(writtenFilmPng.kind == "xmp" && writtenFilmPng.photo.info.film == "Ilford HP5 Plus 400", "PNG film .xmp write")
        let readBackFilmPng = try Media.readInfo(path: filmPngPath, stamp: fileStamp(filmPngPath)!)
        check(readBackFilmPng.film == "Ilford HP5 Plus 400", "PNG film .xmp readback", "\(String(describing: readBackFilmPng.film))")
        _ = try PhotoMetadata.writePhotoGear(photo: writtenFilmPng.photo, hasCamera: false, camera: nil,
                                             hasLens: false, lens: nil, hasFilm: true, film: "")
        check(!fm.fileExists(atPath: libDir + "/film-shot.xmp"), "clearing film deletes empty Photo Desk .xmp")

        // Lightroom keyword roundtrip: existing dc:subject preserved, Film: keyword synced, and LR-stripped custom ns still reads back via dc:subject
        let lrXmpWithKw = Data("""
        <?xpacket begin="\u{FEFF}" id="W5M0MpCehiHzreSzNTczkc9d"?>
        <x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="Adobe XMP Core 7.0">
          <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/">
              <dc:subject><rdf:Bag><rdf:li>Tokyo</rdf:li><rdf:li>Street</rdf:li></rdf:Bag></dc:subject>
            </rdf:Description>
          </rdf:RDF>
        </x:xmpmeta>
        <?xpacket end="w"?>
        """.utf8)
        let mergedLrFilm = try PhotoMetadata.mergeXmpData(lrXmpWithKw, hasCamera: false, camera: nil, hasLens: false, lens: nil,
                                                          hasFilm: true, film: "Kodak Portra 400 (120)",
                                                          embeddedCamera: nil, embeddedLens: nil, allowDelete: true)
        let mergedLrStr = String(data: mergedLrFilm ?? Data(), encoding: .utf8) ?? ""
        check(mergedLrStr.contains("Tokyo") && mergedLrStr.contains("Street") && mergedLrStr.contains("Film:Kodak Portra 400 (120)"),
              "merging film keyword preserves existing Lightroom dc:subject keywords")
        // Replace film keyword cleanly without duplicating
        let replacedLrFilm = try PhotoMetadata.mergeXmpData(mergedLrFilm, hasCamera: false, camera: nil, hasLens: false, lens: nil,
                                                            hasFilm: true, film: "Ilford HP5 Plus 400",
                                                            embeddedCamera: nil, embeddedLens: nil, allowDelete: true)
        let replacedLrStr = String(data: replacedLrFilm ?? Data(), encoding: .utf8) ?? ""
        check(!replacedLrStr.contains("Film:Kodak Portra 400 (120)") && replacedLrStr.contains("Film:Ilford HP5 Plus 400") && replacedLrStr.contains("Tokyo"),
              "updating film replaces old Film: keyword while keeping user keywords")
        // Simulate Lightroom export stripping custom photodesk:Film namespace and leaving only dc:subject
        let lrExportedXmp = Data("""
        <?xpacket begin="\u{FEFF}" id="W5M0MpCehiHzreSzNTczkc9d"?>
        <x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="Adobe XMP Core 7.0">
          <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/">
              <dc:subject><rdf:Bag><rdf:li>Tokyo</rdf:li><rdf:li>Film:Ilford HP5 Plus 400</rdf:li></rdf:Bag></dc:subject>
            </rdf:Description>
          </rdf:RDF>
        </x:xmpmeta>
        <?xpacket end="w"?>
        """.utf8)
        let lrExportedParsed = PhotoMetadata.readXmpData(lrExportedXmp)
        check(lrExportedParsed.hasFilm && lrExportedParsed.film == "Ilford HP5 Plus 400",
              "Lightroom-exported dc:subject Film: keyword read back cleanly", "\(String(describing: lrExportedParsed.film))")
        // Clearing film removes only Film: keyword and keeps user's Tokyo/Street keywords
        let clearedLrFilm = try PhotoMetadata.mergeXmpData(replacedLrFilm, hasCamera: false, camera: nil, hasLens: false, lens: nil,
                                                           hasFilm: true, film: "",
                                                           embeddedCamera: nil, embeddedLens: nil, allowDelete: true)
        let clearedLrStr = String(data: clearedLrFilm ?? Data(), encoding: .utf8) ?? ""
        check(clearedLrFilm != nil && !clearedLrStr.contains("Film:") && clearedLrStr.contains("Tokyo") && clearedLrStr.contains("Street"),
              "clearing film removes only Film: keyword and keeps Lightroom user keywords")

        // 6. Rating (xmp:Rating) & Tags (dc:subject) XMP write, Film: coexistence, scan readback, and FrameExport preservation
        let rtJpgPath = libDir + "/rating-tags.jpg"
        let rtPngPath = libDir + "/rating-tags.png"
        check(writeImage(path: rtJpgPath, image: makeImage(width: 140, height: 100, r: 0.4, g: 0.6, b: 0.5)), "rating-tags jpg sample")
        check(writeImage(path: rtPngPath, image: makeImage(width: 100, height: 140, r: 0.6, g: 0.4, b: 0.5), format: "png"), "rating-tags png sample")
        let rtJpgOrig = try Data(contentsOf: URL(fileURLWithPath: rtJpgPath))
        let rtSosBefore = rtJpgOrig.range(of: Data([0xFF, 0xDA]))!.lowerBound
        let rtJpgPatched = try PhotoMetadata.patchJpeg(data: rtJpgOrig,
                                                       hasCamera: true, camera: "Rolleiflex 3.5E2",
                                                       hasLens: true, lens: "Planar 75mm F3.5",
                                                       hasFilm: true, film: "Kodak Portra 400 (120)",
                                                       hasRating: true, rating: 5,
                                                       hasTags: true, tags: ["扫街", "精选"])
        let rtSosAfter = rtJpgPatched.range(of: Data([0xFF, 0xDA]))!.lowerBound
        check(rtJpgOrig.subdata(in: rtSosBefore..<rtJpgOrig.count) == rtJpgPatched.subdata(in: rtSosAfter..<rtJpgPatched.count),
              "combined EXIF+Film+Rating+Tags JPEG write preserves entropy scan verbatim")
        let rtRead = PhotoMetadata.readJpegXmp(data: rtJpgPatched)
        check(rtRead.hasFilm && rtRead.film == "Kodak Portra 400 (120)" &&
              rtRead.hasRating && rtRead.rating == 5 &&
              rtRead.hasTags && rtRead.tags == ["扫街", "精选"],
              "JPEG XMP reads back film, rating and tags without mixing Film: into tags",
              "film=\(String(describing: rtRead.film)) rating=\(rtRead.rating) tags=\(rtRead.tags)")
        // Updating tags alone must preserve Film: and Rating
        let rtTagsUpdated = try PhotoMetadata.patchJpeg(data: rtJpgPatched, hasCamera: false, camera: nil,
                                                        hasLens: false, lens: nil,
                                                        hasTags: true, tags: ["夜景"])
        let rtRead2 = PhotoMetadata.readJpegXmp(data: rtTagsUpdated)
        check(rtRead2.film == "Kodak Portra 400 (120)" && rtRead2.rating == 5 && rtRead2.tags == ["夜景"],
              "updating tags preserves film and rating in JPEG XMP",
              "film=\(String(describing: rtRead2.film)) rating=\(rtRead2.rating) tags=\(rtRead2.tags)")
        // Updating film alone must preserve tags and rating
        let rtFilmUpdated = try PhotoMetadata.patchJpeg(data: rtTagsUpdated, hasCamera: false, camera: nil,
                                                        hasLens: false, lens: nil,
                                                        hasFilm: true, film: "Ilford HP5 Plus 400")
        let rtRead3 = PhotoMetadata.readJpegXmp(data: rtFilmUpdated)
        check(rtRead3.film == "Ilford HP5 Plus 400" && rtRead3.rating == 5 && rtRead3.tags == ["夜景"],
              "updating film preserves tags and rating in JPEG XMP",
              "film=\(String(describing: rtRead3.film)) rating=\(rtRead3.rating) tags=\(rtRead3.tags)")
        try rtFilmUpdated.write(to: URL(fileURLWithPath: rtJpgPath))

        // PNG sidecar rating + tags write, scan seed in fresh Catalog, and empty sidecar deletion on clear
        let rtPngObj = Photo(id: "rt-png", path: canonicalPath(rtPngPath), stamp: fileStamp(rtPngPath)!,
                             info: try Media.readInfo(path: rtPngPath, stamp: fileStamp(rtPngPath)!), version: "1")
        let rtPngWritten = try PhotoMetadata.writePhotoGear(photo: rtPngObj, hasCamera: false, camera: nil,
                                                            hasLens: false, lens: nil,
                                                            hasStars: true, stars: 4,
                                                            hasTags: true, tags: ["旅行", "人像"])
        check(rtPngWritten.kind == "xmp" && rtPngWritten.photo.stars == 4 && rtPngWritten.photo.tags == ["旅行", "人像"],
              "PNG sidecar writes stars and tags")
        let freshHome = root + "/fresh-xmp-scan"
        let freshCatalog = try Catalog(home: freshHome)
        let freshFolder = try freshCatalog.register(folder: Folder(path: libDir, recursive: false))
        var freshFiles: [ScannedFile] = []
        _ = FolderScanner.scan(root: freshFolder, cacheDir: freshCatalog.cacheDir, job: ScanJob()) { freshFiles.append(contentsOf: $0.files) }
        _ = try freshCatalog.mergeFound(freshFiles)
        let scannedJpg = freshCatalog.activeByPath(canonicalPath(rtJpgPath))
        let scannedPng = freshCatalog.activeByPath(canonicalPath(rtPngPath))
        check(scannedJpg?.stars == 5 && scannedJpg?.tags == ["夜景"] && scannedJpg?.info.film == "Ilford HP5 Plus 400",
              "fresh catalog scan seeds stars, tags and film from JPEG XMP",
              "stars=\(String(describing: scannedJpg?.stars)) tags=\(String(describing: scannedJpg?.tags)) film=\(String(describing: scannedJpg?.info.film))")
        check(scannedPng?.stars == 4 && scannedPng?.tags == ["旅行", "人像"],
              "fresh catalog scan seeds stars and tags from PNG .xmp sidecar",
              "stars=\(String(describing: scannedPng?.stars)) tags=\(String(describing: scannedPng?.tags))")
        // Clearing stars and tags on Photo Desk-owned PNG sidecar deletes empty .xmp
        _ = try PhotoMetadata.writePhotoGear(photo: rtPngWritten.photo, hasCamera: false, camera: nil,
                                             hasLens: false, lens: nil, hasStars: true, stars: 0, hasTags: true, tags: [])
        check(!fm.fileExists(atPath: libDir + "/rating-tags.xmp"), "clearing stars & tags deletes empty Photo Desk .xmp")

        // FrameExport JPEG preserves stars and tags alongside camera/lens/film
        var rtFramePhoto = exportPhoto
        rtFramePhoto.stars = 5
        rtFramePhoto.tags = ["胶片框", "精选"]
        let rtExported = try FrameExport.write(photo: rtFramePhoto, directory: exportDir,
                                               options: FrameOptions(size: 1080, margin: 6, border: 0,
                                                                     background: "white", borderAt: "photo",
                                                                     format: "jpg", quality: 92),
                                               cancel: { false })
        let rtExportXmp = PhotoMetadata.readJpegXmp(path: rtExported)
        check(rtExportXmp.rating == 5 && rtExportXmp.tags == ["胶片框", "精选"] && rtExportXmp.film == "Kodak Portra 400 (120)",
              "FrameExport JPEG preserves rating, tags and film in XMP",
              "rating=\(rtExportXmp.rating) tags=\(rtExportXmp.tags) film=\(String(describing: rtExportXmp.film))")

        // FilmBorder auto-matching & rendering (135 landscape mounted, 135 portrait raw, 120 Hasselblad notch, custom stock)
        let film135Opts = FrameOptions(size: 1080, margin: 6, border: 0, background: "white", borderAt: "photo",
                                       format: "jpg", quality: 92, frameMode: "film", filmStock: "auto",
                                       filmFallback: "kodak-portra-400", filmMount: "mounted", filmNumbers: "auto",
                                       filmStart: 14, filmNotch: false)
        let filmPhoto135 = Photo(id: "fb1", path: canonicalPath(filmJpgPath), stamp: fileStamp(filmJpgPath)!,
                                 info: filmJpgInfo, version: "1")
        let outFilm135 = try FrameExport.write(photo: filmPhoto135, directory: exportDir, options: film135Opts, frameIndex: 0, cancel: { false })
        check(outFilm135.hasSuffix("-胶片.jpg") && fm.fileExists(atPath: outFilm135), "film 135 export filename & output", outFilm135)
        if let bytes = fm.contents(atPath: outFilm135), let sz = imageSize(of: bytes) {
            check(sz.0 == 1080 && sz.1 == 1080, "film 135 mounted square size", "\(sz)")
        }
        let outFilm135Info = try Media.readInfo(path: outFilm135, stamp: fileStamp(outFilm135)!)
        check(outFilm135Info.film == "Kodak Portra 400", "film border export preserves photodesk:Film", "\(String(describing: outFilm135Info.film))")

        // Portrait 135 raw aspect ratio
        let filmRawOpts = FrameOptions(size: 1080, margin: 6, border: 0, background: "white", borderAt: "photo",
                                       format: "png", quality: nil, frameMode: "film", filmStock: "ilford-hp5-400",
                                       filmFallback: "kodak-portra-400", filmMount: "raw", filmNumbers: "auto",
                                       filmStart: 22, filmNotch: false)
        let outFilmPort = try FrameExport.write(photo: filmPngObj, directory: exportDir, options: filmRawOpts, frameIndex: 1, cancel: { false })
        if let bytes = fm.contents(atPath: outFilmPort), let sz = imageSize(of: bytes) {
            check(sz.1 > sz.0 && max(sz.0, sz.1) >= 1070 && max(sz.0, sz.1) <= 1090, "film 135 portrait raw preserves portrait ratio", "\(sz)")
        } else {
            check(false, "film 135 portrait raw readable")
        }

        // 120 auto-match + Hasselblad V-notch
        let film120Opts = FrameOptions(size: 1080, margin: 6, border: 0, background: "black", borderAt: "photo",
                                       format: "jpg", quality: 92, frameMode: "film", filmStock: "auto",
                                       filmFallback: "kodak-portra-400", filmMount: "mounted", filmNumbers: "auto",
                                       filmStart: 7, filmNotch: true)
        let resolved120 = FilmBorder.resolveStock(photo: exportPhoto, options: film120Opts)
        check(resolved120.id == "kodak-portra-400-120", "auto-match resolves 120 stock", resolved120.id)
        let outFilm120 = try FrameExport.write(photo: exportPhoto, directory: exportDir, options: film120Opts, frameIndex: 0, cancel: { false })
        check(fm.fileExists(atPath: outFilm120), "film 120 with Hasselblad notch exported")

        // Custom film stock fallback & format precedence (120 vs 135)
        var mfBareFilm = filmPhoto135
        mfBareFilm.cameraOverride = "Rolleiflex 3.5E2"
        mfBareFilm.filmOverride = "Kodak Portra 400"
        let resolvedMfBare = FilmBorder.resolveStock(photo: mfBareFilm, options: film135Opts)
        check(resolvedMfBare.id == "kodak-portra-400-120", "bare stock name + MF camera prefers 120", resolvedMfBare.id)

        var mfExplicit135 = mfBareFilm
        mfExplicit135.filmOverride = "Kodak Portra 400 (135)"
        let resolvedMfExplicit135 = FilmBorder.resolveStock(photo: mfExplicit135, options: film135Opts)
        check(resolvedMfExplicit135.id == "kodak-portra-400", "explicit (135) overrides MF camera", resolvedMfExplicit135.id)

        var customPhoto = filmPhoto135
        customPhoto.filmOverride = "Lucky C200"
        let resolvedCustom = FilmBorder.resolveStock(photo: customPhoto, options: film135Opts)
        check(resolvedCustom.topBrand == "LUCKY C200" && resolvedCustom.format == "135", "custom film prints user name on 135 rebate", resolvedCustom.topBrand)

        var custom120Photo = filmPhoto135
        custom120Photo.filmOverride = "Lucky SHD 100 (120)"
        let resolvedCustom120 = FilmBorder.resolveStock(photo: custom120Photo, options: film135Opts)
        check(resolvedCustom120.format == "120", "custom film with explicit (120) uses 120 format", resolvedCustom120.format)

        // Film Roll XMP dual-write (photodesk:Roll + dc:subject Roll:), coexistence with Film:/tags, & ContactSheet export
        let rollJpgPath = libDir + "/roll-shot1.jpg"
        let rollPortPath = libDir + "/roll-shot2-port.jpg"
        let rollSqPath = libDir + "/roll-shot3-sq.png"
        check(writeImage(path: rollJpgPath, image: makeImage(width: 180, height: 120, r: 0.25, g: 0.55, b: 0.75)), "roll landscape jpg")
        check(writeImage(path: rollPortPath, image: makeImage(width: 120, height: 180, r: 0.78, g: 0.35, b: 0.22)), "roll portrait jpg")
        check(writeImage(path: rollSqPath, image: makeImage(width: 160, height: 160, r: 0.32, g: 0.65, b: 0.42), format: "png"), "roll square png")
        let rollJpgOrig = try Data(contentsOf: URL(fileURLWithPath: rollJpgPath))
        let rollPatched = try PhotoMetadata.patchJpeg(data: rollJpgOrig,
                                                      hasCamera: true, camera: "Konica Hexar AF",
                                                      hasLens: true, lens: "Konica 35mm F2",
                                                      hasFilm: true, film: "Kodak Portra 400",
                                                      hasRating: true, rating: 4,
                                                      hasTags: true, tags: ["京都", "扫街"],
                                                      hasRoll: true, roll: "2026.10 · 京都秋游")
        let rollRead = PhotoMetadata.readJpegXmp(data: rollPatched)
        check(rollRead.hasRoll && rollRead.roll == "2026.10 · 京都秋游" &&
              rollRead.film == "Kodak Portra 400" && rollRead.rating == 4 &&
              rollRead.tags == ["京都", "扫街"],
              "JPEG XMP roundtrip keeps Roll:, Film:, Rating and normal tags separate",
              "roll=\(String(describing: rollRead.roll)) tags=\(rollRead.tags)")
        // Editing normal tags must preserve photodesk:Roll & Roll:
        let rollAfterTags = try PhotoMetadata.patchJpeg(data: rollPatched, hasCamera: false, camera: nil,
                                                        hasLens: false, lens: nil,
                                                        hasTags: true, tags: ["人文"])
        let rollRead2 = PhotoMetadata.readJpegXmp(data: rollAfterTags)
        check(rollRead2.roll == "2026.10 · 京都秋游" && rollRead2.film == "Kodak Portra 400" && rollRead2.tags == ["人文"],
              "updating tags preserves roll and film in JPEG XMP")
        // Clearing roll removes only Roll: and keeps tags/film
        let rollCleared = try PhotoMetadata.patchJpeg(data: rollAfterTags, hasCamera: false, camera: nil,
                                                      hasLens: false, lens: nil,
                                                      hasRoll: true, roll: "")
        let rollRead3 = PhotoMetadata.readJpegXmp(data: rollCleared)
        check(rollRead3.roll == nil && rollRead3.film == "Kodak Portra 400" && rollRead3.tags == ["人文"],
              "clearing roll preserves film and normal tags")
        try rollPatched.write(to: URL(fileURLWithPath: rollJpgPath))

        // Readback from Lightroom-exported XMP that only kept dc:subject Roll: keyword
        let lrOnlyRoll = """
        <?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?>
        <x:xmpmeta xmlns:x="adobe:ns:meta/">
          <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/">
              <dc:subject><rdf:Bag><rdf:li>街拍</rdf:li><rdf:li>Roll:秋日漫步 01</rdf:li></rdf:Bag></dc:subject>
            </rdf:Description>
          </rdf:RDF>
        </x:xmpmeta>
        <?xpacket end="w"?>
        """.data(using: .utf8)!
        let parsedLrRoll = PhotoMetadata.readXmpData(lrOnlyRoll)
        check(parsedLrRoll.hasRoll && parsedLrRoll.roll == "秋日漫步 01" && parsedLrRoll.tags == ["街拍"],
              "Lightroom dc:subject Roll: keyword fallback works without photodesk namespace")

        // PNG sidecar roll write + fresh catalog scan seed
        let rollSqObj = Photo(id: "roll-sq", path: canonicalPath(rollSqPath), stamp: fileStamp(rollSqPath)!,
                              info: try Media.readInfo(path: rollSqPath, stamp: fileStamp(rollSqPath)!), version: "1")
        let rollSqWritten = try PhotoMetadata.writePhotoGear(photo: rollSqObj,
                                                             hasCamera: true, camera: "Rolleiflex 3.5E2",
                                                             hasLens: true, lens: "Planar 75mm F3.5",
                                                             hasFilm: true, film: "Kodak Portra 400 (120)",
                                                             hasRoll: true, roll: "2026.10 · 120测试卷")
        check(rollSqWritten.kind == "xmp" && rollSqWritten.photo.info.roll == "2026.10 · 120测试卷",
              "PNG sidecar writes roll + gear metadata")
        let rollJpgObj = Photo(id: "roll-1", path: canonicalPath(rollJpgPath), stamp: fileStamp(rollJpgPath)!,
                               info: try Media.readInfo(path: rollJpgPath, stamp: fileStamp(rollJpgPath)!), version: "1")
        let rollPortObj = Photo(id: "roll-2", path: canonicalPath(rollPortPath), stamp: fileStamp(rollPortPath)!,
                                info: try Media.readInfo(path: rollPortPath, stamp: fileStamp(rollPortPath)!), version: "1")
        check(rollJpgObj.info.roll == "2026.10 · 京都秋游", "Media.readInfo reads roll from JPEG XMP")

        // ContactSheet export: 135 black paper, 135 white paper (with portrait rotation), 120 6x6 with A12 notch
        var progressCalls = 0
        let cs135BlackOpts = ContactSheetOptions(title: "2026.10 · 京都秋游", subtitle: "Kodak Portra 400 · Hexar AF",
                                                 filmStock: "auto", filmFallback: "kodak-portra-400",
                                                 paper: "black", columns: 4, width: 2400,
                                                 showHeader: true, showNumbers: true, startNumber: 1,
                                                 notch: false, format: "jpg", quality: 92,
                                                 camera: "Konica Hexar AF", lens: "Konica 35mm F2",
                                                 film: "Kodak Portra 400", roll: "2026.10 · 京都秋游")
        let cs135Black = try ContactSheet.write(photos: [rollJpgObj, rollPortObj], directory: exportDir,
                                                options: cs135BlackOpts,
                                                progress: { _, _ in progressCalls += 1 }, cancel: { false })
        check(progressCalls == 2 && cs135Black.hasSuffix("-全览图.jpg") && fm.fileExists(atPath: cs135Black),
              "ContactSheet 135 black paper exports & reports progress", cs135Black)
        if let bytes = fm.contents(atPath: cs135Black), let sz = imageSize(of: bytes) {
            check(sz.0 == 2400 && sz.1 > 400, "ContactSheet 135 black paper dimensions valid", "\(sz)")
            let csXmp = PhotoMetadata.readJpegXmp(data: bytes)
            check(csXmp.roll == "2026.10 · 京都秋游" && csXmp.film == "Kodak Portra 400",
                  "ContactSheet JPEG carries roll & film XMP metadata")
        }
        var cs135WhiteOpts = cs135BlackOpts
        cs135WhiteOpts.paper = "white"
        cs135WhiteOpts.format = "png"
        cs135WhiteOpts.quality = nil
        let cs135White = try ContactSheet.write(photos: [rollJpgObj, rollPortObj], directory: exportDir,
                                                options: cs135WhiteOpts, progress: { _, _ in }, cancel: { false })
        check(cs135White.hasSuffix("-全览图.png") && fm.fileExists(atPath: cs135White),
              "ContactSheet 135 white paper PNG exports")

        let cs120Opts = ContactSheetOptions(title: "2026.10 · 120测试卷", subtitle: "Rolleiflex 3.5E2 · Portra 400",
                                            filmStock: "auto", filmFallback: "kodak-portra-400",
                                            paper: "black", columns: 3, width: 2400,
                                            showHeader: true, showNumbers: true, startNumber: 1,
                                            notch: true, format: "jpg", quality: 92,
                                            camera: "Rolleiflex 3.5E2", lens: "Planar 75mm F3.5",
                                            film: "Kodak Portra 400 (120)", roll: "2026.10 · 120测试卷")
        let cs120 = try ContactSheet.write(photos: [rollSqWritten.photo], directory: exportDir,
                                           options: cs120Opts, progress: { _, _ in }, cancel: { false })
        check(fm.fileExists(atPath: cs120), "ContactSheet 120 with A12 notch exports")

        engine.shutdown()
    } catch {
        check(false, "photo metadata test threw", errorText(of: error))
    }
}

func runSelfTest() -> Bool {
    failures = []
    testCore()
    testEngine()
    testPhotoMetadata()
    if failures.isEmpty {
        print("SELF-TEST PASSED")
        return true
    }
    print("SELF-TEST FAILED: \(failures.count) failure(s)")
    for failure in failures { print("  - \(failure)") }
    return false
}
