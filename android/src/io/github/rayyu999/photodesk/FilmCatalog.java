package io.github.rayyu999.photodesk;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.regex.Pattern;

/**
 * Built-in authentic 135 (ISO 1007 / KS-1870), 120 (ISO 732), and minimalist
 * darkroom film stock presets, auto-matching rules, and exact border geometry
 * shared with design/film.js, macOS FilmBorder.swift, and Windows FilmCatalog.cs.
 */
final class FilmCatalog {
    private FilmCatalog() {}

    static final int MAX_CANVAS_EDGE = 12247;
    static final long MAX_PIXELS = 150_000_000L;
    static final String DEFAULT_FALLBACK_ID = "kodak-portra-400";

    static final class Stock {
        final String id;
        final String name;
        final String format;   // "135", "120", "darkroom"
        final String family;   // "kodak", "cine", "fuji", "ilford", "clean"
        final int baseRgb;
        final int inkRgb;
        final boolean glow;
        final String topBrand;
        final String botBrand;
        final String botCode;
        final String keykode;
        final String dxType;   // "kodak", "fuji", "ilford", "keykode"
        final String tri;      // "kodak", "fuji", "ilford", "none"
        final String topMark;  // "kodakTri", "kodakTri2", "kodakDot", "fujiArrow", "ilfordDots", "none"
        final boolean showNum120;

        Stock(String id, String name, String format, String family, int baseRgb, int inkRgb, boolean glow,
              String topBrand, String botBrand, String botCode, String keykode,
              String dxType, String tri, String topMark, boolean showNum120) {
            this.id = id;
            this.name = name;
            this.format = format;
            this.family = family;
            this.baseRgb = baseRgb;
            this.inkRgb = inkRgb;
            this.glow = glow;
            this.topBrand = topBrand;
            this.botBrand = botBrand;
            this.botCode = botCode;
            this.keykode = keykode;
            this.dxType = dxType;
            this.tri = tri;
            this.topMark = topMark;
            this.showNum120 = showNum120;
        }
    }

    static final class StripMetrics {
        final boolean isPortrait;
        final double unit;
        final int rebate;
        final int side;
        final int stripW;
        final int stripH;
        final int photoX;
        final int photoY;

        StripMetrics(boolean isPortrait, double unit, int rebate, int side,
                     int stripW, int stripH, int photoX, int photoY) {
            this.isPortrait = isPortrait;
            this.unit = unit;
            this.rebate = rebate;
            this.side = side;
            this.stripW = stripW;
            this.stripH = stripH;
            this.photoX = photoX;
            this.photoY = photoY;
        }
    }

    static final class Layout {
        final int outW;
        final int outH;
        final int stripX;
        final int stripY;
        final int stripW;
        final int stripH;
        final int photoX;
        final int photoY;
        final int photoW;
        final int photoH;
        final int gap;
        final boolean valid;
        final StripMetrics metrics;

        Layout(int outW, int outH, int stripX, int stripY, int stripW, int stripH,
               int photoX, int photoY, int photoW, int photoH, int gap, boolean valid, StripMetrics metrics) {
            this.outW = outW;
            this.outH = outH;
            this.stripX = stripX;
            this.stripY = stripY;
            this.stripW = stripW;
            this.stripH = stripH;
            this.photoX = photoX;
            this.photoY = photoY;
            this.photoW = photoW;
            this.photoH = photoH;
            this.gap = gap;
            this.valid = valid;
            this.metrics = metrics;
        }
    }

    static final Stock[] STOCKS = new Stock[]{
        // ---- 135 / 35mm ----
        new Stock("kodak-portra-400", "Kodak Portra 400", "135", "kodak", 0x12100e, 0xe7ab3e, true,
            "KODAK 400 PORTRA", "KODAK PORTRA 400", "5006", "", "kodak", "kodak", "none", false),
        new Stock("kodak-portra-160", "Kodak Portra 160", "135", "kodak", 0x12100e, 0xe4ad48, true,
            "KODAK 160 PORTRA", "KODAK PORTRA 160", "5005", "", "kodak", "kodak", "none", false),
        new Stock("kodak-portra-800", "Kodak Portra 800", "135", "kodak", 0x12100e, 0xeb9f36, true,
            "KODAK 800 PORTRA", "KODAK PORTRA 800", "8808", "", "kodak", "kodak", "none", false),
        new Stock("kodak-gold-200", "Kodak Gold 200", "135", "kodak", 0x14110e, 0xec9c30, true,
            "KODAK 200-6", "KODAK GB 200-7", "", "", "kodak", "kodak", "none", false),
        new Stock("kodak-colorplus-200", "Kodak ColorPlus 200", "135", "kodak", 0x14110e, 0xe89f38, true,
            "KODAK 200", "KODAK COLORPLUS 200", "", "", "kodak", "kodak", "none", false),
        new Stock("kodak-ultramax-400", "Kodak Ultramax 400", "135", "kodak", 0x14110e, 0xee9b2e, true,
            "KODAK 400-8", "KODAK GC 400-8", "", "", "kodak", "kodak", "none", false),
        new Stock("kodak-ektar-100", "Kodak Ektar 100", "135", "kodak", 0x11100e, 0xf2bf40, true,
            "KODAK EKTAR 100", "EKTAR 100", "5004", "", "kodak", "kodak", "none", false),
        new Stock("kodak-trix-400", "Kodak Tri-X 400", "135", "kodak", 0x111214, 0xd6dae0, false,
            "KODAK 400TX", "KODAK SAFETY FILM 5063", "", "", "kodak", "none", "none", false),
        new Stock("kodak-vision3-500t", "Kodak Vision3 500T", "135", "cine", 0x15100f, 0xe79b3c, true,
            "EASTMAN 5219", "VISION3 500T", "5219", "KJ 5219", "keykode", "none", "none", false),
        new Stock("kodak-vision3-250d", "Kodak Vision3 250D", "135", "cine", 0x14110e, 0xeab042, true,
            "EASTMAN 5207", "VISION3 250D", "5207", "KJ 5207", "keykode", "none", "none", false),
        new Stock("cinestill-800t", "CineStill 800T", "135", "cine", 0x15100f, 0xe8963a, true,
            "CINESTILL 800T", "800T TUNGSTEN", "5219", "KJ 5219", "keykode", "none", "none", false),
        new Stock("cinestill-400d", "CineStill 400D", "135", "cine", 0x14110e, 0xe6ae46, true,
            "CINESTILL 400D", "400D DYNAMIC", "5207", "KJ 5207", "keykode", "none", "none", false),
        new Stock("fuji-superia-400", "Fujifilm Superia 400", "135", "fuji", 0x0f1310, 0x8ed979, true,
            "SUPERIA 400", "FUJI 400", "CH-12", "", "fuji", "fuji", "none", false),
        new Stock("fuji-c200", "Fujifilm C200", "135", "fuji", 0x0f1310, 0x93da7c, true,
            "FUJI 200", "FUJICOLOR C200", "CA-24", "", "fuji", "fuji", "none", false),
        new Stock("fuji-velvia-50", "Fujifilm Velvia 50", "135", "fuji", 0x08080a, 0xe8ecf1, false,
            "FUJICHROME RVP50", "FUJIFILM", "RVP 50", "", "fuji", "none", "none", false),
        new Stock("fuji-provia-100f", "Fujifilm Provia 100F", "135", "fuji", 0x08080a, 0xe5e9ee, false,
            "FUJICHROME RDPIII", "FUJIFILM", "RDP III", "", "fuji", "none", "none", false),
        new Stock("ilford-hp5-400", "Ilford HP5 Plus 400", "135", "ilford", 0x101113, 0xdfe2e7, false,
            "ILFORD HP5 PLUS", "ILFORD HP5 PLUS", "", "", "ilford", "ilford", "none", false),
        new Stock("ilford-delta-400", "Ilford Delta 400", "135", "ilford", 0x101113, 0xdfe2e7, false,
            "ILFORD DELTA 400", "ILFORD DELTA 400 PRO", "", "", "ilford", "ilford", "none", false),

        // ---- 120 Medium Format ----
        new Stock("kodak-portra-400-120", "Kodak Portra 400 (120)", "120", "kodak", 0x110f0d, 0xe7ab3e, true,
            "KODAK 400 PORTRA", "KODAK PORTRA 400", "", "", "kodak", "none", "kodakTri", true),
        new Stock("kodak-portra-160-120", "Kodak Portra 160 (120)", "120", "kodak", 0x110f0d, 0xe4ad48, true,
            "KODAK 160 PORTRA", "KODAK PORTRA 160", "", "", "kodak", "none", "kodakTri", true),
        new Stock("kodak-gold-200-120", "Kodak Gold 200 (120)", "120", "kodak", 0x13100d, 0xec9c30, true,
            "KODAK GOLD 200", "KODAK GB 200", "", "", "kodak", "none", "kodakDot", true),
        new Stock("kodak-ektar-100-120", "Kodak Ektar 100 (120)", "120", "kodak", 0x110f0d, 0xf2bf40, true,
            "KODAK EKTAR 100", "KODAK EKTAR 100", "", "", "kodak", "none", "kodakTri", true),
        new Stock("kodak-trix-400-120", "Kodak Tri-X 400 (120)", "120", "kodak", 0x101113, 0xd6dae0, false,
            "KODAK 400TX", "SAFETY FILM 6043", "", "", "kodak", "none", "kodakTri2", true),
        new Stock("cinestill-800t-120", "CineStill 800T (120)", "120", "cine", 0x15100f, 0xe8963a, true,
            "CINESTILL 800T", "800T TUNGSTEN 120", "", "", "keykode", "none", "kodakTri2", true),
        new Stock("fuji-pro-400h-120", "Fujifilm Pro 400H (120)", "120", "fuji", 0x0f1210, 0x92db86, true,
            "FUJI PRO 400H", "FUJIFILM PRO 400H", "", "", "fuji", "none", "fujiArrow", true),
        new Stock("fuji-acros-100-120", "Fujifilm Acros 100 II (120)", "120", "fuji", 0x0e0f11, 0xe2e5ea, false,
            "NEOPAN 100 ACROS II", "FUJIFILM ACROS II", "", "", "fuji", "none", "fujiArrow", true),
        new Stock("fuji-velvia-50-120", "Fujifilm Velvia 50 (120)", "120", "fuji", 0x08080a, 0xe8ecf1, false,
            "FUJICHROME RVP50", "FUJIFILM RVP 50", "", "", "fuji", "none", "fujiArrow", true),
        new Stock("fuji-provia-100f-120", "Fujifilm Provia 100F (120)", "120", "fuji", 0x08080a, 0xe5e9ee, false,
            "FUJICHROME RDPIII", "FUJIFILM RDP III", "", "", "fuji", "none", "fujiArrow", true),
        new Stock("ilford-hp5-120", "Ilford HP5 Plus (120)", "120", "ilford", 0x0f1012, 0xdfe2e7, false,
            "ILFORD HP5 PLUS", "ILFORD HP5 PLUS", "", "", "ilford", "none", "ilfordDots", false),
        new Stock("ilford-delta-100-120", "Ilford Delta 100 (120)", "120", "ilford", 0x0f1012, 0xdfe2e7, false,
            "ILFORD DELTA 100", "ILFORD DELTA 100 PRO", "", "", "ilford", "none", "ilfordDots", false),

        // ---- Darkroom ----
        new Stock("darkroom-clean", "极简暗房黑边", "darkroom", "clean", 0x101012, 0xb8bcc4, false,
            "", "", "", "", "kodak", "none", "none", false)
    };

    private static final Map<String, Stock> BY_ID = new HashMap<>();
    static {
        for (Stock s : STOCKS) BY_ID.put(s.id, s);
    }

    private static final Pattern MF_CAMERA = Pattern.compile(
            "\\b(rollei|rolleiflex|hasselblad|pentax\\s*6[47]|mamiya\\s*[67rzb]|bronica|makina|yashica-?mat|gfx(?:\\s*\\d+[a-z]*)?|gw6|gsw6|ga645|gx680)\\b",
            Pattern.CASE_INSENSITIVE);
    private static final Pattern EXPLICIT_120 = Pattern.compile("\\b120\\b|\\(120\\)|·\\s*120", Pattern.CASE_INSENSITIVE);
    private static final Pattern EXPLICIT_135 = Pattern.compile("\\b(135|35mm)\\b|\\(135\\)|·\\s*135", Pattern.CASE_INSENSITIVE);
    private static final Pattern FORMAT_TOKEN = Pattern.compile("\\(?(?:120|135|35mm)\\)?|·\\s*(?:120|135)", Pattern.CASE_INSENSITIVE);
    private static final Pattern FUJI_RX = Pattern.compile("fuji|superia|velvia|provia|acros|natura|venus", Pattern.CASE_INSENSITIVE);
    private static final Pattern ILFORD_RX = Pattern.compile("ilford|hp5|fp4|delta|xp2|pan\\s*f|foma|kentmere|tri-?x|tmax", Pattern.CASE_INSENSITIVE);
    private static final Pattern CINE_RX = Pattern.compile("cine|vision3|500t|250d|800t|400d|5219|5207", Pattern.CASE_INSENSITIVE);

    static Stock findById(String id) {
        return id == null ? null : BY_ID.get(id);
    }

    static boolean isMediumFormatCamera(String camera) {
        String c = PhotoMetadata.cleanMeta(camera);
        return c != null && MF_CAMERA.matcher(c).find();
    }

    private static String normKey(String raw) {
        String lower = raw.toLowerCase(Locale.ROOT);
        StringBuilder sb = new StringBuilder(lower.length());
        for (int i = 0; i < lower.length(); i++) {
            char ch = lower.charAt(i);
            if (Character.isLetterOrDigit(ch)) sb.append(ch);
        }
        return sb.toString();
    }

    static Stock findStock(String raw, boolean prefer120) {
        String text = PhotoMetadata.cleanMeta(raw);
        if (text == null) return null;
        Stock direct = BY_ID.get(text);
        if (direct != null) return direct;
        String wantFormat = EXPLICIT_120.matcher(text).find() ? "120"
                : EXPLICIT_135.matcher(text).find() ? "135"
                : (prefer120 ? "120" : "135");
        String nk = normKey(FORMAT_TOKEN.matcher(text).replaceAll(""));
        if (nk.isEmpty()) return null;
        List<Stock> exact = new ArrayList<>();
        for (Stock s : STOCKS) {
            if (normKey(FORMAT_TOKEN.matcher(s.name).replaceAll("")).equals(nk)) exact.add(s);
        }
        if (!exact.isEmpty()) {
            for (Stock s : exact) if (wantFormat.equals(s.format)) return s;
            return exact.get(0);
        }
        List<Stock> fuzzy = new ArrayList<>();
        for (Stock s : STOCKS) {
            String sn = normKey(FORMAT_TOKEN.matcher(s.name).replaceAll(""));
            if (sn.contains(nk) || nk.contains(sn)) fuzzy.add(s);
        }
        if (!fuzzy.isEmpty()) {
            for (Stock s : fuzzy) if (wantFormat.equals(s.format)) return s;
            return fuzzy.get(0);
        }
        return null;
    }

    static Stock buildCustomStock(String name, boolean prefer120) {
        String cleaned = PhotoMetadata.cleanMeta(name);
        if (cleaned == null) cleaned = name;
        String label = cleaned.toUpperCase(Locale.ROOT);
        if (label.length() > 26) label = label.substring(0, 26);
        boolean isFuji = FUJI_RX.matcher(cleaned).find();
        boolean isIlford = ILFORD_RX.matcher(cleaned).find();
        boolean isCine = CINE_RX.matcher(cleaned).find();
        String format = EXPLICIT_120.matcher(cleaned).find() ? "120"
                : EXPLICIT_135.matcher(cleaned).find() ? "135"
                : (prefer120 ? "120" : "135");
        String family = isCine ? "cine" : isFuji ? "fuji" : isIlford ? "ilford" : "kodak";
        return new Stock(
                "custom:" + normKey(cleaned) + ":" + format,
                cleaned, format, family,
                isFuji ? 0x0f1310 : isIlford ? 0x101113 : 0x12100e,
                isFuji ? 0x8ed979 : isIlford ? 0xdfe2e7 : 0xe7ab3e,
                !isIlford,
                label, label, "", isCine ? "KJ 5219" : "",
                isCine ? "keykode" : isFuji ? "fuji" : isIlford ? "ilford" : "kodak",
                isIlford ? "ilford" : isFuji ? "fuji" : isCine ? "none" : "kodak",
                isFuji ? "fujiArrow" : isIlford ? "ilfordDots" : "kodakTri",
                !isIlford);
    }

    static Stock resolveStock(String filmName, String cameraName, int width, int height,
                              String filmStockId, String fallbackId) {
        Stock fallback = findById(fallbackId);
        if (fallback == null) fallback = BY_ID.get(DEFAULT_FALLBACK_ID);
        if (filmStockId != null && !filmStockId.isEmpty() && !"auto".equals(filmStockId)) {
            Stock chosen = findById(filmStockId);
            return chosen != null ? chosen : fallback;
        }
        String recorded = PhotoMetadata.cleanMeta(filmName);
        if (recorded == null) return fallback;
        boolean isSquare = width > 0 && height > 0 && Math.abs(width - height) / (double) Math.max(width, height) < 0.08;
        boolean prefer120 = isMediumFormatCamera(cameraName) || isSquare;
        Stock hit = findStock(recorded, prefer120);
        return hit != null ? hit : buildCustomStock(recorded, prefer120);
    }

    static StripMetrics stripMetrics(int photoW, int photoH, Stock stock) {
        if ("135".equals(stock.format)) {
            boolean isPortrait = photoH > photoW;
            double shortSide = isPortrait ? photoW : photoH;
            double unit = shortSide / 24.0;
            int rebate = Math.max(4, (int) Math.round(5.50 * unit));
            int side = Math.max(2, (int) Math.round(1.00 * unit));
            int stripW = isPortrait ? (photoW + 2 * rebate) : (photoW + 2 * side);
            int stripH = isPortrait ? (photoH + 2 * side) : (photoH + 2 * rebate);
            return new StripMetrics(isPortrait, unit, rebate, side, stripW, stripH,
                    isPortrait ? rebate : side, isPortrait ? side : rebate);
        }
        if ("120".equals(stock.format)) {
            double unit = Math.min(photoW, photoH) / 56.0;
            int rebate = Math.max(6, (int) Math.round(3.50 * unit));
            int side = Math.max(4, (int) Math.round(2.60 * unit));
            return new StripMetrics(false, unit, rebate, side, photoW + 2 * side, photoH + 2 * rebate, side, rebate);
        }
        int b = Math.max(6, (int) Math.round(Math.min(photoW, photoH) * 0.048));
        return new StripMetrics(false, Math.min(photoW, photoH) / 56.0, b, b, photoW + 2 * b, photoH + 2 * b, b, b);
    }

    static Layout measureCanvas(int srcW, int srcH, Stock stock, int size, int margin, String filmMount) {
        if (srcW <= 0 || srcH <= 0) return null;
        boolean original = size == 0;
        boolean mounted = !"raw".equals(filmMount);
        int effMargin = mounted ? margin : 0;
        StripMetrics rawM = stripMetrics(srcW, srcH, stock);

        if (!mounted) {
            int pW, pH;
            if (original) {
                pW = srcW; pH = srcH;
            } else {
                double longest = Math.max(rawM.stripW, rawM.stripH);
                double scale = size / longest;
                pW = Math.max(1, (int) Math.round(srcW * scale));
                pH = Math.max(1, (int) Math.round(srcH * scale));
            }
            StripMetrics m = stripMetrics(pW, pH, stock);
            boolean valid = m.stripW > 0 && m.stripH > 0
                    && (long) m.stripW * m.stripH <= MAX_PIXELS
                    && Math.max(m.stripW, m.stripH) <= MAX_CANVAS_EDGE;
            return new Layout(m.stripW, m.stripH, 0, 0, m.stripW, m.stripH,
                    m.photoX, m.photoY, pW, pH, 0, valid, m);
        }

        int stripLongest = Math.max(rawM.stripW, rawM.stripH);
        int canvasSize, gap, photoW, photoH;
        if (original) {
            double denom = 100.0 - 2.0 * effMargin;
            gap = (int) Math.round(stripLongest * effMargin / denom);
            canvasSize = stripLongest + 2 * gap;
            photoW = srcW; photoH = srcH;
        } else {
            canvasSize = size;
            gap = (int) Math.round(canvasSize * effMargin / 100.0);
            int edge = canvasSize - 2 * gap;
            if (edge <= 0) return null;
            double scale = edge / (double) stripLongest;
            photoW = Math.max(1, (int) Math.round(srcW * scale));
            photoH = Math.max(1, (int) Math.round(srcH * scale));
        }
        StripMetrics m = stripMetrics(photoW, photoH, stock);
        if (!original && (m.stripW > canvasSize || m.stripH > canvasSize)) {
            double adj = Math.min(canvasSize / (double) m.stripW, canvasSize / (double) m.stripH);
            photoW = Math.max(1, (int) Math.floor(photoW * adj));
            photoH = Math.max(1, (int) Math.floor(photoH * adj));
            m = stripMetrics(photoW, photoH, stock);
        }
        int stripX = (canvasSize - m.stripW) / 2;
        int stripY = (canvasSize - m.stripH) / 2;
        boolean valid = canvasSize > 0 && canvasSize <= MAX_CANVAS_EDGE
                && (long) canvasSize * canvasSize <= MAX_PIXELS && stripX >= 0 && stripY >= 0;
        return new Layout(canvasSize, canvasSize, stripX, stripY, m.stripW, m.stripH,
                stripX + m.photoX, stripY + m.photoY, photoW, photoH, gap, valid, m);
    }
}
