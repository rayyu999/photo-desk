package org.bouncycastle.util;

/** Minimal shim for smbj NtlmV2Functions without bundling BouncyCastle. */
public final class Arrays {
    private Arrays() {}

    public static byte[] copyOfRange(byte[] original, int from, int to) {
        return java.util.Arrays.copyOfRange(original, from, to);
    }
}
