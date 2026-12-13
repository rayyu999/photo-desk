using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace PhotoDesk;

internal sealed record ManifestReceipt(string Root, string Batch, string Digest);
internal sealed record TrashPlan(string Action, Photo Before, Photo? After);

internal static class Trash
{
    internal const string Bin = ".photodesk-trash";
    const string Manifest = "manifest.json";
    const string DateFormat = "yyyyMMdd-HHmmss";

    public static string NewBatch() => DateTime.Now.ToString(DateFormat, CultureInfo.InvariantCulture)
        + "-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(2));

    static string Destination(string original, string root, string batch)
    {
        // Validate the UNC server and share too. Path.GetPathRoot does not
        // include the separator after a share and may include a device prefix.
        LocalFile.Validate(root, importing: true);
        LocalFile.Validate(original, importing: true);
        if (batch.Length != 20 || batch[15] != '-' || !batch[16..].All(char.IsAsciiHexDigit) ||
            !DateTime.TryParseExact(batch[..15], DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
            !LocalFile.Supported(original) || Path.GetFullPath(root) != root || Path.GetFullPath(original) != original ||
            !new Folder(root, true).Contains(original))
            throw new IOException("无效的回收路径或批次");
        var relative = Path.GetRelativePath(root, original);
        if (relative == "." || relative.StartsWith(@"..\") || Path.IsPathRooted(relative))
            throw new IOException("照片不属于此根目录");
        return Path.Combine(root, Bin, batch, relative);
    }

    public static TrashPlan Plan(Photo photo, IReadOnlyList<Folder> roots, string batch)
    {
        var root = roots.Where(r => r.Contains(photo.Path)).MaxBy(r => r.Path.Length)?.Path
            ?? throw new IOException("照片不属于导入目录");
        return Move(photo, root, batch, DateTimeOffset.Now);
    }

    static TrashPlan Move(Photo photo, string root, string batch, DateTimeOffset timestamp)
    {
        if (photo.Trashed || photo.Offline)
            throw new IOException(photo.Path.StartsWith(@"\\") ? "照片已离线，请检查 NAS 连接" : "照片不在图库或已离线");
        return new("trash", photo, photo with
        {
            Trashed = true, Marked = false, TrashRoot = root, TrashBatch = batch, TrashAt = timestamp,
            TrashPath = Destination(photo.Path, root, batch)
        });
    }

    internal static void Validate(Photo p)
    {
        if (!p.Trashed || p.TrashRoot == null || p.TrashBatch == null || p.TrashAt == null ||
            Destination(p.Path, p.TrashRoot, p.TrashBatch) != p.TrashPath)
            throw new IOException("回收记录与路径不符");
    }

    public static TrashPlan PlanRestore(Photo photo)
    {
        Validate(photo);
        return new("restore", photo, photo with
        {
            Trashed = false, Marked = false, Offline = false, TrashRoot = null, TrashBatch = null,
            TrashPath = null, TrashAt = null
        });
    }

    public static TrashPlan PlanPurge(Photo photo)
    {
        Validate(photo);
        return new("purge", photo, null);
    }

    internal static Photo ValidatePlan(TrashPlan plan)
    {
        var (action, before, after) = plan;
        var stored = action == "trash" ? after ?? throw new IOException("缺少回收目标") : before;
        Validate(stored);
        var expected = action switch
        {
            "trash" => Move(before, stored.TrashRoot!, stored.TrashBatch!, stored.TrashAt!.Value),
            "restore" => PlanRestore(before),
            "purge" => PlanPurge(before),
            _ => throw new IOException("未知回收操作")
        };
        if (plan != expected) throw new IOException("回收计划与记录不符");
        return stored;
    }

    public static void Execute(TrashPlan plan, ManifestReceipt? receipt = null)
    {
        using var batch = new Batch();
        batch.Execute(plan, receipt);
    }

    // Keep each exclusively created batch directory pinned across all moves for that root.
    internal sealed class Batch : IDisposable
    {
        readonly Dictionary<string, SafeFileHandle> created = new(StringComparer.OrdinalIgnoreCase);
        internal Action? BeforeRename { get; init; }

        public void Execute(TrashPlan plan, ManifestReceipt? receipt = null)
        {
            var (action, before, after) = plan;
            var stored = ValidatePlan(plan);
            var root = stored.TrashRoot!;
            LocalFile.CheckPath(root);
            using (var dirs = new Parents())
            {
                dirs.Pin(Path.GetDirectoryName(before.ReadPath)!);
                using var file = Open(before.ReadPath, DeleteAccess | Read);
                var stamp = LocalFile.Inspect(file, before.ReadPath, out var legacy, writable: true);
                if (!stamp.Matches(before.Stamp, legacy))
                    throw new IOException("照片已修改或被替换，请刷新图库");
                if (action == "purge")
                {
                    Delete(file);
                }
                else
                {
                    if (action == "trash")
                    {
                        var bin = Path.Combine(root, Bin);
                        var folder = Path.Combine(bin, stored.TrashBatch!);
                        if (!created.ContainsKey(folder))
                        {
                            dirs.Pin(bin, create: true);
                            try { File.SetAttributes(bin, File.GetAttributes(bin) | FileAttributes.Hidden); }
                            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                            if (!CreateDirectory(folder, 0)) throw new Win32Exception();
                            created.Add(folder, PinDirectory(folder));
                        }
                    }
                    var target = dirs.Pin(Path.GetDirectoryName(after!.ReadPath)!, create: true);
                    Rename(file, target, after.ReadPath, BeforeRename);
                    // Reopen the destination while the source handle still denies writes
                    // and renames. An SMB handle can retain its pre-rename path.
                    using var moved = Open(after.ReadPath, Read, share: FileShare.Read | FileShare.Delete);
                    var final = LocalFile.Inspect(moved, after.ReadPath, out var finalLegacy);
                    if (!final.Matches(after.Stamp, finalLegacy))
                        throw new IOException("移动后无法确认照片身份");
                }
            }
            if (action != "trash") Cleanup(before, receipt);
        }

        public void Dispose()
        {
            foreach (var handle in created.Values) handle.Dispose();
            created.Clear();
        }
    }

    internal const uint DeleteAccess = 0x10000, Read = 0x80000000, Write = 0x40000000;
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, nint security,
        FileMode mode, uint flags, nint template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateDirectory(string path, nint security);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, byte[] data, int size);

    internal static SafeFileHandle Open(string path, uint access, FileMode mode = FileMode.Open, FileShare share = FileShare.Read)
    {
        // OPEN_REPARSE_POINT and BACKUP_SEMANTICS. File handles deny writes and renames by default.
        var file = CreateFile(path, access, share, 0, mode, 0x02200000, 0);
        if (file.IsInvalid) throw new Win32Exception();
        return file;
    }

    static SafeFileHandle PinDirectory(string path)
    {
        // FILE_LIST_DIRECTORY enforces sharing. Rename requires sharing writes on the destination directory.
        var handle = Open(path, 0x81, share: FileShare.ReadWrite);
        try { LocalFile.Inspect(handle, path, directory: true); return handle; }
        catch { handle.Dispose(); throw; }
    }

    internal sealed class Parents : IDisposable
    {
        readonly Dictionary<string, SafeFileHandle> handles = new(StringComparer.OrdinalIgnoreCase);

        public SafeFileHandle Pin(string path, bool create = false)
        {
            path = Path.TrimEndingDirectorySeparator(path);
            if (handles.TryGetValue(path, out var handle)) return handle;
            if (Path.GetDirectoryName(path) is string parent)
            {
                Pin(parent, create);
                if (create && !CreateDirectory(path, 0) && Marshal.GetLastWin32Error() != 183)
                    throw new Win32Exception();
            }
            handle = PinDirectory(path);
            handles.Add(path, handle);
            return handle;
        }

        public void Dispose()
        {
            foreach (var handle in handles.Values) handle.Dispose();
        }
    }

    [DllImport("ntdll.dll")]
    static extern int NtSetInformationFile(SafeFileHandle file, out IoStatus status, byte[] data, int size, int kind);
    [DllImport("ntdll.dll")]
    static extern int RtlNtStatusToDosError(int status);
    [StructLayout(LayoutKind.Sequential)]
    struct IoStatus { public nint Status, Information; }

    internal static void Rename(SafeFileHandle handle, SafeFileHandle parent, string destination, Action? beforeRename = null)
    {
        // Native FileRenameInformation accepts a directory handle plus a single leaf name.
        // Never resolve the destination through the full path again or replace another file.
        LocalFile.Inspect(parent, Path.GetDirectoryName(destination)!, directory: true);
        string leaf = Path.GetFileName(destination);
        int offset = IntPtr.Size * 2;
        int bytes = Encoding.Unicode.GetByteCount(leaf);
        var data = new byte[offset + 4 + bytes + 2];
        BitConverter.TryWriteBytes(data.AsSpan(offset), bytes);
        Encoding.Unicode.GetBytes(leaf, data.AsSpan(offset + 4));
        bool added = false;
        try
        {
            parent.DangerousAddRef(ref added);
            BitConverter.TryWriteBytes(data.AsSpan(IntPtr.Size), parent.DangerousGetHandle());
            beforeRename?.Invoke();
            int status = NtSetInformationFile(handle, out _, data, data.Length, 10);
            if (status != 0) throw new Win32Exception(RtlNtStatusToDosError(status));
        }
        finally { if (added) parent.DangerousRelease(); }
    }

    internal static void Delete(SafeFileHandle handle)
    {
        if (!SetFileInformationByHandle(handle, 4, [1], 1)) throw new Win32Exception();
    }

    sealed record Entry(string Id, string Original, string Trash, Stamp Stamp, int Stars);
    sealed record Index(string Batch, string Root, DateTimeOffset Created, string Identity, Entry[] Items);
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static Entry Item(Photo p) => new(p.Id, p.Path, p.ReadPath, p.Stamp, p.Stars);

    public static List<Issue> WriteManifest(IEnumerable<Photo> moved, Action<ManifestReceipt>? published = null)
    {
        var warnings = new List<Issue>();
        foreach (var group in moved.GroupBy(p => (p.TrashRoot, p.TrashBatch)))
        {
            var first = group.First();
            try
            {
                foreach (var p in group) Validate(p);
                var root = first.TrashRoot!;
                var batch = first.TrashBatch!;
                var directory = Path.Combine(root, Bin, batch);
                LocalFile.CheckPath(directory);
                using var dirs = new Parents();
                var target = dirs.Pin(directory);
                // Every batch is new. Publish once, never overwrite a pre-existing manifest.
                var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
                using var handle = Open(temporary, Write | DeleteAccess, FileMode.CreateNew);
                ManifestReceipt receipt;
                try
                {
                    var index = new Index(batch, root, first.TrashAt!.Value,
                        LocalFile.Inspect(handle, temporary).Identity, group.Select(Item).ToArray());
                    var json = JsonSerializer.SerializeToUtf8Bytes(index, Json);
                    receipt = new(root, batch, Convert.ToHexString(SHA256.HashData(json)));
                    RandomAccess.Write(handle, json, 0);
                    RandomAccess.FlushToDisk(handle);
                    Rename(handle, target, Path.Combine(directory, Manifest));
                }
                catch { Delete(handle); throw; }
                published?.Invoke(receipt);
            }
            catch (Exception ex) { warnings.Add(new(first.TrashRoot ?? first.Path, "回收清单写入失败：" + ex.Message)); }
        }
        return warnings;
    }

    static void Cleanup(Photo photo, ManifestReceipt? receipt)
    {
        try
        {
            var directory = Path.Combine(photo.TrashRoot!, Bin, photo.TrashBatch!);
            // Only walk up this item's own branch, never recurse into siblings.
            for (var part = Path.GetDirectoryName(photo.ReadPath)!; ; part = Path.GetDirectoryName(part)!)
            {
                using var dirs = new Parents();
                dirs.Pin(Path.GetDirectoryName(part)!);
                using var folder = Open(part, DeleteAccess | 0x80);
                LocalFile.Inspect(folder, part, directory: true);
                if (part == directory)
                {
                    var manifest = Path.Combine(part, Manifest);
                    var contents = Directory.EnumerateFileSystemEntries(part).Take(2).ToArray();
                    if (contents.Length == 1 && contents[0] == manifest)
                    {
                        if (receipt == null || receipt.Root != photo.TrashRoot || receipt.Batch != photo.TrashBatch) return;
                        using var handle = Open(manifest, Read | DeleteAccess);
                        var stamp = LocalFile.Inspect(handle, manifest);
                        if (stamp.Identity.Length == 0 || stamp.Bytes > 32 * 1024 * 1024) return;
                        using var stream = new FileStream(handle, FileAccess.Read);
                        if (Convert.ToHexString(SHA256.HashData(stream)) != receipt.Digest) return;
                        stream.Position = 0;
                        var index = JsonSerializer.Deserialize<Index>(stream, Json);
                        if (index?.Identity != stamp.Identity || index.Batch != photo.TrashBatch ||
                            index.Root != photo.TrashRoot || !index.Items.Contains(Item(photo))) return;
                        Delete(handle);
                    }
                }
                Delete(folder); // Windows refuses nonempty directories.
                if (part == directory) break;
            }
        }
        catch (Exception) { /* Best effort. The photo operation already succeeded. */ }
    }
}
