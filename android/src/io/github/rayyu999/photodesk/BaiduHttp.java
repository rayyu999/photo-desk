package io.github.rayyu999.photodesk;

import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.Locale;

final class BaiduHttp implements BaiduApi.Transport {
    // API and redemption URLs are built by the client. Only image transfers
    // may follow redirects, and never forward the original request's query.
    static void checkImage(String address) throws Exception {
        URI uri = new URI(address);
        String host = uri.getHost();
        if (!"https".equals(uri.getScheme()) || host == null || uri.getRawUserInfo() != null ||
                uri.getFragment() != null || uri.getPort() != -1 && uri.getPort() != 443)
            throw new IOException();
        host = host.toLowerCase(Locale.ROOT);
        if (!host.equals("pan.baidu.com") && !host.equals("pcs.baidu.com") &&
                !host.endsWith(".pcs.baidu.com") && !host.endsWith(".baidupcs.com") &&
                !host.endsWith(".baidupcs.cn")) throw new IOException();
    }

    @Override public void transfer(String address, String body, OutputStream out, int limit, boolean image) throws Exception {
        for (int hop=0; hop<=4; hop++) {
            if (image) checkImage(address);
            HttpURLConnection c = (HttpURLConnection)new URL(address).openConnection();
            try {
                c.setInstanceFollowRedirects(false);
                c.setConnectTimeout(10000);
                c.setReadTimeout(20000);
                c.setUseCaches(false);
                c.setRequestProperty("User-Agent", image ? "pan.baidu.com" : "PhotoDesk/Android");
                c.setRequestProperty("Accept-Encoding","identity");
                if (body != null) {
                    byte[] bytes = body.getBytes(StandardCharsets.UTF_8);
                    c.setDoOutput(true);
                    c.setFixedLengthStreamingMode(bytes.length);
                    c.setRequestProperty("Content-Type","application/json");
                    try (OutputStream request = c.getOutputStream()) { request.write(bytes); }
                }
                int status = c.getResponseCode();
                if (image && (status==301 || status==302 || status==303 || status==307 || status==308)) {
                    address = new URI(address).resolve(c.getHeaderField("Location")).toString();
                    continue;
                }
                if (!image && status==401) throw new BaiduApi.Expired();
                if (status!=200 || c.getContentLengthLong()>limit) throw new IOException();
                try (InputStream stream=c.getInputStream()) { copy(stream,out,limit); }
                return;
            } finally { c.disconnect(); }
        }
        throw new IOException();
    }

    static void copy(InputStream stream, OutputStream out, int remaining) throws IOException {
        byte[] buffer=new byte[16384];
        int n;
        while ((n=stream.read(buffer))!=-1) {
            if (Thread.currentThread().isInterrupted() || n>remaining) throw new IOException();
            remaining-=n;
            out.write(buffer,0,n);
        }
    }
}
