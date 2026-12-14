package io.github.rayyu999.photodesk;

import android.net.Uri;
import android.util.LruCache;
import java.io.*;
import java.text.SimpleDateFormat;
import java.util.*;
import java.util.concurrent.*;
import java.util.function.Consumer;
import org.json.*;
import static io.github.rayyu999.photodesk.Library.json;

// All catalog/authorization transitions run on Library's serial worker.
// Image readers can only use an existing native snapshot, never a web-supplied URL.
final class BaiduDrive {
    private final Library library;
    private final ExecutorService work, network;
    private final File temp;
    private final Consumer<String> launch;
    private final Set<String> selected=new LinkedHashSet<>();
    private final Map<String,BaiduApi.Photo> originals=new ConcurrentHashMap<>();
    final Map<String,JSONObject> rows=new ConcurrentHashMap<>();
    private final LruCache<String,byte[]> thumbs=new LruCache<String,byte[]>(12*1024*1024) {
        @Override protected int sizeOf(String k, byte[] b) { return b.length; }
    };
    private BaiduApi.Login login;
    private volatile BaiduApi api;
    private BaiduApi.Listing listing;
    private Future<?> task;
    private int generation;

    BaiduDrive(Library library, File temp, ExecutorService work, ExecutorService network, Consumer<String> launch) {
        this.library=library;
        this.temp=new File(temp,"baidu");
        this.work=work;
        this.network=network;
        this.launch=launch;
    }

    private void state(String error, String opened) {
        String status=BaiduConfig.ORIGIN.isEmpty()?"unconfigured":task!=null?"busy":
            login!=null?"pending":api!=null?"connected":"idle";
        List<String> directories=listing!=null?listing.folders:api!=null?api.roots:Collections.emptyList();
        library.host.post("baidu",json("status",status,"error",error,"opened",opened,
            "path",listing==null?"":listing.path,"dirs",new JSONArray(directories),
            "count",listing==null?0:listing.photos.size(),"connected",api!=null));
    }
    void ready() { state(null,null); }
    void initialize() {
        // A process kill can skip the finally block that normally removes a download.
        File[] abandoned=temp.listFiles();
        if (abandoned!=null) for (File file:abandoned) if (file.isFile()) file.delete();
        ready();
    }

    void receive(String action, JSONObject msg) {
        try {
            if (BaiduConfig.ORIGIN.isEmpty()) { ready(); return; }
            if (api!=null) api.check();
            switch (action) {
                case "baiduCancel":
                    cancel();
                    break;
                case "baiduDisconnect":
                    close();
                    library.publish();
                    break;
                case "baiduLogin":
                    if (api!=null || task!=null || login!=null) return;
                    login=new BaiduApi.Login(BaiduConfig.ORIGIN);
                    launch.accept(login.start());
                    break;
                case "baiduList":
                    if (api==null || task!=null) return;
                    String path=msg.getString("path");
                    if (path.isEmpty()) listing=null;
                    else {
                        BaiduApi source=api;
                        run(()->source.list(path,Images::supported),result->{
                            listing=result;
                            if (selected.contains(label(path))) {
                                attach(result);
                                library.publish();
                            }
                        });
                        return;
                    }
                    break;
                case "baiduSelect":
                    if (task!=null || listing==null || listing.photos.isEmpty() ||
                            !listing.path.equals(msg.getString("path"))) return;
                    String label=attach(listing);
                    library.publish();
                    state(null,label);
                    return;
                default: return;
            }
            ready();
        } catch (Exception e) { failed(e); }
    }
    void returned(String link) {
        if (login==null || task!=null) return;
        String ticket=login.accept(link);
        if (ticket==null) return;
        BaiduApi.Login pending=login;
        login=null;
        run(()->pending.redeem(ticket,new BaiduHttp()),result->api=result);
    }
    void browserFailed() {
        if (login!=null) {
            login=null;
            state("无法打开系统浏览器，请安装浏览器后重试。",null);
        }
    }
    private interface Apply<T> { void accept(T result) throws Exception; }
    private <T> void run(Callable<T> request, Apply<T> apply) {
        int id=++generation;
        task=network.submit(()->{
            try {
                T result=request.call();
                work.execute(()->{
                    if (generation!=id) return;
                    task=null;
                    try { apply.accept(result); ready(); }
                    catch (Exception e) { failed(e); }
                });
            } catch (Exception e) {
                if (!work.isShutdown()) work.execute(()->{ if (id==generation) failed(e); });
            }
        });
        ready();
    }
    private void failed(Exception e) {
        cancel();
        String reason;
        if (e instanceof BaiduApi.Expired) {
            close();
            try { library.publish(); } catch (Exception ignored) {}
            reason="百度网盘授权已过期，请重新连接。";
            library.host.post("message",reason);
        } else if (e instanceof BaiduApi.TooMany) reason="目录超过 5,000 项，请在百度授权页选择较小的子目录。";
        else reason=api==null?"未完成授权，请重新登录百度网盘。":"无法读取目录，请检查网络和授权范围后重试。";
        state(reason,null);
    }
    private void cancel() {
        generation++;
        login=null;
        if (task!=null) task.cancel(true);
        task=null;
    }
    void close() {
        cancel();
        api=null;
        listing=null;
        selected.clear();
        originals.clear();
        rows.clear();
        thumbs.evictAll();
    }

    void folders(JSONArray result) {
        for (String label:selected)
            result.put(json("path",label,"root",label,"cloud",true,"recursive",false));
    }
    void detach(String label) {
        if (!selected.remove(label)) return;
        for (JSONObject row:new ArrayList<>(rows.values())) {
            if (!label.equals(row.optString("root"))) continue;
            String id=row.optString("id");
            originals.remove(id);
            rows.remove(id);
            thumbs.remove(row.optString("version"));
        }
    }
    private static String label(String path) {
        return "百度网盘"+(path.equals("/")?"":path.replace('/','\\'));
    }
    private String attach(BaiduApi.Listing folder) {
        String label=label(folder.path);
        detach(label);
        selected.add(label);
        SimpleDateFormat format=new SimpleDateFormat("yyyy.MM.dd HH:mm:ss",Locale.US);
        for (BaiduApi.Photo image:folder.photos.values()) {
            JSONObject info=json("date",format.format(new Date(image.modified*1000)));
            JSONObject row=json("id",image.id,"file",image.name,"directory",label,"root",label,
                "path",label+"\\"+image.name,"cloud",true,"version",image.version,"info",info,
                "stars",library.cloudStars.getOrDefault(image.id,0),"bytes",image.bytes);
            originals.put(image.id,image);
            rows.put(image.id,row);
        }
        return label;
    }
    private byte[] read(JSONObject row, boolean small, JSONObject options, OutputStream out) throws IOException {
        BaiduApi source=api;
        String version=row.optString("version");
        BaiduApi.Photo photo=originals.get(row.optString("id"));
        if (source==null || photo==null || !version.equals(photo.version)) throw new IOException("请重新选择网盘照片");
        File file=null;
        try {
            source.check();
            if (small) {
                byte[] cached=thumbs.get(version);
                if (cached!=null) return cached;
            }
            temp.mkdirs();
            file=File.createTempFile("baidu-",null,temp);
            boolean thumbnail=source.download(photo,small,file);
            if (api!=source || originals.get(photo.id)!=photo) throw new IOException();
            Uri uri=Uri.fromFile(file);
            if (out!=null) {
                Images.export(library.docs.resolver,uri,photo.name,options,out);
                return null;
            }
            byte[] bytes=Images.preview(library.docs.resolver,uri,thumbnail?"thumb.jpg":photo.name,small?512:2560);
            synchronized (thumbs) {
                if (api!=source || originals.get(photo.id)!=photo) throw new IOException();
                if (small) thumbs.put(version,bytes);
            }
            return bytes;
        } catch (Exception e) {
            // Do not expose exception text (which may include a signed URL).
            if (e instanceof BaiduApi.Expired && !work.isShutdown())
                work.execute(()->{ if (api==source) failed(e); });
            throw new IOException("网盘照片暂时无法读取，请检查授权、文件版本和网络");
        } finally { if (file!=null) file.delete(); }
    }
    InputStream preview(JSONObject row, boolean large) throws IOException {
        return new ByteArrayInputStream(read(row,!large,null,null));
    }
    void export(JSONObject row, JSONObject options, OutputStream out) throws IOException {
        read(row,false,options,out);
    }
}
