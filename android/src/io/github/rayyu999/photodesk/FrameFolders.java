package io.github.rayyu999.photodesk;

import android.content.*;
import android.net.Uri;
import android.provider.DocumentsContract;
import android.provider.DocumentsContract.Document;
import java.io.IOException;
import java.util.*;
import java.util.function.Predicate;
import org.json.JSONObject;

// The page sees labels only. The two directory grants belong to this device.
final class FrameFolders {
    private final SharedPreferences store;
    private final Documents docs;
    private final Predicate<String> inLibrary;
    private static final int RW=Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_WRITE_URI_PERMISSION;

    FrameFolders(Context context, Documents docs, Predicate<String> inLibrary) {
        store=context.getSharedPreferences("frame-folders",Context.MODE_PRIVATE);
        this.docs=docs;
        this.inLibrary=inLibrary;
    }
    private Uri uri(String slot) {
        String value=store.getString(slot,null);
        return value==null ? null : Uri.parse(value);
    }
    Uri current() {
        return store.getBoolean("preferLast",false) || !store.contains("pinned") ? uri("last") : uri("pinned");
    }
    Uri initial() { return store.contains("last") ? uri("last") : uri("pinned"); }
    JSONObject status() {
        return Library.json("pinned",store.getString("pinnedLabel",null),"last",store.getString("lastLabel",null),
            "preferLast",store.getBoolean("preferLast",false));
    }
    String inspect(Uri tree) throws Exception {
        Documents.FileInfo dir=docs.stat(Documents.root(tree));
        String id=DocumentsContract.getTreeDocumentId(tree);
        if (!dir.folder || (dir.flags & Document.FLAG_DIR_SUPPORTS_CREATE)==0 ||
                dir.name.equalsIgnoreCase(Bin.NAME) ||
                Arrays.asList(id.toLowerCase(Locale.ROOT).split("[:/]")).contains(Bin.NAME))
            throw new IOException("请选择能创建文件的普通目录，不能导出到回收站");
        if ("com.android.externalstorage.documents".equals(tree.getAuthority()) && id.contains(":"))
            return id.startsWith("primary:") ? "内部存储/"+id.substring(8) : id.replace(':','/');
        return dir.name;
    }
    private Set<String> owned() { return new HashSet<>(store.getStringSet("owned",Collections.emptySet())); }
    private void save(SharedPreferences.Editor change, Set<String> owned, String pinned, String last) {
        Set<String> release=new HashSet<>(owned);
        release.remove(pinned);
        release.remove(last);
        owned.removeAll(release);
        change.putStringSet("owned",owned).apply();
        for (String old:release) {
            // Never drop a grant also used by an imported tree or recycle receipt.
            if (inLibrary.test(old)) continue;
            try { docs.resolver.releasePersistableUriPermission(Uri.parse(old),RW); }
            catch (SecurityException ignored) { /* already revoked */ }
        }
    }
    void remember(String slot, Uri tree, String label) {
        String key=tree.toString();
        Set<String> owned=owned();
        int granted=0;
        for (UriPermission grant:docs.resolver.getPersistedUriPermissions())
            if (tree.equals(grant.getUri())) {
                if (grant.isReadPermission()) granted|=Intent.FLAG_GRANT_READ_URI_PERMISSION;
                if (grant.isWritePermission()) granted|=Intent.FLAG_GRANT_WRITE_URI_PERMISSION;
            }
        if (granted!=RW) {
            docs.resolver.takePersistableUriPermission(tree,RW);
            if (granted==0) owned.add(key);
        }
        SharedPreferences.Editor change=store.edit().putString(slot,key).putString(slot+"Label",label);
        boolean pin=slot.equals("pinned");
        if (pin) change.putBoolean("preferLast",false);
        save(change,owned,pin?key:store.getString("pinned",null),pin?store.getString("last",null):key);
    }
    void configure(String mode, Uri tree) throws Exception {
        switch (mode) {
            case "pick": remember("pinned",tree,inspect(tree)); break;
            case "pinned":
                if (!store.contains("pinned")) throw new IOException("请先选择默认目录");
                store.edit().putBoolean("preferLast",false).apply();
                break;
            case "last": store.edit().putBoolean("preferLast",true).apply(); break;
            case "clear": save(store.edit().clear(),owned(),null,null); break;
            default: throw new IOException("请重新选择导出位置");
        }
    }
}
