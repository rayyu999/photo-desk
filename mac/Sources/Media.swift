import Foundation
import CoreGraphics
import ImageIO
import UniformTypeIdentifiers
import Darwin

struct FrameDirectoryError: Error {
    let message: String
}

func posixReason(_ code: Int32) -> String {
    switch code {
    case EACCES, EPERM: return "没有权限访问文件或目录"
    case EROFS: return "文件系统只读"
    case ENOSPC: return "磁盘空间不足"
    case EXDEV: return "无法跨磁盘移动文件"
    case ENOENT: return "文件或目录不存在"
    case EEXIST: return "目标位置已存在同名文件"
    default: return String(cString: strerror(code))
    }
}

func fileStamp(_ path: String) -> Stamp? {
    var st = stat()
    guard lstat(path, &st) == 0 else { return nil }
    guard (st.st_mode & S_IFMT) == S_IFREG else { return nil }
    let sec = Int64(st.st_mtimespec.tv_sec)
    let nsec = Int64(st.st_mtimespec.tv_nsec)
    return Stamp(identity: "i:\(st.st_dev)-\(st.st_ino)", bytes: Int64(st.st_size),
                 written: sec * 1_000_000_000 + nsec)
}

func pathKind(_ path: String) -> (kind: mode_t, errno: Int32) {
    var st = stat()
    if lstat(path, &st) == 0 { return (st.st_mode & S_IFMT, 0) }
    return (0, errno)
}

func isDirectoryPath(_ path: String) -> Bool {
    let (kind, _) = pathKind(path)
    return kind == S_IFDIR
}

func isSymlinkPath(_ path: String) -> Bool {
    let (kind, _) = pathKind(path)
    return kind == S_IFLNK
}

// Atomic no-replace rename. Returns false when the destination already exists.
func moveExclusive(from: String, to: String) throws -> Bool {
    if renamex_np(from, to, UInt32(RENAME_EXCL)) == 0 { return true }
    let code = errno
    if code == EEXIST { return false }
    throw fail(posixReason(code))
}

func removeFile(at path: String) throws {
    if unlink(path) != 0 { throw fail(posixReason(errno)) }
}

func writeExclusive(_ data: Data, to path: String) throws -> Bool {
    let fd = open(path, O_WRONLY | O_CREAT | O_EXCL, 0o644)
    if fd < 0 {
        let code = errno
        if code == EEXIST { return false }
        throw FrameDirectoryError(message: posixReason(code))
    }
    var offset = 0
    var ok = true
    var code: Int32 = 0
    data.withUnsafeBytes { raw in
        guard let base = raw.bindMemory(to: UInt8.self).baseAddress else { return }
        while offset < data.count {
            let n = write(fd, base + offset, data.count - offset)
            if n < 0 {
                if errno == EINTR { continue }
                code = errno
                ok = false
                break
            }
            offset += n
        }
    }
    if ok && fsync(fd) != 0 { code = errno; ok = false }
    close(fd)
    if !ok {
        unlink(path)
        throw FrameDirectoryError(message: posixReason(code))
    }
    return true
}

func probeFile(_ path: String, expected: Stamp) -> String {
    var st = stat()
    if lstat(path, &st) != 0 {
        let code = errno
        if code == ENOENT || code == ENOTDIR { return "missing" }
        return "offline"
    }
    guard (st.st_mode & S_IFMT) == S_IFREG else { return "changed" }
    let sec = Int64(st.st_mtimespec.tv_sec)
    let nsec = Int64(st.st_mtimespec.tv_nsec)
    let current = Stamp(identity: "i:\(st.st_dev)-\(st.st_ino)", bytes: Int64(st.st_size),
                        written: sec * 1_000_000_000 + nsec)
    return current.matches(expected) ? "ok" : "changed"
}

func readOnly(_ path: String) -> Bool { access(path, W_OK) != 0 }

enum Media {
    static func cleanMeta(_ raw: String?) -> String? {
        guard let raw else { return nil }
        let text = raw.replacingOccurrences(of: "\0", with: " ")
            .components(separatedBy: .whitespacesAndNewlines).filter { !$0.isEmpty }.joined(separator: " ")
        if text.isEmpty { return nil }
        if text.trimmingCharacters(in: CharacterSet(charactersIn: "-")).isEmpty { return nil }
        if text.caseInsensitiveCompare("unknown") == .orderedSame || text.caseInsensitiveCompare("n/a") == .orderedSame { return nil }
        return text
    }

    static func combineLens(make: String?, model: String?) -> String? {
        guard let model else { return nil }
        guard let make, !model.localizedCaseInsensitiveContains(make) else { return model }
        let prefixes = ["FE ", "E ", "XF", "XC", "GF", "RF", "EF", "NIKKOR", "LUMIX", "LEICA", "iPhone", "Pixel", "ZEISS", "SIGMA", "TAMRON", "VILTROX"]
        if prefixes.contains(where: { model.lowercased().hasPrefix($0.lowercased()) }) { return model }
        return make + " " + model
    }

    static func number(_ value: Any?) -> Double? {
        (value as? NSNumber)?.doubleValue
    }

    static func text(_ value: Any?) -> String? {
        if let string = value as? String { return string }
        if let number = value as? NSNumber { return number.stringValue }
        return nil
    }

    static func formatDate(_ date: Date) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.calendar = Calendar(identifier: .gregorian)
        formatter.timeZone = .current
        formatter.dateFormat = "yyyy.MM.dd HH:mm:ss"
        return formatter.string(from: date)
    }

    static func parseExifDate(_ raw: String?) -> Date? {
        guard let raw else { return nil }
        let text = raw.replacingOccurrences(of: "\0", with: "").trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return nil }
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.calendar = Calendar(identifier: .gregorian)
        formatter.timeZone = .current
        formatter.dateFormat = "yyyy:MM:dd HH:mm:ss"
        return formatter.date(from: text)
    }

    static func readEmbeddedGear(path: String) throws -> (camera: String?, lens: String?) {
        let url = URL(fileURLWithPath: path)
        guard let source = CGImageSourceCreateWithURL(url as CFURL, [kCGImageSourceShouldCache: false] as CFDictionary),
              CGImageSourceGetCount(source) >= 1,
              let props = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [String: Any] else {
            return (nil, nil)
        }
        let tiff = props[kCGImagePropertyTIFFDictionary as String] as? [String: Any]
        let exif = props[kCGImagePropertyExifDictionary as String] as? [String: Any]
        let camera = cleanMeta(text(tiff?[kCGImagePropertyTIFFModel as String]))
        let lens = combineLens(make: cleanMeta(text(exif?[kCGImagePropertyExifLensMake as String])),
                               model: cleanMeta(text(exif?[kCGImagePropertyExifLensModel as String])))
        return (camera, lens)
    }

    static func readInfo(path: String, stamp: Stamp, sidecarPath: String? = nil) throws -> Details {
        try readScanData(path: path, stamp: stamp, sidecarPath: sidecarPath).info
    }

    static func readScanData(path: String, stamp: Stamp, sidecarPath: String? = nil) throws -> (info: Details, xmpRating: Int?, xmpTags: [String]?) {
        let url = URL(fileURLWithPath: path)
        guard let source = CGImageSourceCreateWithURL(url as CFURL, [kCGImageSourceShouldCache: false] as CFDictionary),
              CGImageSourceGetCount(source) >= 1,
              let props = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [String: Any] else {
            throw fail("无法读取图片")
        }
        var width = Int(number(props[kCGImagePropertyPixelWidth as String]) ?? 0)
        var height = Int(number(props[kCGImagePropertyPixelHeight as String]) ?? 0)
        if width <= 0 || height <= 0 || Int64(width) * Int64(height) > 150_000_000 {
            throw fail("无效尺寸或图片过大")
        }
        var orientation = Int(number(props[kCGImagePropertyOrientation as String]) ?? 1)
        if !(1...8).contains(orientation) { orientation = 1 }
        let tiff = props[kCGImagePropertyTIFFDictionary as String] as? [String: Any]
        let exif = props[kCGImagePropertyExifDictionary as String] as? [String: Any]
        let gps = props[kCGImagePropertyGPSDictionary as String] as? [String: Any]
        var camera = cleanMeta(text(tiff?[kCGImagePropertyTIFFModel as String]))
        var lens = combineLens(make: cleanMeta(text(exif?[kCGImagePropertyExifLensMake as String])),
                               model: cleanMeta(text(exif?[kCGImagePropertyExifLensModel as String])))
        var film: String? = nil
        var roll: String? = nil
        var xmpStamp: String? = nil
        var xmpRating: Int? = nil
        var xmpTags: [String]? = nil
        if PhotoMetadata.isJpegPath(path) {
            let xmp = PhotoMetadata.readJpegXmp(path: path)
            if xmp.hasFilm { film = xmp.film }
            if xmp.hasRoll { roll = xmp.roll }
            if xmp.hasRating { xmpRating = xmp.rating }
            if xmp.hasTags { xmpTags = xmp.tags }
        } else {
            let xmpPath = sidecarPath ?? PhotoMetadata.findSidecar(for: path)
            if let xmpPath, let st = PhotoMetadata.sidecarStamp(xmpPath) {
                xmpStamp = st
                if let xmp = PhotoMetadata.readSidecar(at: xmpPath) {
                    if xmp.hasCamera { camera = xmp.camera }
                    if xmp.hasLens { lens = xmp.lens }
                    if xmp.hasFilm { film = xmp.film }
                    if xmp.hasRoll { roll = xmp.roll }
                    if xmp.hasRating { xmpRating = xmp.rating }
                    if xmp.hasTags { xmpTags = xmp.tags }
                }
            }
        }
        let candidates: [String?] = [
            text(exif?[kCGImagePropertyExifDateTimeOriginal as String]),
            text(exif?[kCGImagePropertyExifDateTimeDigitized as String]),
            text(tiff?[kCGImagePropertyTIFFDateTime as String])
        ]
        var taken: Date?
        for candidate in candidates {
            if let parsed = parseExifDate(candidate) { taken = parsed; break }
        }
        let fromExif = taken != nil
        let date = taken ?? Date(timeIntervalSince1970: Double(stamp.written) / 1_000_000_000)
        var location: GeoPoint?
        if let gps,
           let rawLat = number(gps[kCGImagePropertyGPSLatitude as String]),
           let rawLon = number(gps[kCGImagePropertyGPSLongitude as String]) {
            let latRef = text(gps[kCGImagePropertyGPSLatitudeRef as String])?.uppercased()
            let lonRef = text(gps[kCGImagePropertyGPSLongitudeRef as String])?.uppercased()
            var lat = rawLat
            var lon = rawLon
            if latRef == "S" { lat = -abs(lat) } else if latRef == "N" { lat = abs(lat) }
            if lonRef == "W" { lon = -abs(lon) } else if lonRef == "E" { lon = abs(lon) }
            if abs(lat) <= 90 && abs(lon) <= 180 && !(lat == 0 && lon == 0) {
                location = GeoPoint(lat: lat, lon: lon)
            }
        }
        if orientation >= 5 { swap(&width, &height) }
        let details = Details(width: width, height: height, orientation: orientation, date: formatDate(date),
                              camera: camera, lens: lens, film: film, roll: roll, fromExif: fromExif, location: location,
                              locationChecked: true, metaVersion: metaVersion, xmpStamp: xmpStamp)
        return (details, xmpRating, xmpTags)
    }

    static func loadOriented(path: String, maxPixel: Int) throws -> CGImage {
        let url = URL(fileURLWithPath: path)
        guard let source = CGImageSourceCreateWithURL(url as CFURL, [kCGImageSourceShouldCache: false] as CFDictionary) else {
            throw fail("无法读取照片")
        }
        let options: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceThumbnailMaxPixelSize: max(1, maxPixel),
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceShouldCacheImmediately: true
        ]
        guard let image = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary) else {
            throw fail("无法解码照片")
        }
        return image
    }

    static func encode(_ image: CGImage, format: String, quality: Double) throws -> Data {
        let data = NSMutableData()
        let type = (format == "png" ? UTType.png.identifier : UTType.jpeg.identifier) as CFString
        guard let destination = CGImageDestinationCreateWithData(data, type, 1, nil) else {
            throw fail("无法编码图片")
        }
        var props: [CFString: Any] = [:]
        if format != "png" { props[kCGImageDestinationLossyCompressionQuality] = quality }
        CGImageDestinationAddImage(destination, image, props as CFDictionary)
        guard CGImageDestinationFinalize(destination) else { throw fail("无法编码图片") }
        return data as Data
    }

    static func previewFormat(for photo: Photo) -> String {
        extName(photo.path) == "png" ? "png" : "jpg"
    }

    static func decodePreview(photo: Photo, edge: Int) throws -> Data {
        let path = photo.readPath
        guard let stamp = fileStamp(path), stamp.matches(photo.stamp) else {
            throw fail("照片已变化或离线")
        }
        let image = try loadOriented(path: path, maxPixel: edge)
        let format = previewFormat(for: photo)
        return try encode(image, format: format, quality: edge > 512 ? 0.94 : 0.86)
    }

    static func readFound(path: String) throws -> ScannedFile {
        guard isSupportedPath(path) else { throw fail("仅支持静态 JPEG、PNG、HEIC 和相机 RAW") }
        guard let stamp = fileStamp(path) else { throw fail("无法读取文件") }
        let scanned = try readScanData(path: path, stamp: stamp)
        return ScannedFile(path: path, stamp: stamp, info: scanned.info,
                           xmpRating: scanned.xmpRating, xmpTags: scanned.xmpTags)
    }
}

enum FrameExport {
    static func cacheDirectory(home: String) -> String { canonicalPath(home + "/cache") }

    static func open(path: String, home: String) throws -> Photo {
        let normalized = canonicalPath(path)
        guard isSupportedPath(normalized), !inCache(normalized, cacheDirectory(home: home)) else {
            throw fail("请选择 JPEG、PNG 或相机 RAW 原图")
        }
        guard !isDirectoryPath(normalized), fileStamp(normalized) != nil else {
            throw fail("请选择 JPEG、PNG 或相机 RAW 原图")
        }
        let file = try Media.readFound(path: normalized)
        return Photo(id: "frame-" + uuidHex(), path: normalized, stamp: file.stamp, info: file.info, version: "1")
    }

    static func destination(_ directory: String, home: String) throws -> String {
        let normalized = canonicalPath(directory)
        guard isDirectoryPath(normalized), !inCache(normalized, cacheDirectory(home: home)) else {
            throw fail("导出文件夹不存在，或位于预览缓存中")
        }
        return normalized
    }

    static func truncatedStem(_ stem: String) -> String {
        var out = ""
        var bytes = 0
        for ch in stem {
            let count = String(ch).utf8.count
            if bytes + count > 200 { break }
            out.append(ch)
            bytes += count
        }
        return out.isEmpty ? "照片" : out
    }

    static func write(photo: Photo, directory: String, options: FrameOptions,
                      frameIndex: Int = 0, cancel: () -> Bool) throws -> String {
        try options.validate()
        if cancel() { throw fail("已停止") }
        guard !photo.trashed, !photo.offline else { throw fail("原图已离线或已移入回收站") }
        let sourcePath = photo.path
        guard let stamp = fileStamp(sourcePath), stamp.matches(photo.stamp) else {
            throw fail("原图已修改或被替换，请刷新图库")
        }
        let longest = max(photo.info.width, photo.info.height)
        let composed: CGImage
        if options.isFilm {
            let stock = FilmBorder.resolveStock(photo: photo, options: options)
            guard let layout = FilmBorder.measureCanvas(srcW: photo.info.width, srcH: photo.info.height,
                                                        stock: stock, options: options), layout.valid else {
                throw fail("原图画布过大，请减小边距或选择固定尺寸")
            }
            let loadMax = min(longest, max(layout.photoW, layout.photoH))
            let image = try Media.loadOriented(path: sourcePath, maxPixel: loadMax)
            if cancel() { throw fail("已停止") }
            composed = try FilmBorder.render(image: image, layout: layout, stock: stock,
                                             options: options, frameNumber: options.filmStart + frameIndex)
        } else {
            let size = try options.canvasSize(longEdge: longest)
            let stroke = options.stroke
            let edge = options.original ? longest : size - 2 * ((size * options.margin + 50) / 100 + stroke)
            guard edge > 0 else { throw fail("无法按所选尺寸缩放图片") }
            let w = options.original ? photo.info.width : max(1, Int((Double(photo.info.width) * Double(edge) / Double(longest)).rounded()))
            let h = options.original ? photo.info.height : max(1, Int((Double(photo.info.height) * Double(edge) / Double(longest)).rounded()))
            guard max(w, h) == edge else { throw fail("无法按所选尺寸缩放图片") }
            let loadMax = min(longest, edge)
            let image = try Media.loadOriented(path: sourcePath, maxPixel: loadMax)
            if cancel() { throw fail("已停止") }
            let colorSpace = CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()
            guard let ctx = CGContext(data: nil, width: size, height: size, bitsPerComponent: 8, bytesPerRow: 0,
                                      space: colorSpace, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else {
                throw fail("画布过大，无法分配内存")
            }
            let full = CGRect(x: 0, y: 0, width: size, height: size)
            let x = (size - w) / 2
            let y = (size - h) / 2
            let light = options.background == "white"
            func fill(_ rect: CGRect, light: Bool) {
                ctx.setFillColor(red: light ? 1 : 0, green: light ? 1 : 0, blue: light ? 1 : 0, alpha: 1)
                ctx.fill(rect)
            }
            fill(full, light: light)
            if stroke > 0 {
                if options.borderAt == "photo" {
                    fill(CGRect(x: x - stroke, y: y - stroke, width: w + 2 * stroke, height: h + 2 * stroke), light: false)
                    fill(CGRect(x: x, y: y, width: w, height: h), light: light)
                } else {
                    fill(full, light: false)
                    fill(CGRect(x: stroke, y: stroke, width: size - 2 * stroke, height: size - 2 * stroke), light: light)
                }
            }
            ctx.interpolationQuality = .high
            ctx.draw(image, in: CGRect(x: x, y: y, width: w, height: h))
            guard let img = ctx.makeImage() else { throw fail("无法生成相框图片") }
            composed = img
        }
        let quality = options.quality ?? (options.original ? 100 : 95)
        var data = try Media.encode(composed, format: options.format, quality: Double(quality) / 100.0)
        if options.format == "jpg" {
            let effCam = photo.cameraOverride != nil ? (photo.cameraOverride!.isEmpty ? nil : photo.cameraOverride) : photo.info.camera
            let effLens = photo.lensOverride != nil ? (photo.lensOverride!.isEmpty ? nil : photo.lensOverride) : photo.info.lens
            let effFilm = photo.filmOverride != nil ? (photo.filmOverride!.isEmpty ? nil : photo.filmOverride) : photo.info.film
            let effRoll = photo.rollOverride != nil ? (photo.rollOverride!.isEmpty ? nil : photo.rollOverride) : photo.info.roll
            data = PhotoMetadata.injectFrameExif(jpeg: data, camera: effCam, lens: effLens, film: effFilm,
                                                 date: photo.info.date, fromExif: photo.info.fromExif,
                                                 location: photo.info.location,
                                                 stars: photo.stars, tags: photo.tags, roll: effRoll)
        }
        if cancel() { throw fail("已停止") }
        guard isDirectoryPath(directory) else { throw FrameDirectoryError(message: "导出文件夹不存在或不可用") }
        let scratch = directory + "/.photodesk-" + uuidHex() + ".tmp"
        do {
            _ = try writeExclusive(data, to: scratch)
        } catch let error as FrameDirectoryError {
            throw error
        } catch {
            throw FrameDirectoryError(message: errorText(of: error))
        }
        do {
            let stem = truncatedStem((fileName(photo.path) as NSString).deletingPathExtension)
            let tag = options.isFilm ? "-胶片" : "-相框"
            for n in 1...10000 {
                if cancel() { throw fail("已停止") }
                let suffix = n == 1 ? "" : " (\(n))"
                let target = directory + "/" + stem + tag + suffix + "." + options.format
                do {
                    if try moveExclusive(from: scratch, to: target) { return target }
                } catch {
                    throw error
                }
                if n == 10000 { throw fail("无法生成不重名的文件名") }
            }
            throw fail("无法生成不重名的文件名")
        } catch {
            unlink(scratch)
            throw error
        }
    }
}
