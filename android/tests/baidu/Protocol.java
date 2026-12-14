package io.github.rayyu999.photodesk;

import java.io.*;
import java.net.*;
import java.util.regex.*;
import java.util.*;
import java.nio.file.Files;
import org.json.*;
import static java.nio.charset.StandardCharsets.UTF_8;

public class Protocol {
    interface Operation { void run() throws Exception; }
    static void rejects(Operation op) throws Exception {
        try { op.run(); throw new AssertionError("accepted invalid input"); }
        catch (IOException expected) {}
    }
    static class Fake implements BaiduApi.Transport {
        final List<String> urls=new ArrayList<>();
        long uk=128;
        int errno;
        int length=3;
        String remote="/照片/a & b.jpg", grant="/照片";
        boolean replaced;
        JSONObject file() throws Exception {
            return new JSONObject().put("path",remote).put("server_filename","a & b.jpg").put("isdir",0)
                .put("fs_id",9007199254740993L).put("server_mtime",1780061234).put("md5","sample").put("size",length)
                .put("thumbs",new JSONObject().put("url3","https://thumbnail0.baidupcs.com/a"));
        }
        public void transfer(String url,String post,OutputStream out,int limit,boolean image) throws Exception {
            urls.add(url);
            if (image) {
                assert !url.contains("thumbnail") || !url.contains("access_token");
                out.write(new byte[]{1,2,3});
                return;
            }
            JSONObject response=new JSONObject();
            if (url.equals("https://login.example.org/redeem")) {
                assert new JSONObject(post).getString("verifier").matches("[0-9a-f]{64}");
                response.put("expires_in",3600).put("access_token","token+&").put("authorized_paths",new JSONArray().put(grant));
            } else {
                assert post==null && url.contains("access_token=token%2B%26");
                if (errno!=0) response.put("errno",errno);
                else if (url.contains("method=uinfo")) response.put("uk",uk);
                else if (url.contains("method=list")) {
                    assert url.contains("dir=%2F%E7%85%A7%E7%89%87&");
                    JSONArray list=new JSONArray();
                    if (url.contains("start=0&")) {
                        for (int i=0;i<199;i++) list.put(new JSONObject().put("path","/照片/"+i)
                            .put("isdir",1).put("server_filename",""+i));
                        list.put(new JSONObject().put("server_filename","a.txt").put("path","/照片/a.txt").put("isdir",0));
                    } else {
                        assert url.contains("start=200&");
                        list.put(file());
                    }
                    response.put("list",list);
                } else {
                    assert url.contains("method=filemetas") && url.contains("%5B9007199254740993%5D");
                    JSONObject meta=file().put("md5",replaced?"new":"sample").put("dlink","https://d.pcs.baidu.com/f?x=1");
                    if (length>3) meta.remove("thumbs");
                    response.put("list",new JSONArray().put(meta));
                }
            }
            out.write(response.toString().getBytes(UTF_8));
        }
    }
    static BaiduApi login(Fake mock) throws Exception {
        BaiduApi.Login login=new BaiduApi.Login("https://login.example.org");
        String challenge=login.start().split("=")[1];
        String link="photodesk-baidu://oauth/return?ticket="+String.join("",Collections.nCopies(64,"a"))+"&challenge="+challenge;
        assert login.accept(link+"other")==null;
        assert login.accept(link.replace("oauth","evil"))==null;
        assert login.accept(link+"&ticket=x")==null;
        String ticket=login.accept(link);
        assert ticket!=null && login.accept(link)==null;
        return login.redeem(ticket,mock);
    }
    // Exercise the exact Android challenge, browser link and POST body against
    // a real local instance of the Node broker. Baidu itself is simulated.
    static void broker(String port) throws Exception {
        String local="http://127.0.0.1:"+Integer.parseInt(port);
        BaiduApi.Login login=new BaiduApi.Login("https://login.example.org");
        HttpURLConnection browser=(HttpURLConnection)new URL(local+new URL(login.start()).getFile()).openConnection();
        browser.setInstanceFollowRedirects(false);
        assert browser.getResponseCode()==302;
        String cookie=browser.getHeaderField("Set-Cookie").split(";")[0];
        String url=browser.getHeaderField("Location");
        assert url.startsWith("https://pan.baidu.com/union/oauth/authorize?");
        Matcher state=Pattern.compile("[?&]state=([a-f0-9]{64})").matcher(url);
        assert state.find();
        browser.disconnect();
        HttpURLConnection callback=(HttpURLConnection)new URL(local+"/callback?code=sample&state="+state.group(1)).openConnection();
        callback.setInstanceFollowRedirects(false);
        callback.setRequestProperty("Cookie",cookie);
        ByteArrayOutputStream page=new ByteArrayOutputStream();
        try (InputStream in=callback.getInputStream()) { BaiduHttp.copy(in,page,4096); }
        callback.disconnect();
        Matcher href=Pattern.compile("href=\"([^\"]+)\"").matcher(page.toString("UTF-8"));
        assert href.find();
        String ticket=login.accept(href.group(1).replace("&amp;","&"));
        assert ticket!=null;
        Fake mock=new Fake();
        BaiduApi api=login.redeem(ticket,(address,body,out,limit,image)->{
            if (body!=null) {
                assert address.equals("https://login.example.org/redeem");
                new BaiduHttp().transfer(local+"/redeem",body,out,limit,false);
            } else mock.transfer(address,null,out,limit,image);
        });
        assert api.list("/照片",n->true).photos.size()==1;
        System.out.println("PASS Android client -> local broker -> simulated Baidu -> Android directory");
    }
    public static void main(String[] args) throws Exception {
        if (args.length==1) { broker(args[0]); return; }
        Fake mock=new Fake();
        rejects(()->new BaiduApi.Login(""));
        rejects(()->new BaiduApi.Login("http://example.org"));
        BaiduApi api=login(mock);
        for (String path:Arrays.asList("/","/照片2","/照片/..","/照片/./b","/照片//b","/照片/a\\b"))
            rejects(()->api.list(path,n->true));
        assert mock.urls.size()==2;
        BaiduApi.Listing dir=api.list("/照片",n->n.endsWith(".jpg"));
        assert dir.folders.size()==199 && dir.photos.size()==1;
        BaiduApi.Photo photo=dir.photos.values().iterator().next();
        assert photo.name.equals("a & b.jpg") && photo.fsid.equals("9007199254740993");
        assert !photo.id.contains("照片") && login(mock).list("/照片",n->true).photos.containsKey(photo.id);
        mock.uk++;
        assert !login(mock).list("/照片",n->true).photos.containsKey(photo.id);
        System.out.println("PASS callback binding, directory scope, pagination, 64-bit IDs, stable separate rating keys");
        File sample=File.createTempFile("pd-test",null);
        try {
            api.download(photo,true,sample);
            assert mock.urls.get(mock.urls.size()-1).contains("thumbnail");
            api.download(photo,false,sample);
            assert mock.urls.get(mock.urls.size()-1).endsWith("?x=1&access_token=token%2B%26");
            assert Arrays.equals(Files.readAllBytes(sample.toPath()),new byte[]{1,2,3});
            mock.replaced=true;
            rejects(()->api.download(photo,false,sample));
            mock.replaced=false;
            mock.length=32*1024*1024;
            JSONObject raw=mock.file();
            raw.remove("thumbs");
            BaiduApi.Photo large=new BaiduApi.Photo("128",raw,photo.name,photo.path);
            rejects(()->api.download(large,true,sample));
            assert mock.urls.get(mock.urls.size()-1).contains("method=filemetas");
        } finally { sample.delete(); }
        for(String url:Arrays.asList("file:///tmp","http://d.pcs.baidu.com/a","https://evilbaidupcs.com/file",
                "https://d.pcs.baidu.com.attacker.test/a","https://user@pan.baidu.com/file","https://pan.baidu.com:8080/"))
            rejects(()->BaiduHttp.checkImage(url));
        rejects(()->BaiduHttp.copy(new ByteArrayInputStream(new byte[5]),new ByteArrayOutputStream(),4));
        mock.remote="/other/a & b.jpg";
        rejects(()->api.list("/照片",n->true));
        mock.errno=20016;
        try { api.list("/照片",n->true); throw new AssertionError(); } catch(BaiduApi.Expired ok) {}
        mock.errno=0;mock.grant="/../";
        rejects(()->login(mock));
        System.out.println("PASS thumbnail, original, changed file, non-Baidu host, size limit, expiry, invalid grants");
    }
}
