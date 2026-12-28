package io.github.rayyu999.photodesk;

import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Matrix;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RectF;
import android.graphics.Typeface;

import java.util.Locale;

/**
 * Native Android Canvas film border renderer matching design/film.js,
 * macOS FilmBorder.swift, and Windows FilmBorder.cs.
 */
final class FilmBorder {
    private FilmBorder() {}

    private static int rgb(int hex) {
        return 0xFF000000 | (hex & 0x00FFFFFF);
    }

    private static Typeface brandTypeface(String family) {
        if ("kodak".equals(family) || "cine".equals(family)) {
            return Typeface.create("sans-serif-condensed", Typeface.BOLD);
        }
        if ("fuji".equals(family)) {
            return Typeface.create("sans-serif-medium", Typeface.NORMAL);
        }
        return Typeface.create("sans-serif", Typeface.BOLD);
    }

    private static void drawTriangle(Canvas canvas, float x, float cy, float size, Paint paint) {
        Path p = new Path();
        p.moveTo(x, cy - size * 0.52f);
        p.lineTo(x + size, cy);
        p.lineTo(x, cy + size * 0.52f);
        p.close();
        canvas.drawPath(p, paint);
    }

    private static void drawDxBarcode(Canvas canvas, String type, float startX, float yTop,
                                      float unit, int inkColor) {
        Paint p = new Paint(Paint.ANTI_ALIAS_FLAG);
        p.setStyle(Paint.Style.FILL);
        p.setColor(inkColor);
        if ("keykode".equals(type)) {
            float[] widths = {0.22f, 0.48f, 0.20f, 0.22f, 0.62f, 0.24f, 0.20f, 0.44f, 0.22f, 0.56f, 0.20f, 0.34f, 0.22f, 0.50f, 0.20f, 0.28f};
            p.setAlpha(224);
            float x = startX;
            for (float w : widths) {
                canvas.drawRect(x, yTop, x + w * unit, yTop + 0.92f * unit, p);
                x += (w + 0.18f) * unit;
            }
            return;
        }
        int count = "ilford".equals(type) ? 12 : 14;
        float step = 0.66f * unit;
        int[] bits = "fuji".equals(type)
                ? new int[]{1, 0, 1, 1, 0, 1, 0, 0, 1, 1, 0, 1, 0, 1}
                : new int[]{1, 1, 0, 1, 0, 1, 1, 0, 1, 0, 0, 1, 1, 0};
        for (int i = 0; i < count; i++) {
            float x = startX + i * step;
            p.setAlpha(209);
            canvas.drawRect(x, yTop, x + 0.32f * unit, yTop + 0.30f * unit, p);
            if (bits[i % bits.length] == 1) {
                boolean joined = bits[(i + 1) % bits.length] == 1 && i < count - 1;
                p.setAlpha(224);
                canvas.drawRect(x, yTop + 0.44f * unit, x + (joined ? 0.64f : 0.38f) * unit, yTop + 0.82f * unit, p);
            }
        }
    }

    static Bitmap compose(Bitmap photo, int orientation, FilmCatalog.Layout layout,
                          FilmCatalog.Stock stock, String background, String filmMount,
                          boolean showNumbers, boolean filmNotch, int frameNumber) {
        Bitmap frame = Bitmap.createBitmap(layout.outW, layout.outH, Bitmap.Config.ARGB_8888);
        Canvas canvas = new Canvas(frame);
        boolean mounted = !"raw".equals(filmMount);
        boolean isBlackBg = "black".equals(background);
        boolean showNotch = filmNotch && "120".equals(stock.format);

        int baseColor = rgb(stock.baseRgb);
        int inkColor = rgb(stock.inkRgb);

        if (mounted) {
            canvas.drawColor(isBlackBg ? Color.rgb(11, 11, 12) : Color.WHITE);
            if (!isBlackBg) {
                Paint shadowPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
                shadowPaint.setStyle(Paint.Style.FILL);
                float blur = Math.max(4f, layout.outW * 0.008f);
                float dy = Math.max(1f, layout.outW * 0.002f);
                for (int pass = 3; pass >= 1; pass--) {
                    float spread = blur * pass / 3f;
                    shadowPaint.setColor(Color.argb(14 + (4 - pass) * 8, 0, 0, 0));
                    RectF r = new RectF(
                            layout.stripX - spread * 0.4f,
                            layout.stripY + dy - spread * 0.25f,
                            layout.stripX + layout.stripW + spread * 0.4f,
                            layout.stripY + dy + layout.stripH + spread * 0.6f);
                    canvas.drawRoundRect(r, spread * 0.5f, spread * 0.5f, shadowPaint);
                }
            }
        }

        Paint basePaint = new Paint(Paint.ANTI_ALIAS_FLAG);
        basePaint.setStyle(Paint.Style.FILL);
        basePaint.setColor(baseColor);
        canvas.drawRect(layout.stripX, layout.stripY,
                layout.stripX + layout.stripW, layout.stripY + layout.stripH, basePaint);

        // Draw photo upright inside rounded gate
        float unit = (float) layout.metrics.unit;
        float gateRadius = Math.max(1f, unit * ("135".equals(stock.format) ? 0.26f : 0.36f));
        RectF photoRect = new RectF(layout.photoX, layout.photoY,
                layout.photoX + layout.photoW, layout.photoY + layout.photoH);
        Path gatePath = new Path();
        gatePath.addRoundRect(photoRect, gateRadius, gateRadius, Path.Direction.CW);

        canvas.save();
        canvas.clipPath(gatePath);
        int orientedW = orientation >= 5 ? photo.getHeight() : photo.getWidth();
        int orientedH = orientation >= 5 ? photo.getWidth() : photo.getHeight();
        Matrix placement = Images.orientationMatrix(orientation, photo.getWidth(), photo.getHeight());
        if (orientedW != layout.photoW || orientedH != layout.photoH) {
            placement.postScale(layout.photoW / (float) orientedW, layout.photoH / (float) orientedH);
        }
        placement.postTranslate(layout.photoX, layout.photoY);
        Paint photoPaint = new Paint(Paint.FILTER_BITMAP_FLAG | Paint.DITHER_FLAG);
        canvas.drawBitmap(photo, placement, photoPaint);
        canvas.restore();

        Paint gateStroke = new Paint(Paint.ANTI_ALIAS_FLAG);
        gateStroke.setStyle(Paint.Style.STROKE);
        gateStroke.setColor(Color.argb(122, 0, 0, 0));
        gateStroke.setStrokeWidth(Math.max(1f, unit * 0.16f));
        canvas.drawRoundRect(photoRect, gateRadius, gateRadius, gateStroke);

        if ("darkroom".equals(stock.format)) return frame;

        boolean isKodak = "kodak".equals(stock.family) || "cine".equals(stock.family);
        Typeface tf = brandTypeface(stock.family);
        Paint textPaint = new Paint(Paint.ANTI_ALIAS_FLAG | Paint.SUBPIXEL_TEXT_FLAG);
        textPaint.setTypeface(tf);
        textPaint.setColor(inkColor);
        if (stock.glow) {
            textPaint.setShadowLayer(Math.max(1f, ("120".equals(stock.format) ? 0.34f : 0.26f) * unit), 0f, 0f, inkColor);
        }

        Paint markPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
        markPaint.setStyle(Paint.Style.FILL);
        markPaint.setColor(inkColor);

        if ("135".equals(stock.format)) {
            canvas.save();
            float sw, sh;
            if (layout.metrics.isPortrait) {
                canvas.translate(layout.stripX + layout.stripW, layout.stripY);
                canvas.rotate(90f);
                sw = layout.stripH;
                sh = layout.stripW;
            } else {
                canvas.translate(layout.stripX, layout.stripY);
                sw = layout.stripW;
                sh = layout.stripH;
            }

            // KS-1870 Sprocket holes
            float pitch = 4.75f * unit, hw = 1.98f * unit, hh = 2.79f * unit, hr = 0.51f * unit;
            int holeCount = Math.max(4, Math.round(sw / pitch));
            float startX = (sw - holeCount * pitch) / 2f + (pitch - hw) / 2f;
            float topY = 2.01f * unit;
            float botY = sh - 2.01f * unit - hh;

            Paint holeFill = new Paint(Paint.ANTI_ALIAS_FLAG);
            holeFill.setStyle(Paint.Style.FILL);
            holeFill.setColor(!mounted ? Color.rgb(230, 230, 227)
                    : (isBlackBg ? Color.rgb(29, 29, 32) : Color.WHITE));
            Paint holeStroke = new Paint(Paint.ANTI_ALIAS_FLAG);
            holeStroke.setStyle(Paint.Style.STROKE);
            holeStroke.setStrokeWidth(Math.max(0.75f, 0.10f * unit));
            holeStroke.setColor(!mounted ? Color.argb(56, 0, 0, 0)
                    : (isBlackBg ? Color.argb(23, 255, 255, 255) : Color.argb(41, 0, 0, 0)));

            for (int i = 0; i < holeCount; i++) {
                float hx = startX + i * pitch;
                RectF rTop = new RectF(hx, topY, hx + hw, topY + hh);
                canvas.drawRoundRect(rTop, hr, hr, holeFill);
                canvas.drawRoundRect(rTop, hr, hr, holeStroke);
                RectF rBot = new RectF(hx, botY, hx + hw, botY + hh);
                canvas.drawRoundRect(rBot, hr, hr, holeFill);
                canvas.drawRoundRect(rBot, hr, hr, holeStroke);
            }

            float fs = (isKodak ? 1.32f : ("fuji".equals(stock.family) ? 1.04f : 1.02f)) * unit;
            textPaint.setTextSize(fs);
            float topBase = 1.50f * unit;
            float botBase = sh - 0.72f * unit;
            float padX = 1.8f * unit;
            String numStr = String.valueOf(Math.max(0, frameNumber));

            if ("cine".equals(stock.family)) {
                textPaint.setTextAlign(Paint.Align.LEFT);
                canvas.drawText(stock.topBrand, padX, topBase, textPaint);
                if (showNumbers) {
                    String feet = String.format(Locale.US, "%04d", 420 + frameNumber / 2);
                    String fr = String.format(Locale.US, "%02d", (frameNumber * 8) % 16);
                    String kk = (stock.keykode.isEmpty() ? "KJ 5219" : stock.keykode) + " " + feet + "+" + fr;
                    textPaint.setTextAlign(Paint.Align.RIGHT);
                    canvas.drawText(kk, sw - padX, topBase, textPaint);
                }
            } else {
                textPaint.setTextAlign(Paint.Align.CENTER);
                canvas.drawText(stock.topBrand, sw / 2f, topBase, textPaint);
                if (showNumbers) {
                    float x1 = sw * 0.25f, x2 = sw * 0.75f;
                    canvas.drawText(numStr, x1, topBase, textPaint);
                    canvas.drawText(numStr + "A", x2, topBase, textPaint);
                    float triS = 0.68f * unit, triY = 1.14f * unit;
                    if ("kodak".equals(stock.tri) || "ilford".equals(stock.tri)) {
                        drawTriangle(canvas, x1 - 1.95f * unit, triY, triS, markPaint);
                    }
                    if ("kodak".equals(stock.tri) || "fuji".equals(stock.tri)) {
                        drawTriangle(canvas, x2 - 2.25f * unit, triY, triS, markPaint);
                    }
                }
            }

            textPaint.setTextSize(fs * 0.94f);
            textPaint.setTextAlign(Paint.Align.LEFT);
            canvas.drawText(stock.botBrand, padX, botBase, textPaint);
            float dxStart = stock.botCode.isEmpty() ? sw * 0.70f : sw * 0.54f;
            drawDxBarcode(canvas, stock.dxType, dxStart, sh - 1.58f * unit, unit, inkColor);
            if (!stock.botCode.isEmpty()) {
                textPaint.setTextAlign(Paint.Align.RIGHT);
                canvas.drawText(stock.botCode, sw - padX, botBase, textPaint);
            }
            canvas.restore();
        } else if ("120".equals(stock.format)) {
            canvas.save();
            canvas.translate(layout.stripX, layout.stripY);
            float sw = layout.stripW, sh = layout.stripH;
            float fs = (isKodak ? 2.15f : ("fuji".equals(stock.family) ? 1.65f : 1.62f)) * unit;
            textPaint.setTextSize(fs);
            float padX = 3.2f * unit;
            float topBase = 2.55f * unit;
            float botBase = sh - 1.05f * unit;

            textPaint.setTextAlign(Paint.Align.LEFT);
            canvas.drawText(stock.topBrand, padX, topBase, textPaint);

            float cy = 1.88f * unit;
            if ("kodakTri".equals(stock.topMark)) {
                for (float dx : new float[]{12.7f, 9.9f, 7.1f}) drawTriangle(canvas, sw - dx * unit, cy, 1.35f * unit, markPaint);
            } else if ("kodakTri2".equals(stock.topMark)) {
                for (float dx : new float[]{9.9f, 7.1f}) drawTriangle(canvas, sw - dx * unit, cy, 1.35f * unit, markPaint);
            } else if ("kodakDot".equals(stock.topMark)) {
                for (float dx : new float[]{8.8f, 6.3f}) canvas.drawCircle(sw - dx * unit, cy, 0.62f * unit, markPaint);
            } else if ("ilfordDots".equals(stock.topMark)) {
                for (float dx : new float[]{13.0f, 9.2f, 5.4f}) canvas.drawCircle(sw - dx * unit, cy, 0.34f * unit, markPaint);
            } else if ("fujiArrow".equals(stock.topMark)) {
                drawTriangle(canvas, sw - (showNumbers ? 10.8f : 5.8f) * unit, cy, 1.35f * unit, markPaint);
                if (showNumbers) {
                    textPaint.setTextAlign(Paint.Align.RIGHT);
                    canvas.drawText(String.format(Locale.US, "%02d", Math.max(0, frameNumber)), sw - padX, topBase, textPaint);
                }
            }

            if (stock.showNum120 && showNumbers) {
                String numLabel = "fuji".equals(stock.family)
                        ? String.format(Locale.US, "%02d", Math.max(0, frameNumber))
                        : String.valueOf(Math.max(0, frameNumber));
                textPaint.setTextAlign(Paint.Align.LEFT);
                textPaint.setTextSize((isKodak ? 2.55f : 2.05f) * unit);
                canvas.drawText(numLabel, padX, botBase + 0.12f * unit, textPaint);
                textPaint.setTextSize(fs * 0.96f);
                textPaint.setTextAlign(Paint.Align.RIGHT);
                canvas.drawText(stock.botBrand, sw - padX, botBase, textPaint);
            } else {
                textPaint.setTextSize(fs * 0.96f);
                textPaint.setTextAlign(Paint.Align.CENTER);
                canvas.drawText(stock.botBrand, sw / 2f, botBase, textPaint);
            }
            canvas.restore();

            if (showNotch) {
                float gx = layout.photoX - 0.05f * unit;
                for (float frac : new float[]{0.22f, 0.26f}) {
                    float ny = layout.photoY + layout.photoH * frac;
                    Path notch = new Path();
                    notch.moveTo(gx, ny - 0.65f * unit);
                    notch.lineTo(gx + 0.82f * unit, ny);
                    notch.lineTo(gx, ny + 0.65f * unit);
                    notch.close();
                    canvas.drawPath(notch, basePaint);
                }
            }
        }
        return frame;
    }
}
