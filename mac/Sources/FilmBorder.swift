import Foundation
import CoreGraphics
import CoreText
import AppKit

struct FilmStock {
    let id: String
    let name: String
    let format: String // "135", "120", "darkroom"
    let family: String // "kodak", "cine", "fuji", "ilford", "clean"
    let base: (CGFloat, CGFloat, CGFloat)
    let ink: (CGFloat, CGFloat, CGFloat)
    let glow: Bool
    let topBrand: String
    let botBrand: String
    let botCode: String
    let keykode: String
    let dxType: String // "kodak", "fuji", "ilford", "keykode"
    let tri: String    // "kodak", "fuji", "ilford", "none"
    let topMark: String // "kodakTri", "kodakTri2", "kodakDot", "fujiArrow", "ilfordDots", "none"
    let showNum120: Bool
}

struct FilmStripMetrics {
    let isPortrait: Bool
    let unit: Double
    let rebate: Int
    let side: Int
    let stripW: Int
    let stripH: Int
    let photoX: Int
    let photoY: Int
}

struct FilmCanvasLayout {
    let outW: Int
    let outH: Int
    let stripX: Int
    let stripY: Int
    let stripW: Int
    let stripH: Int
    let photoX: Int
    let photoY: Int
    let photoW: Int
    let photoH: Int
    let gap: Int
    let valid: Bool
    let metrics: FilmStripMetrics
}

enum FilmBorder {
    static let maxCanvasEdge = 12247
    static let maxPixels: Int64 = 150_000_000
    static let defaultFallbackId = "kodak-portra-400"

    private static func rgb(_ hex: UInt32) -> (CGFloat, CGFloat, CGFloat) {
        (CGFloat((hex >> 16) & 0xFF) / 255.0,
         CGFloat((hex >> 8) & 0xFF) / 255.0,
         CGFloat(hex & 0xFF) / 255.0)
    }

    static let stocks: [FilmStock] = [
        // ---- 135 / 35mm ----
        FilmStock(id: "kodak-portra-400", name: "Kodak Portra 400", format: "135", family: "kodak",
                  base: rgb(0x12100e), ink: rgb(0xe7ab3e), glow: true,
                  topBrand: "KODAK 400 PORTRA", botBrand: "KODAK PORTRA 400", botCode: "5006",
                  keykode: "", dxType: "kodak", tri: "kodak", topMark: "none", showNum120: false),
        FilmStock(id: "kodak-portra-160", name: "Kodak Portra 160", format: "135", family: "kodak",
                  base: rgb(0x12100e), ink: rgb(0xe4ad48), glow: true,
                  topBrand: "KODAK 160 PORTRA", botBrand: "KODAK PORTRA 160", botCode: "5005",
                  keykode: "", dxType: "kodak", tri: "kodak", topMark: "none", showNum120: false),
        FilmStock(id: "kodak-portra-800", name: "Kodak Portra 800", format: "135", family: "kodak",
                  base: rgb(0x12100e), ink: rgb(0xeb9f36), glow: true,
                  topBrand: "KODAK 800 PORTRA", botBrand: "KODAK PORTRA 800", botCode: "8808",
                  keykode: "", dxType: "kodak", tri: "kodak", topMark: "none", showNum120: false),
        FilmStock(id: "kodak-gold-200", name: "Kodak Gold 200", format: "135", family: "kodak",
                  base: rgb(0x14110e), ink: rgb(0xec9c30), glow: true,
                  topBrand: "KODAK 200-6", botBrand: "KODAK GB 200-7", botCode: "",
                  keykode: "", dxType: "kodak", tri: "kodak", topMark: "none", showNum120: false),
        FilmStock(id: "kodak-colorplus-200", name: "Kodak ColorPlus 200", format: "135", family: "kodak",
                  base: rgb(0x14110e), ink: rgb(0xe89f38), glow: true,
                  topBrand: "KODAK 200", botBrand: "KODAK COLORPLUS 200", botCode: "",
                  keykode: "", dxType: "kodak", tri: "kodak", topMark: "none", showNum120: false),
        FilmStock(id: "kodak-ultramax-400", name: "Kodak Ultramax 400", format: "135", family: "kodak",
                  base: rgb(0x14110e), ink: rgb(0xee9b2e), glow: true,
                  topBrand: "KODAK 400-8", botBrand: "KODAK GC 400-8", botCode: "",
                  keykode: "", dxType: "kodak", tri: "kodak", topMark: "none", showNum120: false),
        FilmStock(id: "kodak-ektar-100", name: "Kodak Ektar 100", format: "135", family: "kodak",
                  base: rgb(0x11100e), ink: rgb(0xf2bf40), glow: true,
                  topBrand: "KODAK EKTAR 100", botBrand: "EKTAR 100", botCode: "5004",
                  keykode: "", dxType: "kodak", tri: "kodak", topMark: "none", showNum120: false),
        FilmStock(id: "kodak-trix-400", name: "Kodak Tri-X 400", format: "135", family: "kodak",
                  base: rgb(0x111214), ink: rgb(0xd6dae0), glow: false,
                  topBrand: "KODAK 400TX", botBrand: "KODAK SAFETY FILM 5063", botCode: "",
                  keykode: "", dxType: "kodak", tri: "none", topMark: "none", showNum120: false),
        FilmStock(id: "kodak-vision3-500t", name: "Kodak Vision3 500T", format: "135", family: "cine",
                  base: rgb(0x15100f), ink: rgb(0xe79b3c), glow: true,
                  topBrand: "EASTMAN 5219", botBrand: "VISION3 500T", botCode: "5219",
                  keykode: "KJ 5219", dxType: "keykode", tri: "none", topMark: "none", showNum120: false),
        FilmStock(id: "kodak-vision3-250d", name: "Kodak Vision3 250D", format: "135", family: "cine",
                  base: rgb(0x14110e), ink: rgb(0xeab042), glow: true,
                  topBrand: "EASTMAN 5207", botBrand: "VISION3 250D", botCode: "5207",
                  keykode: "KJ 5207", dxType: "keykode", tri: "none", topMark: "none", showNum120: false),
        FilmStock(id: "cinestill-800t", name: "CineStill 800T", format: "135", family: "cine",
                  base: rgb(0x15100f), ink: rgb(0xe8963a), glow: true,
                  topBrand: "CINESTILL 800T", botBrand: "800T TUNGSTEN", botCode: "5219",
                  keykode: "KJ 5219", dxType: "keykode", tri: "none", topMark: "none", showNum120: false),
        FilmStock(id: "cinestill-400d", name: "CineStill 400D", format: "135", family: "cine",
                  base: rgb(0x14110e), ink: rgb(0xe6ae46), glow: true,
                  topBrand: "CINESTILL 400D", botBrand: "400D DYNAMIC", botCode: "5207",
                  keykode: "KJ 5207", dxType: "keykode", tri: "none", topMark: "none", showNum120: false),
        FilmStock(id: "fuji-superia-400", name: "Fujifilm Superia 400", format: "135", family: "fuji",
                  base: rgb(0x0f1310), ink: rgb(0x8ed979), glow: true,
                  topBrand: "SUPERIA 400", botBrand: "FUJI 400", botCode: "CH-12",
                  keykode: "", dxType: "fuji", tri: "fuji", topMark: "none", showNum120: false),
        FilmStock(id: "fuji-c200", name: "Fujifilm C200", format: "135", family: "fuji",
                  base: rgb(0x0f1310), ink: rgb(0x93da7c), glow: true,
                  topBrand: "FUJI 200", botBrand: "FUJICOLOR C200", botCode: "CA-24",
                  keykode: "", dxType: "fuji", tri: "fuji", topMark: "none", showNum120: false),
        FilmStock(id: "fuji-velvia-50", name: "Fujifilm Velvia 50", format: "135", family: "fuji",
                  base: rgb(0x08080a), ink: rgb(0xe8ecf1), glow: false,
                  topBrand: "FUJICHROME RVP50", botBrand: "FUJIFILM", botCode: "RVP 50",
                  keykode: "", dxType: "fuji", tri: "none", topMark: "none", showNum120: false),
        FilmStock(id: "fuji-provia-100f", name: "Fujifilm Provia 100F", format: "135", family: "fuji",
                  base: rgb(0x08080a), ink: rgb(0xe5e9ee), glow: false,
                  topBrand: "FUJICHROME RDPIII", botBrand: "FUJIFILM", botCode: "RDP III",
                  keykode: "", dxType: "fuji", tri: "none", topMark: "none", showNum120: false),
        FilmStock(id: "ilford-hp5-400", name: "Ilford HP5 Plus 400", format: "135", family: "ilford",
                  base: rgb(0x101113), ink: rgb(0xdfe2e7), glow: false,
                  topBrand: "ILFORD HP5 PLUS", botBrand: "ILFORD HP5 PLUS", botCode: "",
                  keykode: "", dxType: "ilford", tri: "ilford", topMark: "none", showNum120: false),
        FilmStock(id: "ilford-delta-400", name: "Ilford Delta 400", format: "135", family: "ilford",
                  base: rgb(0x101113), ink: rgb(0xdfe2e7), glow: false,
                  topBrand: "ILFORD DELTA 400", botBrand: "ILFORD DELTA 400 PRO", botCode: "",
                  keykode: "", dxType: "ilford", tri: "ilford", topMark: "none", showNum120: false),

        // ---- 120 Medium Format ----
        FilmStock(id: "kodak-portra-400-120", name: "Kodak Portra 400 (120)", format: "120", family: "kodak",
                  base: rgb(0x110f0d), ink: rgb(0xe7ab3e), glow: true,
                  topBrand: "KODAK 400 PORTRA", botBrand: "KODAK PORTRA 400", botCode: "",
                  keykode: "", dxType: "kodak", tri: "none", topMark: "kodakTri", showNum120: true),
        FilmStock(id: "kodak-portra-160-120", name: "Kodak Portra 160 (120)", format: "120", family: "kodak",
                  base: rgb(0x110f0d), ink: rgb(0xe4ad48), glow: true,
                  topBrand: "KODAK 160 PORTRA", botBrand: "KODAK PORTRA 160", botCode: "",
                  keykode: "", dxType: "kodak", tri: "none", topMark: "kodakTri", showNum120: true),
        FilmStock(id: "kodak-gold-200-120", name: "Kodak Gold 200 (120)", format: "120", family: "kodak",
                  base: rgb(0x13100d), ink: rgb(0xec9c30), glow: true,
                  topBrand: "KODAK GOLD 200", botBrand: "KODAK GB 200", botCode: "",
                  keykode: "", dxType: "kodak", tri: "none", topMark: "kodakDot", showNum120: true),
        FilmStock(id: "kodak-ektar-100-120", name: "Kodak Ektar 100 (120)", format: "120", family: "kodak",
                  base: rgb(0x110f0d), ink: rgb(0xf2bf40), glow: true,
                  topBrand: "KODAK EKTAR 100", botBrand: "KODAK EKTAR 100", botCode: "",
                  keykode: "", dxType: "kodak", tri: "none", topMark: "kodakTri", showNum120: true),
        FilmStock(id: "kodak-trix-400-120", name: "Kodak Tri-X 400 (120)", format: "120", family: "kodak",
                  base: rgb(0x101113), ink: rgb(0xd6dae0), glow: false,
                  topBrand: "KODAK 400TX", botBrand: "SAFETY FILM 6043", botCode: "",
                  keykode: "", dxType: "kodak", tri: "none", topMark: "kodakTri2", showNum120: true),
        FilmStock(id: "cinestill-800t-120", name: "CineStill 800T (120)", format: "120", family: "cine",
                  base: rgb(0x15100f), ink: rgb(0xe8963a), glow: true,
                  topBrand: "CINESTILL 800T", botBrand: "800T TUNGSTEN 120", botCode: "",
                  keykode: "", dxType: "keykode", tri: "none", topMark: "kodakTri2", showNum120: true),
        FilmStock(id: "fuji-pro-400h-120", name: "Fujifilm Pro 400H (120)", format: "120", family: "fuji",
                  base: rgb(0x0f1210), ink: rgb(0x92db86), glow: true,
                  topBrand: "FUJI PRO 400H", botBrand: "FUJIFILM PRO 400H", botCode: "",
                  keykode: "", dxType: "fuji", tri: "none", topMark: "fujiArrow", showNum120: true),
        FilmStock(id: "fuji-acros-100-120", name: "Fujifilm Acros 100 II (120)", format: "120", family: "fuji",
                  base: rgb(0x0e0f11), ink: rgb(0xe2e5ea), glow: false,
                  topBrand: "NEOPAN 100 ACROS II", botBrand: "FUJIFILM ACROS II", botCode: "",
                  keykode: "", dxType: "fuji", tri: "none", topMark: "fujiArrow", showNum120: true),
        FilmStock(id: "fuji-velvia-50-120", name: "Fujifilm Velvia 50 (120)", format: "120", family: "fuji",
                  base: rgb(0x08080a), ink: rgb(0xe8ecf1), glow: false,
                  topBrand: "FUJICHROME RVP50", botBrand: "FUJIFILM RVP 50", botCode: "",
                  keykode: "", dxType: "fuji", tri: "none", topMark: "fujiArrow", showNum120: true),
        FilmStock(id: "fuji-provia-100f-120", name: "Fujifilm Provia 100F (120)", format: "120", family: "fuji",
                  base: rgb(0x08080a), ink: rgb(0xe5e9ee), glow: false,
                  topBrand: "FUJICHROME RDPIII", botBrand: "FUJIFILM RDP III", botCode: "",
                  keykode: "", dxType: "fuji", tri: "none", topMark: "fujiArrow", showNum120: true),
        FilmStock(id: "ilford-hp5-120", name: "Ilford HP5 Plus (120)", format: "120", family: "ilford",
                  base: rgb(0x0f1012), ink: rgb(0xdfe2e7), glow: false,
                  topBrand: "ILFORD HP5 PLUS", botBrand: "ILFORD HP5 PLUS", botCode: "",
                  keykode: "", dxType: "ilford", tri: "none", topMark: "ilfordDots", showNum120: false),
        FilmStock(id: "ilford-delta-100-120", name: "Ilford Delta 100 (120)", format: "120", family: "ilford",
                  base: rgb(0x0f1012), ink: rgb(0xdfe2e7), glow: false,
                  topBrand: "ILFORD DELTA 100", botBrand: "ILFORD DELTA 100 PRO", botCode: "",
                  keykode: "", dxType: "ilford", tri: "none", topMark: "ilfordDots", showNum120: false),

        // ---- Darkroom ----
        FilmStock(id: "darkroom-clean", name: "极简暗房黑边", format: "darkroom", family: "clean",
                  base: rgb(0x101012), ink: rgb(0xb8bcc4), glow: false,
                  topBrand: "", botBrand: "", botCode: "",
                  keykode: "", dxType: "kodak", tri: "none", topMark: "none", showNum120: false)
    ]

    static let byId: [String: FilmStock] = Dictionary(uniqueKeysWithValues: stocks.map { ($0.id, $0) })

    static func stock(id: String) -> FilmStock? { byId[id] }

    private static func normKey(_ raw: String) -> String {
        let lower = raw.lowercased()
        return lower.unicodeScalars.filter { CharacterSet.alphanumerics.contains($0) }.map(String.init).joined()
    }

    private static func stripFormatToken(_ raw: String) -> String {
        raw.replacingOccurrences(of: #"\(?(?:120|135|35mm)\)?|·\s*(?:120|135)"#, with: "", options: [.regularExpression, .caseInsensitive])
    }

    static func isMediumFormatCamera(_ camera: String?) -> Bool {
        guard let s = Media.cleanMeta(camera) else { return false }
        let pattern = #"\b(rollei|rolleiflex|hasselblad|pentax\s*6[47]|mamiya\s*[67rzb]|bronica|makina|yashica-?mat|gfx(?:\s*\d+[a-z]*)?|gw6|gsw6|ga645|gx680)\b"#
        return s.range(of: pattern, options: [.regularExpression, .caseInsensitive]) != nil
    }

    static func findStock(raw: String, prefer120: Bool) -> FilmStock? {
        guard let text = Media.cleanMeta(raw) else { return nil }
        if let direct = byId[text] { return direct }
        let lower = text.lowercased()
        let explicit120 = lower.range(of: #"\b120\b|\(120\)|·\s*120"#, options: .regularExpression) != nil
        let explicit135 = lower.range(of: #"\b(135|35mm)\b|\(135\)|·\s*135"#, options: .regularExpression) != nil
        let wantFormat = explicit120 ? "120" : explicit135 ? "135" : (prefer120 ? "120" : "135")
        let nk = normKey(stripFormatToken(text))
        guard !nk.isEmpty else { return nil }
        let exact = stocks.filter { normKey(stripFormatToken($0.name)) == nk }
        if !exact.isEmpty {
            return exact.first(where: { $0.format == wantFormat }) ?? exact[0]
        }
        let fuzzy = stocks.filter { s in
            let sn = normKey(stripFormatToken(s.name))
            return sn.contains(nk) || nk.contains(sn)
        }
        if !fuzzy.isEmpty {
            return fuzzy.first(where: { $0.format == wantFormat }) ?? fuzzy[0]
        }
        return nil
    }

    static func buildCustomStock(name: String, prefer120: Bool) -> FilmStock {
        let cleaned = Media.cleanMeta(name) ?? name
        let label = String(cleaned.uppercased().prefix(26))
        let isFuji = cleaned.range(of: #"fuji|superia|velvia|provia|acros|natura|venus"#, options: [.regularExpression, .caseInsensitive]) != nil
        let isIlford = cleaned.range(of: #"ilford|hp5|fp4|delta|xp2|pan\s*f|foma|kentmere|tri-?x|tmax"#, options: [.regularExpression, .caseInsensitive]) != nil
        let isCine = cleaned.range(of: #"cine|vision3|500t|250d|800t|400d|5219|5207"#, options: [.regularExpression, .caseInsensitive]) != nil
        let explicit120 = cleaned.range(of: #"\b120\b|\(120\)|·\s*120"#, options: [.regularExpression, .caseInsensitive]) != nil
        let explicit135 = cleaned.range(of: #"\b(135|35mm)\b|\(135\)|·\s*135"#, options: [.regularExpression, .caseInsensitive]) != nil
        let format = explicit120 ? "120" : explicit135 ? "135" : (prefer120 ? "120" : "135")
        let family = isCine ? "cine" : isFuji ? "fuji" : isIlford ? "ilford" : "kodak"
        return FilmStock(
            id: "custom:" + normKey(cleaned) + ":" + format,
            name: cleaned,
            format: format,
            family: family,
            base: isFuji ? rgb(0x0f1310) : isIlford ? rgb(0x101113) : rgb(0x12100e),
            ink: isFuji ? rgb(0x8ed979) : isIlford ? rgb(0xdfe2e7) : rgb(0xe7ab3e),
            glow: !isIlford,
            topBrand: label,
            botBrand: label,
            botCode: "",
            keykode: isCine ? "KJ 5219" : "",
            dxType: isCine ? "keykode" : isFuji ? "fuji" : isIlford ? "ilford" : "kodak",
            tri: isIlford ? "ilford" : isFuji ? "fuji" : isCine ? "none" : "kodak",
            topMark: isFuji ? "fujiArrow" : isIlford ? "ilfordDots" : "kodakTri",
            showNum120: !isIlford
        )
    }

    static func resolveStock(photo: Photo, options: FrameOptions) -> FilmStock {
        let fallback = byId[options.filmFallback] ?? byId[defaultFallbackId]!
        if options.filmStock != "auto" {
            return byId[options.filmStock] ?? fallback
        }
        let effFilm: String? = photo.filmOverride != nil
            ? (photo.filmOverride!.isEmpty ? nil : photo.filmOverride)
            : photo.info.film
        guard let recorded = Media.cleanMeta(effFilm) else { return fallback }
        let effCam: String? = photo.cameraOverride != nil
            ? (photo.cameraOverride!.isEmpty ? nil : photo.cameraOverride)
            : photo.info.camera
        let w = photo.info.width, h = photo.info.height
        let isSquare = w > 0 && h > 0 && Double(abs(w - h)) / Double(max(w, h)) < 0.08
        let prefer120 = isMediumFormatCamera(effCam) || isSquare
        return findStock(raw: recorded, prefer120: prefer120) ?? buildCustomStock(name: recorded, prefer120: prefer120)
    }

    // MARK: - Exact Geometry (mirrors design/film.js)

    static func stripMetrics(photoW: Int, photoH: Int, stock: FilmStock) -> FilmStripMetrics {
        if stock.format == "135" {
            let isPortrait = photoH > photoW
            let shortSide = Double(isPortrait ? photoW : photoH)
            let unit = shortSide / 24.0
            let rebate = max(4, Int((5.50 * unit).rounded()))
            let side = max(2, Int((1.00 * unit).rounded()))
            let stripW = isPortrait ? (photoW + 2 * rebate) : (photoW + 2 * side)
            let stripH = isPortrait ? (photoH + 2 * side) : (photoH + 2 * rebate)
            return FilmStripMetrics(isPortrait: isPortrait, unit: unit, rebate: rebate, side: side,
                                    stripW: stripW, stripH: stripH,
                                    photoX: isPortrait ? rebate : side, photoY: isPortrait ? side : rebate)
        }
        if stock.format == "120" {
            let unit = Double(min(photoW, photoH)) / 56.0
            let rebate = max(6, Int((3.50 * unit).rounded()))
            let side = max(4, Int((2.60 * unit).rounded()))
            return FilmStripMetrics(isPortrait: false, unit: unit, rebate: rebate, side: side,
                                    stripW: photoW + 2 * side, stripH: photoH + 2 * rebate,
                                    photoX: side, photoY: rebate)
        }
        let b = max(6, Int((Double(min(photoW, photoH)) * 0.048).rounded()))
        return FilmStripMetrics(isPortrait: false, unit: Double(min(photoW, photoH)) / 56.0,
                                rebate: b, side: b, stripW: photoW + 2 * b, stripH: photoH + 2 * b,
                                photoX: b, photoY: b)
    }

    static func measureCanvas(srcW: Int, srcH: Int, stock: FilmStock, options: FrameOptions) -> FilmCanvasLayout? {
        guard srcW > 0, srcH > 0 else { return nil }
        let original = options.original
        let mounted = options.filmMount != "raw"
        let margin = mounted ? options.margin : 0
        let rawM = stripMetrics(photoW: srcW, photoH: srcH, stock: stock)

        if !mounted {
            let pW: Int
            let pH: Int
            if original {
                pW = srcW; pH = srcH
            } else {
                let longest = Double(max(rawM.stripW, rawM.stripH))
                let scale = Double(options.size) / longest
                pW = max(1, Int((Double(srcW) * scale).rounded()))
                pH = max(1, Int((Double(srcH) * scale).rounded()))
            }
            let m = stripMetrics(photoW: pW, photoH: pH, stock: stock)
            let valid = m.stripW > 0 && m.stripH > 0 &&
                Int64(m.stripW) * Int64(m.stripH) <= maxPixels &&
                max(m.stripW, m.stripH) <= maxCanvasEdge
            return FilmCanvasLayout(outW: m.stripW, outH: m.stripH, stripX: 0, stripY: 0,
                                    stripW: m.stripW, stripH: m.stripH,
                                    photoX: m.photoX, photoY: m.photoY, photoW: pW, photoH: pH,
                                    gap: 0, valid: valid, metrics: m)
        }

        let stripLongest = max(rawM.stripW, rawM.stripH)
        let canvasSize: Int
        let gap: Int
        var pW: Int
        var pH: Int
        if original {
            let denom = Double(100 - 2 * margin)
            gap = Int((Double(stripLongest) * Double(margin) / denom).rounded())
            canvasSize = stripLongest + 2 * gap
            pW = srcW; pH = srcH
        } else {
            canvasSize = options.size
            gap = Int((Double(canvasSize) * Double(margin) / 100.0).rounded())
            let edge = canvasSize - 2 * gap
            guard edge > 0 else { return nil }
            let scale = Double(edge) / Double(stripLongest)
            pW = max(1, Int((Double(srcW) * scale).rounded()))
            pH = max(1, Int((Double(srcH) * scale).rounded()))
        }
        var m = stripMetrics(photoW: pW, photoH: pH, stock: stock)
        if !original && (m.stripW > canvasSize || m.stripH > canvasSize) {
            let adj = min(Double(canvasSize) / Double(m.stripW), Double(canvasSize) / Double(m.stripH))
            pW = max(1, Int(floor(Double(pW) * adj)))
            pH = max(1, Int(floor(Double(pH) * adj)))
            m = stripMetrics(photoW: pW, photoH: pH, stock: stock)
        }
        let stripX = (canvasSize - m.stripW) / 2
        let stripY = (canvasSize - m.stripH) / 2
        let valid = canvasSize > 0 && canvasSize <= maxCanvasEdge &&
            Int64(canvasSize) * Int64(canvasSize) <= maxPixels && stripX >= 0 && stripY >= 0
        return FilmCanvasLayout(outW: canvasSize, outH: canvasSize, stripX: stripX, stripY: stripY,
                                stripW: m.stripW, stripH: m.stripH,
                                photoX: stripX + m.photoX, photoY: stripY + m.photoY,
                                photoW: pW, photoH: pH, gap: gap, valid: valid, metrics: m)
    }

    // MARK: - CoreGraphics + CoreText Rendering

    private static func makeFont(family: String, size: CGFloat) -> CTFont {
        let names: [String]
        switch family {
        case "kodak", "cine":
            names = ["DINCondensed-Bold", "AvenirNextCondensed-DemiBold", "HelveticaNeue-CondensedBold"]
        case "fuji":
            names = ["DINAlternate-Bold", "HelveticaNeue-Medium"]
        default:
            names = ["HelveticaNeue-Bold"]
        }
        for name in names {
            if let ns = NSFont(name: name, size: size) {
                return ns as CTFont
            }
        }
        return NSFont.boldSystemFont(ofSize: size) as CTFont
    }

    private static func roundedRectPath(_ rect: CGRect, radius: CGFloat) -> CGPath {
        let r = min(radius, min(rect.width, rect.height) / 2.0)
        return CGPath(roundedRect: rect, cornerWidth: r, cornerHeight: r, transform: nil)
    }

    private static func drawTriangle(_ ctx: CGContext, x: CGFloat, cy: CGFloat, size: CGFloat, color: CGColor) {
        ctx.setFillColor(color)
        ctx.beginPath()
        ctx.move(to: CGPoint(x: x, y: cy - size * 0.52))
        ctx.addLine(to: CGPoint(x: x + size, y: cy))
        ctx.addLine(to: CGPoint(x: x, y: cy + size * 0.52))
        ctx.closePath()
        ctx.fillPath()
    }

    private enum Align { case left, center, right }

    private static func drawText(_ ctx: CGContext, _ text: String, x: CGFloat, baselineY: CGFloat,
                                 font: CTFont, color: CGColor, align: Align) {
        guard !text.isEmpty else { return }
        let attrs: [NSAttributedString.Key: Any] = [
            NSAttributedString.Key(kCTFontAttributeName as String): font,
            NSAttributedString.Key(kCTForegroundColorAttributeName as String): color
        ]
        let attrStr = NSAttributedString(string: text, attributes: attrs)
        let line = CTLineCreateWithAttributedString(attrStr)
        let width = CGFloat(CTLineGetTypographicBounds(line, nil, nil, nil))
        let drawX: CGFloat
        switch align {
        case .left: drawX = x
        case .center: drawX = x - width / 2.0
        case .right: drawX = x - width
        }
        ctx.saveGState()
        ctx.translateBy(x: drawX, y: baselineY)
        ctx.scaleBy(x: 1, y: -1)
        ctx.textMatrix = .identity
        ctx.textPosition = .zero
        CTLineDraw(line, ctx)
        ctx.restoreGState()
    }

    private static func drawDxBarcode(_ ctx: CGContext, type: String, startX: CGFloat, yTop: CGFloat,
                                      unit: CGFloat, color: CGColor) {
        ctx.setFillColor(color)
        if type == "keykode" {
            let widths: [CGFloat] = [0.22, 0.48, 0.20, 0.22, 0.62, 0.24, 0.20, 0.44, 0.22, 0.56, 0.20, 0.34, 0.22, 0.50, 0.20, 0.28]
            var x = startX
            ctx.setAlpha(0.88)
            for w in widths {
                ctx.fill(CGRect(x: x, y: yTop, width: w * unit, height: 0.92 * unit))
                x += (w + 0.18) * unit
            }
            ctx.setAlpha(1)
            return
        }
        let count = type == "ilford" ? 12 : 14
        let step = 0.66 * unit
        let bits = type == "fuji"
            ? [1, 0, 1, 1, 0, 1, 0, 0, 1, 1, 0, 1, 0, 1]
            : [1, 1, 0, 1, 0, 1, 1, 0, 1, 0, 0, 1, 1, 0]
        for i in 0..<count {
            let x = startX + CGFloat(i) * step
            ctx.setAlpha(0.82)
            ctx.fill(CGRect(x: x, y: yTop, width: 0.32 * unit, height: 0.30 * unit))
            if bits[i % bits.count] == 1 {
                let joined = bits[(i + 1) % bits.count] == 1 && i < count - 1
                ctx.setAlpha(0.88)
                ctx.fill(CGRect(x: x, y: yTop + 0.44 * unit, width: (joined ? 0.64 : 0.38) * unit, height: 0.38 * unit))
            }
        }
        ctx.setAlpha(1)
    }

    static func render(image: CGImage, layout: FilmCanvasLayout, stock: FilmStock,
                       options: FrameOptions, frameNumber: Int) throws -> CGImage {
        guard layout.valid else {
            throw fail("原图画布过大，请减小边距或选择固定尺寸")
        }
        let colorSpace = CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()
        guard let ctx = CGContext(data: nil, width: layout.outW, height: layout.outH,
                                  bitsPerComponent: 8, bytesPerRow: 0, space: colorSpace,
                                  bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else {
            throw fail("画布过大，无法分配内存")
        }
        // Flip into top-down coordinate space (y=0 at top, growing downward) to match Canvas 2D identically.
        ctx.translateBy(x: 0, y: CGFloat(layout.outH))
        ctx.scaleBy(x: 1, y: -1)

        let mounted = options.filmMount != "raw"
        let isBlackBg = options.background == "black"
        let showNumbers = options.filmNumbers != "hide"
        let showNotch = options.filmNotch && stock.format == "120"

        if mounted {
            if isBlackBg {
                ctx.setFillColor(CGColor(colorSpace: colorSpace, components: [0.043, 0.043, 0.047, 1])!)
            } else {
                ctx.setFillColor(CGColor(colorSpace: colorSpace, components: [1, 1, 1, 1])!)
            }
            ctx.fill(CGRect(x: 0, y: 0, width: layout.outW, height: layout.outH))
        }

        let baseColor = CGColor(colorSpace: colorSpace, components: [stock.base.0, stock.base.1, stock.base.2, 1])!
        let inkColor = CGColor(colorSpace: colorSpace, components: [stock.ink.0, stock.ink.1, stock.ink.2, 1])!

        // Film strip base with subtle paper shadow when mounted on white
        ctx.saveGState()
        if mounted && !isBlackBg {
            let shadowCol = CGColor(colorSpace: colorSpace, components: [0, 0, 0, 0.16])!
            ctx.setShadow(offset: CGSize(width: 0, height: -max(1, CGFloat(layout.outW) * 0.002)),
                          blur: max(4, CGFloat(layout.outW) * 0.008), color: shadowCol)
        }
        ctx.setFillColor(baseColor)
        ctx.fill(CGRect(x: layout.stripX, y: layout.stripY, width: layout.stripW, height: layout.stripH))
        ctx.restoreGState()

        // Photo drawn right-side-up inside rounded film gate
        let unit = CGFloat(layout.metrics.unit)
        let gateRadius = max(1, unit * (stock.format == "135" ? 0.26 : 0.36))
        let photoRect = CGRect(x: layout.photoX, y: layout.photoY, width: layout.photoW, height: layout.photoH)
        let gatePath = roundedRectPath(photoRect, radius: gateRadius)

        ctx.saveGState()
        ctx.addPath(gatePath)
        ctx.clip()
        ctx.interpolationQuality = .high
        ctx.translateBy(x: photoRect.minX, y: photoRect.maxY)
        ctx.scaleBy(x: 1, y: -1)
        ctx.draw(image, in: CGRect(x: 0, y: 0, width: photoRect.width, height: photoRect.height))
        ctx.restoreGState()

        ctx.saveGState()
        ctx.addPath(gatePath)
        ctx.setStrokeColor(CGColor(colorSpace: colorSpace, components: [0, 0, 0, 0.48])!)
        ctx.setLineWidth(max(1, unit * 0.16))
        ctx.strokePath()
        ctx.restoreGState()

        if stock.format == "darkroom" {
            guard let out = ctx.makeImage() else { throw fail("无法生成胶片边框图片") }
            return out
        }

        let isKodak = stock.family == "kodak" || stock.family == "cine"

        if stock.format == "135" {
            ctx.saveGState()
            let sw: CGFloat
            let sh: CGFloat
            if layout.metrics.isPortrait {
                ctx.translateBy(x: CGFloat(layout.stripX + layout.stripW), y: CGFloat(layout.stripY))
                ctx.rotate(by: .pi / 2.0)
                sw = CGFloat(layout.stripH)
                sh = CGFloat(layout.stripW)
            } else {
                ctx.translateBy(x: CGFloat(layout.stripX), y: CGFloat(layout.stripY))
                sw = CGFloat(layout.stripW)
                sh = CGFloat(layout.stripH)
            }

            // KS-1870 Sprocket holes (1.98 x 2.79 mm, pitch 4.75 mm, rx 0.51 mm)
            let pitch = 4.75 * unit
            let hw = 1.98 * unit
            let hh = 2.79 * unit
            let hr = 0.51 * unit
            let holeCount = max(4, Int((sw / pitch).rounded()))
            let startX = (sw - CGFloat(holeCount) * pitch) / 2.0 + (pitch - hw) / 2.0
            let topY = 2.01 * unit
            let botY = sh - 2.01 * unit - hh

            let holeFill: CGColor
            let holeStroke: CGColor
            if !mounted {
                holeFill = CGColor(colorSpace: colorSpace, components: [0.902, 0.902, 0.890, 1])!
                holeStroke = CGColor(colorSpace: colorSpace, components: [0, 0, 0, 0.22])!
            } else if isBlackBg {
                holeFill = CGColor(colorSpace: colorSpace, components: [0.114, 0.114, 0.125, 1])!
                holeStroke = CGColor(colorSpace: colorSpace, components: [1, 1, 1, 0.09])!
            } else {
                holeFill = CGColor(colorSpace: colorSpace, components: [1, 1, 1, 1])!
                holeStroke = CGColor(colorSpace: colorSpace, components: [0, 0, 0, 0.16])!
            }

            ctx.setLineWidth(max(0.75, 0.10 * unit))
            for i in 0..<holeCount {
                let hx = startX + CGFloat(i) * pitch
                for hy in [topY, botY] {
                    let path = roundedRectPath(CGRect(x: hx, y: hy, width: hw, height: hh), radius: hr)
                    ctx.addPath(path)
                    ctx.setFillColor(holeFill)
                    ctx.fillPath()
                    ctx.addPath(path)
                    ctx.setStrokeColor(holeStroke)
                    ctx.strokePath()
                }
            }

            // Edge markings + emulsion halation glow
            ctx.saveGState()
            if stock.glow {
                ctx.setShadow(offset: .zero, blur: max(1, 0.26 * unit), color: inkColor)
            }
            let fs = (isKodak ? 1.32 : (stock.family == "fuji" ? 1.04 : 1.02)) * unit
            let topFont = makeFont(family: stock.family, size: fs)
            let botFont = makeFont(family: stock.family, size: fs * 0.94)
            let topBase = 1.50 * unit
            let botBase = sh - 0.72 * unit
            let padX = 1.8 * unit
            let numStr = String(max(0, frameNumber))

            if stock.family == "cine" {
                drawText(ctx, stock.topBrand, x: padX, baselineY: topBase, font: topFont, color: inkColor, align: .left)
                if showNumbers {
                    let feet = String(format: "%04d", 420 + frameNumber / 2)
                    let fr = String(format: "%02d", (frameNumber * 8) % 16)
                    let kk = (stock.keykode.isEmpty ? "KJ 5219" : stock.keykode) + " " + feet + "+" + fr
                    drawText(ctx, kk, x: sw - padX, baselineY: topBase, font: topFont, color: inkColor, align: .right)
                }
            } else {
                drawText(ctx, stock.topBrand, x: sw / 2.0, baselineY: topBase, font: topFont, color: inkColor, align: .center)
                if showNumbers {
                    let x1 = sw * 0.25
                    let x2 = sw * 0.75
                    drawText(ctx, numStr, x: x1, baselineY: topBase, font: topFont, color: inkColor, align: .center)
                    drawText(ctx, numStr + "A", x: x2, baselineY: topBase, font: topFont, color: inkColor, align: .center)
                    let triS = 0.68 * unit
                    let triY = 1.14 * unit
                    if stock.tri == "kodak" || stock.tri == "ilford" {
                        drawTriangle(ctx, x: x1 - 1.95 * unit, cy: triY, size: triS, color: inkColor)
                    }
                    if stock.tri == "kodak" || stock.tri == "fuji" {
                        drawTriangle(ctx, x: x2 - 2.25 * unit, cy: triY, size: triS, color: inkColor)
                    }
                }
            }

            drawText(ctx, stock.botBrand, x: padX, baselineY: botBase, font: botFont, color: inkColor, align: .left)
            let dxStart = stock.botCode.isEmpty ? sw * 0.70 : sw * 0.54
            drawDxBarcode(ctx, type: stock.dxType, startX: dxStart, yTop: sh - 1.58 * unit, unit: unit, color: inkColor)
            if !stock.botCode.isEmpty {
                drawText(ctx, stock.botCode, x: sw - padX, baselineY: botBase, font: botFont, color: inkColor, align: .right)
            }
            ctx.restoreGState()
            ctx.restoreGState()
        } else if stock.format == "120" {
            ctx.saveGState()
            ctx.translateBy(x: CGFloat(layout.stripX), y: CGFloat(layout.stripY))
            let sw = CGFloat(layout.stripW)
            let sh = CGFloat(layout.stripH)
            if stock.glow {
                ctx.setShadow(offset: .zero, blur: max(1, 0.34 * unit), color: inkColor)
            }
            let fs = (isKodak ? 2.15 : (stock.family == "fuji" ? 1.65 : 1.62)) * unit
            let topFont = makeFont(family: stock.family, size: fs)
            let botFont = makeFont(family: stock.family, size: fs * 0.96)
            let numFont = makeFont(family: stock.family, size: (isKodak ? 2.55 : 2.05) * unit)
            let padX = 3.2 * unit
            let topBase = 2.55 * unit
            let botBase = sh - 1.05 * unit

            drawText(ctx, stock.topBrand, x: padX, baselineY: topBase, font: topFont, color: inkColor, align: .left)

            let cy = 1.88 * unit
            ctx.setFillColor(inkColor)
            switch stock.topMark {
            case "kodakTri":
                for dx: CGFloat in [12.7, 9.9, 7.1] {
                    drawTriangle(ctx, x: sw - dx * unit, cy: cy, size: 1.35 * unit, color: inkColor)
                }
            case "kodakTri2":
                for dx: CGFloat in [9.9, 7.1] {
                    drawTriangle(ctx, x: sw - dx * unit, cy: cy, size: 1.35 * unit, color: inkColor)
                }
            case "kodakDot":
                for dx: CGFloat in [8.8, 6.3] {
                    let r = 0.62 * unit
                    ctx.fillEllipse(in: CGRect(x: sw - dx * unit - r, y: cy - r, width: 2 * r, height: 2 * r))
                }
            case "ilfordDots":
                for dx: CGFloat in [13.0, 9.2, 5.4] {
                    let r = 0.34 * unit
                    ctx.fillEllipse(in: CGRect(x: sw - dx * unit - r, y: cy - r, width: 2 * r, height: 2 * r))
                }
            case "fujiArrow":
                drawTriangle(ctx, x: sw - (showNumbers ? 10.8 : 5.8) * unit, cy: cy, size: 1.35 * unit, color: inkColor)
                if showNumbers {
                    drawText(ctx, String(format: "%02d", max(0, frameNumber)), x: sw - padX, baselineY: topBase,
                             font: topFont, color: inkColor, align: .right)
                }
            default:
                break
            }

            if stock.showNum120 && showNumbers {
                let numLabel = stock.family == "fuji" ? String(format: "%02d", max(0, frameNumber)) : String(max(0, frameNumber))
                drawText(ctx, numLabel, x: padX, baselineY: botBase + 0.12 * unit, font: numFont, color: inkColor, align: .left)
                drawText(ctx, stock.botBrand, x: sw - padX, baselineY: botBase, font: botFont, color: inkColor, align: .right)
            } else {
                drawText(ctx, stock.botBrand, x: sw / 2.0, baselineY: botBase, font: botFont, color: inkColor, align: .center)
            }
            ctx.restoreGState()

            if showNotch {
                ctx.saveGState()
                ctx.setFillColor(baseColor)
                let gx = CGFloat(layout.photoX) - 0.05 * unit
                for frac: CGFloat in [0.22, 0.26] {
                    let ny = CGFloat(layout.photoY) + CGFloat(layout.photoH) * frac
                    ctx.beginPath()
                    ctx.move(to: CGPoint(x: gx, y: ny - 0.65 * unit))
                    ctx.addLine(to: CGPoint(x: gx + 0.82 * unit, y: ny))
                    ctx.addLine(to: CGPoint(x: gx, y: ny + 0.65 * unit))
                    ctx.closePath()
                    ctx.fillPath()
                }
                ctx.restoreGState()
            }
        }

        guard let out = ctx.makeImage() else { throw fail("无法生成胶片边框图片") }
        return out
    }
}
