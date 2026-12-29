package io.github.rayyu999.photodesk;

import org.w3c.dom.Attr;
import org.w3c.dom.Document;
import org.w3c.dom.Element;
import org.w3c.dom.NamedNodeMap;
import org.w3c.dom.Node;
import org.w3c.dom.NodeList;

import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.StringWriter;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.Comparator;
import java.util.List;
import java.util.Locale;

import javax.xml.XMLConstants;
import javax.xml.parsers.DocumentBuilder;
import javax.xml.parsers.DocumentBuilderFactory;
import javax.xml.transform.OutputKeys;
import javax.xml.transform.Transformer;
import javax.xml.transform.TransformerFactory;
import javax.xml.transform.dom.DOMSource;
import javax.xml.transform.stream.StreamResult;

/**
 * Lossless JPEG EXIF binary patcher (append-safe TIFF preserving MakerNotes,
 * GPS, orientation, thumbnails and embedded XMP) plus standard Adobe XMP
 * sidecar reader/merger for RAW and non-JPEG formats.
 */
final class PhotoMetadata {
    private PhotoMetadata() {}

    static final int MAX_XMP_BYTES = 2 * 1024 * 1024;
    static final String NS_X = "adobe:ns:meta/";
    static final String NS_RDF = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    static final String NS_TIFF = "http://ns.adobe.com/tiff/1.0/";
    static final String NS_EXIF_EX = "http://cipa.jp/exif/1.0/";
    static final String NS_AUX = "http://ns.adobe.com/exif/1.0/aux/";
    static final String NS_DC = "http://purl.org/dc/elements/1.1/";
    static final String NS_XMP = "http://ns.adobe.com/xap/1.0/";
    static final String NS_PHOTODESK = "https://photodesk.app/ns/1.0/";
    static final String FILM_KEYWORD_PREFIX = "Film:";
    static final String ROLL_KEYWORD_PREFIX = "Roll:";
    private static final int MAX_TAG_COUNT = 30;
    private static final int MAX_TAG_LENGTH = 32;
    private static final byte[] EXIF_PREFIX = "Exif\0\0".getBytes(StandardCharsets.US_ASCII);
    private static final byte[] XMP_PREFIX = "http://ns.adobe.com/xap/1.0/\0".getBytes(StandardCharsets.US_ASCII);

    static final class XmpGear {
        boolean hasCamera;
        String camera;
        boolean hasLens;
        String lens;
        boolean hasFilm;
        String film;
        boolean hasRoll;
        String roll;
        boolean hasRating;
        int rating;
        boolean hasTags;
        List<String> tags = Collections.emptyList();
    }

    static final class GearPair {
        final String camera;
        final String lens;
        GearPair(String camera, String lens) {
            this.camera = camera;
            this.lens = lens;
        }
    }

    static boolean isJpegName(String name) {
        if (name == null) return false;
        String lower = name.toLowerCase(Locale.ROOT);
        return lower.endsWith(".jpg") || lower.endsWith(".jpeg");
    }

    static String stemOf(String name) {
        if (name == null) return "";
        int dot = name.lastIndexOf('.');
        return dot > 0 ? name.substring(0, dot) : name;
    }

    static String defaultSidecarName(String name) {
        return stemOf(name) + ".xmp";
    }

    static String cleanMeta(String raw) {
        if (raw == null) return null;
        String text = raw.replace('\0', ' ').trim().replaceAll("\\s+", " ");
        if (text.isEmpty() || text.replace("-", "").isEmpty() ||
                text.equalsIgnoreCase("unknown") || text.equalsIgnoreCase("n/a")) return null;
        return text;
    }

    static String combineLens(String make, String model) {
        if (model == null) return null;
        if (make == null || model.toLowerCase(Locale.ROOT).contains(make.toLowerCase(Locale.ROOT))) return model;
        String lower = model.toLowerCase(Locale.ROOT);
        String[] prefixes = { "fe ", "e ", "xf", "xc", "gf", "rf", "ef", "nikkor", "lumix", "leica", "iphone", "pixel", "zeiss", "sigma", "tamron", "viltrox" };
        for (String p : prefixes) {
            if (lower.startsWith(p)) return model;
        }
        return make + " " + model;
    }

    static String inferCameraMake(String camera) {
        if (camera == null) return null;
        String raw = camera.trim();
        if (raw.isEmpty()) return null;
        String u = raw.toUpperCase(Locale.ROOT);
        if (u.startsWith("FUJIFILM") || u.startsWith("FUJI ") || u.startsWith("X-T") || u.startsWith("X-PRO") ||
                u.startsWith("X-E") || u.startsWith("X-H") || u.startsWith("X-S") || u.startsWith("X-M") ||
                u.startsWith("X100") || u.startsWith("GFX")) return "FUJIFILM";
        if (u.startsWith("SONY") || u.startsWith("ILCE-") || u.startsWith("ILME-") || u.startsWith("DSC-")) return "SONY";
        if (u.startsWith("CANON") || u.startsWith("EOS ") || u.startsWith("AUTOBOY") || u.startsWith("SURE SHOT") || u.startsWith("PRIMA ")) return "Canon";
        if (u.startsWith("NIKON")) return "NIKON CORPORATION";
        if (u.startsWith("LEICA")) return "LEICA CAMERA AG";
        if (u.startsWith("RICOH") || u.startsWith("GR III") || u.startsWith("GR II") || u.equals("GR")) return "RICOH IMAGING COMPANY, LTD.";
        if (u.startsWith("HASSELBLAD")) return "Hasselblad";
        if (u.startsWith("ROLLEI")) return "Rollei";
        if (u.startsWith("KONICA")) return "Konica";
        if (u.startsWith("MINOLTA")) return "Minolta";
        if (u.startsWith("CONTAX")) return "Contax";
        if (u.startsWith("OLYMPUS") || u.startsWith("OM-")) return "OLYMPUS CORPORATION";
        if (u.startsWith("PENTAX")) return "PENTAX";
        if (u.startsWith("MAMIYA")) return "Mamiya";
        if (u.startsWith("IPHONE") || u.startsWith("IPAD")) return "Apple";
        if (u.startsWith("PIXEL")) return "Google";
        if (u.startsWith("OPPO") || u.startsWith("PLP1") || u.startsWith("PKH1") || u.startsWith("PHN1") ||
                u.startsWith("PKU1") || u.startsWith("PKC1") || u.startsWith("PKB1") || u.startsWith("PHY1")) return "OPPO";
        if (u.startsWith("LUMIX") || u.startsWith("DC-") || u.startsWith("DMC-") || u.startsWith("PANASONIC")) return "Panasonic";
        if (u.startsWith("SIGMA")) return "SIGMA";
        return null;
    }

    // ---- Byte buffer helpers ----

    private static final class ByteList {
        byte[] data;
        int size;
        ByteList(int cap) { data = new byte[Math.max(16, cap)]; }
        ByteList(byte[] src) { data = Arrays.copyOf(src, src.length + 256); size = src.length; }
        void ensure(int extra) {
            if (size + extra > data.length) {
                data = Arrays.copyOf(data, Math.max(data.length * 2, size + extra));
            }
        }
        void add(int b) { ensure(1); data[size++] = (byte) b; }
        void addAll(byte[] b) { addAll(b, 0, b.length); }
        void addAll(byte[] b, int off, int len) { ensure(len); System.arraycopy(b, off, data, size, len); size += len; }
        void addU16(int v, boolean le) {
            if (le) { add(v & 0xFF); add((v >>> 8) & 0xFF); }
            else { add((v >>> 8) & 0xFF); add(v & 0xFF); }
        }
        void addU32(long v, boolean le) {
            if (le) { add((int) (v & 0xFF)); add((int) ((v >>> 8) & 0xFF)); add((int) ((v >>> 16) & 0xFF)); add((int) ((v >>> 24) & 0xFF)); }
            else { add((int) ((v >>> 24) & 0xFF)); add((int) ((v >>> 16) & 0xFF)); add((int) ((v >>> 8) & 0xFF)); add((int) (v & 0xFF)); }
        }
        void putU32(int pos, long v, boolean le) {
            if (le) {
                data[pos] = (byte) (v & 0xFF);
                data[pos + 1] = (byte) ((v >>> 8) & 0xFF);
                data[pos + 2] = (byte) ((v >>> 16) & 0xFF);
                data[pos + 3] = (byte) ((v >>> 24) & 0xFF);
            } else {
                data[pos] = (byte) ((v >>> 24) & 0xFF);
                data[pos + 1] = (byte) ((v >>> 16) & 0xFF);
                data[pos + 2] = (byte) ((v >>> 8) & 0xFF);
                data[pos + 3] = (byte) (v & 0xFF);
            }
        }
        byte[] toByteArray() { return Arrays.copyOf(data, size); }
    }

    private static int readU16(byte[] d, int o, boolean le) {
        int b0 = d[o] & 0xFF, b1 = d[o + 1] & 0xFF;
        return le ? (b0 | (b1 << 8)) : ((b0 << 8) | b1);
    }

    private static long readU32(byte[] d, int o, boolean le) {
        long b0 = d[o] & 0xFFL, b1 = d[o + 1] & 0xFFL, b2 = d[o + 2] & 0xFFL, b3 = d[o + 3] & 0xFFL;
        return le ? (b0 | (b1 << 8) | (b2 << 16) | (b3 << 24))
                  : ((b0 << 24) | (b1 << 16) | (b2 << 8) | b3);
    }

    private static boolean startsWith(byte[] data, int off, int len, byte[] prefix) {
        if (len < prefix.length) return false;
        for (int i = 0; i < prefix.length; i++) {
            if (data[off + i] != prefix[i]) return false;
        }
        return true;
    }

    private static final class IfdEntry {
        int tag;
        int type;
        long count;
        final byte[] raw = new byte[4];
        byte[] newAscii;
    }

    private static final class ParsedIfd {
        final List<IfdEntry> entries;
        final long nextOffset;
        ParsedIfd(List<IfdEntry> entries, long nextOffset) {
            this.entries = entries;
            this.nextOffset = nextOffset;
        }
    }

    private static ParsedIfd readIfd(byte[] tiff, int tiffLen, int offset, boolean le) throws IOException {
        if (offset < 8 || offset + 2 > tiffLen) throw new IOException("EXIF 结构无效");
        int count = readU16(tiff, offset, le);
        if (count > 512 || offset + 2 + count * 12 + 4 > tiffLen) throw new IOException("EXIF 目录项越界");
        List<IfdEntry> entries = new ArrayList<>(count);
        for (int i = 0; i < count; i++) {
            int p = offset + 2 + i * 12;
            IfdEntry e = new IfdEntry();
            e.tag = readU16(tiff, p, le);
            e.type = readU16(tiff, p + 2, le);
            e.count = readU32(tiff, p + 4, le);
            System.arraycopy(tiff, p + 8, e.raw, 0, 4);
            entries.add(e);
        }
        long next = readU32(tiff, offset + 2 + count * 12, le);
        return new ParsedIfd(entries, next);
    }

    private static IfdEntry asciiEntry(int tag, String text) {
        byte[] utf8 = text.getBytes(StandardCharsets.UTF_8);
        byte[] bytes = new byte[utf8.length + 1];
        System.arraycopy(utf8, 0, bytes, 0, utf8.length);
        IfdEntry e = new IfdEntry();
        e.tag = tag;
        e.type = 2;
        e.count = bytes.length;
        e.newAscii = bytes;
        return e;
    }

    private static IfdEntry longEntry(int tag, long value, boolean le) {
        IfdEntry e = new IfdEntry();
        e.tag = tag;
        e.type = 4;
        e.count = 1;
        ByteList tmp = new ByteList(4);
        tmp.addU32(value, le);
        System.arraycopy(tmp.data, 0, e.raw, 0, 4);
        return e;
    }

    private static void removeEntry(List<IfdEntry> entries, int tag) {
        for (int i = entries.size() - 1; i >= 0; i--) {
            if (entries.get(i).tag == tag) entries.remove(i);
        }
    }

    private static void setEntry(List<IfdEntry> entries, IfdEntry entry) {
        removeEntry(entries, entry.tag);
        entries.add(entry);
    }

    private static IfdEntry findEntry(List<IfdEntry> entries, int tag) {
        for (IfdEntry e : entries) {
            if (e.tag == tag) return e;
        }
        return null;
    }

    private static String readAsciiValue(byte[] tiff, int tiffLen, IfdEntry entry, boolean le) {
        if (entry.type != 2 || entry.count <= 0 || entry.count > 4096) return null;
        int n = (int) entry.count;
        byte[] bytes;
        if (n <= 4) {
            bytes = Arrays.copyOf(entry.raw, n);
        } else {
            int off = (int) readU32(entry.raw, 0, le);
            if (off < 8 || off + n > tiffLen) return null;
            bytes = Arrays.copyOfRange(tiff, off, off + n);
        }
        int end = bytes.length;
        for (int i = 0; i < bytes.length; i++) {
            if (bytes[i] == 0) { end = i; break; }
        }
        return cleanMeta(new String(bytes, 0, end, StandardCharsets.UTF_8));
    }

    private static void materializeEntries(List<IfdEntry> entries, ByteList tiff, boolean le) {
        Collections.sort(entries, new Comparator<IfdEntry>() {
            @Override public int compare(IfdEntry a, IfdEntry b) { return Integer.compare(a.tag, b.tag); }
        });
        for (IfdEntry e : entries) {
            if (e.newAscii == null) continue;
            byte[] bytes = e.newAscii;
            Arrays.fill(e.raw, (byte) 0);
            if (bytes.length <= 4) {
                System.arraycopy(bytes, 0, e.raw, 0, bytes.length);
            } else {
                if ((tiff.size & 1) == 1) tiff.add(0);
                long off = tiff.size;
                tiff.addAll(bytes);
                if ((tiff.size & 1) == 1) tiff.add(0);
                ByteList tmp = new ByteList(4);
                tmp.addU32(off, le);
                System.arraycopy(tmp.data, 0, e.raw, 0, 4);
            }
            e.newAscii = null;
        }
    }

    private static long writeIfd(List<IfdEntry> entries, long nextOffset, ByteList tiff,
                                 int reuseOffset, int reuseCapacity, boolean le) {
        ByteList table = new ByteList(2 + entries.size() * 12 + 4);
        table.addU16(entries.size(), le);
        for (IfdEntry e : entries) {
            table.addU16(e.tag, le);
            table.addU16(e.type, le);
            table.addU32(e.count, le);
            table.addAll(e.raw, 0, 4);
        }
        table.addU32(nextOffset, le);
        if (reuseOffset >= 8 && entries.size() <= reuseCapacity) {
            System.arraycopy(table.data, 0, tiff.data, reuseOffset, table.size);
            return reuseOffset;
        }
        if ((tiff.size & 1) == 1) tiff.add(0);
        long off = tiff.size;
        tiff.addAll(table.data, 0, table.size);
        return off;
    }

    private static byte[] patchTiff(byte[] original, boolean hasCamera, String camera,
                                    boolean hasLens, String lens) throws IOException {
        ByteList tiff;
        boolean le;
        int ifd0Offset;
        List<IfdEntry> ifd0Entries;
        long ifd0Next;
        int ifd0OldCount;

        if (original != null && original.length >= 8) {
            if (original[0] == 0x49 && original[1] == 0x49) le = true;
            else if (original[0] == 0x4D && original[1] == 0x4D) le = false;
            else throw new IOException("不支持的 EXIF 字节序");
            if (readU16(original, 2, le) != 42) throw new IOException("EXIF 头部标记无效");
            ifd0Offset = (int) readU32(original, 4, le);
            ParsedIfd p0 = readIfd(original, original.length, ifd0Offset, le);
            ifd0Entries = p0.entries;
            ifd0Next = p0.nextOffset;
            ifd0OldCount = p0.entries.size();
            tiff = new ByteList(original);
        } else {
            le = true;
            tiff = new ByteList(new byte[]{ 0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00 });
            ifd0Offset = -1;
            ifd0Entries = new ArrayList<>();
            ifd0Next = 0;
            ifd0OldCount = 0;
        }

        if (hasCamera) {
            String cleanCam = cleanMeta(camera);
            if (cleanCam != null) {
                setEntry(ifd0Entries, asciiEntry(0x0110, cleanCam));
                String make = inferCameraMake(cleanCam);
                if (make != null) setEntry(ifd0Entries, asciiEntry(0x010F, make));
                else removeEntry(ifd0Entries, 0x010F);
            } else {
                removeEntry(ifd0Entries, 0x0110);
                removeEntry(ifd0Entries, 0x010F);
            }
        }

        if (hasLens) {
            String cleanLens = cleanMeta(lens);
            IfdEntry ptr = findEntry(ifd0Entries, 0x8769);
            int exifOff = -1;
            List<IfdEntry> exifEntries = new ArrayList<>();
            long exifNext = 0;
            int exifOldCount = 0;
            if (ptr != null && ptr.count == 1) {
                exifOff = (int) readU32(ptr.raw, 0, le);
                ParsedIfd pe = readIfd(tiff.data, tiff.size, exifOff, le);
                exifEntries = pe.entries;
                exifNext = pe.nextOffset;
                exifOldCount = pe.entries.size();
            }
            if (cleanLens != null) {
                setEntry(exifEntries, asciiEntry(0xA434, cleanLens));
                removeEntry(exifEntries, 0xA433);
            } else {
                removeEntry(exifEntries, 0xA434);
                removeEntry(exifEntries, 0xA433);
            }
            if (!exifEntries.isEmpty() || exifOff >= 8) {
                materializeEntries(exifEntries, tiff, le);
                long newExifOff = writeIfd(exifEntries, exifNext, tiff, exifOff, exifOldCount, le);
                setEntry(ifd0Entries, longEntry(0x8769, newExifOff, le));
            }
        }

        materializeEntries(ifd0Entries, tiff, le);
        long newIfd0Off = writeIfd(ifd0Entries, ifd0Next, tiff, ifd0Offset, ifd0OldCount, le);
        tiff.putU32(4, newIfd0Off, le);
        if (tiff.size + 6 > 65533) throw new IOException("照片 EXIF 空间已满，无法无损写入");
        return tiff.toByteArray();
    }

    static GearPair readJpegExifGear(byte[] data) {
        if (data == null || data.length < 4 || (data[0] & 0xFF) != 0xFF || (data[1] & 0xFF) != 0xD8) {
            return new GearPair(null, null);
        }
        int pos = 2;
        while (pos + 1 < data.length) {
            while (pos < data.length && (data[pos] & 0xFF) == 0xFF) pos++;
            if (pos >= data.length) break;
            int marker = data[pos++] & 0xFF;
            if (marker == 0xDA || marker == 0xD9) break;
            if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
            if (pos + 2 > data.length) break;
            int segLen = ((data[pos] & 0xFF) << 8) | (data[pos + 1] & 0xFF);
            if (segLen < 2 || pos + segLen > data.length) break;
            int payloadStart = pos + 2;
            int payloadLen = segLen - 2;
            if (marker == 0xE1 && payloadLen >= 14 && startsWith(data, payloadStart, payloadLen, EXIF_PREFIX)) {
                byte[] tiff = Arrays.copyOfRange(data, payloadStart + 6, payloadStart + payloadLen);
                return readTiffGear(tiff);
            }
            pos += segLen;
        }
        return new GearPair(null, null);
    }

    private static GearPair readTiffGear(byte[] tiff) {
        if (tiff.length < 8) return new GearPair(null, null);
        boolean le;
        if (tiff[0] == 0x49 && tiff[1] == 0x49) le = true;
        else if (tiff[0] == 0x4D && tiff[1] == 0x4D) le = false;
        else return new GearPair(null, null);
        if (readU16(tiff, 2, le) != 42) return new GearPair(null, null);
        int ifd0Off = (int) readU32(tiff, 4, le);
        ParsedIfd ifd0;
        try { ifd0 = readIfd(tiff, tiff.length, ifd0Off, le); } catch (IOException e) { return new GearPair(null, null); }
        String camera = null, lensMake = null, lensModel = null;
        for (IfdEntry e : ifd0.entries) {
            if (e.tag == 0x0110) camera = readAsciiValue(tiff, tiff.length, e, le);
            if (e.tag == 0x8769 && e.count == 1) {
                int exifOff = (int) readU32(e.raw, 0, le);
                try {
                    ParsedIfd exif = readIfd(tiff, tiff.length, exifOff, le);
                    for (IfdEntry ex : exif.entries) {
                        if (ex.tag == 0xA433) lensMake = readAsciiValue(tiff, tiff.length, ex, le);
                        if (ex.tag == 0xA434) lensModel = readAsciiValue(tiff, tiff.length, ex, le);
                    }
                } catch (IOException ignored) { }
            }
        }
        return new GearPair(camera, combineLens(lensMake, lensModel));
    }

    private static final class JpegSegment {
        final int marker;
        byte[] payload;
        JpegSegment(int marker, byte[] payload) {
            this.marker = marker;
            this.payload = payload;
        }
    }

    static XmpGear readJpegXmp(byte[] data) {
        if (data == null || data.length < 4 || (data[0] & 0xFF) != 0xFF || (data[1] & 0xFF) != 0xD8) {
            return new XmpGear();
        }
        int pos = 2;
        while (pos + 1 < data.length) {
            while (pos < data.length && (data[pos] & 0xFF) == 0xFF) pos++;
            if (pos >= data.length) break;
            int marker = data[pos++] & 0xFF;
            if (marker == 0xDA || marker == 0xD9) break;
            if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
            if (pos + 2 > data.length) break;
            int segLen = ((data[pos] & 0xFF) << 8) | (data[pos + 1] & 0xFF);
            if (segLen < 2 || pos + segLen > data.length) break;
            int payloadStart = pos + 2;
            int payloadLen = segLen - 2;
            if (marker == 0xE1 && payloadLen > XMP_PREFIX.length
                    && startsWith(data, payloadStart, payloadLen, XMP_PREFIX)) {
                byte[] xml = Arrays.copyOfRange(data, payloadStart + XMP_PREFIX.length, payloadStart + payloadLen);
                return readXmpData(xml);
            }
            pos += segLen;
        }
        return new XmpGear();
    }

    static String readJpegXmpFilm(byte[] data) {
        XmpGear xmp = readJpegXmp(data);
        return xmp.hasFilm ? xmp.film : null;
    }

    static byte[] patchJpeg(byte[] data, boolean hasCamera, String camera,
                            boolean hasLens, String lens) throws IOException {
        return patchJpeg(data, hasCamera, camera, hasLens, lens, false, null, false, 0, false, null);
    }

    static byte[] patchJpeg(byte[] data, boolean hasCamera, String camera,
                            boolean hasLens, String lens,
                            boolean hasFilm, String film) throws IOException {
        return patchJpeg(data, hasCamera, camera, hasLens, lens, hasFilm, film, false, 0, false, null);
    }

    static byte[] patchJpeg(byte[] data, boolean hasCamera, String camera,
                            boolean hasLens, String lens,
                            boolean hasFilm, String film,
                            boolean hasRating, int rating,
                            boolean hasTags, List<String> tags) throws IOException {
        return patchJpeg(data, hasCamera, camera, hasLens, lens, hasFilm, film, hasRating, rating, hasTags, tags, false, null);
    }

    static byte[] patchJpeg(byte[] data, boolean hasCamera, String camera,
                            boolean hasLens, String lens,
                            boolean hasFilm, String film,
                            boolean hasRating, int rating,
                            boolean hasTags, List<String> tags,
                            boolean hasRoll, String roll) throws IOException {
        if (data == null || data.length < 4 || (data[0] & 0xFF) != 0xFF || (data[1] & 0xFF) != 0xD8) {
            throw new IOException("不是有效的 JPEG 文件");
        }
        List<JpegSegment> segments = new ArrayList<>();
        int pos = 2;
        int sosOffset = -1;
        while (pos < data.length) {
            if ((data[pos] & 0xFF) != 0xFF) throw new IOException("JPEG 段结构无效");
            while (pos < data.length && (data[pos] & 0xFF) == 0xFF) pos++;
            if (pos >= data.length) throw new IOException("JPEG 文件不完整");
            int marker = data[pos] & 0xFF;
            if (marker == 0xDA || marker == 0xD9) { sosOffset = pos - 1; break; }
            pos++;
            if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) {
                segments.add(new JpegSegment(marker, new byte[0]));
                continue;
            }
            if (pos + 2 > data.length) throw new IOException("JPEG 段长度缺失");
            int segLen = ((data[pos] & 0xFF) << 8) | (data[pos + 1] & 0xFF);
            if (segLen < 2 || pos + segLen > data.length) throw new IOException("JPEG 段越界");
            byte[] payload = Arrays.copyOfRange(data, pos + 2, pos + segLen);
            segments.add(new JpegSegment(marker, payload));
            pos += segLen;
        }
        if (sosOffset < 0) throw new IOException("JPEG 缺少图像扫描数据");

        boolean needExif = hasCamera || hasLens;
        boolean needXmp = hasFilm || hasRoll || hasRating || hasTags;
        int clampedRating = Math.max(0, Math.min(5, rating));
        List<String> cleanTags = hasTags ? normalizeXmpTags(tags) : Collections.emptyList();
        boolean patchedExif = false;
        boolean patchedXmp = false;
        List<Integer> removeIndices = new ArrayList<>();
        for (int i = 0; i < segments.size(); i++) {
            JpegSegment seg = segments.get(i);
            if (needExif && seg.marker == 0xE1 && !patchedExif && startsWith(seg.payload, 0, seg.payload.length, EXIF_PREFIX)) {
                byte[] oldTiff = Arrays.copyOfRange(seg.payload, 6, seg.payload.length);
                byte[] newTiff = patchTiff(oldTiff, hasCamera, camera, hasLens, lens);
                byte[] next = new byte[6 + newTiff.length];
                System.arraycopy(EXIF_PREFIX, 0, next, 0, 6);
                System.arraycopy(newTiff, 0, next, 6, newTiff.length);
                seg.payload = next;
                patchedExif = true;
            } else if (seg.marker == 0xE1 && startsWith(seg.payload, 0, seg.payload.length, XMP_PREFIX)) {
                try {
                    byte[] oldXml = Arrays.copyOfRange(seg.payload, XMP_PREFIX.length, seg.payload.length);
                    byte[] merged = mergeXmpData(oldXml, hasCamera, camera, hasLens, lens, null, null,
                            needXmp && !needExif, hasFilm, film, hasRating, clampedRating, hasTags, cleanTags, hasRoll, roll);
                    if (merged != null) {
                        if (XMP_PREFIX.length + merged.length <= 65533) {
                            byte[] next = new byte[XMP_PREFIX.length + merged.length];
                            System.arraycopy(XMP_PREFIX, 0, next, 0, XMP_PREFIX.length);
                            System.arraycopy(merged, 0, next, XMP_PREFIX.length, merged.length);
                            seg.payload = next;
                        }
                        patchedXmp = true;
                    } else if (needXmp && !needExif) {
                        removeIndices.add(i);
                        patchedXmp = true;
                    }
                } catch (Exception ignored) { }
            }
        }
        for (int i = removeIndices.size() - 1; i >= 0; i--) segments.remove((int) removeIndices.get(i));

        if (needExif && !patchedExif) {
            byte[] newTiff = patchTiff(null, hasCamera, camera, hasLens, lens);
            byte[] next = new byte[6 + newTiff.length];
            System.arraycopy(EXIF_PREFIX, 0, next, 0, 6);
            System.arraycopy(newTiff, 0, next, 6, newTiff.length);
            int insertAt = (!segments.isEmpty() && segments.get(0).marker == 0xE0) ? 1 : 0;
            segments.add(insertAt, new JpegSegment(0xE1, next));
        }

        String cleanFilm = hasFilm ? cleanMeta(film) : null;
        String cleanRoll = hasRoll ? cleanMeta(roll) : null;
        boolean hasNewXmpContent = (hasFilm && cleanFilm != null)
                || (hasRoll && cleanRoll != null)
                || (hasRating && clampedRating > 0)
                || (hasTags && !cleanTags.isEmpty());
        if (needXmp && !patchedXmp && hasNewXmpContent) {
            byte[] xmpData = mergeXmpData(null, false, null, false, null, null, null, false,
                    hasFilm, cleanFilm, hasRating, clampedRating, hasTags, cleanTags, hasRoll, cleanRoll);
            if (xmpData != null && XMP_PREFIX.length + xmpData.length <= 65533) {
                byte[] next = new byte[XMP_PREFIX.length + xmpData.length];
                System.arraycopy(XMP_PREFIX, 0, next, 0, XMP_PREFIX.length);
                System.arraycopy(xmpData, 0, next, XMP_PREFIX.length, xmpData.length);
                int insertAt = (!segments.isEmpty() && segments.get(0).marker == 0xE0) ? 1 : 0;
                for (int i = 0; i < segments.size(); i++) {
                    JpegSegment s = segments.get(i);
                    if (s.marker == 0xE1 && startsWith(s.payload, 0, s.payload.length, EXIF_PREFIX)) {
                        insertAt = i + 1;
                        break;
                    }
                }
                segments.add(insertAt, new JpegSegment(0xE1, next));
            }
        }

        ByteArrayOutputStream out = new ByteArrayOutputStream(data.length + 512);
        out.write(0xFF); out.write(0xD8);
        for (JpegSegment seg : segments) {
            out.write(0xFF); out.write(seg.marker);
            if (seg.marker == 0x01 || (seg.marker >= 0xD0 && seg.marker <= 0xD7)) continue;
            int segLen = seg.payload.length + 2;
            if (segLen > 65535) throw new IOException("JPEG 元数据段超出大小上限");
            out.write((segLen >>> 8) & 0xFF);
            out.write(segLen & 0xFF);
            out.write(seg.payload);
        }
        out.write(data, sosOffset, data.length - sosOffset);
        byte[] result = out.toByteArray();

        if (needExif) {
            GearPair verify = readJpegExifGear(result);
            String expectCam = cleanMeta(camera);
            String expectLens = cleanMeta(lens);
            if (hasCamera && !eq(verify.camera, expectCam)) {
                throw new IOException("EXIF 机身信息写入校验失败，原图未修改");
            }
            if (hasLens && !eq(verify.lens, expectLens)) {
                throw new IOException("EXIF 镜头信息写入校验失败，原图未修改");
            }
        }
        if (needXmp) {
            XmpGear vx = readJpegXmp(result);
            if (hasFilm && !eq(vx.hasFilm ? vx.film : null, cleanFilm)) {
                throw new IOException("胶片信息写入校验失败，原图未修改");
            }
            if (hasRoll && !eq(vx.hasRoll ? vx.roll : null, cleanRoll)) {
                throw new IOException("胶片卷信息写入校验失败，原图未修改");
            }
            if (hasRating && (vx.hasRating ? vx.rating : 0) != clampedRating) {
                throw new IOException("星级信息写入校验失败，原图未修改");
            }
            if (hasTags) {
                List<String> got = vx.tags != null ? vx.tags : Collections.emptyList();
                if (got.size() != cleanTags.size()) {
                    throw new IOException("标签信息写入校验失败，原图未修改");
                }
                for (int i = 0; i < got.size(); i++) {
                    if (!got.get(i).equalsIgnoreCase(cleanTags.get(i))) {
                        throw new IOException("标签信息写入校验失败，原图未修改");
                    }
                }
            }
        }
        return result;
    }

    private static boolean eq(String a, String b) {
        return a == null ? b == null : a.equals(b);
    }

    static byte[] injectFrameExif(byte[] jpeg, String camera, String lens, String date, boolean fromExif,
                                  Double lat, Double lon) {
        return injectFrameExif(jpeg, camera, lens, null, date, fromExif, lat, lon, 0, null);
    }

    static byte[] injectFrameExif(byte[] jpeg, String camera, String lens, String film, String date, boolean fromExif,
                                  Double lat, Double lon) {
        return injectFrameExif(jpeg, camera, lens, film, date, fromExif, lat, lon, 0, null);
    }

    static byte[] injectFrameExif(byte[] jpeg, String camera, String lens, String film, String date, boolean fromExif,
                                  Double lat, Double lon, int stars, List<String> tags) {
        return injectFrameExif(jpeg, camera, lens, film, date, fromExif, lat, lon, stars, tags, null);
    }

    static byte[] injectFrameExif(byte[] jpeg, String camera, String lens, String film, String date, boolean fromExif,
                                  Double lat, Double lon, int stars, List<String> tags, String roll) {
        String cleanCam = cleanMeta(camera);
        String cleanLens = cleanMeta(lens);
        String cleanFilm = cleanMeta(film);
        String cleanRoll = cleanMeta(roll);
        int clampedStars = Math.max(0, Math.min(5, stars));
        List<String> cleanTags = normalizeXmpTags(tags);
        String exifDate = null;
        if (fromExif && date != null && date.length() == 19) {
            String[] parts = date.split(" ");
            if (parts.length == 2) exifDate = parts[0].replace('.', ':') + " " + parts[1];
        }
        boolean hasGps = lat != null && lon != null && Math.abs(lat) <= 90 && Math.abs(lon) <= 180 && !(lat == 0 && lon == 0);
        if (cleanCam == null && cleanLens == null && cleanFilm == null && cleanRoll == null && clampedStars == 0 && cleanTags.isEmpty() && exifDate == null && !hasGps)
            return jpeg;
        try {
            byte[] result = jpeg;
            if (cleanCam != null || cleanLens != null || cleanFilm != null || cleanRoll != null || clampedStars > 0 || !cleanTags.isEmpty()) {
                result = patchJpeg(jpeg, cleanCam != null, cleanCam, cleanLens != null, cleanLens, cleanFilm != null, cleanFilm,
                        clampedStars > 0, clampedStars, !cleanTags.isEmpty(), cleanTags, cleanRoll != null, cleanRoll);
            }
            if (exifDate == null && !hasGps) return result;
            if (cleanCam == null && cleanLens == null) {
                result = patchJpeg(result, true, "", false, null);
            }
            int pos = 2;
            while (pos + 4 <= result.length && (result[pos] & 0xFF) == 0xFF) {
                int marker = result[pos + 1] & 0xFF;
                if (marker == 0xDA || marker == 0xD9) break;
                int segLen = ((result[pos + 2] & 0xFF) << 8) | (result[pos + 3] & 0xFF);
                if (segLen < 2 || pos + 2 + segLen > result.length) break;
                int payloadStart = pos + 4, payloadLen = segLen - 2;
                if (marker == 0xE1 && payloadLen >= 14 && startsWith(result, payloadStart, payloadLen, EXIF_PREFIX)) {
                    byte[] origTiff = Arrays.copyOfRange(result, payloadStart + 6, payloadStart + payloadLen);
                    ByteList tiff = new ByteList(origTiff);
                    boolean le = origTiff[0] == 0x49;
                    int ifd0Off = (int) readU32(tiff.data, 4, le);
                    ParsedIfd p0 = readIfd(tiff.data, tiff.size, ifd0Off, le);
                    List<IfdEntry> ifd0 = p0.entries;
                    int ifd0Cap = ifd0.size();
                    if (exifDate != null) {
                        IfdEntry ptr = findEntry(ifd0, 0x8769);
                        int exifOff = -1, exifCap = 0;
                        List<IfdEntry> exif = new ArrayList<>();
                        if (ptr != null && ptr.count == 1) {
                            exifOff = (int) readU32(ptr.raw, 0, le);
                            ParsedIfd pe = readIfd(tiff.data, tiff.size, exifOff, le);
                            exif = pe.entries;
                            exifCap = exif.size();
                        }
                        setEntry(exif, asciiEntry(0x9003, exifDate));
                        materializeEntries(exif, tiff, le);
                        long newExifOff = writeIfd(exif, 0, tiff, exifOff, exifCap, le);
                        setEntry(ifd0, longEntry(0x8769, newExifOff, le));
                    }
                    if (hasGps) {
                        long gpsOff = appendGpsIfd(lat, lon, tiff, le);
                        setEntry(ifd0, longEntry(0x8825, gpsOff, le));
                    }
                    materializeEntries(ifd0, tiff, le);
                    long newIfd0Off = writeIfd(ifd0, p0.nextOffset, tiff, ifd0Off, ifd0Cap, le);
                    tiff.putU32(4, newIfd0Off, le);
                    if (tiff.size + 6 <= 65533) {
                        ByteArrayOutputStream ms = new ByteArrayOutputStream(result.length + 256);
                        ms.write(result, 0, pos + 2);
                        int newSegLen = tiff.size + 6 + 2;
                        ms.write((newSegLen >>> 8) & 0xFF);
                        ms.write(newSegLen & 0xFF);
                        ms.write(EXIF_PREFIX);
                        ms.write(tiff.data, 0, tiff.size);
                        ms.write(result, pos + 2 + segLen, result.length - (pos + 2 + segLen));
                        return ms.toByteArray();
                    }
                    break;
                }
                pos += 2 + segLen;
            }
            return result;
        } catch (Exception ignored) {
            return jpeg;
        }
    }

    private static long appendDms(double value, ByteList tiff, boolean le) {
        double a = Math.abs(value);
        long deg = (long) Math.floor(a);
        double remMin = (a - deg) * 60.0;
        long min = (long) Math.floor(remMin);
        long secNum = Math.round((remMin - min) * 60.0 * 10000.0);
        if ((tiff.size & 1) == 1) tiff.add(0);
        long off = tiff.size;
        tiff.addU32(deg, le); tiff.addU32(1, le);
        tiff.addU32(min, le); tiff.addU32(1, le);
        tiff.addU32(secNum, le); tiff.addU32(10000, le);
        return off;
    }

    private static long appendGpsIfd(double lat, double lon, ByteList tiff, boolean le) {
        long latOff = appendDms(lat, tiff, le);
        long lonOff = appendDms(lon, tiff, le);
        IfdEntry latEntry = new IfdEntry();
        latEntry.tag = 0x0002; latEntry.type = 5; latEntry.count = 3;
        ByteList tmp = new ByteList(4);
        tmp.addU32(latOff, le); System.arraycopy(tmp.data, 0, latEntry.raw, 0, 4);
        IfdEntry lonEntry = new IfdEntry();
        lonEntry.tag = 0x0004; lonEntry.type = 5; lonEntry.count = 3;
        tmp = new ByteList(4);
        tmp.addU32(lonOff, le); System.arraycopy(tmp.data, 0, lonEntry.raw, 0, 4);
        List<IfdEntry> gps = new ArrayList<>(4);
        gps.add(asciiEntry(0x0001, lat < 0 ? "S" : "N"));
        gps.add(latEntry);
        gps.add(asciiEntry(0x0003, lon < 0 ? "W" : "E"));
        gps.add(lonEntry);
        materializeEntries(gps, tiff, le);
        return writeIfd(gps, 0, tiff, -1, 0, le);
    }

    // ---- XMP Sidecar XML Read / Merge ----

    private static DocumentBuilder newSecureBuilder() throws Exception {
        DocumentBuilderFactory f = DocumentBuilderFactory.newInstance();
        f.setNamespaceAware(true);
        f.setExpandEntityReferences(false);
        try { f.setFeature(XMLConstants.FEATURE_SECURE_PROCESSING, true); } catch (Exception ignored) { }
        try { f.setFeature("http://apache.org/xml/features/disallow-doctype-decl", true); } catch (Exception ignored) { }
        try { f.setFeature("http://xml.org/sax/features/external-general-entities", false); } catch (Exception ignored) { }
        try { f.setFeature("http://xml.org/sax/features/external-parameter-entities", false); } catch (Exception ignored) { }
        return f.newDocumentBuilder();
    }

    private static boolean containsForbiddenXml(byte[] data) {
        String text = new String(data, StandardCharsets.UTF_8).toUpperCase(Locale.ROOT);
        return text.contains("<!DOCTYPE") || text.contains("<!ENTITY");
    }

    static XmpGear readXmpData(byte[] data) {
        XmpGear out = new XmpGear();
        if (data == null || data.length == 0 || data.length > MAX_XMP_BYTES || containsForbiddenXml(data)) return out;
        try {
            Document doc = newSecureBuilder().parse(new ByteArrayInputStream(data));
            NodeList descs = doc.getElementsByTagNameNS(NS_RDF, "Description");
            boolean hasExifLens = false, hasAuxLens = false;
            String exifLens = null, auxLens = null, lensMake = null, subjectFilm = null, subjectRoll = null;
            List<String> rawTags = new ArrayList<>();
            for (int i = 0; i < descs.getLength(); i++) {
                Element desc = (Element) descs.item(i);
                NamedNodeMap attrs = desc.getAttributes();
                for (int j = 0; j < attrs.getLength(); j++) {
                    Attr a = (Attr) attrs.item(j);
                    String ns = a.getNamespaceURI();
                    String local = a.getLocalName();
                    if (NS_TIFF.equals(ns) && "Model".equals(local)) {
                        out.hasCamera = true; out.camera = cleanMeta(a.getValue());
                    } else if (NS_EXIF_EX.equals(ns) && "LensModel".equals(local)) {
                        hasExifLens = true; exifLens = cleanMeta(a.getValue());
                    } else if (NS_EXIF_EX.equals(ns) && "LensMake".equals(local)) {
                        lensMake = cleanMeta(a.getValue());
                    } else if (NS_AUX.equals(ns) && "Lens".equals(local)) {
                        hasAuxLens = true; auxLens = cleanMeta(a.getValue());
                    } else if (NS_PHOTODESK.equals(ns) && "Film".equals(local)) {
                        out.hasFilm = true; out.film = cleanMeta(a.getValue());
                    } else if (NS_PHOTODESK.equals(ns) && "Roll".equals(local)) {
                        out.hasRoll = true; out.roll = cleanMeta(a.getValue());
                    } else if (NS_XMP.equals(ns) && "Rating".equals(local)) {
                        Integer r = parseRating(a.getValue());
                        if (r != null) { out.hasRating = true; out.rating = r; }
                    }
                }
                NodeList children = desc.getChildNodes();
                for (int j = 0; j < children.getLength(); j++) {
                    Node child = children.item(j);
                    if (child.getNodeType() != Node.ELEMENT_NODE) continue;
                    String ns = child.getNamespaceURI();
                    String local = child.getLocalName();
                    if (NS_TIFF.equals(ns) && "Model".equals(local)) {
                        out.hasCamera = true; out.camera = cleanMeta(child.getTextContent());
                    } else if (NS_EXIF_EX.equals(ns) && "LensModel".equals(local)) {
                        hasExifLens = true; exifLens = cleanMeta(child.getTextContent());
                    } else if (NS_EXIF_EX.equals(ns) && "LensMake".equals(local)) {
                        lensMake = cleanMeta(child.getTextContent());
                    } else if (NS_AUX.equals(ns) && "Lens".equals(local)) {
                        hasAuxLens = true; auxLens = cleanMeta(child.getTextContent());
                    } else if (NS_PHOTODESK.equals(ns) && "Film".equals(local)) {
                        out.hasFilm = true; out.film = cleanMeta(child.getTextContent());
                    } else if (NS_PHOTODESK.equals(ns) && "Roll".equals(local)) {
                        out.hasRoll = true; out.roll = cleanMeta(child.getTextContent());
                    } else if (NS_XMP.equals(ns) && "Rating".equals(local)) {
                        Integer r = parseRating(child.getTextContent());
                        if (r != null) { out.hasRating = true; out.rating = r; }
                    } else if (NS_DC.equals(ns) && "subject".equals(local)) {
                        NodeList lis = ((Element) child).getElementsByTagNameNS(NS_RDF, "li");
                        for (int k = 0; k < lis.getLength(); k++) {
                            String txt = lis.item(k).getTextContent();
                            String parsed = parseFilmKeyword(txt);
                            String parsedRoll = parsed == null ? parseRollKeyword(txt) : null;
                            if (parsed != null) subjectFilm = parsed;
                            else if (parsedRoll != null) subjectRoll = parsedRoll;
                            else if (txt != null) rawTags.add(txt);
                        }
                    }
                }
            }
            if (hasExifLens || hasAuxLens) {
                out.hasLens = true;
                out.lens = combineLens(lensMake, hasExifLens ? exifLens : auxLens);
            }
            if (!out.hasFilm && subjectFilm != null) {
                out.hasFilm = true;
                out.film = subjectFilm;
            }
            if (!out.hasRoll && subjectRoll != null) {
                out.hasRoll = true;
                out.roll = subjectRoll;
            }
            List<String> cleanedTags = normalizeXmpTags(rawTags);
            if (!cleanedTags.isEmpty()) {
                out.hasTags = true;
                out.tags = cleanedTags;
            }
        } catch (Exception ignored) { }
        return out;
    }

    private static Integer parseRating(String raw) {
        if (raw == null) return null;
        String t = raw.trim();
        if (t.isEmpty()) return null;
        try {
            int n = Integer.parseInt(t);
            return Math.max(0, Math.min(5, n));
        } catch (NumberFormatException ignored) {
            return null;
        }
    }

    private static List<String> normalizeXmpTags(List<String> raw) {
        if (raw == null || raw.isEmpty()) return Collections.emptyList();
        List<String> list = new ArrayList<>();
        java.util.Set<String> seen = new java.util.HashSet<>();
        for (String item : raw) {
            if (item == null || isFilmKeyword(item) || isRollKeyword(item)) continue;
            boolean bad = false;
            StringBuilder sb = new StringBuilder(item.length());
            for (int i = 0; i < item.length(); i++) {
                char ch = item.charAt(i);
                if (Character.isWhitespace(ch)) sb.append(' ');
                else if (Character.isISOControl(ch)) { bad = true; break; }
                else sb.append(ch);
            }
            if (bad) continue;
            String text = sb.toString().trim().replaceAll("\\s{2,}", " ");
            if (text.isEmpty() || text.length() > MAX_TAG_LENGTH) continue;
            if (seen.add(text.toLowerCase(Locale.ROOT))) {
                list.add(text);
                if (list.size() >= MAX_TAG_COUNT) break;
            }
        }
        return list;
    }

    private static boolean isFilmKeyword(String raw) {
        if (raw == null) return false;
        String text = raw.trim();
        return text.length() >= FILM_KEYWORD_PREFIX.length()
                && text.regionMatches(true, 0, FILM_KEYWORD_PREFIX, 0, FILM_KEYWORD_PREFIX.length());
    }

    private static String parseFilmKeyword(String raw) {
        if (!isFilmKeyword(raw)) return null;
        return cleanMeta(raw.trim().substring(FILM_KEYWORD_PREFIX.length()));
    }

    private static boolean isRollKeyword(String raw) {
        if (raw == null) return false;
        String text = raw.trim();
        return text.length() >= ROLL_KEYWORD_PREFIX.length()
                && text.regionMatches(true, 0, ROLL_KEYWORD_PREFIX, 0, ROLL_KEYWORD_PREFIX.length());
    }

    private static String parseRollKeyword(String raw) {
        if (!isRollKeyword(raw)) return null;
        return cleanMeta(raw.trim().substring(ROLL_KEYWORD_PREFIX.length()));
    }

    private static void setSubjectTags(Document doc, Element desc, List<String> tags) {
        List<String> cleanTags = normalizeXmpTags(tags);
        Element subj = null;
        NodeList children = desc.getChildNodes();
        for (int i = 0; i < children.getLength(); i++) {
            Node c = children.item(i);
            if (c.getNodeType() == Node.ELEMENT_NODE && NS_DC.equals(c.getNamespaceURI()) && "subject".equals(c.getLocalName())) {
                subj = (Element) c;
                break;
            }
        }
        Element bag = null;
        if (subj != null) {
            NodeList sChildren = subj.getChildNodes();
            for (int i = 0; i < sChildren.getLength(); i++) {
                Node c = sChildren.item(i);
                if (c.getNodeType() == Node.ELEMENT_NODE && NS_RDF.equals(c.getNamespaceURI())
                        && ("Bag".equals(c.getLocalName()) || "Seq".equals(c.getLocalName()))) {
                    bag = (Element) c;
                    break;
                }
            }
            if (bag != null) {
                List<Node> toRemove = new ArrayList<>();
                NodeList items = bag.getChildNodes();
                for (int i = 0; i < items.getLength(); i++) {
                    Node item = items.item(i);
                    if (item.getNodeType() == Node.ELEMENT_NODE && NS_RDF.equals(item.getNamespaceURI())
                            && "li".equals(item.getLocalName()) && !isFilmKeyword(item.getTextContent()) && !isRollKeyword(item.getTextContent())) {
                        toRemove.add(item);
                    }
                }
                for (Node n : toRemove) bag.removeChild(n);
            }
        }
        if (!cleanTags.isEmpty()) {
            String dcP = ensurePrefix(desc, "dc", NS_DC);
            String rdfP = ensurePrefix(desc, "rdf", NS_RDF);
            if (subj == null) {
                subj = doc.createElementNS(NS_DC, dcP + ":subject");
                desc.appendChild(subj);
            }
            if (bag == null) {
                bag = doc.createElementNS(NS_RDF, rdfP + ":Bag");
                subj.appendChild(bag);
            }
            for (String tag : cleanTags) {
                Element li = doc.createElementNS(NS_RDF, rdfP + ":li");
                li.setTextContent(tag);
                bag.appendChild(li);
            }
        } else if (subj != null) {
            boolean hasItem = false;
            if (bag != null) {
                NodeList items = bag.getChildNodes();
                for (int i = 0; i < items.getLength(); i++) {
                    if (items.item(i).getNodeType() == Node.ELEMENT_NODE) { hasItem = true; break; }
                }
            }
            if (!hasItem) desc.removeChild(subj);
        }
    }

    private static void setFilmKeyword(Document doc, Element desc, String film) {
        setPrefixedKeyword(doc, desc, FILM_KEYWORD_PREFIX, film, true);
    }

    private static void setRollKeyword(Document doc, Element desc, String roll) {
        setPrefixedKeyword(doc, desc, ROLL_KEYWORD_PREFIX, roll, false);
    }

    private static void setPrefixedKeyword(Document doc, Element desc, String prefix, String value, boolean isFilm) {
        Element subj = null;
        NodeList children = desc.getChildNodes();
        for (int i = 0; i < children.getLength(); i++) {
            Node c = children.item(i);
            if (c.getNodeType() == Node.ELEMENT_NODE && NS_DC.equals(c.getNamespaceURI()) && "subject".equals(c.getLocalName())) {
                subj = (Element) c;
                break;
            }
        }
        Element bag = null;
        if (subj != null) {
            NodeList sChildren = subj.getChildNodes();
            for (int i = 0; i < sChildren.getLength(); i++) {
                Node c = sChildren.item(i);
                if (c.getNodeType() == Node.ELEMENT_NODE && NS_RDF.equals(c.getNamespaceURI())
                        && ("Bag".equals(c.getLocalName()) || "Seq".equals(c.getLocalName()))) {
                    bag = (Element) c;
                    break;
                }
            }
            if (bag != null) {
                List<Node> toRemove = new ArrayList<>();
                NodeList items = bag.getChildNodes();
                for (int i = 0; i < items.getLength(); i++) {
                    Node item = items.item(i);
                    if (item.getNodeType() == Node.ELEMENT_NODE && NS_RDF.equals(item.getNamespaceURI())
                            && "li".equals(item.getLocalName())
                            && (isFilm ? isFilmKeyword(item.getTextContent()) : isRollKeyword(item.getTextContent()))) {
                        toRemove.add(item);
                    }
                }
                for (Node n : toRemove) bag.removeChild(n);
            }
        }
        if (value != null) {
            String dcP = ensurePrefix(desc, "dc", NS_DC);
            String rdfP = ensurePrefix(desc, "rdf", NS_RDF);
            if (subj == null) {
                subj = doc.createElementNS(NS_DC, dcP + ":subject");
                desc.appendChild(subj);
            }
            if (bag == null) {
                bag = doc.createElementNS(NS_RDF, rdfP + ":Bag");
                subj.appendChild(bag);
            }
            Element li = doc.createElementNS(NS_RDF, rdfP + ":li");
            li.setTextContent(prefix + value);
            bag.appendChild(li);
        } else if (subj != null) {
            boolean hasItem = false;
            if (bag != null) {
                NodeList items = bag.getChildNodes();
                for (int i = 0; i < items.getLength(); i++) {
                    if (items.item(i).getNodeType() == Node.ELEMENT_NODE) { hasItem = true; break; }
                }
            }
            if (!hasItem) desc.removeChild(subj);
        }
    }

    private static String findPrefix(Element el, String uri) {
        Node cur = el;
        while (cur instanceof Element) {
            NamedNodeMap attrs = cur.getAttributes();
            for (int i = 0; i < attrs.getLength(); i++) {
                Attr a = (Attr) attrs.item(i);
                if ("http://www.w3.org/2000/xmlns/".equals(a.getNamespaceURI()) && uri.equals(a.getValue())) {
                    String local = a.getLocalName();
                    if (local != null && !local.isEmpty() && !"xmlns".equals(local)) return local;
                }
            }
            cur = cur.getParentNode();
        }
        return null;
    }

    private static String ensurePrefix(Element desc, String defaultPrefix, String uri) {
        String existing = findPrefix(desc, uri);
        if (existing != null) return existing;
        desc.setAttributeNS("http://www.w3.org/2000/xmlns/", "xmlns:" + defaultPrefix, uri);
        return defaultPrefix;
    }

    private static void removeProp(Element desc, String uri, String localName) {
        NamedNodeMap attrs = desc.getAttributes();
        List<Attr> toRemove = new ArrayList<>();
        for (int i = 0; i < attrs.getLength(); i++) {
            Attr a = (Attr) attrs.item(i);
            if (uri.equals(a.getNamespaceURI()) && localName.equals(a.getLocalName())) toRemove.add(a);
        }
        for (Attr a : toRemove) desc.removeAttributeNode(a);
        NodeList children = desc.getChildNodes();
        List<Node> elems = new ArrayList<>();
        for (int i = 0; i < children.getLength(); i++) {
            Node c = children.item(i);
            if (c.getNodeType() == Node.ELEMENT_NODE && uri.equals(c.getNamespaceURI()) && localName.equals(c.getLocalName())) {
                elems.add(c);
            }
        }
        for (Node c : elems) desc.removeChild(c);
    }

    private static void setProp(Element desc, String prefix, String uri, String localName, String value) {
        removeProp(desc, uri, localName);
        String p = ensurePrefix(desc, prefix, uri);
        desc.setAttributeNS(uri, p + ":" + localName, value);
    }

    static byte[] mergeXmpData(byte[] existing, boolean hasCamera, String camera,
                               boolean hasLens, String lens,
                               String embeddedCamera, String embeddedLens,
                               boolean allowDelete) throws IOException {
        return mergeXmpData(existing, hasCamera, camera, hasLens, lens, embeddedCamera, embeddedLens, allowDelete,
                false, null, false, 0, false, null);
    }

    static byte[] mergeXmpData(byte[] existing, boolean hasCamera, String camera,
                               boolean hasLens, String lens,
                               String embeddedCamera, String embeddedLens,
                               boolean allowDelete,
                               boolean hasFilm, String film) throws IOException {
        return mergeXmpData(existing, hasCamera, camera, hasLens, lens, embeddedCamera, embeddedLens, allowDelete,
                hasFilm, film, false, 0, false, null);
    }

    static byte[] mergeXmpData(byte[] existing, boolean hasCamera, String camera,
                               boolean hasLens, String lens,
                               String embeddedCamera, String embeddedLens,
                               boolean allowDelete,
                               boolean hasFilm, String film,
                               boolean hasRating, int rating,
                               boolean hasTags, List<String> tags) throws IOException {
        return mergeXmpData(existing, hasCamera, camera, hasLens, lens, embeddedCamera, embeddedLens, allowDelete,
                hasFilm, film, hasRating, rating, hasTags, tags, false, null);
    }

    static byte[] mergeXmpData(byte[] existing, boolean hasCamera, String camera,
                               boolean hasLens, String lens,
                               String embeddedCamera, String embeddedLens,
                               boolean allowDelete,
                               boolean hasFilm, String film,
                               boolean hasRating, int rating,
                               boolean hasTags, List<String> tags,
                               boolean hasRoll, String roll) throws IOException {
        try {
            Document doc;
            Element desc;
            boolean isPhotoDeskOwned;

            if (existing != null && existing.length > 0) {
                if (existing.length > MAX_XMP_BYTES) throw new IOException("现有 .xmp 文件过大");
                if (containsForbiddenXml(existing)) throw new IOException("现有 .xmp 包含不受支持的声明");
                doc = newSecureBuilder().parse(new ByteArrayInputStream(existing));
                Element root = doc.getDocumentElement();
                if (root == null) throw new IOException("现有 .xmp 文件无效");
                String tk = root.getAttributeNS(NS_X, "xmptk");
                isPhotoDeskOwned = "Photo Desk".equals(tk);
                NodeList descs = doc.getElementsByTagNameNS(NS_RDF, "Description");
                if (descs.getLength() > 0) {
                    desc = (Element) descs.item(0);
                } else {
                    NodeList rdfs = doc.getElementsByTagNameNS(NS_RDF, "RDF");
                    Element rdf;
                    if (rdfs.getLength() > 0) {
                        rdf = (Element) rdfs.item(0);
                    } else {
                        rdf = doc.createElementNS(NS_RDF, "rdf:RDF");
                        rdf.setAttributeNS("http://www.w3.org/2000/xmlns/", "xmlns:rdf", NS_RDF);
                        root.appendChild(rdf);
                    }
                    desc = doc.createElementNS(NS_RDF, "rdf:Description");
                    desc.setAttributeNS(NS_RDF, "rdf:about", "");
                    rdf.appendChild(desc);
                }
            } else {
                isPhotoDeskOwned = true;
                doc = newSecureBuilder().newDocument();
                Element xmpmeta = doc.createElementNS(NS_X, "x:xmpmeta");
                xmpmeta.setAttributeNS("http://www.w3.org/2000/xmlns/", "xmlns:x", NS_X);
                xmpmeta.setAttributeNS(NS_X, "x:xmptk", "Photo Desk");
                Element rdf = doc.createElementNS(NS_RDF, "rdf:RDF");
                rdf.setAttributeNS("http://www.w3.org/2000/xmlns/", "xmlns:rdf", NS_RDF);
                desc = doc.createElementNS(NS_RDF, "rdf:Description");
                desc.setAttributeNS(NS_RDF, "rdf:about", "");
                rdf.appendChild(desc);
                xmpmeta.appendChild(rdf);
                doc.appendChild(xmpmeta);
            }

            if (hasCamera) {
                String cleanCam = cleanMeta(camera);
                if (cleanCam != null) {
                    setProp(desc, "tiff", NS_TIFF, "Model", cleanCam);
                    String make = inferCameraMake(cleanCam);
                    if (make != null) setProp(desc, "tiff", NS_TIFF, "Make", make);
                    else removeProp(desc, NS_TIFF, "Make");
                } else if (camera != null && embeddedCamera != null) {
                    setProp(desc, "tiff", NS_TIFF, "Model", "");
                    removeProp(desc, NS_TIFF, "Make");
                } else {
                    removeProp(desc, NS_TIFF, "Model");
                    removeProp(desc, NS_TIFF, "Make");
                }
            }

            if (hasLens) {
                String cleanLens = cleanMeta(lens);
                if (cleanLens != null) {
                    setProp(desc, "exifEX", NS_EXIF_EX, "LensModel", cleanLens);
                    setProp(desc, "aux", NS_AUX, "Lens", cleanLens);
                    removeProp(desc, NS_EXIF_EX, "LensMake");
                } else if (lens != null && embeddedLens != null) {
                    setProp(desc, "exifEX", NS_EXIF_EX, "LensModel", "");
                    setProp(desc, "aux", NS_AUX, "Lens", "");
                    removeProp(desc, NS_EXIF_EX, "LensMake");
                } else {
                    removeProp(desc, NS_EXIF_EX, "LensModel");
                    removeProp(desc, NS_AUX, "Lens");
                    removeProp(desc, NS_EXIF_EX, "LensMake");
                }
            }

            if (hasFilm) {
                String cleanFilm = cleanMeta(film);
                if (cleanFilm != null) {
                    setProp(desc, "photodesk", NS_PHOTODESK, "Film", cleanFilm);
                    setFilmKeyword(doc, desc, cleanFilm);
                } else {
                    removeProp(desc, NS_PHOTODESK, "Film");
                    setFilmKeyword(doc, desc, null);
                }
            }

            if (hasRoll) {
                String cleanRoll = cleanMeta(roll);
                if (cleanRoll != null) {
                    setProp(desc, "photodesk", NS_PHOTODESK, "Roll", cleanRoll);
                    setRollKeyword(doc, desc, cleanRoll);
                } else {
                    removeProp(desc, NS_PHOTODESK, "Roll");
                    setRollKeyword(doc, desc, null);
                }
            }

            if (hasRating) {
                int clamped = Math.max(0, Math.min(5, rating));
                if (clamped > 0) setProp(desc, "xmp", NS_XMP, "Rating", Integer.toString(clamped));
                else removeProp(desc, NS_XMP, "Rating");
            }

            if (hasTags) {
                setSubjectTags(doc, desc, tags);
            }

            if (allowDelete && isPhotoDeskOwned) {
                boolean hasProp = false;
                NamedNodeMap attrs = desc.getAttributes();
                for (int i = 0; i < attrs.getLength(); i++) {
                    Attr a = (Attr) attrs.item(i);
                    String ns = a.getNamespaceURI();
                    if ("http://www.w3.org/2000/xmlns/".equals(ns)) continue;
                    if (NS_RDF.equals(ns) && "about".equals(a.getLocalName())) continue;
                    hasProp = true;
                    break;
                }
                if (!hasProp) {
                    NodeList children = desc.getChildNodes();
                    for (int i = 0; i < children.getLength(); i++) {
                        if (children.item(i).getNodeType() == Node.ELEMENT_NODE) { hasProp = true; break; }
                    }
                }
                if (!hasProp) return null;
            }

            Transformer tf = TransformerFactory.newInstance().newTransformer();
            tf.setOutputProperty(OutputKeys.OMIT_XML_DECLARATION, "yes");
            tf.setOutputProperty(OutputKeys.INDENT, "yes");
            StringWriter sw = new StringWriter();
            tf.transform(new DOMSource(doc.getDocumentElement()), new StreamResult(sw));
            String packet = "<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n"
                    + sw.toString().trim() + "\n<?xpacket end=\"w\"?>\n";
            return packet.getBytes(StandardCharsets.UTF_8);
        } catch (IOException e) {
            throw e;
        } catch (Exception e) {
            throw new IOException("无法更新 .xmp 元数据", e);
        }
    }
}
