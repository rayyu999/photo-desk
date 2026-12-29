package io.github.rayyu999.photodesk;

import android.content.ContentResolver;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Matrix;
import android.graphics.Paint;
import android.media.ExifInterface;
import android.net.Uri;

import org.json.JSONObject;

import java.io.BufferedOutputStream;
import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.io.SequenceInputStream;
import java.nio.charset.StandardCharsets;
import java.text.ParseException;
import java.text.SimpleDateFormat;
import java.util.Arrays;
import java.util.Date;
import java.util.Locale;

/**
 * Reads image metadata and previews from Android content URIs and composites
 * framed exports. Files are only ever opened through the resolver; the caller
 * owns the URI and the output stream.
 *
 * Fujifilm RAF files use the camera-embedded JPEG, located through the bounded
 * header documented for the format. Everything else goes through
 * BitmapFactory, with the EXIF thumbnail as a last-resort preview. The
 * platform ExifInterface covers JPEG/PNG/WebP/HEIF; its EXIF fallback also
 * works for some RAW containers on newer releases.
 */
final class Images {
    private Images() {}

    interface ImageSource {
        InputStream open() throws IOException;
        /** Optional random-access read for fast RAF/metadata reads on SMB/WebDAV. Return null to fall back to open(). */
        default byte[] readRange(long offset, int length) throws IOException { return null; }

        static ImageSource fromUri(ContentResolver resolver, Uri uri) {
            return () -> {
                if (resolver == null || uri == null) throw new IOException("缺少图片位置");
                InputStream in = resolver.openInputStream(uri);
                if (in == null) throw new IOException("无法打开图片");
                return in;
            };
        }
    }

    // Matches app/RafPreview.cs. Only these offsets are read from the RAW.
    private static final int RAF_HEADER = 108;
    private static final int RAF_CAMERA_OFFSET = 28;
    private static final int RAF_CAMERA_LENGTH = 32;
    private static final int RAF_JPEG_OFFSET = 84;
    private static final int RAF_JPEG_LENGTH = 88;
    private static final byte[] RAF_MAGIC =
            "FUJIFILMCCD-RAW ".getBytes(StandardCharsets.US_ASCII);

    // A camera preview far smaller than this. Reading more would be a corrupt
    // header, and the decoded bitmap needs to fit beside it in memory.
    private static final int MAX_EMBEDDED_BYTES = 64 * 1024 * 1024;
    // Bounds and EXIF for embedded JPEGs live in the first bytes; avoid
    // pulling a whole multi-megabyte preview just to list a file.
    private static final int INFO_PREFIX_BYTES = 1024 * 1024;

    private static final long MAX_PREVIEW_DECODE_PIXELS = 24_000_000L;
    private static final long MAX_EXPORT_DECODE_PIXELS = 32_000_000L;

    static final int META_VERSION = 2;

    private static final String DATE_TAG_FORMAT = "yyyy:MM:dd HH:mm:ss";
    private static final String DATE_OUTPUT_FORMAT = "yyyy.MM.dd HH:mm:ss";

    static boolean supported(String name) {
        switch (extension(name)) {
            case "jpg":
            case "jpeg":
            case "png":
            case "heic":
            case "heif":
            case "webp":
            case "raf":
            case "arw":
            case "nef":
            case "nrw":
            case "cr2":
            case "cr3":
            case "dng":
            case "orf":
            case "rw2":
            case "pef":
                return true;
            default:
                return false;
        }
    }

    static JSONObject info(ContentResolver resolver, Uri uri, String name, long modifiedMs)
            throws Exception {
        return info(ImageSource.fromUri(resolver, uri), name, modifiedMs);
    }

    static JSONObject info(ImageSource src, String name, long modifiedMs)
            throws Exception {
        Exif exif;
        int rawWidth;
        int rawHeight;
        String headerCamera = null;

        if ("raf".equals(extension(name))) {
            RawEmbedded embedded = findRafEmbedded(src);
            if (embedded == null) throw new IOException("无法读取 RAF 内嵌预览");
            headerCamera = embedded.camera;
            byte[] head = readAt(src, embedded.offset, embedded.length,
                    INFO_PREFIX_BYTES);
            BitmapFactory.Options bounds = boundsOfBytes(head);
            if (bounds.outWidth <= 0 || bounds.outHeight <= 0) {
                if (head.length < embedded.length) {
                    head = readAt(src, embedded.offset, embedded.length,
                            MAX_EMBEDDED_BYTES);
                    bounds = boundsOfBytes(head);
                }
            }
            if (bounds.outWidth <= 0 || bounds.outHeight <= 0)
                throw new IOException("无法读取 RAW 预览尺寸");
            exif = exifOfBytes(head);
            rawWidth = bounds.outWidth;
            rawHeight = bounds.outHeight;
        } else {
            byte[] prefix = null;
            try { prefix = src.readRange(0, 262144); } catch (IOException ignored) { }
            BitmapFactory.Options bounds = prefix != null && prefix.length > 0 ? boundsOfBytes(prefix) : null;
            if (bounds != null && bounds.outWidth > 0 && bounds.outHeight > 0) {
                exif = exifOfBytes(prefix);
            } else {
                bounds = boundsOfStream(src);
                exif = exifOfStream(src);
            }
            rawWidth = bounds.outWidth;
            rawHeight = bounds.outHeight;
            // HEIF/RAW codecs unavailable on older releases may still expose
            // their dimensions in EXIF.
            if (rawWidth <= 0 || rawHeight <= 0) {
                rawWidth = exif.pixelWidth;
                rawHeight = exif.pixelHeight;
            }
            if (rawWidth <= 0 || rawHeight <= 0) throw new IOException("无法读取图片尺寸");
        }

        int orientation = normalizeOrientation(exif.orientation);
        boolean swap = orientation >= 5;
        String camera = clean(exif.camera);
        if (camera == null) camera = clean(headerCamera);
        String lens = clean(exif.lens);
        String film = clean(exif.film);
        String roll = clean(exif.roll);
        boolean fromExif = exif.taken != null;
        String date = formatDate(fromExif ? exif.taken : new Date(modifiedMs));

        JSONObject json = new JSONObject();
        json.put("preview","raf".equals(extension(name)));
        json.put("width", swap ? rawHeight : rawWidth);
        json.put("height", swap ? rawWidth : rawHeight);
        json.put("orientation", orientation);
        json.put("date", date);
        json.put("fromExif", fromExif);
        json.put("camera", camera == null ? JSONObject.NULL : camera);
        json.put("lens", lens == null ? JSONObject.NULL : lens);
        json.put("film", film == null ? JSONObject.NULL : film);
        json.put("roll", roll == null ? JSONObject.NULL : roll);
        json.put("location", exif.location == null ? JSONObject.NULL : exif.location);
        if (exif.hasRating) json.put("xmpRating", exif.rating);
        if (exif.tags != null && !exif.tags.isEmpty()) {
            org.json.JSONArray arr = new org.json.JSONArray();
            for (String t : exif.tags) arr.put(t);
            json.put("xmpTags", arr);
        }
        json.put("metaVersion", META_VERSION);
        return json;
    }

    static byte[] preview(ContentResolver resolver, Uri uri, String name, int edge)
            throws Exception {
        return preview(ImageSource.fromUri(resolver, uri), name, edge);
    }

    static byte[] preview(ImageSource src, String name, int edge)
            throws Exception {
        if (edge <= 0) throw new IllegalArgumentException("无效的预览尺寸");
        Bitmap bitmap = decode(src, name, edge, false);
        try {
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            int quality = edge > 512 ? 94 : 86;
            if (!bitmap.compress(Bitmap.CompressFormat.JPEG, quality, out))
                throw new IOException("无法编码预览");
            return out.toByteArray();
        } finally {
            bitmap.recycle();
        }
    }

    static void export(ContentResolver resolver, Uri uri, String name, JSONObject options,
                       OutputStream out) throws Exception {
        export(ImageSource.fromUri(resolver, uri), name, options, out, null);
    }

    static void export(ImageSource src, String name, JSONObject options,
                       OutputStream out) throws Exception {
        export(src, name, options, out, null);
    }

    static void export(ImageSource src, String name, JSONObject options,
                       OutputStream out, JSONObject meta) throws Exception {
        export(src, name, options, out, meta, 0);
    }

    static void export(ImageSource src, String name, JSONObject options,
                       OutputStream out, JSONObject meta, int frameIndex) throws Exception {
        if (out == null) throw new IllegalArgumentException("缺少导出位置");
        if (options == null) options = new JSONObject();

        int size = options.optInt("size", 2048);
        boolean original = size == 0;
        int quality = options.optInt("quality", original ? 100 : 95);
        int margin = options.optInt("margin", 6);
        int border = options.optInt("border", 0);
        String background = optionText(options, "background", "white");
        String borderAt = optionText(options, "borderAt", "photo");
        String format = optionText(options, "format", "jpg");
        String frameMode = optionText(options, "frameMode", "classic");
        boolean isFilm = "film".equals(frameMode);
        String filmStock = optionText(options, "filmStock", "auto");
        String filmFallback = optionText(options, "filmFallback", FilmCatalog.DEFAULT_FALLBACK_ID);
        String filmMount = optionText(options, "filmMount", "mounted");
        String filmNumbers = optionText(options, "filmNumbers", "auto");
        int filmStart = options.optInt("filmStart", 14);
        boolean filmNotch = options.optBoolean("filmNotch", false);

        boolean light = "white".equals(background);
        if (!(original || size == 1080 || size == 2048 || size == 4096) ||
                quality < 60 || quality > 100 ||
                margin < 0 || margin > 25 || border < 0 || border > 80 ||
                !(light || "black".equals(background)) ||
                !("photo".equals(borderAt) || "canvas".equals(borderAt)) ||
                !("jpg".equals(format) || "png".equals(format)) ||
                !("classic".equals(frameMode) || isFilm) ||
                !("mounted".equals(filmMount) || "raw".equals(filmMount)) ||
                !("auto".equals(filmNumbers) || "hide".equals(filmNumbers)) ||
                filmStart < 0 || filmStart > 99)
            throw new IllegalArgumentException("无效的相框设置，请重新选择");
        if (isFilm && ((!"auto".equals(filmStock) && FilmCatalog.findById(filmStock) == null) ||
                FilmCatalog.findById(filmFallback) == null))
            throw new IllegalArgumentException("无效的胶片边框型号，请重新选择");

        // design/frames.js hides the stroke on a black canvas and sends 0.
        if (!light || isFilm) border = 0;
        Bitmap photo = null;
        Bitmap frame = null;
        try {
            if (isFilm) {
                byte[] rafBytes = "raf".equals(extension(name)) ? rafJpeg(src) : null;
                BitmapFactory.Options bounds = rafBytes == null ? boundsOfStream(src) : boundsOfBytes(rafBytes);
                if (bounds.outWidth <= 0 || bounds.outHeight <= 0)
                    throw new IOException("无法读取原图尺寸，请选择固定尺寸");
                int rawOrient = normalizeOrientation((rafBytes == null ? exifOfStream(src) : exifOfBytes(rafBytes)).orientation);
                int srcW = rawOrient >= 5 ? bounds.outHeight : bounds.outWidth;
                int srcH = rawOrient >= 5 ? bounds.outWidth : bounds.outHeight;
                String recFilm = meta != null && !meta.isNull("film") ? meta.optString("film", null) : null;
                String recCam = meta != null && !meta.isNull("camera") ? meta.optString("camera", null) : null;
                FilmCatalog.Stock stock = FilmCatalog.resolveStock(recFilm, recCam, srcW, srcH, filmStock, filmFallback);
                FilmCatalog.Layout layout = FilmCatalog.measureCanvas(srcW, srcH, stock, size, margin, filmMount);
                if (layout == null || !layout.valid)
                    throw new IOException("原图画布过大，请减小边距或选择固定尺寸");
                int decodeOrient;
                if (original) {
                    photo = originalBitmap(src, rafBytes, bounds);
                    decodeOrient = rawOrient;
                } else {
                    int targetEdge = Math.min(Math.max(srcW, srcH), Math.max(layout.photoW, layout.photoH));
                    photo = decode(src, name, targetEdge, false);
                    decodeOrient = 1;
                }
                frame = FilmBorder.compose(photo, decodeOrient, layout, stock, background, filmMount,
                        !"hide".equals(filmNumbers), filmNotch, filmStart + frameIndex);
                photo.recycle();
                photo = null;
            } else {
                int orientation = 1;
                if (original) {
                    byte[] jpeg = "raf".equals(extension(name)) ? rafJpeg(src) : null;
                    BitmapFactory.Options bounds = jpeg == null ? boundsOfStream(src) : boundsOfBytes(jpeg);
                    if (bounds.outWidth <= 0 || bounds.outHeight <= 0)
                        throw new IOException("无法读取原图尺寸，请选择固定尺寸");
                    size = originalSize(Math.max(bounds.outWidth, bounds.outHeight), margin, border);
                    orientation = (jpeg == null ? exifOfStream(src) : exifOfBytes(jpeg)).orientation;
                    photo = originalBitmap(src, jpeg, bounds);
                } else {
                    int gap = (size * margin + 50) / 100;
                    photo = decode(src, name, size - 2 * (gap + border), true);
                }
                int width = orientation >= 5 ? photo.getHeight() : photo.getWidth();
                int height = orientation >= 5 ? photo.getWidth() : photo.getHeight();
                int x = (size - width) / 2;
                int y = (size - height) / 2;

                frame = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888);
                Canvas canvas = new Canvas(frame);
                canvas.drawColor(light ? Color.WHITE : Color.BLACK);
                if (border > 0 && light) {
                    Paint ink = new Paint();
                    ink.setColor(Color.BLACK);
                    if ("canvas".equals(borderAt)) {
                        canvas.drawRect(0, 0, size, size, ink);
                        ink.setColor(Color.WHITE);
                        canvas.drawRect(border, border, size - border, size - border, ink);
                    } else {
                        canvas.drawRect(x - border, y - border, x + width + border,
                                y + height + border, ink);
                        ink.setColor(Color.WHITE);
                        canvas.drawRect(x, y, x + width, y + height, ink);
                    }
                }
                Matrix placement = orientationMatrix(orientation, photo.getWidth(), photo.getHeight());
                placement.postTranslate(x, y);
                canvas.drawBitmap(photo, placement, null);
                photo.recycle();
                photo = null;
            }

            Bitmap.CompressFormat codec = "png".equals(format)
                    ? Bitmap.CompressFormat.PNG : Bitmap.CompressFormat.JPEG;
            // The caller owns out; flush what we write, never close it.
            if (!"png".equals(format) && meta != null) {
                ByteArrayOutputStream mem = new ByteArrayOutputStream(256 * 1024);
                if (!frame.compress(codec, quality, mem)) throw new IOException("无法编码相框图片");
                String cam = meta.isNull("camera") ? null : meta.optString("camera", null);
                String lens = meta.isNull("lens") ? null : meta.optString("lens", null);
                String film = meta.isNull("film") ? null : meta.optString("film", null);
                String roll = meta.isNull("roll") ? null : meta.optString("roll", null);
                String date = meta.isNull("date") ? null : meta.optString("date", null);
                boolean fromExif = meta.optBoolean("fromExif", false);
                JSONObject loc = meta.optJSONObject("location");
                Double lat = loc != null && loc.has("lat") ? loc.optDouble("lat") : null;
                Double lon = loc != null && loc.has("lon") ? loc.optDouble("lon") : null;
                int stars = meta.optInt("stars", 0);
                java.util.List<String> tagList = null;
                org.json.JSONArray rawTags = meta.optJSONArray("tags");
                if (rawTags != null && rawTags.length() > 0) {
                    tagList = new java.util.ArrayList<>(rawTags.length());
                    for (int ti = 0; ti < rawTags.length(); ti++) {
                        String tv = rawTags.optString(ti, null);
                        if (tv != null && !tv.isEmpty()) tagList.add(tv);
                    }
                }
                byte[] bytes = PhotoMetadata.injectFrameExif(mem.toByteArray(), cam, lens, film, date, fromExif, lat, lon, stars, tagList, roll);
                out.write(bytes);
                out.flush();
            } else {
                BufferedOutputStream buffered = new BufferedOutputStream(out, 64 * 1024);
                if (!frame.compress(codec, quality, buffered)) throw new IOException("无法编码相框图片");
                buffered.flush();
            }
        } finally {
            if (photo != null) photo.recycle();
            if (frame != null) frame.recycle();
        }
    }

    // ---- decoding ---------------------------------------------------------

    static int originalSize(int longest, int margin, int border) throws IOException {
        // Same final-canvas percentage as the fixed presets. Round one gap,
        // then mirror it to avoid losing a pixel on odd-sized photos.
        long framed = (long) longest + 2 * border;
        int denominator = 100 - 2 * margin;
        long gap = (framed * margin + denominator / 2) / denominator;
        long size = framed + 2 * gap;
        if (longest <= 0 || size > 12247) // floor(sqrt(150,000,000))
            throw new IOException("原图画布过大，请减小边距或选择固定尺寸");
        return (int) size;
    }

    private static byte[] rafJpeg(ImageSource src) throws IOException {
        RawEmbedded embedded = findRafEmbedded(src);
        if (embedded == null) throw new IOException("无法读取 RAF 内嵌预览");
        byte[] jpeg = readAt(src, embedded.offset, embedded.length, MAX_EMBEDDED_BYTES);
        if (jpeg.length != embedded.length) throw new IOException("RAF 内嵌预览不完整");
        if ((jpeg[0] & 0xFF) != 0xFF || (jpeg[1] & 0xFF) != 0xD8)
            throw new IOException("RAF 内嵌预览不是 JPEG");
        return jpeg;
    }

    // No preview cache, thumbnail fallback or reduced-resolution OOM retry.
    private static Bitmap originalBitmap(ImageSource src, byte[] jpeg,
                                         BitmapFactory.Options bounds) throws IOException {
        Bitmap image;
        if (jpeg != null) {
            image = BitmapFactory.decodeByteArray(jpeg, 0, jpeg.length, pixelOptions(1));
        } else {
            try (InputStream in = src.open()) {
                image = BitmapFactory.decodeStream(in, null, pixelOptions(1));
            }
        }
        if (image == null || image.getWidth() != bounds.outWidth || image.getHeight() != bounds.outHeight) {
            if (image != null) image.recycle();
            throw new IOException("无法读取原尺寸照片，请重新添加或选择固定尺寸");
        }
        return image;
    }

    static Bitmap decode(ImageSource src, String name, int edge,
                         boolean exact) throws Exception {
        if ("raf".equals(extension(name))) {
            byte[] jpeg = rafJpeg(src);
            BitmapFactory.Options bounds = boundsOfBytes(jpeg);
            if (bounds.outWidth <= 0 || bounds.outHeight <= 0)
                throw new IOException("无法读取 RAW 预览尺寸");
            Exif exif = exifOfBytes(jpeg);
            int sample = sampleSize(bounds.outWidth, bounds.outHeight, edge,
                    exact ? MAX_EXPORT_DECODE_PIXELS : MAX_PREVIEW_DECODE_PIXELS);
            Bitmap source = decodeBytes(jpeg, sample);
            if (source == null) throw new IOException("无法解码 RAF 内嵌预览");
            return finish(source, exif.orientation, edge, exact);
        }

        BitmapFactory.Options bounds = boundsOfStream(src);
        Exif exif = exifOfStream(src);
        if (bounds.outWidth > 0 && bounds.outHeight > 0) {
            int sample = sampleSize(bounds.outWidth, bounds.outHeight, edge,
                    exact ? MAX_EXPORT_DECODE_PIXELS : MAX_PREVIEW_DECODE_PIXELS);
            Bitmap source = decodeStream(src, sample);
            if (source != null) return finish(source, exif.orientation, edge, exact);
        }
        // DNG and some system RAW decoders expose only a thumbnail, or the
        // full image is damaged but the EXIF preview survived.
        Bitmap thumbnail = thumbnailOf(src);
        if (thumbnail != null) return finish(thumbnail, exif.orientation, edge, exact);
        if (bounds.outWidth <= 0 || bounds.outHeight <= 0)
            throw new IOException("无法读取图片尺寸");
        throw new IOException("无法解码图片");
    }

    // Scales (down for previews, exactly to edge for exports) and applies the
    // EXIF orientation in one draw, so only the decoded source and the result
    // coexist in memory.
    private static Bitmap finish(Bitmap source, int orientation, int edge, boolean exact) {
        int sourceWidth = source.getWidth();
        int sourceHeight = source.getHeight();
        long longest = Math.max(sourceWidth, sourceHeight);
        double scale = 1.0;
        if (exact || longest > edge) scale = (double) edge / longest;
        int scaledWidth = Math.max(1, (int) Math.round(sourceWidth * scale));
        int scaledHeight = Math.max(1, (int) Math.round(sourceHeight * scale));

        orientation = normalizeOrientation(orientation);
        if (orientation == 1 && scale == 1.0) return source;

        boolean swap = orientation >= 5;
        Bitmap result = Bitmap.createBitmap(
                swap ? scaledHeight : scaledWidth,
                swap ? scaledWidth : scaledHeight,
                Bitmap.Config.ARGB_8888);
        Canvas canvas = new Canvas(result);
        Paint paint = new Paint(Paint.FILTER_BITMAP_FLAG | Paint.DITHER_FLAG);
        Matrix matrix = orientationMatrix(orientation, sourceWidth, sourceHeight);
        if (scale != 1.0) matrix.postScale((float) scale, (float) scale);
        canvas.drawBitmap(source, matrix, paint);
        source.recycle();
        return result;
    }

    // Maps the stored pixel grid onto the upright image. Values are the three
    // rows of an android.graphics.Matrix, matching the WIC transforms used by
    // app/Photos.cs. Orientation 5..8 swap the output dimensions.
    static Matrix orientationMatrix(int orientation, int width, int height) {
        Matrix matrix = new Matrix();
        switch (orientation) {
            case 2: // mirror horizontally
                matrix.setValues(new float[]{-1, 0, width, 0, 1, 0, 0, 0, 1});
                break;
            case 3: // rotate 180
                matrix.setValues(new float[]{-1, 0, width, 0, -1, height, 0, 0, 1});
                break;
            case 4: // mirror vertically
                matrix.setValues(new float[]{1, 0, 0, 0, -1, height, 0, 0, 1});
                break;
            case 5: // transpose
                matrix.setValues(new float[]{0, 1, 0, 1, 0, 0, 0, 0, 1});
                break;
            case 6: // rotate 90 clockwise
                matrix.setValues(new float[]{0, -1, height, 1, 0, 0, 0, 0, 1});
                break;
            case 7: // transverse
                matrix.setValues(new float[]{0, -1, height, -1, 0, width, 0, 0, 1});
                break;
            case 8: // rotate 270 clockwise
                matrix.setValues(new float[]{0, 1, 0, -1, 0, width, 0, 0, 1});
                break;
            default: // 1, or an invalid value
                break;
        }
        return matrix;
    }

    private static Bitmap decodeStream(ImageSource src, int sample)
            throws IOException {
        int attempt = 0;
        while (true) {
            InputStream in = null;
            try {
                in = src.open();
                return BitmapFactory.decodeStream(in, null, pixelOptions(sample));
            } catch (OutOfMemoryError e) {
                // BitmapFactory only samples in powers of two. Step down once
                // or twice before giving up on a very large photograph.
                if (++attempt >= 3) throw e;
                sample *= 2;
            } finally {
                closeQuietly(in);
            }
        }
    }

    private static Bitmap decodeBytes(byte[] data, int sample) {
        int attempt = 0;
        while (true) {
            try {
                return BitmapFactory.decodeByteArray(data, 0, data.length,
                        pixelOptions(sample));
            } catch (OutOfMemoryError e) {
                if (++attempt >= 3) throw e;
                sample *= 2;
            }
        }
    }

    private static BitmapFactory.Options pixelOptions(int sample) {
        BitmapFactory.Options options = new BitmapFactory.Options();
        options.inSampleSize = Math.max(1, sample);
        options.inPreferredConfig = Bitmap.Config.ARGB_8888;
        options.inScaled = false;
        return options;
    }

    // Longest decoded side stays at or above edge, then memory use is capped.
    // The result can be slightly smaller than edge for extremely large files;
    // finish() then scales the last step smoothly.
    private static int sampleSize(int width, int height, int edge, long maxPixels) {
        long longest = Math.max(width, height);
        int sample = 1;
        while (sample < 1024 && longest / (sample * 2L) >= edge) sample *= 2;
        while (sample < 1024 && decodedPixels(width, height, sample) > maxPixels) sample *= 2;
        return sample;
    }

    private static long decodedPixels(int width, int height, int sample) {
        long w = (width + (long) sample - 1) / sample;
        long h = (height + (long) sample - 1) / sample;
        return w * h;
    }

    private static Bitmap thumbnailOf(ImageSource src) {
        InputStream in = null;
        try {
            in = src.open();
            ExifInterface exif = new ExifInterface(in);
            byte[] bytes = exif.getThumbnail();
            if (bytes == null || bytes.length < 4) return null;
            return BitmapFactory.decodeByteArray(bytes, 0, bytes.length);
        } catch (Exception ignored) {
            return null;
        } finally {
            closeQuietly(in);
        }
    }

    // ---- metadata ---------------------------------------------------------

    private static final class Exif {
        int orientation = 1;
        Date taken;
        String camera;
        String lens;
        String film;
        String roll;
        boolean hasRating;
        int rating;
        java.util.List<String> tags;
        JSONObject location;
        int pixelWidth;
        int pixelHeight;
    }

    private static Exif readExif(InputStream in) {
        Exif result = new Exif();
        try {
            ExifInterface exif = new ExifInterface(in);
            result.orientation = normalizeOrientation(
                    exif.getAttributeInt("Orientation", 1));
            result.camera = clean(exif.getAttribute("Model"));
            result.pixelWidth = exif.getAttributeInt("PixelXDimension", 0);
            result.pixelHeight = exif.getAttributeInt("PixelYDimension", 0);
            if (result.pixelWidth <= 0 || result.pixelHeight <= 0) {
                int width = exif.getAttributeInt("ImageWidth", 0);
                int height = exif.getAttributeInt("ImageLength", 0);
                if (width > 0 && height > 0) {
                    result.pixelWidth = width;
                    result.pixelHeight = height;
                }
            }
            String text = exif.getAttribute("DateTimeOriginal");
            if (text == null) text = exif.getAttribute("DateTimeDigitized");
            if (text == null) text = exif.getAttribute("DateTime");
            result.taken = parseExifDate(text);
            // The platform reader does not expose LensModel on every release;
            // unknown names simply return null.
            result.lens = combineLens(clean(exif.getAttribute("LensMake")), clean(exif.getAttribute("LensModel")));
            float[] point = new float[2];
            if (exif.getLatLong(point) && Math.abs(point[0]) <= 90 && Math.abs(point[1]) <= 180 &&
                    (point[0] != 0 || point[1] != 0) &&
                    ("N".equals(exif.getAttribute("GPSLatitudeRef")) || "S".equals(exif.getAttribute("GPSLatitudeRef"))) &&
                    ("E".equals(exif.getAttribute("GPSLongitudeRef")) || "W".equals(exif.getAttribute("GPSLongitudeRef"))))
                result.location = Library.json("lat",point[0],"lon",point[1]);
        } catch (Exception ignored) {
            // Metadata is optional; the file time still supplies a date.
        }
        return result;
    }

    static JSONObject readGear(ContentResolver resolver, Uri uri, String name) throws IOException {
        ImageSource src = ImageSource.fromUri(resolver, uri);
        Exif exif;
        if ("raf".equals(extension(name))) {
            RawEmbedded embedded = findRafEmbedded(src);
            if (embedded == null) return new JSONObject();
            exif = exifOfBytes(readAt(src, embedded.offset, embedded.length, 262144));
            if (exif.camera == null) exif.camera = clean(embedded.camera);
        } else {
            // Propagate failures opening an unredacted URI so the caller can retry
            // the normal URI for camera/lens metadata.
            try (InputStream in = src.open()) { exif = readExifWithLens(in); }
        }
        JSONObject out = Library.json("camera",exif.camera,"lens",exif.lens,"film",exif.film,"roll",exif.roll,"location",exif.location,"metaVersion",META_VERSION);
        try {
            if (exif.hasRating) out.put("xmpRating", exif.rating);
            if (exif.tags != null && !exif.tags.isEmpty()) {
                org.json.JSONArray arr = new org.json.JSONArray();
                for (String t : exif.tags) arr.put(t);
                out.put("xmpTags", arr);
            }
        } catch (org.json.JSONException ignored) { }
        return out;
    }

    // android.media.ExifInterface does not expose LensMake/LensModel, so read
    // the lens tags directly from the JPEG EXIF IFD.
    static String lensFromExif(byte[] data) {
        if (data == null || data.length < 4) return null;
        int tiff = -1;
        if ((data[0] & 0xFF) == 0xFF && (data[1] & 0xFF) == 0xD8) {
            int pos = 2;
            while (pos + 4 <= data.length && (data[pos] & 0xFF) == 0xFF) {
                while (pos < data.length && (data[pos] & 0xFF) == 0xFF) pos++;
                if (pos >= data.length) break;
                int marker = data[pos++] & 0xFF;
                if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
                if (marker == 0xD8 || marker == 0xD9 || marker == 0xDA || pos + 2 > data.length) break;
                int length = ((data[pos] & 0xFF) << 8) | (data[pos + 1] & 0xFF);
                if (length < 2 || pos + length > data.length) break;
                if (marker == 0xE1 && length >= 8 &&
                        data[pos + 2] == 'E' && data[pos + 3] == 'x' && data[pos + 4] == 'i' &&
                        data[pos + 5] == 'f' && data[pos + 6] == 0 && data[pos + 7] == 0) {
                    tiff = pos + 8;
                    break;
                }
                pos += length;
            }
        } else if (data[0] == 'I' && data[1] == 'I' || data[0] == 'M' && data[1] == 'M') {
            tiff = 0;
        }
        if (tiff < 0 || tiff + 8 > data.length) return null;
        boolean little;
        if (data[tiff] == 'I' && data[tiff + 1] == 'I') little = true;
        else if (data[tiff] == 'M' && data[tiff + 1] == 'M') little = false;
        else return null;
        if (uint16(data, tiff + 2, little) != 42) return null;
        long ifd0 = uint32(data, tiff + 4, little);
        if (ifd0 < 0) return null;
        String[] lens = new String[2];
        long exifIfd = readLensIfd(data, tiff, ifd0, little, lens);
        if (exifIfd >= 0) readLensIfd(data, tiff, exifIfd, little, lens);
        return combineLens(clean(lens[0]), clean(lens[1]));
    }

    private static long readLensIfd(byte[] data, int tiff, long ifd, boolean little, String[] lens) {
        long startLong = tiff + ifd;
        if (ifd < 0 || startLong < 0 || startLong > data.length - 2) return -1;
        int start = (int) startLong;
        int count = uint16(data, start, little);
        if (count < 0) return -1;
        long exifIfd = -1;
        for (int i = 0; i < count; i++) {
            long entryLong = (long) start + 2 + (long) i * 12;
            if (entryLong > data.length - 12) break;
            int entry = (int) entryLong;
            int tag = uint16(data, entry, little);
            if (tag == 0x8769) exifIfd = uint32(data, entry + 8, little);
            else if (tag == 0xA433) lens[0] = ascii(data, tiff, entry, little);
            else if (tag == 0xA434) lens[1] = ascii(data, tiff, entry, little);
        }
        return exifIfd;
    }

    private static String ascii(byte[] data, int tiff, int entry, boolean little) {
        long count = uint32(data, entry + 4, little);
        if (count <= 0 || count > 512) return null;
        long offset = count <= 4 ? entry + 8 : uint32(data, entry + 8, little);
        if (count > 4) offset = offset < 0 ? -1 : tiff + offset;
        if (offset < 0 || offset > data.length - count) return null;
        return new String(data, (int) offset, (int) count, StandardCharsets.ISO_8859_1);
    }

    private static int uint16(byte[] data, int at, boolean little) {
        if (at < 0 || at + 2 > data.length) return -1;
        int a = data[at] & 0xFF, b = data[at + 1] & 0xFF;
        return little ? a | (b << 8) : (a << 8) | b;
    }

    private static long uint32(byte[] data, int at, boolean little) {
        if (at < 0 || at + 4 > data.length) return -1;
        long a = data[at] & 0xFF, b = data[at + 1] & 0xFF, c = data[at + 2] & 0xFF, d = data[at + 3] & 0xFF;
        return little ? a | (b << 8) | (c << 16) | (d << 24) : (a << 24) | (b << 16) | (c << 8) | d;
    }

    private static String combineLens(String make, String model) {
        if (model == null) return null;
        if (make == null || model.toLowerCase(Locale.US).contains(make.toLowerCase(Locale.US))) return model;
        String upper = model.toUpperCase(Locale.US);
        for (String prefix : new String[]{"FE ", "E ", "XF", "XC", "GF", "RF", "EF", "NIKKOR", "LUMIX", "LEICA", "IPHONE", "PIXEL", "ZEISS", "SIGMA", "TAMRON", "VILTROX"}) {
            if (upper.startsWith(prefix)) return model;
        }
        return make + " " + model;
    }

    private static Exif readExifWithLens(InputStream raw) throws IOException {
        byte[] prefix = new byte[262144];
        int size = 0;
        while (size < prefix.length) {
            int n = raw.read(prefix, size, prefix.length - size);
            if (n < 0) break;
            size += n;
        }
        Exif exif;
        try (InputStream full = new SequenceInputStream(new ByteArrayInputStream(prefix, 0, size), raw)) {
            exif = readExif(full);
        }
        byte[] head = size == prefix.length ? prefix : Arrays.copyOf(prefix, size);
        if (exif.lens == null) exif.lens = lensFromExif(head);
        PhotoMetadata.XmpGear xmp = PhotoMetadata.readJpegXmp(head);
        exif.film = xmp.hasFilm ? xmp.film : null;
        exif.roll = xmp.hasRoll ? xmp.roll : null;
        if (xmp.hasRating) { exif.hasRating = true; exif.rating = xmp.rating; }
        if (xmp.hasTags) exif.tags = xmp.tags;
        return exif;
    }

    private static Exif exifOfStream(ImageSource src) {
        InputStream in = null;
        try {
            in = src.open();
            return readExifWithLens(in);
        } catch (Exception ignored) {
            return new Exif();
        } finally {
            closeQuietly(in);
        }
    }

    private static Exif exifOfBytes(byte[] data) {
        Exif exif = readExif(new ByteArrayInputStream(data));
        if (exif.lens == null) exif.lens = lensFromExif(data);
        PhotoMetadata.XmpGear xmp = PhotoMetadata.readJpegXmp(data);
        exif.film = xmp.hasFilm ? xmp.film : null;
        exif.roll = xmp.hasRoll ? xmp.roll : null;
        if (xmp.hasRating) { exif.hasRating = true; exif.rating = xmp.rating; }
        if (xmp.hasTags) exif.tags = xmp.tags;
        return exif;
    }

    private static Date parseExifDate(String value) {
        if (value == null) return null;
        String text = value.trim();
        // Some writers append subseconds or a UTC offset; the wall clock is
        // the first 19 characters.
        if (text.length() > DATE_TAG_FORMAT.length())
            text = text.substring(0, DATE_TAG_FORMAT.length());
        if (text.length() != DATE_TAG_FORMAT.length()) return null;
        SimpleDateFormat format = new SimpleDateFormat(DATE_TAG_FORMAT, Locale.US);
        format.setLenient(false);
        try {
            return format.parse(text);
        } catch (ParseException e) {
            return null;
        }
    }

    private static String formatDate(Date date) {
        return new SimpleDateFormat(DATE_OUTPUT_FORMAT, Locale.US).format(date);
    }

    // JSONObject.optString turns an explicit JSON null into "null"; the
    // framing UI may send null for an unset choice.
    private static String optionText(JSONObject options, String key, String fallback) {
        if (!options.has(key) || options.isNull(key)) return fallback;
        String value = options.optString(key, fallback);
        return value == null ? fallback : value;
    }

    private static int normalizeOrientation(int value) {
        return value >= 1 && value <= 8 ? value : 1;
    }

    private static String clean(String value) {
        if (value == null) return null;
        String text = value.replace('\0', ' ').trim().replaceAll("\\s{2,}", " ");
        if (text.isEmpty() || text.replace("-", "").isEmpty()
                || "unknown".equalsIgnoreCase(text) || "n/a".equalsIgnoreCase(text)) return null;
        return text;
    }

    // ---- Fujifilm RAF -----------------------------------------------------

    private static final class RawEmbedded {
        final long offset;
        final int length;
        final String camera;

        RawEmbedded(long offset, int length, String camera) {
            this.offset = offset;
            this.length = length;
            this.camera = camera;
        }
    }

    // Only the 108-byte directory is read here. The offset/length pair is
    // checked for sanity and the JPEG payload for the SOI marker; the RAW
    // sensor data is never read.
    private static RawEmbedded findRafEmbedded(ImageSource src) {
        InputStream in = null;
        try {
            byte[] header = src.readRange(0, RAF_HEADER);
            if (header == null) {
                in = src.open();
                header = new byte[RAF_HEADER];
                if (!readFully(in, header, 0, header.length)) return null;
            } else if (header.length < RAF_HEADER) {
                return null;
            }
            for (int i = 0; i < RAF_MAGIC.length; i++)
                if (header[i] != RAF_MAGIC[i]) return null;
            long offset = uint32(header, RAF_JPEG_OFFSET);
            long length = uint32(header, RAF_JPEG_LENGTH);
            if (length < 2 || length > MAX_EMBEDDED_BYTES || offset < RAF_HEADER) return null;
            return new RawEmbedded(offset, (int) length, readCamera(header));
        } catch (IOException e) {
            return null;
        } finally {
            closeQuietly(in);
        }
    }

    private static long uint32(byte[] data, int at) {
        return ((long) (data[at] & 0xFF) << 24)
                | ((long) (data[at + 1] & 0xFF) << 16)
                | ((long) (data[at + 2] & 0xFF) << 8)
                | (data[at + 3] & 0xFF);
    }

    private static String readCamera(byte[] header) {
        int start = RAF_CAMERA_OFFSET;
        int limit = start + RAF_CAMERA_LENGTH;
        int stop = start;
        while (stop < limit && header[stop] != 0) {
            int value = header[stop] & 0xFF;
            if (value < 0x20 || value > 0x7E) return null;
            stop++;
        }
        if (stop == start) return null;
        String camera = new String(header, start, stop - start, StandardCharsets.US_ASCII);
        return clean(camera);
    }

    // ---- streams ----------------------------------------------------------

    private static BitmapFactory.Options boundsOfStream(ImageSource src)
            throws IOException {
        BitmapFactory.Options options = new BitmapFactory.Options();
        options.inJustDecodeBounds = true;
        InputStream in = null;
        try {
            in = src.open();
            BitmapFactory.decodeStream(in, null, options);
        } finally {
            closeQuietly(in);
        }
        return options;
    }

    private static BitmapFactory.Options boundsOfBytes(byte[] data) {
        BitmapFactory.Options options = new BitmapFactory.Options();
        options.inJustDecodeBounds = true;
        if (data != null && data.length > 0)
            BitmapFactory.decodeByteArray(data, 0, data.length, options);
        return options;
    }

    // Reads [offset, offset+min(length, limit)) without seeking past the end.
    private static byte[] readAt(ImageSource src, long offset, int length,
                                 int limit) throws IOException {
        int want = Math.min(length, limit);
        byte[] ranged = src.readRange(offset, want);
        if (ranged != null) return ranged;
        InputStream in = null;
        try {
            in = src.open();
            skipFully(in, offset);
            byte[] data = new byte[want];
            int read = 0;
            while (read < want) {
                int count = in.read(data, read, want - read);
                if (count <= 0) break;
                read += count;
            }
            return read == want ? data : Arrays.copyOf(data, read);
        } finally {
            closeQuietly(in);
        }
    }

    private static boolean readFully(InputStream in, byte[] buffer, int offset, int length)
            throws IOException {
        int read = 0;
        while (read < length) {
            int count = in.read(buffer, offset + read, length - read);
            if (count <= 0) return false;
            read += count;
        }
        return true;
    }

    private static void skipFully(InputStream in, long count) throws IOException {
        byte[] buffer = null;
        while (count > 0) {
            long skipped = in.skip(count);
            if (skipped > 0) {
                count -= skipped;
                continue;
            }
            if (buffer == null) buffer = new byte[8192];
            int read = in.read(buffer, 0, (int) Math.min(buffer.length, count));
            if (read <= 0) throw new IOException("图片文件不完整");
            count -= read;
        }
    }

    private static void closeQuietly(InputStream in) {
        if (in == null) return;
        try {
            in.close();
        } catch (IOException ignored) {
        }
    }

    private static String extension(String name) {
        if (name == null) return "";
        int dot = name.lastIndexOf('.');
        return dot < 0 ? "" : name.substring(dot + 1).toLowerCase(Locale.US);
    }
}
