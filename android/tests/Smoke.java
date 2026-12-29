package io.github.rayyu999.photodesk;

import android.app.Activity;
import android.content.ContentValues;
import android.provider.MediaStore.Images.Media;
import android.os.Build;
import android.graphics.*;
import android.net.Uri;
import android.os.Bundle;
import android.provider.DocumentsContract;
import android.view.View;
import android.view.WindowInsets;
import android.widget.FrameLayout;
import android.util.Log;
import java.io.*;
import java.nio.ByteBuffer;
import java.nio.file.Files;
import java.util.*;
import org.json.*;
import static io.github.rayyu999.photodesk.Library.json;

public final class Smoke extends Activity implements Library.Host {
    private static final String TAG="PhotoDeskSmoke";
    private JSONObject result, snapshot;
    private Library lib;

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        if(Build.VERSION.SDK_INT>=30){
            try { insets(); }
            catch(Throwable e) { Log.e(TAG,"FAIL",e);finish();return; }
        }
        new Thread(()->{
            try { runTests(); Log.i(TAG,"PASS all"); }
            catch(Throwable e) { Log.e(TAG,"FAIL",e); }
            finally { if(lib!=null)lib.close(); runOnUiThread(this::finish); }
        }).start();
    }
    private void insets() {
        View page=new View(this);
        FrameLayout viewport=MainActivity.safeViewport(page);
        WindowInsets bars=new WindowInsets.Builder()
            .setInsets(WindowInsets.Type.statusBars(),Insets.of(0,36,0,0))
            .setInsets(WindowInsets.Type.navigationBars(),Insets.of(0,0,0,36)).build();
        viewport.dispatchApplyWindowInsets(bars);
        viewport.dispatchApplyWindowInsets(bars);
        layout(viewport,540,1080);
        expect(page.getTop()==36 && page.getBottom()==1044,"page between status and gesture bars, no double padding");
        viewport.dispatchApplyWindowInsets(new WindowInsets.Builder()
            .setInsets(WindowInsets.Type.displayCutout(),Insets.of(68,0,0,0))
            .setInsets(WindowInsets.Type.navigationBars(),Insets.of(0,0,40,0))
            .setInsets(WindowInsets.Type.ime(),Insets.of(0,0,0,240)).build());
        layout(viewport,1080,540);
        expect(page.getLeft()==68 && page.getTop()==0 && page.getRight()==1040 &&
            page.getBottom()==300,"rotation, display cutout, side navigation and keyboard");
    }
    private void layout(View v,int w,int h) {
        v.measure(View.MeasureSpec.makeMeasureSpec(w,View.MeasureSpec.EXACTLY),
                  View.MeasureSpec.makeMeasureSpec(h,View.MeasureSpec.EXACTLY));
        v.layout(0,0,w,h);
    }
    @Override public void post(String type,Object data) {
        if("library".equals(type))snapshot=(JSONObject)data;
        if("error".equals(type))throw new AssertionError(data);
        if(type.equals("binResult")||type.equals("frameResult")||type.equals("frameInfo")||type.equals("editResult")||type.equals("done"))
            result=(JSONObject)data;
    }
    private void expect(boolean ok,String what) {
        if(!ok)throw new AssertionError(what+" "+result);
        Log.i(TAG,"PASS "+what);
    }
    private void start() {
        lib=new Library(getApplicationContext(),this);
        lib.receive("ready",json());
    }
    private void action(String name,JSONObject args,int count) throws Exception {
        result=null;
        lib.receive(name,args);
        expect(result!=null&&result.getInt("count")==count,name+" "+count);
    }
    private Uri tree(File dir){ return DocumentsContract.buildTreeDocumentUri(Fixtures.AUTH,dir.getName()); }
    private void runTests() throws Exception {
        if(!getPackageName().endsWith(".tests"))throw new AssertionError();
        expect(Updates.compare("0.19.0-rc2","0.19.0-rc1")>0,"prerelease order");
        expect(Updates.compare("0.19.0-rc10","0.19.0-rc2")>0,"prerelease numeric order");
        expect(Updates.compare("0.19.0","0.19.0-rc2")>0,"stable above prerelease");
        expect(Updates.compare("0.19.0-rc1","0.19.0")<0,"prerelease below stable");
        expect(Updates.compare("0.20.0-rc1","0.19.0")>0,"next minor prerelease above stable");
        expect(Updates.parseVersion("0.19.0-rc2")!=null&&Updates.parseVersion("01.2.3")==null,"version validation");
        deleteDatabase("photos.db");
        File folder=Files.createTempDirectory(getFilesDir().toPath(),"input").toFile();
        File output=Files.createTempDirectory(getFilesDir().toPath(),"output").toFile();
        File jpg=new File(folder,"sample.jpg"), raf=new File(folder,"sample.RAF");
        Bitmap red=Bitmap.createBitmap(180,90,Bitmap.Config.ARGB_8888);
        red.eraseColor(Color.RED);
        ByteArrayOutputStream bytes=new ByteArrayOutputStream();
        red.compress(Bitmap.CompressFormat.JPEG,95,bytes);red.recycle();
        byte[] jpeg=bytes.toByteArray();
        Files.write(jpg.toPath(),jpeg);
        android.media.ExifInterface gps=new android.media.ExifInterface(jpg.getPath());
        gps.setAttribute("GPSLatitudeRef","S");
        gps.setAttribute("GPSLatitude","22/1,15/1,0/1");
        gps.setAttribute("GPSLongitudeRef","W");
        gps.setAttribute("GPSLongitude","114/1,6/1,15/2");
        gps.saveAttributes();
        jpeg=Files.readAllBytes(jpg.toPath());
        ByteBuffer raw=ByteBuffer.allocate(128+jpeg.length);
        raw.put("FUJIFILMCCD-RAW ".getBytes("US-ASCII"));
        raw.position(28);raw.put("X-SAMPLE".getBytes("US-ASCII"));
        raw.position(84);raw.putInt(128).putInt(jpeg.length);
        raw.position(128);raw.put(jpeg);Files.write(raf.toPath(),raw.array());
        Files.write(new File(folder,"broken.RAF").toPath(),new byte[26]);
        start();
        lib.scan(tree(folder),true);
        expect(lib.photos.size()==2&&result.getInt("skipped")==1,"JPEG and RAF imported, invalid RAF skipped");
        JSONObject a=null,b=null;
        for(JSONObject p:lib.photos.values()) {
            JSONObject loc=p.getJSONObject("info").getJSONObject("location");
            expect(Math.abs(loc.getDouble("lat")+22.25)<.00001 && Math.abs(loc.getDouble("lon")+114.102083)<.00001,
                "GPS from "+p.getString("file"));
            if(p.getString("file").endsWith(".jpg"))a=p;else b=p;
            try(InputStream in=lib.preview(p.getString("id"),p.getString("version"),false)){
                expect(BitmapFactory.decodeStream(in).getWidth()==180,"preview "+p.getString("file"));
            }
        }
        expect(b.getJSONObject("info").getString("camera").equals("X-SAMPLE"),"RAF header");
        String id=a.getString("id");
        lib.receive("edit",json("editId",1,"id",id,"version",a.getString("version"),"stars",4));
        lib.receive("edit",json("editId",2,"id",id,"version",a.getString("version"),
            "tags",new JSONArray().put(" 旅行 ").put("街拍  夜景").put("旅行").put("Street").put("street")));
        expect(!result.has("error"),"tag edit");
        JSONArray tags=lib.photos.get(id).getJSONArray("tags");
        expect(tags.length()==3&&tags.getString(0).equals("旅行")&&tags.getString(1).equals("街拍 夜景")
            &&tags.getString(2).equals("Street"),"tags normalized and deduplicated");
        lib.receive("edit",json("editId",3,"id",id,"version",a.getString("version"),"tags",new JSONArray().put(" ")));
        expect(result.has("error"),"blank tag rejected");
        lib.receive("edit",json("editId",4,"id",id,"version",a.getString("version"),"tags",new JSONArray().put(new String(new char[33]).replace('\0','长'))));
        expect(result.has("error"),"long tag rejected");
        JSONArray many=new JSONArray();
        for(int i=0;i<31;i++)many.put("tag"+i);
        lib.receive("edit",json("editId",5,"id",id,"version",a.getString("version"),"tags",many));
        expect(result.has("error"),"too many tags rejected");
        expect(lib.photos.get(id).getInt("stars")==4&&lib.photos.get(id).getJSONArray("tags").length()==3,
            "rejected tag edits keep rating and tags");
        lib.close();start();
        expect(lib.photos.get(id).getInt("stars")==4&&lib.photos.get(id).getJSONArray("tags").length()==3,
            "SQLite rating and tags after restart");
        expect(lib.photos.get(b.getString("id")).getInt("stars")==0&&Library.tagsOf(lib.photos.get(b.getString("id"))).length()==0,
            "untagged photo stays empty");
        JSONArray items=new JSONArray().put(a).put(b);
        JSONObject batch=json("items",items);
        Fixtures.readOnly=true;
        action("recycle",batch,0);
        expect(jpg.exists()&&raf.exists(),"no deletion if move unsupported");
        Fixtures.readOnly=false;
        action("recycle",batch,2);
        String token=result.getString("token");
        expect(!jpg.exists()&&!raf.exists(),"both originals moved");
        action("undoBatch",json("token",token),2);
        expect(Arrays.equals(jpeg,Files.readAllBytes(jpg.toPath()))&&Arrays.equals(raw.array(),Files.readAllBytes(raf.toPath())),"batch undo exact bytes");
        JSONObject options=json("size",1080,"margin",10,"border",10,"borderAt","photo","background","white","format","png");
        // The private fixture provider needs no external intent grant. Seed
        // preferences to model two locations from a previous activity.
        getSharedPreferences("frame-folders",MODE_PRIVATE).edit().clear()
            .putString("pinned",tree(output).toString()).putString("pinnedLabel",output.getName())
            .putString("last",tree(folder).toString()).putString("lastLabel",folder.getName()).commit();
        lib.close();start();
        expect(tree(output).equals(lib.outputs.current()),"saved pinned output after restart");
        lib.configureOutput(json("mode","last"),null);
        expect(tree(folder).equals(lib.outputs.current()),"use last while retaining pinned output");
        lib.configureOutput(json("mode","pinned"),null);
        Fixtures.readOnly=true;
        lib.export(lib.outputs.current(),json("items",items,"options",options));
        Fixtures.readOnly=false;
        expect(result.getBoolean("folderError")&&output.list().length==0&&tree(folder).equals(lib.outputs.initial()),
            "read-only output requires reselect and preserves last success");
        lib.configureOutput(json("mode","clear"),null);
        expect(lib.outputs.current()==null&&lib.outputs.initial()==null,"clear both locations");
        lib.export(tree(output),json("items",items,"options",options));
        expect(result.getJSONArray("saved").length()==2&&output.list().length==2,"export with name collision");
        for(File file:output.listFiles()){
            Bitmap square=BitmapFactory.decodeFile(file.toString());
            expect(square.getWidth()==1080&&square.getHeight()==1080&&square.getPixel(0,0)==Color.WHITE
                &&square.getPixel(110,540)==Color.BLACK&&Color.red(square.getPixel(540,540))>240,"square pixels");
            square.recycle();
        }
        lib.addFrames(Collections.singleton(Uri.parse(b.getString("uri"))));
        JSONObject temp=result.getJSONArray("added").getJSONObject(0);
        lib.export(tree(output),json("items",new JSONArray().put(temp),"options",options.put("format","jpg")));
        expect(result.getJSONArray("saved").length()==1&&output.list().length==3,"temporary frame input");
        originalFrames(temp,jpeg);
        action("recycle",json("items",new JSONArray().put(a)),1);
        lib.close();start();
        expect(lib.photos.get(id).optBoolean("trashed"),"bin persisted and skipped on scan");
        Files.write(jpg.toPath(),new byte[]{7});
        action("restore",json("item",a),0);
        expect(jpg.length()==1,"conflict preserved");
        Files.delete(jpg.toPath());
        action("restore",json("item",a),1);
        action("recycle",batch,2);
        JSONObject moved=lib.photos.get(id);
        File changed=new File(getFilesDir(),DocumentsContract.getDocumentId(Uri.parse(moved.getString("trashUri"))));
        Files.write(changed.toPath(),new byte[jpeg.length]);changed.setLastModified(moved.getLong("modified"));
        action("emptyBin",json("items",items,"keep",new JSONArray()),1);
        expect(changed.exists()&&lib.photos.size()==1&&lib.photos.containsKey(id),"changed content retained, unmodified item purged");
        if(Build.VERSION.SDK_INT>=29)systemAlbum(jpeg,output);
    }

    private void originalFrames(JSONObject raf,byte[] jpeg) throws Exception {
        File output=Files.createTempDirectory(getFilesDir().toPath(),"original").toFile();
        File detail=new File(getFilesDir(),"pixels.png");
        int[] pattern=new int[41*22];
        for(int i=0;i<pattern.length;i++)pattern[i]=i%2==0?Color.BLACK:Color.WHITE;
        Bitmap tiny=Bitmap.createBitmap(pattern,41,22,Bitmap.Config.ARGB_8888);
        try(OutputStream out=new FileOutputStream(detail)){tiny.compress(Bitmap.CompressFormat.PNG,100,out);}
        tiny.recycle();
        lib.addFrames(Collections.singleton(DocumentsContract.buildDocumentUri(Fixtures.AUTH,detail.getName())));
        JSONObject png=result.getJSONArray("added").getJSONObject(0);
        JSONArray batch=new JSONArray().put(png).put(raf);
        JSONObject options=json("size",0,"margin",10,"border",10,"format","png");
        lib.export(tree(output),json("items",batch,"options",options));
        expect(result.getJSONArray("saved").length()==2,"mixed original frame batch");
        for(File file:output.listFiles()){
            Bitmap canvas=BitmapFactory.decodeFile(file.toString());
            if(file.getName().startsWith("pixels")){
                int[] actual=new int[pattern.length];
                canvas.getPixels(actual,0,41,18,27,41,22);
                expect(canvas.getWidth()==77&&canvas.getHeight()==77&&Arrays.equals(actual,pattern),
                    "original PNG preserves every pixel with odd dimensions");
            }else{
                expect(canvas.getWidth()==250&&canvas.getHeight()==250&&canvas.getPixel(24,125)==Color.WHITE
                    &&canvas.getPixel(34,125)==Color.BLACK&&Color.red(canvas.getPixel(35,125))>240,
                    "original RAF uses full embedded image with symmetric mat");
            }
            canvas.recycle();
        }
        expect(Images.originalSize(6000,6,0)==6818,"original margin based on final canvas");
        try { Images.originalSize(Integer.MAX_VALUE,25,80); throw new AssertionError("oversized frame"); }
        catch(IOException expected) {expect(true,"oversized frame rejected before allocation");}
        options.put("format","jpg").put("quality",101);
        lib.export(tree(output),json("items",batch,"options",options));
        expect(result.getJSONArray("issues").length()==2&&output.list().length==2,"reject invalid quality without leftovers");
        options.put("quality",100);
        lib.export(tree(output),json("items",batch,"options",options));
        expect(result.getJSONArray("saved").length()==2,"original JPEG at quality 100");
        File rotated=new File(getFilesDir(),"portrait.jpg");
        Files.write(rotated.toPath(),jpeg);
        android.media.ExifInterface exif=new android.media.ExifInterface(rotated.toString());
        exif.setAttribute("Orientation","6");
        exif.saveAttributes();
        ByteArrayOutputStream data=new ByteArrayOutputStream();
        Images.export(getContentResolver(),Uri.fromFile(rotated),rotated.getName(),
            json("size",0,"margin",0,"format","png"),data);
        Bitmap upright=BitmapFactory.decodeByteArray(data.toByteArray(),0,data.size());
        expect(upright.getWidth()==180&&upright.getHeight()==180&&upright.getPixel(44,90)==Color.WHITE
            &&Color.red(upright.getPixel(45,0))>240&&Color.green(upright.getPixel(45,0))<15,
            "original EXIF portrait keeps all rows and centers horizontally");
        upright.recycle();
    }

    private JSONObject find(String name) throws Exception {
        JSONObject found=null;
        JSONArray list=snapshot.getJSONArray("photos");
        for(int i=0;i<list.length();i++){
            JSONObject p=list.getJSONObject(i);
            if(!name.equals(p.getString("file")))continue;
            if(found!=null)throw new AssertionError("duplicate "+name);
            found=p;
        }
        return found;
    }

    private void systemAlbum(byte[] jpeg,File output) throws Exception {
        expect(SystemAlbum.canRead(this),"test package granted photo access");
        String name="PD-"+UUID.randomUUID()+".jpg";
        ContentValues values=new ContentValues();
        values.put(Media.DISPLAY_NAME,name);
        values.put(Media.MIME_TYPE,"image/jpeg");
        values.put(Media.IS_PENDING,1);
        values.put(Media.RELATIVE_PATH,"Pictures/PhotoDeskTests/");
        Uri uri=getContentResolver().insert(Media.getContentUri("external_primary"),values);
        if(uri==null)throw new AssertionError("fixture insert");
        try {
            try(OutputStream out=getContentResolver().openOutputStream(uri)){out.write(jpeg);}
            lib.refreshAlbum();
            expect(find(name)==null,"unpublished media excluded");
            values.clear();
            values.put(Media.IS_PENDING,0);
            getContentResolver().update(uri,values,null,null);
            JSONObject p=null;
            for(int attempt=0;attempt<30;attempt++){
                lib.refreshAlbum();
                p=find(name);
                if(p!=null&&p.getLong("bytes")==jpeg.length)break;
                Thread.sleep(200);
            }
            expect(p!=null&&p.getBoolean("system")&&p.getBoolean("mediaOnly"),"visible through MediaStore");
            if(SystemAlbum.locationGranted(this)){
                for(int retry=0;retry<30 && p.getJSONObject("info").isNull("location");retry++){
                    Thread.sleep(150);
                    lib.publish();
                    p=find(name);
                }
                expect(p.getJSONObject("info").getJSONObject("location").getDouble("lat")==-22.25,
                    "MediaStore background GPS and permission");
            }
            String id=p.getString("id"),version=p.getString("version");
            String expected=Documents.digest(("com.android.externalstorage.documents\nprimary:Pictures/PhotoDeskTests/"+name).getBytes("UTF-8"));
            expect(id.equals(expected),"system and document identities match");
            expect(SystemAlbum.excluded("DCIM/.photodesk-trash/abc/"),"bin excluded from gallery");
            try(InputStream in=lib.preview(id,version,false)){
                expect(BitmapFactory.decodeStream(in).getWidth()==180,"system thumbnail");
            }
            lib.receive("edit",json("editId",12,"id",id,"version",version,"stars",5));
            expect(!result.has("error"),"system edit");
            lib.close();start();
            p=find(name);
            expect(p!=null&&p.getInt("stars")==5,"system rating retained after restart");
            action("recycle",json("items",new JSONArray().put(p)),0);
            expect(result.getJSONArray("issues").length()==1,"read permission cannot recycle");
            lib.receive("frameInfo",json("id",id,"version",version));
            expect(result.getJSONObject("info").getInt("width")==180,"frame dimensions from the system photo");
            lib.export(tree(output),json("items",new JSONArray().put(p),"options",json("size",1080,"format","jpg")));
            expect(result.getJSONArray("saved").length()==1,"system photo exported");
            lib.export(tree(output),json("items",new JSONArray().put(p),"options",json("size",0,"format","jpg")));
            expect(result.getJSONArray("saved").length()==1,"original system photo exported");
            // Model a standard local document joining the same catalog id. The
            // isolated fixture provider cannot claim Android's storage authority.
            JSONObject source=snapshot.getJSONArray("folders").getJSONObject(0);
            JSONObject document=Library.copy(lib.photos.get(id));
            document.remove("mediaOnly");
            document.put("root",source.getString("root")).put("modified",document.getLong("modified")+321);
            expect(SystemAlbum.sameFile(lib.photos.get(id),document),"document millisecond precision");
            lib.save(document);
            lib.refreshAlbum();
            JSONObject merged=find(name);
            expect(merged.getBoolean("system")&&!merged.optBoolean("mediaOnly")&&merged.getInt("stars")==5,
                "single rated entry for overlapping sources");
            lib.receive("detach",json("path",source.getString("path")));
            expect(find(name).getBoolean("mediaOnly")&&find(name).getInt("stars")==5,
                "detaching folder retains the system entry and rating");
        } finally {
            getContentResolver().delete(uri,null,null);
        }
        lib.refreshAlbum();
        expect(find(name)==null,"stale media record hidden after removal");
    }
}
