import Foundation
import Darwin

struct XmpGear: Equatable {
    var hasCamera: Bool = false
    var camera: String? = nil
    var hasLens: Bool = false
    var lens: String? = nil
    var hasFilm: Bool = false
    var film: String? = nil
    var hasRoll: Bool = false
    var roll: String? = nil
    var hasRating: Bool = false
    var rating: Int = 0
    var hasTags: Bool = false
    var tags: [String] = []
}

struct FileWriteSummary {
    var exif: Int = 0
    var xmp: Int = 0
    var skipped: Int = 0
    var skippedReason: String? = nil

    var dict: [String: Any] {
        var out: [String: Any] = ["exif": exif, "xmp": xmp, "skipped": skipped]
        if let skippedReason { out["skippedReason"] = skippedReason }
        return out
    }
}

enum PhotoMetadata {
    static let maxXmpBytes = 2 * 1024 * 1024
    static let nsX = "adobe:ns:meta/"
    static let nsRdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#"
    static let nsTiff = "http://ns.adobe.com/tiff/1.0/"
    static let nsExifEx = "http://cipa.jp/exif/1.0/"
    static let nsAux = "http://ns.adobe.com/exif/1.0/aux/"
    static let nsDc = "http://purl.org/dc/elements/1.1/"
    static let nsXmp = "http://ns.adobe.com/xap/1.0/"
    static let nsPhotoDesk = "https://photodesk.app/ns/1.0/"
    static let filmKeywordPrefix = "Film:"
    static let rollKeywordPrefix = "Roll:"
    static let xmpApp1Prefix = Data("http://ns.adobe.com/xap/1.0/\0".utf8)
    static let exifApp1Prefix = Data("Exif\0\0".utf8)

    static func isJpegPath(_ path: String) -> Bool {
        let e = extName(path)
        return e == "jpg" || e == "jpeg"
    }

    static func inferCameraMake(_ camera: String?) -> String? {
        guard let raw = camera?.trimmingCharacters(in: .whitespacesAndNewlines), !raw.isEmpty else { return nil }
        let u = raw.uppercased()
        if u.hasPrefix("FUJIFILM") || u.hasPrefix("FUJI ") || u.hasPrefix("X-T") || u.hasPrefix("X-PRO") ||
            u.hasPrefix("X-E") || u.hasPrefix("X-H") || u.hasPrefix("X-S") || u.hasPrefix("X-M") ||
            u.hasPrefix("X100") || u.hasPrefix("GFX") { return "FUJIFILM" }
        if u.hasPrefix("SONY") || u.hasPrefix("ILCE-") || u.hasPrefix("ILME-") || u.hasPrefix("DSC-") { return "SONY" }
        if u.hasPrefix("CANON") || u.hasPrefix("EOS ") || u.hasPrefix("AUTOBOY") || u.hasPrefix("SURE SHOT") || u.hasPrefix("PRIMA ") { return "Canon" }
        if u.hasPrefix("NIKON") { return "NIKON CORPORATION" }
        if u.hasPrefix("LEICA") { return "LEICA CAMERA AG" }
        if u.hasPrefix("RICOH") || u.hasPrefix("GR III") || u.hasPrefix("GR II") || u == "GR" { return "RICOH IMAGING COMPANY, LTD." }
        if u.hasPrefix("HASSELBLAD") { return "Hasselblad" }
        if u.hasPrefix("ROLLEI") { return "Rollei" }
        if u.hasPrefix("KONICA") { return "Konica" }
        if u.hasPrefix("MINOLTA") { return "Minolta" }
        if u.hasPrefix("CONTAX") { return "Contax" }
        if u.hasPrefix("OLYMPUS") || u.hasPrefix("OM-") { return "OLYMPUS CORPORATION" }
        if u.hasPrefix("PENTAX") { return "PENTAX" }
        if u.hasPrefix("MAMIYA") { return "Mamiya" }
        if u.hasPrefix("IPHONE") || u.hasPrefix("IPAD") { return "Apple" }
        if u.hasPrefix("PIXEL") { return "Google" }
        if u.hasPrefix("OPPO") || u.hasPrefix("PLP1") || u.hasPrefix("PKH1") || u.hasPrefix("PHN1") ||
            u.hasPrefix("PKU1") || u.hasPrefix("PKC1") || u.hasPrefix("PKB1") || u.hasPrefix("PHY1") { return "OPPO" }
        if u.hasPrefix("LUMIX") || u.hasPrefix("DC-") || u.hasPrefix("DMC-") || u.hasPrefix("PANASONIC") { return "Panasonic" }
        if u.hasPrefix("SIGMA") { return "SIGMA" }
        return nil
    }

    // MARK: - Byte helpers

    private static func readU16(_ d: Data, _ o: Int, _ le: Bool) -> UInt16 {
        let b0 = UInt16(d[o]), b1 = UInt16(d[o + 1])
        return le ? (b0 | (b1 << 8)) : ((b0 << 8) | b1)
    }

    private static func readU32(_ d: Data, _ o: Int, _ le: Bool) -> UInt32 {
        let b0 = UInt32(d[o]), b1 = UInt32(d[o + 1]), b2 = UInt32(d[o + 2]), b3 = UInt32(d[o + 3])
        return le ? (b0 | (b1 << 8) | (b2 << 16) | (b3 << 24))
                  : ((b0 << 24) | (b1 << 16) | (b2 << 8) | b3)
    }

    private static func putU16(_ d: inout Data, _ o: Int, _ v: UInt16, _ le: Bool) {
        if le {
            d[o] = UInt8(v & 0xFF)
            d[o + 1] = UInt8((v >> 8) & 0xFF)
        } else {
            d[o] = UInt8((v >> 8) & 0xFF)
            d[o + 1] = UInt8(v & 0xFF)
        }
    }

    private static func putU32(_ d: inout Data, _ o: Int, _ v: UInt32, _ le: Bool) {
        if le {
            d[o] = UInt8(v & 0xFF)
            d[o + 1] = UInt8((v >> 8) & 0xFF)
            d[o + 2] = UInt8((v >> 16) & 0xFF)
            d[o + 3] = UInt8((v >> 24) & 0xFF)
        } else {
            d[o] = UInt8((v >> 24) & 0xFF)
            d[o + 1] = UInt8((v >> 16) & 0xFF)
            d[o + 2] = UInt8((v >> 8) & 0xFF)
            d[o + 3] = UInt8(v & 0xFF)
        }
    }

    private static func appendU16(_ d: inout Data, _ v: UInt16, _ le: Bool) {
        if le {
            d.append(UInt8(v & 0xFF))
            d.append(UInt8((v >> 8) & 0xFF))
        } else {
            d.append(UInt8((v >> 8) & 0xFF))
            d.append(UInt8(v & 0xFF))
        }
    }

    private static func appendU32(_ d: inout Data, _ v: UInt32, _ le: Bool) {
        if le {
            d.append(UInt8(v & 0xFF))
            d.append(UInt8((v >> 8) & 0xFF))
            d.append(UInt8((v >> 16) & 0xFF))
            d.append(UInt8((v >> 24) & 0xFF))
        } else {
            d.append(UInt8((v >> 24) & 0xFF))
            d.append(UInt8((v >> 16) & 0xFF))
            d.append(UInt8((v >> 8) & 0xFF))
            d.append(UInt8(v & 0xFF))
        }
    }

    private struct IfdEntry {
        var tag: UInt16
        var type: UInt16
        var count: UInt32
        var rawValue: (UInt8, UInt8, UInt8, UInt8)
        var newAscii: Data? = nil
    }

    private static func readIfd(_ tiff: Data, offset: Int, le: Bool) throws -> (entries: [IfdEntry], nextOffset: UInt32) {
        guard offset >= 8, offset + 2 <= tiff.count else { throw fail("EXIF 结构无效") }
        let count = Int(readU16(tiff, offset, le))
        guard count <= 512, offset + 2 + count * 12 + 4 <= tiff.count else { throw fail("EXIF 目录项越界") }
        var entries: [IfdEntry] = []
        entries.reserveCapacity(count)
        for i in 0..<count {
            let p = offset + 2 + i * 12
            let tag = readU16(tiff, p, le)
            let type = readU16(tiff, p + 2, le)
            let cnt = readU32(tiff, p + 4, le)
            let rv = (tiff[p + 8], tiff[p + 9], tiff[p + 10], tiff[p + 11])
            entries.append(IfdEntry(tag: tag, type: type, count: cnt, rawValue: rv))
        }
        let nextOffset = readU32(tiff, offset + 2 + count * 12, le)
        return (entries, nextOffset)
    }

    private static func asciiEntry(tag: UInt16, text: String) -> IfdEntry {
        var bytes = Data(text.utf8)
        bytes.append(0)
        return IfdEntry(tag: tag, type: 2, count: UInt32(bytes.count), rawValue: (0, 0, 0, 0), newAscii: bytes)
    }

    private static func longEntry(tag: UInt16, value: UInt32, le: Bool) -> IfdEntry {
        var tmp = Data(count: 4)
        putU32(&tmp, 0, value, le)
        return IfdEntry(tag: tag, type: 4, count: 1, rawValue: (tmp[0], tmp[1], tmp[2], tmp[3]))
    }

    private static func setEntry(_ entries: inout [IfdEntry], _ entry: IfdEntry) {
        entries.removeAll { $0.tag == entry.tag }
        entries.append(entry)
    }

    private static func removeEntry(_ entries: inout [IfdEntry], tag: UInt16) {
        entries.removeAll { $0.tag == tag }
    }

    private static func readAsciiValue(_ tiff: Data, entry: IfdEntry, le: Bool) -> String? {
        guard entry.type == 2, entry.count > 0, entry.count <= 4096 else { return nil }
        let n = Int(entry.count)
        let bytes: Data
        if n <= 4 {
            bytes = Data([entry.rawValue.0, entry.rawValue.1, entry.rawValue.2, entry.rawValue.3].prefix(n))
        } else {
            let rv = Data([entry.rawValue.0, entry.rawValue.1, entry.rawValue.2, entry.rawValue.3])
            let off = Int(readU32(rv, 0, le))
            guard off >= 8, off + n <= tiff.count else { return nil }
            bytes = tiff.subdata(in: off..<(off + n))
        }
        let trimmed = bytes.prefix { $0 != 0 }
        return Media.cleanMeta(String(data: Data(trimmed), encoding: .utf8) ?? String(data: Data(trimmed), encoding: .isoLatin1))
    }

    private static func materializeEntries(_ entries: inout [IfdEntry], into tiff: inout Data, le: Bool) {
        entries.sort { $0.tag < $1.tag }
        for i in entries.indices {
            guard let bytes = entries[i].newAscii else { continue }
            if bytes.count <= 4 {
                let b0: UInt8 = bytes.count > 0 ? bytes[0] : 0
                let b1: UInt8 = bytes.count > 1 ? bytes[1] : 0
                let b2: UInt8 = bytes.count > 2 ? bytes[2] : 0
                let b3: UInt8 = bytes.count > 3 ? bytes[3] : 0
                entries[i].rawValue = (b0, b1, b2, b3)
            } else {
                if tiff.count % 2 == 1 { tiff.append(0) }
                let off = UInt32(tiff.count)
                tiff.append(bytes)
                if tiff.count % 2 == 1 { tiff.append(0) }
                var tmp = Data(count: 4)
                putU32(&tmp, 0, off, le)
                entries[i].rawValue = (tmp[0], tmp[1], tmp[2], tmp[3])
            }
            entries[i].newAscii = nil
        }
    }

    private static func writeIfd(_ entries: [IfdEntry], nextOffset: UInt32, into tiff: inout Data,
                                 reuseOffset: Int?, reuseCapacity: Int, le: Bool) -> UInt32 {
        var table = Data()
        table.reserveCapacity(2 + entries.count * 12 + 4)
        appendU16(&table, UInt16(entries.count), le)
        for e in entries {
            appendU16(&table, e.tag, le)
            appendU16(&table, e.type, le)
            appendU32(&table, e.count, le)
            table.append(e.rawValue.0)
            table.append(e.rawValue.1)
            table.append(e.rawValue.2)
            table.append(e.rawValue.3)
        }
        appendU32(&table, nextOffset, le)
        if let reuseOffset, entries.count <= reuseCapacity {
            tiff.replaceSubrange(reuseOffset..<(reuseOffset + table.count), with: table)
            return UInt32(reuseOffset)
        }
        if tiff.count % 2 == 1 { tiff.append(0) }
        let off = UInt32(tiff.count)
        tiff.append(table)
        return off
    }

    // Append-safe TIFF EXIF patcher: keeps original [0 ..< tiff.count] byte offsets intact
    // so MakerNotes, GPS IFD, and IFD1 thumbnails never shift.
    private static func patchTiff(_ original: Data?, hasCamera: Bool, camera: String?,
                                  hasLens: Bool, lens: String?) throws -> Data {
        var tiff: Data
        let le: Bool
        var ifd0Offset: Int
        var ifd0Entries: [IfdEntry]
        var ifd0Next: UInt32
        var ifd0OldCount: Int

        if let original, original.count >= 8 {
            let b0 = original[0], b1 = original[1]
            if b0 == 0x49 && b1 == 0x49 { le = true }
            else if b0 == 0x4D && b1 == 0x4D { le = false }
            else { throw fail("不支持的 EXIF 字节序") }
            guard readU16(original, 2, le) == 42 else { throw fail("EXIF 头部标记无效") }
            ifd0Offset = Int(readU32(original, 4, le))
            let parsed = try readIfd(original, offset: ifd0Offset, le: le)
            tiff = original
            ifd0Entries = parsed.entries
            ifd0Next = parsed.nextOffset
            ifd0OldCount = parsed.entries.count
        } else {
            le = true
            tiff = Data([0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00])
            ifd0Offset = -1
            ifd0Entries = []
            ifd0Next = 0
            ifd0OldCount = 0
        }

        if hasCamera {
            let cleanCam = Media.cleanMeta(camera)
            if let cleanCam {
                setEntry(&ifd0Entries, asciiEntry(tag: 0x0110, text: cleanCam))
                if let make = inferCameraMake(cleanCam) {
                    setEntry(&ifd0Entries, asciiEntry(tag: 0x010F, text: make))
                } else {
                    removeEntry(&ifd0Entries, tag: 0x010F)
                }
            } else {
                removeEntry(&ifd0Entries, tag: 0x0110)
                removeEntry(&ifd0Entries, tag: 0x010F)
            }
        }

        if hasLens {
            let cleanLens = Media.cleanMeta(lens)
            let exifPtrEntry = ifd0Entries.first { $0.tag == 0x8769 && $0.count == 1 }
            var exifOffset: Int? = nil
            var exifEntries: [IfdEntry] = []
            var exifNext: UInt32 = 0
            var exifOldCount = 0
            if let ptr = exifPtrEntry {
                let rv = Data([ptr.rawValue.0, ptr.rawValue.1, ptr.rawValue.2, ptr.rawValue.3])
                let off = Int(readU32(rv, 0, le))
                let parsed = try readIfd(tiff, offset: off, le: le)
                exifOffset = off
                exifEntries = parsed.entries
                exifNext = parsed.nextOffset
                exifOldCount = parsed.entries.count
            }
            if let cleanLens {
                setEntry(&exifEntries, asciiEntry(tag: 0xA434, text: cleanLens))
                removeEntry(&exifEntries, tag: 0xA433)
            } else {
                removeEntry(&exifEntries, tag: 0xA434)
                removeEntry(&exifEntries, tag: 0xA433)
            }
            if !exifEntries.isEmpty || exifOffset != nil {
                materializeEntries(&exifEntries, into: &tiff, le: le)
                let newExifOff = writeIfd(exifEntries, nextOffset: exifNext, into: &tiff,
                                          reuseOffset: exifOffset, reuseCapacity: exifOldCount, le: le)
                setEntry(&ifd0Entries, longEntry(tag: 0x8769, value: newExifOff, le: le))
            }
        }

        materializeEntries(&ifd0Entries, into: &tiff, le: le)
        let newIfd0Off = writeIfd(ifd0Entries, nextOffset: ifd0Next, into: &tiff,
                                  reuseOffset: ifd0Offset >= 8 ? ifd0Offset : nil,
                                  reuseCapacity: ifd0OldCount, le: le)
        putU32(&tiff, 4, newIfd0Off, le)
        guard tiff.count + 6 <= 65533 else {
            throw fail("照片 EXIF 空间已满，无法无损写入")
        }
        return tiff
    }

    static func readJpegExifGear(data: Data) -> (camera: String?, lens: String?) {
        guard data.count >= 4, data[0] == 0xFF, data[1] == 0xD8 else { return (nil, nil) }
        var pos = 2
        while pos + 1 < data.count {
            while pos < data.count && data[pos] == 0xFF { pos += 1 }
            guard pos < data.count else { break }
            let marker = data[pos]; pos += 1
            if marker == 0xDA || marker == 0xD9 { break }
            if marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7) { continue }
            guard pos + 2 <= data.count else { break }
            let segLen = (Int(data[pos]) << 8) | Int(data[pos + 1])
            guard segLen >= 2, pos + segLen <= data.count else { break }
            let payloadStart = pos + 2
            let payloadLen = segLen - 2
            if marker == 0xE1 && payloadLen >= 14 && data[payloadStart..<(payloadStart + 6)] == exifApp1Prefix {
                let tiff = data.subdata(in: (payloadStart + 6)..<(payloadStart + payloadLen))
                return readTiffGear(tiff)
            }
            pos += segLen
        }
        return (nil, nil)
    }

    private static func readTiffGear(_ tiff: Data) -> (camera: String?, lens: String?) {
        guard tiff.count >= 8 else { return (nil, nil) }
        let le: Bool
        if tiff[0] == 0x49 && tiff[1] == 0x49 { le = true }
        else if tiff[0] == 0x4D && tiff[1] == 0x4D { le = false }
        else { return (nil, nil) }
        guard readU16(tiff, 2, le) == 42 else { return (nil, nil) }
        let ifd0Off = Int(readU32(tiff, 4, le))
        guard let ifd0 = try? readIfd(tiff, offset: ifd0Off, le: le) else { return (nil, nil) }
        var camera: String? = nil
        var lensMake: String? = nil
        var lensModel: String? = nil
        for e in ifd0.entries {
            if e.tag == 0x0110 { camera = readAsciiValue(tiff, entry: e, le: le) }
            if e.tag == 0x8769 && e.count == 1 {
                let rv = Data([e.rawValue.0, e.rawValue.1, e.rawValue.2, e.rawValue.3])
                let exifOff = Int(readU32(rv, 0, le))
                if let exif = try? readIfd(tiff, offset: exifOff, le: le) {
                    for ex in exif.entries {
                        if ex.tag == 0xA433 { lensMake = readAsciiValue(tiff, entry: ex, le: le) }
                        if ex.tag == 0xA434 { lensModel = readAsciiValue(tiff, entry: ex, le: le) }
                    }
                }
            }
        }
        return (camera, Media.combineLens(make: lensMake, model: lensModel))
    }

    private struct JpegSegment {
        var marker: UInt8
        var payload: Data
    }

    static func readJpegXmp(data: Data) -> XmpGear {
        guard data.count >= 4, data[0] == 0xFF, data[1] == 0xD8 else { return XmpGear() }
        var pos = 2
        while pos + 1 < data.count {
            while pos < data.count && data[pos] == 0xFF { pos += 1 }
            guard pos < data.count else { break }
            let marker = data[pos]; pos += 1
            if marker == 0xDA || marker == 0xD9 { break }
            if marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7) { continue }
            guard pos + 2 <= data.count else { break }
            let segLen = (Int(data[pos]) << 8) | Int(data[pos + 1])
            guard segLen >= 2, pos + segLen <= data.count else { break }
            let payloadStart = pos + 2
            let payloadLen = segLen - 2
            if marker == 0xE1 && payloadLen > xmpApp1Prefix.count &&
                data[payloadStart..<(payloadStart + xmpApp1Prefix.count)] == xmpApp1Prefix {
                let xml = data.subdata(in: (payloadStart + xmpApp1Prefix.count)..<(payloadStart + payloadLen))
                return readXmpData(xml)
            }
            pos += segLen
        }
        return XmpGear()
    }

    static func readJpegXmp(path: String) -> XmpGear {
        guard let fh = FileHandle(forReadingAtPath: path) else { return XmpGear() }
        defer { try? fh.close() }
        let head = (try? fh.read(upToCount: 131_072)) ?? Data()
        return readJpegXmp(data: head)
    }

    static func readJpegXmpFilm(data: Data) -> String? {
        let xmp = readJpegXmp(data: data)
        return xmp.hasFilm ? xmp.film : nil
    }

    static func readJpegXmpFilm(path: String) -> String? {
        let xmp = readJpegXmp(path: path)
        return xmp.hasFilm ? xmp.film : nil
    }

    static func patchJpeg(data: Data, hasCamera: Bool, camera: String?,
                          hasLens: Bool, lens: String?,
                          hasFilm: Bool = false, film: String? = nil,
                          hasRating: Bool = false, rating: Int = 0,
                          hasTags: Bool = false, tags: [String] = [],
                          hasRoll: Bool = false, roll: String? = nil) throws -> Data {
        guard data.count >= 4, data[0] == 0xFF, data[1] == 0xD8 else {
            throw fail("不是有效的 JPEG 文件")
        }
        var segments: [JpegSegment] = []
        var pos = 2
        var sosOffset: Int? = nil
        while pos < data.count {
            guard data[pos] == 0xFF else { throw fail("JPEG 段结构无效") }
            while pos < data.count && data[pos] == 0xFF { pos += 1 }
            guard pos < data.count else { throw fail("JPEG 文件不完整") }
            let marker = data[pos]
            if marker == 0xDA {
                sosOffset = pos - 1
                break
            }
            if marker == 0xD9 {
                sosOffset = pos - 1
                break
            }
            pos += 1
            if marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7) {
                segments.append(JpegSegment(marker: marker, payload: Data()))
                continue
            }
            guard pos + 2 <= data.count else { throw fail("JPEG 段长度缺失") }
            let segLen = (Int(data[pos]) << 8) | Int(data[pos + 1])
            guard segLen >= 2, pos + segLen <= data.count else { throw fail("JPEG 段越界") }
            let payload = data.subdata(in: (pos + 2)..<(pos + segLen))
            segments.append(JpegSegment(marker: marker, payload: payload))
            pos += segLen
        }
        guard let tailStart = sosOffset else { throw fail("JPEG 缺少图像扫描数据") }

        let needExif = hasCamera || hasLens
        let needXmp = hasFilm || hasRoll || hasRating || hasTags
        let clampedRating = max(0, min(5, rating))
        let cleanTags = hasTags ? normalizeXmpTags(tags) : []
        var patchedExif = false
        var patchedXmp = false
        var removeIndices: [Int] = []
        for i in segments.indices {
            if needExif && segments[i].marker == 0xE1 && segments[i].payload.starts(with: exifApp1Prefix) && !patchedExif {
                let oldTiff = segments[i].payload.subdata(in: 6..<segments[i].payload.count)
                let newTiff = try patchTiff(oldTiff, hasCamera: hasCamera, camera: camera, hasLens: hasLens, lens: lens)
                var newPayload = exifApp1Prefix
                newPayload.append(newTiff)
                segments[i].payload = newPayload
                patchedExif = true
            } else if segments[i].marker == 0xE1 && segments[i].payload.starts(with: xmpApp1Prefix) {
                let oldXml = segments[i].payload.subdata(in: xmpApp1Prefix.count..<segments[i].payload.count)
                do {
                    if let merged = try mergeXmpData(oldXml, hasCamera: hasCamera, camera: camera,
                                                     hasLens: hasLens, lens: lens,
                                                     hasFilm: hasFilm, film: film,
                                                     hasRating: hasRating, rating: clampedRating,
                                                     hasTags: hasTags, tags: cleanTags,
                                                     embeddedCamera: nil, embeddedLens: nil,
                                                     allowDelete: needXmp && !needExif,
                                                     hasRoll: hasRoll, roll: roll) {
                        if xmpApp1Prefix.count + merged.count <= 65533 {
                            var newPayload = xmpApp1Prefix
                            newPayload.append(merged)
                            segments[i].payload = newPayload
                        }
                        patchedXmp = true
                    } else if needXmp && !needExif {
                        removeIndices.append(i)
                        patchedXmp = true
                    }
                } catch {
                    // Keep original embedded XMP if malformed
                }
            }
        }
        for idx in removeIndices.reversed() { segments.remove(at: idx) }

        if needExif && !patchedExif {
            let newTiff = try patchTiff(nil, hasCamera: hasCamera, camera: camera, hasLens: hasLens, lens: lens)
            var newPayload = exifApp1Prefix
            newPayload.append(newTiff)
            let insertAt = (segments.first?.marker == 0xE0) ? 1 : 0
            segments.insert(JpegSegment(marker: 0xE1, payload: newPayload), at: insertAt)
        }

        let hasNewXmpContent = (hasFilm && Media.cleanMeta(film) != nil) ||
            (hasRoll && Media.cleanMeta(roll) != nil) ||
            (hasRating && clampedRating > 0) ||
            (hasTags && !cleanTags.isEmpty)
        if needXmp && !patchedXmp && hasNewXmpContent {
            if let xmpData = try mergeXmpData(nil, hasCamera: false, camera: nil,
                                              hasLens: false, lens: nil,
                                              hasFilm: hasFilm, film: film,
                                              hasRating: hasRating, rating: clampedRating,
                                              hasTags: hasTags, tags: cleanTags,
                                              embeddedCamera: nil, embeddedLens: nil, allowDelete: false,
                                              hasRoll: hasRoll, roll: roll),
               xmpApp1Prefix.count + xmpData.count <= 65533 {
                var newPayload = xmpApp1Prefix
                newPayload.append(xmpData)
                var insertAt = (segments.first?.marker == 0xE0) ? 1 : 0
                if let exifIdx = segments.firstIndex(where: { $0.marker == 0xE1 && $0.payload.starts(with: exifApp1Prefix) }) {
                    insertAt = exifIdx + 1
                }
                segments.insert(JpegSegment(marker: 0xE1, payload: newPayload), at: insertAt)
            }
        }

        var out = Data()
        out.reserveCapacity(data.count + 512)
        out.append(contentsOf: [0xFF, 0xD8])
        for seg in segments {
            out.append(0xFF)
            out.append(seg.marker)
            if seg.marker == 0x01 || (seg.marker >= 0xD0 && seg.marker <= 0xD7) { continue }
            let segLen = seg.payload.count + 2
            guard segLen <= 65535 else { throw fail("JPEG 元数据段超出大小上限") }
            out.append(UInt8((segLen >> 8) & 0xFF))
            out.append(UInt8(segLen & 0xFF))
            out.append(seg.payload)
        }
        out.append(data.subdata(in: tailStart..<data.count))

        // Self-verify before returning so we never replace a user's original with broken EXIF/XMP.
        if needExif {
            let verify = readJpegExifGear(data: out)
            if hasCamera && verify.camera != Media.cleanMeta(camera) {
                throw fail("EXIF 机身信息写入校验失败，原图未修改")
            }
            if hasLens && verify.lens != Media.cleanMeta(lens) {
                throw fail("EXIF 镜头信息写入校验失败，原图未修改")
            }
        }
        if needXmp {
            let vx = readJpegXmp(data: out)
            if hasFilm && (vx.hasFilm ? vx.film : nil) != Media.cleanMeta(film) {
                throw fail("胶片信息写入校验失败，原图未修改")
            }
            if hasRoll && (vx.hasRoll ? vx.roll : nil) != Media.cleanMeta(roll) {
                throw fail("胶片卷信息写入校验失败，原图未修改")
            }
            if hasRating && (vx.hasRating ? vx.rating : 0) != clampedRating {
                throw fail("星级信息写入校验失败，原图未修改")
            }
            if hasTags && vx.tags.map({ $0.lowercased() }) != cleanTags.map({ $0.lowercased() }) {
                throw fail("标签信息写入校验失败，原图未修改")
            }
        }
        return out
    }

    // Injects effective camera/lens/film/roll/rating/tags/date/GPS into freshly exported framed JPEGs.
    static func injectFrameExif(jpeg: Data, camera: String?, lens: String?, film: String? = nil,
                                date: String?, fromExif: Bool, location: GeoPoint?,
                                stars: Int = 0, tags: [String] = [], roll: String? = nil) -> Data {
        let cleanCam = Media.cleanMeta(camera)
        let cleanLens = Media.cleanMeta(lens)
        let cleanFilm = Media.cleanMeta(film)
        let cleanRoll = Media.cleanMeta(roll)
        let clampedStars = max(0, min(5, stars))
        let cleanTags = normalizeXmpTags(tags)
        let exifDate: String? = {
            guard fromExif, let date, date.count == 19 else { return nil }
            let parts = date.split(separator: " ")
            guard parts.count == 2 else { return nil }
            return parts[0].replacingOccurrences(of: ".", with: ":") + " " + parts[1]
        }()
        if cleanCam == nil && cleanLens == nil && cleanFilm == nil && cleanRoll == nil && clampedStars == 0 &&
            cleanTags.isEmpty && exifDate == nil && location == nil { return jpeg }
        guard let patched = try? buildFrameExifJpeg(jpeg: jpeg, camera: cleanCam, lens: cleanLens, film: cleanFilm,
                                                    roll: cleanRoll, stars: clampedStars, tags: cleanTags,
                                                    exifDate: exifDate, location: location) else {
            return jpeg
        }
        return patched
    }

    private static func buildFrameExifJpeg(jpeg: Data, camera: String?, lens: String?, film: String?,
                                           roll: String?, stars: Int, tags: [String],
                                           exifDate: String?, location: GeoPoint?) throws -> Data {
        let needExifSegment = camera != nil || lens != nil || exifDate != nil || location != nil
        var base = jpeg
        if camera != nil || lens != nil || film != nil || roll != nil || stars > 0 || !tags.isEmpty {
            base = try patchJpeg(data: jpeg, hasCamera: camera != nil, camera: camera,
                                 hasLens: lens != nil, lens: lens,
                                 hasFilm: film != nil, film: film,
                                 hasRating: stars > 0, rating: stars,
                                 hasTags: !tags.isEmpty, tags: tags,
                                 hasRoll: roll != nil, roll: roll)
        }
        if exifDate == nil && location == nil { return base }
        if needExifSegment && camera == nil && lens == nil {
            // Ensure an EXIF APP1 exists so DateTimeOriginal/GPS can be added below.
            base = try patchJpeg(data: base, hasCamera: true, camera: "", hasLens: false, lens: nil)
        }
        guard base.count >= 4, base[0] == 0xFF, base[1] == 0xD8 else { return base }
        // Enhance the EXIF APP1 we just inserted with DateTimeOriginal & GPS if present.
        var pos = 2
        while pos + 4 <= base.count, base[pos] == 0xFF {
            let marker = base[pos + 1]
            if marker == 0xDA || marker == 0xD9 { break }
            let segLen = (Int(base[pos + 2]) << 8) | Int(base[pos + 3])
            guard segLen >= 2, pos + 2 + segLen <= base.count else { break }
            let payloadStart = pos + 4
            let payloadLen = segLen - 2
            if marker == 0xE1 && payloadLen >= 14 && base[payloadStart..<(payloadStart + 6)] == exifApp1Prefix {
                var tiff = base.subdata(in: (payloadStart + 6)..<(payloadStart + payloadLen))
                let le = tiff[0] == 0x49
                let ifd0Off = Int(readU32(tiff, 4, le))
                let parsed0 = try readIfd(tiff, offset: ifd0Off, le: le)
                var ifd0 = parsed0.entries
                if let exifDate {
                    let exifPtr = ifd0.first { $0.tag == 0x8769 && $0.count == 1 }
                    var exifOff: Int? = nil
                    var exifEntries: [IfdEntry] = []
                    var exifOldCap = 0
                    if let ptr = exifPtr {
                        let rv = Data([ptr.rawValue.0, ptr.rawValue.1, ptr.rawValue.2, ptr.rawValue.3])
                        let off = Int(readU32(rv, 0, le))
                        let pExif = try readIfd(tiff, offset: off, le: le)
                        exifOff = off
                        exifEntries = pExif.entries
                        exifOldCap = pExif.entries.count
                    }
                    setEntry(&exifEntries, asciiEntry(tag: 0x9003, text: exifDate))
                    materializeEntries(&exifEntries, into: &tiff, le: le)
                    let newExifOff = writeIfd(exifEntries, nextOffset: 0, into: &tiff,
                                              reuseOffset: exifOff, reuseCapacity: exifOldCap, le: le)
                    setEntry(&ifd0, longEntry(tag: 0x8769, value: newExifOff, le: le))
                }
                if let loc = location {
                    let gpsOff = appendGpsIfd(loc, into: &tiff, le: le)
                    setEntry(&ifd0, longEntry(tag: 0x8825, value: gpsOff, le: le))
                }
                materializeEntries(&ifd0, into: &tiff, le: le)
                let newIfd0Off = writeIfd(ifd0, nextOffset: parsed0.nextOffset, into: &tiff,
                                          reuseOffset: ifd0Off, reuseCapacity: parsed0.entries.count, le: le)
                putU32(&tiff, 4, newIfd0Off, le)
                if tiff.count + 6 <= 65533 {
                    var out = Data()
                    out.append(base.subdata(in: 0..<(pos + 2)))
                    let newSegLen = tiff.count + 6 + 2
                    out.append(UInt8((newSegLen >> 8) & 0xFF))
                    out.append(UInt8(newSegLen & 0xFF))
                    out.append(exifApp1Prefix)
                    out.append(tiff)
                    out.append(base.subdata(in: (pos + 2 + segLen)..<base.count))
                    return out
                }
                break
            }
            pos += 2 + segLen
        }
        return base
    }

    private static func appendGpsIfd(_ loc: GeoPoint, into tiff: inout Data, le: Bool) -> UInt32 {
        func appendDms(_ value: Double) -> UInt32 {
            let absVal = abs(value)
            let deg = UInt32(floor(absVal))
            let remMin = (absVal - Double(deg)) * 60.0
            let min = UInt32(floor(remMin))
            let secNum = UInt32(((remMin - Double(min)) * 60.0 * 10000.0).rounded())
            if tiff.count % 2 == 1 { tiff.append(0) }
            let off = UInt32(tiff.count)
            appendU32(&tiff, deg, le); appendU32(&tiff, 1, le)
            appendU32(&tiff, min, le); appendU32(&tiff, 1, le)
            appendU32(&tiff, secNum, le); appendU32(&tiff, 10000, le)
            return off
        }
        let latOff = appendDms(loc.lat)
        let lonOff = appendDms(loc.lon)
        var gps: [IfdEntry] = [
            asciiEntry(tag: 0x0001, text: loc.lat < 0 ? "S" : "N"),
            IfdEntry(tag: 0x0002, type: 5, count: 3, rawValue: (0, 0, 0, 0)),
            asciiEntry(tag: 0x0003, text: loc.lon < 0 ? "W" : "E"),
            IfdEntry(tag: 0x0004, type: 5, count: 3, rawValue: (0, 0, 0, 0))
        ]
        var tmp = Data(count: 4)
        putU32(&tmp, 0, latOff, le); gps[1].rawValue = (tmp[0], tmp[1], tmp[2], tmp[3])
        putU32(&tmp, 0, lonOff, le); gps[3].rawValue = (tmp[0], tmp[1], tmp[2], tmp[3])
        materializeEntries(&gps, into: &tiff, le: le)
        return writeIfd(gps, nextOffset: 0, into: &tiff, reuseOffset: nil, reuseCapacity: 0, le: le)
    }

    // MARK: - XMP Sidecar Read / Merge / Write

    static func defaultSidecarPath(for photoPath: String) -> String {
        let dir = dirName(photoPath)
        let stem = (fileName(photoPath) as NSString).deletingPathExtension
        return (dir == "/" ? "/" : dir + "/") + stem + ".xmp"
    }

    static func findSidecar(for photoPath: String, directoryEntries: [String]? = nil) -> String? {
        if isJpegPath(photoPath) { return nil }
        let dir = dirName(photoPath)
        let name = fileName(photoPath)
        let stem = (name as NSString).deletingPathExtension
        let primaryLower = (stem + ".xmp").lowercased()
        let secondaryLower = (name + ".xmp").lowercased()
        let prefix = dir == "/" ? "/" : dir + "/"
        if let entries = directoryEntries {
            if let hit = entries.first(where: { $0.lowercased() == primaryLower }) { return prefix + hit }
            if let hit = entries.first(where: { $0.lowercased() == secondaryLower }) { return prefix + hit }
            return nil
        }
        let primary = prefix + stem + ".xmp"
        if FileManager.default.fileExists(atPath: primary) { return primary }
        if let entries = try? FileManager.default.contentsOfDirectory(atPath: dir) {
            if let hit = entries.first(where: { $0.lowercased() == primaryLower }) { return prefix + hit }
            if let hit = entries.first(where: { $0.lowercased() == secondaryLower }) { return prefix + hit }
        }
        return nil
    }

    static func sidecarStamp(_ path: String) -> String? {
        var st = stat()
        guard lstat(path, &st) == 0, (st.st_mode & S_IFMT) == S_IFREG else { return nil }
        let sec = Int64(st.st_mtimespec.tv_sec)
        let nsec = Int64(st.st_mtimespec.tv_nsec)
        return "\(st.st_size):\(sec * 1_000_000_000 + nsec)"
    }

    static func readSidecar(at path: String) -> XmpGear? {
        guard let st = sidecarStamp(path), !st.isEmpty else { return nil }
        var info = stat()
        guard lstat(path, &info) == 0, info.st_size > 0, info.st_size <= maxXmpBytes else { return nil }
        guard let data = try? Data(contentsOf: URL(fileURLWithPath: path)) else { return nil }
        return readXmpData(data)
    }

    private static func containsForbiddenXml(_ data: Data) -> Bool {
        guard let text = String(data: data, encoding: .utf8) ?? String(data: data, encoding: .isoLatin1) else {
            return true
        }
        let upper = text.uppercased()
        return upper.contains("<!DOCTYPE") || upper.contains("<!ENTITY")
    }

    static func readXmpData(_ data: Data) -> XmpGear {
        guard !data.isEmpty, data.count <= maxXmpBytes, !containsForbiddenXml(data) else { return XmpGear() }
        guard let doc = try? XMLDocument(data: data, options: []) else { return XmpGear() }
        var out = XmpGear()
        var lensMake: String? = nil
        var exifLens: String? = nil
        var auxLens: String? = nil
        var hasExifLens = false
        var hasAuxLens = false
        var subjectFilm: String? = nil
        var subjectRoll: String? = nil
        var rawTags: [String] = []

        func parseRating(_ raw: String?) -> Int? {
            guard let text = raw?.trimmingCharacters(in: .whitespacesAndNewlines), !text.isEmpty,
                  let n = Int(text) else { return nil }
            return max(0, min(5, n))
        }

        func inspectDescription(_ el: XMLElement) {
            if let attrs = el.attributes {
                for a in attrs {
                    let uri = a.uri ?? ""
                    let local = a.localName ?? ""
                    if uri == nsTiff && local == "Model" {
                        out.hasCamera = true
                        out.camera = Media.cleanMeta(a.stringValue)
                    } else if uri == nsExifEx && local == "LensModel" {
                        hasExifLens = true
                        exifLens = Media.cleanMeta(a.stringValue)
                    } else if uri == nsExifEx && local == "LensMake" {
                        lensMake = Media.cleanMeta(a.stringValue)
                    } else if uri == nsAux && local == "Lens" {
                        hasAuxLens = true
                        auxLens = Media.cleanMeta(a.stringValue)
                    } else if uri == nsPhotoDesk && local == "Film" {
                        out.hasFilm = true
                        out.film = Media.cleanMeta(a.stringValue)
                    } else if uri == nsPhotoDesk && local == "Roll" {
                        out.hasRoll = true
                        out.roll = Media.cleanMeta(a.stringValue)
                    } else if uri == nsXmp && local == "Rating" {
                        if let r = parseRating(a.stringValue) {
                            out.hasRating = true
                            out.rating = r
                        }
                    }
                }
            }
            for child in el.children ?? [] {
                guard let ce = child as? XMLElement else { continue }
                let uri = ce.uri ?? ""
                let local = ce.localName ?? ""
                if uri == nsTiff && local == "Model" {
                    out.hasCamera = true
                    out.camera = Media.cleanMeta(ce.stringValue)
                } else if uri == nsExifEx && local == "LensModel" {
                    hasExifLens = true
                    exifLens = Media.cleanMeta(ce.stringValue)
                } else if uri == nsExifEx && local == "LensMake" {
                    lensMake = Media.cleanMeta(ce.stringValue)
                } else if uri == nsAux && local == "Lens" {
                    hasAuxLens = true
                    auxLens = Media.cleanMeta(ce.stringValue)
                } else if uri == nsPhotoDesk && local == "Film" {
                    out.hasFilm = true
                    out.film = Media.cleanMeta(ce.stringValue)
                } else if uri == nsPhotoDesk && local == "Roll" {
                    out.hasRoll = true
                    out.roll = Media.cleanMeta(ce.stringValue)
                } else if uri == nsXmp && local == "Rating" {
                    if let r = parseRating(ce.stringValue) {
                        out.hasRating = true
                        out.rating = r
                    }
                } else if uri == nsDc && local == "subject" {
                    for container in ce.children ?? [] {
                        guard let bag = container as? XMLElement, (bag.uri ?? "") == nsRdf,
                              (bag.localName == "Bag" || bag.localName == "Seq") else { continue }
                        for item in bag.children ?? [] {
                            guard let li = item as? XMLElement, (li.uri ?? "") == nsRdf, li.localName == "li" else { continue }
                            if let parsed = parseFilmKeyword(li.stringValue) {
                                subjectFilm = parsed
                            } else if let parsedRoll = parseRollKeyword(li.stringValue) {
                                subjectRoll = parsedRoll
                            } else if let text = li.stringValue {
                                rawTags.append(text)
                            }
                        }
                    }
                }
            }
        }

        func walk(_ node: XMLNode) {
            if let el = node as? XMLElement, el.localName == "Description", (el.uri ?? "") == nsRdf {
                inspectDescription(el)
            }
            for child in node.children ?? [] { walk(child) }
        }
        if let root = doc.rootElement() { walk(root) }
        if hasExifLens || hasAuxLens {
            out.hasLens = true
            let rawModel = hasExifLens ? exifLens : auxLens
            out.lens = Media.combineLens(make: lensMake, model: rawModel)
        }
        if !out.hasFilm, let subjectFilm {
            out.hasFilm = true
            out.film = subjectFilm
        }
        if !out.hasRoll, let subjectRoll {
            out.hasRoll = true
            out.roll = subjectRoll
        }
        let cleanedTags = normalizeXmpTags(rawTags)
        if !cleanedTags.isEmpty {
            out.hasTags = true
            out.tags = cleanedTags
        }
        return out
    }

    private static func normalizeXmpTags(_ raw: [String]) -> [String] {
        var list: [String] = []
        var seen = Set<String>()
        for item in raw {
            if isFilmKeyword(item) || isRollKeyword(item) { continue }
            if item.unicodeScalars.contains(where: { CharacterSet.controlCharacters.contains($0) }) { continue }
            let text = item.components(separatedBy: .whitespacesAndNewlines).filter { !$0.isEmpty }.joined(separator: " ")
            if text.isEmpty || text.utf16.count > TagRules.maxLength { continue }
            if seen.insert(text.lowercased()).inserted {
                list.append(text)
                if list.count >= TagRules.maxCount { break }
            }
        }
        return list
    }

    private static func isFilmKeyword(_ raw: String?) -> Bool {
        guard let text = raw?.trimmingCharacters(in: .whitespacesAndNewlines) else { return false }
        return text.lowercased().hasPrefix("film:")
    }

    private static func parseFilmKeyword(_ raw: String?) -> String? {
        guard let text = raw?.trimmingCharacters(in: .whitespacesAndNewlines),
              text.lowercased().hasPrefix("film:") else { return nil }
        return Media.cleanMeta(String(text.dropFirst(5)))
    }

    private static func isRollKeyword(_ raw: String?) -> Bool {
        guard let text = raw?.trimmingCharacters(in: .whitespacesAndNewlines) else { return false }
        return text.lowercased().hasPrefix("roll:")
    }

    private static func parseRollKeyword(_ raw: String?) -> String? {
        guard let text = raw?.trimmingCharacters(in: .whitespacesAndNewlines),
              text.lowercased().hasPrefix("roll:") else { return nil }
        return Media.cleanMeta(String(text.dropFirst(5)))
    }

    private static func setSubjectTags(_ desc: XMLElement, tags: [String]) {
        let cleanTags = normalizeXmpTags(tags)
        var subjectEl: XMLElement? = nil
        var subjectIdx: Int = -1
        for (idx, child) in (desc.children ?? []).enumerated() {
            if let ce = child as? XMLElement, (ce.uri ?? "") == nsDc, (ce.localName ?? "") == "subject" {
                subjectEl = ce
                subjectIdx = idx
                break
            }
        }
        var bagEl: XMLElement? = nil
        if let subjectEl {
            for child in subjectEl.children ?? [] {
                if let ce = child as? XMLElement, (ce.uri ?? "") == nsRdf,
                   (ce.localName == "Bag" || ce.localName == "Seq") {
                    bagEl = ce
                    break
                }
            }
            if let bagEl, let items = bagEl.children {
                for (idx, item) in items.enumerated().reversed() {
                    if let li = item as? XMLElement, (li.uri ?? "") == nsRdf, li.localName == "li",
                       !isFilmKeyword(li.stringValue) && !isRollKeyword(li.stringValue) {
                        bagEl.removeChild(at: idx)
                    }
                }
            }
        }
        if !cleanTags.isEmpty {
            let dcP = ensureNamespace(desc, prefix: "dc", uri: nsDc)
            let rdfP = ensureNamespace(desc, prefix: "rdf", uri: nsRdf)
            let subj: XMLElement
            if let existingSubj = subjectEl {
                subj = existingSubj
            } else {
                subj = XMLElement(name: "\(dcP):subject", uri: nsDc)
                desc.addChild(subj)
            }
            let bag: XMLElement
            if let existingBag = bagEl {
                bag = existingBag
            } else {
                bag = XMLElement(name: "\(rdfP):Bag", uri: nsRdf)
                subj.addChild(bag)
            }
            for tag in cleanTags {
                let li = XMLElement(name: "\(rdfP):li", uri: nsRdf)
                li.stringValue = tag
                bag.addChild(li)
            }
        } else if subjectEl != nil, subjectIdx >= 0 {
            let remainingElems = (bagEl?.children ?? []).filter { $0.kind == .element }
            if remainingElems.isEmpty {
                desc.removeChild(at: subjectIdx)
            }
        }
    }

    private static func setFilmKeyword(_ desc: XMLElement, film: String?) {
        setPrefixedKeyword(desc, prefix: filmKeywordPrefix, value: film, matches: isFilmKeyword)
    }

    private static func setRollKeyword(_ desc: XMLElement, roll: String?) {
        setPrefixedKeyword(desc, prefix: rollKeywordPrefix, value: roll, matches: isRollKeyword)
    }

    private static func setPrefixedKeyword(_ desc: XMLElement, prefix: String, value: String?, matches: (String?) -> Bool) {
        var subjectEl: XMLElement? = nil
        var subjectIdx: Int = -1
        for (idx, child) in (desc.children ?? []).enumerated() {
            if let ce = child as? XMLElement, (ce.uri ?? "") == nsDc, (ce.localName ?? "") == "subject" {
                subjectEl = ce
                subjectIdx = idx
                break
            }
        }
        var bagEl: XMLElement? = nil
        if let subjectEl {
            for child in subjectEl.children ?? [] {
                if let ce = child as? XMLElement, (ce.uri ?? "") == nsRdf,
                   (ce.localName == "Bag" || ce.localName == "Seq") {
                    bagEl = ce
                    break
                }
            }
            if let bagEl, let items = bagEl.children {
                for (idx, item) in items.enumerated().reversed() {
                    if let li = item as? XMLElement, (li.uri ?? "") == nsRdf, li.localName == "li",
                       matches(li.stringValue) {
                        bagEl.removeChild(at: idx)
                    }
                }
            }
        }

        if let value {
            let dcP = ensureNamespace(desc, prefix: "dc", uri: nsDc)
            let rdfP = ensureNamespace(desc, prefix: "rdf", uri: nsRdf)
            let subj: XMLElement
            if let existingSubj = subjectEl {
                subj = existingSubj
            } else {
                subj = XMLElement(name: "\(dcP):subject", uri: nsDc)
                desc.addChild(subj)
            }
            let bag: XMLElement
            if let existingBag = bagEl {
                bag = existingBag
            } else {
                bag = XMLElement(name: "\(rdfP):Bag", uri: nsRdf)
                subj.addChild(bag)
            }
            let li = XMLElement(name: "\(rdfP):li", uri: nsRdf)
            li.stringValue = prefix + value
            bag.addChild(li)
        } else if subjectEl != nil, subjectIdx >= 0 {
            let remainingElems = (bagEl?.children ?? []).filter { $0.kind == .element }
            if remainingElems.isEmpty {
                desc.removeChild(at: subjectIdx)
            }
        }
    }

    private static func ensureNamespace(_ desc: XMLElement, prefix: String, uri: String) -> String {
        if let existing = desc.namespaces?.first(where: { $0.stringValue == uri }), let name = existing.name, !name.isEmpty {
            return name
        }
        var cur: XMLElement? = desc.parent as? XMLElement
        while let el = cur {
            if let existing = el.namespaces?.first(where: { $0.stringValue == uri }), let name = existing.name, !name.isEmpty {
                return name
            }
            cur = el.parent as? XMLElement
        }
        desc.addNamespace(XMLNode.namespace(withName: prefix, stringValue: uri) as! XMLNode)
        return prefix
    }

    private static func removeProperty(_ desc: XMLElement, uri: String, localName: String) {
        if let attrs = desc.attributes {
            for a in attrs where (a.uri ?? "") == uri && (a.localName ?? "") == localName {
                if let name = a.name { desc.removeAttribute(forName: name) }
            }
        }
        if let children = desc.children {
            for (idx, child) in children.enumerated().reversed() {
                if let ce = child as? XMLElement, (ce.uri ?? "") == uri, (ce.localName ?? "") == localName {
                    desc.removeChild(at: idx)
                }
            }
        }
    }

    private static func setAttributeProperty(_ desc: XMLElement, prefix: String, uri: String,
                                             localName: String, value: String) {
        removeProperty(desc, uri: uri, localName: localName)
        let p = ensureNamespace(desc, prefix: prefix, uri: uri)
        let attr = XMLNode.attribute(withName: "\(p):\(localName)", uri: uri, stringValue: value) as! XMLNode
        desc.addAttribute(attr)
    }

    static func mergeXmpData(_ existing: Data?, hasCamera: Bool, camera: String?,
                             hasLens: Bool, lens: String?,
                             hasFilm: Bool = false, film: String? = nil,
                             hasRating: Bool = false, rating: Int = 0,
                             hasTags: Bool = false, tags: [String] = [],
                             embeddedCamera: String?, embeddedLens: String?,
                             allowDelete: Bool = true,
                             hasRoll: Bool = false, roll: String? = nil) throws -> Data? {
        let doc: XMLDocument
        let desc: XMLElement
        var isPhotoDeskOwned = false

        if let existing, !existing.isEmpty {
            guard existing.count <= maxXmpBytes else { throw fail("现有 .xmp 文件过大") }
            guard !containsForbiddenXml(existing) else { throw fail("现有 .xmp 包含不受支持的声明") }
            doc = try XMLDocument(data: existing, options: [.nodePreserveAll])
            if let root = doc.rootElement() {
                let tk = root.attribute(forName: "x:xmptk")?.stringValue ?? ""
                isPhotoDeskOwned = tk == "Photo Desk"
                func findDesc(_ node: XMLNode) -> XMLElement? {
                    if let el = node as? XMLElement, el.localName == "Description", (el.uri ?? "") == nsRdf {
                        return el
                    }
                    for c in node.children ?? [] {
                        if let hit = findDesc(c) { return hit }
                    }
                    return nil
                }
                if let found = findDesc(root) {
                    desc = found
                } else {
                    let rdf = XMLElement(name: "rdf:RDF")
                    rdf.addNamespace(XMLNode.namespace(withName: "rdf", stringValue: nsRdf) as! XMLNode)
                    let d = XMLElement(name: "rdf:Description")
                    d.addAttribute(XMLNode.attribute(withName: "rdf:about", uri: nsRdf, stringValue: "") as! XMLNode)
                    rdf.addChild(d)
                    root.addChild(rdf)
                    desc = d
                }
            } else {
                throw fail("现有 .xmp 文件无效")
            }
        } else {
            isPhotoDeskOwned = true
            let xmpmeta = XMLElement(name: "x:xmpmeta")
            xmpmeta.addNamespace(XMLNode.namespace(withName: "x", stringValue: nsX) as! XMLNode)
            xmpmeta.addAttribute(XMLNode.attribute(withName: "x:xmptk", uri: nsX, stringValue: "Photo Desk") as! XMLNode)
            let rdf = XMLElement(name: "rdf:RDF")
            rdf.addNamespace(XMLNode.namespace(withName: "rdf", stringValue: nsRdf) as! XMLNode)
            let d = XMLElement(name: "rdf:Description")
            d.addAttribute(XMLNode.attribute(withName: "rdf:about", uri: nsRdf, stringValue: "") as! XMLNode)
            rdf.addChild(d)
            xmpmeta.addChild(rdf)
            doc = XMLDocument(rootElement: xmpmeta)
            desc = d
        }

        if hasCamera {
            let cleanCam = Media.cleanMeta(camera)
            if let cleanCam {
                setAttributeProperty(desc, prefix: "tiff", uri: nsTiff, localName: "Model", value: cleanCam)
                if let make = inferCameraMake(cleanCam) {
                    setAttributeProperty(desc, prefix: "tiff", uri: nsTiff, localName: "Make", value: make)
                } else {
                    removeProperty(desc, uri: nsTiff, localName: "Make")
                }
            } else if camera != nil, embeddedCamera != nil {
                // Explicit clear on a RAW whose embedded EXIF had a camera
                setAttributeProperty(desc, prefix: "tiff", uri: nsTiff, localName: "Model", value: "")
                removeProperty(desc, uri: nsTiff, localName: "Make")
            } else {
                removeProperty(desc, uri: nsTiff, localName: "Model")
                removeProperty(desc, uri: nsTiff, localName: "Make")
            }
        }

        if hasLens {
            let cleanLens = Media.cleanMeta(lens)
            if let cleanLens {
                setAttributeProperty(desc, prefix: "exifEX", uri: nsExifEx, localName: "LensModel", value: cleanLens)
                setAttributeProperty(desc, prefix: "aux", uri: nsAux, localName: "Lens", value: cleanLens)
                removeProperty(desc, uri: nsExifEx, localName: "LensMake")
            } else if lens != nil, embeddedLens != nil {
                setAttributeProperty(desc, prefix: "exifEX", uri: nsExifEx, localName: "LensModel", value: "")
                setAttributeProperty(desc, prefix: "aux", uri: nsAux, localName: "Lens", value: "")
                removeProperty(desc, uri: nsExifEx, localName: "LensMake")
            } else {
                removeProperty(desc, uri: nsExifEx, localName: "LensModel")
                removeProperty(desc, uri: nsAux, localName: "Lens")
                removeProperty(desc, uri: nsExifEx, localName: "LensMake")
            }
        }

        if hasFilm {
            if let cleanFilm = Media.cleanMeta(film) {
                setAttributeProperty(desc, prefix: "photodesk", uri: nsPhotoDesk, localName: "Film", value: cleanFilm)
                setFilmKeyword(desc, film: cleanFilm)
            } else {
                removeProperty(desc, uri: nsPhotoDesk, localName: "Film")
                setFilmKeyword(desc, film: nil)
            }
        }

        if hasRoll {
            if let cleanRoll = Media.cleanMeta(roll) {
                setAttributeProperty(desc, prefix: "photodesk", uri: nsPhotoDesk, localName: "Roll", value: cleanRoll)
                setRollKeyword(desc, roll: cleanRoll)
            } else {
                removeProperty(desc, uri: nsPhotoDesk, localName: "Roll")
                setRollKeyword(desc, roll: nil)
            }
        }

        if hasRating {
            let clamped = max(0, min(5, rating))
            if clamped > 0 {
                setAttributeProperty(desc, prefix: "xmp", uri: nsXmp, localName: "Rating", value: "\(clamped)")
            } else {
                removeProperty(desc, uri: nsXmp, localName: "Rating")
            }
        }

        if hasTags {
            setSubjectTags(desc, tags: tags)
        }

        if allowDelete && isPhotoDeskOwned {
            let nonAboutAttrs = (desc.attributes ?? []).filter { !((($0.uri ?? "") == nsRdf) && (($0.localName ?? "") == "about")) }
            let elementChildren = (desc.children ?? []).filter { $0.kind == .element }
            if nonAboutAttrs.isEmpty && elementChildren.isEmpty {
                return nil
            }
        }

        let body = doc.rootElement()?.xmlString(options: [.nodePrettyPrint]) ?? doc.xmlString(options: [.nodePrettyPrint])
        let packet = "<?xpacket begin=\"\u{FEFF}\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n" + body + "\n<?xpacket end=\"w\"?>\n"
        return Data(packet.utf8)
    }

    // MARK: - Atomic Safe File Write

    static func verifyWritable(photoPath: String) throws {
        let dir = dirName(photoPath)
        if access(dir, W_OK) != 0 { throw fail("目录没有写入权限") }
        if isJpegPath(photoPath) {
            if access(photoPath, W_OK) != 0 { throw fail("原图文件只读或没有写入权限") }
        } else if let sidecar = findSidecar(for: photoPath) {
            if access(sidecar, W_OK) != 0 { throw fail("伴随 .xmp 文件只读或没有写入权限") }
        }
    }

    static func writeFileAtomic(_ data: Data, to targetPath: String, preserveModeFrom existingPath: String?) throws {
        let dir = dirName(targetPath)
        let tempPath = (dir == "/" ? "/" : dir + "/") + ".photodesk-meta-" + uuidHex() + ".tmp"
        var mode: mode_t = 0o644
        if let existingPath {
            var st = stat()
            if lstat(existingPath, &st) == 0 { mode = st.st_mode & 0o777 }
        }
        let fd = open(tempPath, O_WRONLY | O_CREAT | O_EXCL, mode)
        if fd < 0 { throw fail(posixReason(errno)) }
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
            unlink(tempPath)
            throw fail(posixReason(code))
        }
        chmod(tempPath, mode)
        if FileManager.default.fileExists(atPath: targetPath) {
            do {
                _ = try FileManager.default.replaceItemAt(URL(fileURLWithPath: targetPath),
                                                          withItemAt: URL(fileURLWithPath: tempPath))
            } catch {
                unlink(tempPath)
                throw fail("替换文件失败：\(error.localizedDescription)")
            }
        } else {
            if rename(tempPath, targetPath) != 0 {
                let err = errno
                unlink(tempPath)
                throw fail(posixReason(err))
            }
        }
    }

    // Applies gear, film, roll, rating & tag metadata write to one photo on disk and returns updated Photo + write kind ("exif" or "xmp").
    static func writePhotoGear(photo: Photo, hasCamera: Bool, camera: String?,
                               hasLens: Bool, lens: String?,
                               hasFilm: Bool = false, film: String? = nil,
                               hasStars: Bool = false, stars: Int = 0,
                               hasTags: Bool = false, tags: [String] = [],
                               hasRoll: Bool = false, roll: String? = nil) throws -> (photo: Photo, kind: String) {
        guard !photo.trashed, !photo.offline else { throw fail("文件离线，请刷新图库") }
        guard let liveStamp = fileStamp(photo.path), liveStamp.matches(photo.stamp) else {
            throw fail("照片已修改或被替换，请刷新图库")
        }
        let normCam = hasCamera ? try GearRules.normalize(camera) : nil
        let normLens = hasLens ? try GearRules.normalize(lens) : nil
        let normFilm = hasFilm ? try GearRules.normalize(film) : nil
        let normRoll = hasRoll ? try GearRules.normalize(roll) : nil
        let normTags = hasTags ? try TagRules.normalize(tags) : []
        var next = photo

        if isJpegPath(photo.path) {
            let original = try Data(contentsOf: URL(fileURLWithPath: photo.path))
            let patched = try patchJpeg(data: original, hasCamera: hasCamera, camera: normCam,
                                        hasLens: hasLens, lens: normLens,
                                        hasFilm: hasFilm, film: normFilm,
                                        hasRating: hasStars, rating: stars,
                                        hasTags: hasTags, tags: normTags,
                                        hasRoll: hasRoll, roll: normRoll)
            try writeFileAtomic(patched, to: photo.path, preserveModeFrom: photo.path)
            guard let updatedStamp = fileStamp(photo.path) else {
                throw fail("写入后无法核对文件状态")
            }
            next.stamp = updatedStamp
            if hasCamera {
                next.info.camera = Media.cleanMeta(normCam)
                next.cameraOverride = nil
            }
            if hasLens {
                next.info.lens = Media.cleanMeta(normLens)
                next.lensOverride = nil
            }
            if hasFilm {
                next.info.film = Media.cleanMeta(normFilm)
                next.filmOverride = nil
            }
            if hasRoll {
                next.info.roll = Media.cleanMeta(normRoll)
                next.rollOverride = nil
            }
            if hasStars { next.stars = max(0, min(5, stars)) }
            if hasTags { next.tags = normTags }
            return (next, "exif")
        } else {
            let sidecarPath = findSidecar(for: photo.path) ?? defaultSidecarPath(for: photo.path)
            let existing = FileManager.default.fileExists(atPath: sidecarPath)
                ? try Data(contentsOf: URL(fileURLWithPath: sidecarPath))
                : nil
            let embedded = (hasCamera || hasLens) ? (try? Media.readEmbeddedGear(path: photo.path)) : nil
            let merged = try mergeXmpData(existing, hasCamera: hasCamera, camera: normCam,
                                          hasLens: hasLens, lens: normLens,
                                          hasFilm: hasFilm, film: normFilm,
                                          hasRating: hasStars, rating: stars,
                                          hasTags: hasTags, tags: normTags,
                                          embeddedCamera: embedded?.camera, embeddedLens: embedded?.lens,
                                          allowDelete: true,
                                          hasRoll: hasRoll, roll: normRoll)
            if let merged {
                try writeFileAtomic(merged, to: sidecarPath, preserveModeFrom: existing != nil ? sidecarPath : nil)
                next.info.xmpStamp = sidecarStamp(sidecarPath)
            } else {
                if FileManager.default.fileExists(atPath: sidecarPath) {
                    try removeFile(at: sidecarPath)
                }
                next.info.xmpStamp = nil
            }
            if hasCamera {
                next.info.camera = normCam == nil ? embedded?.camera : Media.cleanMeta(normCam)
                next.cameraOverride = nil
            }
            if hasLens {
                next.info.lens = normLens == nil ? embedded?.lens : Media.cleanMeta(normLens)
                next.lensOverride = nil
            }
            if hasFilm {
                next.info.film = normFilm == nil ? nil : Media.cleanMeta(normFilm)
                next.filmOverride = nil
            }
            if hasRoll {
                next.info.roll = normRoll == nil ? nil : Media.cleanMeta(normRoll)
                next.rollOverride = nil
            }
            if hasStars { next.stars = max(0, min(5, stars)) }
            if hasTags { next.tags = normTags }
            return (next, "xmp")
        }
    }
}
