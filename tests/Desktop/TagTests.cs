using System.IO;
using System.Text.Json;
using PhotoDesk;

internal static class TagTests
{
    static void Check(bool value, string what)
    {
        if (!value) throw new InvalidOperationException(what);
        Console.WriteLine("PASS " + what);
    }

    static Ticket Key(Photo p) => new(p.Id, p.Version);

    static void Reject(Action action, string what)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Expected rejection: " + what);
    }

    static string Hash(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));

    public static async Task Run(string home, string fixture)
    {
        var dir = Directory.CreateDirectory(Path.Combine(home, "tags")).FullName;
        var root = new Folder(dir, true);
        string path = Path.Combine(dir, "tagged.jpg");
        File.Copy(fixture, path);
        var expected = Hash(path);
        string dbPath = Path.Combine(home, "tags-db");
        Photo photo;
        using (var db = new Catalog(dbPath))
        {
            db.Register(root);
            var scan = db.CreateScan();
            await scan.Run(root, db.Snapshot(), batch => { db.Merge(batch); return Task.CompletedTask; }, default);
            Check(scan.Issues.Count == 0, "tag fixture scanned");
            photo = db.Snapshot()[path];
            var edited = db.Edit(Key(photo), tags: [" 旅行 ", "街拍  夜景", "旅行", "Street", "street"]);
            Check(string.Join("|", PhotoTags.Split(edited.Tags)) == "旅行|街拍 夜景|Street",
                  "tags trimmed, whitespace collapsed and deduplicated case-insensitively");
            Check(edited.Stars == 0 && Hash(path) == expected, "tagging never touches the original file or rating");
            photo = edited;

            Reject(() => db.Edit(Key(photo), tags: [" "]), "blank tag");
            Reject(() => db.Edit(Key(photo), tags: [new string('长', 33)]), "tag over 32 characters");
            Reject(() => db.Edit(Key(photo), tags: ["bad\u0001tag"]), "control character in tag");
            Reject(() => db.Edit(Key(photo), tags: Enumerable.Range(0, 31).Select(i => "标签" + i).ToArray()), "over 30 tags");
            Reject(() => db.Edit(Key(photo), stars: null, tags: null), "empty edit");
            Reject(() => db.Edit(Key(photo), stars: 6, tags: ["旅行"]), "invalid rating alongside tags");
            Reject(() => db.Edit(new Ticket(photo.Id, "stale"), tags: ["旅行"]), "stale ticket");
            Check(string.Join("|", PhotoTags.Split(db.Require(Key(photo)).Tags)) == "旅行|街拍 夜景|Street",
                  "rejected tag edits leave stored tags intact");

            var rated = db.Edit(Key(photo), 4);
            Check(rated.Stars == 4 && PhotoTags.Split(rated.Tags).Length == 3, "rating and tags coexist");

            db.Edit(Key(photo), tags: [" 旅行 ", "人像"]);
            photo = db.Require(Key(photo));
            Check(string.Join("|", PhotoTags.Split(photo.Tags)) == "旅行|人像", "replacing a tag list keeps order");
            var single = db.Edit(Key(photo), tags: []);
            Check(single.Tags.Length == 0 && single.Stars == 4, "clearing tags preserves rating");
            db.Edit(Key(photo), tags: ["旅行", "人像"]);
            photo = db.Require(Key(photo));
        }

        using (var db = new Catalog(dbPath))
        {
            var saved = db.Snapshot()[path];
            Check(string.Join("|", PhotoTags.Split(saved.Tags)) == "旅行|人像" && saved.Stars == 4,
                  "tags and rating persist after reopen");

            // Same identity with modified content keeps tags; a replaced file clears them.
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(2));
            var scan = db.CreateScan();
            await scan.Run(root, db.Snapshot(), batch => { db.Merge(batch); return Task.CompletedTask; }, default);
            var changed = db.Snapshot()[path];
            Check(changed.Version != saved.Version && string.Join("|", PhotoTags.Split(changed.Tags)) == "旅行|人像",
                  "modified content retains tags on a new version");
            Check(db.Edit(Key(changed), 3).Stars == 3 && db.Photos[changed.Id].Stars == 3, "rating after content change");

            // Batch edits: both changed, or nothing changes when one file is missing.
            string second = Path.Combine(dir, "second.jpg");
            File.Copy(fixture, second);
            var scan2 = db.CreateScan();
            await scan2.Run(root, db.Snapshot(), batch => { db.Merge(batch); return Task.CompletedTask; }, default);
            var other = db.Snapshot()[second];
            var edits = new PhotoEdit[]
            {
                new(changed.Id, changed.Version, 5, ["旅行", "人像", "夜景"]),
                new(other.Id, other.Version, Tags: ["扫街"])
            };
            File.Move(second, second + ".away");
            try
            {
                try { await db.EditBatchAsync(edits, default); throw new InvalidOperationException("batch with missing file succeeded"); }
                catch (IOException) { }
            }
            finally { File.Move(second + ".away", second); }
            Check(string.Join("|", PhotoTags.Split(db.Require(Key(changed)).Tags)) == "旅行|人像" &&
                  db.Require(Key(other)).Tags.Length == 0, "failed batch edit rolls back every tag and rating");
            await db.EditBatchAsync(edits, default);
            var after = db.Require(Key(changed));
            Check(after.Stars == 5 && string.Join("|", PhotoTags.Split(after.Tags)) == "旅行|人像|夜景" &&
                  string.Join("|", PhotoTags.Split(db.Require(Key(other)).Tags)) == "扫街",
                  "batch tag and rating edits commit together");

            // Camera and lens overrides persist, survive content changes, allow clear/restore, and never modify files.
            var geared = db.Edit(Key(after), hasCamera: true, camera: "  Rolleiflex   3.5E2 ", hasLens: true, lens: " Planar  75mm f/3.5 ");
            Check(geared.CameraOverride == "Rolleiflex 3.5E2" && geared.LensOverride == "Planar 75mm f/3.5" &&
                  geared.Stars == 5 && string.Join("|", PhotoTags.Split(geared.Tags)) == "旅行|人像|夜景" &&
                  Hash(path) == expected, "gear overrides normalize and leave file, stars and tags intact");
            Reject(() => db.Edit(Key(geared), hasCamera: true, camera: new string('A', 81)), "camera over 80 characters");
            Reject(() => db.Edit(Key(geared), hasLens: true, lens: "Bad\u0001Lens"), "control character in lens");
            var clearedLens = db.Edit(Key(geared), hasLens: true, lens: "   ");
            Check(clearedLens.CameraOverride == "Rolleiflex 3.5E2" && clearedLens.LensOverride == "",
                  "blank gear override stores explicit empty clear");
            var restoredLens = db.Edit(Key(clearedLens), hasLens: true, lens: null);
            Check(restoredLens.CameraOverride == "Rolleiflex 3.5E2" && restoredLens.LensOverride is null,
                  "null gear override restores original EXIF");
            await db.EditBatchAsync([
                new(restoredLens.Id, restoredLens.Version, HasCamera: true, Camera: "Konica Hexar AF", HasLens: true, Lens: "Hexar 35mm F2"),
                new(other.Id, other.Version, HasCamera: true, Camera: "Konica Hexar AF", HasLens: true, Lens: "Hexar 35mm F2")
            ], default);
            after = db.Require(Key(restoredLens));
            Check(after.CameraOverride == "Konica Hexar AF" && after.LensOverride == "Hexar 35mm F2" &&
                  db.Require(Key(other)).CameraOverride == "Konica Hexar AF", "batch gear edits commit together");

            // Trash journal round trips must compare tags by value, not array identity.
            var plan = Trash.Plan(after, [root], Trash.NewBatch());
            Check(PhotoTags.Split(plan.After!.Tags).SequenceEqual(PhotoTags.Split(after.Tags)), "trash plan keeps tags");
            Check(plan.After!.CameraOverride == "Konica Hexar AF" && plan.After!.LensOverride == "Hexar 35mm F2",
                  "trash plan keeps gear overrides");
            var round = JsonSerializer.Deserialize<TrashPlan>(JsonSerializer.Serialize(plan))!;
            Trash.ValidatePlan(round);
            var restored = Trash.PlanRestore(round.After!);
            var roundRestore = JsonSerializer.Deserialize<TrashPlan>(JsonSerializer.Serialize(restored))!;
            Trash.ValidatePlan(roundRestore);
            Check(string.Join("|", PhotoTags.Split(roundRestore.After!.Tags)) == "旅行|人像|夜景" &&
                  roundRestore.After!.CameraOverride == "Konica Hexar AF" && roundRestore.After!.LensOverride == "Hexar 35mm F2",
                  "trash journal round trip validates and keeps tags and gear overrides");

            File.Move(path, path + ".old");
            File.Copy(fixture, path);
            var scan3 = db.CreateScan();
            await scan3.Run(root, db.Snapshot(), batch => { db.Merge(batch); return Task.CompletedTask; }, default);
            var replacement = db.Snapshot()[path];
            Check(replacement.Version != after.Version && replacement.Stamp.Identity != after.Stamp.Identity &&
                  replacement.Stars == 0 && replacement.Tags.Length == 0 &&
                  replacement.CameraOverride is null && replacement.LensOverride is null,
                  "replaced file at the same path starts without tags or gear overrides");
        }

        using (var db = new Catalog(dbPath))
        {
            var persistedOther = db.Snapshot()[Path.Combine(dir, "second.jpg")];
            Check(persistedOther.CameraOverride == "Konica Hexar AF" && persistedOther.LensOverride == "Hexar 35mm F2",
                  "gear overrides persist after reopen");
        }

        // Legacy rows without a Tags or override property load with defaults.
        var legacy = JsonSerializer.Deserialize<Photo>(
            JsonSerializer.Serialize(photo with { Tags = "", CameraOverride = null, LensOverride = null }).Replace(",\"Tags\":\"\"", ""))!;
        Check(PhotoTags.Split(legacy.Tags).Length == 0 && legacy.CameraOverride is null && legacy.LensOverride is null,
              "legacy photo row defaults to no tags or gear overrides");
        Check(Hash(fixture) == expected, "fixture untouched");
    }
}
