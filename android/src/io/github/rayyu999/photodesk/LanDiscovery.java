package io.github.rayyu999.photodesk;

import android.content.Context;
import android.net.nsd.NsdManager;
import android.net.nsd.NsdServiceInfo;
import android.net.wifi.WifiManager;

import org.json.JSONArray;
import org.json.JSONObject;

import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.InterfaceAddress;
import java.net.NetworkInterface;
import java.net.Socket;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Enumeration;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.atomic.AtomicInteger;

/**
 * Discovers LAN SMB and WebDAV NAS servers using Android NsdManager (mDNS/Bonjour)
 * plus a bounded /24 subnet TCP probe on port 445 (and 5005/5006 on responding hosts).
 */
final class LanDiscovery {
    interface Listener {
        void onUpdate(JSONArray devices, boolean scanning);
    }

    private static final String[] NSD_TYPES = { "_smb._tcp.", "_webdav._tcp.", "_webdavs._tcp." };

    private final Context context;
    private final NsdManager nsd;
    private final Map<String, JSONObject> found = Collections.synchronizedMap(new LinkedHashMap<>());
    private final List<NsdManager.DiscoveryListener> listeners = new ArrayList<>();
    private WifiManager.MulticastLock multicastLock;
    private ExecutorService probePool;
    private volatile boolean active;
    private Listener callback;

    LanDiscovery(Context context) {
        this.context = context.getApplicationContext();
        this.nsd = (NsdManager) this.context.getSystemService(Context.NSD_SERVICE);
    }

    synchronized void start(Listener listener) {
        stop();
        this.callback = listener;
        this.active = true;
        found.clear();
        publish();

        try {
            WifiManager wifi = (WifiManager) context.getSystemService(Context.WIFI_SERVICE);
            if (wifi != null) {
                multicastLock = wifi.createMulticastLock("PhotoDeskLanDiscovery");
                multicastLock.setReferenceCounted(false);
                multicastLock.acquire();
            }
        } catch (Exception ignored) { }

        if (nsd != null) {
            for (String type : NSD_TYPES) {
                NsdManager.DiscoveryListener dl = new NsdManager.DiscoveryListener() {
                    @Override public void onStartDiscoveryFailed(String s, int e) { }
                    @Override public void onStopDiscoveryFailed(String s, int e) { }
                    @Override public void onDiscoveryStarted(String s) { }
                    @Override public void onDiscoveryStopped(String s) { }
                    @Override public void onServiceLost(NsdServiceInfo info) { }
                    @Override public void onServiceFound(NsdServiceInfo info) {
                        if (!active) return;
                        resolveService(info, type);
                    }
                };
                try {
                    nsd.discoverServices(type, NsdManager.PROTOCOL_DNS_SD, dl);
                    listeners.add(dl);
                } catch (Exception ignored) { }
            }
        }

        startSubnetProbe();
    }

    private void resolveService(NsdServiceInfo info, String type) {
        try {
            nsd.resolveService(info, new NsdManager.ResolveListener() {
                @Override public void onResolveFailed(NsdServiceInfo s, int err) { }
                @Override public void onServiceResolved(NsdServiceInfo s) {
                    if (!active || s.getHost() == null) return;
                    String host = s.getHost().getHostAddress();
                    if (host == null || host.isEmpty()) return;
                    int port = s.getPort() > 0 ? s.getPort() : ("_smb._tcp.".equals(type) ? 445 : "_webdavs._tcp.".equals(type) ? 443 : 80);
                    String name = s.getServiceName() == null ? host : s.getServiceName().trim();
                    if ("_smb._tcp.".equals(type)) {
                        record("smb", name, host, port, "");
                    } else {
                        String scheme = "_webdavs._tcp.".equals(type) ? "https" : "http";
                        String url = scheme + "://" + host + ((("https".equals(scheme) && port == 443) || ("http".equals(scheme) && port == 80)) ? "" : ":" + port);
                        record("webdav", name, host, port, url);
                    }
                }
            });
        } catch (Exception ignored) { }
    }

    private void startSubnetProbe() {
        List<String> targets = localSubnetHosts();
        if (targets.isEmpty()) {
            // Still give mDNS a brief window if on a network without IPv4 /24.
            probePool = Executors.newSingleThreadExecutor();
            probePool.execute(() -> {
                try { Thread.sleep(2500); } catch (InterruptedException ignored) { }
                finish();
            });
            return;
        }
        probePool = Executors.newFixedThreadPool(32);
        AtomicInteger remaining = new AtomicInteger(targets.size());
        for (String ip : targets) {
            probePool.execute(() -> {
                try {
                    if (!active) return;
                    if (tcpOpen(ip, 445, 220)) {
                        String name = resolveName(ip);
                        record("smb", name, ip, 445, "");
                        // Probe common Synology/NAS WebDAV ports on active SMB hosts.
                        if (active && tcpOpen(ip, 5006, 180)) {
                            record("webdav", name, ip, 5006, "https://" + ip + ":5006");
                        } else if (active && tcpOpen(ip, 5005, 180)) {
                            record("webdav", name, ip, 5005, "http://" + ip + ":5005");
                        }
                    }
                } finally {
                    if (remaining.decrementAndGet() == 0) {
                        // Brief tail for late mDNS replies before marking scan complete.
                        try { Thread.sleep(600); } catch (InterruptedException ignored) { }
                        finish();
                    }
                }
            });
        }
    }

    private static boolean tcpOpen(String ip, int port, int timeoutMs) {
        try (Socket s = new Socket()) {
            s.connect(new InetSocketAddress(ip, port), timeoutMs);
            return true;
        } catch (Exception e) {
            return false;
        }
    }

    private static String resolveName(String ip) {
        try {
            InetAddress addr = InetAddress.getByName(ip);
            String host = addr.getHostName();
            if (host != null && !host.isEmpty() && !host.equals(ip)) {
                int dot = host.indexOf('.');
                return dot > 0 ? host.substring(0, dot) : host;
            }
        } catch (Exception ignored) { }
        return ip;
    }

    private static List<String> localSubnetHosts() {
        List<String> hosts = new ArrayList<>();
        try {
            Enumeration<NetworkInterface> ifaces = NetworkInterface.getNetworkInterfaces();
            if (ifaces == null) return hosts;
            while (ifaces.hasMoreElements()) {
                NetworkInterface ni = ifaces.nextElement();
                if (!ni.isUp() || ni.isLoopback() || ni.isVirtual()) continue;
                for (InterfaceAddress ia : ni.getInterfaceAddresses()) {
                    InetAddress addr = ia.getAddress();
                    if (!(addr instanceof Inet4Address) || addr.isLoopbackAddress() || addr.isLinkLocalAddress()) continue;
                    byte[] raw = addr.getAddress();
                    int self = raw[3] & 0xFF;
                    String prefix = (raw[0] & 0xFF) + "." + (raw[1] & 0xFF) + "." + (raw[2] & 0xFF) + ".";
                    for (int i = 1; i <= 254; i++) {
                        if (i != self) hosts.add(prefix + i);
                    }
                    return hosts; // Scan only the primary LAN /24 subnet.
                }
            }
        } catch (Exception ignored) { }
        return hosts;
    }

    private void record(String protocol, String name, String host, int port, String baseUrl) {
        if (!active) return;
        String key = protocol + ":" + host + ":" + port;
        JSONObject existing = found.get(key);
        // Prefer a friendly mDNS/DNS name over a raw IP string.
        String bestName = name;
        if (existing != null) {
            String prev = existing.optString("name");
            if (!prev.isEmpty() && !prev.equals(host) && (name == null || name.isEmpty() || name.equals(host))) {
                bestName = prev;
            }
        }
        found.put(key, Library.json(
            "key", key,
            "protocol", protocol,
            "name", bestName == null || bestName.isEmpty() ? host : bestName,
            "host", host,
            "port", port,
            "baseUrl", baseUrl == null ? "" : baseUrl
        ));
        publish();
    }

    private void publish() {
        Listener cb = callback;
        if (cb == null) return;
        JSONArray arr = new JSONArray();
        synchronized (found) {
            for (JSONObject o : found.values()) arr.put(o);
        }
        cb.onUpdate(arr, active);
    }

    private synchronized void finish() {
        if (!active) return;
        stop();
        publish();
    }

    synchronized void stop() {
        active = false;
        if (nsd != null) {
            for (NsdManager.DiscoveryListener dl : listeners) {
                try { nsd.stopServiceDiscovery(dl); } catch (Exception ignored) { }
            }
        }
        listeners.clear();
        if (probePool != null) {
            probePool.shutdownNow();
            probePool = null;
        }
        if (multicastLock != null) {
            try { if (multicastLock.isHeld()) multicastLock.release(); } catch (Exception ignored) { }
            multicastLock = null;
        }
    }
}
