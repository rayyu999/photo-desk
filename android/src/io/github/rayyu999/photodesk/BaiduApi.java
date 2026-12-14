package io.github.rayyu999.photodesk;

import java.io.*;
import java.net.URLEncoder;
import java.security.*;
import java.util.*;
import java.util.function.Predicate;
import java.util.regex.*;
import org.json.*;
import static java.nio.charset.StandardCharsets.UTF_8;

// The only Baidu operations here are uinfo, list, filemetas and image reads.
// No Android or WebView dependency so the protocol can run against fixtures.
final class BaiduApi {
    interface Transport {
        void transfer(String url, String post, OutputStream out, int limit, boolean image) throws Exception;
    }
    static final class Expired extends IOException {}
    static final class TooMany extends IOException {}
    private static final int PAGE = 200, MAX_FILES = 5000, MAX_IMAGE = 128*1024*1024;
    private static final String BASE = "https://pan.baidu.com/rest/2.0/xpan/";
    private final Transport http;
    private final String token, account;
    private final long expires;
    final List<String> roots;

    private static String sha(String value) throws Exception {
        byte[] bytes=MessageDigest.getInstance("SHA-256").digest(value.getBytes(UTF_8));
        return hex(bytes);
    }
    private static String hex(byte[] bytes) {
        StringBuilder s=new StringBuilder();
        for (byte b : bytes) s.append(Integer.toHexString(256+(b&255)).substring(1));
        return s.toString();
    }
    private static String encode(String text) throws Exception { return URLEncoder.encode(text,"UTF-8"); }

    static final class Login {
        private final String origin, verifier, challenge;
        private final long until=System.currentTimeMillis()+720000;
        private boolean used;

        Login(String origin) throws Exception {
            if (!origin.matches("https://[a-z0-9.-]+") || new java.net.URI(origin).getHost()==null)
                throw new IOException();
            this.origin=origin;
            byte[] random=new byte[32];
            new SecureRandom().nextBytes(random);
            verifier=hex(random);
            challenge=sha(verifier);
        }
        String start() { return origin+"/authorize?challenge="+challenge; }
        synchronized String accept(String callback) {
            Matcher result=Pattern.compile("photodesk-baidu://oauth/return\\?ticket=([0-9a-f]{64})&challenge="+challenge).matcher(callback);
            if (used || !result.matches() || until<System.currentTimeMillis()) return null;
            used=true;
            return result.group(1);
        }
        BaiduApi redeem(String ticket, Transport http) throws Exception {
            String proof=new JSONObject().put("ticket",ticket).put("verifier",verifier).toString();
            return new BaiduApi(http,request(http,origin+"/redeem",proof));
        }
    }

    private static JSONObject request(Transport http, String url, String body) throws Exception {
        ByteArrayOutputStream out=new ByteArrayOutputStream();
        http.transfer(url,body,out,2*1024*1024,false);
        JSONObject data=new JSONObject(out.toString("UTF-8"));
        int code=data.optInt("errno",data.optInt("error_code",data.optInt("error_no",0)));
        switch (code) {
            case 0: return data;
            case -6: case 110: case 111: case 20016: case 20017: case 31045: throw new Expired();
            default: throw new IOException();
        }
    }

    private BaiduApi(Transport http, JSONObject grant) throws Exception {
        this.http=http;
        long lifetime=grant.getLong("expires_in");
        if (grant.isNull("access_token") || lifetime<=0 || lifetime>366L*86400) throw new IOException();
        token=grant.getString("access_token");
        expires=System.currentTimeMillis()+lifetime*1000;
        JSONArray paths=grant.getJSONArray("authorized_paths");
        Set<String> valid=new LinkedHashSet<>();
        for (int i=0;i<paths.length();i++) {
            String path=paths.getString(i);
            if (path.length()>1 && path.endsWith("/")) path=path.substring(0,path.length()-1);
            checkPath(path);
            valid.add(path);
        }
        if (valid.isEmpty() || token.trim().isEmpty()) throw new IOException();
        roots=Collections.unmodifiableList(new ArrayList<>(valid));
        account=number(get("nas?method=uinfo"),"uk");
    }
    void check() throws Expired {
        if (System.currentTimeMillis()>=expires) throw new Expired();
    }
    private JSONObject get(String query) throws Exception {
        check();
        return request(http,BASE+query+"&access_token="+encode(token),null);
    }
    private static String number(JSONObject json, String key) throws Exception {
        String value=json.getString(key);
        if (!value.matches("[1-9][0-9]{0,19}")) throw new IOException();
        return value;
    }
    private static void checkPath(String path) throws IOException {
        if (path.equals("/")) return;
        if (!path.startsWith("/") || path.indexOf('\\')>=0 || path.indexOf('\0')>=0 || path.length()>4096)
            throw new IOException();
        for (String part:path.substring(1).split("/",-1))
            if (part.isEmpty() || part.equals(".") || part.equals("..")) throw new IOException();
    }
    private static String prefix(String path) { return path.equals("/")?"/":path+"/"; }

    static final class Photo {
        final String id, version, name, path, fsid, md5, thumb;
        final long bytes, modified;
        Photo(String account, JSONObject row, String name, String path) throws Exception {
            this.name=name;
            this.path=path;
            fsid=number(row,"fs_id");
            bytes=row.getLong("size");
            modified=row.getLong("server_mtime");
            md5=row.optString("md5");
            if (bytes<=0 || modified<0) throw new IOException();
            id="baidu-"+sha(account+"/"+fsid);
            version=sha(id+"/"+bytes+"/"+modified+"/"+md5+"/"+path);
            JSONObject thumbs=row.optJSONObject("thumbs");
            thumb=thumbs==null?"":thumbs.optString("url3",thumbs.optString("url2",thumbs.optString("url1")));
        }
    }
    static final class Listing {
        final String path;
        final List<String> folders=new ArrayList<>();
        final Map<String,Photo> photos=new LinkedHashMap<>();
        Listing(String path) { this.path=path; }
    }
    Listing list(String path, Predicate<String> supported) throws Exception {
        checkPath(path);
        if (!roots.stream().anyMatch(root->path.equals(root)||path.startsWith(prefix(root)))) throw new IOException();
        Listing listing=new Listing(path);
        Set<String> seen=new HashSet<>();
        for (int start=0; ;start+=PAGE) {
            if (Thread.currentThread().isInterrupted()) throw new InterruptedIOException();
            JSONObject reply=get("file?method=list&web=1&order=name&dir="+encode(path)+"&start="+start+"&limit="+PAGE);
            JSONArray items=reply.getJSONArray("list");
            if (items.length()>PAGE || start+items.length()>MAX_FILES) throw new TooMany();
            int before=seen.size();
            for (int i=0;i<items.length();i++) {
                JSONObject row=items.getJSONObject(i);
                String name=row.getString("server_filename"), full=row.getString("path");
                if (name.contains("/") || !full.equals(prefix(path)+name)) throw new IOException();
                checkPath(full);
                if (!seen.add(full)) continue;
                if (row.getInt("isdir")==1) listing.folders.add(full);
                else if (supported.test(name) && row.optLong("size")>0) {
                    Photo photo=new Photo(account,row,name,full);
                    listing.photos.put(photo.id,photo);
                }
            }
            if (items.length()<PAGE) return listing;
            if (seen.size()==before) throw new IOException();
        }
    }
    // True means a JPEG thumbnail, even for a camera RAW file.
    boolean download(Photo photo, boolean small, File target) throws Exception {
        check();
        if (small && !photo.thumb.isEmpty()) {
            try {
                save(photo.thumb,target,4*1024*1024);
                return true;
            } catch (IOException ignored) { /* signed thumbnail may have expired */ }
        }
        JSONObject meta=get("multimedia?method=filemetas&dlink=1&extra=1&fsids="+encode("["+photo.fsid+"]"))
            .getJSONArray("list").getJSONObject(0);
        if (!number(meta,"fs_id").equals(photo.fsid) || !photo.path.equals(meta.getString("path")) ||
                meta.getLong("size")!=photo.bytes || !photo.md5.isEmpty() && !photo.md5.equalsIgnoreCase(meta.getString("md5")))
            throw new IOException();
        JSONObject thumbs=meta.optJSONObject("thumbs");
        if (small && thumbs!=null && thumbs.has("url3")) {
            save(thumbs.getString("url3"),target,4*1024*1024);
            return true;
        }
        // Never fetch a whole large RAW file just because its tile scrolled into view.
        if (photo.bytes>(small?4*1024*1024:MAX_IMAGE)) throw new IOException();
        String url=meta.getString("dlink");
        BaiduHttp.checkImage(url);
        save(url+(url.contains("?")?"&":"?")+"access_token="+encode(token),target,(int)photo.bytes);
        if (target.length()!=photo.bytes) throw new IOException();
        return false;
    }
    private void save(String url, File target, int limit) throws Exception {
        BaiduHttp.checkImage(url);
        try (OutputStream out=new BufferedOutputStream(new FileOutputStream(target))) {
            http.transfer(url,null,out,limit,true);
        }
        if (target.length()==0) throw new IOException();
    }
}
