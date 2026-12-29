using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PhotoDesk;

internal static class FilmBorder
{
    internal static Color Rgb(uint hex, byte alpha = 255) =>
        Color.FromArgb(alpha, (byte)((hex >> 16) & 0xFF), (byte)((hex >> 8) & 0xFF), (byte)(hex & 0xFF));

    internal static Typeface BrandTypeface(string family)
    {
        return family switch
        {
            "kodak" or "cine" => new Typeface(
                new FontFamily("Bahnschrift SemiCondensed, DIN Condensed, Arial Narrow, Segoe UI"),
                FontStyles.Normal, FontWeights.Bold, FontStretches.Condensed),
            "fuji" => new Typeface(
                new FontFamily("Bahnschrift, DIN Alternate, Segoe UI, Arial"),
                FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            _ => new Typeface(
                new FontFamily("Arial, Helvetica Neue, Segoe UI"),
                FontStyles.Normal, FontWeights.Bold, FontStretches.Normal)
        };
    }

    internal enum Align { Left, Center, Right }

    internal static void DrawText(DrawingContext dc, string text, double x, double baselineY,
                         Typeface typeface, double fontSize, Brush brush, Brush? glowBrush, double glowRadius, Align align)
    {
        if (string.IsNullOrEmpty(text)) return;
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                                   typeface, fontSize, brush, 1.0);
        double w = ft.WidthIncludingTrailingWhitespace;
        double drawX = align switch
        {
            Align.Left => x,
            Align.Center => x - w / 2.0,
            _ => x - w
        };
        double drawY = baselineY - ft.Baseline;
        if (glowBrush != null && glowRadius > 0)
        {
            var gft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                                        typeface, fontSize, glowBrush, 1.0);
            double d = Math.Max(0.6, glowRadius * 0.55);
            dc.DrawText(gft, new Point(drawX - d, drawY));
            dc.DrawText(gft, new Point(drawX + d, drawY));
            dc.DrawText(gft, new Point(drawX, drawY - d));
            dc.DrawText(gft, new Point(drawX, drawY + d));
        }
        dc.DrawText(ft, new Point(drawX, drawY));
    }

    internal static void DrawTriangle(DrawingContext dc, double x, double cy, double size, Brush brush)
    {
        var geo = new StreamGeometry();
        using (var gc = geo.Open())
        {
            gc.BeginFigure(new Point(x, cy - size * 0.52), true, true);
            gc.LineTo(new Point(x + size, cy), false, false);
            gc.LineTo(new Point(x, cy + size * 0.52), false, false);
        }
        geo.Freeze();
        dc.DrawGeometry(brush, null, geo);
    }

    internal static void DrawDxBarcode(DrawingContext dc, string type, double startX, double yTop,
                              double unit, Color inkColor)
    {
        if (type == "keykode")
        {
            double[] widths = [0.22, 0.48, 0.20, 0.22, 0.62, 0.24, 0.20, 0.44, 0.22, 0.56, 0.20, 0.34, 0.22, 0.50, 0.20, 0.28];
            var b = new SolidColorBrush(Color.FromArgb(224, inkColor.R, inkColor.G, inkColor.B));
            b.Freeze();
            double x = startX;
            foreach (double w in widths)
            {
                dc.DrawRectangle(b, null, new Rect(x, yTop, w * unit, 0.92 * unit));
                x += (w + 0.18) * unit;
            }
            return;
        }
        int count = type == "ilford" ? 12 : 14;
        double step = 0.66 * unit;
        int[] bits = type == "fuji"
            ? [1, 0, 1, 1, 0, 1, 0, 0, 1, 1, 0, 1, 0, 1]
            : [1, 1, 0, 1, 0, 1, 1, 0, 1, 0, 0, 1, 1, 0];
        var clockBrush = new SolidColorBrush(Color.FromArgb(209, inkColor.R, inkColor.G, inkColor.B));
        var dataBrush = new SolidColorBrush(Color.FromArgb(224, inkColor.R, inkColor.G, inkColor.B));
        clockBrush.Freeze();
        dataBrush.Freeze();
        for (int i = 0; i < count; i++)
        {
            double x = startX + i * step;
            dc.DrawRectangle(clockBrush, null, new Rect(x, yTop, 0.32 * unit, 0.30 * unit));
            if (bits[i % bits.Length] == 1)
            {
                bool joined = bits[(i + 1) % bits.Length] == 1 && i < count - 1;
                dc.DrawRectangle(dataBrush, null, new Rect(x, yTop + 0.44 * unit, (joined ? 0.64 : 0.38) * unit, 0.38 * unit));
            }
        }
    }

    public static BitmapSource Compose(Photo photo, FrameOptions options, int frameIndex, CancellationToken cancel)
    {
        var effFilm = photo.FilmOverride != null ? (photo.FilmOverride.Length == 0 ? null : photo.FilmOverride) : photo.Info.Film;
        var effCam = photo.CameraOverride != null ? (photo.CameraOverride.Length == 0 ? null : photo.CameraOverride) : photo.Info.Camera;
        var stock = FilmCatalog.ResolveStock(effFilm, effCam, photo.Info.Width, photo.Info.Height,
                                             options.FilmStock, options.FilmFallback);
        var layoutOpt = FilmCatalog.MeasureCanvas(photo.Info.Width, photo.Info.Height, stock,
                                                  options.Size, options.Margin, options.FilmMount);
        if (layoutOpt is not { Valid: true } layout)
            throw new IOException("原图画布过大，请减小边距或选择固定尺寸");

        int longest = Math.Max(photo.Info.Width, photo.Info.Height);
        int edge = Math.Min(longest, Math.Max(layout.PhotoW, layout.PhotoH));
        var source = options.Original ? Imaging.LoadOriginal(photo) : Imaging.Load(photo, edge, fit: false);
        if (source.CanFreeze) source.Freeze();
        cancel.ThrowIfCancellationRequested();

        // WPF DrawingVisual + RenderTargetBitmap require an STA thread.
        BitmapSource? rendered = null;
        Exception? failure = null;
        int frameNumber = options.FilmStart + frameIndex;

        void RunSta()
        {
            try { rendered = RenderOnSta(source, layout, stock, options, frameNumber); }
            catch (Exception ex) { failure = ex; }
        }

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            RunSta();
        }
        else
        {
            var thread = new Thread(RunSta) { IsBackground = true, Name = "PhotoDesk-FilmBorder" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
        }
        if (failure != null) throw new IOException(failure.Message, failure);
        return rendered ?? throw new IOException("无法生成胶片边框图片");
    }

    static BitmapSource RenderOnSta(BitmapSource source, FilmCanvasLayout layout, FilmStock stock,
                                    FrameOptions options, int frameNumber)
    {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        TextOptions.SetTextRenderingMode(visual, TextRenderingMode.Grayscale);
        TextOptions.SetTextFormattingMode(visual, TextFormattingMode.Ideal);

        bool mounted = !string.Equals(options.FilmMount, "raw", StringComparison.Ordinal);
        bool isBlackBg = string.Equals(options.Background, "black", StringComparison.Ordinal);
        bool showNumbers = !string.Equals(options.FilmNumbers, "hide", StringComparison.Ordinal);
        bool showNotch = options.FilmNotch && stock.Format == "120";

        var baseColor = Rgb(stock.BaseRgb);
        var inkColor = Rgb(stock.InkRgb);
        var baseBrush = new SolidColorBrush(baseColor); baseBrush.Freeze();
        var inkBrush = new SolidColorBrush(inkColor); inkBrush.Freeze();
        Brush? glowBrush = null;
        if (stock.Glow)
        {
            var gb = new SolidColorBrush(Color.FromArgb(62, inkColor.R, inkColor.G, inkColor.B));
            gb.Freeze();
            glowBrush = gb;
        }

        using (var dc = visual.RenderOpen())
        {
            if (mounted)
            {
                var bgBrush = new SolidColorBrush(isBlackBg ? Color.FromRgb(11, 11, 12) : Colors.White);
                bgBrush.Freeze();
                dc.DrawRectangle(bgBrush, null, new Rect(0, 0, layout.OutW, layout.OutH));
                if (!isBlackBg)
                {
                    // Soft multi-pass paper contact shadow under the film strip
                    double blur = Math.Max(4.0, layout.OutW * 0.008);
                    double dy = Math.Max(1.0, layout.OutW * 0.002);
                    for (int pass = 3; pass >= 1; pass--)
                    {
                        double spread = blur * pass / 3.0;
                        byte alpha = (byte)(14 + (4 - pass) * 8);
                        var sb = new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0)); sb.Freeze();
                        dc.DrawRoundedRectangle(sb, null,
                            new Rect(layout.StripX - spread * 0.4, layout.StripY + dy - spread * 0.25,
                                     layout.StripW + spread * 0.8, layout.StripH + spread * 0.85),
                            spread * 0.5, spread * 0.5);
                    }
                }
            }

            // Film strip base
            dc.DrawRectangle(baseBrush, null, new Rect(layout.StripX, layout.StripY, layout.StripW, layout.StripH));

            // Photo upright inside rounded film gate
            double unit = layout.Metrics.Unit;
            double gateRadius = Math.Max(1.0, unit * (stock.Format == "135" ? 0.26 : 0.36));
            var photoRect = new Rect(layout.PhotoX, layout.PhotoY, layout.PhotoW, layout.PhotoH);
            var gateClip = new RectangleGeometry(photoRect, gateRadius, gateRadius); gateClip.Freeze();
            dc.PushClip(gateClip);
            dc.DrawImage(source, photoRect);
            dc.Pop();

            var gatePenBrush = new SolidColorBrush(Color.FromArgb(122, 0, 0, 0)); gatePenBrush.Freeze();
            var gatePen = new Pen(gatePenBrush, Math.Max(1.0, unit * 0.16)); gatePen.Freeze();
            dc.DrawRoundedRectangle(null, gatePen, photoRect, gateRadius, gateRadius);

            if (stock.Format != "darkroom")
            {
                bool isKodak = stock.Family is "kodak" or "cine";
                var tf = BrandTypeface(stock.Family);

                if (stock.Format == "135")
                {
                    double sw, sh;
                    if (layout.Metrics.IsPortrait)
                    {
                        dc.PushTransform(new TranslateTransform(layout.StripX + layout.StripW, layout.StripY));
                        dc.PushTransform(new RotateTransform(90));
                        sw = layout.StripH;
                        sh = layout.StripW;
                    }
                    else
                    {
                        dc.PushTransform(new TranslateTransform(layout.StripX, layout.StripY));
                        sw = layout.StripW;
                        sh = layout.StripH;
                    }

                    // KS-1870 Sprocket holes (1.98 x 2.79 mm, pitch 4.75 mm, rx 0.51 mm)
                    double pitch = 4.75 * unit, hw = 1.98 * unit, hh = 2.79 * unit, hr = 0.51 * unit;
                    int holeCount = Math.Max(4, (int)Math.Round(sw / pitch, MidpointRounding.AwayFromZero));
                    double startX = (sw - holeCount * pitch) / 2.0 + (pitch - hw) / 2.0;
                    double topY = 2.01 * unit;
                    double botY = sh - 2.01 * unit - hh;

                    var holeFill = new SolidColorBrush(!mounted ? Color.FromRgb(230, 230, 227)
                        : (isBlackBg ? Color.FromRgb(29, 29, 32) : Colors.White));
                    holeFill.Freeze();
                    var holeStrokeBrush = new SolidColorBrush(!mounted ? Color.FromArgb(56, 0, 0, 0)
                        : (isBlackBg ? Color.FromArgb(23, 255, 255, 255) : Color.FromArgb(41, 0, 0, 0)));
                    holeStrokeBrush.Freeze();
                    var holePen = new Pen(holeStrokeBrush, Math.Max(0.75, 0.10 * unit)); holePen.Freeze();

                    for (int i = 0; i < holeCount; i++)
                    {
                        double hx = startX + i * pitch;
                        dc.DrawRoundedRectangle(holeFill, holePen, new Rect(hx, topY, hw, hh), hr, hr);
                        dc.DrawRoundedRectangle(holeFill, holePen, new Rect(hx, botY, hw, hh), hr, hr);
                    }

                    // Edge markings
                    double fs = (isKodak ? 1.32 : (stock.Family == "fuji" ? 1.04 : 1.02)) * unit;
                    double topBase = 1.50 * unit;
                    double botBase = sh - 0.72 * unit;
                    double padX = 1.8 * unit;
                    double glowR = stock.Glow ? Math.Max(1.0, 0.26 * unit) : 0;
                    string numStr = Math.Max(0, frameNumber).ToString(CultureInfo.InvariantCulture);

                    if (stock.Family == "cine")
                    {
                        DrawText(dc, stock.TopBrand, padX, topBase, tf, fs, inkBrush, glowBrush, glowR, Align.Left);
                        if (showNumbers)
                        {
                            string feet = (420 + frameNumber / 2).ToString("D4", CultureInfo.InvariantCulture);
                            string fr = ((frameNumber * 8) % 16).ToString("D2", CultureInfo.InvariantCulture);
                            string kk = (string.IsNullOrEmpty(stock.Keykode) ? "KJ 5219" : stock.Keykode) + " " + feet + "+" + fr;
                            DrawText(dc, kk, sw - padX, topBase, tf, fs, inkBrush, glowBrush, glowR, Align.Right);
                        }
                    }
                    else
                    {
                        DrawText(dc, stock.TopBrand, sw / 2.0, topBase, tf, fs, inkBrush, glowBrush, glowR, Align.Center);
                        if (showNumbers)
                        {
                            double x1 = sw * 0.25, x2 = sw * 0.75;
                            DrawText(dc, numStr, x1, topBase, tf, fs, inkBrush, glowBrush, glowR, Align.Center);
                            DrawText(dc, numStr + "A", x2, topBase, tf, fs, inkBrush, glowBrush, glowR, Align.Center);
                            double triS = 0.68 * unit, triY = 1.14 * unit;
                            if (stock.Tri is "kodak" or "ilford") DrawTriangle(dc, x1 - 1.95 * unit, triY, triS, inkBrush);
                            if (stock.Tri is "kodak" or "fuji") DrawTriangle(dc, x2 - 2.25 * unit, triY, triS, inkBrush);
                        }
                    }

                    DrawText(dc, stock.BotBrand, padX, botBase, tf, fs * 0.94, inkBrush, glowBrush, glowR, Align.Left);
                    double dxStart = string.IsNullOrEmpty(stock.BotCode) ? sw * 0.70 : sw * 0.54;
                    DrawDxBarcode(dc, stock.DxType, dxStart, sh - 1.58 * unit, unit, inkColor);
                    if (!string.IsNullOrEmpty(stock.BotCode))
                        DrawText(dc, stock.BotCode, sw - padX, botBase, tf, fs * 0.94, inkBrush, glowBrush, glowR, Align.Right);

                    dc.Pop();
                    if (layout.Metrics.IsPortrait) dc.Pop();
                }
                else if (stock.Format == "120")
                {
                    dc.PushTransform(new TranslateTransform(layout.StripX, layout.StripY));
                    double sw = layout.StripW, sh = layout.StripH;
                    double fs = (isKodak ? 2.15 : (stock.Family == "fuji" ? 1.65 : 1.62)) * unit;
                    double padX = 3.2 * unit;
                    double topBase = 2.55 * unit;
                    double botBase = sh - 1.05 * unit;
                    double glowR = stock.Glow ? Math.Max(1.0, 0.34 * unit) : 0;

                    DrawText(dc, stock.TopBrand, padX, topBase, tf, fs, inkBrush, glowBrush, glowR, Align.Left);

                    double cy = 1.88 * unit;
                    switch (stock.TopMark)
                    {
                        case "kodakTri":
                            foreach (double dx in new[] { 12.7, 9.9, 7.1 })
                                DrawTriangle(dc, sw - dx * unit, cy, 1.35 * unit, inkBrush);
                            break;
                        case "kodakTri2":
                            foreach (double dx in new[] { 9.9, 7.1 })
                                DrawTriangle(dc, sw - dx * unit, cy, 1.35 * unit, inkBrush);
                            break;
                        case "kodakDot":
                            foreach (double dx in new[] { 8.8, 6.3 })
                                dc.DrawEllipse(inkBrush, null, new Point(sw - dx * unit, cy), 0.62 * unit, 0.62 * unit);
                            break;
                        case "ilfordDots":
                            foreach (double dx in new[] { 13.0, 9.2, 5.4 })
                                dc.DrawEllipse(inkBrush, null, new Point(sw - dx * unit, cy), 0.34 * unit, 0.34 * unit);
                            break;
                        case "fujiArrow":
                            DrawTriangle(dc, sw - (showNumbers ? 10.8 : 5.8) * unit, cy, 1.35 * unit, inkBrush);
                            if (showNumbers)
                                DrawText(dc, Math.Max(0, frameNumber).ToString("D2", CultureInfo.InvariantCulture),
                                         sw - padX, topBase, tf, fs, inkBrush, glowBrush, glowR, Align.Right);
                            break;
                    }

                    if (stock.ShowNum120 && showNumbers)
                    {
                        string numLabel = stock.Family == "fuji"
                            ? Math.Max(0, frameNumber).ToString("D2", CultureInfo.InvariantCulture)
                            : Math.Max(0, frameNumber).ToString(CultureInfo.InvariantCulture);
                        DrawText(dc, numLabel, padX, botBase + 0.12 * unit, tf, (isKodak ? 2.55 : 2.05) * unit,
                                 inkBrush, glowBrush, glowR, Align.Left);
                        DrawText(dc, stock.BotBrand, sw - padX, botBase, tf, fs * 0.96, inkBrush, glowBrush, glowR, Align.Right);
                    }
                    else
                    {
                        DrawText(dc, stock.BotBrand, sw / 2.0, botBase, tf, fs * 0.96, inkBrush, glowBrush, glowR, Align.Center);
                    }
                    dc.Pop();

                    if (showNotch)
                    {
                        double gx = layout.PhotoX - 0.05 * unit;
                        foreach (double frac in new[] { 0.22, 0.26 })
                        {
                            double ny = layout.PhotoY + layout.PhotoH * frac;
                            var geo = new StreamGeometry();
                            using (var gc = geo.Open())
                            {
                                gc.BeginFigure(new Point(gx, ny - 0.65 * unit), true, true);
                                gc.LineTo(new Point(gx + 0.82 * unit, ny), false, false);
                                gc.LineTo(new Point(gx, ny + 0.65 * unit), false, false);
                            }
                            geo.Freeze();
                            dc.DrawGeometry(baseBrush, null, geo);
                        }
                    }
                }
            }
        }

        var rtb = new RenderTargetBitmap(layout.OutW, layout.OutH, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }
}
