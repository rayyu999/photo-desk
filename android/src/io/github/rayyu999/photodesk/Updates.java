package io.github.rayyu999.photodesk;

import android.content.Context;
import java.io.*;
import java.net.*;
import org.json.*;

// Keep the Android channel separate from Windows releases.
final class Updates {
    private static final String RELEASES = "https://github.com/rayyu999/photo-desk/releases";
    volatile String link = RELEASES;

    JSONObject check(Context context) {
        link = RELEASES;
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
            String latest = null, latestTag = null;
            for (int i=0; i<releases.length(); i++) {
                JSONObject release = releases.getJSONObject(i);
                String tag = release.optString("tag_name");
                if (release.optBoolean("draft") || release.optBoolean("prerelease")) continue;
                String version;
                if (tag.matches("android-v\\d{1,6}\\.\\d{1,6}\\.\\d{1,6}")) version = tag.substring(9);
                else if (tag.matches("v\\d{1,6}\\.\\d{1,6}\\.\\d{1,6}")) version = tag.substring(1);
                else continue;
                JSONArray assets = release.getJSONArray("assets");
                for (int j=0; j<assets.length(); j++) {
                    if ("PhotoDesk-Android.apk".equals(assets.getJSONObject(j).optString("name")) &&
                            (latest == null || compare(version,latest) > 0)) {
                        latest = version;
                        latestTag = tag;
                    }
                }
            }
            if (latest == null) return Library.json("state","noAndroid");
            int diff = compare(latest,current);
            link = RELEASES + "/tag/" + latestTag;
            return Library.json("state",diff>0?"available":diff==0?"current":"ahead","latest",latest);
        } catch (Exception e) { return Library.json("state","offline"); }
        finally { if (c != null) c.disconnect(); }
    }
    static int compare(String a, String b) {
        String[] left = a.split("\\."), right = b.split("\\.");
        for (int i=0; i<3; i++) {
            int diff = Integer.parseInt(left[i])-Integer.parseInt(right[i]);
            if (diff!=0) return diff;
        }
        return 0;
    }
}
