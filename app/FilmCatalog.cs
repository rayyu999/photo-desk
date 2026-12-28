using System.Text;
using System.Text.RegularExpressions;

namespace PhotoDesk;

internal sealed record FilmStock(
    string Id,
    string Name,
    string Format,   // "135", "120", "darkroom"
    string Family,   // "kodak", "cine", "fuji", "ilford", "clean"
    uint BaseRgb,
    uint InkRgb,
    bool Glow,
    string TopBrand,
    string BotBrand,
    string BotCode,
    string Keykode,
    string DxType,   // "kodak", "fuji", "ilford", "keykode"
    string Tri,      // "kodak", "fuji", "ilford", "none"
    string TopMark,  // "kodakTri", "kodakTri2", "kodakDot", "fujiArrow", "ilfordDots", "none"
    bool ShowNum120
);

internal readonly record struct FilmStripMetrics(
    bool IsPortrait,
    double Unit,
    int Rebate,
    int Side,
    int StripW,
    int StripH,
    int PhotoX,
    int PhotoY
);

internal readonly record struct FilmCanvasLayout(
    int OutW,
    int OutH,
    int StripX,
    int StripY,
    int StripW,
    int StripH,
    int PhotoX,
    int PhotoY,
    int PhotoW,
    int PhotoH,
    int Gap,
    bool Valid,
    FilmStripMetrics Metrics
);

internal static class FilmCatalog
{
    public const int MaxCanvasEdge = 12247;
    public const long MaxPixels = 150_000_000;
    public const string DefaultFallbackId = "kodak-portra-400";

    public static readonly FilmStock[] Stocks =
    [
        // ---- 135 / 35mm ----
        new("kodak-portra-400", "Kodak Portra 400", "135", "kodak", 0x12100e, 0xe7ab3e, true,
            "KODAK 400 PORTRA", "KODAK PORTRA 400", "5006", "", "kodak", "kodak", "none", false),
        new("kodak-portra-160", "Kodak Portra 160", "135", "kodak", 0x12100e, 0xe4ad48, true,
            "KODAK 160 PORTRA", "KODAK PORTRA 160", "5005", "", "kodak", "kodak", "none", false),
        new("kodak-portra-800", "Kodak Portra 800", "135", "kodak", 0x12100e, 0xeb9f36, true,
            "KODAK 800 PORTRA", "KODAK PORTRA 800", "8808", "", "kodak", "kodak", "none", false),
        new("kodak-gold-200", "Kodak Gold 200", "135", "kodak", 0x14110e, 0xec9c30, true,
            "KODAK 200-6", "KODAK GB 200-7", "", "", "kodak", "kodak", "none", false),
        new("kodak-colorplus-200", "Kodak ColorPlus 200", "135", "kodak", 0x14110e, 0xe89f38, true,
            "KODAK 200", "KODAK COLORPLUS 200", "", "", "kodak", "kodak", "none", false),
        new("kodak-ultramax-400", "Kodak Ultramax 400", "135", "kodak", 0x14110e, 0xee9b2e, true,
            "KODAK 400-8", "KODAK GC 400-8", "", "", "kodak", "kodak", "none", false),
        new("kodak-ektar-100", "Kodak Ektar 100", "135", "kodak", 0x11100e, 0xf2bf40, true,
            "KODAK EKTAR 100", "EKTAR 100", "5004", "", "kodak", "kodak", "none", false),
        new("kodak-trix-400", "Kodak Tri-X 400", "135", "kodak", 0x111214, 0xd6dae0, false,
            "KODAK 400TX", "KODAK SAFETY FILM 5063", "", "", "kodak", "none", "none", false),
        new("kodak-vision3-500t", "Kodak Vision3 500T", "135", "cine", 0x15100f, 0xe79b3c, true,
            "EASTMAN 5219", "VISION3 500T", "5219", "KJ 5219", "keykode", "none", "none", false),
        new("kodak-vision3-250d", "Kodak Vision3 250D", "135", "cine", 0x14110e, 0xeab042, true,
            "EASTMAN 5207", "VISION3 250D", "5207", "KJ 5207", "keykode", "none", "none", false),
        new("cinestill-800t", "CineStill 800T", "135", "cine", 0x15100f, 0xe8963a, true,
            "CINESTILL 800T", "800T TUNGSTEN", "5219", "KJ 5219", "keykode", "none", "none", false),
        new("cinestill-400d", "CineStill 400D", "135", "cine", 0x14110e, 0xe6ae46, true,
            "CINESTILL 400D", "400D DYNAMIC", "5207", "KJ 5207", "keykode", "none", "none", false),
        new("fuji-superia-400", "Fujifilm Superia 400", "135", "fuji", 0x0f1310, 0x8ed979, true,
            "SUPERIA 400", "FUJI 400", "CH-12", "", "fuji", "fuji", "none", false),
        new("fuji-c200", "Fujifilm C200", "135", "fuji", 0x0f1310, 0x93da7c, true,
            "FUJI 200", "FUJICOLOR C200", "CA-24", "", "fuji", "fuji", "none", false),
        new("fuji-velvia-50", "Fujifilm Velvia 50", "135", "fuji", 0x08080a, 0xe8ecf1, false,
            "FUJICHROME RVP50", "FUJIFILM", "RVP 50", "", "fuji", "none", "none", false),
        new("fuji-provia-100f", "Fujifilm Provia 100F", "135", "fuji", 0x08080a, 0xe5e9ee, false,
            "FUJICHROME RDPIII", "FUJIFILM", "RDP III", "", "fuji", "none", "none", false),
        new("ilford-hp5-400", "Ilford HP5 Plus 400", "135", "ilford", 0x101113, 0xdfe2e7, false,
            "ILFORD HP5 PLUS", "ILFORD HP5 PLUS", "", "", "ilford", "ilford", "none", false),
        new("ilford-delta-400", "Ilford Delta 400", "135", "ilford", 0x101113, 0xdfe2e7, false,
            "ILFORD DELTA 400", "ILFORD DELTA 400 PRO", "", "", "ilford", "ilford", "none", false),

        // ---- 120 Medium Format ----
        new("kodak-portra-400-120", "Kodak Portra 400 (120)", "120", "kodak", 0x110f0d, 0xe7ab3e, true,
            "KODAK 400 PORTRA", "KODAK PORTRA 400", "", "", "kodak", "none", "kodakTri", true),
        new("kodak-portra-160-120", "Kodak Portra 160 (120)", "120", "kodak", 0x110f0d, 0xe4ad48, true,
            "KODAK 160 PORTRA", "KODAK PORTRA 160", "", "", "kodak", "none", "kodakTri", true),
        new("kodak-gold-200-120", "Kodak Gold 200 (120)", "120", "kodak", 0x13100d, 0xec9c30, true,
            "KODAK GOLD 200", "KODAK GB 200", "", "", "kodak", "none", "kodakDot", true),
        new("kodak-ektar-100-120", "Kodak Ektar 100 (120)", "120", "kodak", 0x110f0d, 0xf2bf40, true,
            "KODAK EKTAR 100", "KODAK EKTAR 100", "", "", "kodak", "none", "kodakTri", true),
        new("kodak-trix-400-120", "Kodak Tri-X 400 (120)", "120", "kodak", 0x101113, 0xd6dae0, false,
            "KODAK 400TX", "SAFETY FILM 6043", "", "", "kodak", "none", "kodakTri2", true),
        new("cinestill-800t-120", "CineStill 800T (120)", "120", "cine", 0x15100f, 0xe8963a, true,
            "CINESTILL 800T", "800T TUNGSTEN 120", "", "", "keykode", "none", "kodakTri2", true),
        new("fuji-pro-400h-120", "Fujifilm Pro 400H (120)", "120", "fuji", 0x0f1210, 0x92db86, true,
            "FUJI PRO 400H", "FUJIFILM PRO 400H", "", "", "fuji", "none", "fujiArrow", true),
        new("fuji-acros-100-120", "Fujifilm Acros 100 II (120)", "120", "fuji", 0x0e0f11, 0xe2e5ea, false,
            "NEOPAN 100 ACROS II", "FUJIFILM ACROS II", "", "", "fuji", "none", "fujiArrow", true),
        new("fuji-velvia-50-120", "Fujifilm Velvia 50 (120)", "120", "fuji", 0x08080a, 0xe8ecf1, false,
            "FUJICHROME RVP50", "FUJIFILM RVP 50", "", "", "fuji", "none", "fujiArrow", true),
        new("fuji-provia-100f-120", "Fujifilm Provia 100F (120)", "120", "fuji", 0x08080a, 0xe5e9ee, false,
            "FUJICHROME RDPIII", "FUJIFILM RDP III", "", "", "fuji", "none", "fujiArrow", true),
        new("ilford-hp5-120", "Ilford HP5 Plus (120)", "120", "ilford", 0x0f1012, 0xdfe2e7, false,
            "ILFORD HP5 PLUS", "ILFORD HP5 PLUS", "", "", "ilford", "none", "ilfordDots", false),
        new("ilford-delta-100-120", "Ilford Delta 100 (120)", "120", "ilford", 0x0f1012, 0xdfe2e7, false,
            "ILFORD DELTA 100", "ILFORD DELTA 100 PRO", "", "", "ilford", "none", "ilfordDots", false),

        // ---- Darkroom ----
        new("darkroom-clean", "极简暗房黑边", "darkroom", "clean", 0x101012, 0xb8bcc4, false,
            "", "", "", "", "kodak", "none", "none", false)
    ];

    static readonly Dictionary<string, FilmStock> ById = Stocks.ToDictionary(s => s.Id, StringComparer.Ordinal);
    static readonly Regex MfCameraRx = new(@"\b(rollei|rolleiflex|hasselblad|pentax\s*6[47]|mamiya\s*[67rzb]|bronica|makina|yashica-?mat|gfx(?:\s*\d+[a-z]*)?|gw6|gsw6|ga645|gx680)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Explicit120Rx = new(@"\b120\b|\(120\)|·\s*120", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Explicit135Rx = new(@"\b(135|35mm)\b|\(135\)|·\s*135", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex FormatTokenRx = new(@"\(?(?:120|135|35mm)\)?|·\s*(?:120|135)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex FujiRx = new(@"fuji|superia|velvia|provia|acros|natura|venus", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex IlfordRx = new(@"ilford|hp5|fp4|delta|xp2|pan\s*f|foma|kentmere|tri-?x|tmax", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex CineRx = new(@"cine|vision3|500t|250d|800t|400d|5219|5207", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static FilmStock? FindById(string? id) =>
        id != null && ById.TryGetValue(id, out var s) ? s : null;

    public static bool IsMediumFormatCamera(string? camera)
    {
        var c = PhotoMetadata.CleanMeta(camera);
        return c != null && MfCameraRx.IsMatch(c);
    }

    static string NormKey(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char ch in raw.ToLowerInvariant())
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
        return sb.ToString();
    }

    public static FilmStock? FindStock(string? raw, bool prefer120)
    {
        var text = PhotoMetadata.CleanMeta(raw);
        if (text == null) return null;
        if (ById.TryGetValue(text, out var direct)) return direct;
        string wantFormat = Explicit120Rx.IsMatch(text) ? "120"
            : Explicit135Rx.IsMatch(text) ? "135"
            : (prefer120 ? "120" : "135");
        var nk = NormKey(FormatTokenRx.Replace(text, ""));
        if (nk.Length == 0) return null;
        var exact = Stocks.Where(s => NormKey(FormatTokenRx.Replace(s.Name, "")) == nk).ToList();
        if (exact.Count > 0)
            return exact.FirstOrDefault(s => s.Format == wantFormat) ?? exact[0];
        var fuzzy = Stocks.Where(s =>
        {
            var sn = NormKey(FormatTokenRx.Replace(s.Name, ""));
            return sn.Contains(nk, StringComparison.Ordinal) || nk.Contains(sn, StringComparison.Ordinal);
        }).ToList();
        if (fuzzy.Count > 0)
            return fuzzy.FirstOrDefault(s => s.Format == wantFormat) ?? fuzzy[0];
        return null;
    }

    public static FilmStock BuildCustomStock(string name, bool prefer120)
    {
        var cleaned = PhotoMetadata.CleanMeta(name) ?? name;
        var label = cleaned.ToUpperInvariant();
        if (label.Length > 26) label = label[..26];
        bool isFuji = FujiRx.IsMatch(cleaned);
        bool isIlford = IlfordRx.IsMatch(cleaned);
        bool isCine = CineRx.IsMatch(cleaned);
        string format = Explicit120Rx.IsMatch(cleaned) ? "120"
            : Explicit135Rx.IsMatch(cleaned) ? "135"
            : (prefer120 ? "120" : "135");
        string family = isCine ? "cine" : isFuji ? "fuji" : isIlford ? "ilford" : "kodak";
        return new FilmStock(
            Id: "custom:" + NormKey(cleaned) + ":" + format,
            Name: cleaned,
            Format: format,
            Family: family,
            BaseRgb: isFuji ? 0x0f1310u : isIlford ? 0x101113u : 0x12100eu,
            InkRgb: isFuji ? 0x8ed979u : isIlford ? 0xdfe2e7u : 0xe7ab3eu,
            Glow: !isIlford,
            TopBrand: label,
            BotBrand: label,
            BotCode: "",
            Keykode: isCine ? "KJ 5219" : "",
            DxType: isCine ? "keykode" : isFuji ? "fuji" : isIlford ? "ilford" : "kodak",
            Tri: isIlford ? "ilford" : isFuji ? "fuji" : isCine ? "none" : "kodak",
            TopMark: isFuji ? "fujiArrow" : isIlford ? "ilfordDots" : "kodakTri",
            ShowNum120: !isIlford
        );
    }

    public static FilmStock ResolveStock(string? filmName, string? cameraName, int width, int height,
                                         string? filmStockId, string? fallbackId)
    {
        var fallback = FindById(fallbackId) ?? ById[DefaultFallbackId];
        if (!string.IsNullOrEmpty(filmStockId) && !filmStockId.Equals("auto", StringComparison.Ordinal))
            return FindById(filmStockId) ?? fallback;
        var recorded = PhotoMetadata.CleanMeta(filmName);
        if (recorded == null) return fallback;
        bool isSquare = width > 0 && height > 0 && Math.Abs(width - height) / (double)Math.Max(width, height) < 0.08;
        bool prefer120 = IsMediumFormatCamera(cameraName) || isSquare;
        return FindStock(recorded, prefer120) ?? BuildCustomStock(recorded, prefer120);
    }

    public static FilmStripMetrics StripMetrics(int photoW, int photoH, FilmStock stock)
    {
        if (stock.Format == "135")
        {
            bool isPortrait = photoH > photoW;
            double shortSide = isPortrait ? photoW : photoH;
            double unit = shortSide / 24.0;
            int rebate = Math.Max(4, (int)Math.Round(5.50 * unit, MidpointRounding.AwayFromZero));
            int side = Math.Max(2, (int)Math.Round(1.00 * unit, MidpointRounding.AwayFromZero));
            int stripW = isPortrait ? (photoW + 2 * rebate) : (photoW + 2 * side);
            int stripH = isPortrait ? (photoH + 2 * side) : (photoH + 2 * rebate);
            return new FilmStripMetrics(isPortrait, unit, rebate, side, stripW, stripH,
                                        isPortrait ? rebate : side, isPortrait ? side : rebate);
        }
        if (stock.Format == "120")
        {
            double unit = Math.Min(photoW, photoH) / 56.0;
            int rebate = Math.Max(6, (int)Math.Round(3.50 * unit, MidpointRounding.AwayFromZero));
            int side = Math.Max(4, (int)Math.Round(2.60 * unit, MidpointRounding.AwayFromZero));
            return new FilmStripMetrics(false, unit, rebate, side, photoW + 2 * side, photoH + 2 * rebate, side, rebate);
        }
        int b = Math.Max(6, (int)Math.Round(Math.Min(photoW, photoH) * 0.048, MidpointRounding.AwayFromZero));
        return new FilmStripMetrics(false, Math.Min(photoW, photoH) / 56.0, b, b, photoW + 2 * b, photoH + 2 * b, b, b);
    }

    public static FilmCanvasLayout? MeasureCanvas(int srcW, int srcH, FilmStock stock,
                                                  int size, int margin, string? filmMount)
    {
        if (srcW <= 0 || srcH <= 0) return null;
        bool original = size == 0;
        bool mounted = !string.Equals(filmMount, "raw", StringComparison.Ordinal);
        int effMargin = mounted ? margin : 0;
        var rawM = StripMetrics(srcW, srcH, stock);

        if (!mounted)
        {
            int pW, pH;
            if (original) { pW = srcW; pH = srcH; }
            else
            {
                double longest = Math.Max(rawM.StripW, rawM.StripH);
                double scale = size / longest;
                pW = Math.Max(1, (int)Math.Round(srcW * scale, MidpointRounding.AwayFromZero));
                pH = Math.Max(1, (int)Math.Round(srcH * scale, MidpointRounding.AwayFromZero));
            }
            var m = StripMetrics(pW, pH, stock);
            bool valid = m.StripW > 0 && m.StripH > 0 &&
                (long)m.StripW * m.StripH <= MaxPixels &&
                Math.Max(m.StripW, m.StripH) <= MaxCanvasEdge;
            return new FilmCanvasLayout(m.StripW, m.StripH, 0, 0, m.StripW, m.StripH,
                                        m.PhotoX, m.PhotoY, pW, pH, 0, valid, m);
        }

        int stripLongest = Math.Max(rawM.StripW, rawM.StripH);
        int canvasSize, gap, photoW, photoH;
        if (original)
        {
            double denom = 100 - 2 * effMargin;
            gap = (int)Math.Round(stripLongest * effMargin / denom, MidpointRounding.AwayFromZero);
            canvasSize = stripLongest + 2 * gap;
            photoW = srcW; photoH = srcH;
        }
        else
        {
            canvasSize = size;
            gap = (int)Math.Round(canvasSize * effMargin / 100.0, MidpointRounding.AwayFromZero);
            int edge = canvasSize - 2 * gap;
            if (edge <= 0) return null;
            double scale = edge / (double)stripLongest;
            photoW = Math.Max(1, (int)Math.Round(srcW * scale, MidpointRounding.AwayFromZero));
            photoH = Math.Max(1, (int)Math.Round(srcH * scale, MidpointRounding.AwayFromZero));
        }
        var metrics = StripMetrics(photoW, photoH, stock);
        if (!original && (metrics.StripW > canvasSize || metrics.StripH > canvasSize))
        {
            double adj = Math.Min(canvasSize / (double)metrics.StripW, canvasSize / (double)metrics.StripH);
            photoW = Math.Max(1, (int)Math.Floor(photoW * adj));
            photoH = Math.Max(1, (int)Math.Floor(photoH * adj));
            metrics = StripMetrics(photoW, photoH, stock);
        }
        int stripX = (canvasSize - metrics.StripW) / 2;
        int stripY = (canvasSize - metrics.StripH) / 2;
        bool ok = canvasSize > 0 && canvasSize <= MaxCanvasEdge &&
            (long)canvasSize * canvasSize <= MaxPixels && stripX >= 0 && stripY >= 0;
        return new FilmCanvasLayout(canvasSize, canvasSize, stripX, stripY, metrics.StripW, metrics.StripH,
                                    stripX + metrics.PhotoX, stripY + metrics.PhotoY,
                                    photoW, photoH, gap, ok, metrics);
    }
}
