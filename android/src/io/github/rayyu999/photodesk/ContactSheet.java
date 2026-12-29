package io.github.rayyu999.photodesk;

import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RectF;
import android.graphics.Typeface;

import org.json.JSONObject;

import java.io.BufferedOutputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.OutputStream;
import java.util.ArrayList;
import java.util.Collections;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;

/**
 * Full-roll darkroom contact sheet compositor matching design/rolls.js,
 * macOS ContactSheet.swift, and Windows ContactSheet.cs.
 * Decodes and recycles one photo tile at a time to keep Android RAM usage low.
 */
final class ContactSheet {
    private ContactSheet() {}

    static final int MAX_HEIGHT = 12000;
    static final long MAX_PIXELS = 48_000_000L;

    interface SourceLoader {
        Bitmap decodeTile(int index, int maxEdge) throws Exception;
        boolean cancelled();
        void progress(int current, int total);
    }

    static final class EntryMeta {
        final int width;
        final int height;
        final String camera;
        final String film;

        EntryMeta(int width, int height, String camera, String film) {
            this.width = width;
            this.height = height;
            this.camera = camera;
            this.film = film;
        }
    }

    static final class Layout {
        final int outW, outH, cols, numRows;
        final float outerPadX, contentW, topPad, headerH, footerH;
        final float unit, gateUnitsW, gateUnitsH, gapUnits, endUnits, rebateUnits;
        final float stripH, stripGap, gateW, gateH;

        Layout(int outW, int outH, float outerPadX, float contentW, float topPad, float headerH, float footerH,
               int cols, int numRows, float unit, float gateUnitsW, float gateUnitsH, float gapUnits,
               float endUnits, float rebateUnits, float stripH, float stripGap, float gateW, float gateH) {
            this.outW = outW;
            this.outH = outH;
            this.outerPadX = outerPadX;
            this.contentW = contentW;
            this.topPad = topPad;
            this.headerH = headerH;
            this.footerH = footerH;
            this.cols = cols;
            this.numRows = numRows;
            this.unit = unit;
            this.gateUnitsW = gateUnitsW;
            this.gateUnitsH = gateUnitsH;
            this.gapUnits = gapUnits;
            this.endUnits = endUnits;
            this.rebateUnits = rebateUnits;
            this.stripH = stripH;
            this.stripGap = stripGap;
            this.gateW = gateW;
            this.gateH = gateH;
        }
    }

    static FilmCatalog.Stock resolveStock(List<EntryMeta> entries, JSONObject options) {
        String filmStock = optText(options, "filmStock", "auto");
        String filmFallback = optText(options, "filmFallback", FilmCatalog.DEFAULT_FALLBACK_ID);
        FilmCatalog.Stock fallback = FilmCatalog.findById(filmFallback);
        if (fallback == null) fallback = FilmCatalog.findById(FilmCatalog.DEFAULT_FALLBACK_ID);
        if (!"auto".equals(filmStock)) {
            FilmCatalog.Stock direct = FilmCatalog.findById(filmStock);
            return direct != null ? direct : fallback;
        }
        Map<String, String> filmRaw = new HashMap<>();
        Map<String, Integer> filmCounts = new HashMap<>();
        int mediumCount = 0, camTotal = 0;
        List<Double> aspects = new ArrayList<>();
        for (EntryMeta e : entries) {
            String f = PhotoMetadata.cleanMeta(e.film);
            if (f != null) {
                String k = f.toUpperCase(Locale.ROOT);
                filmRaw.putIfAbsent(k, f);
                filmCounts.put(k, filmCounts.getOrDefault(k, 0) + 1);
            }
            String c = PhotoMetadata.cleanMeta(e.camera);
            if (c != null) {
                camTotal++;
                if (FilmCatalog.isMediumFormatCamera(c)) mediumCount++;
            }
            if (e.width > 0 && e.height > 0) {
                aspects.add(Math.max(e.width, e.height) / (double) Math.min(e.width, e.height));
            }
        }
        String chosen = PhotoMetadata.cleanMeta(optText(options, "film", null));
        if (chosen == null) {
            int best = 0;
            for (Map.Entry<String, Integer> en : filmCounts.entrySet()) {
                if (en.getValue() > best) {
                    best = en.getValue();
                    chosen = filmRaw.get(en.getKey());
                }
            }
        }
        if (chosen == null) return fallback;
        Collections.sort(aspects);
        double medAspect = aspects.isEmpty() ? 1.5 : aspects.get(aspects.size() / 2);
        boolean prefer120 = (camTotal > 0 && mediumCount * 2 >= camTotal) || medAspect < 1.12;
        FilmCatalog.Stock hit = FilmCatalog.findStock(chosen, prefer120);
        return hit != null ? hit : FilmCatalog.buildCustomStock(chosen, prefer120);
    }

    static double medianRatio120(List<EntryMeta> entries) {
        List<Double> ratios = new ArrayList<>();
        for (EntryMeta e : entries) {
            if (e.width > 0 && e.height > 0) {
                ratios.add(Math.max(e.width, e.height) / (double) Math.min(e.width, e.height));
            }
        }
        if (ratios.isEmpty()) return 1.0;
        Collections.sort(ratios);
        double med = ratios.get(ratios.size() / 2);
        if (med < 1.12) return 1.0;
        if (med < 1.42) return 1.25;
        return 1.50;
    }

    static Layout measureLayout(int photoCount, FilmCatalog.Stock stock, double ratio120,
                                int reqWidth, int reqCols, boolean showHeader) {
        int count = Math.max(1, photoCount);
        int cols = "120".equals(stock.format)
                ? Math.max(3, Math.min(4, reqCols))
                : Math.max(4, Math.min(6, reqCols));
        double gateUnitsW, gateUnitsH, gapUnits, endUnits, rebateUnits, stripUnitsH;
        if ("135".equals(stock.format)) {
            gateUnitsW = 36.0; gateUnitsH = 24.0; gapUnits = 2.0; endUnits = 2.0; rebateUnits = 5.50; stripUnitsH = 35.0;
        } else if ("120".equals(stock.format)) {
            gateUnitsW = 56.0 * ratio120; gateUnitsH = 56.0; gapUnits = 4.0; endUnits = 4.0; rebateUnits = 3.50; stripUnitsH = 63.0;
        } else {
            gateUnitsW = 36.0; gateUnitsH = 24.0; gapUnits = 2.4; endUnits = 2.4; rebateUnits = 3.20; stripUnitsH = 30.4;
        }
        double fullStripUnitsW = cols * gateUnitsW + Math.max(0, cols - 1) * gapUnits + 2.0 * endUnits;
        int numRows = (count + cols - 1) / cols;

        Layout initial = buildLayout(reqWidth, cols, numRows, gateUnitsW, gateUnitsH, gapUnits, endUnits, rebateUnits,
                stripUnitsH, fullStripUnitsW, showHeader);
        long pixels = (long) initial.outW * initial.outH;
        if (initial.outH <= MAX_HEIGHT && pixels <= MAX_PIXELS) return initial;
        double scale = Math.min((double) MAX_HEIGHT / initial.outH, Math.sqrt((double) MAX_PIXELS / pixels)) * 0.99;
        int clampedW = Math.max(800, (int) Math.floor(initial.outW * scale));
        return buildLayout(clampedW, cols, numRows, gateUnitsW, gateUnitsH, gapUnits, endUnits, rebateUnits,
                stripUnitsH, fullStripUnitsW, showHeader);
    }

    private static Layout buildLayout(int canvasW, int cols, int numRows, double gateUnitsW, double gateUnitsH,
                                      double gapUnits, double endUnits, double rebateUnits, double stripUnitsH,
                                      double fullStripUnitsW, boolean showHeader) {
        double cw = canvasW;
        double outerPadX = Math.max(24.0, Math.round(cw * 0.044));
        double contentW = cw - 2.0 * outerPadX;
        double unit = contentW / fullStripUnitsW;
        double stripH = Math.max(20.0, Math.round(stripUnitsH * unit));
        double stripGap = Math.max(8.0, Math.round(stripH * 0.22));
        double topPad = Math.max(24.0, Math.round(cw * 0.038));
        double headerH = showHeader ? Math.max(48.0, Math.round(cw * 0.064)) : 0.0;
        double footerH = Math.max(32.0, Math.round(cw * 0.038));
        double stripsTotalH = numRows * stripH + Math.max(0, numRows - 1) * stripGap;
        int outH = (int) Math.round(topPad + headerH + stripsTotalH + footerH);
        return new Layout(canvasW, outH, (float) outerPadX, (float) contentW, (float) topPad,
                (float) headerH, (float) footerH, cols, numRows, (float) unit, (float) gateUnitsW,
                (float) gateUnitsH, (float) gapUnits, (float) endUnits, (float) rebateUnits,
                (float) stripH, (float) stripGap, (float) (gateUnitsW * unit), (float) (gateUnitsH * unit));
    }

    static String optText(JSONObject o, String key, String fallback) {
        if (o == null || !o.has(key) || o.isNull(key)) return fallback;
        String v = o.optString(key, fallback);
        return v == null ? fallback : v;
    }

    static void export(List<EntryMeta> entries, JSONObject options, SourceLoader loader, OutputStream out) throws Exception {
        if (entries == null || entries.isEmpty()) throw new IllegalArgumentException("请至少选择一张照片");
        if (out == null) throw new IllegalArgumentException("缺少导出位置");
        if (options == null) options = new JSONObject();

        int reqWidth = options.optInt("width", 3840);
        int reqCols = options.optInt("columns", 6);
        String paper = optText(options, "paper", "black");
        String format = optText(options, "format", "jpg");
        int quality = options.optInt("quality", 95);
        boolean showHeader = options.optBoolean("showHeader", true);
        boolean showNumbers = options.optBoolean("showNumbers", true);
        int startNumber = options.optInt("startNumber", 1);
        boolean notch = options.optBoolean("notch", false);
        String title = optText(options, "title", "");
        String subtitle = optText(options, "subtitle", "");
        String filmStockOpt = optText(options, "filmStock", "auto");
        String filmFallbackOpt = optText(options, "filmFallback", FilmCatalog.DEFAULT_FALLBACK_ID);

        if (!(reqWidth == 2400 || reqWidth == 3840 || reqWidth == 5400) ||
                !("black".equals(paper) || "white".equals(paper)) ||
                reqCols < 3 || reqCols > 6 ||
                !("jpg".equals(format) || "png".equals(format)) ||
                quality < 60 || quality > 100 ||
                startNumber < 0 || startNumber > 99 ||
                (!"auto".equals(filmStockOpt) && FilmCatalog.findById(filmStockOpt) == null) ||
                FilmCatalog.findById(filmFallbackOpt) == null) {
            throw new IllegalArgumentException("无效的全览图设置，请重新选择");
        }

        FilmCatalog.Stock stock = resolveStock(entries, options);
        double ratio120 = "120".equals(stock.format) ? medianRatio120(entries) : 1.0;
        Layout layout = measureLayout(entries.size(), stock, ratio120, reqWidth, reqCols, showHeader);

        Bitmap sheet = Bitmap.createBitmap(layout.outW, layout.outH, Bitmap.Config.ARGB_8888);
        try {
            Canvas canvas = new Canvas(sheet);
            boolean isBlackPaper = !"white".equals(paper);
            canvas.drawColor(isBlackPaper ? Color.rgb(17, 18, 20) : Color.rgb(247, 247, 245));

            float cw = layout.outW;
            int titleCol = isBlackPaper ? Color.rgb(240, 242, 245) : Color.rgb(21, 22, 24);
            int subCol = isBlackPaper ? Color.rgb(154, 160, 170) : Color.rgb(104, 109, 118);
            int ruleCol = isBlackPaper ? Color.argb(33, 255, 255, 255) : Color.argb(31, 0, 0, 0);
            int footCol = isBlackPaper ? Color.rgb(108, 114, 125) : Color.rgb(136, 141, 150);

            if (showHeader) {
                String cleanTitle = PhotoMetadata.cleanMeta(title);
                if (cleanTitle == null) cleanTitle = stock.name;
                String badge = entries.size() + " EXP · " + ("darkroom".equals(stock.format) ? "CONTACT" : stock.format);
                float titleBase = layout.topPad + cw * 0.018f;

                Paint tp = new Paint(Paint.ANTI_ALIAS_FLAG | Paint.SUBPIXEL_TEXT_FLAG);
                tp.setTypeface(Typeface.create("sans-serif", Typeface.BOLD));
                tp.setTextSize(Math.max(18f, cw * 0.020f));
                tp.setColor(titleCol);
                tp.setTextAlign(Paint.Align.LEFT);
                canvas.drawText(cleanTitle, layout.outerPadX, titleBase, tp);

                Paint bp = new Paint(Paint.ANTI_ALIAS_FLAG | Paint.SUBPIXEL_TEXT_FLAG);
                bp.setTypeface(FilmBorder.brandTypeface("kodak"));
                bp.setTextSize(Math.max(14f, cw * 0.0155f));
                bp.setColor(subCol);
                bp.setTextAlign(Paint.Align.RIGHT);
                canvas.drawText(badge, cw - layout.outerPadX, titleBase, bp);

                String cleanSub = PhotoMetadata.cleanMeta(subtitle);
                if (cleanSub != null) {
                    Paint sp = new Paint(Paint.ANTI_ALIAS_FLAG | Paint.SUBPIXEL_TEXT_FLAG);
                    sp.setTypeface(Typeface.create("sans-serif", Typeface.NORMAL));
                    sp.setTextSize(Math.max(12f, cw * 0.0112f));
                    sp.setColor(subCol);
                    sp.setTextAlign(Paint.Align.LEFT);
                    canvas.drawText(cleanSub, layout.outerPadX, titleBase + cw * 0.022f, sp);
                }

                Paint rp = new Paint();
                rp.setColor(ruleCol);
                float ruleY = layout.topPad + layout.headerH - Math.max(8f, cw * 0.014f);
                canvas.drawRect(layout.outerPadX, ruleY, layout.outerPadX + layout.contentW,
                        ruleY + Math.max(1f, cw * 0.0005f), rp);
            }

            int baseColor = FilmBorder.rgb(stock.baseRgb);
            int inkColor = FilmBorder.rgb(stock.inkRgb);
            Paint basePaint = new Paint(Paint.ANTI_ALIAS_FLAG);
            basePaint.setStyle(Paint.Style.FILL);
            basePaint.setColor(baseColor);

            Paint stripEdgePaint = new Paint(Paint.ANTI_ALIAS_FLAG);
            stripEdgePaint.setStyle(Paint.Style.STROKE);
            stripEdgePaint.setColor(Color.argb(18, 255, 255, 255));
            stripEdgePaint.setStrokeWidth(Math.max(1f, cw * 0.0004f));

            Paint holeFill = new Paint(Paint.ANTI_ALIAS_FLAG);
            holeFill.setStyle(Paint.Style.FILL);
            holeFill.setColor(isBlackPaper ? Color.rgb(25, 26, 29) : Color.rgb(247, 247, 245));
            Paint holeStroke = new Paint(Paint.ANTI_ALIAS_FLAG);
            holeStroke.setStyle(Paint.Style.STROKE);
            holeStroke.setStrokeWidth(Math.max(0.75f, 0.10f * layout.unit));
            holeStroke.setColor(isBlackPaper ? Color.argb(20, 255, 255, 255) : Color.argb(38, 0, 0, 0));

            Paint gateStroke = new Paint(Paint.ANTI_ALIAS_FLAG);
            gateStroke.setStyle(Paint.Style.STROKE);
            gateStroke.setColor(Color.argb(128, 0, 0, 0));
            gateStroke.setStrokeWidth(Math.max(1f, layout.unit * 0.16f));

            Paint photoPaint = new Paint(Paint.FILTER_BITMAP_FLAG | Paint.DITHER_FLAG);

            boolean isKodak = "kodak".equals(stock.family) || "cine".equals(stock.family);
            Typeface brandTf = FilmBorder.brandTypeface(stock.family);
            Paint textPaint = new Paint(Paint.ANTI_ALIAS_FLAG | Paint.SUBPIXEL_TEXT_FLAG);
            textPaint.setTypeface(brandTf);
            textPaint.setColor(inkColor);
            if (stock.glow) {
                textPaint.setShadowLayer(Math.max(1f, ("120".equals(stock.format) ? 0.34f : 0.26f) * layout.unit),
                        0f, 0f, inkColor);
            }
            Paint markPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
            markPaint.setStyle(Paint.Style.FILL);
            markPaint.setColor(inkColor);

            float unit = layout.unit;
            float gateRadius = Math.max(1f, unit * ("135".equals(stock.format) ? 0.26f : "120".equals(stock.format) ? 0.36f : 0.22f));
            float gateAspect = layout.gateW / layout.gateH;
            int decodeEdge = Math.max(320, Math.round(Math.max(layout.gateW, layout.gateH) * 1.45f));

            int done = 0;
            int total = entries.size();
            for (int row = 0; row < layout.numRows; row++) {
                if (loader.cancelled()) throw new IOException("已停止");
                int startIdx = row * layout.cols;
                int k = Math.min(layout.cols, total - startIdx);
                float stripY = layout.topPad + layout.headerH + row * (layout.stripH + layout.stripGap);
                float stripUnitsW = k * layout.gateUnitsW + Math.max(0, k - 1) * layout.gapUnits + 2f * layout.endUnits;
                float stripW = k == layout.cols ? layout.contentW : Math.round(stripUnitsW * unit);
                float stripX = layout.outerPadX;

                if (!isBlackPaper) {
                    Paint shadowPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
                    shadowPaint.setStyle(Paint.Style.FILL);
                    float blur = Math.max(4f, cw * 0.0055f);
                    float dy = Math.max(1.5f, cw * 0.0018f);
                    for (int pass = 3; pass >= 1; pass--) {
                        float spread = blur * pass / 3f;
                        shadowPaint.setColor(Color.argb(12 + (4 - pass) * 7, 0, 0, 0));
                        canvas.drawRoundRect(new RectF(stripX - spread * 0.35f, stripY + dy - spread * 0.2f,
                                stripX + stripW + spread * 0.35f, stripY + dy + layout.stripH + spread * 0.55f),
                                spread * 0.4f, spread * 0.4f, shadowPaint);
                    }
                }
                canvas.drawRect(stripX, stripY, stripX + stripW, stripY + layout.stripH, basePaint);
                if (isBlackPaper) {
                    canvas.drawRect(stripX, stripY, stripX + stripW, stripY + layout.stripH, stripEdgePaint);
                }

                if ("135".equals(stock.format)) {
                    float pitch = 4.75f * unit, hw = 1.98f * unit, hh = 2.79f * unit, hr = 0.51f * unit;
                    int holeCount = k * 8;
                    float firstX = stripX + (stripW - holeCount * pitch) / 2f + (pitch - hw) / 2f;
                    float topY = stripY + 2.01f * unit;
                    float botY = stripY + layout.stripH - 2.01f * unit - hh;
                    for (int h = 0; h < holeCount; h++) {
                        float hx = firstX + h * pitch;
                        RectF rTop = new RectF(hx, topY, hx + hw, topY + hh);
                        canvas.drawRoundRect(rTop, hr, hr, holeFill);
                        canvas.drawRoundRect(rTop, hr, hr, holeStroke);
                        RectF rBot = new RectF(hx, botY, hx + hw, botY + hh);
                        canvas.drawRoundRect(rBot, hr, hr, holeFill);
                        canvas.drawRoundRect(rBot, hr, hr, holeStroke);
                    }
                }

                for (int j = 0; j < k; j++) {
                    if (loader.cancelled()) throw new IOException("已停止");
                    int idx = startIdx + j;
                    int frameNumber = startNumber + idx;
                    float cellLeft = stripX + (layout.endUnits + j * (layout.gateUnitsW + layout.gapUnits)) * unit;
                    RectF gateRect = new RectF(cellLeft, stripY + layout.rebateUnits * unit,
                            cellLeft + layout.gateW, stripY + layout.rebateUnits * unit + layout.gateH);
                    Path gatePath = new Path();
                    gatePath.addRoundRect(gateRect, gateRadius, gateRadius, Path.Direction.CW);

                    Bitmap tile = loader.decodeTile(idx, decodeEdge);
                    if (tile != null) {
                        try {
                            float imgW = tile.getWidth(), imgH = tile.getHeight();
                            boolean rotateCCW = gateAspect > 1.08f && imgH > imgW * 1.08f;
                            float effW = rotateCCW ? imgH : imgW;
                            float effH = rotateCCW ? imgW : imgH;
                            float scale = Math.max(gateRect.width() / Math.max(1f, effW), gateRect.height() / Math.max(1f, effH));
                            float drawW = imgW * scale, drawH = imgH * scale;
                            canvas.save();
                            canvas.clipPath(gatePath);
                            canvas.translate(gateRect.centerX(), gateRect.centerY());
                            if (rotateCCW) canvas.rotate(-90f);
                            canvas.drawBitmap(tile, null,
                                    new RectF(-drawW / 2f, -drawH / 2f, drawW / 2f, drawH / 2f), photoPaint);
                            canvas.restore();
                        } finally {
                            tile.recycle();
                        }
                    }
                    canvas.drawRoundRect(gateRect, gateRadius, gateRadius, gateStroke);

                    if ("135".equals(stock.format)) {
                        float fs = (isKodak ? 1.32f : ("fuji".equals(stock.family) ? 1.04f : 1.02f)) * unit;
                        textPaint.setTextSize(fs);
                        float topBase = stripY + 1.50f * unit;
                        float botBase = stripY + layout.stripH - 0.72f * unit;
                        float padX = 1.0f * unit;
                        String numStr = String.valueOf(Math.max(0, frameNumber));

                        if ("cine".equals(stock.family)) {
                            textPaint.setTextAlign(Paint.Align.LEFT);
                            canvas.drawText(stock.topBrand, cellLeft + padX, topBase, textPaint);
                            if (showNumbers) {
                                String feet = String.format(Locale.US, "%04d", 420 + frameNumber / 2);
                                String fr = String.format(Locale.US, "%02d", (frameNumber * 8) % 16);
                                String kk = (stock.keykode.isEmpty() ? "KJ 5219" : stock.keykode) + " " + feet + "+" + fr;
                                textPaint.setTextAlign(Paint.Align.RIGHT);
                                canvas.drawText(kk, cellLeft + layout.gateW - padX, topBase, textPaint);
                            }
                        } else {
                            textPaint.setTextAlign(Paint.Align.CENTER);
                            canvas.drawText(stock.topBrand, cellLeft + layout.gateW * 0.50f, topBase, textPaint);
                            if (showNumbers) {
                                float x1 = cellLeft + layout.gateW * 0.16f, x2 = cellLeft + layout.gateW * 0.84f;
                                canvas.drawText(numStr, x1, topBase, textPaint);
                                canvas.drawText(numStr + "A", x2, topBase, textPaint);
                                float triS = 0.68f * unit, triY = stripY + 1.14f * unit;
                                if ("kodak".equals(stock.tri) || "ilford".equals(stock.tri)) {
                                    FilmBorder.drawTriangle(canvas, x1 - 1.95f * unit, triY, triS, markPaint);
                                }
                                if ("kodak".equals(stock.tri) || "fuji".equals(stock.tri)) {
                                    FilmBorder.drawTriangle(canvas, x2 - 2.25f * unit, triY, triS, markPaint);
                                }
                            }
                        }

                        textPaint.setTextSize(fs * 0.94f);
                        textPaint.setTextAlign(Paint.Align.LEFT);
                        canvas.drawText(stock.botBrand, cellLeft + padX, botBase, textPaint);
                        float dxStart = stock.botCode.isEmpty() ? cellLeft + layout.gateW * 0.66f : cellLeft + layout.gateW * 0.50f;
                        FilmBorder.drawDxBarcode(canvas, stock.dxType, dxStart, stripY + layout.stripH - 1.58f * unit, unit, inkColor);
                        if (!stock.botCode.isEmpty()) {
                            textPaint.setTextAlign(Paint.Align.RIGHT);
                            canvas.drawText(stock.botCode, cellLeft + layout.gateW - padX, botBase, textPaint);
                        }
                    } else if ("120".equals(stock.format)) {
                        float fs = (isKodak ? 2.15f : ("fuji".equals(stock.family) ? 1.65f : 1.62f)) * unit;
                        textPaint.setTextSize(fs);
                        float padX = 1.6f * unit;
                        float topBase = stripY + 2.55f * unit;
                        float botBase = stripY + layout.stripH - 1.05f * unit;
                        float cellRight = cellLeft + layout.gateW;

                        textPaint.setTextAlign(Paint.Align.LEFT);
                        canvas.drawText(stock.topBrand, cellLeft + padX, topBase, textPaint);
                        float cy = stripY + 1.88f * unit;
                        if ("kodakTri".equals(stock.topMark)) {
                            for (float dx : new float[]{11.2f, 8.4f, 5.6f}) FilmBorder.drawTriangle(canvas, cellRight - dx * unit, cy, 1.35f * unit, markPaint);
                        } else if ("kodakTri2".equals(stock.topMark)) {
                            for (float dx : new float[]{8.4f, 5.6f}) FilmBorder.drawTriangle(canvas, cellRight - dx * unit, cy, 1.35f * unit, markPaint);
                        } else if ("kodakDot".equals(stock.topMark)) {
                            for (float dx : new float[]{7.2f, 4.7f}) canvas.drawCircle(cellRight - dx * unit, cy, 0.62f * unit, markPaint);
                        } else if ("ilfordDots".equals(stock.topMark)) {
                            for (float dx : new float[]{11.4f, 7.6f, 3.8f}) canvas.drawCircle(cellRight - dx * unit, cy, 0.34f * unit, markPaint);
                        } else if ("fujiArrow".equals(stock.topMark)) {
                            FilmBorder.drawTriangle(canvas, cellRight - (showNumbers ? 9.4f : 4.4f) * unit, cy, 1.35f * unit, markPaint);
                            if (showNumbers) {
                                textPaint.setTextAlign(Paint.Align.RIGHT);
                                canvas.drawText(String.format(Locale.US, "%02d", Math.max(0, frameNumber)), cellRight - padX, topBase, textPaint);
                            }
                        }
                        if (stock.showNum120 && showNumbers) {
                            String numLabel = "fuji".equals(stock.family)
                                    ? String.format(Locale.US, "%02d", Math.max(0, frameNumber))
                                    : String.valueOf(Math.max(0, frameNumber));
                            textPaint.setTextAlign(Paint.Align.LEFT);
                            textPaint.setTextSize((isKodak ? 2.55f : 2.05f) * unit);
                            canvas.drawText(numLabel, cellLeft + padX, botBase + 0.12f * unit, textPaint);
                            textPaint.setTextSize(fs * 0.96f);
                            textPaint.setTextAlign(Paint.Align.RIGHT);
                            canvas.drawText(stock.botBrand, cellRight - padX, botBase, textPaint);
                        } else {
                            textPaint.setTextSize(fs * 0.96f);
                            textPaint.setTextAlign(Paint.Align.CENTER);
                            canvas.drawText(stock.botBrand, cellLeft + layout.gateW / 2f, botBase, textPaint);
                        }
                        if (notch) {
                            float gx = gateRect.left - 0.05f * unit;
                            for (float frac : new float[]{0.22f, 0.26f}) {
                                float ny = gateRect.top + gateRect.height() * frac;
                                Path np = new Path();
                                np.moveTo(gx, ny - 0.65f * unit);
                                np.lineTo(gx + 0.82f * unit, ny);
                                np.lineTo(gx, ny + 0.65f * unit);
                                np.close();
                                canvas.drawPath(np, basePaint);
                            }
                        }
                    } else if (showNumbers) {
                        Paint dp = new Paint(Paint.ANTI_ALIAS_FLAG | Paint.SUBPIXEL_TEXT_FLAG);
                        dp.setTypeface(FilmBorder.brandTypeface("ilford"));
                        dp.setTextSize(1.35f * unit);
                        dp.setColor(Color.rgb(148, 153, 163));
                        dp.setTextAlign(Paint.Align.CENTER);
                        canvas.drawText(String.format(Locale.US, "%02d", Math.max(0, frameNumber)),
                                cellLeft + layout.gateW / 2f, stripY + layout.stripH - 0.95f * unit, dp);
                    }

                    done++;
                    loader.progress(done, total);
                }
            }

            // Minimalist footer
            Paint fp = new Paint(Paint.ANTI_ALIAS_FLAG | Paint.SUBPIXEL_TEXT_FLAG);
            fp.setTypeface(Typeface.create("sans-serif", Typeface.NORMAL));
            fp.setTextSize(Math.max(10f, cw * 0.0088f));
            fp.setColor(footCol);
            float footBase = layout.outH - layout.footerH * 0.36f;
            fp.setTextAlign(Paint.Align.LEFT);
            canvas.drawText("PHOTO DESK · CONTACT SHEET", layout.outerPadX, footBase, fp);
            fp.setTextAlign(Paint.Align.RIGHT);
            canvas.drawText(stock.name, cw - layout.outerPadX, footBase, fp);

            Bitmap.CompressFormat codec = "png".equals(format)
                    ? Bitmap.CompressFormat.PNG : Bitmap.CompressFormat.JPEG;
            if (!"png".equals(format)) {
                ByteArrayOutputStream mem = new ByteArrayOutputStream(512 * 1024);
                if (!sheet.compress(codec, quality, mem)) throw new IOException("无法编码胶片全览图");
                String cam = PhotoMetadata.cleanMeta(optText(options, "camera", null));
                String lens = PhotoMetadata.cleanMeta(optText(options, "lens", null));
                String film = PhotoMetadata.cleanMeta(optText(options, "film", null));
                if (film == null) film = stock.name;
                String roll = PhotoMetadata.cleanMeta(optText(options, "roll", null));
                if (roll == null) roll = PhotoMetadata.cleanMeta(title);
                byte[] bytes = PhotoMetadata.injectFrameExif(mem.toByteArray(), cam, lens, film,
                        null, false, null, null, 0, null, roll);
                out.write(bytes);
                out.flush();
            } else {
                BufferedOutputStream buffered = new BufferedOutputStream(out, 64 * 1024);
                if (!sheet.compress(codec, quality, buffered)) throw new IOException("无法编码胶片全览图");
                buffered.flush();
            }
        } finally {
            sheet.recycle();
        }
    }
}
