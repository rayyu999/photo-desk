using System.IO;
using System.Text.Json;

namespace PhotoDesk;

internal sealed partial class Catalog
{
    // Only unresolved operations reserve a path. Scanning must not reinterpret a
    // replacement as the old photo while the result of a move is unknown.
    readonly Dictionary<string, TrashPlan> operations = [];
    readonly HashSet<string> reserved = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> availability = [];

    // Notify cache owners only after SQLite has committed the removal.
    public event Action<string>? Removed;

    void RemoveRecord(string id)
    {
        byId.Remove(id);
        Removed?.Invoke(id);
    }

    void LoadOperations()
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT op, detail FROM journal WHERE detail IS NOT NULL AND
                (state='pending' OR op IN (SELECT op FROM unresolved))
            """;
        using var rows = cmd.ExecuteReader();
        while (rows.Read())
        {
            var plan = JsonSerializer.Deserialize<TrashPlan>(rows.GetString(1))!;
            operations.Add(rows.GetString(0), plan);
            reserved.Add(plan.Before.Path);
        }
    }

    public string Begin(TrashPlan plan)
    {
        Trash.ValidatePlan(plan);
        var before = plan.Before;
        if (byId.GetValueOrDefault(before.Id) != before || reserved.Contains(before.Path) ||
            plan.Action == "trash" && (!before.Marked || !Active(before) ||
                !Folders.Any(f => f.Path == plan.After!.TrashRoot && f.Contains(before.Path))))
            throw new InvalidOperationException("照片已变化或上次操作尚未核实，请刷新后重试");
        var op = Guid.NewGuid().ToString("N");
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO journal(op,photo,state,detail) VALUES($op,$photo,'pending',$detail)";
        cmd.Parameters.AddWithValue("$op", op);
        cmd.Parameters.AddWithValue("$photo", JsonSerializer.Serialize(before));
        cmd.Parameters.AddWithValue("$detail", JsonSerializer.Serialize(plan));
        cmd.ExecuteNonQuery();
        operations.Add(op, plan);
        reserved.Add(before.Path);
        return op;
    }

    public void Complete(string op, Photo? result, string state) => Commit(op, result, state, false);

    void Commit(string op, Photo? result, string state, bool unresolved)
    {
        var plan = operations[op];
        var id = plan.Before.Id;
        var valid = state switch
        {
            "trashed" => plan.Action == "trash" && result == plan.After,
            "restored" => plan.Action == "restore" && result == plan.After,
            "purged" => plan.Action == "purge" && result == null,
            "cancelled" or "interrupted" => result != null && (result with { Offline = plan.Before.Offline }) == plan.Before,
            _ => false
        };
        if (!valid) throw new InvalidOperationException("无效的回收结果");
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE journal SET state=$state WHERE op=$op AND state IN ('pending','interrupted')";
        cmd.Parameters.AddWithValue("$op", op);
        cmd.Parameters.AddWithValue("$state", state);
        if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("回收日志已变化");
        cmd.CommandText = unresolved ? "INSERT OR IGNORE INTO unresolved VALUES($op)" : "DELETE FROM unresolved WHERE op=$op";
        cmd.ExecuteNonQuery();
        cmd.Parameters.AddWithValue("$id", id);
        if (result == null) cmd.CommandText = "DELETE FROM photos WHERE id=$id";
        else
        {
            cmd.CommandText = "UPDATE photos SET body=$body WHERE id=$id";
            cmd.Parameters.AddWithValue("$body", JsonSerializer.Serialize(result));
        }
        if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("回收记录已变化");
        // The path can have been reimported and then vacated since the move.
        // A verified restore supersedes that stale active index entry only.
        var stale = state == "restored" ? byPath.GetValueOrDefault(plan.Before.Path) : null;
        if (stale != null && stale.Id != id)
        {
            cmd.CommandText = "DELETE FROM photos WHERE id=$stale";
            cmd.Parameters.AddWithValue("$stale", stale.Id);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        if (stale != null && stale.Id != id) RemoveRecord(stale.Id);
        if (!unresolved)
        {
            operations.Remove(op);
            reserved.Remove(plan.Before.Path);
        }
        if (result == null) RemoveRecord(id);
        else Remember(result);
        availability.Remove(id);
    }

    public void Store(ManifestReceipt receipt)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO receipts VALUES($root,$batch,$digest)";
        cmd.Parameters.AddWithValue("$root", receipt.Root);
        cmd.Parameters.AddWithValue("$batch", receipt.Batch);
        cmd.Parameters.AddWithValue("$digest", receipt.Digest);
        cmd.ExecuteNonQuery();
    }

    public ManifestReceipt? Receipt(Photo photo)
    {
        if (!photo.Trashed) return null;
        Trash.Validate(photo);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT digest FROM receipts WHERE root=$root AND batch=$batch";
        cmd.Parameters.AddWithValue("$root", photo.TrashRoot!);
        cmd.Parameters.AddWithValue("$batch", photo.TrashBatch!);
        return cmd.ExecuteScalar() is string digest ? new(photo.TrashRoot!, photo.TrashBatch!, digest) : null;
    }

    // File.Exists collapses denied access, offline volumes and missing paths.
    // Walk from the root so a missing child behind a junction never counts.
    static string Probe(Photo photo, string root, bool reportErrors = false)
    {
        try
        {
            LocalFile.CheckPath(root);
            var parent = root;
            foreach (var part in Path.GetRelativePath(root, photo.ReadPath).Split('\\'))
            {
                var path = Path.Combine(parent, part);
                try { LocalFile.CheckAttributes(File.GetAttributes(path)); }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    LocalFile.CheckPath(parent);
                    LocalFile.CheckDirectory(parent);
                    return "missing";
                }
                parent = path;
            }
            using var file = LocalFile.OpenScanned(photo.ReadPath, out var stamp, out var legacy);
            return stamp.Matches(photo.Stamp, legacy) ? "ok" : "changed";
        }
        catch (Exception) when (!reportErrors) { return "offline"; }
    }

    static string InspectTrash(Photo p, bool reportErrors = false)
    {
        try { Trash.Validate(p); }
        catch (Exception) { return "unverified"; }
        return Probe(p, p.TrashRoot!, reportErrors);
    }

    public string? BinStatus(Photo p) => !p.Trashed ? null : reserved.Contains(p.Path)
        ? "unverified" : availability.GetValueOrDefault(p.Id, p.Offline ? "offline" : "ok");

    public async Task<string> CheckTrashAsync(Photo p, bool reportErrors = false)
    {
        if (reserved.Contains(p.Path)) return "unverified";
        try { return availability[p.Id] = await Task.Run(() => InspectTrash(p, reportErrors)); }
        catch { availability[p.Id] = "offline"; throw; }
    }

    public async Task RefreshTrashAsync(CancellationToken token)
    {
        var photos = byId.Values.Where(p => p.Trashed && !reserved.Contains(p.Path)).ToArray();
        var statuses = await Task.Run(() => photos.Select(p =>
        {
            token.ThrowIfCancellationRequested();
            return InspectTrash(p);
        }).ToArray(), token);
        token.ThrowIfCancellationRequested();
        for (int i = 0; i < photos.Length; i++) availability[photos[i].Id] = statuses[i];
    }

    public async Task ForgetMissingAsync(Photo p)
    {
        if (BinStatus(p) != "missing" || await CheckTrashAsync(p) != "missing" ||
            byId.GetValueOrDefault(p.Id) != p)
            throw new IOException("无法确认文件缺失，请刷新回收站");
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM photos WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", p.Id);
        cmd.ExecuteNonQuery();
        RemoveRecord(p.Id);
        availability.Remove(p.Id);
    }

    public async Task ReconcileAsync(CancellationToken token)
    {
        foreach (var op in operations.Keys.ToArray())
        {
            token.ThrowIfCancellationRequested();
            await ReconcileOneAsync(op, token);
        }
    }

    public async Task<string> ReconcileOneAsync(string op, CancellationToken token)
    {
        var plan = operations[op];
        var (action, before, after) = plan;
        if (!byId.TryGetValue(before.Id, out var current) || (current with { Offline = before.Offline }) != before)
            throw new InvalidOperationException("回收日志与照片记录不符");
        var (source, target) = await Task.Run(() =>
        {
            try
            {
                var root = Trash.ValidatePlan(plan).TrashRoot!;
                return (Probe(before, root), after == null ? null : Probe(after, root));
            }
            catch (Exception) { return ("unverified", null); }
        }, token);
        token.ThrowIfCancellationRequested();

        if (source == "missing" && (action == "purge" || target == "ok"))
        {
            var success = action switch { "trash" => "trashed", "restore" => "restored", _ => "purged" };
            Complete(op, after, success);
            return success;
        }
        if (source == "ok" && action != "purge")
        {
            Complete(op, before with { Offline = false }, "cancelled");
            return "cancelled";
        }

        // A matching purge source means the purge did not finish. A new
        // explicit request may proceed. Unknown outcomes need another probe.
        bool uncertain = source is "offline" or "unverified" ||
            target is "offline" or "unverified" ||
            source == "changed" && target == "ok";
        Commit(op, before with { Offline = source != "ok" }, "interrupted", uncertain);
        if (before.Trashed) availability[before.Id] = source;
        Interrupted++;
        return "interrupted";
    }
}
