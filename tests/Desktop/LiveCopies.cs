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

    readonly Trash.Parents boundary = new();
    Trash.Parents folders = new();
    readonly List<string> created = [];
    readonly Dictionary<string, (string Identity, byte[] Digest)> copies = [];
    readonly byte[] nonce = RandomNumberGenerator.GetBytes(32);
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
            boundary.Pin(Root);
            using var file = new FileStream(Marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(nonce);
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
            if (LocalFile.Inspect(file, Marker).Bytes != bytes.Length ||
                RandomAccess.Read(file, bytes, 0) != bytes.Length || !bytes.SequenceEqual(nonce))
                throw new IOException("Sentinel changed");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    string Child(string parent, string name)
    {
        if ((parent != Root && !created.Contains(parent)) || name.Length == 0 ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') || name.EndsWith(' '))
            throw new IOException("Outside the test area");
        folders.Pin(parent);
        return Path.Combine(parent, name);
    }

    public string AddFolder(string parent, string name)
    {
        var path = Child(parent, name);
        Exclusive(path);
        folders.Pin(path);
        created.Add(path);
        return path;
    }

    public string Copy(string parent, string name, byte[] bytes)
    {
        var path = Child(parent, name);
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            file.Write(bytes);
        using var handle = Trash.Open(path, Trash.Read);
        copies[path] = (LocalFile.Inspect(handle, path).Identity, SHA256.HashData(bytes));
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

    public void RemoveFailedBatch(Photo planned)
    {
        Trash.Validate(planned);
        var bin = Path.Combine(planned.TrashRoot!, Trash.Bin);
        if (!created.Contains(bin)) throw new IOException();
        folders.Pin(bin);
        RemoveEmpty(Path.Combine(bin, planned.TrashBatch!));
    }

    public void Offline(string album, bool disconnect)
    {
        if (!created.Contains(album) || Path.GetDirectoryName(album) != Root) throw new IOException();
        folders.Dispose();
        folders = new Trash.Parents();
        var (from, to) = disconnect ? (album, album + ".away") : (album + ".away", album);
        using var directory = Trash.Open(from, Trash.DeleteAccess | 0x80);
        LocalFile.Inspect(directory, from, directory: true);
        Trash.Rename(directory, boundary.Pin(Root), to);
    }

    static void RemoveEmpty(string path)
    {
        using var folder = Trash.Open(path, Trash.DeleteAccess | 0x80);
        LocalFile.Inspect(folder, path, directory: true);
        try { Trash.Delete(folder); } // Windows refuses a nonempty directory.
        catch (Win32Exception ex) { throw new IOException("Directory retained", ex); }
    }

    public void Cleanup()
    {
        using (var guard = Guard())
        {
            foreach (var (path, known) in copies)
            {
                folders.Pin(Path.GetDirectoryName(path)!);
                using var handle = Trash.Open(path, Trash.Read | Trash.DeleteAccess);
                RequireCopy(path, LocalFile.Inspect(handle, path));
                using var stream = new FileStream(handle, FileAccess.Read);
                if (!SHA256.HashData(stream).SequenceEqual(known.Digest)) throw new IOException("Changed sample");
                Trash.Delete(handle);
            }
            folders.Dispose();
            foreach (var dir in created.AsEnumerable().Reverse())
            {
                using var parents = new Trash.Parents();
                parents.Pin(Path.GetDirectoryName(dir)!);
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
