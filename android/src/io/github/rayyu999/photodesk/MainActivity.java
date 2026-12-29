package io.github.rayyu999.photodesk;

import android.app.Activity;
import android.content.*;
import android.graphics.Color;
import android.net.Uri;
import android.os.*;
import android.provider.Settings;
import android.provider.DocumentsContract;
import android.view.View;
import android.view.WindowInsets;
import android.widget.FrameLayout;
import android.webkit.*;
import java.io.*;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicBoolean;
import org.json.*;

public final class MainActivity extends Activity {
    private static final String ORIGIN = "https://photodesk.invalid";
    private static final int FOLDER = 1, FILES = 2, OUTPUT = 3, ALBUM = 4, LOCATION = 5;
    private final ExecutorService work = Executors.newSingleThreadExecutor();
    private final ExecutorService network = Executors.newSingleThreadExecutor();
    private final ExecutorService updateDl = Executors.newSingleThreadExecutor();
    private final ExecutorService nasNet = Executors.newSingleThreadExecutor();
    private final ExecutorService editorExec = Executors.newSingleThreadExecutor();
    private final Semaphore decoders = new Semaphore(2);
    private WebView web;
    private WebMessagePort port;
    private Library library;
    private LanDiscovery discovery;
    private ExternalEditors editors;
    private JSONObject exporting;
    private Uri chosen;
    private int grants;
    private boolean picking, checking, ready, requesting, resumed, downloadingUpdate, pendingApkInstall;
    private final AtomicBoolean cancelUpdate = new AtomicBoolean();
    private volatile boolean closed;
    private final Updates updates = new Updates();

    static FrameLayout safeViewport(View content) {
        // WebView padding does not constrain its HTML viewport. Lay out the entire
        // child inside the safe area instead, including fixed bars and dialogs.
        FrameLayout viewport = new FrameLayout(content.getContext());
        viewport.setBackgroundColor(Color.rgb(250,250,250));
        viewport.addView(content, new FrameLayout.LayoutParams(-1,-1));
        if (Build.VERSION.SDK_INT >= 30) {
            viewport.setOnApplyWindowInsetsListener((v, insets) -> {
                android.graphics.Insets b = insets.getInsets(WindowInsets.Type.systemBars()
                    | WindowInsets.Type.displayCutout() | WindowInsets.Type.ime());
                v.setPadding(b.left, b.top, b.right, b.bottom);
                return WindowInsets.CONSUMED;
            });
        }
        return viewport;
    }

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        library = new Library(getApplicationContext(), this::post);
        discovery = new LanDiscovery(getApplicationContext());
        editors = new ExternalEditors(getApplicationContext());
        web = new WebView(this);
        web.setBackgroundColor(Color.rgb(250,250,250));
        if (Build.VERSION.SDK_INT >= 30) getWindow().setDecorFitsSystemWindows(false);
        FrameLayout viewport = safeViewport(web);
        setContentView(viewport);
        viewport.requestApplyInsets();
        WebSettings settings = web.getSettings();
        settings.setJavaScriptEnabled(true);
        settings.setDomStorageEnabled(true);
        settings.setAllowFileAccess(false);
        settings.setAllowContentAccess(false);
        settings.setCacheMode(WebSettings.LOAD_DEFAULT);
        settings.setUserAgentString(settings.getUserAgentString()+" PhotoDesk/Android (+https://github.com/rayyu999/photo-desk)");
        settings.setGeolocationEnabled(false);
        settings.setSupportMultipleWindows(false);
        web.setWebViewClient(new WebViewClient() {
            @Override public boolean shouldOverrideUrlLoading(WebView v, WebResourceRequest request) { return true; }
            @Override public WebResourceResponse shouldInterceptRequest(WebView v, WebResourceRequest request) {
                if (!closed && !request.isForMainFrame() && "GET".equals(request.getMethod()) &&
                    request.getUrl().toString().matches("https://tile\\.openstreetmap\\.org/[0-9]{1,2}/[0-9]{1,6}/[0-9]{1,6}\\.png"))
                    return null;
                return resource(request.getUrl());
            }
            @Override public void onPageFinished(WebView v, String url) {
                if (closed || !(ORIGIN + "/").equals(url) || port != null) return;
                WebMessagePort[] channel = v.createWebMessageChannel();
                port = channel[0];
                port.setWebMessageCallback(new WebMessagePort.WebMessageCallback() {
                    @Override public void onMessage(WebMessagePort p, WebMessage message) {
                        if (!closed) receive(message.getData());
                    }
                });
                v.postWebMessage(new WebMessage("PhotoDesk", new WebMessagePort[]{channel[1]}), Uri.parse(ORIGIN));
            }
        });
        web.loadUrl(ORIGIN + "/");
    }

    private WebResourceResponse resource(Uri uri) {
        try {
            if (!closed && "https".equals(uri.getScheme()) && "photodesk.invalid".equals(uri.getAuthority())) {
                List<String> parts = uri.getPathSegments();
                if (parts.size() <= 1) {
                    String file = parts.isEmpty() ? "index.html" : parts.get(0);
                    if (file.matches("[a-z-]+\\.(html|js|css)")) {
                        String type = file.endsWith(".js") ? "text/javascript" : file.endsWith(".css") ? "text/css" : "text/html";
                        return new WebResourceResponse(type, "UTF-8", 200, "OK",
                            Collections.singletonMap("Content-Security-Policy", "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: https://tile.openstreetmap.org; base-uri 'none'; frame-src 'none'"),
                            getAssets().open(file));
                    }
                } else if (parts.size() == 3 && ("thumb".equals(parts.get(0)) || "large".equals(parts.get(0)))) {
                    decoders.acquire();
                    try {
                        InputStream data = library.preview(parts.get(1), parts.get(2), "large".equals(parts.get(0)));
                        return new WebResourceResponse("image/jpeg", null, 200, "OK",
                                Collections.singletonMap("Cache-Control", "no-store"), data);
                    } finally { decoders.release(); }
                }
            }
        } catch (Exception ignored) { /* The gallery supplies an offline / unsupported indicator. */ }
        return new WebResourceResponse("text/plain","UTF-8",404,"Not Found",null,null);
    }

    private void post(String type, Object data) {
        if (closed) return;
        String payload = Library.json("type", type, "data", data).toString();
        runOnUiThread(() -> {
            if (!closed && port != null) port.postMessage(new WebMessage(payload));
        });
    }

    private void receive(String text) {
        try {
            JSONObject msg = new JSONObject(text);
            String action = msg.getString("action");
            switch (action) {
                case "ready":
                    if (!ready) {
                        ready = true;
                        work.execute(() -> library.receive(action, msg));
                    }
                    break;
                case "locationAccess":
                    if (requesting || picking || Build.VERSION.SDK_INT < 29 || !SystemAlbum.canRead(this)) break;
                    if (SystemAlbum.locationGranted(this)) work.execute(library::refreshAlbum);
                    else if (getSharedPreferences("album",0).getBoolean("locationBlocked",false))
                        startActivity(new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:" + getPackageName())));
                    else {
                        requesting = true;
                        requestPermissions(new String[]{android.Manifest.permission.ACCESS_MEDIA_LOCATION}, LOCATION);
                    }
                    break;
                case "albumAccess":
                    if (requesting || picking) break;
                    if (SystemAlbum.blocked(this)) {
                        startActivity(new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                            Uri.parse("package:" + getPackageName())));
                    } else {
                        requesting = true;
                        requestPermissions(SystemAlbum.permissions(), ALBUM);
                    }
                    break;
                case "choose": picker(FOLDER); break;
                case "import":
                    if (chosen == null) throw new IOException("请重新选择文件夹");
                    Uri tree = chosen;
                    getContentResolver().takePersistableUriPermission(tree, grants);
                    chosen = null;
                    work.execute(() -> library.scan(tree, msg.optBoolean("recursive",true)));
                    break;
                case "pickFrames": picker(FILES); break;
                case "setFrameFolder":
                    if ("pick".equals(msg.optString("mode"))) chooseOutput(msg);
                    else work.execute(()->library.configureOutput(msg,null));
                    break;
                case "exportFrames":
                case "exportContactSheet":
                    Uri output=library.outputs.current();
                    if (output==null || msg.optBoolean("chooseFolder")) chooseOutput(msg);
                    else if ("exportContactSheet".equals(action)) work.execute(()->library.exportContactSheet(output,msg));
                    else work.execute(()->library.export(output,msg));
                    break;
                case "stopFrames": library.stopFrames = true; break;
                case "stop": library.stopScan = true; break;
                case "checkUpdate":
                    if (!checking && !downloadingUpdate) {
                        checking = true;
                        network.execute(() -> {
                            JSONObject result = updates.check(getApplicationContext(), msg.optBoolean("includePrerelease", false));
                            runOnUiThread(() -> { checking = false; post("updateResult", result); });
                        });
                    }
                    break;
                case "downloadUpdate":
                    if (!downloadingUpdate) {
                        downloadingUpdate = true;
                        cancelUpdate.set(false);
                        updateDl.execute(() -> {
                            JSONObject result = updates.download(getApplicationContext(),
                                event -> { if (!closed) post("updateDownload", event); },
                                cancelUpdate);
                            runOnUiThread(() -> {
                                downloadingUpdate = false;
                                if (closed) return;
                                post("updateDownload", result);
                                if ("ready".equals(result.optString("state"))) triggerApkInstall();
                            });
                        });
                    }
                    break;
                case "cancelDownload":
                    cancelUpdate.set(true);
                    break;
                case "installUpdate":
                    runOnUiThread(this::triggerApkInstall);
                    break;
                case "mapLicense":
                    try { startActivity(new Intent(Intent.ACTION_VIEW,Uri.parse("https://www.openstreetmap.org/copyright"))); }
                    catch (ActivityNotFoundException e) { post("message","请先安装浏览器"); }
                    break;
                case "openRelease":
                    try { startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse(updates.link))); }
                    catch (ActivityNotFoundException e) { post("releaseError","请先安装浏览器。"); }
                    break;
                case "nasOpen":
                    nasNet.execute(() -> library.receive("nasList", msg));
                    discovery.start((devices, scanning) -> post("nasDiscovered", Library.json("devices", devices, "scanning", scanning)));
                    break;
                case "nasDiscover":
                    discovery.start((devices, scanning) -> post("nasDiscovered", Library.json("devices", devices, "scanning", scanning)));
                    break;
                case "nasStopDiscover":
                    discovery.stop();
                    break;
                case "nasSaveAndBrowse": case "nasBrowse": case "nasDeleteServer":
                    nasNet.execute(() -> library.receive(action, msg));
                    break;
                case "nasImport":
                    discovery.stop();
                    work.execute(() -> library.receive(action, msg));
                    break;
                case "listEditors":
                    editorExec.execute(() -> post("editorsList", editors.listPayload()));
                    break;
                case "cancelEditor":
                    library.stopEditor = true;
                    break;
                case "openEditor":
                    editorExec.execute(() -> handleOpenEditor(msg));
                    break;
                default: work.execute(() -> library.receive(action, msg));
            }
        } catch (Exception e) { post("error","请在系统文件管理器中重新授权文件夹。"); }
    }

    @Override public void onRequestPermissionsResult(int code, String[] names, int[] results) {
        super.onRequestPermissionsResult(code, names, results);
        if (code == LOCATION) {
            requesting = false;
            boolean denied = !SystemAlbum.locationGranted(this);
            getSharedPreferences("album",MODE_PRIVATE).edit().putBoolean("locationBlocked",denied &&
                !shouldShowRequestPermissionRationale(android.Manifest.permission.ACCESS_MEDIA_LOCATION)).apply();
            if (!closed && resumed) work.execute(library::refreshAlbum);
            return;
        }
        if (code != ALBUM) return;
        requesting = false;
        if (closed) return;
        boolean blocked = !SystemAlbum.canRead(this) && !shouldShowRequestPermissionRationale(SystemAlbum.permissions()[0]);
        getSharedPreferences("album",MODE_PRIVATE).edit().putBoolean("blocked",blocked)
            .putBoolean("asked",true).apply();
        // If the system paused this activity the subsequent resume will reload it.
        if (resumed) work.execute(library::refreshAlbum);
    }

    @Override protected void onPause() {
        resumed = false;
        if (discovery != null) discovery.stop();
        super.onPause();
    }

    @Override protected void onResume() {
        super.onResume();
        resumed = true;
        if (pendingApkInstall && !closed) {
            pendingApkInstall = false;
            if (Build.VERSION.SDK_INT < 26 || getPackageManager().canRequestPackageInstalls()) {
                triggerApkInstall();
            }
        }
        // The selected set can change even if the permission still says "partial".
        if (ready && !requesting && !closed) work.execute(library::refreshAlbum);
    }

    private void triggerApkInstall() {
        if (closed) return;
        Intent intent = updates.installIntent();
        if (intent == null) {
            post("releaseError", "安装包不可用，请重新下载。");
            return;
        }
        if (Build.VERSION.SDK_INT >= 26 && !getPackageManager().canRequestPackageInstalls()) {
            pendingApkInstall = true;
            post("releaseError", "请在系统设置中允许 Photo Desk 安装未知应用，返回后将自动继续安装。");
            try {
                startActivity(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                    Uri.parse("package:" + getPackageName())));
            } catch (ActivityNotFoundException e) {
                pendingApkInstall = false;
                post("releaseError", "无法打开系统安装权限设置，请在系统设置中允许本应用安装未知应用。");
            }
            return;
        }
        try {
            startActivity(intent);
        } catch (Exception e) {
            post("releaseError", "无法启动系统安装程序，请稍后重试或前往 GitHub 手动下载。");
        }
    }

    private void chooseOutput(JSONObject job) {
        if (picking) return;
        exporting=job;
        picker(OUTPUT);
    }
    private void picker(int kind) {
        if (picking) return;
        Intent intent = new Intent(kind == FILES ? Intent.ACTION_OPEN_DOCUMENT : Intent.ACTION_OPEN_DOCUMENT_TREE);
        if (kind == FILES) {
            intent.addCategory(Intent.CATEGORY_OPENABLE).setType("*/*").putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true);
        }
        if (kind==OUTPUT && library.outputs.initial()!=null)
            intent.putExtra(DocumentsContract.EXTRA_INITIAL_URI,Documents.root(library.outputs.initial()));
        intent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_WRITE_URI_PERMISSION
                | Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION);
        try { startActivityForResult(intent,kind); picking = true; }
        catch (ActivityNotFoundException e) {
            exporting=null;
            if (kind == FOLDER) post("error","系统文件选择器不可用。");
            else post("frameResult", Library.json("issues",new JSONArray().put(Library.json("reason","系统文件选择器不可用"))));
        }
    }

    @Override protected void onActivityResult(int request, int result, Intent data) {
        super.onActivityResult(request, result, data);
        picking = false;
        if (result != RESULT_OK || data == null || request==OUTPUT && data.getData()==null) {
            if (request != FOLDER) post("frameResult", Library.json("dismissed",true));
            exporting = null;
            return;
        }
        Uri uri = data.getData();
        if (request == FOLDER) {
            chosen = uri;
            grants = data.getFlags() & (Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_WRITE_URI_PERMISSION);
            work.execute(() -> library.chosen(uri));
        } else if (request == FILES) {
            Set<Uri> files = new LinkedHashSet<>();
            ClipData clip = data.getClipData();
            if (clip != null) for (int i=0; i<clip.getItemCount(); i++) files.add(clip.getItemAt(i).getUri());
            if (uri != null) files.add(uri);
            files.remove(null);
            work.execute(() -> library.addFrames(files));
        } else if (request == OUTPUT && exporting != null) {
            JSONObject job = exporting;
            exporting = null;
            if ("setFrameFolder".equals(job.optString("action"))) work.execute(()->library.configureOutput(job,uri));
            else if ("exportContactSheet".equals(job.optString("action"))) work.execute(() -> library.exportContactSheet(uri, job));
            else work.execute(() -> library.export(uri, job));
        }
    }

    @Override public void onBackPressed() {
        web.evaluateJavascript("window.photoDeskBack && window.photoDeskBack()", answer -> {
            if (!"true".equals(answer)) finish();
        });
    }

    private void handleOpenEditor(JSONObject msg) {
        String editorId = msg.optString("editorId");
        JSONArray items = msg.optJSONArray("items");
        if (items == null || items.length() == 0) {
            post("editorResult", Library.json("ok", false, "launched", 0, "skipped", 0,
                "issues", new JSONArray(), "error", "请先选择照片"));
            return;
        }
        String editorName = "系统分享";
        if (!"systemShare".equals(editorId)) {
            ExternalEditors.AppTarget target = editors.find(editorId);
            if (target == null) {
                post("editorResult", Library.json("ok", false, "launched", 0, "skipped", 0,
                    "issues", new JSONArray(), "error", "未找到该修图软件，可能已卸载"));
                return;
            }
            editorName = target.name;
            if (items.length() > 1 && !target.supportsMultiple()) {
                post("editorResult", Library.json("ok", false, "launched", 0, "skipped", 0,
                    "issues", new JSONArray(), "editorName", target.name,
                    "error", target.name + " 仅支持单张接收，请单选照片或改用支持批量导入的修图软件"));
                return;
            }
        }
        Library.StagedBatch batch = library.stageForEditor(items);
        if (batch.cancelled) {
            post("editorResult", Library.json("ok", false, "launched", 0, "skipped", batch.issues.length(),
                "issues", batch.issues, "cancelled", true, "editorName", editorName,
                "lastEditorId", editors.lastEditorId()));
            return;
        }
        if (batch.uris.isEmpty()) {
            post("editorResult", Library.json("ok", false, "launched", 0, "skipped", batch.issues.length(),
                "issues", batch.issues, "editorName", editorName,
                "error", "所选照片离线或已变化，请刷新图库后重试"));
            return;
        }
        final String finalName = editorName;
        final Intent intent;
        try {
            intent = editors.buildIntent(editorId, batch.uris, batch.names);
        } catch (Exception e) {
            post("editorResult", Library.json("ok", false, "launched", 0, "skipped", batch.issues.length(),
                "issues", batch.issues, "editorName", finalName, "error", e.getMessage()));
            return;
        }
        runOnUiThread(() -> {
            if (closed) return;
            try {
                startActivity(intent);
                if (editorId.startsWith("pkg:")) editors.rememberLast(editorId);
                post("editorResult", Library.json("ok", true, "launched", batch.uris.size(),
                    "skipped", batch.issues.length(), "issues", batch.issues,
                    "editorName", finalName, "lastEditorId", editors.lastEditorId()));
            } catch (Exception e) {
                post("editorResult", Library.json("ok", false, "launched", 0, "skipped", batch.issues.length(),
                    "issues", batch.issues, "editorName", finalName,
                    "error", "无法打开 " + finalName + "，请确认应用已正确安装。"));
            }
        });
    }

    @Override protected void onDestroy() {
        closed = true;
        cancelUpdate.set(true);
        if (discovery != null) discovery.stop();
        library.stopScan = library.stopFrames = library.stopEditor = true;
        if (port != null) port.close();
        web.destroy();
        work.execute(library::close);
        work.shutdown();
        network.shutdownNow();
        updateDl.shutdownNow();
        nasNet.shutdownNow();
        editorExec.shutdownNow();
        super.onDestroy();
    }
}
