using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PhotoDesk;

internal sealed class PreviewCache
{
    // Keep the preview encoded. The trailer identifies our files and detects
    // partial writes or bit rot without a second image decode.
    static ReadOnlySpan<byte> Magic => "PhotoDesk-preview-v1"u8;
    static int Trailer => SHA256.HashSizeInBytes + Magic.Length;
    const int MaxPreview = 96 << 20; // Enough for a 3072 x 3072 64-bit PNG.
    readonly string directory;
    readonly long budget;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly Task<bool> startup;
    readonly ConcurrentDictionary<string, byte> removed = [];
    readonly Dictionary<string, (long Bytes, DateTime Modified)> files = [];
    long bytes;

    public PreviewCache(string home, long budget = 1L << 30, IReadOnlySet<string>? liveIds = null)
    {
        directory = DirectoryFor(home);
        this.budget = Math.Max(0, budget);
        startup = Task.Run(() => Index(liveIds));
    }

    internal static string DirectoryFor(string home) => Path.Combine(Path.GetFullPath(home), "cache");

    internal static string Prefix(string id) => $"pd1.{id}.";
    internal static string Name(Photo p, int edge)
    {
        // Raw previews are encoded as JPEG. Never give a cache copy a camera extension.
        var extension = LocalFile.IsRaw(p.Path) ? ".jpg" : Path.GetExtension(p.Path).ToLowerInvariant();
        return $"{Prefix(p.Id)}{p.Version}.{edge}{extension}";
    }

    static bool Token(string text) => text.Length is > 0 and <= 64 &&
        text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    static bool Recognized(string[] parts) =>
        parts is ["pd1", var id, var version, "512" or "3072", "jpg" or "jpeg" or "png"]
        && Token(id) && Token(version);

    static byte[] Digest(string name, byte[] data)
    {
        // A valid preview copied under a different version must miss as well.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(name));
        hash.AppendData(data);
        return hash.GetHashAndReset();
    }

    static bool Unavailable(Exception ex) => ex is IOException or UnauthorizedAccessException or Win32Exception;

    bool Index(IReadOnlySet<string>? liveIds)
    {
        try
        {
            using var parents = new Trash.Parents();
            parents.Pin(directory, create: true);
            var obsolete = new List<string>();
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles())
            {
                var parts = file.Name.Split('.');
                bool temporary = parts is ["pd1", var nonce, "tmp"] && Guid.TryParseExact(nonce, "N", out _);
                if (!temporary && !Recognized(parts)) continue;
                try
                {
                    LocalFile.CheckAttributes(file.Attributes);
                    files.Add(file.Name, (file.Length, file.LastWriteTimeUtc));
                    bytes += file.Length;
                    // A crash or an open handle can outlive SQLite's deletion.
                    // Use the startup snapshot, never the live dispatcher dictionary.
                    if (temporary || liveIds != null && !liveIds.Contains(parts[1]))
                        obsolete.Add(file.Name);
                }
                catch (Exception ex) when (Unavailable(ex)) { }
            }
            foreach (var name in obsolete) Delete(name);
            Trim(budget);
            return true;
        }
        catch (Exception ex) when (Unavailable(ex)) { return false; }
    }

    // All index changes and file operations are serialized off the dispatcher.
    async Task<T> Run<T>(Func<T> work, T fallback)
    {
        if (!await startup.ConfigureAwait(false)) return fallback;
        await gate.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(work).ConfigureAwait(false); }
        catch (Exception ex) when (Unavailable(ex)) { return fallback; }
        finally { gate.Release(); }
    }

    static bool Owned(SafeFileHandle file, long length)
    {
        if (length <= Trailer) return false;
        Span<byte> marker = stackalloc byte[Magic.Length];
        return RandomAccess.Read(file, marker, length - marker.Length) == marker.Length && marker.SequenceEqual(Magic);
    }

    void Drop(string name)
    {
        if (files.Remove(name, out var item)) bytes -= item.Bytes;
    }

    void Delete(string name)
    {
        var path = Path.Combine(directory, name);
        try
        {
            using var handle = Trash.Open(path, Trash.Read | Trash.DeleteAccess);
            var stamp = LocalFile.Inspect(handle, path);
            // Even a matching filename could have been replaced with a user's file.
            if (Owned(handle, stamp.Bytes)) Trash.Delete(handle);
            Drop(name);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3) { Drop(name); }
        catch (Exception ex) when (Unavailable(ex)) { }
    }

    void Trim(long limit)
    {
        if (bytes <= limit) return;
        foreach (var item in files.OrderBy(pair => pair.Value.Modified).ToArray())
        {
            Delete(item.Key);
            if (bytes <= limit) break;
        }
    }

    public Task<byte[]?> ReadAsync(Photo p, int edge) => Run<byte[]?>(() =>
    {
        var name = Name(p, edge);
        if (IsRemoved(p.Id) || !files.ContainsKey(name)) return null;
        var path = Path.Combine(directory, name);
        using var parents = new Trash.Parents();
        parents.Pin(directory);
        using (var handle = Trash.Open(path, Trash.Read))
        {
            var stamp = LocalFile.Inspect(handle, path);
            if (stamp.Bytes <= MaxPreview + Trailer && Owned(handle, stamp.Bytes))
            {
                using var input = new FileStream(handle, FileAccess.Read);
                input.Position = 0;
                var data = new byte[stamp.Bytes - Trailer];
                input.ReadExactly(data);
                Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
                input.ReadExactly(digest);
                if (Digest(name, data).AsSpan().SequenceEqual(digest)) return data;
            }
        }
        Delete(name);
        return null;
    }, null);

    public Task WriteAsync(Photo p, int edge, byte[] data) => Run(() =>
    {
        var name = Name(p, edge);
        if (!Recognized(name.Split('.')) || IsRemoved(p.Id) || data.Length is 0 or > MaxPreview || data.Length + Trailer > budget)
            return false;
        using var parents = new Trash.Parents();
        var parent = parents.Pin(directory);
        if (files.ContainsKey(name))
        {
            Delete(name);
            if (files.ContainsKey(name)) return false;
        }
        Trim(budget - data.Length - Trailer);
        if (bytes + data.Length + Trailer > budget) return false; // Locked previews cannot be evicted.
        var temporary = Path.Combine(directory, $"pd1.{Guid.NewGuid():N}.tmp");
        var destination = Path.Combine(directory, name);
        using (var handle = Trash.Open(temporary, Trash.Write | Trash.DeleteAccess, FileMode.CreateNew))
        {
            try
            {
                LocalFile.Inspect(handle, temporary);
                // Tag the staging file before writing any photo bytes. A crash
                // can leave a temporary file, but it remains identifiable.
                RandomAccess.Write(handle, Magic, data.Length + SHA256.HashSizeInBytes);
                RandomAccess.Write(handle, data, 0);
                RandomAccess.Write(handle, Digest(name, data), data.Length);
                Trash.Rename(handle, parent, destination);
            }
            catch { Trash.Delete(handle); throw; }
        }
        files.Add(name, (data.Length + Trailer, DateTime.UtcNow));
        bytes += data.Length + Trailer;
        return true;
    }, false);

    // Catalog IDs are never reused. Mark the ID before yielding, so a decode
    // that finishes during or after removal cannot put a preview back.
    internal bool IsRemoved(string id) => removed.ContainsKey(id);
    public Task RemoveAsync(string id)
    {
        if (!Token(id)) return Task.CompletedTask;
        removed.TryAdd(id, 0);
        return Run(() =>
        {
            using var parents = new Trash.Parents();
            parents.Pin(directory);
            var prefix = Prefix(id);
            foreach (var name in files.Keys.Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
                Delete(name);
            return true;
        }, false);
    }
}
