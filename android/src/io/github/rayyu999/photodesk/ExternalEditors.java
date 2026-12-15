package io.github.rayyu999.photodesk;

import android.content.*;
import android.content.pm.*;
import android.net.Uri;
import java.util.*;
import org.json.*;

// Discovers installed photo editing apps (Lightroom, Xingtu, Snapseed, Meitu, etc.)
// and builds safe read-only share/edit Intents using ShareProvider URIs.
final class ExternalEditors {
    private static final String PREFS = "external_editors";
    private static final String KEY_LAST = "last_editor_id";

    // Priority order for well-known photo editing apps on Android.
    private static final List<String> KNOWN_PACKAGES = Arrays.asList(
        "com.adobe.lrmobile",            // Adobe Lightroom
        "com.xt.retouch",                // 醒图
        "com.xt.retouchoversea",         // Hypic (醒图国际版)
        "com.niksoftware.snapseed",      // Snapseed
        "com.mt.mtxx.mtxx",              // 美图秀秀
        "com.adobe.psmobile",            // Photoshop Express
        "com.vsco.cam",                  // VSCO
        "photo.editor.polarr",           // 泼辣修图 / Polarr
        "com.by.butter.camera",          // 黄油相机
        "com.meitu.wink",                // Wink
        "com.meitu.meiyancamera",        // 美颜相机
        "com.picsart.studio",            // PicsArt
        "com.advasoft.touchretouch",     // TouchRetouch
        "com.photoroom.app",             // PhotoRoom
        "com.lightricks.photoleap",      // Photoleap
        "com.lightricks.facetune",       // Facetune
        "com.lemon.lv",                  // 剪映
        "com.fujifilm.xapp",             // FUJIFILM XApp
        "com.canva.editor",              // Canva
        "com.google.android.apps.photos" // Google Photos
    );

    private static final Set<String> KNOWN_SET = new HashSet<>(KNOWN_PACKAGES);

    static final class AppTarget {
        final String id;
        final String packageName;
        final String name;
        final ComponentName sendComponent;
        final ComponentName multiComponent;
        final ComponentName editComponent;
        final int rank;

        AppTarget(String packageName, String name, ComponentName sendComponent,
                  ComponentName multiComponent, ComponentName editComponent, int rank) {
            this.id = "pkg:" + packageName;
            this.packageName = packageName;
            this.name = name;
            this.sendComponent = sendComponent;
            this.multiComponent = multiComponent;
            this.editComponent = editComponent;
            this.rank = rank;
        }

        boolean supportsMultiple() {
            return multiComponent != null;
        }
    }

    private final Context context;

    ExternalEditors(Context context) {
        this.context = context.getApplicationContext();
    }

    String lastEditorId() {
        return context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getString(KEY_LAST, null);
    }

    void rememberLast(String editorId) {
        if (editorId == null || editorId.isEmpty()) return;
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putString(KEY_LAST, editorId).apply();
    }

    List<AppTarget> discover() {
        PackageManager pm = context.getPackageManager();
        String self = context.getPackageName();

        Map<String, ComponentName> sendMap = queryByAction(pm, Intent.ACTION_SEND, self);
        Map<String, ComponentName> multiMap = queryByAction(pm, Intent.ACTION_SEND_MULTIPLE, self);
        Map<String, ComponentName> editMap = queryByAction(pm, Intent.ACTION_EDIT, self);

        Set<String> candidates = new LinkedHashSet<>();
        for (String pkg : KNOWN_PACKAGES) {
            if (sendMap.containsKey(pkg) || multiMap.containsKey(pkg) || editMap.containsKey(pkg)) {
                candidates.add(pkg);
            }
        }
        // Also surface any installed app that explicitly declares image/* EDIT support
        // (such as OEM gallery editors or niche RAW editors).
        for (String pkg : editMap.keySet()) {
            if (!candidates.contains(pkg) && !isExcludedEditPackage(pkg)) {
                candidates.add(pkg);
            }
        }

        List<AppTarget> list = new ArrayList<>();
        for (String pkg : candidates) {
            String label = appLabel(pm, pkg);
            if (label == null || label.isEmpty()) continue;
            int rank = KNOWN_SET.contains(pkg) ? KNOWN_PACKAGES.indexOf(pkg) : 1000;
            list.add(new AppTarget(
                pkg, label, sendMap.get(pkg), multiMap.get(pkg), editMap.get(pkg), rank));
        }

        String last = lastEditorId();
        list.sort((a, b) -> {
            boolean aLast = a.id.equals(last), bLast = b.id.equals(last);
            if (aLast != bLast) return aLast ? -1 : 1;
            if (a.rank != b.rank) return Integer.compare(a.rank, b.rank);
            return a.name.compareToIgnoreCase(b.name);
        });
        return list;
    }

    JSONObject listPayload() {
        List<AppTarget> targets = discover();
        JSONArray editors = new JSONArray();
        for (AppTarget t : targets) {
            editors.put(Library.json(
                "id", t.id,
                "name", t.name,
                "detail", t.supportsMultiple() ? "支持单张与批量" : "仅支持单张",
                "source", "detected",
                "supportsMultiple", t.supportsMultiple(),
                "installed", true
            ));
        }
        return Library.json(
            "platform", "android",
            "lastEditorId", lastEditorId(),
            "editors", editors
        );
    }

    AppTarget find(String editorId) {
        if (editorId == null || !editorId.startsWith("pkg:")) return null;
        for (AppTarget t : discover()) {
            if (t.id.equals(editorId)) return t;
        }
        return null;
    }

    Intent buildIntent(String editorId, List<Uri> uris, List<String> fileNames) {
        if (uris == null || uris.isEmpty()) throw new IllegalArgumentException("没有可发送的照片");
        boolean multiple = uris.size() > 1;
        ClipData clip = buildClipData(uris);

        if ("systemShare".equals(editorId)) {
            Intent intent = new Intent(multiple ? Intent.ACTION_SEND_MULTIPLE : Intent.ACTION_SEND);
            intent.setType("image/*");
            if (multiple) intent.putParcelableArrayListExtra(Intent.EXTRA_STREAM, new ArrayList<>(uris));
            else intent.putExtra(Intent.EXTRA_STREAM, uris.get(0));
            intent.setClipData(clip);
            intent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
            String title = multiple ? "选择修图软件（" + uris.size() + " 张）" : "选择修图软件";
            Intent chooser = Intent.createChooser(intent, title);
            chooser.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
            return chooser;
        }

        AppTarget target = find(editorId);
        if (target == null) throw new IllegalStateException("未找到该修图软件，可能已卸载或未授权可见");

        if (multiple) {
            if (target.multiComponent == null) {
                throw new IllegalStateException(target.name + " 仅支持单张接收，请单选照片或改用支持批量导入的修图软件");
            }
            Intent intent = new Intent(Intent.ACTION_SEND_MULTIPLE);
            intent.setComponent(target.multiComponent);
            intent.setType("image/*");
            intent.putParcelableArrayListExtra(Intent.EXTRA_STREAM, new ArrayList<>(uris));
            intent.setClipData(clip);
            intent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_ACTIVITY_NEW_TASK);
            grantAll(target.packageName, uris);
            return intent;
        }

        Uri single = uris.get(0);
        String mime = fileNames != null && !fileNames.isEmpty()
            ? ShareProvider.mimeTypeFor(fileNames.get(0)) : "image/*";
        Intent intent;
        if (target.sendComponent != null && (KNOWN_SET.contains(target.packageName) || target.editComponent == null)) {
            intent = new Intent(Intent.ACTION_SEND);
            intent.setComponent(target.sendComponent);
            intent.setType("image/*");
            intent.putExtra(Intent.EXTRA_STREAM, single);
        } else if (target.editComponent != null) {
            intent = new Intent(Intent.ACTION_EDIT);
            intent.setComponent(target.editComponent);
            intent.setDataAndType(single, mime);
        } else {
            throw new IllegalStateException(target.name + " 不支持接收单张照片");
        }
        intent.setClipData(clip);
        intent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_ACTIVITY_NEW_TASK);
        grantAll(target.packageName, uris);
        return intent;
    }

    private void grantAll(String packageName, List<Uri> uris) {
        for (Uri uri : uris) {
            context.grantUriPermission(packageName, uri, Intent.FLAG_GRANT_READ_URI_PERMISSION);
        }
    }

    private static ClipData buildClipData(List<Uri> uris) {
        ClipData clip = new ClipData("Photo Desk", new String[]{"image/*"}, new ClipData.Item(uris.get(0)));
        for (int i = 1; i < uris.size(); i++) clip.addItem(new ClipData.Item(uris.get(i)));
        return clip;
    }

    private static Map<String, ComponentName> queryByAction(PackageManager pm, String action, String self) {
        Map<String, ComponentName> result = new LinkedHashMap<>();
        Intent probe = new Intent(action);
        probe.setType("image/*");
        List<ResolveInfo> matches;
        try { matches = pm.queryIntentActivities(probe, PackageManager.MATCH_DEFAULT_ONLY); }
        catch (Exception e) { return result; }
        if (matches == null) return result;
        for (ResolveInfo info : matches) {
            ActivityInfo ai = info.activityInfo;
            if (ai == null || !ai.exported || self.equals(ai.packageName)) continue;
            if (!result.containsKey(ai.packageName)) {
                result.put(ai.packageName, new ComponentName(ai.packageName, ai.name));
            }
        }
        return result;
    }

    private static boolean isExcludedEditPackage(String pkg) {
        String lower = pkg.toLowerCase(Locale.ROOT);
        return lower.contains("wallpaper") || lower.contains("contacts")
            || lower.contains("documentsui") || lower.contains("printspooler")
            || lower.contains("bluetooth") || lower.contains("nfc");
    }

    private static String appLabel(PackageManager pm, String pkg) {
        try {
            ApplicationInfo ai = pm.getApplicationInfo(pkg, 0);
            CharSequence seq = pm.getApplicationLabel(ai);
            return seq == null ? null : seq.toString().trim();
        } catch (Exception e) {
            return null;
        }
    }
}
