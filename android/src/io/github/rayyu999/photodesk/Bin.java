package io.github.rayyu999.photodesk;

import android.net.Uri;
import android.provider.DocumentsContract;
import android.provider.DocumentsContract.Document;
import java.io.IOException;
import java.time.Instant;
import java.util.*;
import org.json.*;

import static io.github.rayyu999.photodesk.Documents.*;
import static io.github.rayyu999.photodesk.Library.*;

// Only a provider-supported move is reversible. Never approximate a move by
// copying and then deleting the original. Persist intent before crossing SAF.
final class Bin {
    static final String NAME = ".photodesk-trash";
    private final Library library;
    private final Documents docs;
    private final Set<String> batches = new HashSet<>();

    Bin(Library library) {
        this.library = library;
        docs = library.docs;
    }
    private FileInfo find(Uri dir, String name) throws Exception {
        FileInfo found = null;
        for (FileInfo f : docs.children(dir)) {
            if (!name.equalsIgnoreCase(f.name)) continue;
            if (found != null) throw new IOException("存在同名文件");
            found = f;
        }
        return found;
    }
    private FileInfo checked(JSONObject p) throws Exception {
        FileInfo f = find(Uri.parse(p.getString("trashDir")), p.getString("file"));
        if (f == null || !f.uri.toString().equals(p.getString("trashUri")) || !f.matches(p) ||
                !docs.hash(f.uri).equals(p.getString("checksum"))) throw new IOException("回收文件缺失或内容已变化");
        return f;
    }
    private void moved(JSONObject pending, FileInfo target, boolean trash) throws Exception {
        JSONObject p = copy(pending);
        p.remove("pending");
        p.put("trashed",trash).put("offline",false).put("modified",target.date).put("binStatus","ok");
        if (trash) {
            p.put("trashUri",target.uri.toString());
        } else {
            p.put("uri",target.uri.toString());
            for (String field : new String[]{"trashUri","trashDir","trashPath","trashBatch","trashAt","checksum","binStatus"})
                p.remove(field);
        }
        library.save(p);
    }
    private void reconcile(JSONObject p) throws Exception {
        // Do not repeat a move after process death, even on an ambiguous response.
        boolean into = "in".equals(p.getString("pending"));
        String name = p.getString("file");
        FileInfo old = find(Uri.parse(p.getString("parent")),name);
        FileInfo bin = find(Uri.parse(p.getString("trashDir")),name);
        if ((old == null) == (bin == null)) throw new IOException("移动结果不确定，请核对两个目录");
        FileInfo found = old != null ? old : bin;
        if (found.folder || !found.name.equals(name) || !docs.hash(found.uri).equals(p.getString("checksum")))
            throw new IOException("移动后的文件无法核实");
        moved(p,found,bin!=null);
        if (into != (bin!=null)) throw new IOException("存储服务未移动文件");
    }
    void recover() {
        for (JSONObject p : new ArrayList<>(library.photos.values())) {
            if (!p.has("pending")) continue;
            try { reconcile(p); }
            catch (Exception e) {
                if (library.photos.get(p.optString("id")) == p)
                    library.host.post("message","有未完成的移动，请核对原位置和回收目录。");
            }
        }
    }
    private void move(JSONObject p, boolean into, String batch) throws Exception {
        FileInfo f = into ? library.live(p) : checked(p);
        if ((f.flags & Document.FLAG_SUPPORTS_MOVE) == 0) throw new IOException("此存储位置不支持安全移动，原文件已保留");
        Uri parent = Uri.parse(p.getString("parent"));
        JSONObject pending = copy(p);
        Uri dir;
        if (into) {
            if (f.date <= 0 || f.size <= 0) throw new IOException("无法核对文件版本，原文件已保留");
            String hash = docs.hash(f.uri);
            library.live(p);
            Uri trash = docs.directory(root(Uri.parse(p.getString("root"))), NAME, true);
            String sub = batch.substring(0,8)+"-"+p.getString("id").substring(0,12);
            dir = docs.directory(trash,sub,false);
            pending.put("trashDir",dir.toString()).put("checksum",hash).put("trashBatch",batch)
                .put("trashAt",Instant.now().toString()).put("trashPath",NAME+"\\"+sub+"\\"+f.name);
        } else {
            dir = Uri.parse(p.getString("trashDir"));
            if (find(parent,f.name) != null) throw new IOException("原位置已有同名文件，未覆盖");
        }
        pending.put("pending",into?"in":"out");
        library.save(pending);
        try {
            DocumentsContract.moveDocument(docs.resolver,f.uri,into?parent:dir,into?dir:parent);
        } finally {
            reconcile(pending);
        }
    }
    private String state(JSONObject p) {
        try {
            if (p.has("pending")) return "unverified";
            FileInfo f = find(Uri.parse(p.getString("trashDir")),p.getString("file"));
            return f == null ? "missing" : f.uri.toString().equals(p.getString("trashUri")) && f.matches(p) ? "ok" : "changed";
        } catch (Exception e) { return "offline"; }
    }
    private void refresh() throws Exception {
        recover();
        for (JSONObject p : new ArrayList<>(library.photos.values())) {
            if (p.optBoolean("trashed")) library.save(copy(p).put("binStatus",state(p)));
        }
    }
    void execute(String action, JSONObject message) throws Exception {
        JSONArray issues = new JSONArray();
        JSONArray items = new JSONArray();
        String batch = token();
        Set<String> keep = new HashSet<>();
        if ("refreshBin".equals(action)) refresh();
        else if ("undoBatch".equals(action)) {
            String token = message.getString("token");
            if (!batches.remove(token)) throw new IOException("本次撤销已失效");
            for (JSONObject p : library.photos.values()) if (token.equals(p.optString("trashBatch"))) items.put(show(p));
        } else if (message.has("items")) {
            items = message.getJSONArray("items");
            JSONArray skip = message.optJSONArray("keep");
            if (skip != null) for (int i=0;i<skip.length();i++) keep.add(skip.getString(i));
        } else items.put(message.getJSONObject("item"));
        int count = 0;
        for (int i=0; i<items.length(); i++) {
            String label = "照片 "+(i+1);
            try {
                JSONObject p = library.ticket(items.getJSONObject(i),!"recycle".equals(action));
                label = p.getString("path");
                if (p.optBoolean("cloud")) throw new IOException("网盘照片只读，不能移入回收站");
                if (p.optBoolean("mediaOnly")) throw new IOException("请先导入照片所在目录以授权移动文件");
                if (p.has("pending") || keep.contains(p.getString("id"))) throw new IOException("无法核对，已跳过");
                switch (action) {
                    case "recycle": move(p,true,batch); break;
                    case "restore": case "undoBatch": move(p,false,null); break;
                    case "forgetMissing":
                        if (!"missing".equals(state(p))) throw new IOException("请重新核对记录");
                        library.remove(p); break;
                    case "purge": case "emptyBin":
                        FileInfo f = checked(p);
                        if (!DocumentsContract.deleteDocument(docs.resolver,f.uri)) throw new IOException("存储服务未删除文件");
                        library.remove(p); break;
                    default: throw new IOException("操作无效");
                }
                count++;
            } catch (Exception e) { issues.put(json("path",label,"reason",reason(e))); }
        }
        if (issues.length()>0) refresh();
        if (count>0 && ("restore".equals(action) || "undoBatch".equals(action))) library.refreshAlbum();
        else library.publish();
        boolean undo = count>0 && "recycle".equals(action);
        if (undo) batches.add(batch);
        library.host.post("binResult",json("action",action,"issues",issues,"count",count,"batch",batch,"token",undo?batch:null));
    }
}
