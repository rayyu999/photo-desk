package io.github.rayyu999.photodesk;

import android.database.Cursor;
import android.database.MatrixCursor;
import android.os.*;
import android.provider.DocumentsProvider;
import android.provider.DocumentsContract.Document;
import java.io.*;

// A real DocumentsContract provider confined to the test app's private directory.
public final class Fixtures extends DocumentsProvider {
    static final String AUTH = "io.github.rayyu999.photodesk.tests.docs";
    static boolean readOnly;
    @Override public boolean onCreate() { return true; }
    @Override public Cursor queryRoots(String[] projection) { return new MatrixCursor(projection); }
    private File file(String id) throws FileNotFoundException {
        File base = getContext().getFilesDir();
        File f = new File(base,id);
        try {
            if (!f.getCanonicalPath().startsWith(base.getCanonicalPath()+"/")) throw new IOException();
        } catch (IOException e) { throw new FileNotFoundException(); }
        return f;
    }
    @Override public boolean isChildDocument(String parent,String child){return child.startsWith(parent+"/");}
    private void add(MatrixCursor c, String id) throws FileNotFoundException {
        File f = file(id);
        if(!f.exists())return;
        MatrixCursor.RowBuilder r=c.newRow();
        for(String column:c.getColumnNames()) {
            switch(column) {
                case Document.COLUMN_DOCUMENT_ID: r.add(id);break;
                case Document.COLUMN_DISPLAY_NAME: r.add(f.getName());break;
                case Document.COLUMN_SIZE: r.add(f.length());break;
                case Document.COLUMN_LAST_MODIFIED: r.add(f.lastModified());break;
                case Document.COLUMN_MIME_TYPE: r.add(f.isDirectory()?Document.MIME_TYPE_DIR:"image/jpeg");break;
                case Document.COLUMN_FLAGS: r.add(readOnly?0:Document.FLAG_SUPPORTS_MOVE|Document.FLAG_SUPPORTS_DELETE|
                        (f.isDirectory()?Document.FLAG_DIR_SUPPORTS_CREATE:0));break;
                default: r.add(null);
            }
        }
    }
    @Override public Cursor queryDocument(String id,String[] columns) throws FileNotFoundException {
        MatrixCursor rows=new MatrixCursor(columns); add(rows,id); return rows;
    }
    @Override public Cursor queryChildDocuments(String id,String[] columns,String order) throws FileNotFoundException {
        MatrixCursor rows=new MatrixCursor(columns);
        String[] names=file(id).list();
        if(names==null)throw new FileNotFoundException();
        for(String name:names)add(rows,id+"/"+name);
        return rows;
    }
    @Override public ParcelFileDescriptor openDocument(String id,String mode,CancellationSignal signal) throws FileNotFoundException {
        return ParcelFileDescriptor.open(file(id),ParcelFileDescriptor.parseMode(mode));
    }
    @Override public String createDocument(String parent,String type,String name) throws FileNotFoundException {
        String id=parent+"/"+name;
        try {
            File f=file(id);
            if(Document.MIME_TYPE_DIR.equals(type)?f.mkdir():f.createNewFile())return id;
        }catch(IOException ignored){}
        throw new FileNotFoundException();
    }
    @Override public String moveDocument(String id,String from,String to) throws FileNotFoundException {
        File f=file(id);
        String target=to+"/"+f.getName();
        if(!readOnly&&!file(target).exists()&&f.renameTo(file(target)))return target;
        throw new FileNotFoundException();
    }
    @Override public void deleteDocument(String id) throws FileNotFoundException {
        if(readOnly||!file(id).delete())throw new FileNotFoundException();
    }
}
