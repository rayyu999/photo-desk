import Foundation
import CoreGraphics
import CoreText
import AppKit

struct ContactSheetLayout {
    let outW: Int
    let outH: Int
    let outerPadX: CGFloat
    let contentW: CGFloat
    let topPad: CGFloat
    let headerH: CGFloat
    let footerH: CGFloat
    let cols: Int
    let numRows: Int
    let unit: CGFloat
    let gateUnitsW: CGFloat
    let gateUnitsH: CGFloat
    let gapUnits: CGFloat
    let endUnits: CGFloat
    let rebateUnits: CGFloat
    let stripH: CGFloat
    let stripGap: CGFloat
    let gateW: CGFloat
    let gateH: CGFloat
}

enum ContactSheet {
    static let maxHeight = 16000
    static let maxPixels: Int64 = 150_000_000

    static func resolveStock(photos: [Photo], options: ContactSheetOptions) -> FilmStock {
        let fallback = FilmBorder.byId[options.filmFallback] ?? FilmBorder.byId[FilmBorder.defaultFallbackId]!
        if options.filmStock != "auto" {
            return FilmBorder.byId[options.filmStock] ?? fallback
        }
        var filmCounts: [String: (raw: String, count: Int)] = [:]
        var mediumCamCount = 0
        var camTotal = 0
        var aspects: [Double] = []
        for p in photos {
            let effFilm = p.filmOverride != nil ? (p.filmOverride!.isEmpty ? nil : p.filmOverride) : p.info.film
            if let f = Media.cleanMeta(effFilm) {
                let k = f.uppercased()
                filmCounts[k] = (f, (filmCounts[k]?.count ?? 0) + 1)
            }
            let effCam = p.cameraOverride != nil ? (p.cameraOverride!.isEmpty ? nil : p.cameraOverride) : p.info.camera
            if let c = Media.cleanMeta(effCam) {
                camTotal += 1
                if FilmBorder.isMediumFormatCamera(c) { mediumCamCount += 1 }
            }
            if p.info.width > 0 && p.info.height > 0 {
                let a = Double(max(p.info.width, p.info.height)) / Double(min(p.info.width, p.info.height))
                aspects.append(a)
            }
        }
        let chosenFilm = Media.cleanMeta(options.film) ?? filmCounts.values.max(by: { $0.count < $1.count })?.raw
        guard let recorded = chosenFilm else { return fallback }
        aspects.sort()
        let medAspect = aspects.isEmpty ? 1.5 : aspects[aspects.count / 2]
        let prefer120 = (camTotal > 0 && mediumCamCount * 2 >= camTotal) || medAspect < 1.12
        return FilmBorder.findStock(raw: recorded, prefer120: prefer120)
            ?? FilmBorder.buildCustomStock(name: recorded, prefer120: prefer120)
    }

    static func medianRatio120(photos: [Photo]) -> Double {
        var ratios = photos.compactMap { p -> Double? in
            guard p.info.width > 0, p.info.height > 0 else { return nil }
            return Double(max(p.info.width, p.info.height)) / Double(min(p.info.width, p.info.height))
        }
        if ratios.isEmpty { return 1.0 }
        ratios.sort()
        let med = ratios[ratios.count / 2]
        if med < 1.12 { return 1.0 }
        if med < 1.42 { return 1.25 }
        return 1.50
    }

    static func measureLayout(photoCount: Int, stock: FilmStock, ratio120: Double,
                              options: ContactSheetOptions) -> ContactSheetLayout {
        let count = max(1, photoCount)
        let cols: Int
        if stock.format == "120" {
            cols = max(3, min(4, options.columns))
        } else {
            cols = max(4, min(6, options.columns))
        }
        let gateUnitsW: Double
        let gateUnitsH: Double
        let gapUnits: Double
        let endUnits: Double
        let rebateUnits: Double
        let stripUnitsH: Double
        if stock.format == "135" {
            gateUnitsW = 36.0; gateUnitsH = 24.0; gapUnits = 2.0; endUnits = 2.0; rebateUnits = 5.50
            stripUnitsH = 35.0
        } else if stock.format == "120" {
            gateUnitsW = 56.0 * ratio120; gateUnitsH = 56.0; gapUnits = 4.0; endUnits = 4.0; rebateUnits = 3.50
            stripUnitsH = 63.0
        } else {
            gateUnitsW = 36.0; gateUnitsH = 24.0; gapUnits = 2.4; endUnits = 2.4; rebateUnits = 3.20
            stripUnitsH = 30.4
        }
        let fullStripUnitsW = Double(cols) * gateUnitsW + Double(max(0, cols - 1)) * gapUnits + 2.0 * endUnits
        let numRows = (count + cols - 1) / cols

        func build(forWidth canvasW: Int) -> ContactSheetLayout {
            let cw = Double(canvasW)
            let outerPadX = max(24.0, (cw * 0.044).rounded())
            let contentW = cw - 2.0 * outerPadX
            let unit = contentW / fullStripUnitsW
            let stripH = max(20.0, (stripUnitsH * unit).rounded())
            let stripGap = max(8.0, (stripH * 0.22).rounded())
            let topPad = max(24.0, (cw * 0.038).rounded())
            let headerH = options.showHeader ? max(48.0, (cw * 0.064).rounded()) : 0.0
            let footerH = max(32.0, (cw * 0.038).rounded())
            let stripsTotalH = Double(numRows) * stripH + Double(max(0, numRows - 1)) * stripGap
            let outH = Int((topPad + headerH + stripsTotalH + footerH).rounded())
            return ContactSheetLayout(
                outW: canvasW, outH: outH,
                outerPadX: CGFloat(outerPadX), contentW: CGFloat(contentW),
                topPad: CGFloat(topPad), headerH: CGFloat(headerH), footerH: CGFloat(footerH),
                cols: cols, numRows: numRows, unit: CGFloat(unit),
                gateUnitsW: CGFloat(gateUnitsW), gateUnitsH: CGFloat(gateUnitsH),
                gapUnits: CGFloat(gapUnits), endUnits: CGFloat(endUnits), rebateUnits: CGFloat(rebateUnits),
                stripH: CGFloat(stripH), stripGap: CGFloat(stripGap),
                gateW: CGFloat(gateUnitsW * unit), gateH: CGFloat(gateUnitsH * unit)
            )
        }

        let initial = build(forWidth: options.width)
        let pixels = Int64(initial.outW) * Int64(initial.outH)
        if initial.outH <= maxHeight && pixels <= maxPixels { return initial }
        let hScale = Double(maxHeight) / Double(initial.outH)
        let pScale = sqrt(Double(maxPixels) / Double(pixels))
        let scale = min(hScale, pScale) * 0.99
        let clampedW = max(800, Int(floor(Double(initial.outW) * scale)))
        return build(forWidth: clampedW)
    }

    private static func makeSansFont(size: CGFloat, bold: Bool) -> CTFont {
        let names = bold
            ? ["PingFangSC-Semibold", "HelveticaNeue-Bold", "Arial-BoldMT"]
            : ["PingFangSC-Regular", "HelveticaNeue", "ArialMT"]
        for name in names {
            if let ns = NSFont(name: name, size: size) { return ns as CTFont }
        }
        return (bold ? NSFont.boldSystemFont(ofSize: size) : NSFont.systemFont(ofSize: size)) as CTFont
    }

    private static func sanitizeFileStem(_ raw: String) -> String {
        let forbidden = CharacterSet(charactersIn: "/:\\*?\"<>|\0\n\r\t")
        let cleaned = raw.unicodeScalars.map { forbidden.contains($0) ? "_" : String($0) }.joined()
            .trimmingCharacters(in: CharacterSet(charactersIn: " ."))
        return FrameExport.truncatedStem(cleaned.isEmpty ? "胶片全览" : cleaned)
    }

    static func write(photos: [Photo], directory: String, options: ContactSheetOptions,
                      progress: (Int, Int) -> Void, cancel: () -> Bool) throws -> String {
        try options.validate()
        guard !photos.isEmpty else { throw fail("请至少选择一张照片") }
        if cancel() { throw fail("已停止") }
        guard isDirectoryPath(directory) else { throw FrameDirectoryError(message: "导出文件夹不存在或不可用") }

        let stock = resolveStock(photos: photos, options: options)
        let ratio120 = stock.format == "120" ? medianRatio120(photos: photos) : 1.0
        let layout = measureLayout(photoCount: photos.count, stock: stock, ratio120: ratio120, options: options)
        let colorSpace = CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()
        guard let ctx = CGContext(data: nil, width: layout.outW, height: layout.outH,
                                  bitsPerComponent: 8, bytesPerRow: 0, space: colorSpace,
                                  bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else {
            throw fail("全览图画布过大，请降低输出宽度后重试")
        }

        // Flip to top-down coordinates matching HTML5 Canvas 2D.
        ctx.translateBy(x: 0, y: CGFloat(layout.outH))
        ctx.scaleBy(x: 1, y: -1)

        let isBlackPaper = options.paper != "white"
        let paperCol = isBlackPaper
            ? CGColor(colorSpace: colorSpace, components: [0.067, 0.071, 0.078, 1])!
            : CGColor(colorSpace: colorSpace, components: [0.969, 0.969, 0.961, 1])!
        ctx.setFillColor(paperCol)
        ctx.fill(CGRect(x: 0, y: 0, width: layout.outW, height: layout.outH))

        let titleCol = isBlackPaper
            ? CGColor(colorSpace: colorSpace, components: [0.941, 0.949, 0.961, 1])!
            : CGColor(colorSpace: colorSpace, components: [0.082, 0.086, 0.094, 1])!
        let subCol = isBlackPaper
            ? CGColor(colorSpace: colorSpace, components: [0.604, 0.627, 0.667, 1])!
            : CGColor(colorSpace: colorSpace, components: [0.408, 0.427, 0.463, 1])!
        let ruleCol = isBlackPaper
            ? CGColor(colorSpace: colorSpace, components: [1, 1, 1, 0.13])!
            : CGColor(colorSpace: colorSpace, components: [0, 0, 0, 0.12])!
        let footCol = isBlackPaper
            ? CGColor(colorSpace: colorSpace, components: [0.424, 0.447, 0.490, 1])!
            : CGColor(colorSpace: colorSpace, components: [0.533, 0.553, 0.588, 1])!

        let cw = CGFloat(layout.outW)
        if options.showHeader {
            let titleText = Media.cleanMeta(options.title) ?? stock.name
            let badgeText = "\(photos.count) EXP · \(stock.format == "darkroom" ? "CONTACT" : stock.format)"
            let titleFont = makeSansFont(size: max(18, cw * 0.020), bold: true)
            let badgeFont = FilmBorder.makeFont(family: "kodak", size: max(14, cw * 0.0155))
            let subFont = makeSansFont(size: max(12, cw * 0.0112), bold: false)
            let titleBase = layout.topPad + cw * 0.018
            FilmBorder.drawText(ctx, titleText, x: layout.outerPadX, baselineY: titleBase,
                                font: titleFont, color: titleCol, align: .left)
            FilmBorder.drawText(ctx, badgeText, x: cw - layout.outerPadX, baselineY: titleBase,
                                font: badgeFont, color: subCol, align: .right)
            if let sub = Media.cleanMeta(options.subtitle) {
                FilmBorder.drawText(ctx, sub, x: layout.outerPadX, baselineY: titleBase + cw * 0.022,
                                    font: subFont, color: subCol, align: .left)
            }
            let ruleY = layout.topPad + layout.headerH - max(8, cw * 0.014)
            ctx.setFillColor(ruleCol)
            ctx.fill(CGRect(x: layout.outerPadX, y: ruleY, width: layout.contentW, height: max(1, cw * 0.0005)))
        }

        let baseCol = CGColor(colorSpace: colorSpace, components: [stock.base.0, stock.base.1, stock.base.2, 1])!
        let inkCol = CGColor(colorSpace: colorSpace, components: [stock.ink.0, stock.ink.1, stock.ink.2, 1])!
        let unit = layout.unit
        let gateRadius = max(1, unit * (stock.format == "135" ? 0.26 : stock.format == "120" ? 0.36 : 0.22))
        let isKodak = stock.family == "kodak" || stock.family == "cine"
        let gateAspect = layout.gateW / layout.gateH
        let decodeEdge = max(320, Int((max(layout.gateW, layout.gateH) * 1.45).rounded()))

        let holeFill = isBlackPaper
            ? CGColor(colorSpace: colorSpace, components: [0.098, 0.102, 0.114, 1])!
            : CGColor(colorSpace: colorSpace, components: [0.969, 0.969, 0.961, 1])!
        let holeStroke = isBlackPaper
            ? CGColor(colorSpace: colorSpace, components: [1, 1, 1, 0.08])!
            : CGColor(colorSpace: colorSpace, components: [0, 0, 0, 0.15])!

        var done = 0
        let total = photos.count

        for row in 0..<layout.numRows {
            if cancel() { throw fail("已停止") }
            let startIdx = row * layout.cols
            let k = min(layout.cols, total - startIdx)
            let stripY = layout.topPad + layout.headerH + CGFloat(row) * (layout.stripH + layout.stripGap)
            let stripUnitsW = CGFloat(k) * layout.gateUnitsW + CGFloat(max(0, k - 1)) * layout.gapUnits + 2.0 * layout.endUnits
            let stripW = k == layout.cols ? layout.contentW : (stripUnitsW * unit).rounded()
            let stripX = layout.outerPadX
            let stripRect = CGRect(x: stripX, y: stripY, width: stripW, height: layout.stripH)

            // Strip base
            ctx.saveGState()
            if !isBlackPaper {
                let shadowCol = CGColor(colorSpace: colorSpace, components: [0, 0, 0, 0.16])!
                ctx.setShadow(offset: CGSize(width: 0, height: -max(1.5, cw * 0.0018)),
                              blur: max(4, cw * 0.0055), color: shadowCol)
            }
            ctx.setFillColor(baseCol)
            ctx.fill(stripRect)
            ctx.restoreGState()

            if isBlackPaper {
                ctx.saveGState()
                ctx.setStrokeColor(CGColor(colorSpace: colorSpace, components: [1, 1, 1, 0.07])!)
                ctx.setLineWidth(max(1, cw * 0.0004))
                ctx.stroke(stripRect)
                ctx.restoreGState()
            }

            // 135 Continuous KS-1870 Sprockets (exact 8 per frame)
            if stock.format == "135" {
                let pitch = 4.75 * unit
                let hw = 1.98 * unit
                let hh = 2.79 * unit
                let hr = 0.51 * unit
                let holeCount = k * 8
                let firstX = stripX + (stripW - CGFloat(holeCount) * pitch) / 2.0 + (pitch - hw) / 2.0
                let topY = stripY + 2.01 * unit
                let botY = stripY + layout.stripH - 2.01 * unit - hh
                ctx.setLineWidth(max(0.75, 0.10 * unit))
                for h in 0..<holeCount {
                    let hx = firstX + CGFloat(h) * pitch
                    for hy in [topY, botY] {
                        let p = FilmBorder.roundedRectPath(CGRect(x: hx, y: hy, width: hw, height: hh), radius: hr)
                        ctx.addPath(p)
                        ctx.setFillColor(holeFill)
                        ctx.fillPath()
                        ctx.addPath(p)
                        ctx.setStrokeColor(holeStroke)
                        ctx.strokePath()
                    }
                }
            }

            // Render each frame on this strip
            for j in 0..<k {
                if cancel() { throw fail("已停止") }
                let idx = startIdx + j
                let photo = photos[idx]
                let frameNumber = options.startNumber + idx
                let cellLeft = stripX + (layout.endUnits + CGFloat(j) * (layout.gateUnitsW + layout.gapUnits)) * unit
                let gateRect = CGRect(x: cellLeft, y: stripY + layout.rebateUnits * unit,
                                      width: layout.gateW, height: layout.gateH)
                let gatePath = FilmBorder.roundedRectPath(gateRect, radius: gateRadius)

                guard !photo.trashed, !photo.offline,
                      let stamp = fileStamp(photo.path), stamp.matches(photo.stamp) else {
                    throw fail("照片「\(fileName(photo.path))」已离线或变化，请刷新图库后重试")
                }
                let img = try Media.loadOriented(path: photo.path, maxPixel: decodeEdge)
                let imgW = CGFloat(img.width)
                let imgH = CGFloat(img.height)
                let rotateCCW = gateAspect > 1.08 && imgH > imgW * 1.08

                ctx.saveGState()
                ctx.addPath(gatePath)
                ctx.clip()
                ctx.interpolationQuality = .high
                ctx.translateBy(x: gateRect.midX, y: gateRect.midY)
                if rotateCCW { ctx.rotate(by: -.pi / 2.0) }
                let effW = rotateCCW ? imgH : imgW
                let effH = rotateCCW ? imgW : imgH
                let scale = max(gateRect.width / max(1, effW), gateRect.height / max(1, effH))
                let drawW = imgW * scale
                let drawH = imgH * scale
                ctx.scaleBy(x: 1, y: -1)
                ctx.draw(img, in: CGRect(x: -drawW / 2.0, y: -drawH / 2.0, width: drawW, height: drawH))
                ctx.restoreGState()

                ctx.saveGState()
                ctx.addPath(gatePath)
                ctx.setStrokeColor(CGColor(colorSpace: colorSpace, components: [0, 0, 0, 0.50])!)
                ctx.setLineWidth(max(1, unit * 0.16))
                ctx.strokePath()
                ctx.restoreGState()

                // Per-frame film edge markings
                if stock.format == "135" {
                    ctx.saveGState()
                    if stock.glow {
                        ctx.setShadow(offset: .zero, blur: max(1, 0.26 * unit), color: inkCol)
                    }
                    let fs = (isKodak ? 1.32 : (stock.family == "fuji" ? 1.04 : 1.02)) * unit
                    let topFont = FilmBorder.makeFont(family: stock.family, size: fs)
                    let botFont = FilmBorder.makeFont(family: stock.family, size: fs * 0.94)
                    let topBase = stripY + 1.50 * unit
                    let botBase = stripY + layout.stripH - 0.72 * unit
                    let padX = 1.0 * unit
                    let numStr = String(max(0, frameNumber))

                    if stock.family == "cine" {
                        FilmBorder.drawText(ctx, stock.topBrand, x: cellLeft + padX, baselineY: topBase,
                                            font: topFont, color: inkCol, align: .left)
                        if options.showNumbers {
                            let feet = String(format: "%04d", 420 + frameNumber / 2)
                            let fr = String(format: "%02d", (frameNumber * 8) % 16)
                            let kk = (stock.keykode.isEmpty ? "KJ 5219" : stock.keykode) + " " + feet + "+" + fr
                            FilmBorder.drawText(ctx, kk, x: cellLeft + layout.gateW - padX, baselineY: topBase,
                                                font: topFont, color: inkCol, align: .right)
                        }
                    } else {
                        FilmBorder.drawText(ctx, stock.topBrand, x: cellLeft + layout.gateW * 0.50, baselineY: topBase,
                                            font: topFont, color: inkCol, align: .center)
                        if options.showNumbers {
                            let x1 = cellLeft + layout.gateW * 0.16
                            let x2 = cellLeft + layout.gateW * 0.84
                            FilmBorder.drawText(ctx, numStr, x: x1, baselineY: topBase, font: topFont, color: inkCol, align: .center)
                            FilmBorder.drawText(ctx, numStr + "A", x: x2, baselineY: topBase, font: topFont, color: inkCol, align: .center)
                            let triS = 0.68 * unit
                            let triY = stripY + 1.14 * unit
                            if stock.tri == "kodak" || stock.tri == "ilford" {
                                FilmBorder.drawTriangle(ctx, x: x1 - 1.95 * unit, cy: triY, size: triS, color: inkCol)
                            }
                            if stock.tri == "kodak" || stock.tri == "fuji" {
                                FilmBorder.drawTriangle(ctx, x: x2 - 2.25 * unit, cy: triY, size: triS, color: inkCol)
                            }
                        }
                    }

                    FilmBorder.drawText(ctx, stock.botBrand, x: cellLeft + padX, baselineY: botBase,
                                        font: botFont, color: inkCol, align: .left)
                    let dxStart = stock.botCode.isEmpty ? cellLeft + layout.gateW * 0.66 : cellLeft + layout.gateW * 0.50
                    FilmBorder.drawDxBarcode(ctx, type: stock.dxType, startX: dxStart,
                                             yTop: stripY + layout.stripH - 1.58 * unit, unit: unit, color: inkCol)
                    if !stock.botCode.isEmpty {
                        FilmBorder.drawText(ctx, stock.botCode, x: cellLeft + layout.gateW - padX, baselineY: botBase,
                                            font: botFont, color: inkCol, align: .right)
                    }
                    ctx.restoreGState()
                } else if stock.format == "120" {
                    ctx.saveGState()
                    if stock.glow {
                        ctx.setShadow(offset: .zero, blur: max(1, 0.34 * unit), color: inkCol)
                    }
                    let fs = (isKodak ? 2.15 : (stock.family == "fuji" ? 1.65 : 1.62)) * unit
                    let topFont = FilmBorder.makeFont(family: stock.family, size: fs)
                    let botFont = FilmBorder.makeFont(family: stock.family, size: fs * 0.96)
                    let numFont = FilmBorder.makeFont(family: stock.family, size: (isKodak ? 2.55 : 2.05) * unit)
                    let padX = 1.6 * unit
                    let topBase = stripY + 2.55 * unit
                    let botBase = stripY + layout.stripH - 1.05 * unit
                    let cellRight = cellLeft + layout.gateW

                    FilmBorder.drawText(ctx, stock.topBrand, x: cellLeft + padX, baselineY: topBase,
                                        font: topFont, color: inkCol, align: .left)
                    let cy = stripY + 1.88 * unit
                    ctx.setFillColor(inkCol)
                    switch stock.topMark {
                    case "kodakTri":
                        for dx: CGFloat in [11.2, 8.4, 5.6] {
                            FilmBorder.drawTriangle(ctx, x: cellRight - dx * unit, cy: cy, size: 1.35 * unit, color: inkCol)
                        }
                    case "kodakTri2":
                        for dx: CGFloat in [8.4, 5.6] {
                            FilmBorder.drawTriangle(ctx, x: cellRight - dx * unit, cy: cy, size: 1.35 * unit, color: inkCol)
                        }
                    case "kodakDot":
                        for dx: CGFloat in [7.2, 4.7] {
                            let r = 0.62 * unit
                            ctx.fillEllipse(in: CGRect(x: cellRight - dx * unit - r, y: cy - r, width: 2 * r, height: 2 * r))
                        }
                    case "ilfordDots":
                        for dx: CGFloat in [11.4, 7.6, 3.8] {
                            let r = 0.34 * unit
                            ctx.fillEllipse(in: CGRect(x: cellRight - dx * unit - r, y: cy - r, width: 2 * r, height: 2 * r))
                        }
                    case "fujiArrow":
                        FilmBorder.drawTriangle(ctx, x: cellRight - (options.showNumbers ? 9.4 : 4.4) * unit,
                                                cy: cy, size: 1.35 * unit, color: inkCol)
                        if options.showNumbers {
                            FilmBorder.drawText(ctx, String(format: "%02d", max(0, frameNumber)),
                                                x: cellRight - padX, baselineY: topBase,
                                                font: topFont, color: inkCol, align: .right)
                        }
                    default:
                        break
                    }

                    if stock.showNum120 && options.showNumbers {
                        let numLabel = stock.family == "fuji"
                            ? String(format: "%02d", max(0, frameNumber))
                            : String(max(0, frameNumber))
                        FilmBorder.drawText(ctx, numLabel, x: cellLeft + padX, baselineY: botBase + 0.12 * unit,
                                            font: numFont, color: inkCol, align: .left)
                        FilmBorder.drawText(ctx, stock.botBrand, x: cellRight - padX, baselineY: botBase,
                                            font: botFont, color: inkCol, align: .right)
                    } else {
                        FilmBorder.drawText(ctx, stock.botBrand, x: cellLeft + layout.gateW / 2.0, baselineY: botBase,
                                            font: botFont, color: inkCol, align: .center)
                    }
                    ctx.restoreGState()

                    if options.notch {
                        ctx.saveGState()
                        ctx.setFillColor(baseCol)
                        let gx = gateRect.minX - 0.05 * unit
                        for frac: CGFloat in [0.22, 0.26] {
                            let ny = gateRect.minY + gateRect.height * frac
                            ctx.beginPath()
                            ctx.move(to: CGPoint(x: gx, y: ny - 0.65 * unit))
                            ctx.addLine(to: CGPoint(x: gx + 0.82 * unit, y: ny))
                            ctx.addLine(to: CGPoint(x: gx, y: ny + 0.65 * unit))
                            ctx.closePath()
                            ctx.fillPath()
                        }
                        ctx.restoreGState()
                    }
                } else if options.showNumbers {
                    let numFont = FilmBorder.makeFont(family: "ilford", size: 1.35 * unit)
                    let numCol = CGColor(colorSpace: colorSpace, components: [0.58, 0.60, 0.64, 1])!
                    FilmBorder.drawText(ctx, String(format: "%02d", max(0, frameNumber)),
                                        x: cellLeft + layout.gateW / 2.0,
                                        baselineY: stripY + layout.stripH - 0.95 * unit,
                                        font: numFont, color: numCol, align: .center)
                }

                done += 1
                progress(done, total)
            }
        }

        // Minimalist footer imprint
        let footFont = makeSansFont(size: max(10, cw * 0.0088), bold: false)
        let footBase = CGFloat(layout.outH) - layout.footerH * 0.36
        FilmBorder.drawText(ctx, "PHOTO DESK · CONTACT SHEET", x: layout.outerPadX, baselineY: footBase,
                            font: footFont, color: footCol, align: .left)
        FilmBorder.drawText(ctx, stock.name, x: cw - layout.outerPadX, baselineY: footBase,
                            font: footFont, color: footCol, align: .right)

        guard let composed = ctx.makeImage() else { throw fail("无法生成胶片全览图") }
        let quality = options.quality ?? 95
        var data = try Media.encode(composed, format: options.format, quality: Double(quality) / 100.0)
        if options.format == "jpg" {
            data = PhotoMetadata.injectFrameExif(jpeg: data,
                                                 camera: options.camera, lens: options.lens,
                                                 film: options.film ?? stock.name,
                                                 date: nil, fromExif: false, location: nil,
                                                 stars: 0, tags: [],
                                                 roll: options.roll ?? Media.cleanMeta(options.title))
        }
        if cancel() { throw fail("已停止") }
        guard isDirectoryPath(directory) else { throw FrameDirectoryError(message: "导出文件夹不存在或不可用") }
        let scratch = directory + "/.photodesk-sheet-" + uuidHex() + ".tmp"
        do {
            _ = try writeExclusive(data, to: scratch)
        } catch let error as FrameDirectoryError {
            throw error
        } catch {
            throw FrameDirectoryError(message: errorText(of: error))
        }
        do {
            let stem = sanitizeFileStem(Media.cleanMeta(options.title) ?? stock.name)
            for n in 1...10000 {
                if cancel() { throw fail("已停止") }
                let suffix = n == 1 ? "" : " (\(n))"
                let target = directory + "/" + stem + "-全览图" + suffix + "." + options.format
                if try moveExclusive(from: scratch, to: target) { return target }
                if n == 10000 { throw fail("无法生成不重名的文件名") }
            }
            throw fail("无法生成不重名的文件名")
        } catch {
            unlink(scratch)
            throw error
        }
    }
}
