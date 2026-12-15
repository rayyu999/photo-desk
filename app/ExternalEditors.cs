using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace PhotoDesk;

internal sealed record CustomEditor(string Id, string Name, string ExecutablePath);

internal sealed record ExternalEditorPrefs(List<CustomEditor> Custom, string? LastEditorId = null)
{
    public ExternalEditorPrefs() : this([], null) { }
}

internal sealed record ExternalEditorEntry(
    string Id, string Name, string Detail, string Source, string ExecutablePath,
    bool SupportsMultiple = true, bool Installed = true);

internal sealed record ExternalEditorView(
    string Id, string Name, string Detail, string Source, bool SupportsMultiple, bool Installed);

internal sealed record EditorLaunchResult(
    bool Ok, int Launched, int Skipped, List<Issue> Issues,
    string? EditorName = null, string? LastEditorId = null, string? Error = null);

internal sealed record EditorHooks(
    Func<string?> PickExecutable,
    Action<string, IReadOnlyList<string>>? LaunchProcess = null,
    Action<string>? OpenWith = null,
    Action<string, bool>? RevealInExplorer = null,
    Func<List<ExternalEditorEntry>>? Detect = null);

internal static class ExternalEditors
{
    const int MaxCommandLineChars = 30000;

    internal sealed record KnownSpec(
        string Id, string Name, string[] AppPathKeys, string[] UninstallKeywords,
        string[] ExeNames, string[] PathPatterns);

    static readonly KnownSpec[] Known =
    [
        new("detected:lightroom-classic", "Adobe Lightroom Classic",
            ["Lightroom.exe"],
            ["Adobe Lightroom Classic", "Lightroom Classic"],
            ["Lightroom.exe"],
            [
                @"%ProgramFiles%\Adobe\Adobe Lightroom Classic\Lightroom.exe",
                @"%ProgramFiles%\Adobe\Adobe Lightroom Classic CC\Lightroom.exe",
                @"%ProgramFiles%\Adobe\Adobe Lightroom\Lightroom.exe"
            ]),
        new("detected:lightroom", "Adobe Lightroom",
            ["lightroom.exe"],
            ["Adobe Lightroom CC"],
            ["lightroom.exe"],
            [
                @"%ProgramFiles%\Adobe\Adobe Lightroom CC\lightroom.exe",
                @"%ProgramFiles%\Adobe\Adobe Lightroom\lightroom.exe"
            ]),
        new("detected:photoshop", "Adobe Photoshop",
            ["Photoshop.exe"],
            ["Adobe Photoshop"],
            ["Photoshop.exe"],
            [
                @"%ProgramFiles%\Adobe\Adobe Photoshop*\Photoshop.exe"
            ]),
        new("detected:xingtu", "醒图",
            ["Xingtu.exe", "Hypic.exe"],
            ["醒图", "Xingtu", "Hypic"],
            ["Xingtu.exe", "Hypic.exe"],
            [
                @"%LocalAppData%\Xingtu\Xingtu.exe",
                @"%LocalAppData%\Programs\Xingtu\Xingtu.exe",
                @"%LocalAppData%\Bytedance\Xingtu\Xingtu.exe",
                @"%ProgramFiles%\Xingtu\Xingtu.exe",
                @"%ProgramFiles(x86)%\Xingtu\Xingtu.exe",
                @"%LocalAppData%\Hypic\Hypic.exe",
                @"%LocalAppData%\Programs\Hypic\Hypic.exe"
            ]),
        new("detected:capture-one", "Capture One",
            ["CaptureOne.exe"],
            ["Capture One"],
            ["CaptureOne.exe"],
            [
                @"%ProgramFiles%\Capture One\Capture One*\CaptureOne.exe",
                @"%ProgramFiles%\Phase One\Capture One*\CaptureOne.exe"
            ]),
        new("detected:meitu", "美图秀秀",
            ["MeituXiuXiu.exe", "XiuXiu.exe"],
            ["美图秀秀", "Meitu"],
            ["MeituXiuXiu.exe", "XiuXiu.exe", "Meitu.exe"],
            [
                @"%ProgramFiles(x86)%\Meitu\MeituXiuXiu\MeituXiuXiu.exe",
                @"%ProgramFiles%\Meitu\MeituXiuXiu\MeituXiuXiu.exe",
                @"%LocalAppData%\Meitu\MeituXiuXiu\MeituXiuXiu.exe"
            ]),
        new("detected:affinity-photo", "Affinity Photo",
            ["Photo.exe"],
            ["Affinity Photo"],
            ["Photo.exe"],
            [
                @"%ProgramFiles%\Affinity\Photo 2\Photo.exe",
                @"%ProgramFiles%\Affinity\Photo\Photo.exe"
            ]),
        new("detected:dxo-photolab", "DxO PhotoLab",
            ["DxO.PhotoLab.exe"],
            ["DxO PhotoLab"],
            ["DxO.PhotoLab.exe"],
            [
                @"%ProgramFiles%\DxO\DxO PhotoLab*\DxO.PhotoLab.exe"
            ]),
        new("detected:luminar-neo", "Luminar Neo",
            ["Luminar Neo.exe"],
            ["Luminar Neo"],
            ["Luminar Neo.exe"],
            [
                @"%ProgramFiles%\Skylum\Luminar Neo\Luminar Neo.exe"
            ]),
        new("detected:darktable", "darktable",
            ["darktable.exe"],
            ["darktable"],
            ["darktable.exe"],
            [
                @"%ProgramFiles%\darktable\bin\darktable.exe"
            ]),
        new("detected:rawtherapee", "RawTherapee",
            ["rawtherapee.exe"],
            ["RawTherapee"],
            ["rawtherapee.exe"],
            [
                @"%ProgramFiles%\RawTherapee\*\rawtherapee.exe",
                @"%ProgramFiles%\RawTherapee\rawtherapee.exe"
            ]),
        new("detected:gimp", "GIMP",
            ["gimp-3.exe", "gimp-2.10.exe"],
            ["GIMP"],
            ["gimp-3.exe", "gimp-2.10.exe"],
            [
                @"%ProgramFiles%\GIMP*\bin\gimp-*.exe"
            ])
    ];

    public static List<ExternalEditorEntry> DetectInstalled()
    {
        var result = new List<ExternalEditorEntry>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var uninstallIndex = ReadUninstallEntries();

        foreach (var spec in Known)
        {
            var exe = FindSpecExecutable(spec, uninstallIndex);
            if (exe == null) continue;
            var full = SafeFullPath(exe);
            if (full == null || !File.Exists(full) || !seenPaths.Add(full)) continue;
            result.Add(new ExternalEditorEntry(
                spec.Id, spec.Name, Path.GetFileName(full), "detected", full,
                SupportsMultiple: true, Installed: true));
        }
        return result;
    }

    public static List<ExternalEditorEntry> Merge(
        List<ExternalEditorEntry> detected, ExternalEditorPrefs prefs)
    {
        var list = new List<ExternalEditorEntry>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in detected)
        {
            var full = SafeFullPath(item.ExecutablePath);
            if (full != null) seenPaths.Add(full);
            list.Add(item);
        }
        foreach (var custom in prefs.Custom ?? [])
        {
            if (string.IsNullOrWhiteSpace(custom.ExecutablePath)) continue;
            var full = SafeFullPath(custom.ExecutablePath) ?? custom.ExecutablePath;
            if (seenPaths.Contains(full)) continue;
            seenPaths.Add(full);
            bool exists = File.Exists(full);
            var name = string.IsNullOrWhiteSpace(custom.Name)
                ? Path.GetFileNameWithoutExtension(full)
                : custom.Name.Trim();
            list.Add(new ExternalEditorEntry(
                custom.Id, name, exists ? Path.GetFileName(full) : "程序文件不存在", "custom", full,
                SupportsMultiple: true, Installed: exists));
        }
        if (!string.IsNullOrWhiteSpace(prefs.LastEditorId))
        {
            int idx = list.FindIndex(e => e.Id == prefs.LastEditorId && e.Installed);
            if (idx > 0)
            {
                var last = list[idx];
                list.RemoveAt(idx);
                list.Insert(0, last);
            }
        }
        return list;
    }

    public static string FriendlyName(string executablePath)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(executablePath);
            foreach (var candidate in new[] { info.ProductName, info.FileDescription })
            {
                var text = candidate?.Trim();
                if (!string.IsNullOrWhiteSpace(text) && text.Length <= 64)
                    return text;
            }
        }
        catch { /* Fall back to the file name when version resources are absent. */ }
        return Path.GetFileNameWithoutExtension(executablePath);
    }

    public static void LaunchExecutable(string executablePath, IReadOnlyList<string> filePaths)
    {
        if (!File.Exists(executablePath))
            throw new FileNotFoundException("找不到修图软件程序，请确认已安装或重新添加。", executablePath);
        int chars = executablePath.Length + 4;
        foreach (var path in filePaths) chars += path.Length + 4;
        if (chars > MaxCommandLineChars)
            throw new InvalidOperationException("一次选择的照片过多，请分批发送到修图软件。");

        var psi = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executablePath) ?? ""
        };
        foreach (var path in filePaths) psi.ArgumentList.Add(path);
        Process.Start(psi);
    }

    public static void LaunchOpenWith(string filePath)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "rundll32.exe",
            UseShellExecute = false
        };
        psi.ArgumentList.Add("shell32.dll,OpenAs_RunDLL");
        psi.ArgumentList.Add(filePath);
        Process.Start(psi);
    }

    public static void RevealInExplorer(string path, bool selectFile)
    {
        // Windows file paths cannot contain double quotes.
        var clean = path.Replace("\"", "");
        var psi = new ProcessStartInfo
        {
            FileName = "explorer.exe",
            UseShellExecute = false,
            Arguments = selectFile ? $"/select,\"{clean}\"" : $"\"{clean}\""
        };
        Process.Start(psi);
    }

    static string? FindSpecExecutable(KnownSpec spec, List<(string DisplayName, string InstallLocation, string DisplayIcon)> uninstall)
    {
        foreach (var pattern in spec.PathPatterns)
        {
            var hit = ResolvePattern(pattern);
            if (hit != null) return hit;
        }
        foreach (var appKey in spec.AppPathKeys)
        {
            var hit = ReadAppPath(appKey);
            if (hit != null && MatchesSpec(spec, hit)) return hit;
        }
        foreach (var entry in uninstall)
        {
            if (!spec.UninstallKeywords.Any(k => entry.DisplayName.Contains(k, StringComparison.OrdinalIgnoreCase)))
                continue;
            var iconExe = CleanExePath(entry.DisplayIcon);
            if (iconExe != null && File.Exists(iconExe) && MatchesExeName(spec, iconExe))
                return iconExe;
            if (!string.IsNullOrWhiteSpace(entry.InstallLocation) && Directory.Exists(entry.InstallLocation))
            {
                foreach (var exeName in spec.ExeNames)
                {
                    var direct = Path.Combine(entry.InstallLocation, exeName);
                    if (File.Exists(direct)) return direct;
                }
            }
        }
        return null;
    }

    static bool MatchesSpec(KnownSpec spec, string exePath)
    {
        if (spec.Id == "detected:lightroom" && exePath.Contains("Classic", StringComparison.OrdinalIgnoreCase))
            return false;
        if (spec.Id == "detected:lightroom-classic" && exePath.Contains("Lightroom CC", StringComparison.OrdinalIgnoreCase) &&
            !exePath.Contains("Classic", StringComparison.OrdinalIgnoreCase))
            return false;
        return MatchesExeName(spec, exePath);
    }

    static bool MatchesExeName(KnownSpec spec, string exePath)
    {
        var name = Path.GetFileName(exePath);
        return spec.ExeNames.Any(n => name.Equals(n, StringComparison.OrdinalIgnoreCase));
    }

    static string? ResolvePattern(string pattern)
    {
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(pattern);
            if (expanded.Contains('%')) return null;
            if (!expanded.Contains('*'))
                return File.Exists(expanded) ? expanded : null;

            var parts = expanded.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return null;
            var root = parts[0].EndsWith(':') ? parts[0] + "\\" : parts[0];
            List<string> candidates = [root];
            for (int i = 1; i < parts.Length; i++)
            {
                bool last = i == parts.Length - 1;
                var next = new List<string>();
                foreach (var dir in candidates)
                {
                    if (!Directory.Exists(dir)) continue;
                    try
                    {
                        if (last)
                        {
                            if (parts[i].Contains('*'))
                                next.AddRange(Directory.EnumerateFiles(dir, parts[i]));
                            else
                            {
                                var f = Path.Combine(dir, parts[i]);
                                if (File.Exists(f)) next.Add(f);
                            }
                        }
                        else if (parts[i].Contains('*'))
                        {
                            next.AddRange(Directory.EnumerateDirectories(dir, parts[i]));
                        }
                        else
                        {
                            var sub = Path.Combine(dir, parts[i]);
                            if (Directory.Exists(sub)) next.Add(sub);
                        }
                    }
                    catch { /* Skip unreadable program directories. */ }
                }
                candidates = next;
                if (candidates.Count == 0) return null;
            }
            // Prefer the newest version folder/exe by reverse lexical order (e.g. 2026 > 2025).
            return candidates.Where(File.Exists)
                .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    static string? ReadAppPath(string exeName)
    {
        string subKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exeName;
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = root.OpenSubKey(subKey);
                var raw = key?.GetValue(null) as string;
                var clean = CleanExePath(raw);
                if (clean != null && File.Exists(clean)) return clean;
            }
            catch { }
        }
        return null;
    }

    static List<(string DisplayName, string InstallLocation, string DisplayIcon)> ReadUninstallEntries()
    {
        var entries = new List<(string, string, string)>();
        var hives = new[]
        {
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall")
        };
        foreach (var (root, path) in hives)
        {
            try
            {
                using var parent = root.OpenSubKey(path);
                if (parent == null) continue;
                foreach (var name in parent.GetSubKeyNames())
                {
                    try
                    {
                        using var sub = parent.OpenSubKey(name);
                        var display = sub?.GetValue("DisplayName") as string;
                        if (string.IsNullOrWhiteSpace(display)) continue;
                        var loc = sub?.GetValue("InstallLocation") as string ?? "";
                        var icon = sub?.GetValue("DisplayIcon") as string ?? "";
                        entries.Add((display, loc, icon));
                    }
                    catch { }
                }
            }
            catch { }
        }
        return entries;
    }

    static string? CleanExePath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            if (end > 1) s = s[1..end];
        }
        else
        {
            int comma = s.IndexOf(',');
            if (comma > 0) s = s[..comma];
        }
        s = Environment.ExpandEnvironmentVariables(s.Trim());
        return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s : null;
    }

    static string? SafeFullPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return null; }
    }
}
