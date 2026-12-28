using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using PhotoDesk;

static void Check(bool value, string what)
{
    if (!value) throw new InvalidOperationException(what);
    Console.WriteLine("PASS " + what);
}

static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
static Ticket Key(Photo photo) => new(photo.Id, photo.Version);

var fixture = Path.GetFullPath(args[0]);
if (args is [_, "--live-share"])
{
    try { await NetworkTests.LiveShare(fixture); }
    catch (Exception ex)
    {
        // Even a nested Win32 or SQLite exception can contain the real path.
        var cause = ex.GetBaseException();
        int code = cause is System.ComponentModel.Win32Exception win ? win.NativeErrorCode : cause.HResult;
        var frame = new StackTrace(ex, true).GetFrames().FirstOrDefault(f =>
            f.GetFileName() is string path && Path.GetFileName(path) is "LiveTests.cs" or "LiveCopies.cs");
        Console.Error.WriteLine($"FAIL isolated share test ({cause.GetType().Name}, {code}, " +
            $"{Path.GetFileName(frame?.GetFileName())} line {frame?.GetFileLineNumber()}). Inspect only the reported test child.");
        Environment.ExitCode = 1;
    }
    return;
}
if (args is [_, "--live-copy-test"]) { await NetworkTests.LiveCopyTest(fixture); return; }
if (args.Contains("--ui")) { await DesktopSmoke.Run(fixture); return; }
await UpdateTests.Run();
var home = Directory.CreateTempSubdirectory("PhotoDesk-test-").FullName;
await EditorTests.Run(home, fixture);
FrameTests.Run(home, fixture);
if (args.Contains("--scale")) FrameTests.LargeOriginal(home);
RafPreviewTests.Run(fixture);
TiffPreviewTests.Run(fixture);
await RawPhotoTests.Run(home, fixture);
await LocationTests.Run(home, fixture);
await LensTests.Run(home, fixture);
await TagTests.Run(home, fixture);
await MetadataWriteTests.Run(home, fixture);
NetworkTests.Isolation(home, fixture);
NetworkTests.RootAliases();
await NetworkTests.Identities(home, fixture);
await NetworkTests.BoundedScan(home, fixture);
TrashTests.LegacyCatalog(home, fixture);
TrashTests.RoundTrip(home, fixture);
TrashTests.RefuseUnsafeTarget(home, fixture);
await TrashTests.ReopenPending(home, fixture);
await TrashTests.UndoOnce(home, fixture);
await PreviewCacheTests.RestartAndEvict(home, fixture);
await PreviewCacheTests.OfflineMiss(home, fixture);
await PreviewCacheTests.DelayedDecode(home, fixture);
await PreviewCacheTests.CacheScope(home, fixture);
var png = Path.Combine(Path.GetDirectoryName(fixture)!, "..", "sidebar.png");
if (File.Exists(png))
{
    string portrait = Path.Combine(home, "portrait.png");
    File.Copy(png, portrait);
    using var file = LocalFile.Open(portrait, out var stamp);
    var info = Imaging.ReadInfo(file, stamp);
    var sample = new Photo("example", portrait, stamp, info, "v1");
    var preview = Imaging.Decode(sample, 512);
    Check(info.Height > info.Width && preview[0] == 137 && preview[1] == 80, "portrait PNG thumbnail");
}
var dir = Directory.CreateDirectory(Path.Combine(home, "相册 & 旅行")).FullName;
var child = Directory.CreateDirectory(Path.Combine(dir, "子目录")).FullName;
var root = new Folder(dir, true);
var path = Path.Combine(dir, "海边 & 云.jpg");
File.Copy(fixture, path);
var expected = Hash(path);
var copies = args.Contains("--scale") ? 1000 : 24;
for (int i = 0; i < copies; i++) File.Copy(fixture, Path.Combine(child, $"PhotoDesk-{Guid.NewGuid():N}.jpg"));
File.WriteAllText(Path.Combine(dir, "bad.jpg"), "broken");
File.WriteAllText(Path.Combine(dir, "notes.txt"), "ignore");
var watch = Stopwatch.StartNew();
var first = 0;
var decoded = 0;
async Task<Scan> ScanAll(Catalog catalog, Folder folder)
{
    var scan = new Scan();
    await scan.Run(folder, catalog.Snapshot(), batch =>
    {
        var added = catalog.Merge(batch);
        foreach (var p in added.Take(12 - decoded))
        {
            _ = Imaging.Decode(p, 512);
            if (++decoded == 12) Console.WriteLine($"12 thumbnails decoded at {watch.ElapsedMilliseconds} ms");
        }
        if (added.Count > 0 && first == 0)
        {
            first = added.Count;
            Console.WriteLine($"First batch {first} at {watch.ElapsedMilliseconds} ms (including preview decode)");
            var current = added[0];
            catalog.Edit(Key(current), 3);
        }
        return Task.CompletedTask;
    }, default);
    catalog.Finish(folder, scan);
    return scan;
}

using (var catalog = new Catalog(home))
{
    catalog.Register(root);
    var scan = await ScanAll(catalog, root);
    Check(scan.Skipped == 1 && scan.Unsupported == 1 && catalog.Photos.Count == copies + 1, "scan, corrupt & unsupported files");
    Check(first < copies+1 && catalog.Photos.Values.Any(p => p.Stars == 3), "rating during scan");
    Console.WriteLine($"Scanned {copies+1} photos in {watch.ElapsedMilliseconds} ms");
    var secondary = new Folder(child, false);
    catalog.Register(secondary);
    await ScanAll(catalog, secondary);
    catalog.Detach(secondary);
    Check(catalog.Photos.Count == copies+1,"overlapping roots");
    var main = catalog.Photos.Values.Single(p => p.Path == path);
    var other = catalog.Photos.Values.First(p => p.Id != main.Id);
    var batch = new PhotoEdit[] { new(main.Id, main.Version, 2), new(other.Id, other.Version, 4) };
    File.Move(other.Path, other.Path + ".away");
    try
    {
        try { await catalog.EditBatchAsync(batch, default); throw new Exception("edited missing batch member"); }
        catch (IOException) { }
        Check(catalog.Require(Key(main)).Stars == main.Stars, "batch verification failure leaves earlier ratings intact");
    }
    finally { File.Move(other.Path + ".away", other.Path); }
    await catalog.EditBatchAsync(batch, default);
    using (var reading = new Catalog(home))
        Check(reading.Require(Key(main)).Stars == 2 && reading.Require(Key(other)).Stars == 4,
              "different scores in one batch persist together");
    try { await catalog.EditBatchAsync([batch[0],batch[0]], default); throw new Exception("accepted duplicate batch member"); }
    catch (InvalidOperationException) { }
    await catalog.EditBatchAsync([batch[0] with { Stars = main.Stars }, batch[1] with { Stars = other.Stars }], default);
    catalog.Edit(Key(main), 5);
    Check(Hash(path) == expected, "bytes unchanged on rating");
}

using (var catalog = new Catalog(home))
{
    var main = catalog.Photos.Values.Single(p => p.Path == path);
    Check(main.Stars == 5, "persist ratings on restart");
    var ticket = Key(main);
    File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(2));
    await ScanAll(catalog, root);
    main = catalog.Photos[main.Id];
    Check(main.Stars == 5, "changed version retains rating");
    try { catalog.Edit(ticket, 1); throw new Exception("stale undo"); }
    catch (InvalidOperationException) { }
    File.Move(path,path+".old");
    File.Copy(fixture,path);
    await ScanAll(catalog,root);
    main = catalog.Photos.Values.Single(p => p.Path == path);
    Check(main.Stars == 0 && Hash(path)==expected,"same-path replacement");
    main = catalog.Edit(Key(main), 4);
    Directory.Move(dir,dir+"-offline");
    await ScanAll(catalog,root);
    Check(catalog.Photos[main.Id].Offline,"offline retained");
    Directory.Move(dir+"-offline",dir);
    await ScanAll(catalog,root);
    Check(!catalog.Photos[main.Id].Offline && catalog.Photos[main.Id].Stars==4,"reconnect");
}
using (var catalog = new Catalog(home))
{
    var main = catalog.Photos.Values.Single(p => p.Path == path);
    Check(main.Stars == 4 && Hash(path)==expected, "ratings persist across restart without touching files");
}
Check(Hash(fixture)==expected && Hash(path)==expected,"intact fixture and primary copy");
Directory.Delete(home,true); // Only this test's private temporary directory.
