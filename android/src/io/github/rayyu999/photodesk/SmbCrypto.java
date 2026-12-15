package io.github.rayyu999.photodesk;

import com.hierynomus.security.AEADBlockCipher;
import com.hierynomus.security.Cipher;
import com.hierynomus.security.DerivationFunction;
import com.hierynomus.security.Mac;
import com.hierynomus.security.MessageDigest;
import com.hierynomus.security.SecurityException;
import com.hierynomus.security.SecurityProvider;
import com.hierynomus.security.jce.JceSecurityProvider;

import java.io.ByteArrayOutputStream;
import java.util.Arrays;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;

/**
 * Android-safe SMB2/3 SecurityProvider backed by platform JCA plus compact
 * pure-Java implementations of AES-CMAC (RFC 4493), RC4, and AES-CCM (RFC 3610).
 * Avoids shipping BouncyCastle while supporting SMB 2.0.2 through SMB 3.1.1.
 */
final class SmbCrypto implements SecurityProvider {
    private final JceSecurityProvider jce = new JceSecurityProvider();

    @Override
    public MessageDigest getDigest(String name) throws SecurityException {
        return jce.getDigest(name);
    }

    @Override
    public Mac getMac(String name) throws SecurityException {
        if ("AESCMAC".equalsIgnoreCase(name)) return new AesCmac();
        if ("HMACSHA256".equalsIgnoreCase(name)) return jce.getMac("HmacSHA256");
        if ("HMACMD5".equalsIgnoreCase(name)) return jce.getMac("HmacMD5");
        return jce.getMac(name);
    }

    @Override
    public Cipher getCipher(String name) throws SecurityException {
        if ("RC4".equalsIgnoreCase(name) || "ARCFOUR".equalsIgnoreCase(name)) return new Rc4Cipher();
        return jce.getCipher(name);
    }

    @Override
    public AEADBlockCipher getAEADBlockCipher(String name) throws SecurityException {
        if ("AES/CCM/NoPadding".equalsIgnoreCase(name)) return new AesCcm();
        return jce.getAEADBlockCipher(name);
    }

    @Override
    public DerivationFunction getDerivationFunction(String name) throws SecurityException {
        return jce.getDerivationFunction(name);
    }

    private static byte[] aesBlock(javax.crypto.Cipher aes, byte[] block) {
        try {
            return aes.doFinal(block);
        } catch (Exception e) {
            throw new IllegalStateException("AES block failed", e);
        }
    }

    private static javax.crypto.Cipher newAesEcb(byte[] key) throws SecurityException {
        try {
            javax.crypto.Cipher c = javax.crypto.Cipher.getInstance("AES/ECB/NoPadding");
            c.init(javax.crypto.Cipher.ENCRYPT_MODE, new SecretKeySpec(key, "AES"));
            return c;
        } catch (Exception e) {
            throw new SecurityException(e);
        }
    }

    // RFC 4493 AES-CMAC for SMB 3.x packet signing.
    static final class AesCmac implements Mac {
        private javax.crypto.Cipher aes;
        private byte[] k1, k2;
        private final byte[] state = new byte[16];
        private final byte[] buf = new byte[16];
        private int bufLen;

        @Override
        public void init(byte[] key) throws SecurityException {
            aes = newAesEcb(key);
            byte[] l = aesBlock(aes, new byte[16]);
            k1 = doubleRb(l);
            k2 = doubleRb(k1);
            reset();
        }

        private static byte[] doubleRb(byte[] in) {
            byte[] out = new byte[16];
            int carry = 0;
            for (int i = 15; i >= 0; i--) {
                int v = (in[i] & 0xFF) << 1;
                out[i] = (byte) (v | carry);
                carry = (v >>> 8) & 1;
            }
            if (carry != 0) out[15] ^= (byte) 0x87;
            return out;
        }

        private void mixBlock(byte[] block, int off) {
            for (int i = 0; i < 16; i++) state[i] ^= block[off + i];
            byte[] enc = aesBlock(aes, state);
            System.arraycopy(enc, 0, state, 0, 16);
        }

        @Override
        public void update(byte b) {
            update(new byte[]{b}, 0, 1);
        }

        @Override
        public void update(byte[] data) {
            update(data, 0, data.length);
        }

        @Override
        public void update(byte[] data, int off, int len) {
            if (len <= 0) return;
            if (bufLen == 16) {
                mixBlock(buf, 0);
                bufLen = 0;
            }
            while (len > 0) {
                if (bufLen == 0 && len > 16) {
                    mixBlock(data, off);
                    off += 16;
                    len -= 16;
                } else {
                    int take = Math.min(16 - bufLen, len);
                    System.arraycopy(data, off, buf, bufLen, take);
                    bufLen += take;
                    off += take;
                    len -= take;
                    if (bufLen == 16 && len > 0) {
                        mixBlock(buf, 0);
                        bufLen = 0;
                    }
                }
            }
        }

        @Override
        public byte[] doFinal() {
            byte[] last = new byte[16];
            if (bufLen == 16) {
                for (int i = 0; i < 16; i++) last[i] = (byte) (buf[i] ^ k1[i]);
            } else {
                System.arraycopy(buf, 0, last, 0, bufLen);
                last[bufLen] = (byte) 0x80;
                for (int i = 0; i < 16; i++) last[i] ^= k2[i];
            }
            mixBlock(last, 0);
            byte[] mac = Arrays.copyOf(state, 16);
            reset();
            return mac;
        }

        @Override
        public void reset() {
            Arrays.fill(state, (byte) 0);
            Arrays.fill(buf, (byte) 0);
            bufLen = 0;
        }
    }

    // Standard RC4 stream cipher for NTLM session key exchange.
    static final class Rc4Cipher implements Cipher {
        private final byte[] s = new byte[256];
        private int x, y;
        private byte[] savedKey;

        @Override
        public void init(CryptMode mode, byte[] key) {
            savedKey = Arrays.copyOf(key, key.length);
            reset();
        }

        @Override
        public int update(byte[] in, int inOff, int bytes, byte[] out, int outOff) {
            for (int i = 0; i < bytes; i++) {
                x = (x + 1) & 0xFF;
                y = (y + (s[x] & 0xFF)) & 0xFF;
                byte tmp = s[x]; s[x] = s[y]; s[y] = tmp;
                int k = s[((s[x] & 0xFF) + (s[y] & 0xFF)) & 0xFF] & 0xFF;
                out[outOff + i] = (byte) (in[inOff + i] ^ k);
            }
            return bytes;
        }

        @Override
        public int doFinal(byte[] out, int outOff) {
            return 0;
        }

        @Override
        public void reset() {
            x = y = 0;
            for (int i = 0; i < 256; i++) s[i] = (byte) i;
            if (savedKey == null || savedKey.length == 0) return;
            int j = 0;
            for (int i = 0; i < 256; i++) {
                j = (j + (s[i] & 0xFF) + (savedKey[i % savedKey.length] & 0xFF)) & 0xFF;
                byte tmp = s[i]; s[i] = s[j]; s[j] = tmp;
            }
        }
    }

    // RFC 3610 AES-CCM for SMB 3.0 / 3.0.2 encrypted transport.
    static final class AesCcm implements AEADBlockCipher {
        private javax.crypto.Cipher aes;
        private Cipher.CryptMode mode;
        private byte[] nonce;
        private int tagLen;
        private final ByteArrayOutputStream aad = new ByteArrayOutputStream();
        private final ByteArrayOutputStream input = new ByteArrayOutputStream();

        @Override
        public void init(Cipher.CryptMode mode, byte[] key, GCMParameterSpec spec) throws SecurityException {
            this.mode = mode;
            this.aes = newAesEcb(key);
            this.nonce = Arrays.copyOf(spec.getIV(), spec.getIV().length);
            this.tagLen = spec.getTLen() / 8;
            if (nonce.length < 7 || nonce.length > 13 || tagLen < 4 || tagLen > 16 || (tagLen & 1) != 0) {
                throw new SecurityException("Invalid AES-CCM parameters");
            }
            reset();
        }

        @Override
        public void updateAAD(byte[] data, int off, int len) {
            aad.write(data, off, len);
        }

        @Override
        public byte[] update(byte[] data, int off, int len) {
            input.write(data, off, len);
            return new byte[0];
        }

        @Override
        public byte[] doFinal(byte[] data, int off, int len) throws SecurityException {
            if (data != null && len > 0) input.write(data, off, len);
            byte[] all = input.toByteArray();
            byte[] assoc = aad.toByteArray();
            reset();
            int q = 15 - nonce.length;
            if (mode == Cipher.CryptMode.ENCRYPT) {
                byte[] tag = cbcMac(assoc, all, q);
                byte[] out = new byte[all.length + tagLen];
                ctrXor(all, 0, out, 0, all.length, q);
                byte[] s0 = counterBlock(0, q);
                for (int i = 0; i < tagLen; i++) out[all.length + i] = (byte) (tag[i] ^ s0[i]);
                return out;
            } else {
                if (all.length < tagLen) throw new SecurityException("AES-CCM ciphertext too short");
                int ptLen = all.length - tagLen;
                byte[] pt = new byte[ptLen];
                ctrXor(all, 0, pt, 0, ptLen, q);
                byte[] expected = cbcMac(assoc, pt, q);
                byte[] s0 = counterBlock(0, q);
                int diff = 0;
                for (int i = 0; i < tagLen; i++) diff |= (all[ptLen + i] ^ s0[i] ^ expected[i]) & 0xFF;
                if (diff != 0) throw new SecurityException("AES-CCM authentication tag mismatch");
                return pt;
            }
        }

        private byte[] counterBlock(int counter, int q) {
            byte[] a = new byte[16];
            a[0] = (byte) (q - 1);
            System.arraycopy(nonce, 0, a, 1, nonce.length);
            for (int i = 0; i < q; i++) a[15 - i] = (byte) (counter >>> (8 * i));
            return aesBlock(aes, a);
        }

        private void ctrXor(byte[] src, int srcOff, byte[] dst, int dstOff, int len, int q) {
            int blockNum = 1, pos = 0;
            while (pos < len) {
                byte[] s = counterBlock(blockNum++, q);
                int take = Math.min(16, len - pos);
                for (int i = 0; i < take; i++) dst[dstOff + pos + i] = (byte) (src[srcOff + pos + i] ^ s[i]);
                pos += take;
            }
        }

        private byte[] cbcMac(byte[] assoc, byte[] msg, int q) {
            byte[] b0 = new byte[16];
            int flags = (assoc.length > 0 ? 0x40 : 0) | (((tagLen - 2) / 2) << 3) | (q - 1);
            b0[0] = (byte) flags;
            System.arraycopy(nonce, 0, b0, 1, nonce.length);
            long mLen = msg.length;
            for (int i = 0; i < q; i++) b0[15 - i] = (byte) (mLen >>> (8 * i));
            byte[] x = aesBlock(aes, b0);
            if (assoc.length > 0) {
                ByteArrayOutputStream encoded = new ByteArrayOutputStream();
                if (assoc.length < 0xFF00) {
                    encoded.write((assoc.length >>> 8) & 0xFF);
                    encoded.write(assoc.length & 0xFF);
                } else {
                    encoded.write(0xFF); encoded.write(0xFE);
                    encoded.write((assoc.length >>> 24) & 0xFF);
                    encoded.write((assoc.length >>> 16) & 0xFF);
                    encoded.write((assoc.length >>> 8) & 0xFF);
                    encoded.write(assoc.length & 0xFF);
                }
                encoded.write(assoc, 0, assoc.length);
                byte[] ab = encoded.toByteArray();
                x = macFeed(x, ab);
            }
            if (msg.length > 0) x = macFeed(x, msg);
            return x;
        }

        private byte[] macFeed(byte[] x, byte[] data) {
            for (int off = 0; off < data.length; off += 16) {
                int take = Math.min(16, data.length - off);
                for (int i = 0; i < take; i++) x[i] ^= data[off + i];
                x = aesBlock(aes, x);
            }
            return x;
        }

        @Override
        public void reset() {
            aad.reset();
            input.reset();
        }
    }
}
