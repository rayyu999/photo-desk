package io.github.rayyu999.photodesk;

import android.Manifest;
import android.content.*;
import android.content.pm.PackageManager;
import android.database.Cursor;
import android.net.Uri;
import android.os.Build;
import android.os.Environment;
import android.provider.MediaStore;
import android.provider.MediaStore.Images.Media;
import java.io.*;
import java.text.SimpleDateFormat;
import java.util.*;
import java.util.concurrent.ConcurrentHashMap;
import org.json.JSONArray;
import org.json.JSONObject;

import static io.github.rayyu999.photodesk.Library.*;

// MediaStore membership is always queried under the current grant. Only explicit
// ratings need a database record; listing the phone must not decode every image.
final class SystemAlbum {
    private final Context context;
    private volatile Map<String,JSONObject> rows = new ConcurrentHashMap<>();
    private final Map<String,JSONObject> gearCache = new ConcurrentHashMap<>();
    private final File gearCacheFile;
    private String access = "none";
    private volatile boolean readLocation;
    private static final String[] BASIC = {Media._ID, Media.DISPLAY_NAME, Media.SIZE,
        Media.DATE_MODIFIED, Media.DATE_TAKEN, Media.WIDTH, Media.HEIGHT, Media.ORIENTATION};
    private static final String STORAGE = "com.android.externalstorage.documents";

    SystemAlbum(Context context) {
        this.context = context;
        this.gearCacheFile = new File(context.getCacheDir(), "album-exif.json");
        loadGearCache();
    }

    private void loadGearCache() {
        if (!gearCacheFile.isFile() || gearCacheFile.length() > 8 * 1024 * 1024) return;
        try (FileInputStream in = new FileInputStream(gearCacheFile)) {
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buf = new byte[8192];
            int n;
            while ((n = in.read(buf)) >= 0) out.write(buf, 0, n);
            JSONObject root = new JSONObject(out.toString("UTF-8"));
            Iterator<String> keys = root.keys();
            while (keys.hasNext()) {
                String k = keys.next();
                JSONObject v = root.optJSONObject(k);
                if (v != null) gearCache.put(k, v);
            }
        } catch (Exception ignored) { }
    }

    void saveGearCache() {
        try {
            JSONObject root = new JSONObject();
            for (String id : rows.keySet()) {
                JSONObject v = gearCache.get(id);
                if (v != null) root.put(id, v);
            }
            File tmp = new File(gearCacheFile.getParentFile(), "album-exif.json.tmp");
            try (FileOutputStream out = new FileOutputStream(tmp)) {
                out.write(root.toString().getBytes("UTF-8"));
            }
            if (!tmp.renameTo(gearCacheFile)) {
                gearCacheFile.delete();
                if (!tmp.renameTo(gearCacheFile)) tmp.delete();
            }
        } catch (Exception ignored) { }
    }

    static boolean locationGranted(Context context) {
        return Build.VERSION.SDK_INT < 29 || granted(context, Manifest.permission.ACCESS_MEDIA_LOCATION);
    }
    String locationAccess() {
        if (!canRead(context)) return "album";
        if (readLocation) return "granted";
        return context.getSharedPreferences("album",0).getBoolean("locationBlocked",false) ? "settings" : "ask";
    }
    private boolean gearValid(JSONObject cached, long bytes, long modified) {
        return cached != null && cached.optLong("bytes") == bytes && cached.optLong("modified") == modified
            && cached.optBoolean("readLocation") == readLocation
            && cached.optInt("metaVersion", 0) >= Images.META_VERSION;
    }

    List<JSONObject> pendingGear() {
        List<JSONObject> out = new ArrayList<>();
        for (JSONObject row : rows.values()) {
            String id = row.optString("id");
            if (!gearValid(gearCache.get(id), row.optLong("bytes"), row.optLong("modified"))) {
                out.add(row);
            }
        }
        return out;
    }

    JSONObject readGear(JSONObject row) throws Exception {
        Uri uri = Uri.parse(row.getString("uri"));
        String file = row.getString("file");
        boolean original = readLocation;
        JSONObject gear;
        try {
            Uri source = original && Build.VERSION.SDK_INT >= 29 ? MediaStore.setRequireOriginal(uri) : uri;
            gear = Images.readGear(context.getContentResolver(), source, file);
        } catch (IOException | SecurityException | UnsupportedOperationException e) {
            if (!original || Build.VERSION.SDK_INT < 29) throw e;
            gear = Images.readGear(context.getContentResolver(), uri, file);
            original = false;
        }
        if (!original) gear.remove("location");
        return gear.put("readLocation",original);
    }

    private static void mergeMetadata(JSONObject info, JSONObject entry) throws Exception {
        info.put("camera", entry.opt("camera"));
        info.put("lens", entry.opt("lens"));
        info.put("film", entry.opt("film"));
        info.put("roll", entry.opt("roll"));
        info.put("location", entry.opt("location"));
        info.put("metaVersion", entry.optInt("metaVersion"));
    }

    synchronized JSONObject applyGear(String id, long bytes, long modified, JSONObject gear) {
        try {
            JSONObject row = rows.get(id);
            if (row == null || row.optLong("bytes") != bytes || row.optLong("modified") != modified) return null;
            if (gear.optBoolean("readLocation") && !readLocation) return null;
            JSONObject entry = gear.put("bytes", bytes).put("modified", modified);
            gearCache.put(id, entry);
            JSONObject updated = copy(row);
            mergeMetadata(updated.getJSONObject("info"), entry);
            if (updated.optInt("stars", 0) == 0 && entry.has("xmpRating")) {
                int r = entry.optInt("xmpRating", 0);
                if (r > 0) updated.put("stars", r);
            }
            if (tagsOf(updated).length() == 0 && entry.optJSONArray("xmpTags") != null && entry.optJSONArray("xmpTags").length() > 0) {
                updated.put("tags", entry.optJSONArray("xmpTags"));
            }
            rows.put(id, updated);
            return updated;
        } catch (Exception ignored) { return null; }
    }

    static String[] permissions() {
        if (Build.VERSION.SDK_INT >= 34) return new String[]{Manifest.permission.READ_MEDIA_IMAGES,
            Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED};
        return new String[]{Build.VERSION.SDK_INT >= 33 ? Manifest.permission.READ_MEDIA_IMAGES :
            Manifest.permission.READ_EXTERNAL_STORAGE};
    }
    private static boolean granted(Context context, String name) {
        return context.checkSelfPermission(name) == PackageManager.PERMISSION_GRANTED;
    }
    static boolean canRead(Context context) {
        for (String name : permissions()) if (granted(context,name)) return true;
        return false;
    }
    static boolean blocked(Context context) {
        return !canRead(context) && context.getSharedPreferences("album",0).getBoolean("blocked",false);
    }
    private String permission() {
        if (granted(context,permissions()[0])) return "full";
        if (canRead(context)) return "partial";
        if (blocked(context)) return "settings";
        return context.getSharedPreferences("album",0).getBoolean("asked",false) ? "denied" : "none";
    }
    String access() { return access; }
    JSONObject get(String id) { return rows.get(id); }
    Collection<JSONObject> items() { return rows.values(); }
    void remove(String id) { rows.remove(id); }
    synchronized void sync(JSONObject changed) {
        String id = changed.optString("id");
        JSONObject row = rows.get(id);
        JSONArray tags = tagsOf(changed);
        if (!sameFile(row,changed) || row.optInt("stars")==changed.optInt("stars")
                && row.optString("version").equals(changed.optString("version"))
                && tagsOf(row).toString().equals(tags.toString())
                && Objects.equals(gearOverrideOf(row, "cameraOverride"), gearOverrideOf(changed, "cameraOverride"))
                && Objects.equals(gearOverrideOf(row, "lensOverride"), gearOverrideOf(changed, "lensOverride"))
                && Objects.equals(gearOverrideOf(row, "filmOverride"), gearOverrideOf(changed, "filmOverride"))
                && Objects.equals(gearOverrideOf(row, "rollOverride"), gearOverrideOf(changed, "rollOverride"))) return;
        try {
            JSONObject updated = copy(row).put("stars",changed.optInt("stars")).put("version",changed.getString("version")).put("tags",tags);
            copyGearOverrides(changed, updated);
            rows.put(id, updated);
        } catch (Exception e) { throw new IllegalStateException(e); }
    }

    // The standard external-storage provider identifies files as volume:path.
    // This is a join key only. No synthetic document URI is used for I/O.
    static String id(String volume, String path, Uri uri) throws Exception {
        if (volume == null || path == null) return Documents.digest(uri.toString().getBytes("UTF-8"));
        String disk = "external_primary".equals(volume) ? "primary" : volume.toUpperCase(Locale.ROOT);
        return Documents.digest((STORAGE+"\n"+disk+":"+path).getBytes("UTF-8"));
    }
    static boolean sameFile(JSONObject a, JSONObject b) {
        return a != null && a.optString("file").equals(b.optString("file")) &&
            a.optLong("bytes") == b.optLong("bytes") && a.optLong("modified")/1000 == b.optLong("modified")/1000;
    }
    static boolean excluded(String relative) {
        if (relative == null) return false;
        for (String part : relative.split("/")) {
            if (part.equalsIgnoreCase(Bin.NAME) || part.equalsIgnoreCase("@eaDir") ||
                part.equalsIgnoreCase("#recycle")) return true;
        }
        return false;
    }

    synchronized void reload(Map<String,JSONObject> saved) {
        String grant = permission();
        readLocation = canRead(context) && locationGranted(context);
        if (!readLocation) gearCache.values().removeIf(v -> v.optBoolean("readLocation"));
        Map<String,JSONObject> next = new ConcurrentHashMap<>();
        if ("full".equals(grant) || "partial".equals(grant)) {
            try {
                query(next,saved);
                if (!grant.equals(permission())) { next.clear(); grant = permission(); }
            } catch (Exception e) {
                next.clear();
                grant = canRead(context) ? "error" : permission();
            }
        }
        rows = next;
        access = grant;
    }
    private void query(Map<String,JSONObject> next, Map<String,JSONObject> saved) throws Exception {
        boolean modern = Build.VERSION.SDK_INT >= 29;
        ArrayList<String> projection = new ArrayList<>(Arrays.asList(BASIC));
        if (modern) { projection.add(Media.VOLUME_NAME); projection.add(Media.RELATIVE_PATH); }
        else projection.add(Media.DATA);
        String where = modern ? Media.IS_PENDING+"=0" : null;
        if (Build.VERSION.SDK_INT >= 30) where += " AND "+Media.IS_TRASHED+"=0";
        SimpleDateFormat date = new SimpleDateFormat("yyyy.MM.dd HH:mm:ss",Locale.US);
        try (Cursor c = context.getContentResolver().query(Media.EXTERNAL_CONTENT_URI,
                projection.toArray(new String[0]),where,null,Media.DATE_TAKEN+" DESC")) {
            if (c == null) throw new IOException("无法读取系统相册");
            while (c.moveToNext()) {
                // Some providers publish a row before indexing the completed file.
                // Its provisional size would invalidate a rating on the next read.
                if (c.getLong(2)<=0) continue;
                String name = c.getString(1);
                if (!Images.supported(name) || name.contains("/") || name.startsWith(".")) continue;
                String volume = modern ? c.getString(8) : null;
                String relative = modern ? c.getString(9) : null;
                if (!modern) {
                    String full = c.getString(8);
                    String prefix = Environment.getExternalStorageDirectory().getPath()+"/";
                    if (full != null && full.startsWith(prefix) && full.endsWith("/"+name)) {
                        volume = "external_primary";
                        relative = full.substring(prefix.length(),full.length()-name.length());
                    } else if (excluded(full)) continue;
                }
                if (excluded(relative)) continue;
                if (relative != null && !relative.isEmpty() && !relative.endsWith("/")) relative += "/";
                Uri collection = modern && volume != null ? Media.getContentUri(volume) : Media.EXTERNAL_CONTENT_URI;
                Uri uri = ContentUris.withAppendedId(collection,c.getLong(0));
                String id = id(volume,relative==null?null:relative+name,uri);
                long modified = c.getLong(3)*1000L, taken = c.getLong(4);
                String dir = "系统相册";
                if (relative != null && relative.length()>1)
                    dir += "\\"+relative.substring(0,relative.length()-1).replace('/','\\');
                boolean swap = c.getInt(7)==90 || c.getInt(7)==270;
                JSONObject info = json("width",c.getInt(swap?6:5),"height",c.getInt(swap?5:6),
                    "date",taken>0 || modified>0 ? date.format(new Date(taken>0?taken:modified)) : "—","fromExif",taken>0);
                JSONObject cachedGear = gearCache.get(id);
                if (gearValid(cachedGear, c.getLong(2), modified)) mergeMetadata(info,cachedGear);
                JSONObject row = json("id",id,"uri",uri.toString(),"file",name,"mediaOnly",true,
                    "path",dir+"\\"+name,"directory",dir,"bytes",c.getLong(2),"modified",modified,"info",info);
                JSONObject prior = saved.get(id);
                if (!sameFile(prior,row)) prior = rows.get(id);
                boolean same = sameFile(prior,row);
                int initStars = same ? prior.optInt("stars") : (gearValid(cachedGear, c.getLong(2), modified) ? cachedGear.optInt("xmpRating", 0) : 0);
                JSONArray initTags = same ? tagsOf(prior) : (gearValid(cachedGear, c.getLong(2), modified) && cachedGear.optJSONArray("xmpTags") != null ? cachedGear.optJSONArray("xmpTags") : new JSONArray());
                row.put("version",same?prior.getString("version"):token()).put("stars",initStars)
                   .put("tags",initTags);
                if (same) copyGearOverrides(prior, row);
                next.put(id,row);
            }
        }
    }

    void check(JSONObject p) throws Exception {
        if (!canRead(context)) throw new IOException("请重新授权系统相册");
        try (Cursor c = context.getContentResolver().query(Uri.parse(p.getString("uri")), BASIC,null,null,null)) {
            if (c == null || !c.moveToFirst() || !p.getString("file").equals(c.getString(1)) ||
                    p.getLong("bytes")!=c.getLong(2) || p.getLong("modified")!=c.getLong(3)*1000L)
                throw new IOException("照片已变化或无法访问，请刷新系统相册");
        }
    }
}
