using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PhotoDesk;

internal static class LocalFile
{
    const FileAttributes Skip = FileAttributes.Offline | FileAttributes.ReparsePoint | FileAttributes.Device |
        (FileAttributes)0x40000 | (FileAttributes)0x400000; // RecallOnOpen / RecallOnDataAccess
    static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
        { "$Recycle.Bin", "@eaDir", "#recycle", "#snapshot", "@Recycle", Trash.Bin };
    static readonly char[] InvalidName = Path.GetInvalidFileNameChars();

    public static bool SkipDirectory(string name) => Ignored.Contains(name);
    // Preview files are valid images. Only the current application's cache
    // tree is private, not every user directory with the same name.
    internal static bool InCache(string path, string? cacheDirectory)
    {
        if (cacheDirectory == null) return false;
        path = path.Replace('/', '\\');
        return path.StartsWith(cacheDirectory, StringComparison.OrdinalIgnoreCase) &&
            (path.Length == cacheDirectory.Length || path[cacheDirectory.Length] == '\\');
    }

    internal static bool Excluded(string path, string? cacheDirectory = null) =>
        InCache(path, cacheDirectory) || path.Split('\\', '/').Any(part => SkipDirectory(part.TrimEnd(' ', '.')));
    public static bool IsRaw(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".raf" or ".arw" or ".nef" or ".nrw" or ".cr2" or ".cr3" or ".dng" or ".orf" or ".rw2" or ".pef";
    public static bool Supported(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" || IsRaw(path);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    static extern int WNetGetConnection(string drive, StringBuilder remote, ref int length);

    static string? ResolveDrive(string drive)
    {
        switch (new DriveInfo(drive).DriveType)
        {
            case DriveType.Fixed or DriveType.Removable: return null;
            case DriveType.Network:
                int length = 32768;
                var remote = new StringBuilder(length);
                int error = WNetGetConnection(drive, remote, ref length);
                if (error != 0) throw new IOException(NetworkError(error), new Win32Exception(error));
                return remote.ToString();
            default: throw new IOException("仅支持本机固定盘、可移动盘和 SMB 共享");
        }
    }

    static bool Denied(int code) => code is 5 or 65 or 86 or 1219 or 1326 or 1330 or 1331 or 1909;
    static string NetworkError(int code) => Denied(code)
        ? "请先在资源管理器中打开该共享并记住凭据" : "请检查 NAS 连接";

    public static string Reason(string path, Exception error)
    {
        if (!path.StartsWith(@"\\", StringComparison.Ordinal)) return error.Message;
        var cause = error.GetBaseException();
        var code = cause is Win32Exception win ? win.NativeErrorCode : cause.HResult & 0xffff;
        if (cause is UnauthorizedAccessException || Denied(code)) return NetworkError(5);
        return code is 2 or 3 or 51 or 53 or 54 or 55 or 58 or 59 or 64 or 67 or 121 or 1201 or 1222 or 1231 or 1232 or 2250
            ? NetworkError(code) : error.Message;
    }

    static bool IsUnc(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) &&
        !path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal);

    public static bool IsNetwork(string path) => IsUnc(path) ||
        Path.IsPathFullyQualified(path) && Path.GetPathRoot(path)?.Length == 3 && new DriveInfo(path).DriveType == DriveType.Network;

    internal static void Validate(string path, bool importing)
    {
        bool unc = IsUnc(path);
        if (!Path.IsPathFullyQualified(path) || !unc && !(char.IsAsciiLetter(path[0]) && path[1] == ':'))
            throw new IOException("请使用完整的本机目录或 UNC 共享路径");
        var parts = path[(unc ? 2 : 3)..].Split('\\');
        if (unc && (parts.Length < 2 || parts[0].Length == 0 || parts[1].Length == 0))
            throw new IOException("请指定共享名称");
        foreach (var part in parts)
        {
            if (part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(InvalidName) >= 0)
                throw new IOException("无效的目录或文件名");
            if (importing && SkipDirectory(part))
                throw new IOException("不能导入系统或回收目录");
        }
    }

    public static string NormalizeRoot(string path) => NormalizeRoot(path, ResolveDrive);

    internal static string NormalizeRoot(string path, Func<string, string?> mapping)
    {
        path = path.Replace('/', '\\');
        Validate(path, importing: true);
        path = Path.GetFullPath(path);
        if (!IsUnc(path) && mapping(path[..2]) is string remote)
        {
            if (!IsUnc(remote)) throw new IOException("无法确认映射盘位置，请检查 NAS 连接");
            Validate(remote, importing: true);
            path = Path.GetFullPath(Path.Combine(remote, path[3..]));
        }
        return Path.TrimEndingDirectorySeparator(path);
    }

    internal static bool SamePath(string expected, string actual, Func<string, string?>? mapping = null)
    {
        if (actual.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) actual = @"\\" + actual[8..];
        else if (actual.StartsWith(@"\\?\", StringComparison.Ordinal)) actual = actual[4..];
        // Stored roots are always canonical. Some SMB providers return a drive alias for the same handle.
        if (IsUnc(expected) && actual.Length >= 3 && char.IsAsciiLetter(actual[0]) && actual[1..3] == @":\")
        {
            var remote = (mapping ?? ResolveDrive)(actual[..2]);
            if (remote == null || !IsUnc(remote)) return false;
            Validate(remote, importing: false);
            actual = Path.Combine(remote, actual[3..]);
        }
        return string.Equals(expected.TrimEnd('\\'), actual.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    internal static void CheckAttributes(FileAttributes attributes)
    {
        if ((attributes & Skip) != 0) throw new IOException("已跳过链接或云端占位文件");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, nint security,
        FileMode mode, uint flags, nint template);

    // A bare UNC share may reject GetFileAttributes. Check its directory handle instead.
    internal static void CheckDirectory(string path)
    {
        using var directory = CreateFile(path, 0x80, FileShare.ReadWrite | FileShare.Delete, 0,
            FileMode.Open, 0x02200000, 0); // READ_ATTRIBUTES, BACKUP_SEMANTICS, OPEN_REPARSE_POINT
        if (directory.IsInvalid) throw new Win32Exception();
        Inspect(directory, path, directory: true);
    }

    public static void CheckPath(string path)
    {
        Validate(path, importing: false);
        if (!IsUnc(path) && ResolveDrive(path[..2]) != null)
            throw new IOException("映射盘必须先转换成 UNC 路径");
        var chain = new Stack<string>();
        for (string? part = path; part != null; part = Path.GetDirectoryName(part)) chain.Push(part);
        if (IsUnc(path)) CheckDirectory(chain.Pop());
        foreach (var part in chain) CheckAttributes(File.GetAttributes(part));
    }

    public static Folder Prepare(Folder root)
    {
        var path = NormalizeRoot(root.Path);
        try
        {
            CheckPath(path);
            CheckDirectory(path);
            return root with { Path = path };
        }
        catch (Exception ex) { throw new IOException(Reason(path, ex), ex); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HandleInfo
    {
        public FileAttributes Attributes;
        public uint CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IdInfo { public ulong Volume, Low, High; }
    [StructLayout(LayoutKind.Sequential)]
    struct BasicInfo { public long Created, Accessed, Written, Changed; public FileAttributes Attributes; }
    [StructLayout(LayoutKind.Sequential)]
    struct StandardInfo { public long Allocated, Bytes; public uint Links; public byte Pending, Directory; }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out HandleInfo info);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out IdInfo info, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out BasicInfo info, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out StandardInfo info, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint size, uint flags);

    public static FileStream Open(string path, out Stamp stamp)
    {
        CheckPath(path);
        return OpenScanned(path, out stamp, out _);
    }

    // Called only after verifying the parent chain and the entry's attributes.
    internal static FileStream OpenScanned(string path, out Stamp stamp, out string? legacy)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try
        {
            stamp = Inspect(stream.SafeFileHandle, path, out legacy);
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    internal static string? FileId(bool success, ulong volume, ulong low, ulong high, string? legacy) =>
        success && (low | high) != 0 ? $"i:{volume:X16}-{high:X16}{low:X16}" : legacy;

    internal static string Fingerprint(SafeFileHandle file, long bytes, long written)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(BitConverter.GetBytes(bytes));
        hash.AppendData(BitConverter.GetBytes(written));
        var sample = new byte[Math.Min(64 * 1024, bytes)];
        // Offset reads leave the decoder's stream position untouched.
        foreach (var offset in new[] { 0, bytes - sample.Length })
        {
            int read = 0;
            while (read < sample.Length)
            {
                int n = RandomAccess.Read(file, sample.AsSpan(read), offset + read);
                if (n == 0) throw new EndOfStreamException("无法完整读取照片指纹");
                read += n;
            }
            hash.AppendData(sample);
        }
        return "h:" + Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static Stamp Inspect(SafeFileHandle handle, string path, bool directory = false, bool writable = false) =>
        Inspect(handle, path, out _, directory, writable);

    internal static Stamp Inspect(SafeFileHandle handle, string path, out string? legacy, bool directory = false, bool writable = false)
    {
        legacy = null;
        long bytes, written;
        FileAttributes attributes;
        if (GetFileInformationByHandle(handle, out var f))
        {
            attributes = f.Attributes;
            bytes = ((long)f.SizeHigh << 32) | f.SizeLow;
            written = ((long)f.WriteHigh << 32) | f.WriteLow;
            if ((f.IndexHigh | f.IndexLow) != 0)
                legacy = $"{f.Volume:X8}-{f.IndexHigh:X8}{f.IndexLow:X8}-{f.CreatedHigh:X8}{f.CreatedLow:X8}";
        }
        else
        {
            if (!GetFileInformationByHandleEx(handle, 0, out BasicInfo basic, Marshal.SizeOf<BasicInfo>()) ||
                !GetFileInformationByHandleEx(handle, 1, out StandardInfo standard, Marshal.SizeOf<StandardInfo>()))
                throw new Win32Exception();
            attributes = basic.Attributes;
            bytes = standard.Bytes;
            written = basic.Written;
        }

        CheckAttributes(attributes);
        if (attributes.HasFlag(FileAttributes.Directory) != directory) throw new IOException("无法核对文件类型");
        if (writable && attributes.HasFlag(FileAttributes.ReadOnly)) throw new IOException("文件只读");
        var actual = new StringBuilder(path.Length + 16);
        uint length = GetFinalPathNameByHandle(handle, actual, (uint)actual.Capacity, 0);
        if (length >= actual.Capacity)
        {
            actual.EnsureCapacity(checked((int)length + 1));
            length = GetFinalPathNameByHandle(handle, actual, (uint)actual.Capacity, 0);
        }
        if (length == 0) throw new Win32Exception();
        if (length >= actual.Capacity || !SamePath(path, actual.ToString()))
            throw new IOException("文件路径已更改或经过链接");
        if (directory) return new("", bytes, written);

        var success = GetFileInformationByHandleEx(handle, 18, out IdInfo id, Marshal.SizeOf<IdInfo>());
        var identity = FileId(success, id.Volume, id.Low, id.High, legacy);
        if (identity == null && Supported(path)) identity = Fingerprint(handle, bytes, written);
        return new(identity ?? "", bytes, written);
    }

    public static FileStream Verified(Photo photo)
    {
        CheckPath(photo.ReadPath);
        var file = OpenScanned(photo.ReadPath, out var stamp, out var legacy);
        if (stamp.Matches(photo.Stamp, legacy)) return file;
        file.Dispose();
        throw new IOException("照片已修改或被替换，请刷新图库后重新选择");
    }
}
