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
        }
    }

    static int FindSos(byte[] data)
    {
        for (int i = 2; i < data.Length - 1; i++)
            if (data[i] == 0xFF && data[i + 1] == 0xDA) return i;
        return -1;
    }
}
