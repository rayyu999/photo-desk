using System.IO;
using PhotoDesk;

internal static class LocationTests
{
    // APP1, little-endian TIFF with GPS IFD at byte 26 and two rational triplets.
    public static byte[] Tagged(byte[] jpeg)
    {
        byte[] exif = Convert.FromHexString(
            "FFE1008845786966000049492A0008000000010025880400010000001A00000000000000" +
            "0400010002000200000053000000020005000300000050000000" +
            "03000200020000005700000004000500030000006800000000000000" +
            "16000000010000000F000000010000000000000001000000" +
            "720000000100000006000000010000000F00000002000000");
        return [..jpeg[..2], ..exif, ..jpeg[2..]];
    }

    public static async Task Run(string home, string fixture)
    {
        var root = new Folder(Directory.CreateDirectory(Path.Combine(home, "gps")).FullName, false);
        string path = Path.Combine(root.Path, "sample.jpg");
        byte[] bytes = Tagged(File.ReadAllBytes(fixture));
        File.WriteAllBytes(path, bytes);
        var item = Scan.Read(path, null);
        if (item.Info.Location is not { Lat: -22.25, Lon: < -114.10208 and > -114.10209 })
            throw new Exception($"EXIF GPS S/W rational decoding failed: {item.Info.Location}");
        ulong[] zero = [1UL << 32, 1UL << 32, 1UL << 32], bad = [1, 0, 0];
        if (GeoPoint.FromExif("N", zero, "E", zero) != null ||
            GeoPoint.FromExif("S", bad, "E", zero) != null ||
            GeoPoint.FromExif("N", [1UL << 32 | 91, ..zero[1..]], "E", zero) != null)
            throw new Exception("Invalid GPS coordinates accepted");
        string dbPath = Path.Combine(home, "gps-db");
        using (var db = new Catalog(dbPath))
        {
            db.Register(root);
            var old = db.Merge([item with { Info = item.Info with { Location = null, LocationChecked = false } }]).Single();
            db.Edit(new Ticket(old.Id, old.Version), 4);
            var scan = db.CreateScan();
            await scan.Run(root, db.Snapshot(), batch => { db.Merge(batch); return Task.CompletedTask; }, default);
            if (db.Snapshot()[path].Version != old.Version) throw new Exception("GPS backfill changed ticket");
        }
        using var reopened = new Catalog(dbPath);
        var saved = reopened.Snapshot()[path];
        if (saved.Stars != 4 || saved.Info.Location != item.Info.Location ||
            !ReferenceEquals(Scan.Read(path, saved).Info, saved.Info) || !File.ReadAllBytes(path).SequenceEqual(bytes))
            throw new Exception("GPS backfill should preserve original, rating and hot cache");
        Console.WriteLine("PASS EXIF GPS, invalid coordinates, old catalog backfill and warm scan");
    }
}
