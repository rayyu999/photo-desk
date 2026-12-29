package io.github.rayyu999.photodesk;

import android.content.Context;
import android.content.Intent;
import android.net.Uri;
import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.Locale;
import java.util.concurrent.atomic.AtomicBoolean;
import org.json.*;

// Keep the Android channel separate from Windows releases.
final class Updates {
    private static final String RELEASES = "https://github.com/rayyu999/photo-desk/releases";
    private static final String DOWNLOAD_PREFIX = RELEASES + "/download/";
    private static final String ASSET_NAME = "PhotoDesk-Android.apk";
    private static final String CHECKSUM_NAME = "SHA256SUMS.txt";
    private static final long MAX_APK_BYTES = 256L * 1024 * 1024;
    private static final int MAX_CHECKSUM_BYTES = 65536;
    private static final int MAX_REDIRECTS = 5;

    interface ProgressListener {
        void onProgress(JSONObject event);
    }

    interface UrlPolicy {
        boolean allow(URL url);
    }

    private final UrlPolicy urlPolicy;
    volatile String link = RELEASES;
    volatile String downloadUrl;
    volatile String checksumUrl;
    volatile String latestVersion;
    volatile File downloadedFile;
    volatile Uri downloadedUri;

    Updates() {
        this(Updates::isAllowedDownloadUrl);
    }

    Updates(UrlPolicy urlPolicy) {
        this.urlPolicy = urlPolicy;
    }

    static boolean isAllowedDownloadUrl(URL url) {
        if (url == null || !"https".equalsIgnoreCase(url.getProtocol())) return false;
        String host = url.getHost();
        if (host == null) return false;
        host = host.toLowerCase(Locale.ROOT);
        return "github.com".equals(host)
            || (host.endsWith(".githubusercontent.com") && host.length() > ".githubusercontent.com".length());
    }

    static String parseSha256(String text, String assetName) {
        if (text == null || assetName == null || assetName.isEmpty()) return null;
        for (String rawLine : text.split("\\r?\\n")) {
            String line = rawLine.trim();
            if (line.length() < 66) continue;
            int space = -1;
            for (int i = 0; i < line.length(); i++) {
                char ch = line.charAt(i);
                if (ch == ' ' || ch == '\t') { space = i; break; }
            }
            if (space != 64) continue;
            String hash = line.substring(0, 64);
            boolean hex = true;
            for (int i = 0; i < 64; i++) {
                char ch = hash.charAt(i);
                if (!((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F'))) {
                    hex = false;
                    break;
                }
            }
            if (!hex) continue;
            String name = line.substring(space).trim();
            if (name.startsWith("*")) name = name.substring(1);
            int slash = Math.max(name.lastIndexOf('/'), name.lastIndexOf('\\'));
            String base = slash >= 0 ? name.substring(slash + 1) : name;
            if (assetName.equals(name) || assetName.equals(base)) return hash.toLowerCase(Locale.ROOT);
        }
        return null;
    }

    private static String toHex(byte[] digest) {
        char[] hex = "0123456789abcdef".toCharArray();
        char[] out = new char[digest.length * 2];
        for (int i = 0; i < digest.length; i++) {
            int b = digest[i] & 0xFF;
            out[i * 2] = hex[b >>> 4];
            out[i * 2 + 1] = hex[b & 0x0F];
        }
        return new String(out);
    }

    JSONObject check(Context context, boolean includePrerelease) {
        link = RELEASES;
        downloadUrl = null;
        checksumUrl = null;
        latestVersion = null;
        downloadedFile = null;
        downloadedUri = null;
        HttpURLConnection c = null;
        try {
            String current = context.getPackageManager().getPackageInfo(context.getPackageName(),0).versionName;
            c = (HttpURLConnection)new URL("https://api.github.com/repos/rayyu999/photo-desk/releases?per_page=30").openConnection();
            c.setRequestProperty("User-Agent","PhotoDesk-Android/"+current);
            c.setInstanceFollowRedirects(false);
            c.setConnectTimeout(9000);
            c.setReadTimeout(9000);
            if (c.getResponseCode()!=200) return Library.json("state","unavailable");
            ByteArrayOutputStream body = new ByteArrayOutputStream();
            try (InputStream in = c.getInputStream()) {
                byte[] buffer = new byte[8192];
                for (int n; (n = in.read(buffer)) >= 0;) {
                    if (body.size() + n > 2097152) throw new IOException();
                    body.write(buffer,0,n);
                }
            }
            JSONArray releases = new JSONArray(body.toString("UTF-8"));
            String latest = null, latestTag = null, bestAssetUrl = null, bestChecksumUrl = null;
            String suffix = includePrerelease ? "(?:-[0-9A-Za-z-]+(?:\\.[0-9A-Za-z-]+)*)?" : "";
            String androidPattern = "android-v\\d{1,6}\\.\\d{1,6}\\.\\d{1,6}" + suffix;
            String plainPattern = "v\\d{1,6}\\.\\d{1,6}\\.\\d{1,6}" + suffix;
            for (int i=0; i<releases.length(); i++) {
                JSONObject release = releases.getJSONObject(i);
                String tag = release.optString("tag_name");
                if (release.optBoolean("draft")) continue;
                if (!includePrerelease && release.optBoolean("prerelease")) continue;
                String version;
                if (tag.matches(androidPattern)) version = tag.substring(9);
                else if (tag.matches(plainPattern)) version = tag.substring(1);
                else continue;
                if (parseVersion(version) == null) continue;
                JSONArray assets = release.getJSONArray("assets");
                String foundApk = null, foundSums = null;
                String expectedPrefix = DOWNLOAD_PREFIX + tag + "/";
                for (int j=0; j<assets.length(); j++) {
                    JSONObject asset = assets.getJSONObject(j);
                    String name = asset.optString("name");
                    String url = asset.optString("browser_download_url");
                    if (ASSET_NAME.equals(name) && url.startsWith(expectedPrefix)) foundApk = url;
                    else if (CHECKSUM_NAME.equals(name) && url.startsWith(expectedPrefix)) foundSums = url;
                }
                if (foundApk != null && (latest == null || compare(version,latest) > 0)) {
                    latest = version;
                    latestTag = tag;
                    bestAssetUrl = foundApk;
                    bestChecksumUrl = foundSums;
                }
            }
            if (latest == null) return Library.json("state","noAndroid");
            int diff = compare(latest,current);
            link = RELEASES + "/tag/" + latestTag;
            if (diff > 0) {
                latestVersion = latest;
                downloadUrl = bestAssetUrl;
                checksumUrl = bestChecksumUrl;
            }
            return Library.json("state",diff>0?"available":diff==0?"current":"ahead","latest",latest,"canDownload",diff>0 && bestAssetUrl!=null);
        } catch (Exception e) { return Library.json("state","offline"); }
        finally { if (c != null) c.disconnect(); }
    }

    HttpURLConnection openAllowed(String initialUrl, String userAgent, int connectTimeoutMs, int readTimeoutMs) throws IOException {
        URL current = new URL(initialUrl);
        for (int hop = 0; hop <= MAX_REDIRECTS; hop++) {
            if (!urlPolicy.allow(current)) throw new IOException("下载地址不受信任");
            HttpURLConnection conn = (HttpURLConnection) current.openConnection();
            conn.setRequestProperty("User-Agent", userAgent);
            conn.setInstanceFollowRedirects(false);
            conn.setConnectTimeout(connectTimeoutMs);
            conn.setReadTimeout(readTimeoutMs);
            int code = conn.getResponseCode();
            if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308) {
                String loc = conn.getHeaderField("Location");
                conn.disconnect();
                if (loc == null || loc.isEmpty()) throw new IOException("下载重定向无效");
                current = new URL(current, loc);
                continue;
            }
            return conn;
        }
        throw new IOException("下载重定向次数过多");
    }

    JSONObject download(Context context, ProgressListener listener, AtomicBoolean cancelled) {
        String currentVer = "0";
        try {
            currentVer = context.getPackageManager().getPackageInfo(context.getPackageName(), 0).versionName;
        } catch (Exception ignored) {}
        File dir = new File(ShareProvider.handoffRoot(context), "updates");
        dir.mkdirs();
        JSONObject result = downloadToDir(dir, "PhotoDesk-Android/" + currentVer, listener, cancelled);
        if ("ready".equals(result.optString("state")) && downloadedFile != null) {
            downloadedUri = ShareProvider.uriFor("updates", downloadedFile.getName());
        }
        return result;
    }

    JSONObject downloadToDir(File dir, String userAgent, ProgressListener listener, AtomicBoolean cancelled) {
        String url = downloadUrl;
        String ver = latestVersion;
        String sumsUrl = checksumUrl;
        if (url == null || ver == null) {
            return Library.json("state", "failed",
                "message", "没有可下载的新版本，请先重新检查更新。",
                "detail", "");
        }
        downloadedFile = null;
        downloadedUri = null;
        String finalName = ShareProvider.safeFileName("PhotoDesk-v" + ver + ".apk");
        File partFile = new File(dir, finalName + ".part");
        File finalFile = new File(dir, finalName);
        File[] existing = dir.listFiles();
        if (existing != null) {
            for (File f : existing) {
                if (f.isFile()) f.delete();
            }
        }
        HttpURLConnection conn = null;
        try {
            if (cancelled.get()) return Library.json("state", "cancelled");
            conn = openAllowed(url, userAgent, 12000, 20000);
            int code = conn.getResponseCode();
            if (code != 200) {
                return Library.json("state", "failed",
                    "message", "直接下载失败，当前网络可能无法直连，可重试或前往 GitHub 手动下载。",
                    "detail", "服务器返回 HTTP " + code + "。");
            }
            long total = conn.getContentLengthLong();
            if (total > MAX_APK_BYTES) {
                return Library.json("state", "failed",
                    "message", "安装包大小超出安全限制，请前往 GitHub 核对。",
                    "detail", "文件体积超过 256 MB 限制。");
            }
            MessageDigest sha = MessageDigest.getInstance("SHA-256");
            long received = 0;
            long lastNotify = 0;
            if (listener != null) listener.onProgress(Library.json("state", "downloading", "received", 0, "total", total));
            try (InputStream in = conn.getInputStream(); OutputStream out = new FileOutputStream(partFile)) {
                byte[] buf = new byte[16384];
                for (int n; (n = in.read(buf)) >= 0;) {
                    if (cancelled.get()) {
                        partFile.delete();
                        return Library.json("state", "cancelled");
                    }
                    received += n;
                    if (received > MAX_APK_BYTES) {
                        partFile.delete();
                        return Library.json("state", "failed",
                            "message", "安装包大小超出安全限制，请前往 GitHub 核对。",
                            "detail", "文件体积超过 256 MB 限制。");
                    }
                    sha.update(buf, 0, n);
                    out.write(buf, 0, n);
                    long now = System.currentTimeMillis();
                    if (listener != null && (now - lastNotify >= 150 || (total > 0 && received >= total))) {
                        lastNotify = now;
                        listener.onProgress(Library.json("state", "downloading", "received", received, "total", total));
                    }
                }
            }
            conn.disconnect();
            conn = null;
            if (received == 0 || (total > 0 && received != total)) {
                partFile.delete();
                return Library.json("state", "failed",
                    "message", "下载中断，文件不完整，可重试或前往 GitHub 手动下载。",
                    "detail", "文件下载不完整。");
            }
            if (cancelled.get()) {
                partFile.delete();
                return Library.json("state", "cancelled");
            }
            String actualHash = toHex(sha.digest());
            if (sumsUrl != null) {
                if (listener != null) listener.onProgress(Library.json("state", "verifying"));
                HttpURLConnection sumConn = null;
                try {
                    sumConn = openAllowed(sumsUrl, userAgent, 10000, 12000);
                    int sumCode = sumConn.getResponseCode();
                    if (sumCode == 200) {
                        ByteArrayOutputStream sumBuf = new ByteArrayOutputStream();
                        try (InputStream in = sumConn.getInputStream()) {
                            byte[] buf = new byte[4096];
                            for (int n; (n = in.read(buf)) >= 0;) {
                                if (cancelled.get()) {
                                    partFile.delete();
                                    return Library.json("state", "cancelled");
                                }
                                if (sumBuf.size() + n > MAX_CHECKSUM_BYTES) throw new IOException("校验文件过大");
                                sumBuf.write(buf, 0, n);
                            }
                        }
                        String expected = parseSha256(new String(sumBuf.toByteArray(), StandardCharsets.UTF_8), ASSET_NAME);
                        if (expected != null && !expected.equalsIgnoreCase(actualHash)) {
                            partFile.delete();
                            return Library.json("state", "failed",
                                "message", "安装包校验失败，请重试或前往 GitHub 手动下载。",
                                "detail", "SHA-256 校验不匹配。");
                        }
                    } else if (sumCode != 404) {
                        partFile.delete();
                        return Library.json("state", "failed",
                            "message", "无法获取校验文件，可重试或前往 GitHub 手动下载。",
                            "detail", "校验文件返回 HTTP " + sumCode + "。");
                    }
                } finally {
                    if (sumConn != null) sumConn.disconnect();
                }
            }
            if (finalFile.exists()) finalFile.delete();
            if (!partFile.renameTo(finalFile)) {
                partFile.delete();
                return Library.json("state", "failed",
                    "message", "无法保存安装包，请检查存储空间后重试。",
                    "detail", "本地临时文件写入失败。");
            }
            downloadedFile = finalFile;
            return Library.json("state", "ready",
                "message", "新版本 v" + ver + " 已下载并校验完成，请按系统提示完成安装。",
                "actionLabel", "立即安装");
        } catch (Exception e) {
            partFile.delete();
            if (cancelled.get()) return Library.json("state", "cancelled");
            return Library.json("state", "failed",
                "message", "直接下载失败，当前网络可能无法直连，可重试或前往 GitHub 手动下载。",
                "detail", e.getMessage() == null ? "网络连接失败。" : e.getMessage());
        } finally {
            if (conn != null) conn.disconnect();
        }
    }

    Intent installIntent() {
        File file = downloadedFile;
        Uri uri = downloadedUri;
        if (file == null || !file.isFile() || uri == null) return null;
        Intent intent = new Intent(Intent.ACTION_VIEW);
        intent.setDataAndType(uri, "application/vnd.android.package-archive");
        intent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_ACTIVITY_NEW_TASK);
        return intent;
    }

    static final class Version {
        final int[] core;
        final String[] pre;
        Version(int[] core, String[] pre) { this.core = core; this.pre = pre; }
    }

    static Version parseVersion(String text) {
        if (text == null || text.isEmpty() || text.length() > 64) return null;
        int dash = text.indexOf('-');
        String head = dash < 0 ? text : text.substring(0, dash);
        String[] parts = head.split("\\.", -1);
        if (parts.length != 3) return null;
        int[] core = new int[3];
        for (int i = 0; i < 3; i++) {
            if (!parts[i].matches("(?:0|[1-9][0-9]{0,5})")) return null;
            core[i] = Integer.parseInt(parts[i]);
        }
        String[] pre = null;
        if (dash >= 0) {
            String raw = text.substring(dash + 1);
            if (raw.isEmpty() || raw.length() > 32 || !raw.matches("[0-9A-Za-z-]+(?:\\.[0-9A-Za-z-]+)*")) return null;
            pre = raw.split("\\.", -1);
        }
        return new Version(core, pre);
    }

    static boolean isDigit(char c) { return c >= '0' && c <= '9'; }

    static int compareDigits(String a, String b) {
        int ai = 0, bi = 0;
        while (ai < a.length() - 1 && a.charAt(ai) == '0') ai++;
        while (bi < b.length() - 1 && b.charAt(bi) == '0') bi++;
        int al = a.length() - ai, bl = b.length() - bi;
        if (al != bl) return al < bl ? -1 : 1;
        int diff = a.substring(ai).compareTo(b.substring(bi));
        return diff == 0 ? 0 : diff < 0 ? -1 : 1;
    }

    static int compareIdentifiers(String a, String b) {
        int i = 0, j = 0;
        while (i < a.length() && j < b.length()) {
            boolean ad = isDigit(a.charAt(i)), bd = isDigit(b.charAt(j));
            int ai = i, bj = j;
            while (i < a.length() && isDigit(a.charAt(i)) == ad) i++;
            while (j < b.length() && isDigit(b.charAt(j)) == bd) j++;
            String ar = a.substring(ai, i), br = b.substring(bj, j);
            if (ad && bd) {
                int diff = compareDigits(ar, br);
                if (diff != 0) return diff;
            } else if (ad != bd) {
                return ad ? -1 : 1;
            } else {
                int diff = ar.compareTo(br);
                if (diff != 0) return diff < 0 ? -1 : 1;
            }
        }
        if (i == a.length() && j == b.length()) return 0;
        return i == a.length() ? -1 : 1;
    }

    static int compare(String a, String b) {
        Version left = parseVersion(a), right = parseVersion(b);
        if (left == null || right == null) return 0;
        for (int i = 0; i < 3; i++) {
            if (left.core[i] != right.core[i]) return left.core[i] < right.core[i] ? -1 : 1;
        }
        if (left.pre == null || right.pre == null) {
            return left.pre == right.pre ? 0 : (left.pre == null ? 1 : -1);
        }
        int count = Math.min(left.pre.length, right.pre.length);
        for (int i = 0; i < count; i++) {
            int diff = compareIdentifiers(left.pre[i], right.pre[i]);
            if (diff != 0) return diff;
        }
        return Integer.compare(left.pre.length, right.pre.length);
    }
}
