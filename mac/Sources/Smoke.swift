import Foundation
import WebKit
import CoreGraphics
import ImageIO
import UniformTypeIdentifiers

private var smokeRunner: SmokeRunner?

func runSmokeTest(on delegate: AppDelegate, webView: WKWebView, engine: Engine) {
    let runner = SmokeRunner(webView: webView, engine: engine)
    smokeRunner = runner
    runner.start()
}

private final class SmokeRunner {
    let webView: WKWebView
    let engine: Engine
    let fm = FileManager.default
    let root: String
    let photosDir: String
    let aPath: String
    let bPath: String
    let cPath: String
    private var finished = false
    private var failures: [String] = []

    init(webView: WKWebView, engine: Engine) {
        self.webView = webView
        self.engine = engine
        self.root = canonicalPath(NSTemporaryDirectory() + "/photodesk-smoke-" + uuidHex())
        self.photosDir = root + "/photos"
        self.aPath = photosDir + "/alpha.jpg"
        self.bPath = photosDir + "/beta.png"
        self.cPath = photosDir + "/gamma.jpg"
    }

    private func check(_ condition: Bool, _ name: String, _ detail: @autoclosure () -> String = "") {
        if condition {
            print("ok - smoke: \(name)")
        } else {
            let extra = detail()
            failures.append(name + (extra.isEmpty ? "" : " (\(extra))"))
            print("FAIL - smoke: \(name)" + (extra.isEmpty ? "" : " — \(extra)"))
        }
    }

    private func finish(_ ok: Bool) {
        if finished { return }
        finished = true
        engine.shutdown()
        try? fm.removeItem(atPath: root)
        if ok && failures.isEmpty {
            print("SMOKE PASSED")
            exit(0)
        }
        print("SMOKE FAILED: \(failures.count) failure(s)")
        for failure in failures { print("  - \(failure)") }
        exit(1)
    }

    private func fail(_ message: String) {
        failures.append(message)
        print("FAIL - smoke: \(message)")
        finish(false)
    }

    private func js(_ code: String, _ completion: @escaping (Any?) -> Void) {
        webView.evaluateJavaScript(code) { result, error in
            if let error {
                completion("JS_ERROR: \(error.localizedDescription)")
            } else {
                completion(result)
            }
        }
    }

    private func evalBool(_ code: String, _ completion: @escaping (Bool) -> Void) {
        js("!!(\(code))") { result in
            if let number = result as? NSNumber { completion(number.boolValue) } else { completion(false) }
        }
    }

    private func evalString(_ code: String, _ completion: @escaping (String) -> Void) {
        js(code) { result in
            if let text = result as? String { completion(text) } else { completion("") }
        }
    }

    private func waitJS(_ name: String, _ code: String, timeout: TimeInterval = 8, then: @escaping () -> Void) {
        let deadline = Date().addingTimeInterval(timeout)
        func tick() {
            evalBool(code) { ok in
                if ok { then(); return }
                if Date() > deadline { self.fail("timeout waiting for \(name)"); return }
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.1) { tick() }
            }
        }
        tick()
    }

    private func waitSwift(_ name: String, timeout: TimeInterval = 8, condition: @escaping () -> Bool, then: @escaping () -> Void) {
        let deadline = Date().addingTimeInterval(timeout)
        func tick() {
            if condition() { then(); return }
            if Date() > deadline { self.fail("timeout waiting for \(name)"); return }
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.1) { tick() }
        }
        tick()
    }

    private func delay(_ seconds: TimeInterval, _ next: @escaping () -> Void) {
        DispatchQueue.main.asyncAfter(deadline: .now() + seconds, execute: next)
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
    private func writeImage(path: String, image: CGImage, format: String = "jpg") -> Bool {
        let type = (format == "png" ? UTType.png.identifier : UTType.jpeg.identifier) as CFString
        guard let dest = CGImageDestinationCreateWithURL(URL(fileURLWithPath: path) as CFURL, type, 1, nil) else {
            return false
        }
        CGImageDestinationAddImage(dest, image, nil)
        return CGImageDestinationFinalize(dest)
    }

    func start() {
        do {
            try fm.createDirectory(atPath: photosDir, withIntermediateDirectories: true)
            guard writeImage(path: aPath, image: makeImage(width: 240, height: 160, r: 0.85, g: 0.15, b: 0.15)),
                  writeImage(path: bPath, image: makeImage(width: 160, height: 240, r: 0.1, g: 0.25, b: 0.9), format: "png"),
                  writeImage(path: cPath, image: makeImage(width: 180, height: 180, r: 0.15, g: 0.75, b: 0.25)) else {
                fail("could not create smoke samples")
                return
            }
        } catch {
            fail("could not create smoke directory: \(errorText(of: error))")
            return
        }
        // Replace native pickers so the smoke test can drive the real UI end to end.
        engine.pickFolder = { [photosDir] _, completion in completion(photosDir) }
        engine.pickFiles = { completion in completion([]) }
        engine.pickApp = { completion in completion(nil) }

        DispatchQueue.main.asyncAfter(deadline: .now() + 25) { [weak self] in
            self?.fail("global timeout")
        }

        waitJS("page ready",
               "document.readyState === 'complete' && window.photoDeskMac === true && " +
               "!!document.getElementById('homeImport') && " +
               "document.getElementById('homeImport').querySelector('kbd').textContent === '⌘ + I' && " +
               "document.getElementById('homeSummary').textContent.includes('0 张照片')") { [weak self] in
            self?.stepHomeImport()
        }
    }

    private func stepHomeImport() {
        waitJS("home visible", "document.getElementById('homePage').hidden === false && document.getElementById('layout').hidden === true") {
            self.evalBool("document.documentElement.dataset.platform === 'mac'") { ok in
                self.check(ok, "platform dataset is mac")
            }
            self.js("document.getElementById('homeImport').click(); 'clicked'") { _ in
                self.waitJS("import dialog", "document.getElementById('modal').open === true && !!document.getElementById('accept')") {
                    self.evalString("document.getElementById('modal').textContent") { text in
                        self.check(text.contains("网络磁盘"), "mac import note", text)
                    }
                    self.js("document.getElementById('accept').click(); 'accepted'") { _ in
                        self.stepAfterImport()
                    }
                }
            }
        }
    }

    private func stepAfterImport() {
        waitJS("scan complete and tiles shown",
               "document.getElementById('layout').hidden === false && document.getElementById('homePage').hidden === true && " +
               "document.getElementById('progress').textContent.includes('扫描完成') && " +
               "document.querySelectorAll('#tiles [data-id]').length === 3", timeout: 12) {
            self.waitJS("tile previews loaded",
                        "(() => { const imgs = Array.from(document.querySelectorAll('#tiles img')); " +
                        "return imgs.length >= 3 && imgs.every(im => im.complete && im.naturalWidth > 0 && im.src.startsWith('photodesk://app/thumb/')); })()", timeout: 12) {
                self.checkDOMChrome()
                self.stepRateAndUndo()
            }
        }
    }

    private func checkDOMChrome() {
        evalString("document.querySelector('#folderList button b')?.textContent || ''") { folder in
            self.check(folder == "photos", "posix folder name in sidebar", folder)
        }
        evalString("document.getElementById('import').querySelector('kbd').textContent") { kbd in
            self.check(kbd == "⌘ + I", "import shortcut label", kbd)
        }
        evalString("document.getElementById('demo').title") { title in
            self.check(title.contains("⌘R"), "refresh tooltip", title)
        }
        evalString("document.getElementById('mark').title") { title in
            self.check(title.contains("⌘Z"), "recycle tooltip", title)
        }
    }

    private func stepRateAndUndo() {
        js("(() => { localStorage.removeItem('photoDesk.metaSyncFile'); const el = Array.from(document.querySelectorAll('#tiles [data-id]')).find(n => n.querySelector('.caption span')?.textContent === 'alpha.jpg') || document.querySelector('#tiles [data-id]'); el.click(); return el.querySelector('.caption span')?.textContent || 'selected'; })()") { _ in
            self.delay(0.15) {
                self.js("document.body.dispatchEvent(new KeyboardEvent('keydown',{key:'4',bubbles:true})); 'rated'") { _ in
                    self.waitSwift("rating saved and written to JPEG XMP", condition: {
                        guard let p = self.engine.catalog.photos.values.first(where: { $0.stars == 4 }) else { return false }
                        let xmp = PhotoMetadata.readJpegXmp(path: p.path)
                        return xmp.hasRating && xmp.rating == 4
                    }) {
                        self.waitJS("rating rendered", "document.querySelectorAll('#rating .lit').length === 4 && !document.getElementById('rating').hidden") {
                            self.js("document.body.dispatchEvent(new KeyboardEvent('keydown',{key:'z',metaKey:true,bubbles:true})); 'undo'") { _ in
                                self.waitSwift("cmd+z undo saved and clears JPEG XMP rating", condition: {
                                    self.engine.catalog.photos.values.allSatisfy { p in
                                        p.stars == 0 && (!PhotoMetadata.isJpegPath(p.path) || PhotoMetadata.readJpegXmp(path: p.path).rating == 0)
                                    }
                                }) {
                                    self.waitJS("rating undo rendered", "document.querySelectorAll('#rating .lit').length === 0") {
                                        self.stepTagSyncWrite()
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    private func stepTagSyncWrite() {
        js("document.getElementById('tagCurrent').click(); 'open-tag'") { _ in
            self.waitJS("tag dialog open with sync checked",
                        "document.getElementById('tagDialog').open === true && document.getElementById('tagSyncFile').checked === true") {
                self.js("(() => { const inp = document.getElementById('tagInput'); inp.value = '旅行'; inp.dispatchEvent(new Event('input', {bubbles:true})); inp.dispatchEvent(new KeyboardEvent('keydown', {key:'Enter', bubbles:true})); return 'added'; })()") { _ in
                    self.waitSwift("tag written to JPEG XMP dc:subject", condition: {
                        guard let p = self.engine.catalog.photos.values.first(where: { $0.tags.contains("旅行") }) else { return false }
                        let xmp = PhotoMetadata.readJpegXmp(path: p.path)
                        return xmp.tags.contains("旅行")
                    }) {
                        self.js("document.getElementById('tagDone').click(); 'close-tag'") { _ in
                            self.waitJS("tag dialog closed", "document.getElementById('tagDialog').open === false") {
                                self.js("document.body.dispatchEvent(new KeyboardEvent('keydown',{key:'z',metaKey:true,bubbles:true})); 'undo-tag'") { _ in
                                    self.waitSwift("cmd+z reverts JPEG XMP tag", condition: {
                                        self.engine.catalog.photos.values.allSatisfy { p in
                                            p.tags.isEmpty && (!PhotoMetadata.isJpegPath(p.path) || PhotoMetadata.readJpegXmp(path: p.path).tags.isEmpty)
                                        }
                                    }) {
                                        self.stepGearSyncWrite()
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    private func stepGearSyncWrite() {
        js("localStorage.removeItem('photoDesk.gearSyncFile'); document.getElementById('gearCurrent').click(); 'open'") { _ in
            self.waitJS("gear dialog sync checked by default",
                        "document.getElementById('gearDialog').open === true && " +
                        "document.getElementById('gearSyncFile').checked === true && " +
                        "document.getElementById('gearSyncNote').textContent.includes('EXIF') && " +
                        "!!window.PhotoFilm && !!window.PhotoFilmArt && Object.keys(window.PhotoFilmArt).length === 30 && " +
                        "!!document.querySelector('#gearTabs [data-tab=\"film\"]')") {
                self.js("document.querySelector('#gearTabs [data-tab=\"lens\"]').click(); 'tab'") { _ in
                    self.waitJS("lens choice visible",
                                "!!document.querySelector('#gearChoices .gearChoice[data-value=\"Mitakon Speedmaster 65mm F1.4\"]')") {
                        self.js("document.querySelector('#gearChoices .gearChoice[data-value=\"Mitakon Speedmaster 65mm F1.4\"]').click(); 'clicked'") { _ in
                            self.waitSwift("gear lens written to JPEG EXIF on disk", condition: {
                                guard let p = self.engine.catalog.photos.values.first(where: { $0.info.lens == "Mitakon Speedmaster 65mm F1.4" && $0.lensOverride == nil }) else { return false }
                                guard let st = fileStamp(p.path), let info = try? Media.readInfo(path: p.path, stamp: st) else { return false }
                                return info.lens == "Mitakon Speedmaster 65mm F1.4"
                            }) {
                                self.waitJS("gear writeFile toast shown",
                                            "!document.getElementById('toast').hidden && document.getElementById('toast').textContent.includes('EXIF') && !!document.getElementById('undo')") {
                                    self.js("document.getElementById('undo').click(); 'undo'") { _ in
                                        self.waitSwift("gear undo reverts JPEG EXIF on disk", condition: {
                                            self.engine.catalog.photos.values.allSatisfy { p in
                                                guard let st = fileStamp(p.path), let info = try? Media.readInfo(path: p.path, stamp: st) else { return false }
                                                return info.lens == nil && p.lensOverride == nil
                                            }
                                        }) {
                                            self.stepFilmAndBorderUi()
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    private func stepFilmAndBorderUi() {
        js("document.querySelector('#gearTabs [data-tab=\"film\"]').click(); 'film-tab'") { _ in
            self.waitJS("film choice visible",
                        "!!document.querySelector('#gearChoices .gearChoice[data-value=\"Kodak Portra 400\"]')") {
                self.js("document.querySelector('#gearChoices .gearChoice[data-value=\"Kodak Portra 400\"]').click(); 'film-click'") { _ in
                    self.waitSwift("film stock written to JPEG XMP on disk", condition: {
                        guard let p = self.engine.catalog.photos.values.first(where: { $0.info.film == "Kodak Portra 400" && $0.filmOverride == nil }) else { return false }
                        guard let st = fileStamp(p.path), let info = try? Media.readInfo(path: p.path, stamp: st) else { return false }
                        return info.film == "Kodak Portra 400"
                    }) {
                        self.js("const cb = document.getElementById('gearSyncFile'); cb.checked = false; cb.dispatchEvent(new Event('change')); document.getElementById('gearDone').click(); 'closed'") { _ in
                            self.waitJS("gear dialog closed", "document.getElementById('gearDialog').open === false") {
                                self.js("document.getElementById('gearCurrent').click(); 'reopen'") { _ in
                                    self.waitJS("gear sync preference remembered as unchecked",
                                                "document.getElementById('gearDialog').open === true && document.getElementById('gearSyncFile').checked === false") {
                                        self.js("localStorage.removeItem('photoDesk.gearSyncFile'); document.getElementById('gearDone').click(); 'done'") { _ in
                                            self.waitJS("gear dialog closed again", "document.getElementById('gearDialog').open === false") {
                                                self.js("document.getElementById('showFocus').click(); 'focus'") { _ in
                                                    self.waitJS("big view opened", "document.getElementById('bigView').hidden === false && document.getElementById('frameCurrent').hidden === false") {
                                                        self.js("document.getElementById('frameCurrent').click(); 'frame'") { _ in
                                                            self.waitJS("frame page opened", "document.getElementById('framePage').hidden === false && !!document.querySelector('#frameMode [data-value=\"film\"]')") {
                                                                self.js("document.querySelector('#frameMode [data-value=\"film\"]').click(); 'film-mode'") { _ in
                                                                    self.waitJS("film border controls visible and auto-matched",
                                                                                "document.getElementById('frameFilmControls').hidden === false && document.getElementById('frameFilmMatchHint').textContent.includes('Kodak Portra 400')") {
                                                                        self.js("document.getElementById('frameBack').click(); 'back'") { _ in
                                                                            self.waitJS("returned to gallery", "document.getElementById('framePage').hidden === true") {
                                                                                self.js("document.getElementById('showGrid').click(); 'grid'") { _ in
                                                                                    self.waitJS("grid view restored", "document.getElementById('gridView').hidden === false") {
                                                                                        self.stepEditorDialog()
                                                                                    }
                                                                                }
                                                                            }
                                                                        }
                                                                    }
                                                                }
                                                            }
                                                        }
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    private func stepEditorDialog() {
        js("document.getElementById('editorCurrent').click(); 'open'") { _ in
            self.waitJS("editor dialog mac layout",
                        "document.getElementById('editorDialog').open === true && " +
                        "document.getElementById('editorReveal').textContent === '在访达中显示' && " +
                        "getComputedStyle(document.getElementById('editorAdd')).display !== 'none' && " +
                        "getComputedStyle(document.getElementById('editorShare')).display === 'none' && " +
                        "document.getElementById('editorOpenWith').title.includes('系统打开方式')", timeout: 10) {
                self.js("document.getElementById('editorClose').click(); 'closed'") { _ in
                    self.waitJS("editor dialog closed", "document.getElementById('editorDialog').open === false") {
                        self.stepSettings()
                    }
                }
            }
        }
    }

    private func stepSettings() {
        js("document.getElementById('settings').click(); 'open'") { _ in
            self.waitJS("settings shortcuts mac", "document.getElementById('settingsDialog').open === true && " +
                        "document.getElementById('shortcutList').textContent.includes('⌘ + I') && " +
                        "document.getElementById('shortcutList').textContent.includes('⌘ + R') && " +
                        "document.getElementById('shortcutList').textContent.includes('归入胶片卷') && " +
                        "document.getElementById('shortcutNote').textContent.includes('⌘ + Z')") {
                self.js("document.getElementById('closeSettings').click(); 'closed'") { _ in
                    self.waitJS("settings closed", "document.getElementById('settingsDialog').open === false") {
                        self.stepFilmRoll()
                    }
                }
            }
        }
    }

    private func stepFilmRoll() {
        js("document.getElementById('rollCurrent').click(); 'open'") { _ in
            self.waitJS("roll dialog opens", "document.getElementById('rollDialog').open === true") {
                self.js("""
                (() => {
                  const inp = document.getElementById('rollNameInput');
                  inp.value = 'Smoke测试卷';
                  const sync = document.getElementById('rollSyncFile');
                  if (sync.checked) { sync.checked = false; sync.dispatchEvent(new Event('change')); }
                  document.getElementById('rollSaveBtn').click();
                  return 'saved';
                })()
                """) { _ in
                    self.waitJS("roll appears in sidebar", "!document.getElementById('rolls').hidden && document.querySelectorAll('#rollList button').length === 1") {
                        self.js("document.querySelector('#rollList button').click(); 'enter-roll'") { _ in
                            self.waitJS("roll bar visible", "!document.getElementById('rollBar').hidden && document.getElementById('rollBarTitle').textContent === 'Smoke测试卷'") {
                                self.js("document.getElementById('rollSheetBtn').click(); 'open-sheet'") { _ in
                                    self.waitJS("contact sheet studio renders canvas", "!document.getElementById('sheetPage').hidden && !document.getElementById('sheetCanvas').hidden && document.getElementById('sheetCanvas').width > 0") {
                                        self.js("document.getElementById('sheetBack').click(); 'close-sheet'") { _ in
                                            self.waitJS("sheet closed", "document.getElementById('sheetPage').hidden === true") {
                                                self.js("document.querySelector('[data-view=\"all\"]').click(); 'back-all'") { _ in
                                                    self.waitJS("back to all photos", "document.querySelectorAll('#tiles [data-id]').length === 3") {
                                                        self.stepRecycleUndo()
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    private func stepRecycleUndo() {
        js("document.body.dispatchEvent(new KeyboardEvent('keydown',{key:'Backspace',bubbles:true})); 'delete'") { _ in
            self.waitSwift("backspace recycles", condition: {
                self.engine.catalog.photos.values.contains { $0.trashed }
            }) {
                let moved = self.engine.catalog.photos.values.first { $0.trashed }
                let movedPath = moved?.path ?? self.aPath
                self.waitSwift("file moved to trash", condition: {
                    guard let trashed = self.engine.catalog.photos.values.first(where: { $0.trashed }) else { return false }
                    return !self.fm.fileExists(atPath: trashed.path) &&
                        self.fm.fileExists(atPath: trashed.trashPath ?? "")
                }) {
                    self.waitJS("recycle toast with undo", "!document.getElementById('toast').hidden && !!document.getElementById('undo') && document.querySelectorAll('#tiles [data-id]').length === 2") {
                        self.js("document.getElementById('undo').click(); 'undo'") { _ in
                            self.waitSwift("undo restores photo", condition: {
                                self.engine.catalog.photos.values.allSatisfy { !$0.trashed } && self.fm.fileExists(atPath: movedPath)
                            }) {
                                self.waitJS("gallery restored", "document.querySelectorAll('#tiles [data-id]').length === 3") {
                                    self.check(self.failures.isEmpty, "smoke steps all passed")
                                    self.finish(true)
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}
