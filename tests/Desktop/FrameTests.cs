using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PhotoDesk;

internal static class FrameTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("PASS frame " + label);
    }

    static void Reject(Action action, string label)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or OperationCanceledException)
        {
            Check(true, label);
            return;
        }
        throw new Exception(label);
    }

    static void Swatch(string path, int w, int h, uint color)
    {
        var pixels = Enumerable.Repeat(color, w*h).ToArray();
        var image = BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    static Func<int,int,uint> Read(string path, int size, bool jpeg=false)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        Check(jpeg ? decoder is JpegBitmapDecoder : decoder is PngBitmapDecoder, "selected output format");
        var image = new FormatConvertedBitmap(decoder.Frames.Single(), PixelFormats.Bgra32, null, 0);
        Check(image.PixelWidth == size && image.PixelHeight == size, "square " + size);
        var pixels = new uint[size*size];
        image.CopyPixels(pixels,size*4,0);
        return (x,y)=>pixels[y*size+x];
    }

    public static void Run(string home, string fixture)
    {
        var dir=Directory.CreateDirectory(Path.Combine(home,"相框")).FullName;
        var target=Directory.CreateDirectory(Path.Combine(dir,"输出")).FullName;
        var profile=Path.Combine(home,"frame-settings");
        using (var db=new Catalog(profile))
        {
            Check(db.FrameFolders.Current==null,"fresh profile asks before writing");
            db.SaveFrameFolders(new FrameFolders(target,dir));
        }
        using (var db=new Catalog(profile))
        {
            Check(db.FrameFolders.Current==target && db.FrameFolders.Last==dir,"pinned beats last after restart");
            db.SaveFrameFolders(db.FrameFolders with { Pinned=null });
            Check(db.FrameFolders.Current==dir,"unpin restores last");
            db.SaveFrameFolders(new());
        }
        using (var db=new Catalog(profile))
            Check(db.FrameFolders.Current==null,"forget clears both folders on restart");
        var options=new FrameOptions(1080,10,12,"white","photo","png");
        var path=Path.Combine(dir,"宽图.png");
        Swatch(path,40,20,0xff008800);
        var before=File.ReadAllBytes(path);
        var photo=FrameExport.Open(path,home);
        var sentinel=Path.Combine(target,"宽图-相框.png");
        File.WriteAllText(sentinel,"keep");
        var output=FrameExport.Write(photo,target,options,default);
        Check(File.ReadAllBytes(path).SequenceEqual(before) && File.ReadAllText(sentinel)=="keep" &&
              output!=sentinel, "source and colliding name preserved");
        const uint white=0xffffffff, black=0xff000000, green=0xff008800;
        var p=Read(output,1080);
        Check(p(107,540)==white && p(108,540)==black && p(119,540)==black &&
              p(120,540)==green && p(959,540)==green && p(960,540)==black && p(972,540)==white,
              "upscale and exact symmetric gap and border");
        Check(p(540,317)==white && p(540,318)==black && p(540,330)==green &&
              p(540,749)==green && p(540,750)==black && p(540,762)==white,
              "2:1 uncropped landscape centered vertically");
        var outer=Read(FrameExport.Write(photo,target,options with { BorderAt="canvas" },default),1080);
        Check(outer(11,11)==black && outer(12,12)==white && outer(120,540)==green && outer(540,329)==white,
              "outer border follows square, not photo");
        var tall=Path.Combine(dir,"竖图.png");
        Swatch(tall,30,60,0xff008800);
        var portrait=Read(FrameExport.Write(FrameExport.Open(tall,home),target,
            options with { Margin=0,Border=0,Background="black" },default),1080);
        Check(portrait(269,0)==black && portrait(270,0)==green && portrait(809,1079)==green &&
              portrait(810,1079)==black,"portrait black mat with zero margin");
        var square=Path.Combine(dir,"透明.png");
        Swatch(square,32,32,0x80000000);
        var alpha=Read(FrameExport.Write(FrameExport.Open(square,home),target,
            options with { Border=0,Size=2048 },default),2048);
        Check(alpha(0,0)==white && alpha(205,205)==0xff7f7f7f && alpha(1842,1842)==0xff7f7f7f,
              "transparent PNG flattened onto white mat");
        var raw=Path.Combine(dir,"竖拍.RAF");
        File.WriteAllBytes(raw,RawPhotoTests.PortraitRaf(File.ReadAllBytes(fixture)));
        var raf=Read(FrameExport.Write(FrameExport.Open(raw,home),target,
            options with { Margin=0,Border=0,Format="jpg" },default),1080,true);
        Check(raf(80,540)==white && raf(540,100)!=white,"oriented RAF preview fits vertical canvas");
        var big=FrameExport.Write(photo,target,options with { Size=4096, Margin=25, Border=80, Format="jpg" },default);
        using (var stream=LocalFile.Open(big,out var stamp))
            Check(Imaging.ReadInfo(stream,stamp) is {Width:4096,Height:4096}, "maximum size and border");
        Reject(()=>FrameExport.Destination(Directory.CreateDirectory(Path.Combine(home,"cache")).FullName,home),
               "no output in cache directory");
        Reject(()=>FrameExport.Destination(Directory.CreateDirectory(Path.Combine(dir,Trash.Bin)).FullName,home),
               "no output in the recycle bin");
        foreach(var bad in new[]{options with {Size=99999},options with {Border=-1},options with {Margin=100},
                  options with {Background="other"},options with {BorderAt="wrong"},options with {Format="../bad"}})
            Reject(bad.Validate,"invalid options rejected");
        Reject(()=>FrameExport.Write(photo,target,options,new CancellationToken(true)),"cancel before write");
        File.Move(path,path+".old");
        File.Copy(path+".old",path);
        Reject(()=>FrameExport.Write(photo,target,options,default),"replaced source blocked");
        Check(Directory.GetFiles(target).Length==7,"no partial files after errors");

        var original=options with { Size=0, Border=10 };
        var originalPhoto=FrameExport.Open(tall,home);
        var native=Read(FrameExport.Write(originalPhoto,target,original,default),100);
        Check(native(34,50)==black && native(35,50)==green && native(64,50)==green && native(65,50)==black &&
              native(50,9)==white && native(50,10)==black && native(50,19)==black && native(50,20)==green &&
              native(50,79)==green && native(50,80)==black,"original portrait stays 30 by 60 with 10% mat and 10px border");
        var detail=Path.Combine(dir,"像素.png");
        uint[] pattern=Enumerable.Range(0,41*22).Select(i=>i%2==0 ? white : black).ToArray();
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(41,22,96,96,PixelFormats.Bgra32,null,pattern,41*4)));
        using(var stream=File.Create(detail)) encoder.Save(stream);
        var pixels=Read(FrameExport.Write(FrameExport.Open(detail,home),target,
            original with {Margin=0,Border=0},default),41);
        Check(pattern.Select((color,i)=>pixels(i%41,9+i/41)==color).All(same=>same),
            "original PNG keeps every pixel including odd dimensions");
        var originalRaf=Read(FrameExport.Write(FrameExport.Open(raw,home),target,
            original with { Margin=0,Border=0,Format="jpg",Quality=100 },default),1200,true);
        Check(originalRaf(80,600)==white && originalRaf(600,100)!=white,"original RAF uses upright embedded dimensions");
        Check((original with {Margin=6,Border=0}).CanvasSize(6000)==6818,"6% of the resulting square around 6000px");
        Reject(()=>original.CanvasSize(int.MaxValue),"oversized original rejected before allocation");
        Reject(()=>(original with {Quality=101}).Validate(),"bad JPEG quality");
        Reject(()=>(original with {Quality=59}).Validate(),"low JPEG quality");
        var sample=FrameExport.Open(fixture,home);
        var jpg=original with { Format="jpg",Margin=0,Border=0 };
        var high=FrameExport.Write(sample,target,jpg,default);
        var low=FrameExport.Write(sample,target,jpg with {Quality=60},default);
        Check(new FileInfo(high).Length>new FileInfo(low).Length,"JPEG quality changes the encoded output");
    }

    public static void LargeOriginal(string home)
    {
        string path=Path.Combine(home,"24MP.png");
        Swatch(path,6000,4000,0xff008800);
        var options=new FrameOptions(0,6,0,"white","photo","png");
        string result=FrameExport.Write(FrameExport.Open(path,home),home,options,default);
        var px=Read(result,6818);
        Check(px(408,3409)==0xffffffff && px(409,1409)==0xff008800 &&
              px(6408,5408)==0xff008800 && px(6409,3409)==0xffffffff &&
              px(3409,1408)==0xffffffff && px(3409,5409)==0xffffffff,
              "24MP original keeps exactly 6000 by 4000 inside 6818 square");
    }
}
