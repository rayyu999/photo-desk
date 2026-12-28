package io.github.rayyu999.photodesk;

import android.content.ContentResolver;
import android.database.Cursor;
import android.net.Uri;
import android.provider.DocumentsContract;
import android.provider.DocumentsContract.Document;
import java.io.*;
import java.security.MessageDigest;
import java.util.*;
import org.json.JSONObject;

final class Documents {
    final ContentResolver resolver;
    Documents(ContentResolver resolver) { this.resolver = resolver; }

    private static final String[] COLUMNS = {
        Document.COLUMN_DOCUMENT_ID, Document.COLUMN_DISPLAY_NAME, Document.COLUMN_MIME_TYPE,
        Document.COLUMN_SIZE, Document.COLUMN_LAST_MODIFIED, Document.COLUMN_FLAGS
    };
    static final class FileInfo {
        final Uri uri;
        final String name;
        final long size, date;
        final int flags;
        final boolean folder;
        FileInfo(Uri tree, Cursor c) throws IOException {
            uri = DocumentsContract.buildDocumentUriUsingTree(tree, c.getString(0));
            name = c.getString(1);
            if (name == null || name.isEmpty() || name.contains("/") || name.contains("\\"))
                throw new IOException("文件名无效");
            folder = Document.MIME_TYPE_DIR.equals(c.getString(2));
            size = c.getLong(3);
            date = c.getLong(4);
            flags = c.getInt(5);
        }
        boolean matches(JSONObject photo) {
            return !folder && name.equals(photo.optString("file")) && size == photo.optLong("bytes") &&
                date == photo.optLong("modified");
        }
        String id() throws Exception {
            return digest((uri.getAuthority() + "\n" + DocumentsContract.getDocumentId(uri)).getBytes("UTF-8"));
        }
    }

    static Uri root(Uri tree) {
        return DocumentsContract.buildDocumentUriUsingTree(tree, DocumentsContract.getTreeDocumentId(tree));
    }
    private Cursor query(Uri uri) throws IOException {
        Cursor c = resolver.query(uri, COLUMNS, null, null, null);
        if (c == null) throw new IOException("文件夹不可用");
        if (c.getExtras().getBoolean(DocumentsContract.EXTRA_LOADING) ||
                c.getExtras().containsKey(DocumentsContract.EXTRA_ERROR)) {
            c.close();
            throw new IOException("目录尚未载入，请稍后刷新");
        }
        return c;
    }
    FileInfo stat(Uri uri) throws Exception {
        try (Cursor c = query(uri)) {
            if (!c.moveToFirst()) throw new FileNotFoundException("文件不存在");
            FileInfo f = new FileInfo(uri, c);
            if (!f.uri.equals(uri)) throw new IOException("文件标识已变化");
            return f;
        }
    }
    List<FileInfo> children(Uri parent) throws Exception {
        Uri children = DocumentsContract.buildChildDocumentsUriUsingTree(parent, DocumentsContract.getDocumentId(parent));
        List<FileInfo> all = new ArrayList<>();
        try (Cursor c = query(children)) {
            while (c.moveToNext()) all.add(new FileInfo(parent, c));
        }
        return all;
    }
    Uri directory(Uri parent, String name, boolean reuse) throws Exception {
        if (reuse) for (FileInfo child : children(parent)) {
            if (child.name.equalsIgnoreCase(name)) {
                if (!child.folder || !name.equals(child.name)) throw new IOException("回收目录名称冲突");
                return child.uri;
            }
        }
        Uri result = DocumentsContract.createDocument(resolver, parent, Document.MIME_TYPE_DIR, name);
        if (result == null || !name.equals(stat(result).name)) throw new IOException("无法创建回收目录");
        return result;
    }
    static String digest(byte[] bytes) throws Exception {
        return hex(MessageDigest.getInstance("SHA-256").digest(bytes));
    }
    static String hex(byte[] bytes) {
        StringBuilder s = new StringBuilder();
        for (byte b : bytes) s.append(Integer.toHexString(256 + (b & 255)).substring(1));
        return s.toString();
    }
    String hash(Uri uri) throws Exception {
        MessageDigest h = MessageDigest.getInstance("SHA-256");
        byte[] buffer = new byte[65536];
        try (InputStream in = resolver.openInputStream(uri)) {
            if (in == null) throw new IOException("文件无法读取");
            for (int n; (n = in.read(buffer)) != -1;) h.update(buffer,0,n);
        }
        return hex(h.digest());
    }
    byte[] readBytes(Uri uri, int maxBytes) throws IOException {
        try (InputStream in = resolver.openInputStream(uri)) {
            if (in == null) throw new IOException("文件无法读取");
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buf = new byte[65536];
            int total = 0;
            for (int n; (n = in.read(buf)) != -1;) {
                total += n;
                if (total > maxBytes) throw new IOException("文件过大，超出元数据写入上限");
                out.write(buf, 0, n);
            }
            return out.toByteArray();
        }
    }
    void writeBytesSafe(Uri uri, byte[] data, byte[] backup) throws IOException {
        try (OutputStream out = resolver.openOutputStream(uri, "wt")) {
            if (out == null) throw new IOException("无法打开文件写入");
            out.write(data);
            out.flush();
        } catch (Exception e) {
            if (backup != null) {
                try (OutputStream restore = resolver.openOutputStream(uri, "wt")) {
                    if (restore != null) { restore.write(backup); restore.flush(); }
                } catch (Exception ignored) { }
            }
            if (e instanceof IOException) throw (IOException) e;
            throw new IOException("写入文件失败", e);
        }
    }
    FileInfo findChild(Uri parent, String name) throws Exception {
        for (FileInfo child : children(parent)) {
            if (!child.folder && child.name.equalsIgnoreCase(name)) return child;
        }
        return null;
    }
    FileInfo createOrUpdateChild(Uri parent, String name, String mime, byte[] data) throws Exception {
        FileInfo existing = findChild(parent, name);
        if (existing != null) {
            byte[] backup = null;
            try { backup = readBytes(existing.uri, PhotoMetadata.MAX_XMP_BYTES); } catch (Exception ignored) { }
            writeBytesSafe(existing.uri, data, backup);
            return stat(existing.uri);
        }
        Uri created = DocumentsContract.createDocument(resolver, parent, mime, name);
        if (created == null) throw new IOException("无法创建 .xmp 伴随文件，请检查目录权限");
        try {
            writeBytesSafe(created, data, null);
            return stat(created);
        } catch (Exception e) {
            try { DocumentsContract.deleteDocument(resolver, created); } catch (Exception ignored) { }
            throw e;
        }
    }
    void deleteDocument(Uri uri) throws IOException {
        if (!DocumentsContract.deleteDocument(resolver, uri)) {
            throw new IOException("无法删除空 .xmp 伴随文件");
        }
    }
}
