using System.IO;
using System.Text.Json;

namespace PhotoDesk;

internal sealed partial class Session
{
    readonly Dictionary<string, (string Batch, Ticket[] Items)> undo = [];

    bool refreshing;
    async Task RefreshBin(bool inspectAll = true)
    {
        refreshing = true;
        try
        {
            await db.ReconcileAsync(lifetime);
            await PendingRemovals;
            if (inspectAll) await db.RefreshTrashAsync(lifetime);
            Library();
        }
        finally { refreshing = false; }
    }

    Photo[] Selection(string action, JsonElement message, List<Issue> issues)
    {
        if (action == "undoBatch")
        {
            var token = message.GetProperty("token").GetString();
            if (token == null || !undo.Remove(token, out var snapshot))
                throw new InvalidOperationException("撤销已过期，请打开回收站查看");
            var matching = new List<Photo>();
            foreach (var t in snapshot.Items)
            {
                if (db.Photos.TryGetValue(t.Id, out var p) && p.Version == t.Version &&
                    p.Trashed && p.TrashBatch == snapshot.Batch) matching.Add(p);
                else issues.Add(new(p?.Path ?? "", "已恢复、已清理或批次已变化，已跳过"));
            }
            return matching.ToArray();
        }
        if (action is not ("recycle" or "emptyBin"))
            return [db.RequireTrash(message.GetProperty("item").Deserialize<Ticket>(Json)!)];

        var tickets = message.GetProperty("items").Deserialize<Ticket[]>(Json)!;
        if (action == "recycle")
        {
            // Always validate the entire pending snapshot. An explicit subset
            // can only narrow it; reject unknown IDs rather than recycling all.
            var reviewed = db.Review(tickets);
            if (!message.TryGetProperty("selected", out var selected)) return reviewed;
            var ids = selected.Deserialize<HashSet<string>>(Json)!;
            var subset = reviewed.Where(p => ids.Contains(p.Id)).ToArray();
            if (subset.Length == 0 || subset.Length != ids.Count || ids.Count != selected.GetArrayLength())
                throw new InvalidOperationException("选中的待删照片已变化，请重新确认");
            return subset;
        }
        if (tickets.Length == 0 || tickets.Length != db.Photos.Values.Count(p => p.Trashed) ||
            tickets.Select(t => t.Id).Distinct().Count() != tickets.Length)
            throw new InvalidOperationException("回收站清单已变化，请重新确认");
        return tickets.Select(db.RequireTrash).ToArray();
    }

    // Only after validating the full snapshot, exclude anything unavailable
    // at review. The fresh file probe may narrow this set, never expand it.
    Photo[] ApprovedForDeletion(Photo[] reviewed, JsonElement message, List<Issue> issues)
    {
        var keep = message.TryGetProperty("keep", out var excluded) ? excluded.Deserialize<HashSet<string>>(Json) : null;
        var approved = new List<Photo>();
        foreach (var p in reviewed)
        {
            if (db.BinStatus(p) == "ok" && keep?.Contains(p.Id) != true) approved.Add(p);
            else issues.Add(new(p.TrashPath ?? p.Path, "复核时文件缺失、已变化或无法核实，请刷新并重新确认"));
        }
        return approved.ToArray();
    }

    async Task BinCommand(string action, JsonElement message)
    {
        var issues = new List<Issue>();
        var warnings = new List<Issue>();
        var selection = Selection(action, message, issues);
        if (action is "emptyBin" or "purge") selection = ApprovedForDeletion(selection, message, issues);
        var batchId = action == "recycle" ? Trash.NewBatch() : null;
        var moved = new List<Photo>();
        int count = 0;
        string? token = null;
        using var batch = new Trash.Batch();
        foreach (var p in selection)
        {
            try
            {
                if (action == "forgetMissing") await db.ForgetMissingAsync(p);
                else
                {
                    if (p.Trashed && await db.CheckTrashAsync(p, reportErrors: true) != "ok")
                        throw new IOException("回收文件缺失、已变化或无法核实，请刷新回收站");
                    var plan = action switch
                    {
                        "recycle" => Trash.Plan(p, db.Folders, batchId!),
                        "restore" or "undoBatch" => Trash.PlanRestore(p),
                        "purge" or "emptyBin" => Trash.PlanPurge(p),
                        _ => throw new InvalidOperationException("未知回收操作")
                    };
                    var receipt = db.Receipt(p);
                    var op = db.Begin(plan);
                    Exception? failure = null;
                    try { await Task.Run(() => batch.Execute(plan, receipt)); }
                    catch (Exception ex) { failure = ex; }

                    // A failed rename may already have reached disk. Delete may
                    // also be deferred by another open handle. Probe before deciding.
                    if (failure != null || plan.Action == "purge")
                    {
                        var outcome = await db.ReconcileOneAsync(op, lifetime);
                        if (outcome is "cancelled" or "interrupted")
                            throw new IOException(failure?.Message ?? "暂时无法核实删除结果，请刷新回收站", failure);
                    }
                    else db.Complete(op, plan.After, plan.Action == "trash" ? "trashed" : "restored");
                    if (action == "recycle") moved.Add(plan.After!);
                }
                count++;
            }
            catch (Exception ex) { issues.Add(new(p.Path, LocalFile.Reason(p.Path, ex))); }
        }

        if (moved.Count != 0)
        {
            var receipts = new List<ManifestReceipt>();
            warnings.AddRange(await Task.Run(() => Trash.WriteManifest(moved, receipts.Add)));
            foreach (var receipt in receipts)
            {
                try { db.Store(receipt); }
                catch (Exception ex) { warnings.Add(new(receipt.Root, "清单回执保存失败：" + ex.Message)); }
            }
            token = Guid.NewGuid().ToString("N");
            undo[token] = (batchId!, moved.Select(p => new Ticket(p.Id, p.Version)).ToArray());
        }
        await PendingRemovals;
        Library();
        Post("binResult", new { action, count, issues, warnings, token, batch = batchId });
    }
}
