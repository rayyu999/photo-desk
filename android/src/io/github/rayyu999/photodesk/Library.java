package io.github.rayyu999.photodesk;

import android.content.*;
import android.database.Cursor;
import android.database.sqlite.SQLiteDatabase;
import android.graphics.Bitmap;
import android.net.Uri;
import android.provider.DocumentsContract;
import android.provider.OpenableColumns;
import java.io.*;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicInteger;
import org.json.*;

import static io.github.rayyu999.photodesk.Documents.*;

final class Library {
    interface Host { void post(String type, Object data); }
    final Host host;
    final Documents docs;
    final Map<String, JSONObject> photos = new ConcurrentHashMap<>();
    private final Map<String, JSONObject> temporary = new ConcurrentHashMap<>();
    private final Map<String, JSONObject> folders = Collections.synchronizedMap(new LinkedHashMap<>());
    private final SystemAlbum album;
    final FrameFolders outputs;
    final CredentialStore servers;
    final SmbStore smb;
    final WebDavStore webdav;
    private final Context context;
    private final Bin bin;
    private final File cache;
    private SQLiteDatabase db;
    private final ExecutorService exifExec = Executors.newSingleThreadExecutor();
    private final AtomicInteger exifGen = new AtomicInteger();
    volatile boolean stopScan, stopFrames, stopEditor;

    static JSONObject json(Object... fields) {
        JSONObject o = new JSONObject();
        try {
            for (int i = 0; i < fields.length; i += 2) o.put((String)fields[i],fields[i+1]);
        } catch (JSONException e) { throw new IllegalArgumentException(e); }
        return o;
    }
    static String token() { return UUID.randomUUID().toString().replace("-",""); }
    static JSONObject copy(JSONObject o) throws Exception { return new JSONObject(o.toString()); }
    static String reason(Exception e) {
        if (e instanceof SecurityException) return "授权不足，请重新选择可读写的目录";
        if (e instanceof FileNotFoundException) return "文件不存在或已离线";
        return e instanceof IOException && e.getMessage() != null ? e.getMessage() : "文件无法处理，请检查权限或连接";
    }

    Library(Context c, Host host) {
        this.context = c;
        this.host = host;
        docs = new Documents(c.getContentResolver());
        outputs = new FrameFolders(c,docs,tree->folders.containsKey(tree) ||
            photos.values().stream().anyMatch(p->tree.equals(p.optString("root"))));
        cache = new File(c.getCacheDir(),"previews");
        servers = new CredentialStore(c);
        smb = new SmbStore();
        webdav = new WebDavStore();
        bin = new Bin(this);
        album = new SystemAlbum(c);
    }

    // All catalog mutations run on the activity's serial worker. Preview readers
    // only see immutable, committed snapshots, never a path supplied by the page.
    private void open() throws Exception {
        db = context.openOrCreateDatabase("photos.db",0,null);
        db.execSQL("CREATE TABLE IF NOT EXISTS records (id TEXT PRIMARY KEY, data TEXT NOT NULL)");
        try (Cursor c = db.rawQuery("SELECT id, data FROM records",null)) {
            while (c.moveToNext()) {
                String key = c.getString(0);
                JSONObject row = new JSONObject(c.getString(1));
                if (key.startsWith("root:")) folders.put(row.getString("root"),row);
                else photos.put(key,row);
            }
        }
        cache.mkdirs();
        prune();
        bin.recover();
    }
    void close() {
        exifGen.incrementAndGet();
        exifExec.shutdownNow();
        smb.closeAll();
        if (db != null) db.close();
    }
    private void write(String key, JSONObject p) {
        // A MediaStore rating must not persist permission-dependent coordinates.
        if (p.optBoolean("mediaOnly") && !p.optJSONObject("info").isNull("location")) {
            try {
                p = copy(p);
                p.getJSONObject("info").remove("location");
            } catch (Exception e) { throw new IllegalStateException(e); }
        }
        db.execSQL("INSERT OR REPLACE INTO records(id,data) VALUES(?,?)",new Object[]{key,p.toString()});
    }
    void save(JSONObject p) {
        String id = p.optString("id");
        write(id,p);
        photos.put(id,p);
    }
    void remove(JSONObject p) {
        String id = p.optString("id");
        db.delete("records","id=?",new String[]{id});
        photos.remove(id);
        album.remove(id);
        new File(cache,p.optString("version")).delete();
    }
    private void commit(List<JSONObject> changes) {
        db.beginTransaction();
        try {
            for (JSONObject p : changes) write(p.optString("id"),p);
            db.setTransactionSuccessful();
        } finally { db.endTransaction(); }
        for (JSONObject p : changes) {
            photos.put(p.optString("id"),p);
            album.sync(p);
        }
    }
    static boolean isRemote(JSONObject p) {
        String kind = p == null ? "" : p.optString("kind");
        return "smb".equals(kind) || "webdav".equals(kind);
    }
    CredentialStore.Server requireServer(String serverId) throws IOException {
        CredentialStore.Server s = servers.get(serverId);
        if (s == null) throw new IOException("NAS 连接已移除，请重新连接后再操作");
        return s;
    }
    Images.ImageSource imageSource(JSONObject p, boolean trashed) throws IOException {
        String kind = p.optString("kind");
        if ("smb".equals(kind)) {
            CredentialStore.Server s = requireServer(p.optString("serverId"));
            String rel = trashed ? p.optString("trashRemotePath") : p.optString("remotePath");
            return smb.source(s, p.optString("share"), rel);
        }
        if ("webdav".equals(kind)) {
            CredentialStore.Server s = requireServer(p.optString("serverId"));
            String rel = trashed ? p.optString("trashRemotePath") : p.optString("remotePath");
            return webdav.source(s, rel);
        }
        return Images.ImageSource.fromUri(docs.resolver, Uri.parse(p.optString(trashed ? "trashUri" : "uri")));
    }
    RemoteEntry remoteStat(JSONObject p, boolean trashed) throws IOException {
        String kind = p.optString("kind");
        CredentialStore.Server s = requireServer(p.optString("serverId"));
        String rel = trashed ? p.optString("trashRemotePath") : p.optString("remotePath");
        return "smb".equals(kind) ? smb.stat(s, p.optString("share"), rel) : webdav.stat(s, rel);
    }
    RemoteEntry remoteLive(JSONObject p) throws IOException {
        if (p.has("pending")) throw new IOException("上次移动尚未核实，请先刷新回收站");
        RemoteEntry e = remoteStat(p, false);
        if (e.folder || e.size != p.optLong("bytes") || e.modifiedMs != p.optLong("modified")
                || (!p.optString("etag").isEmpty() && !p.optString("etag").equals(e.etag))) {
            throw new IOException("原文件已变化，请刷新图库");
        }
        return e;
    }
    String remoteHash(JSONObject p, boolean trashed) throws IOException {
        String kind = p.optString("kind");
        CredentialStore.Server s = requireServer(p.optString("serverId"));
        String rel = trashed ? p.optString("trashRemotePath") : p.optString("remotePath");
        return "smb".equals(kind) ? smb.hash(s, p.optString("share"), rel) : webdav.hash(s, rel);
    }

    static JSONArray tagsOf(JSONObject p) {
        JSONArray tags = p == null ? null : p.optJSONArray("tags");
        JSONArray out = new JSONArray();
        if (tags != null) for (int i = 0; i < tags.length(); i++) out.put(tags.opt(i));
        return out;
    }
    // Normalized like the Windows catalog: trim, collapse whitespace, dedupe, bounded.
    static JSONArray cleanTags(JSONArray raw) throws IOException {
        JSONArray out = new JSONArray();
        Set<String> seen = new HashSet<>();
        for (int i = 0; i < raw.length(); i++) {
            Object value = raw.opt(i);
            if (!(value instanceof String)) throw new IOException("标签格式无效");
            String tag = ((String) value).replaceAll("[\\s\\p{Z}]+", " ").trim();
            if (tag.isEmpty()) throw new IOException("标签不能为空");
            if (tag.length() > 32) throw new IOException("标签不能超过 32 个字");
            if (tag.matches(".*\\p{Cc}.*")) throw new IOException("标签包含无效字符");
            if (seen.add(tag.toLowerCase(Locale.ROOT))) out.put(tag);
        }
        if (out.length() > 30) throw new IOException("每张照片最多 30 个标签");
        return out;
    }
    static String cleanGearValue(Object raw) throws IOException {
        if (raw == null || raw == JSONObject.NULL) return null;
        if (!(raw instanceof String)) throw new IOException("设备或镜头名称格式无效");
        String text = ((String) raw).replaceAll("[\\s\\p{Z}]+", " ").trim();
        if (text.length() > 80) throw new IOException("设备或镜头名称不能超过 80 个字");
        if (text.matches(".*\\p{Cc}.*")) throw new IOException("设备或镜头名称包含无效字符");
        return text;
    }
    static String gearOverrideOf(JSONObject p, String key) {
        if (p == null || !p.has(key) || p.isNull(key)) return null;
        return p.optString(key, null);
    }
    static void copyGearOverrides(JSONObject src, JSONObject dst) throws JSONException {
        if (src == null) return;
        String cam = gearOverrideOf(src, "cameraOverride");
        if (cam != null) dst.put("cameraOverride", cam);
        else dst.remove("cameraOverride");
        String lens = gearOverrideOf(src, "lensOverride");
        if (lens != null) dst.put("lensOverride", lens);
        else dst.remove("lensOverride");
        String film = gearOverrideOf(src, "filmOverride");
        if (film != null) dst.put("filmOverride", film);
        else dst.remove("filmOverride");
        String roll = gearOverrideOf(src, "rollOverride");
        if (roll != null) dst.put("rollOverride", roll);
        else dst.remove("rollOverride");
    }
    static JSONObject show(JSONObject p) throws Exception {
        JSONObject row = new JSONObject();
        for (String key : new String[]{"id","version","file","path","directory","bytes","info","stars","offline",
                "trashed","trashAt","trashBatch","trashPath","binStatus","root","kind"}) row.put(key,p.opt(key));
        if (p.optBoolean("mediaOnly")) row.put("mediaOnly",true);
        row.put("offline",p.optBoolean("offline") || p.has("pending")).put("trashed",p.optBoolean("trashed"));
        row.put("tags", tagsOf(p));
        JSONObject rawInfo = p.optJSONObject("info");
        Object exifCamera = rawInfo != null && !rawInfo.isNull("camera") ? rawInfo.opt("camera") : JSONObject.NULL;
        Object exifLens = rawInfo != null && !rawInfo.isNull("lens") ? rawInfo.opt("lens") : JSONObject.NULL;
        Object exifFilm = rawInfo != null && !rawInfo.isNull("film") ? rawInfo.opt("film") : JSONObject.NULL;
        Object exifRoll = rawInfo != null && !rawInfo.isNull("roll") ? rawInfo.opt("roll") : JSONObject.NULL;
        String camOv = gearOverrideOf(p, "cameraOverride");
        String lensOv = gearOverrideOf(p, "lensOverride");
        String filmOv = gearOverrideOf(p, "filmOverride");
        String rollOv = gearOverrideOf(p, "rollOverride");
        if (rawInfo != null && (camOv != null || lensOv != null || filmOv != null || rollOv != null)) {
            JSONObject info = copy(rawInfo);
            if (camOv != null) info.put("camera", camOv.isEmpty() ? JSONObject.NULL : camOv);
            if (lensOv != null) info.put("lens", lensOv.isEmpty() ? JSONObject.NULL : lensOv);
            if (filmOv != null) info.put("film", filmOv.isEmpty() ? JSONObject.NULL : filmOv);
            if (rollOv != null) info.put("roll", rollOv.isEmpty() ? JSONObject.NULL : rollOv);
            row.put("info", info);
        }
        row.put("exifCamera", exifCamera);
        row.put("exifLens", exifLens);
        row.put("exifFilm", exifFilm);
        row.put("exifRoll", exifRoll);
        row.put("cameraOverride", camOv == null ? JSONObject.NULL : camOv);
        row.put("lensOverride", lensOv == null ? JSONObject.NULL : lensOv);
        row.put("filmOverride", filmOv == null ? JSONObject.NULL : filmOv);
        row.put("rollOverride", rollOv == null ? JSONObject.NULL : rollOv);
        return row;
    }
    private JSONArray roots() {
        JSONArray result = new JSONArray();
        for (JSONObject f : folders.values()) {
            String kind = f.optString("kind");
            result.put(kind.isEmpty()
                ? json("path",f.optString("path"),"recursive",f.optBoolean("recursive"),"root",f.optString("root"))
                : json("path",f.optString("path"),"recursive",f.optBoolean("recursive"),"root",f.optString("root"),"kind",kind));
        }
        return result;
    }
    private boolean manual(JSONObject p) {
        return p != null && !p.optBoolean("mediaOnly") && (p.optBoolean("trashed") ||
            p.has("pending") || folders.containsKey(p.optString("root")) && !p.optBoolean("hidden"));
    }
    private JSONObject lookup(String id) {
        JSONObject p = photos.get(id);
        return manual(p) ? p : album.get(id);
    }
    private JSONObject present(JSONObject p) throws Exception {
        JSONObject media = p.optBoolean("trashed") ? null : album.get(p.getString("id"));
        JSONObject row = show(p).put("system",media!=null);
        // A SAF directory and the system album can own the same image. Keep the
        // directory ticket and permissions, overlay MediaStore GPS only for display.
        if (media!=null && !p.optBoolean("mediaOnly") && SystemAlbum.sameFile(media,p) &&
                p.getJSONObject("info").isNull("location") && !media.getJSONObject("info").isNull("location"))
            row.put("info",copy(row.getJSONObject("info")).put("location",media.getJSONObject("info").get("location")));
        return row;
    }
    void publish() throws Exception {
        JSONArray results = new JSONArray();
        for (JSONObject p : photos.values()) if (manual(p)) results.put(present(p));
        for (JSONObject p : album.items())
            if (!manual(photos.get(p.getString("id")))) results.put(present(p));
        host.post("library",json("folders",roots(),"photos",results,"albumAccess",album.access(),
            "locationAccess",album.locationAccess()));
    }
    void refreshAlbum() {
        try {
            exifGen.incrementAndGet();
            album.reload(photos);
            publish();
            enrichAlbumGear();
        } catch (Exception e) { host.post("error",reason(e)); }
    }

    private void enrichAlbumGear() {
        final int gen = exifGen.incrementAndGet();
        final List<JSONObject> pending = album.pendingGear();
        if (pending.isEmpty()) return;
        exifExec.execute(() -> {
            JSONArray batch = new JSONArray();
            boolean dirty = false;
            for (JSONObject row : pending) {
                if (exifGen.get() != gen) break;
                try {
                    String id = row.getString("id");
                    JSONObject saved = photos.get(id);
                    if (manual(saved) && (!SystemAlbum.sameFile(row,saved) || !saved.getJSONObject("info").isNull("location")
                            || !"granted".equals(album.locationAccess()))) continue;
                    JSONObject gear = album.readGear(row);
                    if (exifGen.get() != gen) break;
                    JSONObject updated = album.applyGear(id, row.optLong("bytes"), row.optLong("modified"), gear);
                    dirty = true;
                    if (updated != null && (!gear.isNull("camera") || !gear.isNull("lens") || !gear.isNull("film") || !gear.isNull("roll") || !gear.isNull("location"))) {
                        JSONObject live = lookup(id);
                        if (live == null || live.optBoolean("trashed")) continue;
                        batch.put(present(live));
                        if (batch.length() >= 24) {
                            host.post("batch", json("photos", batch));
                            batch = new JSONArray();
                        }
                    }
                } catch (Exception ignored) { }
            }
            if (batch.length() > 0 && exifGen.get() == gen) {
                host.post("batch", json("photos", batch));
            }
            if (dirty) album.saveGearCache();
        });
    }

    void receive(String action, JSONObject m) {
        try {
            switch (action) {
                case "ready":
                    open();
                    host.post("frameFolders",outputs.status());
                    host.post("nasServers",servers.publicList());
                    host.post("appVersion",context.getPackageManager().getPackageInfo(context.getPackageName(),0).versionName);
                    refreshAlbum();
                    if (!folders.isEmpty()) scan(null,false);
                    break;
                case "nasList":
                    host.post("nasServers",servers.publicList());
                    break;
                case "nasSaveAndBrowse":
                    nasSaveAndBrowse(m);
                    break;
                case "nasBrowse":
                    nasBrowse(m);
                    break;
                case "nasDeleteServer": {
                    String id = m.optString("id");
                    smb.evict(id);
                    servers.delete(id);
                    host.post("nasServers",servers.publicList());
                    break;
                }
                case "nasImport":
                    nasImport(m);
                    break;
                case "refresh":
                    exifGen.incrementAndGet();
                    album.reload(photos);
                    if (folders.isEmpty()) publish(); else scan(null,false);
                    enrichAlbumGear();
                    break;
                case "refreshAlbum": refreshAlbum(); break;
                case "frameInfo": {
                    // Resolve missing MediaStore dimensions or a RAW preview only
                    // for the photo currently being framed, never the whole album.
                    JSONObject row = ticket(m,false);
                    if (!row.optBoolean("mediaOnly")) break;
                    album.check(row);
                    JSONObject info = Images.info(docs.resolver,Uri.parse(row.getString("uri")),
                        row.getString("file"),row.optLong("modified"));
                    info.remove("xmpRating");
                    info.remove("xmpTags");
                    host.post("frameInfo",json("id",row.getString("id"),"version",row.getString("version"),"info",info));
                    break;
                }
                case "edit": edit(m); break;
                case "detach":
                    for (JSONObject f : new ArrayList<>(folders.values())) {
                        if (f.getString("path").equals(m.getString("path"))) {
                            db.delete("records","id=?",new String[]{"root:"+f.getString("root")});
                            folders.remove(f.getString("root"));
                            break;
                        }
                    }
                    publish();
                    break;
                case "removeFrames":
                    JSONArray ids = m.getJSONArray("ids");
                    for (int i=0; i<ids.length(); i++) temporary.remove(ids.getString(i));
                    break;
                case "refreshBin": case "recycle": case "restore": case "purge":
                case "undoBatch": case "emptyBin": case "forgetMissing":
                    bin.execute(action,m);
                    break;
            }
        } catch (Exception e) { host.post("error",reason(e)); }
    }

    JSONObject ticket(JSONObject key, boolean trashed) throws Exception {
        JSONObject p = lookup(key.getString("id"));
        if (p == null || trashed != p.optBoolean("trashed") ||
                !p.getString("version").equals(key.getString("version"))) throw new IOException("照片已变化，请刷新图库");
        return p;
    }
    FileInfo live(JSONObject p) throws Exception {
        FileInfo f = docs.stat(Uri.parse(p.getString("uri")));
        if (p.has("pending") || !f.matches(p) || p.has("identity") && !docs.hash(f.uri).equals(p.getString("identity"))) throw new IOException("原文件已变化，请刷新图库");
        return f;
    }
    private void verifySource(JSONObject p) throws Exception {
        if (p.optBoolean("mediaOnly")) album.check(p);
        else if (isRemote(p)) remoteLive(p);
        else live(p);
    }
    private static final int MAX_JPEG_WRITE_BYTES = 64 * 1024 * 1024;

    private void verifyWritableForGear(JSONObject p) throws Exception {
        if (p.optBoolean("mediaOnly")) { album.check(p); return; }
        if (isRemote(p)) { remoteLive(p); return; }
        FileInfo f = live(p);
        if (PhotoMetadata.isJpegName(f.name) && (f.flags & DocumentsContract.Document.FLAG_SUPPORTS_WRITE) == 0) {
            throw new IOException("当前目录或文件不支持直接写入，请检查权限");
        }
    }

    private String remoteSidecarPath(String remotePath, String sidecarName) {
        String norm = RemoteEntry.normalizeRel(remotePath);
        int slash = norm.lastIndexOf('/');
        return (slash >= 0 ? norm.substring(0, slash + 1) : "") + sidecarName;
    }

    private static List<String> tagListOf(JSONArray arr) {
        if (arr == null || arr.length() == 0) return Collections.emptyList();
        List<String> out = new ArrayList<>(arr.length());
        for (int i = 0; i < arr.length(); i++) {
            String t = arr.optString(i, null);
            if (t != null && !t.isEmpty()) out.add(t);
        }
        return out;
    }

    private String writePhotoGearToDisk(JSONObject p, JSONObject next,
                                        boolean hasCamera, String cam,
                                        boolean hasLens, String lens,
                                        boolean hasFilm, String film,
                                        boolean hasStars, int stars,
                                        boolean hasTags, List<String> tags,
                                        boolean hasRoll, String roll) throws Exception {
        String name = p.getString("file");
        boolean isJpeg = PhotoMetadata.isJpegName(name);
        JSONObject info = copy(next.getJSONObject("info"));
        if (isRemote(p)) {
            String kind = p.getString("kind");
            CredentialStore.Server srv = requireServer(p.getString("serverId"));
            String share = p.optString("share");
            String remotePath = p.getString("remotePath");
            if (isJpeg) {
                byte[] original = "smb".equals(kind)
                        ? smb.readBytes(srv, share, remotePath, MAX_JPEG_WRITE_BYTES)
                        : webdav.readBytes(srv, remotePath, MAX_JPEG_WRITE_BYTES);
                byte[] patched = PhotoMetadata.patchJpeg(original, hasCamera, cam, hasLens, lens, hasFilm, film,
                        hasStars, stars, hasTags, tags, hasRoll, roll);
                if ("smb".equals(kind)) smb.writeFileAtomic(srv, share, remotePath, patched);
                else webdav.writeFileAtomic(srv, remotePath, patched);
                RemoteEntry updated = "smb".equals(kind)
                        ? smb.stat(srv, share, remotePath)
                        : webdav.stat(srv, remotePath);
                next.put("bytes", updated.size).put("modified", updated.modifiedMs).put("etag", updated.etag);
                if (hasCamera) {
                    String c = PhotoMetadata.cleanMeta(cam);
                    info.put("camera", c == null ? JSONObject.NULL : c);
                    next.remove("cameraOverride");
                }
                if (hasLens) {
                    String l = PhotoMetadata.cleanMeta(lens);
                    info.put("lens", l == null ? JSONObject.NULL : l);
                    next.remove("lensOverride");
                }
                if (hasFilm) {
                    String f = PhotoMetadata.cleanMeta(film);
                    info.put("film", f == null ? JSONObject.NULL : f);
                    next.remove("filmOverride");
                }
                if (hasRoll) {
                    String r = PhotoMetadata.cleanMeta(roll);
                    info.put("roll", r == null ? JSONObject.NULL : r);
                    next.remove("rollOverride");
                }
                next.put("info", info);
                return "exif";
            } else {
                String sidecarName = PhotoMetadata.defaultSidecarName(name);
                String sidecarRel = remoteSidecarPath(remotePath, sidecarName);
                boolean existed = "smb".equals(kind) ? smb.exists(srv, share, sidecarRel) : webdav.exists(srv, sidecarRel);
                if (!existed) {
                    String altRel = remoteSidecarPath(remotePath, name + ".xmp");
                    if ("smb".equals(kind) ? smb.exists(srv, share, altRel) : webdav.exists(srv, altRel)) {
                        sidecarRel = altRel;
                        existed = true;
                    }
                }
                byte[] existing = existed ? ("smb".equals(kind)
                        ? smb.readBytes(srv, share, sidecarRel, PhotoMetadata.MAX_XMP_BYTES)
                        : webdav.readBytes(srv, sidecarRel, PhotoMetadata.MAX_XMP_BYTES)) : null;
                String embCam = null, embLens = null;
                if ((hasCamera && (cam == null || cam.isEmpty())) || (hasLens && (lens == null || lens.isEmpty()))) {
                    try {
                        JSONObject rawInfo = Images.info(imageSource(p, false), name, p.optLong("modified"));
                        embCam = rawInfo.isNull("camera") ? null : rawInfo.optString("camera", null);
                        embLens = rawInfo.isNull("lens") ? null : rawInfo.optString("lens", null);
                    } catch (Exception ignored) { }
                }
                byte[] merged = PhotoMetadata.mergeXmpData(existing, hasCamera, cam, hasLens, lens, embCam, embLens, true,
                        hasFilm, film, hasStars, stars, hasTags, tags, hasRoll, roll);
                if (merged != null) {
                    if ("smb".equals(kind)) smb.writeFileAtomic(srv, share, sidecarRel, merged);
                    else webdav.writeFileAtomic(srv, sidecarRel, merged);
                    RemoteEntry xst = "smb".equals(kind) ? smb.stat(srv, share, sidecarRel) : webdav.stat(srv, sidecarRel);
                    info.put("xmpStamp", xst.size + ":" + xst.modifiedMs + ":" + xst.etag);
                } else {
                    if (existed) {
                        if ("smb".equals(kind)) smb.delete(srv, share, sidecarRel);
                        else webdav.delete(srv, sidecarRel);
                    }
                    info.remove("xmpStamp");
                }
                if (hasCamera) {
                    String c = cam == null ? embCam : PhotoMetadata.cleanMeta(cam);
                    info.put("camera", c == null ? JSONObject.NULL : c);
                    next.remove("cameraOverride");
                }
                if (hasLens) {
                    String l = lens == null ? embLens : PhotoMetadata.cleanMeta(lens);
                    info.put("lens", l == null ? JSONObject.NULL : l);
                    next.remove("lensOverride");
                }
                if (hasFilm) {
                    String f = film == null ? null : PhotoMetadata.cleanMeta(film);
                    info.put("film", f == null ? JSONObject.NULL : f);
                    next.remove("filmOverride");
                }
                if (hasRoll) {
                    String r = roll == null ? null : PhotoMetadata.cleanMeta(roll);
                    info.put("roll", r == null ? JSONObject.NULL : r);
                    next.remove("rollOverride");
                }
                next.put("info", info);
                return "xmp";
            }
        } else {
            Uri uri = Uri.parse(p.getString("uri"));
            if (isJpeg) {
                byte[] original = docs.readBytes(uri, MAX_JPEG_WRITE_BYTES);
                byte[] patched = PhotoMetadata.patchJpeg(original, hasCamera, cam, hasLens, lens, hasFilm, film,
                        hasStars, stars, hasTags, tags, hasRoll, roll);
                docs.writeBytesSafe(uri, patched, original);
                FileInfo updated = docs.stat(uri);
                String hash = updated.date > 0 && updated.size > 0 ? null : docs.hash(uri);
                next.put("bytes", updated.size).put("modified", updated.date);
                if (hash != null) next.put("identity", hash);
                else next.remove("identity");
                if (hasCamera) {
                    String c = PhotoMetadata.cleanMeta(cam);
                    info.put("camera", c == null ? JSONObject.NULL : c);
                    next.remove("cameraOverride");
                }
                if (hasLens) {
                    String l = PhotoMetadata.cleanMeta(lens);
                    info.put("lens", l == null ? JSONObject.NULL : l);
                    next.remove("lensOverride");
                }
                if (hasFilm) {
                    String f = PhotoMetadata.cleanMeta(film);
                    info.put("film", f == null ? JSONObject.NULL : f);
                    next.remove("filmOverride");
                }
                if (hasRoll) {
                    String r = PhotoMetadata.cleanMeta(roll);
                    info.put("roll", r == null ? JSONObject.NULL : r);
                    next.remove("rollOverride");
                }
                next.put("info", info);
                return "exif";
            } else {
                Uri parent = Uri.parse(p.getString("parent"));
                String sidecarName = PhotoMetadata.defaultSidecarName(name);
                FileInfo existingInfo = docs.findChild(parent, sidecarName);
                if (existingInfo == null) existingInfo = docs.findChild(parent, name + ".xmp");
                byte[] existing = existingInfo != null ? docs.readBytes(existingInfo.uri, PhotoMetadata.MAX_XMP_BYTES) : null;
                String embCam = null, embLens = null;
                if ((hasCamera && (cam == null || cam.isEmpty())) || (hasLens && (lens == null || lens.isEmpty()))) {
                    try {
                        JSONObject rawInfo = Images.info(docs.resolver, uri, name, p.optLong("modified"));
                        embCam = rawInfo.isNull("camera") ? null : rawInfo.optString("camera", null);
                        embLens = rawInfo.isNull("lens") ? null : rawInfo.optString("lens", null);
                    } catch (Exception ignored) { }
                }
                byte[] merged = PhotoMetadata.mergeXmpData(existing, hasCamera, cam, hasLens, lens, embCam, embLens, true,
                        hasFilm, film, hasStars, stars, hasTags, tags, hasRoll, roll);
                if (merged != null) {
                    FileInfo xst = docs.createOrUpdateChild(parent,
                            existingInfo != null ? existingInfo.name : sidecarName,
                            "application/rdf+xml", merged);
                    info.put("xmpStamp", xst.size + ":" + xst.date);
                } else {
                    if (existingInfo != null) docs.deleteDocument(existingInfo.uri);
                    info.remove("xmpStamp");
                }
                if (hasCamera) {
                    String c = cam == null ? embCam : PhotoMetadata.cleanMeta(cam);
                    info.put("camera", c == null ? JSONObject.NULL : c);
                    next.remove("cameraOverride");
                }
                if (hasLens) {
                    String l = lens == null ? embLens : PhotoMetadata.cleanMeta(lens);
                    info.put("lens", l == null ? JSONObject.NULL : l);
                    next.remove("lensOverride");
                }
                if (hasFilm) {
                    String f = film == null ? null : PhotoMetadata.cleanMeta(film);
                    info.put("film", f == null ? JSONObject.NULL : f);
                    next.remove("filmOverride");
                }
                if (hasRoll) {
                    String r = roll == null ? null : PhotoMetadata.cleanMeta(roll);
                    info.put("roll", r == null ? JSONObject.NULL : r);
                    next.remove("rollOverride");
                }
                next.put("info", info);
                return "xmp";
            }
        }
    }

    private void edit(JSONObject m) throws Exception {
        JSONArray items = m.has("items") ? m.getJSONArray("items") : new JSONArray().put(m);
        boolean writeFile = m.optBoolean("writeFile", false);
        List<JSONObject> prepared = new ArrayList<>();
        List<JSONObject> inputs = new ArrayList<>();
        JSONObject answer = json("editId",m.getLong("editId"));
        boolean committedAny = false;
        try {
            boolean anyGearWrite = false;
            for (int i=0; i<items.length(); i++) {
                JSONObject input = items.getJSONObject(i);
                JSONObject p = ticket(input,false);
                boolean hasStars = input.has("stars"), hasTags = input.has("tags");
                boolean hasCamera = input.has("camera"), hasLens = input.has("lens"), hasFilm = input.has("film"), hasRoll = input.has("roll");
                if (!hasStars && !hasTags && !hasCamera && !hasLens && !hasFilm && !hasRoll) throw new IOException("没有要保存的更改");
                JSONObject next = copy(p);
                if (hasStars) {
                    Object raw = input.opt("stars");
                    if (!(raw instanceof Number)) throw new IOException("星级无效");
                    int stars = ((Number) raw).intValue();
                    if (stars < 0 || stars > 5) throw new IOException("星级无效");
                    next.put("stars",stars);
                }
                if (hasTags) {
                    Object raw = input.opt("tags");
                    if (!(raw instanceof JSONArray)) throw new IOException("标签格式无效");
                    next.put("tags",cleanTags((JSONArray) raw));
                }
                if (hasCamera) {
                    String cam = cleanGearValue(input.opt("camera"));
                    if (cam == null) next.remove("cameraOverride");
                    else next.put("cameraOverride", cam);
                }
                if (hasLens) {
                    String lens = cleanGearValue(input.opt("lens"));
                    if (lens == null) next.remove("lensOverride");
                    else next.put("lensOverride", lens);
                }
                if (hasFilm) {
                    String film = cleanGearValue(input.opt("film"));
                    if (film == null) next.remove("filmOverride");
                    else next.put("filmOverride", film);
                }
                if (hasRoll) {
                    String roll = cleanGearValue(input.opt("roll"));
                    if (roll == null) next.remove("rollOverride");
                    else next.put("rollOverride", roll);
                }
                if (writeFile && (hasCamera || hasLens || hasFilm || hasRoll || hasStars || hasTags)) {
                    verifyWritableForGear(p);
                    anyGearWrite = true;
                } else {
                    verifySource(p);
                }
                prepared.add(next);
                inputs.add(input);
            }
            if (writeFile && anyGearWrite) {
                int exifCount = 0, xmpCount = 0, skippedCount = 0;
                String skippedReason = null;
                JSONArray updatedRows = new JSONArray();
                for (int i=0; i<prepared.size(); i++) {
                    JSONObject input = inputs.get(i);
                    JSONObject next = prepared.get(i);
                    boolean hasStars = input.has("stars"), hasTags = input.has("tags");
                    boolean hasCamera = input.has("camera"), hasLens = input.has("lens"), hasFilm = input.has("film"), hasRoll = input.has("roll");
                    if (hasCamera || hasLens || hasFilm || hasRoll || hasStars || hasTags) {
                        if (next.optBoolean("mediaOnly")) {
                            skippedCount++;
                            skippedReason = "系统相册原图受安卓权限限制仅保存到图库";
                        } else {
                            String cam = hasCamera ? cleanGearValue(input.opt("camera")) : null;
                            String lens = hasLens ? cleanGearValue(input.opt("lens")) : null;
                            String film = hasFilm ? cleanGearValue(input.opt("film")) : null;
                            String roll = hasRoll ? cleanGearValue(input.opt("roll")) : null;
                            int stars = hasStars ? next.optInt("stars", 0) : 0;
                            List<String> tagList = hasTags ? tagListOf(tagsOf(next)) : Collections.emptyList();
                            String kind = writePhotoGearToDisk(next, next, hasCamera, cam, hasLens, lens, hasFilm, film,
                                    hasStars, stars, hasTags, tagList, hasRoll, roll);
                            if ("exif".equals(kind)) exifCount++;
                            else xmpCount++;
                        }
                    }
                    commit(Collections.singletonList(next));
                    committedAny = true;
                    updatedRows.put(present(next));
                }
                JSONObject fw = json("exif", exifCount, "xmp", xmpCount, "skipped", skippedCount);
                if (skippedReason != null) fw.put("skippedReason", skippedReason);
                if (m.has("items")) answer.put("photos", updatedRows);
                else if (updatedRows.length() == 1) answer.put("photo", updatedRows.getJSONObject(0));
                answer.put("fileWrite", fw);
            } else {
                commit(prepared);
            }
        } catch (Exception e) {
            JSONArray current = new JSONArray();
            for (int i=0; i<items.length(); i++) {
                JSONObject p = lookup(items.getJSONObject(i).getString("id"));
                if (p != null) current.put(present(p));
            }
            answer.put("error",reason(e)).put("photos",current);
            if (committedAny) answer.put("partial", true);
        }
        host.post("editResult",answer);
    }

    private String label(Uri tree) throws Exception {
        FileInfo f = docs.stat(root(tree));
        if (!f.folder || f.name.equalsIgnoreCase(Bin.NAME) ||
                Arrays.asList(DocumentsContract.getDocumentId(f.uri).toLowerCase(Locale.ROOT).split("[:/]")).contains(Bin.NAME))
            throw new IOException("请选择照片目录，不能直接导入回收站");
        String path = "授权目录\\" + f.name;
        for (JSONObject other : folders.values()) {
            if (other.optString("root").equals(tree.toString())) return other.getString("path");
            if (path.equalsIgnoreCase(other.optString("path"))) path += " · " + f.id().substring(0,6);
        }
        return path;
    }
    void chosen(Uri tree) {
        try { host.post("chosen",label(tree)); }
        catch (Exception e) { host.post("error",reason(e)); }
    }

    private static final class Scan {
        int skipped, unsupported, count;
        final JSONArray issues = new JSONArray();
        final List<JSONObject> batch = new ArrayList<>();
        void skip(String label, Exception e) {
            skipped++;
            if (issues.length()<100) issues.put(json("path",label,"reason",reason(e)));
        }
    }
    private void nasSaveAndBrowse(JSONObject m) {
        try {
            CredentialStore.Server existing = servers.get(m.optString("id"));
            CredentialStore.Server parsed = CredentialStore.parseInput(m, existing);
            String share = m.optString("share").trim();
            String path = RemoteEntry.normalizeRel(m.optString("path"));
            JSONObject result = browseServer(parsed, share, path);
            smb.evict(parsed.id);
            servers.save(parsed);
            host.post("nasServers", servers.publicList());
            host.post("nasBrowseResult", result.put("server", parsed.publicJson()));
        } catch (Exception e) {
            host.post("nasBrowseResult", json("error", reason(e)));
        }
    }

    private void nasBrowse(JSONObject m) {
        try {
            CredentialStore.Server s = requireServer(m.getString("serverId"));
            String share = m.optString("share").trim();
            String path = RemoteEntry.normalizeRel(m.optString("path"));
            JSONObject result = browseServer(s, share, path);
            host.post("nasBrowseResult", result.put("server", s.publicJson()));
        } catch (Exception e) {
            host.post("nasBrowseResult", json("error", reason(e)));
        }
    }

    private JSONObject browseServer(CredentialStore.Server s, String share, String path) throws IOException {
        JSONArray dirs = new JSONArray();
        if ("smb".equals(s.protocol)) {
            if (share.isEmpty()) {
                boolean enumFailed = false;
                try {
                    for (String sh : smb.listShares(s)) {
                        dirs.put(json("name", sh, "share", sh, "path", ""));
                    }
                } catch (IOException e) {
                    // Distinguish auth/network failure from IPC$ share-enum restriction.
                    String msg = e.getMessage() == null ? "" : e.getMessage();
                    if (msg.contains("账号") || msg.contains("超时") || msg.contains("无法连接")) throw e;
                    enumFailed = true;
                }
                return json("share", "", "path", "", "dirs", dirs, "canImport", false, "shareEnumFailed", enumFailed);
            }
            List<RemoteEntry> entries = smb.listDir(s, share, path);
            Collections.sort(entries, (a, b) -> a.name.compareToIgnoreCase(b.name));
            for (RemoteEntry e : entries) {
                if (e.folder && !RemoteEntry.skipDirectory(e.name)) {
                    dirs.put(json("name", e.name, "share", share, "path", e.relPath));
                }
            }
            return json("share", share, "path", path, "dirs", dirs, "canImport", true, "shareEnumFailed", false);
        } else {
            List<RemoteEntry> entries = webdav.listDir(s, path);
            Collections.sort(entries, (a, b) -> a.name.compareToIgnoreCase(b.name));
            for (RemoteEntry e : entries) {
                if (e.folder && !RemoteEntry.skipDirectory(e.name)) {
                    dirs.put(json("name", e.name, "share", "", "path", e.relPath));
                }
            }
            return json("share", "", "path", path, "dirs", dirs, "canImport", true, "shareEnumFailed", false);
        }
    }

    private void nasImport(JSONObject m) {
        try {
            CredentialStore.Server s = requireServer(m.getString("serverId"));
            String share = "smb".equals(s.protocol) ? m.optString("share").trim() : "";
            if ("smb".equals(s.protocol) && share.isEmpty()) throw new IOException("请先选择一个共享文件夹");
            String subpath = RemoteEntry.normalizeRel(m.optString("path"));
            for (String seg : subpath.split("/")) {
                if (!seg.isEmpty() && RemoteEntry.skipDirectory(seg)) throw new IOException("不能导入系统或回收目录");
            }
            boolean recursive = m.optBoolean("recursive", true);
            String rootKey = "smb".equals(s.protocol)
                ? "smb://" + s.id + "/" + share + (subpath.isEmpty() ? "" : "/" + subpath)
                : "webdav://" + s.id + (subpath.isEmpty() ? "" : "/" + subpath);
            String displayPath = "smb".equals(s.protocol)
                ? "\\\\" + s.label + "\\" + share + (subpath.isEmpty() ? "" : "\\" + subpath.replace('/', '\\'))
                : s.label + (subpath.isEmpty() ? "" : "\\" + subpath.replace('/', '\\'));
            for (JSONObject other : folders.values()) {
                if (rootKey.equals(other.optString("root"))) { displayPath = other.getString("path"); break; }
                if (displayPath.equalsIgnoreCase(other.optString("path"))) {
                    displayPath += " · " + digest(rootKey.getBytes("UTF-8")).substring(0, 6);
                }
            }
            JSONObject f = json("path", displayPath, "root", rootKey, "recursive", recursive,
                "kind", s.protocol, "serverId", s.id, "share", share, "subpath", subpath);
            write("root:" + rootKey, f);
            folders.put(rootKey, f);
            scanRoots(Collections.singletonList(f), true);
        } catch (Exception e) {
            host.post("error", reason(e));
        }
    }

    void scan(Uri tree, boolean recursive) {
        Collection<JSONObject> targets = folders.values();
        boolean imported = false;
        if (tree != null) {
            try {
                String path = label(tree);
                JSONObject f = json("path",path,"root",tree.toString(),"recursive",recursive);
                write("root:"+tree,f);
                folders.put(tree.toString(),f);
                targets = Collections.singletonList(f);
                imported = true;
            } catch (Exception e) {
                host.post("done",json("cancelled",false,"issues",new JSONArray().put(json("path","图库","reason",reason(e))),"skipped",1,"unsupported",0));
                return;
            }
        }
        scanRoots(new ArrayList<>(targets), imported);
    }

    private void scanRoots(Collection<JSONObject> targets, boolean imported) {
        stopScan = false;
        Scan s = new Scan();
        try {
            for (JSONObject f : targets) {
                if (stopScan) break;
                String path = f.getString("path");
                host.post("scanning",json("folders",roots(),"path",path,"imported",imported));
                String key = f.getString("root");
                String kind = f.optString("kind");
                Set<String> seen = new HashSet<>();
                boolean reachable = true;
                try {
                    if ("smb".equals(kind) || "webdav".equals(kind)) {
                        CredentialStore.Server srv = requireServer(f.getString("serverId"));
                        walkRemote(f, srv, f.optString("share"), f.optString("subpath"), path, s, seen, 0);
                    } else {
                        walk(f,root(Uri.parse(key)),path,s,seen,new HashSet<>(),0);
                    }
                } catch (Exception e) { s.skip(path,e); reachable = false; }
                flush(s);
                if (stopScan) break;
                List<JSONObject> stale = new ArrayList<>();
                for (JSONObject p : photos.values()) {
                    if (!p.has("pending") && !p.optBoolean("trashed") && key.equals(p.optString("root")) && !seen.contains(p.optString("id")))
                        stale.add(copy(p).put("hidden",reachable).put("offline",!reachable));
                }
                commit(stale);
            }
            publish();
            prune();
        } catch (Exception e) { s.skip("图库",e); }
        finally {
            host.post("done",json("cancelled",stopScan,"issues",s.issues,"skipped",s.skipped,"unsupported",s.unsupported));
        }
    }

    private void walkRemote(JSONObject folder, CredentialStore.Server server, String share, String relDir,
                            String displayDir, Scan s, Set<String> seen, int depth) throws Exception {
        if (depth > 64) return;
        String kind = server.protocol;
        List<RemoteEntry> children = "smb".equals(kind)
            ? smb.listDir(server, share, relDir)
            : webdav.listDir(server, relDir);
        Map<String, RemoteEntry> xmpByLower = new HashMap<>();
        for (RemoteEntry e : children) {
            if (!e.folder && e.name.toLowerCase(Locale.ROOT).endsWith(".xmp")) {
                xmpByLower.put(e.name.toLowerCase(Locale.ROOT), e);
            }
        }
        for (RemoteEntry e : children) {
            if (stopScan) return;
            String fullDisplay = displayDir + "\\" + e.name;
            if (e.folder) {
                if (folder.getBoolean("recursive") && !RemoteEntry.skipDirectory(e.name)) {
                    walkRemote(folder, server, share, e.relPath, fullDisplay, s, seen, depth + 1);
                }
                continue;
            }
            if (!Images.supported(e.name)) { s.unsupported++; continue; }
            String id = digest((kind + "\n" + server.id + "\n" + share + "\n" + e.relPath).getBytes("UTF-8"));
            JSONObject before = photos.get(id);
            if (before != null && before.has("pending")) {
                s.skip(fullDisplay, new IOException("上次移动尚未核实，请先刷新回收站")); continue;
            }
            if (before != null && before.optBoolean("trashed")) {
                s.skip(fullDisplay, new IOException("原路径有未恢复的同名回收记录")); continue;
            }
            try {
                RemoteEntry xmpEntry = null;
                String xmpStamp = "";
                if (!PhotoMetadata.isJpegName(e.name) && !xmpByLower.isEmpty()) {
                    xmpEntry = xmpByLower.get((PhotoMetadata.stemOf(e.name) + ".xmp").toLowerCase(Locale.ROOT));
                    if (xmpEntry == null) xmpEntry = xmpByLower.get((e.name + ".xmp").toLowerCase(Locale.ROOT));
                    if (xmpEntry != null) xmpStamp = xmpEntry.size + ":" + xmpEntry.modifiedMs + ":" + xmpEntry.etag;
                }
                boolean same = before != null && !before.optBoolean("mediaOnly")
                    && e.size == before.optLong("bytes")
                    && e.modifiedMs == before.optLong("modified")
                    && e.etag.equals(before.optString("etag"));
                boolean xmpSame = before != null && xmpStamp.equals(before.getJSONObject("info").optString("xmpStamp", ""));
                boolean infoFresh = same && xmpSame && before.getJSONObject("info").optInt("metaVersion", 0) >= Images.META_VERSION;
                if (infoFresh && !before.optBoolean("offline")
                        && fullDisplay.equals(before.optString("path"))
                        && folder.getString("root").equals(before.optString("root"))) {
                    seen.add(id);
                    s.count++;
                    continue;
                }
                Images.ImageSource src = "smb".equals(kind)
                    ? smb.source(server, share, e.relPath)
                    : webdav.source(server, e.relPath);
                JSONObject info = infoFresh
                    ? before.getJSONObject("info") : Images.info(src, e.name, e.modifiedMs);
                Integer xmpRating = null;
                JSONArray xmpTags = null;
                if (!infoFresh) {
                    if (info.has("xmpRating")) xmpRating = info.optInt("xmpRating", 0);
                    info.remove("xmpRating");
                    if (info.has("xmpTags")) xmpTags = info.optJSONArray("xmpTags");
                    info.remove("xmpTags");
                }
                if (!infoFresh && xmpEntry != null) {
                    try {
                        byte[] xmpBytes = "smb".equals(kind)
                            ? smb.readBytes(server, share, xmpEntry.relPath, PhotoMetadata.MAX_XMP_BYTES)
                            : webdav.readBytes(server, xmpEntry.relPath, PhotoMetadata.MAX_XMP_BYTES);
                        PhotoMetadata.XmpGear xg = PhotoMetadata.readXmpData(xmpBytes);
                        if (xg.hasCamera) info.put("camera", xg.camera == null ? JSONObject.NULL : xg.camera);
                        if (xg.hasLens) info.put("lens", xg.lens == null ? JSONObject.NULL : xg.lens);
                        if (xg.hasFilm) info.put("film", xg.film == null ? JSONObject.NULL : xg.film);
                        if (xg.hasRoll) info.put("roll", xg.roll == null ? JSONObject.NULL : xg.roll);
                        if (xg.hasRating) xmpRating = xg.rating;
                        if (xg.hasTags && !xg.tags.isEmpty()) {
                            JSONArray arr = new JSONArray();
                            for (String t : xg.tags) arr.put(t);
                            xmpTags = arr;
                        }
                        info.put("xmpStamp", xmpStamp);
                    } catch (Exception ignored) { }
                } else if (!infoFresh) {
                    info.remove("xmpStamp");
                }
                int stars = xmpRating != null ? xmpRating : (same ? before.optInt("stars") : 0);
                JSONArray tags = xmpTags != null ? xmpTags : (same ? tagsOf(before) : new JSONArray());
                JSONObject p = json(
                    "id", id,
                    "kind", kind,
                    "serverId", server.id,
                    "share", share,
                    "remotePath", e.relPath,
                    "root", folder.getString("root"),
                    "rootSubpath", folder.optString("subpath"),
                    "path", fullDisplay,
                    "directory", displayDir,
                    "file", e.name,
                    "bytes", e.size,
                    "modified", e.modifiedMs,
                    "etag", e.etag,
                    "info", info,
                    "version", same ? before.getString("version") : token(),
                    "stars", stars,
                    "tags", tags
                );
                if (same) copyGearOverrides(before, p);
                seen.add(id);
                s.batch.add(p);
                if (s.batch.size() >= 24 || (s.count == 0 && s.batch.size() >= 8)) flush(s);
            } catch (Exception ex) { s.skip(fullDisplay, ex); }
        }
    }
    private void walk(JSONObject folder, Uri parent, String path, Scan s, Set<String> seen, Set<Uri> visited, int depth) throws Exception {
        if (!visited.add(parent) || depth > 64) return;
        List<FileInfo> list = docs.children(parent);
        Map<String, FileInfo> xmpByLower = new HashMap<>();
        for (FileInfo f : list) {
            if (!f.folder && f.name.toLowerCase(Locale.ROOT).endsWith(".xmp")) {
                xmpByLower.put(f.name.toLowerCase(Locale.ROOT), f);
            }
        }
        for (FileInfo f : list) {
            if (stopScan) return;
            String full = path + "\\" + f.name;
            if (f.folder) {
                if (folder.getBoolean("recursive") && !f.name.equalsIgnoreCase(Bin.NAME) &&
                        !f.name.equalsIgnoreCase("@eaDir") && !f.name.equalsIgnoreCase("#recycle"))
                    walk(folder,f.uri,full,s,seen,visited,depth+1);
                continue;
            }
            if (!Images.supported(f.name)) { s.unsupported++; continue; }
            String id = f.id();
            JSONObject before = photos.get(id);
            if (before == null) before = album.get(id);
            if (before != null && before.has("pending")) {
                s.skip(full,new IOException("上次移动尚未核实，请先刷新回收站")); continue;
            }
            if (before != null && before.optBoolean("trashed")) {
                s.skip(full,new IOException("原路径有未恢复的同名回收记录")); continue;
            }
            try {
                FileInfo xmpFile = null;
                String xmpStamp = "";
                if (!PhotoMetadata.isJpegName(f.name) && !xmpByLower.isEmpty()) {
                    xmpFile = xmpByLower.get((PhotoMetadata.stemOf(f.name) + ".xmp").toLowerCase(Locale.ROOT));
                    if (xmpFile == null) xmpFile = xmpByLower.get((f.name + ".xmp").toLowerCase(Locale.ROOT));
                    if (xmpFile != null) xmpStamp = xmpFile.size + ":" + xmpFile.date;
                }
                // For providers without timestamps, use content identity instead of
                // silently dropping ratings or reusing a stale thumbnail on each scan.
                String hash = f.date > 0 && f.size > 0 ? null : docs.hash(f.uri);
                boolean same = before != null && !before.optBoolean("mediaOnly") && f.matches(before) && (hash == null || hash.equals(before.optString("identity")));
                boolean xmpSame = before != null && xmpStamp.equals(before.getJSONObject("info").optString("xmpStamp", ""));
                boolean infoFresh = same && xmpSame && before.getJSONObject("info").optInt("metaVersion", 0) >= Images.META_VERSION;
                if (infoFresh && !before.optBoolean("offline")
                        && full.equals(before.optString("path"))
                        && folder.getString("root").equals(before.optString("root"))) {
                    seen.add(id);
                    s.count++;
                    continue;
                }
                JSONObject info = infoFresh
                    ? before.getJSONObject("info") : Images.info(docs.resolver,f.uri,f.name,f.date);
                Integer xmpRating = null;
                JSONArray xmpTags = null;
                if (!infoFresh) {
                    if (info.has("xmpRating")) xmpRating = info.optInt("xmpRating", 0);
                    info.remove("xmpRating");
                    if (info.has("xmpTags")) xmpTags = info.optJSONArray("xmpTags");
                    info.remove("xmpTags");
                }
                if (!infoFresh && xmpFile != null) {
                    try {
                        byte[] xmpBytes = docs.readBytes(xmpFile.uri, PhotoMetadata.MAX_XMP_BYTES);
                        PhotoMetadata.XmpGear xg = PhotoMetadata.readXmpData(xmpBytes);
                        if (xg.hasCamera) info.put("camera", xg.camera == null ? JSONObject.NULL : xg.camera);
                        if (xg.hasLens) info.put("lens", xg.lens == null ? JSONObject.NULL : xg.lens);
                        if (xg.hasFilm) info.put("film", xg.film == null ? JSONObject.NULL : xg.film);
                        if (xg.hasRoll) info.put("roll", xg.roll == null ? JSONObject.NULL : xg.roll);
                        if (xg.hasRating) xmpRating = xg.rating;
                        if (xg.hasTags && !xg.tags.isEmpty()) {
                            JSONArray arr = new JSONArray();
                            for (String t : xg.tags) arr.put(t);
                            xmpTags = arr;
                        }
                        info.put("xmpStamp", xmpStamp);
                    } catch (Exception ignored) { }
                } else if (!infoFresh) {
                    info.remove("xmpStamp");
                }
                int stars = xmpRating != null ? xmpRating : (same ? before.optInt("stars") : 0);
                JSONArray tags = xmpTags != null ? xmpTags : (same ? tagsOf(before) : new JSONArray());
                JSONObject p = json("id",id,"uri",f.uri.toString(),"parent",parent.toString(),"root",folder.getString("root"),
                    "path",full,"directory",path,"file",f.name,"bytes",f.size,"modified",f.date,"identity",hash,"info",info,
                    "version",same ? before.getString("version") : token(),"stars",stars,
                    "tags",tags);
                if (same) copyGearOverrides(before, p);
                // MediaStore timestamps are in seconds, document timestamps are in ms.
                if (before != null && before.optBoolean("mediaOnly") && SystemAlbum.sameFile(before,p)) {
                    p.put("version",before.getString("version"));
                    if (xmpRating == null && before.optInt("stars") > 0) p.put("stars",before.optInt("stars"));
                    if (xmpTags == null && tagsOf(before).length() > 0) p.put("tags",tagsOf(before));
                    copyGearOverrides(before, p);
                }
                seen.add(id);
                s.batch.add(p);
                if (s.batch.size() >= 48 || s.count == 0 && s.batch.size() >= 8) flush(s);
            } catch (Exception e) { s.skip(full,e); }
        }
    }
    private void flush(Scan s) throws Exception {
        if (s.batch.isEmpty()) return;
        commit(s.batch);
        JSONArray rows = new JSONArray();
        for (JSONObject p : s.batch) rows.put(present(p));
        s.count += s.batch.size();
        s.batch.clear();
        host.post("batch",json("photos",rows,"count",s.count,"skipped",s.skipped,"unsupported",s.unsupported));
    }

    InputStream preview(String id, String version, boolean large) throws Exception {
        JSONObject p = temporary.get(id);
        boolean temp = p != null;
        if (!temp) p = lookup(id);
        if (p == null || !p.getString("version").equals(version)) throw new FileNotFoundException();
        if (p.optBoolean("mediaOnly")) album.check(p);
        File file = new File(cache,p.getString("version"));
        if (!large && !temp && file.isFile()) {
            file.setLastModified(System.currentTimeMillis());
            return new FileInputStream(file);
        }
        Images.ImageSource src = imageSource(p, p.optBoolean("trashed"));
        byte[] bytes = Images.preview(src,p.getString("file"),large ? 2560 : 512);
        if (!large && !temp) {
            try {
                File tmp = File.createTempFile("thumb",null,cache);
                try (OutputStream out = new FileOutputStream(tmp)) { out.write(bytes); }
                if (!tmp.renameTo(file)) tmp.delete();
            } catch (IOException ignored) { }
        }
        return new ByteArrayInputStream(bytes);
    }
    private void prune() {
        File[] files = cache.listFiles();
        if (files == null) return;
        long bytes = 0;
        for (File f : files) bytes += f.length();
        if (bytes < 256L * 1024 * 1024) return;
        Arrays.sort(files, Comparator.comparingLong(File::lastModified));
        for (File f : files) {
            if (bytes < 224L * 1024 * 1024) break;
            long size = f.length();
            if (f.delete()) bytes -= size;
        }
    }

    void addFrames(Set<Uri> files) {
        stopFrames = false;
        JSONArray added = new JSONArray(), issues = new JSONArray();
        int n=0;
        for (Uri uri : files) {
            if (stopFrames) break;
            String name = "文件 " + (n+1);
            try {
                if (!"content".equals(uri.getScheme())) throw new IOException("文件来源不可用");
                try (Cursor c = docs.resolver.query(uri,new String[]{OpenableColumns.DISPLAY_NAME},null,null,null)) {
                    if (c != null && c.moveToFirst()) name = c.getString(0);
                }
                if (!Images.supported(name)) throw new IOException("不支持此文件格式");
                String id = "frame-"+token();
                String key = digest(uri.toString().getBytes("UTF-8")).substring(0,12);
                JSONObject p = json("id",id,"uri",uri.toString(),"file",name,"path","临时图片\\"+key+"\\"+name,
                    "version",token(),"info",Images.info(docs.resolver,uri,name,0),"stars",0);
                temporary.put(id,p);
                added.put(show(p));
            } catch (Exception e) { issues.put(json("path",name,"reason",reason(e))); }
            host.post("frameProgress",json("current",++n,"total",files.size()));
        }
        host.post("frameResult",json("added",added,"issues",issues,"cancelled",stopFrames));
    }
    void configureOutput(JSONObject job, Uri tree) {
        try {
            outputs.configure(job.getString("mode"),tree);
            host.post("frameFolders",outputs.status());
            host.post("frameResult",json("dismissed",true));
        } catch (Exception e) {
            String problem=e instanceof SecurityException?"无法保留此目录的读写授权，请选择其他文件夹":reason(e);
            host.post("frameResult",json("issues",new JSONArray().put(json("reason",problem))));
        }
    }
    void export(Uri tree, JSONObject job) {
        stopFrames = false;
        JSONArray saved = new JSONArray(), issues = new JSONArray();
        String path = "";
        boolean folderError=true;
        try {
            Uri directory = root(tree);
            path = outputs.inspect(tree);
            JSONArray items = job.getJSONArray("items");
            JSONObject options = job.getJSONObject("options");
            boolean png = "png".equals(options.getString("format"));
            boolean isFilm = "film".equals(options.optString("frameMode", "classic"));
            String fileTag = isFilm ? "-胶片" : "-相框";
            Set<String> names = new HashSet<>();
            for (FileInfo f: docs.children(directory)) names.add(f.name.toLowerCase(Locale.ROOT));
            folderError=false;
            for (int i=0; i<items.length() && !stopFrames; i++) {
                String name = "图片 "+(i+1);
                Uri result = null;
                try {
                    JSONObject key = items.getJSONObject(i);
                    JSONObject p = temporary.get(key.getString("id"));
                    if (p == null) { p = ticket(key,false); verifySource(p); }
                    if (!key.getString("version").equals(p.getString("version"))) throw new IOException("请重新选择图片");
                    name = p.getString("file");
                    String stem = name.replaceFirst("\\.[^.]*$","").replaceAll("[/\\\\]","_")+fileTag;
                    String file;
                    int number = 1;
                    do {
                        file = stem + (number==1 ? "" : " ("+number+")") + (png?".png":".jpg");
                        number++;
                    } while (!names.add(file.toLowerCase(Locale.ROOT)));
                    folderError=saved.length()==0;
                    result = DocumentsContract.createDocument(docs.resolver,directory,png?"image/png":"image/jpeg",file);
                    if (result == null) throw new IOException("无法创建文件，请检查目录权限");
                    try (OutputStream out = docs.resolver.openOutputStream(result,"w")) {
                        if (out == null) throw new IOException("无法写入文件");
                        folderError=false;
                        JSONObject exportMeta = copy(present(p).optJSONObject("info"));
                        if (exportMeta != null) {
                            exportMeta.put("stars", p.optInt("stars", 0));
                            exportMeta.put("tags", tagsOf(p));
                        }
                        Images.export(imageSource(p, false),name,options,out,exportMeta,i);
                    }
                    saved.put(path+"\\"+file);
                } catch (Exception | OutOfMemoryError e) {
                    if (result != null) try { DocumentsContract.deleteDocument(docs.resolver,result); } catch (Exception ignored) {}
                    issues.put(json("path",name,"reason",e instanceof Exception?reason((Exception)e):"内存不足，请降低导出尺寸"));
                    if (folderError) break;
                }
                host.post("frameProgress",json("current",i+1,"total",items.length()));
            }
        } catch (Exception e) { issues.put(json("path",path,"reason",reason(e))); }
        String warning=null;
        if (saved.length()>0) {
            try { outputs.remember("last",tree,path); }
            catch (SecurityException e) { warning="本次已导出，系统未允许保留此文件夹的授权。"; }
            host.post("frameFolders",outputs.status());
        }
        host.post("frameResult",json("saved",saved,"directory",path,"issues",issues,"cancelled",stopFrames,
            "folderError",folderError,"warning",warning));
    }

    void exportContactSheet(Uri tree, JSONObject job) {
        stopFrames = false;
        JSONArray saved = new JSONArray(), issues = new JSONArray();
        String path = "";
        boolean folderError = true;
        Uri result = null;
        try {
            Uri directory = root(tree);
            path = outputs.inspect(tree);
            JSONArray items = job.getJSONArray("items");
            JSONObject options = job.getJSONObject("options");
            boolean png = "png".equals(options.optString("format", "jpg"));
            Set<String> names = new HashSet<>();
            for (FileInfo f : docs.children(directory)) names.add(f.name.toLowerCase(Locale.ROOT));
            folderError = false;

            List<JSONObject> resolved = new ArrayList<>();
            List<ContactSheet.EntryMeta> metas = new ArrayList<>();
            for (int i = 0; i < items.length(); i++) {
                JSONObject key = items.getJSONObject(i);
                try {
                    JSONObject p = temporary.get(key.getString("id"));
                    if (p == null) { p = ticket(key, false); verifySource(p); }
                    if (!key.getString("version").equals(p.getString("version"))) throw new IOException("原图已变化");
                    JSONObject shownInfo = present(p).optJSONObject("info");
                    int w = shownInfo != null ? shownInfo.optInt("width", 0) : 0;
                    int h = shownInfo != null ? shownInfo.optInt("height", 0) : 0;
                    String cam = shownInfo != null && !shownInfo.isNull("camera") ? shownInfo.optString("camera", null) : null;
                    String film = shownInfo != null && !shownInfo.isNull("film") ? shownInfo.optString("film", null) : null;
                    resolved.add(p);
                    metas.add(new ContactSheet.EntryMeta(w, h, cam, film));
                } catch (Exception e) {
                    issues.put(json("path", "第 " + (i + 1) + " 张", "reason", reason(e)));
                }
            }
            if (resolved.isEmpty()) {
                if (issues.length() == 0) issues.put(json("path", path, "reason", "没有可导出的有效照片"));
            } else {
                String rawTitle = ContactSheet.optText(options, "title", "");
                String safeTitle = rawTitle.replaceAll("[/\\\\:*?\"<>|\\p{Cc}]", "_").trim();
                if (safeTitle.isEmpty()) safeTitle = "胶片全览";
                if (safeTitle.length() > 120) safeTitle = safeTitle.substring(0, 120);
                String stem = safeTitle + "-全览图";
                String file;
                int number = 1;
                do {
                    file = stem + (number == 1 ? "" : " (" + number + ")") + (png ? ".png" : ".jpg");
                    number++;
                } while (!names.add(file.toLowerCase(Locale.ROOT)));
                folderError = true;
                result = DocumentsContract.createDocument(docs.resolver, directory, png ? "image/png" : "image/jpeg", file);
                if (result == null) throw new IOException("无法创建文件，请检查目录权限");
                try (OutputStream out = docs.resolver.openOutputStream(result, "w")) {
                    if (out == null) throw new IOException("无法写入文件");
                    folderError = false;
                    ContactSheet.export(metas, options, new ContactSheet.SourceLoader() {
                        @Override public Bitmap decodeTile(int index, int maxEdge) throws Exception {
                            JSONObject p = resolved.get(index);
                            return Images.decode(imageSource(p, false), p.getString("file"), maxEdge, false);
                        }
                        @Override public boolean cancelled() { return stopFrames; }
                        @Override public void progress(int current, int total) {
                            host.post("frameProgress", json("current", current, "total", total));
                        }
                    }, out);
                }
                saved.put(path + "\\" + file);
            }
        } catch (Exception | OutOfMemoryError e) {
            if (result != null) try { DocumentsContract.deleteDocument(docs.resolver, result); } catch (Exception ignored) {}
            if (!stopFrames) {
                issues.put(json("path", path, "reason", e instanceof Exception ? reason((Exception) e) : "内存不足，请降低输出宽度"));
            }
        }
        String warning = null;
        if (saved.length() > 0) {
            try { outputs.remember("last", tree, path); }
            catch (SecurityException e) { warning = "本次已导出，系统未允许保留此文件夹的授权。"; }
            host.post("frameFolders", outputs.status());
        }
        host.post("frameResult", json("saved", saved, "directory", path, "issues", issues, "cancelled", stopFrames,
            "folderError", folderError, "warning", warning));
    }

    static final class StagedBatch {
        final List<Uri> uris = new ArrayList<>();
        final List<String> names = new ArrayList<>();
        final JSONArray issues = new JSONArray();
        boolean cancelled;
    }

    StagedBatch stageForEditor(JSONArray items) {
        stopEditor = false;
        StagedBatch batch = new StagedBatch();
        Set<String> keepTokens = new HashSet<>();
        Set<String> seenIds = new HashSet<>();
        int total = items == null ? 0 : items.length();
        for (int i = 0; i < total; i++) {
            if (stopEditor) { batch.cancelled = true; break; }
            String label = "照片 " + (i + 1);
            try {
                JSONObject key = items.getJSONObject(i);
                String id = key.getString("id");
                if (!seenIds.add(id)) continue;
                JSONObject p = lookup(id);
                if (p == null || !key.getString("version").equals(p.getString("version"))
                        || p.optBoolean("trashed") || p.has("pending") || p.optBoolean("offline")) {
                    batch.issues.put(json("path", p != null ? p.optString("path", label) : label,
                        "reason", "照片离线、已变化或已移入回收站"));
                    continue;
                }
                label = p.optString("file", label);
                if (p.optBoolean("mediaOnly")) album.check(p);
                boolean remote = isRemote(p);
                String version = p.getString("version");
                String safeToken = ShareProvider.safeToken(version);
                String safeName = ShareProvider.safeFileName(label);
                File dest = ShareProvider.handoffFile(context, safeToken, safeName);
                long expected = p.optLong("bytes");
                boolean hit = dest.isFile() && dest.length() > 0 && (expected <= 0 || dest.length() == expected);
                if (remote || total > 1) {
                    host.post("editorProgress", json("done", i, "total", total, "file", label, "remote", remote && !hit));
                }
                if (hit) {
                    dest.setLastModified(System.currentTimeMillis());
                } else {
                    File tmp = new File(dest.getParentFile(), safeName + ".tmp." + token().substring(0, 6));
                    boolean ok = false;
                    try (InputStream in = imageSource(p, false).open();
                         OutputStream out = new FileOutputStream(tmp)) {
                        byte[] buf = new byte[65536];
                        int n;
                        while ((n = in.read(buf)) >= 0) {
                            if (stopEditor) { batch.cancelled = true; break; }
                            out.write(buf, 0, n);
                        }
                        if (!batch.cancelled) {
                            out.flush();
                            ok = true;
                        }
                    } finally {
                        if (!ok) tmp.delete();
                    }
                    if (batch.cancelled) break;
                    if (dest.exists()) dest.delete();
                    if (!tmp.renameTo(dest)) {
                        tmp.delete();
                        throw new IOException("无法写入临时中转文件");
                    }
                }
                keepTokens.add(safeToken);
                batch.uris.add(ShareProvider.uriFor(safeToken, safeName));
                batch.names.add(safeName);
                if (remote || total > 1) {
                    host.post("editorProgress", json("done", i + 1, "total", total, "file", label, "remote", remote));
                }
            } catch (Exception e) {
                if (stopEditor) { batch.cancelled = true; break; }
                batch.issues.put(json("path", label, "reason", reason(e)));
            }
        }
        ShareProvider.pruneHandoff(context, keepTokens);
        return batch;
    }
}
