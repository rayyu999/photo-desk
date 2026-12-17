package io.github.rayyu999.photodesk;

import android.content.*;
import android.database.*;
import android.net.Uri;
import android.os.ParcelFileDescriptor;
import android.provider.OpenableColumns;
import java.io.*;
import java.util.*;

// Read-only ContentProvider for handing staged photo copies to external photo editors
// (Lightroom, Xingtu, Snapseed, etc.) without exposing original files for overwrite.
public final class ShareProvider extends ContentProvider {
    static final String AUTHORITY = "io.github.rayyu999.photodesk.share";
    private static final long MAX_CACHE_BYTES = 256L * 1024 * 1024;
    private static final long MAX_AGE_MS = 2L * 60 * 60 * 1000;

    static File handoffRoot(Context context) {
        File dir = new File(context.getCacheDir(), "handoff");
        dir.mkdirs();
        return dir;
    }

    static String safeFileName(String name) {
        if (name == null || name.isEmpty()) return "photo.jpg";
        String clean = name.replace('\\', '_').replace('/', '_').replace('\0', '_').trim();
        while (clean.startsWith(".")) clean = clean.substring(1);
        if (clean.isEmpty() || "..".equals(clean)) return "photo.jpg";
        return clean;
    }

    static String safeToken(String token) {
        String clean = token == null ? "" : token.replaceAll("[^a-zA-Z0-9_-]", "");
        return clean.length() >= 4 ? clean : "v" + Integer.toHexString(Math.abs((token == null ? 0 : token.hashCode())));
    }

    static File handoffFile(Context context, String token, String fileName) {
        File dir = new File(handoffRoot(context), safeToken(token));
        dir.mkdirs();
        return new File(dir, safeFileName(fileName));
    }

    static Uri uriFor(String token, String fileName) {
        return new Uri.Builder()
            .scheme("content")
            .authority(AUTHORITY)
            .appendPath(safeToken(token))
            .appendPath(safeFileName(fileName))
            .build();
    }

    static String mimeTypeFor(String name) {
        if (name == null) return "image/*";
        String lower = name.toLowerCase(Locale.ROOT);
        if (lower.endsWith(".apk")) return "application/vnd.android.package-archive";
        if (lower.endsWith(".jpg") || lower.endsWith(".jpeg")) return "image/jpeg";
        if (lower.endsWith(".png")) return "image/png";
        if (lower.endsWith(".webp")) return "image/webp";
        if (lower.endsWith(".heic")) return "image/heic";
        if (lower.endsWith(".heif")) return "image/heif";
        if (lower.endsWith(".raf")) return "image/x-fuji-raf";
        if (lower.endsWith(".dng")) return "image/x-adobe-dng";
        if (lower.endsWith(".arw")) return "image/x-sony-arw";
        if (lower.endsWith(".nef")) return "image/x-nikon-nef";
        if (lower.endsWith(".nrw")) return "image/x-nikon-nrw";
        if (lower.endsWith(".cr2")) return "image/x-canon-cr2";
        if (lower.endsWith(".cr3")) return "image/x-canon-cr3";
        if (lower.endsWith(".orf")) return "image/x-olympus-orf";
        if (lower.endsWith(".rw2")) return "image/x-panasonic-rw2";
        if (lower.endsWith(".pef")) return "image/x-pentax-pef";
        return "image/*";
    }

    static void pruneHandoff(Context context, Set<String> keepTokens) {
        File root = handoffRoot(context);
        File[] dirs = root.listFiles();
        if (dirs == null || dirs.length == 0) return;
        long now = System.currentTimeMillis();
        List<File> survivors = new ArrayList<>();
        long total = 0;
        for (File dir : dirs) {
            if (!dir.isDirectory()) { dir.delete(); continue; }
            if (keepTokens != null && keepTokens.contains(dir.getName())) continue;
            long lastMod = dir.lastModified();
            long size = 0;
            File[] files = dir.listFiles();
            if (files != null) {
                for (File f : files) {
                    if (f.lastModified() > lastMod) lastMod = f.lastModified();
                    size += f.length();
                }
            }
            if (now - lastMod > MAX_AGE_MS || size == 0) {
                deleteRecursive(dir);
            } else {
                survivors.add(dir);
                total += size;
            }
        }
        if (total > MAX_CACHE_BYTES) {
            survivors.sort(Comparator.comparingLong(File::lastModified));
            for (File dir : survivors) {
                if (total <= MAX_CACHE_BYTES / 2) break;
                long size = dirSize(dir);
                deleteRecursive(dir);
                total -= size;
            }
        }
    }

    private static long dirSize(File dir) {
        long size = 0;
        File[] files = dir.listFiles();
        if (files != null) for (File f : files) size += f.length();
        return size;
    }

    private static void deleteRecursive(File target) {
        if (target.isDirectory()) {
            File[] children = target.listFiles();
            if (children != null) for (File c : children) deleteRecursive(c);
        }
        target.delete();
    }

    private File resolve(Uri uri) throws FileNotFoundException {
        Context ctx = getContext();
        if (ctx == null) throw new FileNotFoundException("Provider unavailable");
        List<String> segs = uri.getPathSegments();
        if (segs == null || segs.size() != 2) throw new FileNotFoundException("Invalid URI");
        String token = segs.get(0);
        String name = segs.get(1);
        if (!token.matches("[a-zA-Z0-9_-]{4,64}") || name.isEmpty()
                || name.contains("/") || name.contains("\\") || name.contains("..") || name.indexOf('\0') >= 0) {
            throw new FileNotFoundException("Invalid path");
        }
        try {
            File root = handoffRoot(ctx).getCanonicalFile();
            File target = new File(new File(root, token), name).getCanonicalFile();
            String prefix = root.getPath() + File.separator;
            if (!target.getPath().startsWith(prefix) || !target.isFile()) {
                throw new FileNotFoundException("File not found");
            }
            return target;
        } catch (IOException e) {
            throw new FileNotFoundException(e.getMessage());
        }
    }

    @Override public boolean onCreate() { return true; }

    @Override public String getType(Uri uri) {
        List<String> segs = uri.getPathSegments();
        return segs != null && segs.size() == 2 ? mimeTypeFor(segs.get(1)) : "image/*";
    }

    @Override public ParcelFileDescriptor openFile(Uri uri, String mode) throws FileNotFoundException {
        if (mode == null || !"r".equals(mode)) throw new SecurityException("Read-only provider");
        return ParcelFileDescriptor.open(resolve(uri), ParcelFileDescriptor.MODE_READ_ONLY);
    }

    @Override public Cursor query(Uri uri, String[] projection, String selection, String[] selectionArgs, String sortOrder) {
        File file;
        try { file = resolve(uri); }
        catch (FileNotFoundException e) { return new MatrixCursor(new String[]{OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE}); }
        String[] cols = projection == null || projection.length == 0
            ? new String[]{OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE}
            : projection;
        MatrixCursor cursor = new MatrixCursor(cols, 1);
        Object[] row = new Object[cols.length];
        for (int i = 0; i < cols.length; i++) {
            String col = cols[i];
            if (OpenableColumns.DISPLAY_NAME.equals(col)) row[i] = file.getName();
            else if (OpenableColumns.SIZE.equals(col)) row[i] = file.length();
            else if ("mime_type".equals(col)) row[i] = mimeTypeFor(file.getName());
        }
        cursor.addRow(row);
        return cursor;
    }

    @Override public Uri insert(Uri uri, ContentValues values) { throw new UnsupportedOperationException(); }
    @Override public int delete(Uri uri, String selection, String[] selectionArgs) { throw new UnsupportedOperationException(); }
    @Override public int update(Uri uri, ContentValues values, String selection, String[] selectionArgs) { throw new UnsupportedOperationException(); }
}
