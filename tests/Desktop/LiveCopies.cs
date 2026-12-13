using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using PhotoDesk;

// The caller-supplied directory is only a parent. Never list it or register it
// in a catalog. Pin its path and our exclusive child until the last test ends.
internal sealed class LiveCopies : IDisposable
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateDirectory(string path, nint security);

    [StructLayout(LayoutKind.Sequential)]
    struct HandleInfo
    {
        public uint Attributes, CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out HandleInfo info);

    readonly record struct DirectoryId(uint Volume, uint High, uint Low);
    static DirectoryId Identify(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info))
            throw new IOException("Cannot identify directory", new Win32Exception());
        if ((info.IndexHigh | info.IndexLow) == 0) throw new IOException("Unknown directory ID");
        return new(info.Volume, info.IndexHigh, info.IndexLow);
    }

    readonly Trash.Parents boundary = new();
    Trash.Parents folders = new();
    readonly Dictionary<string, DirectoryId> created = [];
    readonly Dictionary<string, (string Identity, byte[] Digest)> copies = [];
    readonly byte[] nonce = RandomNumberGenerator.GetBytes(32);
    readonly string markerIdentity;
    public string Root { get; }
    public string Marker => Path.Combine(Root, ".owner");

    public static string UncRoot(string value)
    {
        if (!value.StartsWith(@"\\", StringComparison.Ordinal)) throw new IOException();
        return LocalFile.NormalizeRoot(value);
    }

    static void Exclusive(string path)
    {
        if (!CreateDirectory(path, 0)) throw new IOException("Cannot create new directory", new Win32Exception());
    }

    public LiveCopies(string parent)
    {
        var name = "PhotoDesk-" + Guid.NewGuid().ToString("N");
        Root = Path.Combine(parent, name);
        LocalFile.CheckPath(parent);
        try
        {
            boundary.Pin(parent);
            Exclusive(Root);
            Console.WriteLine($"Isolated child .\\{name}");
            created.Add(Root, Identify(boundary.Pin(Root)));
            using var file = new FileStream(Marker, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            file.Write(nonce);
            file.Flush();
            markerIdentity = LocalFile.Inspect(file.SafeFileHandle, Marker).Identity;
            if (markerIdentity.Length == 0) throw new IOException("Sentinel ID required");
        }
        catch { Dispose(); throw; }
    }

    // Hold open without sharing writes or deletes for the entire run. Recheck
    // before cleanup and delete the sentinel last, through this same handle.
    public SafeFileHandle Guard()
    {
        var file = Trash.Open(Marker, Trash.Read | Trash.DeleteAccess);
        try
        {
            var bytes = new byte[nonce.Length];
            var stamp = LocalFile.Inspect(file, Marker);
            if (stamp.Identity != markerIdentity || stamp.Bytes != bytes.Length ||
                RandomAccess.Read(file, bytes, 0) != bytes.Length || !bytes.SequenceEqual(nonce))
                throw new IOException("Sentinel changed");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    void RequireDirectory(string path, SafeFileHandle handle)
    {
        if (!created.TryGetValue(path, out var id) || Identify(handle) != id)
            throw new IOException("Unexpected directory or changed identity");
    }

    void Pin(Trash.Parents pins, string path)
    {
        // Recheck every component that could have been replaced while not pinned.
        if (!created.ContainsKey(path)) throw new IOException("Unknown directory");
        if (path != Root) Pin(pins, Path.GetDirectoryName(path)!);
        RequireDirectory(path, pins.Pin(path));
    }

    string Child(string parent, string name)
    {
        if (name.Length == 0 ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') || name.EndsWith(' '))
            throw new IOException("Outside the test area");
        Pin(folders, parent);
        return Path.Combine(parent, name);
    }

    public string AddFolder(string parent, string name)
    {
        var path = Child(parent, name);
        Exclusive(path);
        created.Add(path, Identify(folders.Pin(path)));
        return path;
    }

    public string Copy(string parent, string name, byte[] bytes, Action<string>? beforeRegistration = null)
    {
        var path = Child(parent, name);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        file.Write(bytes);
        file.Flush();
        beforeRegistration?.Invoke(path);
        var identity = LocalFile.Inspect(file.SafeFileHandle, path).Identity;
        if (identity.Length == 0 || identity.StartsWith("h:")) throw new IOException("File ID required");
        copies[path] = (identity, SHA256.HashData(bytes));
        return path;
    }

    public void RequireCopy(string path, Stamp stamp)
    {
        if (!copies.TryGetValue(path, out var known) || known.Identity != stamp.Identity)
            throw new IOException("Unexpected file or changed identity");
    }

    public void Purged(string path)
    {
        if (!copies.Remove(path)) throw new IOException("Unknown sample");
    }

    // Called only while the creating Trash.Batch still holds its exclusive
    // batch directory pinned. Keep it pinned through the rest of the run.
    public void TrackFailedBatch(Photo planned)
    {
        Trash.Validate(planned);
        var bin = Path.Combine(planned.TrashRoot!, Trash.Bin);
        var path = Child(bin, planned.TrashBatch!);
        created.Add(path, Identify(folders.Pin(path)));
    }

    public void Offline(string album, bool disconnect)
    {
        if (!created.ContainsKey(album) || Path.GetDirectoryName(album) != Root) throw new IOException();
        folders.Dispose();
        folders = new Trash.Parents();
        var (from, to) = disconnect ? (album, album + ".away") : (album + ".away", album);
        using (var directory = Trash.Open(from, Trash.DeleteAccess | 0x80))
        {
            LocalFile.Inspect(directory, from, directory: true);
            RequireDirectory(album, directory);
            Trash.Rename(directory, boundary.Pin(Root), to);
        }
        if (!disconnect)
            foreach (var path in created.Keys) Pin(folders, path);
    }

    void RemoveEmpty(string path)
    {
        using var folder = Trash.Open(path, Trash.DeleteAccess | 0x80);
        LocalFile.Inspect(folder, path, directory: true);
        RequireDirectory(path, folder);
        try { Trash.Delete(folder); } // Windows refuses a nonempty directory.
        catch (Win32Exception ex) { throw new IOException("Directory retained", ex); }
    }

    public void Cleanup()
    {
        using (var guard = Guard())
        {
            foreach (var (path, known) in copies)
            {
                Pin(folders, Path.GetDirectoryName(path)!);
                using var handle = Trash.Open(path, Trash.Read | Trash.DeleteAccess);
                RequireCopy(path, LocalFile.Inspect(handle, path));
                using var stream = new FileStream(handle, FileAccess.Read);
                if (!SHA256.HashData(stream).SequenceEqual(known.Digest)) throw new IOException("Changed sample");
                Trash.Delete(handle);
            }
            folders.Dispose();
            foreach (var dir in created.Keys.Where(d => d != Root).OrderByDescending(d => d.Length))
            {
                using var parents = new Trash.Parents();
                Pin(parents, Path.GetDirectoryName(dir)!);
                RemoveEmpty(dir);
            }
            if (Directory.EnumerateFileSystemEntries(Root).Any(path => path != Marker))
                throw new IOException("Unexpected content. Test child retained.");
            Trash.Delete(guard);
        }
        using var parent = new Trash.Parents();
        parent.Pin(Path.GetDirectoryName(Root)!);
        boundary.Dispose();
        RemoveEmpty(Root);
        Console.WriteLine("PASS isolated child removed");
    }

    public void Dispose() { folders.Dispose(); boundary.Dispose(); }
}
