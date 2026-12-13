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
if (args.Contains("--ui")) { await DesktopSmoke.Run(fixture); return; }
var home = Directory.CreateTempSubdirectory("PhotoDesk-test-").FullName;
TrashTests.LegacyCatalog(home, fixture);
TrashTests.RoundTrip(home, fixture);
TrashTests.RefuseUnsafeTarget(home, fixture);
await TrashTests.ReopenPending(home, fixture);
await TrashTests.UndoOnce(home, fixture);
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
Console.WriteLine($"Isolated test directory {home}");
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
            catalog.Edit(Key(current), 3, null);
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
    catalog.Edit(Key(main), 5, null);
    catalog.Edit(Key(main), null, true);
    Check(Hash(path) == expected, "bytes unchanged on rating and marking");
}

using (var catalog = new Catalog(home))
{
    var main = catalog.Photos.Values.Single(p => p.Path == path);
    Check(main.Marked && main.Stars == 5, "persist ratings and marks on restart");
    var ticket = Key(main);
    File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(2));
    int calls = 0;
    var changed = await catalog.Recycle(main, _ => { calls++; return Task.CompletedTask; });
    await ScanAll(catalog, root);
    main = catalog.Photos[main.Id];
    Check(changed != null && calls == 0 && !main.Marked && main.Stars == 5, "changed version cancels recycle and retains rating");
    try { catalog.Edit(ticket, 1, null); throw new Exception("stale undo"); }
    catch (InvalidOperationException) { }
    main = catalog.Edit(Key(main), null, true);
    File.Move(path,path+".old");
    File.Copy(fixture,path);
    var replacement = await catalog.Recycle(main, _ => { calls++; return Task.CompletedTask; });
    await ScanAll(catalog,root);
    main = catalog.Photos[main.Id];
    Check(replacement != null && calls == 0 && !main.Marked && main.Stars == 0 && Hash(path)==expected,"same-path replacement");
    main = catalog.Edit(Key(main), 4, null);
    Directory.Move(dir,dir+"-offline");
    await ScanAll(catalog,root);
    Check(catalog.Photos[main.Id].Offline,"offline retained");
    Directory.Move(dir+"-offline",dir);
    await ScanAll(catalog,root);
    Check(!catalog.Photos[main.Id].Offline && catalog.Photos[main.Id].Stars==4,"reconnect");
    main = catalog.Edit(Key(main), null, true);
    catalog.Begin(main);
}
using (var catalog = new Catalog(home))
{
    Check(catalog.Interrupted == 1 && !catalog.Photos.Values.Any(p=>p.Marked) && Hash(path)==expected, "no automatic retry after interruption");
    await ScanAll(catalog,root);
    if (args.Contains("--recycle-copy"))
    {
        var item = catalog.Photos.Values.First(p => Path.GetDirectoryName(p.Path)==child);
        item = catalog.Edit(Key(item), null, true);
        var reviewed = catalog.Review([Key(item)]).Single();
        var denied = await catalog.Recycle(reviewed, p=>RecycleBin.Send(p, deny:true));
        Console.WriteLine("Veto: "+denied?.Reason);
        Check(denied != null && Hash(item.Path)==expected && catalog.Photos[item.Id].Marked,"Shell veto keeps original and mark");
        var result = await catalog.Recycle(reviewed, p=>RecycleBin.Send(p));
        Console.WriteLine("Recycle result: "+(result?.Reason ?? "received")+" "+item.Path);
        Check(result==null && !File.Exists(item.Path) && !catalog.Photos.ContainsKey(item.Id),"Recycle Bin receipt for disposable copy");
    }
}
Check(Hash(fixture)==expected && Hash(path)==expected,"intact fixture and primary copy");
Directory.Delete(home,true); // Only this test's private temporary directory.
