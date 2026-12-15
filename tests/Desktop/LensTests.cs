using System.Buffers.Binary;
using System.IO;
using System.Text;
using PhotoDesk;

internal static class LensTests
{
    // WIC returns NUL-padded EXIF ASCII tags as string[]; reproduce Fuji's 64-byte
    // LensModel field with an Exif IFD pointer and inline LensMake.
    static byte[] WithLens(byte[] jpeg, string lens)
    {
        const int makeLength = 9, modelLength = 64;
        const int ifd0 = 8, exifIfd = 26, makeOffset = 56, modelOffset = 66;
        var tiff = new byte[modelOffset + modelLength];
        "II"u8.CopyTo(tiff);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(2), 42);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(4), ifd0);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(ifd0), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(ifd0 + 2), 0x8769);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(ifd0 + 4), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(ifd0 + 6), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(ifd0 + 10), exifIfd);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(exifIfd), 2);
        int entry = exifIfd + 2;
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(entry), 0xA433);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(entry + 2), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(entry + 4), makeLength);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(entry + 8), makeOffset);
        entry += 12;
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(entry), 0xA434);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(entry + 2), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(entry + 4), modelLength);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(entry + 8), modelOffset);
        Encoding.ASCII.GetBytes("FUJIFILM", tiff.AsSpan(makeOffset, makeLength));
        Encoding.ASCII.GetBytes(lens, tiff.AsSpan(modelOffset, modelLength));
        int segmentLength = 2 + 6 + tiff.Length;
        byte[] exif = [0xFF, 0xE1, (byte)(segmentLength >> 8), (byte)segmentLength,
                       (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0, ..tiff];
        return [..jpeg[..2], ..exif, ..jpeg[2..]];
    }

    public static async Task Run(string home, string fixture)
    {
        string lens = "XF16-55mmF2.8 R LM WR II";
        var root = new Folder(Directory.CreateDirectory(Path.Combine(home, "lens")).FullName, false);
        string path = Path.Combine(root.Path, "sample.jpg");
        byte[] bytes = WithLens(File.ReadAllBytes(fixture), lens);
        File.WriteAllBytes(path, bytes);
        var item = Scan.Read(path, null);
        if (item.Info.Lens != lens) throw new Exception($"NUL-padded LensModel not decoded: {item.Info.Lens}");
        string dbPath = Path.Combine(home, "lens-db");
        using (var db = new Catalog(dbPath))
        {
            db.Register(root);
            // Simulate a v0.13 catalog record that already cached empty lens metadata.
            var old = db.Merge([item with { Info = item.Info with { Lens = null, LocationChecked = true, MetaVersion = 0 } }]).Single();
            db.Edit(new Ticket(old.Id, old.Version), 5);
            var scan = db.CreateScan();
            await scan.Run(root, db.Snapshot(), batch => { db.Merge(batch); return Task.CompletedTask; }, default);
            if (db.Snapshot()[path].Version != old.Version) throw new Exception("Lens backfill changed ticket");
        }
        using var reopened = new Catalog(dbPath);
        var saved = reopened.Snapshot()[path];
        if (saved.Stars != 5 || saved.Info.Lens != lens || saved.Info.MetaVersion != Imaging.MetaVersion ||
            !ReferenceEquals(Scan.Read(path, saved).Info, saved.Info) || !File.ReadAllBytes(path).SequenceEqual(bytes))
            throw new Exception("Lens backfill should preserve original, rating and hot cache");
        Console.WriteLine("PASS EXIF lens string arrays, old catalog lens backfill and warm scan");
    }
}
