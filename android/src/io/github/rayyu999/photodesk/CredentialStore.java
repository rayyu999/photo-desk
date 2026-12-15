package io.github.rayyu999.photodesk;

import android.content.Context;
import android.content.SharedPreferences;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Base64;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.security.KeyStore;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

/**
 * Persists SMB and WebDAV server configurations in SharedPreferences with
 * passwords encrypted by an AndroidKeyStore AES-256-GCM key. Never exposes
 * plaintext secrets to the WebView.
 */
final class CredentialStore {
    private static final String PREFS = "nas_servers";
    private static final String KEY_LIST = "list";
    private static final String KEY_ALIAS = "photodesk_nas_v1";
    private static final int IV_LEN = 12;

    static final class Server {
        final String id;
        final String protocol; // "smb" or "webdav"
        final String label;
        final String host;
        final int port;
        final String baseUrl;
        final String username;
        final String password;
        final boolean guest;
        final String domain;

        Server(String id, String protocol, String label, String host, int port,
               String baseUrl, String username, String password, boolean guest, String domain) {
            this.id = id;
            this.protocol = protocol;
            this.label = label;
            this.host = host;
            this.port = port;
            this.baseUrl = baseUrl;
            this.username = username == null ? "" : username;
            this.password = password == null ? "" : password;
            this.guest = guest;
            this.domain = domain == null ? "" : domain;
        }

        String displayAddress() {
            if ("webdav".equals(protocol)) return baseUrl;
            return port == 445 ? host : host + ":" + port;
        }

        JSONObject publicJson() {
            return Library.json(
                "id", id,
                "protocol", protocol,
                "label", label,
                "host", host,
                "port", port,
                "baseUrl", baseUrl,
                "address", displayAddress(),
                "username", username,
                "guest", guest,
                "domain", domain,
                "hasPassword", !password.isEmpty()
            );
        }
    }

    private final SharedPreferences prefs;

    CredentialStore(Context context) {
        this.prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
    }

    private synchronized SecretKey secretKey() throws Exception {
        KeyStore ks = KeyStore.getInstance("AndroidKeyStore");
        ks.load(null);
        if (ks.containsAlias(KEY_ALIAS)) {
            return ((KeyStore.SecretKeyEntry) ks.getEntry(KEY_ALIAS, null)).getSecretKey();
        }
        KeyGenerator gen = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore");
        gen.init(new KeyGenParameterSpec.Builder(
                KEY_ALIAS, KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build());
        return gen.generateKey();
    }

    private String encrypt(String plain) throws Exception {
        if (plain == null || plain.isEmpty()) return "";
        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.ENCRYPT_MODE, secretKey());
        byte[] iv = cipher.getIV();
        byte[] ct = cipher.doFinal(plain.getBytes(StandardCharsets.UTF_8));
        byte[] out = new byte[iv.length + ct.length];
        System.arraycopy(iv, 0, out, 0, iv.length);
        System.arraycopy(ct, 0, out, iv.length, ct.length);
        return Base64.encodeToString(out, Base64.NO_WRAP);
    }

    private String decrypt(String encoded) throws Exception {
        if (encoded == null || encoded.isEmpty()) return "";
        byte[] all = Base64.decode(encoded, Base64.NO_WRAP);
        if (all.length <= IV_LEN) return "";
        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.DECRYPT_MODE, secretKey(), new GCMParameterSpec(128, all, 0, IV_LEN));
        return new String(cipher.doFinal(all, IV_LEN, all.length - IV_LEN), StandardCharsets.UTF_8);
    }

    private synchronized Map<String, JSONObject> loadRaw() {
        Map<String, JSONObject> map = new LinkedHashMap<>();
        String raw = prefs.getString(KEY_LIST, "[]");
        try {
            JSONArray arr = new JSONArray(raw);
            for (int i = 0; i < arr.length(); i++) {
                JSONObject o = arr.getJSONObject(i);
                String id = o.optString("id");
                if (!id.isEmpty()) map.put(id, o);
            }
        } catch (Exception ignored) { }
        return map;
    }

    private synchronized void saveRaw(Map<String, JSONObject> map) {
        JSONArray arr = new JSONArray();
        for (JSONObject o : map.values()) arr.put(o);
        prefs.edit().putString(KEY_LIST, arr.toString()).apply();
    }

    private Server decode(JSONObject o) {
        String pass = "";
        try { pass = decrypt(o.optString("encPassword")); }
        catch (Exception ignored) { }
        return new Server(
            o.optString("id"),
            o.optString("protocol"),
            o.optString("label"),
            o.optString("host"),
            o.optInt("port", 445),
            o.optString("baseUrl"),
            o.optString("username"),
            pass,
            o.optBoolean("guest"),
            o.optString("domain")
        );
    }

    synchronized List<Server> list() {
        List<Server> out = new ArrayList<>();
        for (JSONObject o : loadRaw().values()) {
            try { out.add(decode(o)); }
            catch (Exception ignored) { }
        }
        return out;
    }

    synchronized JSONArray publicList() {
        JSONArray arr = new JSONArray();
        for (Server s : list()) arr.put(s.publicJson());
        return arr;
    }

    synchronized Server get(String id) {
        if (id == null || id.isEmpty()) return null;
        JSONObject o = loadRaw().get(id);
        if (o == null) return null;
        try { return decode(o); }
        catch (Exception e) { return null; }
    }

    static String normalizeWebDavUrl(String raw) throws IOException {
        String s = raw == null ? "" : raw.trim();
        if (s.isEmpty()) throw new IOException("请填写 WebDAV 地址");
        if (!s.regionMatches(true, 0, "https://", 0, 8) && !s.regionMatches(true, 0, "http://", 0, 7)) {
            s = "https://" + s;
        }
        java.net.URI u;
        try { u = java.net.URI.create(s); }
        catch (Exception e) { throw new IOException("WebDAV 地址格式无效"); }
        String scheme = u.getScheme() == null ? "" : u.getScheme().toLowerCase(java.util.Locale.ROOT);
        if (!"http".equals(scheme) && !"https".equals(scheme)) throw new IOException("仅支持 http 或 https 协议");
        if (u.getHost() == null || u.getHost().isEmpty()) throw new IOException("请填写有效的服务器地址");
        StringBuilder out = new StringBuilder(scheme).append("://").append(u.getHost());
        if (u.getPort() > 0 && !("https".equals(scheme) && u.getPort() == 443) && !("http".equals(scheme) && u.getPort() == 80)) {
            out.append(':').append(u.getPort());
        }
        String p = u.getRawPath();
        if (p != null && !p.isEmpty()) {
            while (p.endsWith("/")) p = p.substring(0, p.length() - 1);
            out.append(p);
        }
        return out.toString();
    }

    static Server parseInput(JSONObject input, Server existing) throws IOException {
        String protocol = input.optString("protocol", "smb").toLowerCase(java.util.Locale.ROOT);
        if (!"smb".equals(protocol) && !"webdav".equals(protocol)) throw new IOException("不支持的协议");
        String id = input.optString("id");
        if (id.isEmpty()) id = existing != null ? existing.id : UUID.randomUUID().toString().replace("-", "").substring(0, 16);
        String label = input.optString("label").trim();
        String username = input.optString("username").trim();
        boolean guest = "smb".equals(protocol) && input.optBoolean("guest");
        String domain = input.optString("domain").trim();
        String password;
        if (guest) {
            username = "";
            password = "";
        } else if (input.optBoolean("keepPassword") && existing != null) {
            password = existing.password;
        } else {
            password = input.optString("password", "");
        }
        String host = "";
        int port = 445;
        String baseUrl = "";
        if ("smb".equals(protocol)) {
            host = input.optString("host").trim();
            if (host.startsWith("\\\\")) host = host.substring(2);
            if (host.startsWith("//")) host = host.substring(2);
            int slash = Math.max(host.indexOf('\\'), host.indexOf('/'));
            if (slash > 0) host = host.substring(0, slash);
            if (host.isEmpty()) throw new IOException("请填写 NAS 主机名或 IP");
            port = input.optInt("port", 445);
            if (port <= 0 || port > 65535) throw new IOException("端口号无效");
            if (label.isEmpty()) label = host;
        } else {
            baseUrl = normalizeWebDavUrl(input.optString("baseUrl"));
            java.net.URI u = java.net.URI.create(baseUrl);
            host = u.getHost();
            port = u.getPort() > 0 ? u.getPort() : ("https".equalsIgnoreCase(u.getScheme()) ? 443 : 80);
            if (label.isEmpty()) label = host;
        }
        return new Server(id, protocol, label, host, port, baseUrl, username, password, guest, domain);
    }

    synchronized Server save(Server server) throws Exception {
        Map<String, JSONObject> map = loadRaw();
        JSONObject row = Library.json(
            "id", server.id,
            "protocol", server.protocol,
            "label", server.label,
            "host", server.host,
            "port", server.port,
            "baseUrl", server.baseUrl,
            "username", server.username,
            "encPassword", encrypt(server.password),
            "guest", server.guest,
            "domain", server.domain
        );
        map.put(server.id, row);
        saveRaw(map);
        return server;
    }

    synchronized void delete(String id) {
        Map<String, JSONObject> map = loadRaw();
        if (map.remove(id) != null) saveRaw(map);
    }
}
