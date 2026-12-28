package io.github.rayyu999.photodesk;

import com.hierynomus.msdtyp.AccessMask;
import com.hierynomus.msfscc.FileAttributes;
import com.hierynomus.msfscc.fileinformation.FileAllInformation;
import com.hierynomus.msfscc.fileinformation.FileIdBothDirectoryInformation;
import com.hierynomus.mssmb2.SMB2CreateDisposition;
import com.hierynomus.mssmb2.SMB2CreateOptions;
import com.hierynomus.mssmb2.SMB2ImpersonationLevel;
import com.hierynomus.mssmb2.SMB2ShareAccess;
import com.hierynomus.mssmb2.SMBApiException;
import com.hierynomus.smbj.SMBClient;
import com.hierynomus.smbj.SmbConfig;
import com.hierynomus.smbj.auth.AuthenticationContext;
import com.hierynomus.smbj.connection.Connection;
import com.hierynomus.smbj.session.Session;
import com.hierynomus.smbj.share.DiskShare;
import com.hierynomus.smbj.share.File;
import com.hierynomus.smbj.share.NamedPipe;
import com.hierynomus.smbj.share.PipeShare;
import com.hierynomus.smbj.share.Share;

import java.io.ByteArrayOutputStream;
import java.io.FilterInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.Collections;
import java.util.EnumSet;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.TimeUnit;

/**
 * SMB2/3 storage backend backed by smbj + pure-Java SmbCrypto and minimal
 * DCE/RPC SRVSVC NetrShareEnum. Supports share discovery, directory browsing,
 * random-access RAF preview range reads, and atomic server-side rename moves.
 */
final class SmbStore {
    private static final long FILE_ATTR_DIRECTORY = 0x10L;
    private static final long FILE_ATTR_REPARSE = 0x400L;
    private static final long FILE_ATTR_OFFLINE = 0x1000L;

    private final SMBClient client;
    private final Map<String, ActiveSession> pool = new ConcurrentHashMap<>();

    private static final class ActiveSession {
        final String fingerprint;
        final Connection connection;
        final Session session;
        final Map<String, DiskShare> shares = new ConcurrentHashMap<>();

        ActiveSession(String fingerprint, Connection connection, Session session) {
            this.fingerprint = fingerprint;
            this.connection = connection;
            this.session = session;
        }

        boolean alive() {
            return connection != null && connection.isConnected();
        }

        void closeQuietly() {
            for (DiskShare s : shares.values()) {
                try { s.close(); } catch (Exception ignored) { }
            }
            shares.clear();
            try { if (session != null) session.close(); } catch (Exception ignored) { }
            try { if (connection != null) connection.close(); } catch (Exception ignored) { }
        }
    }

    SmbStore() {
        SmbConfig config = SmbConfig.builder()
            .withSecurityProvider(new SmbCrypto())
            .withMultiProtocolNegotiate(true)
            .withDfsEnabled(false)
            .withTimeout(15, TimeUnit.SECONDS)
            .withSoTimeout(20, TimeUnit.SECONDS)
            .build();
        this.client = new SMBClient(config);
    }

    void closeAll() {
        for (ActiveSession s : pool.values()) s.closeQuietly();
        pool.clear();
        try { client.close(); } catch (Exception ignored) { }
    }

    void evict(String serverId) {
        ActiveSession s = pool.remove(serverId);
        if (s != null) s.closeQuietly();
    }

    private static String fingerprint(CredentialStore.Server s) {
        return s.host + ":" + s.port + "|" + s.guest + "|" + s.domain + "|" + s.username + "|" + s.password.hashCode();
    }

    private static AuthenticationContext auth(CredentialStore.Server s) {
        if (s.guest || (s.username.isEmpty() && s.password.isEmpty())) {
            return AuthenticationContext.guest();
        }
        return new AuthenticationContext(s.username, s.password.toCharArray(), s.domain);
    }

    private ActiveSession sessionFor(CredentialStore.Server server) throws IOException {
        String fp = fingerprint(server);
        ActiveSession cached = pool.get(server.id);
        if (cached != null && cached.alive() && fp.equals(cached.fingerprint)) {
            return cached;
        }
        synchronized (pool) {
            cached = pool.get(server.id);
            if (cached != null && cached.alive() && fp.equals(cached.fingerprint)) return cached;
            if (cached != null) {
                pool.remove(server.id);
                cached.closeQuietly();
            }
            try {
                Connection conn = client.connect(server.host, server.port);
                try {
                    Session sess = conn.authenticate(auth(server));
                    ActiveSession created = new ActiveSession(fp, conn, sess);
                    pool.put(server.id, created);
                    return created;
                } catch (Exception e) {
                    try { conn.close(); } catch (Exception ignored) { }
                    throw translateError(e);
                }
            } catch (IOException e) {
                throw e;
            } catch (Exception e) {
                throw translateError(e);
            }
        }
    }

    private DiskShare shareFor(CredentialStore.Server server, String shareName) throws IOException {
        if (shareName == null || shareName.isEmpty()) throw new IOException("请指定共享文件夹名称");
        ActiveSession active = sessionFor(server);
        DiskShare share = active.shares.get(shareName);
        if (share != null && share.isConnected()) return share;
        synchronized (active.shares) {
            share = active.shares.get(shareName);
            if (share != null && share.isConnected()) return share;
            try {
                Share raw = active.session.connectShare(shareName);
                if (!(raw instanceof DiskShare)) {
                    try { raw.close(); } catch (Exception ignored) { }
                    throw new IOException("该共享不是文件夹共享");
                }
                DiskShare ds = (DiskShare) raw;
                active.shares.put(shareName, ds);
                return ds;
            } catch (IOException e) {
                throw e;
            } catch (Exception e) {
                evict(server.id);
                throw translateError(e);
            }
        }
    }

    private static boolean isNotFound(SMBApiException e) {
        long code = e.getStatusCode();
        return code == 0xC0000034L || code == 0xC000003AL || code == 0xC000000FL;
    }

    private static boolean folderExists(DiskShare share, String smbPath) {
        try { return share.folderExists(smbPath); }
        catch (SMBApiException e) { if (isNotFound(e)) return false; throw e; }
    }

    private static boolean fileExists(DiskShare share, String smbPath) {
        try { return share.fileExists(smbPath); }
        catch (SMBApiException e) { if (isNotFound(e)) return false; throw e; }
    }

    static IOException translateError(Exception e) {
        if (e instanceof IOException) return (IOException) e;
        String msg = e.getMessage() == null ? "" : e.getMessage();
        String lower = msg.toLowerCase(java.util.Locale.ROOT);
        if (e instanceof SMBApiException) {
            long code = ((SMBApiException) e).getStatusCode();
            if (code == 0xC000006DL || code == 0xC000006AL || code == 0xC000006EL || lower.contains("logon_failure")) {
                return new IOException("NAS 账号或密码错误，请检查凭据");
            }
            if (code == 0xC0000022L || lower.contains("access_denied")) {
                return new IOException("没有访问该目录或文件的权限");
            }
            if (code == 0xC00000CCL || lower.contains("bad_network_name")) {
                return new IOException("找不到指定的共享文件夹");
            }
            if (isNotFound((SMBApiException) e) || lower.contains("object_name_not_found") || lower.contains("no_such_file")) {
                return new IOException("文件或目录不存在");
            }
            if (code == 0xC0000035L || lower.contains("object_name_collision")) {
                return new IOException("目标位置已有同名文件");
            }
        }
        if (lower.contains("timed out") || lower.contains("timeout")) return new IOException("连接 NAS 超时，请确认设备在线且在同一网络");
        if (lower.contains("refused") || lower.contains("unreachable") || lower.contains("unknownhost")) {
            return new IOException("无法连接 NAS，请检查地址和网络");
        }
        return new IOException(msg.isEmpty() ? "SMB 操作失败" : "SMB 错误：" + msg, e);
    }

    private static String toSmbPath(String relPath) {
        return RemoteEntry.normalizeRel(relPath).replace('/', '\\');
    }

    /** Verifies credentials and enumerates visible disk shares via IPC$/srvsvc NetrShareEnum. */
    List<String> listShares(CredentialStore.Server server) throws IOException {
        ActiveSession active = sessionFor(server);
        try (Share raw = active.session.connectShare("IPC$")) {
            if (!(raw instanceof PipeShare)) throw new IOException("无法连接 IPC$ 枚举共享");
            PipeShare ipc = (PipeShare) raw;
            try (NamedPipe pipe = ipc.open(
                    "srvsvc",
                    SMB2ImpersonationLevel.Impersonation,
                    EnumSet.of(AccessMask.GENERIC_READ, AccessMask.GENERIC_WRITE),
                    EnumSet.of(FileAttributes.FILE_ATTRIBUTE_NORMAL),
                    SMB2ShareAccess.ALL,
                    SMB2CreateDisposition.FILE_OPEN,
                    EnumSet.noneOf(SMB2CreateOptions.class))) {
                byte[] bindAck = pipe.transact(buildSrvsvcBind());
                if (bindAck.length < 24 || (bindAck[2] & 0xFF) != 12) {
                    throw new IOException("服务器拒绝共享枚举");
                }
                byte[] req = buildNetrShareEnumRequest("\\\\" + server.host);
                byte[] first = pipe.transact(req);
                byte[] stub = readFullRpcStub(pipe, first);
                return parseShareInfo1(stub);
            }
        } catch (IOException e) {
            throw e;
        } catch (Exception e) {
            throw translateError(e);
        }
    }

    void testShare(CredentialStore.Server server, String shareName) throws IOException {
        DiskShare share = shareFor(server, shareName);
        try {
            share.list("");
        } catch (Exception e) {
            evict(server.id);
            throw translateError(e);
        }
    }

    List<RemoteEntry> listDir(CredentialStore.Server server, String shareName, String relPath) throws IOException {
        String norm = RemoteEntry.normalizeRel(relPath);
        String smbPath = toSmbPath(norm);
        try {
            DiskShare share = shareFor(server, shareName);
            List<FileIdBothDirectoryInformation> raw = share.list(smbPath);
            List<RemoteEntry> out = new ArrayList<>();
            for (FileIdBothDirectoryInformation item : raw) {
                String name = item.getFileName();
                if (name == null || name.isEmpty() || ".".equals(name) || "..".equals(name)) continue;
                long attrs = item.getFileAttributes();
                if ((attrs & FILE_ATTR_REPARSE) != 0 || (attrs & FILE_ATTR_OFFLINE) != 0) continue;
                boolean dir = (attrs & FILE_ATTR_DIRECTORY) != 0;
                long size = dir ? 0 : item.getEndOfFile();
                long mtime = item.getLastWriteTime() != null ? item.getLastWriteTime().toEpochMillis() : 0;
                String fid = item.getFileId() != 0 ? Long.toHexString(item.getFileId()) : "";
                out.add(new RemoteEntry(name, RemoteEntry.join(norm, name), dir, size, mtime, fid));
            }
            return out;
        } catch (IOException e) {
            throw e;
        } catch (Exception e) {
            evict(server.id);
            throw translateError(e);
        }
    }

    RemoteEntry stat(CredentialStore.Server server, String shareName, String relPath) throws IOException {
        String norm = RemoteEntry.normalizeRel(relPath);
        String smbPath = toSmbPath(norm);
        try {
            DiskShare share = shareFor(server, shareName);
            FileAllInformation info = share.getFileInformation(smbPath);
            boolean dir = info.getStandardInformation().isDirectory();
            long size = dir ? 0 : info.getStandardInformation().getEndOfFile();
            long mtime = info.getBasicInformation().getLastWriteTime() != null
                ? info.getBasicInformation().getLastWriteTime().toEpochMillis() : 0;
            String fid = info.getInternalInformation().getIndexNumber() != 0
                ? Long.toHexString(info.getInternalInformation().getIndexNumber()) : "";
            int slash = norm.lastIndexOf('/');
            String name = slash >= 0 ? norm.substring(slash + 1) : norm;
            return new RemoteEntry(name, norm, dir, size, mtime, fid);
        } catch (IOException e) {
            throw e;
        } catch (Exception e) {
            throw translateError(e);
        }
    }

    boolean exists(CredentialStore.Server server, String shareName, String relPath) throws IOException {
        String smbPath = toSmbPath(relPath);
        try {
            DiskShare share = shareFor(server, shareName);
            return fileExists(share, smbPath) || folderExists(share, smbPath);
        } catch (IOException e) {
            throw e;
        } catch (Exception e) {
            throw translateError(e);
        }
    }

    Images.ImageSource source(CredentialStore.Server server, String shareName, String relPath) {
        String smbPath = toSmbPath(relPath);
        return new Images.ImageSource() {
            @Override
            public InputStream open() throws IOException {
                try {
                    DiskShare share = shareFor(server, shareName);
                    File file = share.openFile(
                        smbPath,
                        EnumSet.of(AccessMask.GENERIC_READ),
                        null,
                        SMB2ShareAccess.ALL,
                        SMB2CreateDisposition.FILE_OPEN,
                        EnumSet.of(SMB2CreateOptions.FILE_NON_DIRECTORY_FILE));
                    long total = file.getFileInformation().getStandardInformation().getEndOfFile();
                    return new InputStream() {
                        private final byte[] chunk = new byte[65536];
                        private int bufPos, bufLen;
                        private long filePos;
                        private boolean closed;

                        private boolean fill() throws IOException {
                            if (filePos >= total) return false;
                            int want = (int) Math.min(chunk.length, total - filePos);
                            int n = file.read(chunk, filePos, 0, want);
                            if (n <= 0) return false;
                            filePos += n;
                            bufPos = 0;
                            bufLen = n;
                            return true;
                        }

                        @Override
                        public int read() throws IOException {
                            if (bufPos >= bufLen && !fill()) return -1;
                            return chunk[bufPos++] & 0xFF;
                        }

                        @Override
                        public int read(byte[] b, int off, int len) throws IOException {
                            if (len <= 0) return 0;
                            if (bufPos >= bufLen && !fill()) return -1;
                            int take = Math.min(len, bufLen - bufPos);
                            System.arraycopy(chunk, bufPos, b, off, take);
                            bufPos += take;
                            return take;
                        }

                        @Override
                        public void close() {
                            if (!closed) {
                                closed = true;
                                try { file.close(); } catch (Exception ignored) { }
                            }
                        }
                    };
                } catch (IOException e) {
                    throw e;
                } catch (Exception e) {
                    evict(server.id);
                    throw translateError(e);
                }
            }

            @Override
            public byte[] readRange(long offset, int length) throws IOException {
                if (offset < 0 || length <= 0) return new byte[0];
                try {
                    DiskShare share = shareFor(server, shareName);
                    try (File file = share.openFile(
                            smbPath,
                            EnumSet.of(AccessMask.GENERIC_READ),
                            null,
                            SMB2ShareAccess.ALL,
                            SMB2CreateDisposition.FILE_OPEN,
                            EnumSet.of(SMB2CreateOptions.FILE_NON_DIRECTORY_FILE))) {
                        ByteArrayOutputStream out = new ByteArrayOutputStream(Math.min(length, 65536));
                        byte[] buf = new byte[Math.min(length, 65536)];
                        long pos = offset;
                        int remaining = length;
                        while (remaining > 0) {
                            int want = Math.min(buf.length, remaining);
                            int n = file.read(buf, pos, 0, want);
                            if (n <= 0) break;
                            out.write(buf, 0, n);
                            pos += n;
                            remaining -= n;
                        }
                        return out.toByteArray();
                    }
                } catch (IOException e) {
                    throw e;
                } catch (Exception e) {
                    evict(server.id);
                    throw translateError(e);
                }
            }
        };
    }

    String hash(CredentialStore.Server server, String shareName, String relPath) throws IOException {
        try (InputStream in = source(server, shareName, relPath).open()) {
            MessageDigest md = MessageDigest.getInstance("SHA-256");
            byte[] buf = new byte[65536];
            for (int n; (n = in.read(buf)) != -1; ) md.update(buf, 0, n);
            return Documents.hex(md.digest());
        } catch (IOException e) {
            throw e;
        } catch (Exception e) {
            throw new IOException("无法计算文件校验值", e);
        }
    }

    void mkdir(CredentialStore.Server server, String shareName, String relPath, boolean reuse) throws IOException {
        String norm = RemoteEntry.normalizeRel(relPath);
        String smbPath = toSmbPath(norm);
        try {
            DiskShare share = shareFor(server, shareName);
            if (folderExists(share, smbPath)) {
                if (!reuse) throw new IOException("回收目录名称冲突");
                return;
            }
            if (fileExists(share, smbPath)) throw new IOException("回收目录名称冲突");
            share.mkdir(smbPath);
        } catch (IOException e) {
            throw e;
        } catch (Exception e) {
            throw translateError(e);
        }
    }

    /** Atomic server-side SMB2 rename; never overwrites an existing target. */
    void move(CredentialStore.Server server, String shareName, String fromRel, String toRel) throws IOException {
        String fromSmb = toSmbPath(fromRel);
        String toSmb = toSmbPath(toRel);
        try {
            DiskShare share = shareFor(server, shareName);
            if (fileExists(share, toSmb) || folderExists(share, toSmb)) {
                throw new IOException("原位置已有同名文件，未覆盖");
            }
            try (File file = share.openFile(
                    fromSmb,
                    EnumSet.of(AccessMask.DELETE, AccessMask.FILE_READ_ATTRIBUTES),
                    null,
                    SMB2ShareAccess.ALL,
                    SMB2CreateDisposition.FILE_OPEN,
                    EnumSet.of(SMB2CreateOptions.FILE_NON_DIRECTORY_FILE))) {
                file.rename(toSmb, false);
            }
        } catch (IOException e) {
            throw e;
        } catch (Exception e) {
            throw translateError(e);
        }
    }

    void delete(CredentialStore.Server server, String shareName, String relPath) throws IOException {
        String smbPath = toSmbPath(relPath);
        try {
            DiskShare share = shareFor(server, shareName);
            share.rm(smbPath);
        } catch (IOException e) {
            throw e;
        } catch (Exception e) {
            throw translateError(e);
        }
    }

    byte[] readBytes(CredentialStore.Server server, String shareName, String relPath, int maxBytes) throws IOException {
        try (InputStream in = source(server, shareName, relPath).open()) {
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buf = new byte[65536];
            int total = 0;
            for (int n; (n = in.read(buf)) != -1; ) {
                total += n;
                if (total > maxBytes) throw new IOException("远程文件过大，超出元数据写入上限");
                out.write(buf, 0, n);
            }
            return out.toByteArray();
        }
    }

    void writeFileAtomic(CredentialStore.Server server, String shareName, String relPath, byte[] data) throws IOException {
        String norm = RemoteEntry.normalizeRel(relPath);
        int slash = norm.lastIndexOf('/');
        String dir = slash >= 0 ? norm.substring(0, slash + 1) : "";
        String id = java.util.UUID.randomUUID().toString().replace("-", "");
        String tempRel = dir + ".photodesk-meta-" + id + ".tmp";
        String bakRel = dir + ".photodesk-bak-" + id + ".tmp";
        String targetSmb = toSmbPath(norm);
        String tempSmb = toSmbPath(tempRel);
        String bakSmb = toSmbPath(bakRel);
        boolean movedOriginal = false;
        try {
            DiskShare share = shareFor(server, shareName);
            try (File file = share.openFile(
                    tempSmb,
                    EnumSet.of(AccessMask.GENERIC_WRITE),
                    EnumSet.of(FileAttributes.FILE_ATTRIBUTE_NORMAL),
                    SMB2ShareAccess.ALL,
                    SMB2CreateDisposition.FILE_CREATE,
                    EnumSet.of(SMB2CreateOptions.FILE_NON_DIRECTORY_FILE))) {
                int off = 0;
                while (off < data.length) {
                    int chunk = Math.min(65536, data.length - off);
                    long written = file.write(data, (long) off, off, chunk);
                    if (written <= 0) throw new IOException("写入远程临时文件失败");
                    off += (int) written;
                }
            }
            if (fileExists(share, targetSmb)) {
                move(server, shareName, norm, bakRel);
                movedOriginal = true;
            }
            move(server, shareName, tempRel, norm);
            if (movedOriginal) {
                try { delete(server, shareName, bakRel); } catch (Exception ignored) { }
            }
        } catch (IOException e) {
            if (movedOriginal) {
                try { if (!exists(server, shareName, norm)) move(server, shareName, bakRel, norm); } catch (Exception ignored) { }
            }
            try { if (exists(server, shareName, tempRel)) delete(server, shareName, tempRel); } catch (Exception ignored) { }
            throw e;
        } catch (Exception e) {
            if (movedOriginal) {
                try { if (!exists(server, shareName, norm)) move(server, shareName, bakRel, norm); } catch (Exception ignored) { }
            }
            try { if (exists(server, shareName, tempRel)) delete(server, shareName, tempRel); } catch (Exception ignored) { }
            throw translateError(e);
        }
    }

    // ---- Minimal DCE/RPC v5 SRVSVC NetrShareEnum Level 1 ----

    private static byte[] buildSrvsvcBind() {
        ByteBuffer b = ByteBuffer.allocate(72).order(ByteOrder.LITTLE_ENDIAN);
        b.put((byte) 5).put((byte) 0).put((byte) 11).put((byte) 0x03); // ver 5.0, BIND, FIRST|LAST
        b.put(new byte[]{0x10, 0x00, 0x00, 0x00}); // NDR little-endian
        b.putShort((short) 72).putShort((short) 0).putInt(1); // frag_len, auth_len, call_id
        b.putShort((short) 4280).putShort((short) 4280).putInt(0); // max_xmit, max_recv, assoc_group
        b.put((byte) 1).put((byte) 0).putShort((short) 0); // 1 context item
        b.putShort((short) 0).put((byte) 1).put((byte) 0); // ctx_id=0, 1 transfer syntax
        // SRVSVC UUID 4b324fc8-1670-01d3-1278-5a47bf6ee188 v3.0
        b.put(new byte[]{
            (byte) 0xc8, 0x4f, 0x32, 0x4b, 0x70, 0x16, (byte) 0xd3, 0x01,
            0x12, 0x78, 0x5a, 0x47, (byte) 0xbf, 0x6e, (byte) 0xe1, (byte) 0x88
        });
        b.putInt(3);
        // NDR UUID 8a885d04-1ceb-11c9-9fe8-08002b104860 v2.0
        b.put(new byte[]{
            0x04, 0x5d, (byte) 0x88, (byte) 0x8a, (byte) 0xeb, 0x1c, (byte) 0xc9, 0x11,
            (byte) 0x9f, (byte) 0xe8, 0x08, 0x00, 0x2b, 0x10, 0x48, 0x60
        });
        b.putInt(2);
        return b.array();
    }

    private static byte[] buildNetrShareEnumRequest(String serverUnc) {
        byte[] nameBytes = (serverUnc + "\0").getBytes(StandardCharsets.UTF_16LE);
        int chars = serverUnc.length() + 1;
        int paddedName = (nameBytes.length + 3) & ~3;
        int stubLen = 16 + paddedName + 32;
        int totalLen = 24 + stubLen;
        ByteBuffer b = ByteBuffer.allocate(totalLen).order(ByteOrder.LITTLE_ENDIAN);
        // RPC REQUEST header (24 bytes)
        b.put((byte) 5).put((byte) 0).put((byte) 0).put((byte) 0x03); // ver 5.0, REQUEST, FIRST|LAST
        b.put(new byte[]{0x10, 0x00, 0x00, 0x00});
        b.putShort((short) totalLen).putShort((short) 0).putInt(2);
        b.putInt(stubLen).putShort((short) 0).putShort((short) 15); // alloc_hint, ctx_id=0, opnum=15 (NetrShareEnum)
        // ServerName unique pointer + conformant varying string
        b.putInt(0x00020000);
        b.putInt(chars).putInt(0).putInt(chars);
        b.put(nameBytes);
        for (int i = nameBytes.length; i < paddedName; i++) b.put((byte) 0);
        // InfoStruct: Level=1, Switch=1, Level1Ptr, EntriesRead=0, Buffer=NULL
        b.putInt(1).putInt(1).putInt(0x00020004).putInt(0).putInt(0);
        // PreferedMaximumLength = -1, ResumeHandle ptr + 0
        b.putInt(-1).putInt(0x00020008).putInt(0);
        return b.array();
    }

    private static byte[] readFullRpcStub(NamedPipe pipe, byte[] firstFrag) throws IOException {
        ByteArrayOutputStream stub = new ByteArrayOutputStream();
        byte[] frag = firstFrag;
        int guard = 0;
        while (frag != null && frag.length >= 24 && guard++ < 64) {
            int ptype = frag[2] & 0xFF;
            int flags = frag[3] & 0xFF;
            if (ptype != 2) throw new IOException("共享枚举响应异常");
            int fragLen = (frag[8] & 0xFF) | ((frag[9] & 0xFF) << 8);
            int authLen = (frag[10] & 0xFF) | ((frag[11] & 0xFF) << 8);
            int payloadEnd = Math.min(frag.length, fragLen - authLen);
            if (payloadEnd > 24) stub.write(frag, 24, payloadEnd - 24);
            if ((flags & 0x02) != 0) break; // PFC_LAST_FRAG
            byte[] next = new byte[4280];
            int n = pipe.read(next);
            if (n <= 0) break;
            frag = java.util.Arrays.copyOf(next, n);
        }
        return stub.toByteArray();
    }

    static List<String> parseShareInfo1(byte[] stub) throws IOException {
        if (stub.length < 24) return Collections.emptyList();
        ByteBuffer b = ByteBuffer.wrap(stub).order(ByteOrder.LITTLE_ENDIAN);
        int level = b.getInt();
        int sw = b.getInt();
        int level1Ptr = b.getInt();
        if (level != 1 || sw != 1 || level1Ptr == 0) return Collections.emptyList();
        int count = b.getInt();
        int bufPtr = b.getInt();
        if (count <= 0 || bufPtr == 0) return Collections.emptyList();
        int maxCount = b.getInt();
        int n = Math.min(count, maxCount);
        int[] namePtrs = new int[n];
        int[] types = new int[n];
        int[] remarkPtrs = new int[n];
        for (int i = 0; i < n; i++) {
            if (b.remaining() < 12) break;
            namePtrs[i] = b.getInt();
            types[i] = b.getInt();
            remarkPtrs[i] = b.getInt();
        }
        List<String> shares = new ArrayList<>();
        for (int i = 0; i < n; i++) {
            String name = namePtrs[i] != 0 ? readNdrUtf16(b) : "";
            if (remarkPtrs[i] != 0) readNdrUtf16(b);
            int baseType = types[i] & 0x0FFFFFFF;
            boolean special = (types[i] & 0x80000000) != 0;
            if (baseType == 0 && !special && !name.isEmpty() && !name.endsWith("$")) {
                shares.add(name);
            }
        }
        Collections.sort(shares, String.CASE_INSENSITIVE_ORDER);
        return shares;
    }

    private static String readNdrUtf16(ByteBuffer b) {
        int pos = b.position();
        int pad = (4 - (pos & 3)) & 3;
        if (b.remaining() < pad + 12) return "";
        b.position(pos + pad);
        b.getInt(); // max_count
        b.getInt(); // offset
        int actual = b.getInt();
        int byteLen = actual * 2;
        if (actual <= 0 || byteLen > b.remaining()) return "";
        byte[] bytes = new byte[byteLen];
        b.get(bytes);
        int end = (actual > 0 && bytes[byteLen - 1] == 0 && bytes[byteLen - 2] == 0) ? byteLen - 2 : byteLen;
        return new String(bytes, 0, end, StandardCharsets.UTF_16LE);
    }
}
