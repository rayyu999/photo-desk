using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PhotoDesk;

internal sealed record ContactSheetOptions(
    string Title = "",
    string Subtitle = "",
    string FilmStock = "auto",
    string FilmFallback = "kodak-portra-400",
    string Paper = "black",
    int Columns = 6,
    int Width = 3840,
    bool ShowHeader = true,
    bool ShowNumbers = true,
    int StartNumber = 1,
    bool Notch = false,
    string Format = "jpg",
    int? Quality = 95,
    string? Camera = null,
    string? Lens = null,
    string? Film = null,
    string? Roll = null)
{
    public void Validate()
    {
        if (Width is not (2400 or 3840 or 5400) ||
            Paper is not ("black" or "white") ||
            Columns is < 3 or > 6 ||
            Format is not ("jpg" or "png") ||
            Quality is < 60 or > 100 ||
            StartNumber is < 0 or > 99 ||
            (FilmStock != "auto" && FilmCatalog.FindById(FilmStock) == null) ||
            FilmCatalog.FindById(FilmFallback) == null)
        {
            throw new InvalidOperationException("无效的全览图设置，请重新选择");
        }
    }
}

internal readonly record struct ContactSheetLayout(
    int OutW,
    int OutH,
    double OuterPadX,
    double ContentW,
    double TopPad,
    double HeaderH,
    double FooterH,
    int Cols,
    int NumRows,
    double Unit,
    double GateUnitsW,
    double GateUnitsH,
    double GapUnits,
    double EndUnits,
    double RebateUnits,
    double StripH,
    double StripGap,
    double GateW,
    double GateH
);

internal static class ContactSheet
{
    public const int MaxHeight = 16000;
    public const long MaxPixels = 150_000_000;

    public static FilmStock ResolveStock(IReadOnlyList<Photo> photos, ContactSheetOptions options)
    {
        var fallback = FilmCatalog.FindById(options.FilmFallback) ?? FilmCatalog.FindById(FilmCatalog.DefaultFallbackId)!;
        if (!string.Equals(options.FilmStock, "auto", StringComparison.Ordinal))
            return FilmCatalog.FindById(options.FilmStock) ?? fallback;

        var filmCounts = new Dictionary<string, (string Raw, int Count)>(StringComparer.OrdinalIgnoreCase);
        int mediumCount = 0, camTotal = 0;
        var aspects = new List<double>();
        foreach (var p in photos)
        {
            var effFilm = p.FilmOverride != null ? (p.FilmOverride.Length == 0 ? null : p.FilmOverride) : p.Info.Film;
            if (PhotoMetadata.CleanMeta(effFilm) is { } f)
            {
                filmCounts[f] = filmCounts.TryGetValue(f, out var cur) ? (cur.Raw, cur.Count + 1) : (f, 1);
            }
            var effCam = p.CameraOverride != null ? (p.CameraOverride.Length == 0 ? null : p.CameraOverride) : p.Info.Camera;
            if (PhotoMetadata.CleanMeta(effCam) is { } c)
            {
                camTotal++;
                if (FilmCatalog.IsMediumFormatCamera(c)) mediumCount++;
            }
            if (p.Info.Width > 0 && p.Info.Height > 0)
            {
                aspects.Add(Math.Max(p.Info.Width, p.Info.Height) / (double)Math.Min(p.Info.Width, p.Info.Height));
            }
        }
        var chosen = PhotoMetadata.CleanMeta(options.Film)
            ?? filmCounts.Values.OrderByDescending(v => v.Count).Select(v => v.Raw).FirstOrDefault();
        if (chosen == null) return fallback;
        aspects.Sort();
        double medAspect = aspects.Count == 0 ? 1.5 : aspects[aspects.Count / 2];
        bool prefer120 = (camTotal > 0 && mediumCount * 2 >= camTotal) || medAspect < 1.12;
        return FilmCatalog.FindStock(chosen, prefer120) ?? FilmCatalog.BuildCustomStock(chosen, prefer120);
    }

    public static double MedianRatio120(IReadOnlyList<Photo> photos)
    {
        var ratios = new List<double>();
        foreach (var p in photos)
        {
            if (p.Info.Width > 0 && p.Info.Height > 0)
                ratios.Add(Math.Max(p.Info.Width, p.Info.Height) / (double)Math.Min(p.Info.Width, p.Info.Height));
        }
        if (ratios.Count == 0) return 1.0;
        ratios.Sort();
        double med = ratios[ratios.Count / 2];
        if (med < 1.12) return 1.0;
        if (med < 1.42) return 1.25;
        return 1.50;
    }

    public static ContactSheetLayout MeasureLayout(int photoCount, FilmStock stock, double ratio120,
                                                   ContactSheetOptions options)
    {
        int count = Math.Max(1, photoCount);
        int cols = stock.Format == "120"
            ? Math.Clamp(options.Columns, 3, 4)
            : Math.Clamp(options.Columns, 4, 6);
        double gateUnitsW, gateUnitsH, gapUnits, endUnits, rebateUnits, stripUnitsH;
        if (stock.Format == "135")
        {
            gateUnitsW = 36.0; gateUnitsH = 24.0; gapUnits = 2.0; endUnits = 2.0; rebateUnits = 5.50; stripUnitsH = 35.0;
        }
        else if (stock.Format == "120")
        {
            gateUnitsW = 56.0 * ratio120; gateUnitsH = 56.0; gapUnits = 4.0; endUnits = 4.0; rebateUnits = 3.50; stripUnitsH = 63.0;
        }
        else
        {
            gateUnitsW = 36.0; gateUnitsH = 24.0; gapUnits = 2.4; endUnits = 2.4; rebateUnits = 3.20; stripUnitsH = 30.4;
        }
        double fullStripUnitsW = cols * gateUnitsW + Math.Max(0, cols - 1) * gapUnits + 2.0 * endUnits;
        int numRows = (count + cols - 1) / cols;

        ContactSheetLayout Build(int canvasW)
        {
            double cw = canvasW;
            double outerPadX = Math.Max(24.0, Math.Round(cw * 0.044, MidpointRounding.AwayFromZero));
            double contentW = cw - 2.0 * outerPadX;
            double unit = contentW / fullStripUnitsW;
            double stripH = Math.Max(20.0, Math.Round(stripUnitsH * unit, MidpointRounding.AwayFromZero));
            double stripGap = Math.Max(8.0, Math.Round(stripH * 0.22, MidpointRounding.AwayFromZero));
            double topPad = Math.Max(24.0, Math.Round(cw * 0.038, MidpointRounding.AwayFromZero));
            double headerH = options.ShowHeader ? Math.Max(48.0, Math.Round(cw * 0.064, MidpointRounding.AwayFromZero)) : 0.0;
            double footerH = Math.Max(32.0, Math.Round(cw * 0.038, MidpointRounding.AwayFromZero));
            double stripsTotalH = numRows * stripH + Math.Max(0, numRows - 1) * stripGap;
            int outH = (int)Math.Round(topPad + headerH + stripsTotalH + footerH, MidpointRounding.AwayFromZero);
            return new ContactSheetLayout(canvasW, outH, outerPadX, contentW, topPad, headerH, footerH,
                cols, numRows, unit, gateUnitsW, gateUnitsH, gapUnits, endUnits, rebateUnits,
                stripH, stripGap, gateUnitsW * unit, gateUnitsH * unit);
        }

        var initial = Build(options.Width);
        long pixels = (long)initial.OutW * initial.OutH;
        if (initial.OutH <= MaxHeight && pixels <= MaxPixels) return initial;
        double scale = Math.Min((double)MaxHeight / initial.OutH, Math.Sqrt((double)MaxPixels / pixels)) * 0.99;
        int clampedW = Math.Max(800, (int)Math.Floor(initial.OutW * scale));
        return Build(clampedW);
    }

    static string SanitizeFileStem(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = raw.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray();
        var cleaned = new string(chars).Trim(' ', '.');
        if (cleaned.Length > 200) cleaned = cleaned[..(char.IsHighSurrogate(cleaned[199]) ? 199 : 200)];
        return string.IsNullOrWhiteSpace(cleaned) ? "胶片全览" : cleaned;
    }

    static Typeface SansTypeface(bool bold) => new(
        new FontFamily("Microsoft YaHei UI, Segoe UI, Arial"),
        FontStyles.Normal,
        bold ? FontWeights.SemiBold : FontWeights.Normal,
        FontStretches.Normal);

    public static string Write(IReadOnlyList<Photo> photos, string directory, ContactSheetOptions options,
                               Action<int, int> progress, CancellationToken cancel)
    {
        options.Validate();
        if (photos.Count == 0) throw new InvalidOperationException("请至少选择一张照片");
        cancel.ThrowIfCancellationRequested();

        var stock = ResolveStock(photos, options);
        double ratio120 = stock.Format == "120" ? MedianRatio120(photos) : 1.0;
        var layout = MeasureLayout(photos.Count, stock, ratio120, options);
        int decodeEdge = Math.Max(320, (int)Math.Round(Math.Max(layout.GateW, layout.GateH) * 1.45, MidpointRounding.AwayFromZero));

        var tiles = new BitmapSource[photos.Count];
        for (int i = 0; i < photos.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var photo = photos[i];
            if (photo.Trashed || photo.Offline)
                throw new IOException($"照片「{Path.GetFileName(photo.Path)}」已离线或已移入回收站");
            var bmp = Imaging.Load(photo, decodeEdge, fit: false);
            if (bmp.CanFreeze) bmp.Freeze();
            tiles[i] = bmp;
            progress(i + 1, photos.Count);
        }
        cancel.ThrowIfCancellationRequested();

        BitmapSource? rendered = null;
        Exception? failure = null;
        void RunSta()
        {
            try { rendered = RenderOnSta(tiles, layout, stock, options); }
            catch (Exception ex) { failure = ex; }
        }
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) RunSta();
        else
        {
            var thread = new Thread(RunSta) { IsBackground = true, Name = "PhotoDesk-ContactSheet" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
        }
        if (failure != null) throw new IOException(failure.Message, failure);
        if (rendered == null) throw new IOException("无法生成胶片全览图");

        cancel.ThrowIfCancellationRequested();
        BitmapEncoder encoder = options.Format == "jpg"
            ? new JpegBitmapEncoder { QualityLevel = options.Quality ?? 95 }
            : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rendered));
        var scratch = Path.Combine(directory, ".photodesk-sheet-" + Guid.NewGuid().ToString("N") + ".tmp");
        FileStream stream;
        try
        {
            LocalFile.CheckPath(directory);
            stream = new FileStream(scratch, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FrameDirectoryException(ex);
        }
        try
        {
            using (stream)
            {
                if (options.Format == "jpg")
                {
                    using var mem = new MemoryStream();
                    encoder.Save(mem);
                    var bytes = PhotoMetadata.InjectFrameExif(
                        mem.ToArray(), options.Camera, options.Lens, null, false, null,
                        options.Film ?? stock.Name, 0, null, options.Roll ?? PhotoMetadata.CleanMeta(options.Title));
                    stream.Write(bytes, 0, bytes.Length);
                }
                else
                {
                    encoder.Save(stream);
                }
            }
            string stem = SanitizeFileStem(PhotoMetadata.CleanMeta(options.Title) ?? stock.Name);
            for (int n = 1; ; n++)
            {
                cancel.ThrowIfCancellationRequested();
                var suffix = n == 1 ? "" : $" ({n})";
                var target = Path.Combine(directory, $"{stem}-全览图{suffix}.{options.Format}");
                try { File.Move(scratch, target, overwrite: false); return target; }
                catch (IOException) when (File.Exists(target) && n < 10000) { }
            }
        }
        catch
        {
            try { File.Delete(scratch); } catch { }
            throw;
        }
    }

    static BitmapSource RenderOnSta(BitmapSource[] tiles, ContactSheetLayout layout, FilmStock stock,
                                    ContactSheetOptions options)
    {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        TextOptions.SetTextRenderingMode(visual, TextRenderingMode.Grayscale);
        TextOptions.SetTextFormattingMode(visual, TextFormattingMode.Ideal);

        bool isBlackPaper = !string.Equals(options.Paper, "white", StringComparison.Ordinal);
        var paperBrush = new SolidColorBrush(isBlackPaper ? Color.FromRgb(17, 18, 20) : Color.FromRgb(247, 247, 245)); paperBrush.Freeze();
        var titleBrush = new SolidColorBrush(isBlackPaper ? Color.FromRgb(240, 242, 245) : Color.FromRgb(21, 22, 24)); titleBrush.Freeze();
        var subBrush = new SolidColorBrush(isBlackPaper ? Color.FromRgb(154, 160, 170) : Color.FromRgb(104, 109, 118)); subBrush.Freeze();
        var ruleBrush = new SolidColorBrush(isBlackPaper ? Color.FromArgb(33, 255, 255, 255) : Color.FromArgb(31, 0, 0, 0)); ruleBrush.Freeze();
        var footBrush = new SolidColorBrush(isBlackPaper ? Color.FromRgb(108, 114, 125) : Color.FromRgb(136, 141, 150)); footBrush.Freeze();

        var baseColor = FilmBorder.Rgb(stock.BaseRgb);
        var inkColor = FilmBorder.Rgb(stock.InkRgb);
        var baseBrush = new SolidColorBrush(baseColor); baseBrush.Freeze();
        var inkBrush = new SolidColorBrush(inkColor); inkBrush.Freeze();
        Brush? glowBrush = null;
        if (stock.Glow)
        {
            var gb = new SolidColorBrush(Color.FromArgb(62, inkColor.R, inkColor.G, inkColor.B)); gb.Freeze();
            glowBrush = gb;
        }

        var holeFill = new SolidColorBrush(isBlackPaper ? Color.FromRgb(25, 26, 29) : Color.FromRgb(247, 247, 245)); holeFill.Freeze();
        var holeStrokeBrush = new SolidColorBrush(isBlackPaper ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(38, 0, 0, 0)); holeStrokeBrush.Freeze();
        var holePen = new Pen(holeStrokeBrush, Math.Max(0.75, 0.10 * layout.Unit)); holePen.Freeze();
        var stripEdgeBrush = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)); stripEdgeBrush.Freeze();
        var stripEdgePen = new Pen(stripEdgeBrush, Math.Max(1.0, layout.OutW * 0.0004)); stripEdgePen.Freeze();
        var gateStrokeBrush = new SolidColorBrush(Color.FromArgb(128, 0, 0, 0)); gateStrokeBrush.Freeze();
        var gatePen = new Pen(gateStrokeBrush, Math.Max(1.0, layout.Unit * 0.16)); gatePen.Freeze();
        var darkNumBrush = new SolidColorBrush(Color.FromRgb(148, 153, 163)); darkNumBrush.Freeze();

        double cw = layout.OutW;
        double unit = layout.Unit;
        double gateRadius = Math.Max(1.0, unit * (stock.Format == "135" ? 0.26 : stock.Format == "120" ? 0.36 : 0.22));
        bool isKodak = stock.Family is "kodak" or "cine";
        var brandTf = FilmBorder.BrandTypeface(stock.Family);
        var titleTf = SansTypeface(true);
        var subTf = SansTypeface(false);
        var badgeTf = FilmBorder.BrandTypeface("kodak");
        double gateAspect = layout.GateW / layout.GateH;

        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(paperBrush, null, new Rect(0, 0, layout.OutW, layout.OutH));

            if (options.ShowHeader)
            {
                string titleText = PhotoMetadata.CleanMeta(options.Title) ?? stock.Name;
                string badgeText = $"{tiles.Length} EXP · {(stock.Format == "darkroom" ? "CONTACT" : stock.Format)}";
                double titleBase = layout.TopPad + cw * 0.018;
                FilmBorder.DrawText(dc, titleText, layout.OuterPadX, titleBase, titleTf, Math.Max(18, cw * 0.020), titleBrush, null, 0, FilmBorder.Align.Left);
                FilmBorder.DrawText(dc, badgeText, cw - layout.OuterPadX, titleBase, badgeTf, Math.Max(14, cw * 0.0155), subBrush, null, 0, FilmBorder.Align.Right);
                if (PhotoMetadata.CleanMeta(options.Subtitle) is { } sub)
                {
                    FilmBorder.DrawText(dc, sub, layout.OuterPadX, titleBase + cw * 0.022, subTf, Math.Max(12, cw * 0.0112), subBrush, null, 0, FilmBorder.Align.Left);
                }
                double ruleY = layout.TopPad + layout.HeaderH - Math.Max(8, cw * 0.014);
                dc.DrawRectangle(ruleBrush, null, new Rect(layout.OuterPadX, ruleY, layout.ContentW, Math.Max(1, cw * 0.0005)));
            }

            for (int row = 0; row < layout.NumRows; row++)
            {
                int startIdx = row * layout.Cols;
                int k = Math.Min(layout.Cols, tiles.Length - startIdx);
                double stripY = layout.TopPad + layout.HeaderH + row * (layout.StripH + layout.StripGap);
                double stripUnitsW = k * layout.GateUnitsW + Math.Max(0, k - 1) * layout.GapUnits + 2.0 * layout.EndUnits;
                double stripW = k == layout.Cols ? layout.ContentW : Math.Round(stripUnitsW * unit, MidpointRounding.AwayFromZero);
                double stripX = layout.OuterPadX;
                var stripRect = new Rect(stripX, stripY, stripW, layout.StripH);

                if (!isBlackPaper)
                {
                    double blur = Math.Max(4.0, cw * 0.0055);
                    double dy = Math.Max(1.5, cw * 0.0018);
                    for (int pass = 3; pass >= 1; pass--)
                    {
                        double spread = blur * pass / 3.0;
                        byte alpha = (byte)(12 + (4 - pass) * 7);
                        var sb = new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0)); sb.Freeze();
                        dc.DrawRoundedRectangle(sb, null,
                            new Rect(stripX - spread * 0.35, stripY + dy - spread * 0.2,
                                     stripW + spread * 0.7, layout.StripH + spread * 0.75),
                            spread * 0.4, spread * 0.4);
                    }
                }
                dc.DrawRectangle(baseBrush, isBlackPaper ? stripEdgePen : null, stripRect);

                if (stock.Format == "135")
                {
                    double pitch = 4.75 * unit, hw = 1.98 * unit, hh = 2.79 * unit, hr = 0.51 * unit;
                    int holeCount = k * 8;
                    double firstX = stripX + (stripW - holeCount * pitch) / 2.0 + (pitch - hw) / 2.0;
                    double topY = stripY + 2.01 * unit;
                    double botY = stripY + layout.StripH - 2.01 * unit - hh;
                    for (int h = 0; h < holeCount; h++)
                    {
                        double hx = firstX + h * pitch;
                        dc.DrawRoundedRectangle(holeFill, holePen, new Rect(hx, topY, hw, hh), hr, hr);
                        dc.DrawRoundedRectangle(holeFill, holePen, new Rect(hx, botY, hw, hh), hr, hr);
                    }
                }

                for (int j = 0; j < k; j++)
                {
                    int idx = startIdx + j;
                    int frameNumber = options.StartNumber + idx;
                    var img = tiles[idx];
                    double cellLeft = stripX + (layout.EndUnits + j * (layout.GateUnitsW + layout.GapUnits)) * unit;
                    var gateRect = new Rect(cellLeft, stripY + layout.RebateUnits * unit, layout.GateW, layout.GateH);
                    var gateClip = new RectangleGeometry(gateRect, gateRadius, gateRadius); gateClip.Freeze();

                    double imgW = img.PixelWidth, imgH = img.PixelHeight;
                    bool rotateCCW = gateAspect > 1.08 && imgH > imgW * 1.08;
                    double effW = rotateCCW ? imgH : imgW;
                    double effH = rotateCCW ? imgW : imgH;
                    double scale = Math.Max(gateRect.Width / Math.Max(1.0, effW), gateRect.Height / Math.Max(1.0, effH));
                    double drawW = imgW * scale, drawH = imgH * scale;

                    dc.PushClip(gateClip);
                    dc.PushTransform(new TranslateTransform(gateRect.X + gateRect.Width / 2.0, gateRect.Y + gateRect.Height / 2.0));
                    if (rotateCCW) dc.PushTransform(new RotateTransform(-90));
                    dc.DrawImage(img, new Rect(-drawW / 2.0, -drawH / 2.0, drawW, drawH));
                    if (rotateCCW) dc.Pop();
                    dc.Pop();
                    dc.Pop();
                    dc.DrawRoundedRectangle(null, gatePen, gateRect, gateRadius, gateRadius);

                    if (stock.Format == "135")
                    {
                        double fs = (isKodak ? 1.32 : (stock.Family == "fuji" ? 1.04 : 1.02)) * unit;
                        double topBase = stripY + 1.50 * unit;
                        double botBase = stripY + layout.StripH - 0.72 * unit;
                        double padX = 1.0 * unit;
                        double glowR = stock.Glow ? Math.Max(1.0, 0.26 * unit) : 0;
                        string numStr = Math.Max(0, frameNumber).ToString(CultureInfo.InvariantCulture);

                        if (stock.Family == "cine")
                        {
                            FilmBorder.DrawText(dc, stock.TopBrand, cellLeft + padX, topBase, brandTf, fs, inkBrush, glowBrush, glowR, FilmBorder.Align.Left);
                            if (options.ShowNumbers)
                            {
                                string feet = (420 + frameNumber / 2).ToString("D4", CultureInfo.InvariantCulture);
                                string fr = ((frameNumber * 8) % 16).ToString("D2", CultureInfo.InvariantCulture);
                                string kk = (string.IsNullOrEmpty(stock.Keykode) ? "KJ 5219" : stock.Keykode) + " " + feet + "+" + fr;
                                FilmBorder.DrawText(dc, kk, cellLeft + layout.GateW - padX, topBase, brandTf, fs, inkBrush, glowBrush, glowR, FilmBorder.Align.Right);
                            }
                        }
                        else
                        {
                            FilmBorder.DrawText(dc, stock.TopBrand, cellLeft + layout.GateW * 0.50, topBase, brandTf, fs, inkBrush, glowBrush, glowR, FilmBorder.Align.Center);
                            if (options.ShowNumbers)
                            {
                                double x1 = cellLeft + layout.GateW * 0.16, x2 = cellLeft + layout.GateW * 0.84;
                                FilmBorder.DrawText(dc, numStr, x1, topBase, brandTf, fs, inkBrush, glowBrush, glowR, FilmBorder.Align.Center);
                                FilmBorder.DrawText(dc, numStr + "A", x2, topBase, brandTf, fs, inkBrush, glowBrush, glowR, FilmBorder.Align.Center);
                                double triS = 0.68 * unit, triY = stripY + 1.14 * unit;
                                if (stock.Tri is "kodak" or "ilford") FilmBorder.DrawTriangle(dc, x1 - 1.95 * unit, triY, triS, inkBrush);
                                if (stock.Tri is "kodak" or "fuji") FilmBorder.DrawTriangle(dc, x2 - 2.25 * unit, triY, triS, inkBrush);
                            }
                        }

                        FilmBorder.DrawText(dc, stock.BotBrand, cellLeft + padX, botBase, brandTf, fs * 0.94, inkBrush, glowBrush, glowR, FilmBorder.Align.Left);
                        double dxStart = string.IsNullOrEmpty(stock.BotCode) ? cellLeft + layout.GateW * 0.66 : cellLeft + layout.GateW * 0.50;
                        FilmBorder.DrawDxBarcode(dc, stock.DxType, dxStart, stripY + layout.StripH - 1.58 * unit, unit, inkColor);
                        if (!string.IsNullOrEmpty(stock.BotCode))
                            FilmBorder.DrawText(dc, stock.BotCode, cellLeft + layout.GateW - padX, botBase, brandTf, fs * 0.94, inkBrush, glowBrush, glowR, FilmBorder.Align.Right);
                    }
                    else if (stock.Format == "120")
                    {
                        double fs = (isKodak ? 2.15 : (stock.Family == "fuji" ? 1.65 : 1.62)) * unit;
                        double padX = 1.6 * unit;
                        double topBase = stripY + 2.55 * unit;
                        double botBase = stripY + layout.StripH - 1.05 * unit;
                        double glowR = stock.Glow ? Math.Max(1.0, 0.34 * unit) : 0;
                        double cellRight = cellLeft + layout.GateW;

                        FilmBorder.DrawText(dc, stock.TopBrand, cellLeft + padX, topBase, brandTf, fs, inkBrush, glowBrush, glowR, FilmBorder.Align.Left);
                        double cy = stripY + 1.88 * unit;
                        switch (stock.TopMark)
                        {
                            case "kodakTri":
                                foreach (double dx in new[] { 11.2, 8.4, 5.6 }) FilmBorder.DrawTriangle(dc, cellRight - dx * unit, cy, 1.35 * unit, inkBrush);
                                break;
                            case "kodakTri2":
                                foreach (double dx in new[] { 8.4, 5.6 }) FilmBorder.DrawTriangle(dc, cellRight - dx * unit, cy, 1.35 * unit, inkBrush);
                                break;
                            case "kodakDot":
                                foreach (double dx in new[] { 7.2, 4.7 }) dc.DrawEllipse(inkBrush, null, new Point(cellRight - dx * unit, cy), 0.62 * unit, 0.62 * unit);
                                break;
                            case "ilfordDots":
                                foreach (double dx in new[] { 11.4, 7.6, 3.8 }) dc.DrawEllipse(inkBrush, null, new Point(cellRight - dx * unit, cy), 0.34 * unit, 0.34 * unit);
                                break;
                            case "fujiArrow":
                                FilmBorder.DrawTriangle(dc, cellRight - (options.ShowNumbers ? 9.4 : 4.4) * unit, cy, 1.35 * unit, inkBrush);
                                if (options.ShowNumbers)
                                    FilmBorder.DrawText(dc, Math.Max(0, frameNumber).ToString("D2", CultureInfo.InvariantCulture),
                                        cellRight - padX, topBase, brandTf, fs, inkBrush, glowBrush, glowR, FilmBorder.Align.Right);
                                break;
                        }
                        if (stock.ShowNum120 && options.ShowNumbers)
                        {
                            string numLabel = stock.Family == "fuji"
                                ? Math.Max(0, frameNumber).ToString("D2", CultureInfo.InvariantCulture)
                                : Math.Max(0, frameNumber).ToString(CultureInfo.InvariantCulture);
                            FilmBorder.DrawText(dc, numLabel, cellLeft + padX, botBase + 0.12 * unit, brandTf,
                                (isKodak ? 2.55 : 2.05) * unit, inkBrush, glowBrush, glowR, FilmBorder.Align.Left);
                            FilmBorder.DrawText(dc, stock.BotBrand, cellRight - padX, botBase, brandTf, fs * 0.96, inkBrush, glowBrush, glowR, FilmBorder.Align.Right);
                        }
                        else
                        {
                            FilmBorder.DrawText(dc, stock.BotBrand, cellLeft + layout.GateW / 2.0, botBase, brandTf, fs * 0.96, inkBrush, glowBrush, glowR, FilmBorder.Align.Center);
                        }
                        if (options.Notch)
                        {
                            double gx = gateRect.X - 0.05 * unit;
                            foreach (double frac in new[] { 0.22, 0.26 })
                            {
                                double ny = gateRect.Y + gateRect.Height * frac;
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
                    else if (options.ShowNumbers)
                    {
                        FilmBorder.DrawText(dc, Math.Max(0, frameNumber).ToString("D2", CultureInfo.InvariantCulture),
                            cellLeft + layout.GateW / 2.0, stripY + layout.StripH - 0.95 * unit,
                            FilmBorder.BrandTypeface("ilford"), 1.35 * unit, darkNumBrush, null, 0, FilmBorder.Align.Center);
                    }
                }
            }

            double footBase = layout.OutH - layout.FooterH * 0.36;
            FilmBorder.DrawText(dc, "PHOTO DESK · CONTACT SHEET", layout.OuterPadX, footBase, subTf, Math.Max(10, cw * 0.0088), footBrush, null, 0, FilmBorder.Align.Left);
            FilmBorder.DrawText(dc, stock.Name, cw - layout.OuterPadX, footBase, subTf, Math.Max(10, cw * 0.0088), footBrush, null, 0, FilmBorder.Align.Right);
        }

        var rtb = new RenderTargetBitmap(layout.OutW, layout.OutH, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }
}
