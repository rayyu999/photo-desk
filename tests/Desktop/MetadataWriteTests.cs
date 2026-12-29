using System.IO;
using System.Text;
using PhotoDesk;

static class MetadataWriteTests
{
    static void Check(bool value, string what)
    {
        if (!value) throw new InvalidOperationException(what);
        Console.WriteLine("PASS " + what);
    }

    public static async Task Run(string home, string fixture)
    {
        var dir = Directory.CreateDirectory(Path.Combine(home, "meta-write-tests")).FullName;
        var jpgCopy = Path.Combine(dir, "shot1.jpg");
        File.Copy(fixture, jpgCopy);
        var originalBytes = File.ReadAllBytes(jpgCopy);
        int sosBefore = FindSos(originalBytes);
        Check(sosBefore > 0, "fixture JPEG has SOS marker");

        // 1. Lossless JPEG EXIF + XMP film patch preserves entropy scan bytes bit-for-bit
        var patched = PhotoMetadata.PatchJpeg(originalBytes, true, "FUJIFILM GFX 50R", true, "Mitakon Speedmaster 65mm F1.4",
            hasFilm: true, film: "Kodak Portra 400 (120)");
        int sosAfter = FindSos(patched);
        Check(sosAfter > 0 && originalBytes.AsSpan(sosBefore).SequenceEqual(patched.AsSpan(sosAfter)),
            "lossless JPEG EXIF+film patch preserves entropy scan verbatim");
        var readBack = PhotoMetadata.ReadJpegExifGear(patched);
        Check(readBack.Camera == "FUJIFILM GFX 50R" && readBack.Lens == "Mitakon Speedmaster 65mm F1.4",
            "patched JPEG EXIF reads back camera and lens");
        Check(PhotoMetadata.ReadJpegXmpFilm(patched) == "Kodak Portra 400 (120)",
            "patched JPEG XMP reads back photodesk:Film");

        // Film-only write & clear on JPEG
        var filmOnly = PhotoMetadata.PatchJpeg(originalBytes, false, null, false, null, hasFilm: true, film: "Ilford HP5 Plus 400");
        Check(PhotoMetadata.ReadJpegXmpFilm(filmOnly) == "Ilford HP5 Plus 400", "film-only JPEG XMP write works");
        var filmCleared = PhotoMetadata.PatchJpeg(filmOnly, false, null, false, null, hasFilm: true, film: "");
        Check(PhotoMetadata.ReadJpegXmpFilm(filmCleared) == null, "film-only JPEG XMP clear works");

        // FilmCatalog auto-matching & geometry checks
        var mfStock = FilmCatalog.ResolveStock("Kodak Portra 400", "Rolleiflex 3.5E2", 4000, 4000, "auto", "kodak-portra-400");
        Check(mfStock.Id == "kodak-portra-400-120", "FilmCatalog resolves medium-format 120 stock");
        var customStock = FilmCatalog.ResolveStock("Lucky C200", "Leica M6", 3000, 2000, "auto", "kodak-portra-400");
        Check(customStock.TopBrand == "LUCKY C200" && customStock.Format == "135", "FilmCatalog builds custom 135 stock");
        var portLayout = FilmCatalog.MeasureCanvas(2000, 3000, FilmCatalog.FindById("ilford-hp5-400")!, 1080, 6, "raw");
        Check(portLayout is { Valid: true } pl && pl.OutH > pl.OutW && pl.Metrics.IsPortrait, "FilmCatalog portrait raw geometry");

        // 2. XMP non-destructive merge preserves Lightroom crs:* attributes
        var lrXmp = Encoding.UTF8.GetBytes("""
            <?xpacket begin="﻿" id="W5M0MpCehiHzreSzNTczkc9d"?>
            <x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="Adobe XMP Core 7.0">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about=""
                xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/"
                crs:Exposure2012="+0.75"/>
             </rdf:RDF>
            </x:xmpmeta>
            <?xpacket end="w"?>
            """);
        var merged = PhotoMetadata.MergeXmpData(lrXmp, true, "FUJIFILM GFX 50R", true, "Mitakon Speedmaster 65mm F1.4", null, null);
        Check(merged != null, "XMP merge returns bytes");
        var mergedText = Encoding.UTF8.GetString(merged!);
        Check(mergedText.Contains("Exposure2012") && mergedText.Contains("+0.75"), "XMP merge preserves crs:Exposure2012");
        var parsedXmp = PhotoMetadata.ReadXmpData(merged!);
        Check(parsedXmp.HasCamera && parsedXmp.Camera == "FUJIFILM GFX 50R" &&
              parsedXmp.HasLens && parsedXmp.Lens == "Mitakon Speedmaster 65mm F1.4",
            "XMP reader parses camera and lens");

        // 3. Catalog EditWithFilesAsync writes JPEG EXIF and PNG .xmp sidecar, and fresh catalog reads both
        var pngFixture = Path.Combine(Path.GetDirectoryName(fixture)!, "..", "sidebar.png");
        var pngCopy = Path.Combine(dir, "shot2.png");
        bool hasPng = File.Exists(pngFixture);
        if (hasPng) File.Copy(pngFixture, pngCopy);
        var pngOriginal = hasPng ? File.ReadAllBytes(pngCopy) : [];

        var lib1 = Path.Combine(home, "meta-lib1");
        var lib2 = Path.Combine(home, "meta-lib2");
        using (var catalog = new Catalog(lib1))
        {
            var root = new Folder(dir, false);
            catalog.Register(root);
            var scan = new Scan();
            await scan.Run(root, catalog.Snapshot(), batch => { catalog.Merge(batch); return Task.CompletedTask; }, default);
            var pJpg = catalog.Photos.Values.Single(p => p.Path == jpgCopy);
            var edits = new List<PhotoEdit> { new(pJpg.Id, pJpg.Version, HasCamera: true, Camera: "FUJIFILM GFX 50R", HasLens: true, Lens: "Mitakon Speedmaster 65mm F1.4") };
            Photo? pPng = null;
            if (hasPng)
            {
                pPng = catalog.Photos.Values.Single(p => p.Path == pngCopy);
                edits.Add(new(pPng.Id, pPng.Version, HasCamera: true, Camera: "FUJIFILM GFX 50R", HasLens: true, Lens: "Mitakon Speedmaster 65mm F1.4"));
            }
            var (updated, summary, _) = await catalog.EditWithFilesAsync(edits.ToArray(), default);
            Check(summary.Exif == 1 && summary.Xmp == (hasPng ? 1 : 0), "EditWithFilesAsync counts EXIF and XMP writes");
            Check(updated[0].Info.Camera == "FUJIFILM GFX 50R" && updated[0].CameraOverride == null, "JPEG write updates Info and clears override");
            if (hasPng)
            {
                Check(File.Exists(Path.Combine(dir, "shot2.xmp")), "non-JPEG write creates .xmp sidecar");
                Check(File.ReadAllBytes(pngCopy).SequenceEqual(pngOriginal), "non-JPEG original bytes remain untouched");
            }

            // Fresh catalog sees both!
            using (var fresh = new Catalog(lib2))
            {
                fresh.Register(root);
                var scan2 = new Scan();
                await scan2.Run(root, fresh.Snapshot(), batch => { fresh.Merge(batch); return Task.CompletedTask; }, default);
                var freshJpg = fresh.Photos.Values.Single(p => p.Path == jpgCopy);
                Check(freshJpg.Info.Camera == "FUJIFILM GFX 50R" && freshJpg.Info.Lens == "Mitakon Speedmaster 65mm F1.4",
                    "fresh Windows catalog reads written JPEG EXIF");
                if (hasPng)
                {
                    var freshPng = fresh.Photos.Values.Single(p => p.Path == pngCopy);
                    Check(freshPng.Info.Camera == "FUJIFILM GFX 50R" && freshPng.Info.Lens == "Mitakon Speedmaster 65mm F1.4",
                        "fresh Windows catalog reads written .xmp sidecar");
                }
            }

            // Clearing Photo Desk sidecar deletes empty .xmp
            if (hasPng && pPng != null)
            {
                await catalog.EditWithFilesAsync([new(pPng.Id, pPng.Version, HasCamera: true, Camera: "", HasLens: true, Lens: "")], default);
                Check(!File.Exists(Path.Combine(dir, "shot2.xmp")), "clearing Photo Desk XMP deletes empty sidecar");
            }

            // Lightroom dc:subject Film: keyword sync + readback when custom photodesk:Film is stripped
            var lrKwXmp = Encoding.UTF8.GetBytes("""
                <?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?>
                <x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="Adobe XMP Core 7.0">
                  <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
                    <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/">
                      <dc:subject><rdf:Bag><rdf:li>Street</rdf:li></rdf:Bag></dc:subject>
                    </rdf:Description>
                  </rdf:RDF>
                </x:xmpmeta>
                <?xpacket end="w"?>
                """);
            var mergedKw = PhotoMetadata.MergeXmpData(lrKwXmp, false, null, false, null, null, null, true, true, "Kodak Portra 400 (120)");
            var mergedKwStr = Encoding.UTF8.GetString(mergedKw!);
            Check(mergedKwStr.Contains("Street", StringComparison.Ordinal) && mergedKwStr.Contains("Film:Kodak Portra 400 (120)", StringComparison.Ordinal),
                "Windows XMP film sync writes dc:subject Film: keyword while keeping existing keywords");
            var lrExportedOnlyKw = Encoding.UTF8.GetBytes("""
                <?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?>
                <x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="Adobe XMP Core 7.0">
                  <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
                    <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/">
                      <dc:subject><rdf:Bag><rdf:li>Street</rdf:li><rdf:li>Film:Kodak Portra 400 (120)</rdf:li></rdf:Bag></dc:subject>
                    </rdf:Description>
                  </rdf:RDF>
                </x:xmpmeta>
                <?xpacket end="w"?>
                """);
            var parsedLrExport = PhotoMetadata.ReadXmpData(lrExportedOnlyKw);
            Check(parsedLrExport.HasFilm && parsedLrExport.Film == "Kodak Portra 400 (120)",
                "Windows reads Film: keyword from Lightroom-exported XMP without photodesk namespace");
            var clearedKw = PhotoMetadata.MergeXmpData(mergedKw, false, null, false, null, null, null, true, true, "");
            var clearedKwStr = Encoding.UTF8.GetString(clearedKw!);
            Check(clearedKwStr.Contains("Street", StringComparison.Ordinal) && !clearedKwStr.Contains("Film:", StringComparison.Ordinal),
                "Windows clearing film removes only Film: keyword and keeps user keywords");

            // 6. Rating (xmp:Rating) & Tags (dc:subject) coexistence, lossless JPEG write, and InjectFrameExif
            int sosBeforeRt = FindSos(originalBytes);
            var combinedJpg = PhotoMetadata.PatchJpeg(originalBytes, true, "Rolleiflex 3.5E2", true, "Planar 75mm F3.5",
                hasFilm: true, film: "Kodak Portra 400 (120)", hasRating: true, rating: 5, hasTags: true, tags: ["扫街", "精选"]);
            int sosAfterRt = FindSos(combinedJpg);
            Check(originalBytes.AsSpan(sosBeforeRt).SequenceEqual(combinedJpg.AsSpan(sosAfterRt)),
                "Windows combined EXIF+Film+Rating+Tags JPEG write preserves entropy scan verbatim");
            var parsedRt = PhotoMetadata.ReadJpegXmp(combinedJpg);
            Check(parsedRt.HasFilm && parsedRt.Film == "Kodak Portra 400 (120)" &&
                  parsedRt.HasRating && parsedRt.Rating == 5 &&
                  parsedRt.HasTags && parsedRt.Tags is { Length: 2 } && parsedRt.Tags[0] == "扫街" && parsedRt.Tags[1] == "精选",
                "Windows JPEG XMP reads back film, rating and tags cleanly without mixing Film: into tags");
            // Updating tags alone preserves film & rating
            var tagsOnlyJpg = PhotoMetadata.PatchJpeg(combinedJpg, false, null, false, null, hasTags: true, tags: ["夜景"]);
            var parsedTagsOnly = PhotoMetadata.ReadJpegXmp(tagsOnlyJpg);
            Check(parsedTagsOnly.Film == "Kodak Portra 400 (120)" && parsedTagsOnly.Rating == 5 &&
                  parsedTagsOnly.Tags is { Length: 1 } && parsedTagsOnly.Tags[0] == "夜景",
                "Windows updating tags preserves film and rating");
            // Updating film alone preserves tags & rating
            var filmOnlyJpg = PhotoMetadata.PatchJpeg(tagsOnlyJpg, false, null, false, null, hasFilm: true, film: "Ilford HP5 Plus 400");
            var parsedFilmOnly = PhotoMetadata.ReadJpegXmp(filmOnlyJpg);
            Check(parsedFilmOnly.Film == "Ilford HP5 Plus 400" && parsedFilmOnly.Rating == 5 &&
                  parsedFilmOnly.Tags is { Length: 1 } && parsedFilmOnly.Tags[0] == "夜景",
                "Windows updating film preserves tags and rating");
            // Frame export carries stars & tags
            var frameRt = PhotoMetadata.InjectFrameExif(originalBytes, "Rolleiflex 3.5E2", "Planar 75mm F3.5",
                "2026.12.27 18:30:00", true, null, "Kodak Portra 400 (120)", 4, ["胶片框", "人像"]);
            var frameRtXmp = PhotoMetadata.ReadJpegXmp(frameRt);
            Check(frameRtXmp.Rating == 4 && frameRtXmp.Film == "Kodak Portra 400 (120)" &&
                  frameRtXmp.Tags is { Length: 2 } && frameRtXmp.Tags[0] == "胶片框" && frameRtXmp.Tags[1] == "人像",
                "Windows InjectFrameExif preserves rating, tags and film");

            // 7. Film Roll XMP dual-write (photodesk:Roll + dc:subject Roll:) & ContactSheet layout/export
            var rollJpg = PhotoMetadata.PatchJpeg(originalBytes, true, "Konica Hexar AF", true, "Konica 35mm F2",
                hasFilm: true, film: "Kodak Portra 400", hasRating: true, rating: 5,
                hasTags: true, tags: ["京都"], hasRoll: true, roll: "2026.10 · 京都秋游");
            var parsedRoll = PhotoMetadata.ReadJpegXmp(rollJpg);
            Check(parsedRoll.HasRoll && parsedRoll.Roll == "2026.10 · 京都秋游" &&
                  parsedRoll.Film == "Kodak Portra 400" && parsedRoll.Rating == 5 &&
                  parsedRoll.Tags is { Length: 1 } && parsedRoll.Tags[0] == "京都",
                "Windows JPEG XMP writes and reads photodesk:Roll without mixing Roll: into tags");
            // Updating normal tags preserves Roll
            var rollTagsUpdated = PhotoMetadata.PatchJpeg(rollJpg, false, null, false, null, hasTags: true, tags: ["扫街"]);
            var parsedRoll2 = PhotoMetadata.ReadJpegXmp(rollTagsUpdated);
            Check(parsedRoll2.Roll == "2026.10 · 京都秋游" && parsedRoll2.Film == "Kodak Portra 400" &&
                  parsedRoll2.Tags is { Length: 1 } && parsedRoll2.Tags[0] == "扫街",
                "Windows updating tags preserves Roll and Film");
            // Clearing Roll removes Roll: keyword while keeping Film & tags
            var rollCleared = PhotoMetadata.PatchJpeg(rollTagsUpdated, false, null, false, null, hasRoll: true, roll: "");
            var parsedRoll3 = PhotoMetadata.ReadJpegXmp(rollCleared);
            Check(parsedRoll3.Roll == null && parsedRoll3.Film == "Kodak Portra 400" &&
                  parsedRoll3.Tags is { Length: 1 } && parsedRoll3.Tags[0] == "扫街",
                "Windows clearing Roll preserves Film and normal tags");
            // Lightroom dc:subject Roll: fallback
            var lrRollOnly = Encoding.UTF8.GetBytes("""
                <?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?>
                <x:xmpmeta xmlns:x="adobe:ns:meta/">
                  <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
                    <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/">
                      <dc:subject><rdf:Bag><rdf:li>人像</rdf:li><rdf:li>Roll:京都 01</rdf:li></rdf:Bag></dc:subject>
                    </rdf:Description>
                  </rdf:RDF>
                </x:xmpmeta>
                <?xpacket end="w"?>
                """);
            var parsedLrRoll = PhotoMetadata.ReadXmpData(lrRollOnly);
            Check(parsedLrRoll.HasRoll && parsedLrRoll.Roll == "京都 01" &&
                  parsedLrRoll.Tags is { Length: 1 } && parsedLrRoll.Tags[0] == "人像",
                "Windows reads dc:subject Roll: fallback without photodesk namespace");
            // ContactSheet layout & actual WPF render export
            var csOutDir = Directory.CreateDirectory(Path.Combine(dir, "contact-sheets")).FullName;
            var csPhoto = catalog.Photos.Values.Single(p => p.Path == jpgCopy);
            var csOpts = new ContactSheetOptions("2026.10 · 京都秋游", "Kodak Portra 400 · Hexar AF",
                "auto", "kodak-portra-400", "black", 4, 2400, true, true, 1, false, "jpg", 92,
                "Konica Hexar AF", "Konica 35mm F2", "Kodak Portra 400", "2026.10 · 京都秋游");
            int csProg = 0;
            var csFile = ContactSheet.Write([csPhoto], csOutDir, csOpts, (_, _) => csProg++, default);
            Check(csProg == 1 && File.Exists(csFile) && csFile.EndsWith("-全览图.jpg", StringComparison.OrdinalIgnoreCase),
                "Windows ContactSheet exports black-paper 135 sheet");
            var csXmp = PhotoMetadata.ReadJpegXmp(File.ReadAllBytes(csFile));
            Check(csXmp.Roll == "2026.10 · 京都秋游" && csXmp.Film == "Kodak Portra 400",
                "Windows ContactSheet JPEG preserves roll & film XMP metadata");
        }
    }

    static int FindSos(byte[] data)
    {
        for (int i = 2; i < data.Length - 1; i++)
            if (data[i] == 0xFF && data[i + 1] == 0xDA) return i;
        return -1;
    }
}
