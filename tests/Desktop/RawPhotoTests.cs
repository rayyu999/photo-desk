using System.Buffers.Binary;
using System.IO;
using System.Windows.Media.Imaging;
using PhotoDesk;

internal static class RawPhotoTests
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }

    // Insert a minimal portrait EXIF tag into a known landscape test JPEG.
    public static byte[] PortraitRaf(byte[] jpeg)
    {
        byte[] exif = Convert.FromHexString("FFE1002245786966000049492A0008000000010012010300010000000600000000000000");
        var data = new byte[148 + jpeg.Length + exif.Length + 128];
        "FUJIFILMCCD-RAW "u8.CopyTo(data);
        "X-T5"u8.CopyTo(data.AsSpan(28));
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(84), 148);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(88), jpeg.Length + exif.Length);
        jpeg.AsSpan(0, 2).CopyTo(data.AsSpan(148));
        exif.CopyTo(data, 150);
        jpeg.AsSpan(2).CopyTo(data.AsSpan(150 + exif.Length));
        return data;
    }

    static (int Width, int Height) Size(byte[] jpeg)
    {
        using var stream = new MemoryStream(jpeg);
        var frame = new JpegBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.Single();
        return (frame.PixelWidth, frame.PixelHeight);
    }

    public static async Task Run(string home, string fixture)
    {
        string[] extensions = [".RaF", ".ARW", ".nef", ".nrw", ".cr2", ".cr3", ".DNG", ".orf", ".rw2", ".pef"];
        Check(extensions.All(e => LocalFile.Supported("DSC" + e)) && !LocalFile.Supported("a.raf.xmp"),
            "RAW candidates are case insensitive and exclude sidecars");
        var dir = Path.Combine(home, "raw-catalog");
        var root = new Folder(Directory.CreateDirectory(Path.Combine(home, "raf-album")).FullName, true);
        var raw = Path.Combine(root.Path, "富士.RaF");
        var jpg = Path.ChangeExtension(raw, ".jpg");
        var xmp = Path.ChangeExtension(raw, ".xmp");
        var jpeg = File.ReadAllBytes(fixture);
        var damaged = Path.Combine(home, "damaged-preview.dng");
        File.WriteAllBytes(damaged, TiffPreviewTests.WithDamagedPreview(jpeg));
        var recovered = Scan.Read(damaged, null);
        Check(recovered.Info is { Width: 1200, Height: 800, Preview: not null },
              "RAW scan skips an unreadable first JPEG and retains a second preview");
        var stale = recovered.Info with { Preview = new PreviewRegion(8, 17) };
        Check(Size(Imaging.Decode(new Photo("raw", damaged, recovered.Stamp, stale, "version"), 512)).Width == 512,
              "a failed pixel decode retries a working preview on the verified RAW stream");
        var raf = PortraitRaf(jpeg);
        File.WriteAllBytes(raw, raf);
        File.WriteAllBytes(jpg, jpeg);
        File.WriteAllText(xmp, "partner");
        File.WriteAllBytes(Path.Combine(root.Path, "broken.raf"), raf[..100]);
        File.WriteAllBytes(Path.Combine(root.Path, "fake.nef"), jpeg);
        Check(!File.Exists(Path.Combine(root.Path, Trash.Bin)), "RAW import has no side effects");
        Photo original;
        byte[] thumb;
        using (var db = new Catalog(dir))
        {
            db.Register(root);
            var scan = db.CreateScan();
            await scan.Run(root, db.Snapshot(), batch => { db.Merge(batch); return Task.CompletedTask; }, default);
            db.Finish(root, scan);
            Check(scan.Skipped == 2 && scan.Unsupported == 1 && scan.Issues.All(i => i.Reason.Contains("RAW")) &&
                  db.Photos.Count == 2, "bad RAW and renamed JPEG are reported separately from unsupported files");
            var p = db.Snapshot()[raw];
            Check(p.Info is { Width: 800, Height: 1200, Orientation: 6, Camera: "X-T5" }, "RAF uses oriented preview dimensions and camera");
            var cache = new PreviewCache(dir);
            var assets = new Assets(db, cache);
            thumb = await assets.Preview(p, 512);
            var large = await assets.Preview(p, 3072);
            Check(Size(thumb) is (341 or 342, 512) && Size(large) == (800, 1200),
                "RAF thumbnail and large preview are JPEG and rotated exactly once");
            Check(PreviewCache.Name(p, 512).EndsWith(".jpg") && (await cache.ReadAsync(p, 512))!.SequenceEqual(thumb),
                "RAW uses a restorable JPEG cache key");
            var ticket = new Ticket(p.Id, p.Version);
            db.Edit(ticket, 5, null);
            original = db.Edit(ticket, null, true);
            Check(!db.Snapshot()[jpg].Marked && db.Snapshot()[jpg].Stars == 0 &&
                  File.ReadAllBytes(raw).SequenceEqual(raf), "editing a RAW neither rewrites it nor edits its JPEG twin");
            var move = Trash.Plan(original, db.Folders, Trash.NewBatch());
            var op = db.Begin(move);
            Trash.Execute(move);
            db.Complete(op, move.After, "trashed");
            Check(!File.Exists(raw) && File.ReadAllBytes(move.After!.ReadPath).SequenceEqual(raf) &&
                  Size(Imaging.Decode(move.After, 512)).Height == 512, "bin decodes the moved RAF using its verified handle");
        }
        using (var db = new Catalog(dir))
        {
            var p = db.Photos[original.Id];
            var cache = new PreviewCache(dir);
            var assets = new Assets(db, cache, (_, _) => throw new Exception("Unexpected RAW decode"));
            var plan = Trash.PlanRestore(p);
            var op = db.Begin(plan);
            Trash.Execute(plan);
            db.Complete(op, plan.After, "restored");
            var restored = db.Snapshot()[raw];
            File.Move(raw, raw + ".away");
            try
            {
                Check(restored.Stars == 5 && !restored.Marked && restored.Version == original.Version &&
                      (await assets.Preview(restored with { Offline = true }, 512)).SequenceEqual(thumb),
                      "restored RAF retains its rating and offline preview after restart");
            }
            finally { File.Move(raw + ".away", raw); }
            Check(File.ReadAllBytes(raw).SequenceEqual(raf) && File.ReadAllBytes(jpg).SequenceEqual(jpeg) &&
                  File.ReadAllText(xmp) == "partner", "RAW round trip preserves original, JPEG and XMP bytes");
        }
    }
}
