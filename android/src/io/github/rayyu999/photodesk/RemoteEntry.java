package io.github.rayyu999.photodesk;

import java.util.Arrays;
import java.util.HashSet;
import java.util.Locale;
import java.util.Set;

/** Normalized metadata for one SMB or WebDAV directory entry. */
final class RemoteEntry {
    private static final Set<String> SKIP_DIRS = new HashSet<>(Arrays.asList(
        ".photodesk-trash", "@eadir", "#recycle", "#snapshot", "$recycle.bin", "@recycle"
    ));

    final String name;
    final String relPath; // Forward-slash relative path, no leading/trailing slash
    final boolean folder;
    final long size;
    final long modifiedMs;
    final String etag; // SMB fileId hex or WebDAV ETag

    RemoteEntry(String name, String relPath, boolean folder, long size, long modifiedMs, String etag) {
        this.name = name;
        this.relPath = normalizeRel(relPath);
        this.folder = folder;
        this.size = size;
        this.modifiedMs = modifiedMs;
        this.etag = etag == null ? "" : etag;
    }

    static boolean skipDirectory(String name) {
        if (name == null || name.isEmpty() || ".".equals(name) || "..".equals(name)) return true;
        return SKIP_DIRS.contains(name.toLowerCase(Locale.ROOT));
    }

    static String normalizeRel(String path) {
        if (path == null) return "";
        String s = path.replace('\\', '/').trim();
        while (s.startsWith("/")) s = s.substring(1);
        while (s.endsWith("/")) s = s.substring(0, s.length() - 1);
        return s;
    }

    static String join(String base, String child) {
        String a = normalizeRel(base);
        String b = normalizeRel(child);
        if (a.isEmpty()) return b;
        if (b.isEmpty()) return a;
        return a + "/" + b;
    }

    static String parent(String relPath) {
        String p = normalizeRel(relPath);
        int i = p.lastIndexOf('/');
        return i < 0 ? "" : p.substring(0, i);
    }
}
