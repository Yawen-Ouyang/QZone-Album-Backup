using System;
using System.Text;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Drawing;
using Obj=System.Collections.Generic.Dictionary<string,object>;

class Record {
 public string id,folder,file,sha,quality,date,source,upload,shoot;
 public long length;
 public static string Digest(string path,CancellationToken ct){
    using(var input=File.OpenRead(path))
    using(var sha=SHA256.Create()){
       byte[] b=new byte[262144];int n;
       while((n=input.Read(b,0,b.Length))>0){ct.ThrowIfCancellationRequested();sha.TransformBlock(b,0,n,b,0);}
       sha.TransformFinalBlock(b,0,0);return Data.Hex(sha.Hash);
    }
 }
 public bool Valid(string dir,CancellationToken ct){
    if(String.IsNullOrEmpty(file)||Path.GetFileName(file)!=file||file.Contains(":"))return false;
    string path=Path.Combine(dir,file);var info=new FileInfo(path);
    return info.Exists&&info.Length==length&&sha==Digest(path,ct);
 }
 public static string TypeOf(string path,bool video){
   using(var s=File.OpenRead(path)){
     var b=new byte[32];if(s.Read(b,0,b.Length)<16)throw new Problem("文件过短");
     string head=Encoding.ASCII.GetString(b);
     if(!video){
        if(b[0]==255&&b[1]==216&&b[2]==255){
          s.Position=Math.Max(0,s.Length-8192);int last=0,n;
          while((n=s.ReadByte())>=0){if(last==255&&n==217)return ".jpg";last=n;}
          throw new Problem("JPEG 数据不完整");
        }
        if(b[0]==137&&head.Substring(1,3)=="PNG")return ".png";
        if(head.StartsWith("GIF8"))return ".gif";
        if(head.StartsWith("RIFF")&&head.Substring(8,4)=="WEBP")return ".webp";
        if(head.StartsWith("BM"))return ".bmp";
        if(head.Substring(4,4)=="ftyp"){
           if(head.Contains("avif")||head.Contains("avis"))return ".avif";
           if(head.Contains("heic")||head.Contains("heix")||head.Contains("mif1"))return ".heic";
        }
     }else{
        if(head.Substring(4,4)=="ftyp"&&!new[]{"heic","heix","avif","mif1","avis"}.Contains(head.Substring(8,4))){
          bool hasMoov=false,hasData=false;
          s.Position=0;
          while(s.Length-s.Position>=8){
            long start=s.Position;s.Read(b,0,8);
            long len=0;for(int i=0;i<4;i++)len=(len<<8)+b[i];
            string tag=Encoding.ASCII.GetString(b,4,4);
            if(len==1){if(s.Read(b,0,8)!=8)throw new Problem("视频头不完整");len=0;for(int i=0;i<8;i++)len=(len<<8)+b[i];}
            else if(len==0)len=s.Length-start;
            if(len<8||len>s.Length-start)throw new Problem("视频数据不完整");
            if(tag=="moov")hasMoov=true;if(tag=="mdat"&&len>8)hasData=true;
            s.Position=start+len;
          }
          if(!hasData||!hasMoov)throw new Problem("缺少视频数据或索引");
          return head.Substring(8,4)=="qt  "?".mov":".mp4";
        }
        if(head.StartsWith("FLV"))return ".flv";
        if(b[0]==0x1a&&b[1]==0x45&&b[2]==0xdf&&b[3]==0xa3)return ".webm";
        if(head.StartsWith("RIFF")&&head.Substring(8,4)=="AVI ")return ".avi";
        if(b[0]==0x47&&s.Length>=564&&s.Length%188==0){
          s.Position=188;if(s.ReadByte()==0x47){s.Position=376;if(s.ReadByte()==0x47)return ".ts";}
        }
     }
   }throw new Problem(video?"未收到有效视频，未保存封面":"返回内容不是支持的图片");
 }
 // The movie header records container creation, which may be a transcode date.
 public static DateTime? MovieCreated(string path,DateTime? upload){
   try{using(var input=File.OpenRead(path)){
     var bytes=new byte[8];long end=input.Length;bool inside=false;
     while(input.Position+8<=end){
       long pos=input.Position;if(input.Read(bytes,0,8)!=8)return null;
       long length=0;for(int i=0;i<4;i++)length=(length<<8)+bytes[i];
       string tag=Encoding.ASCII.GetString(bytes,4,4);
       if(length==1){if(input.Read(bytes,0,8)!=8)return null;length=0;for(int i=0;i<8;i++)length=(length<<8)+bytes[i];}
       if(length<8||length>end-pos)return null;
       if(tag=="moov"&&!inside){inside=true;end=pos+length;continue;}
       if(tag=="mvhd"&&inside){
         int version=input.ReadByte();if(version!=0&&version!=1)return null;
         input.Position+=3;long stamp=0;
         for(int i=0;i<(version==1?8:4);i++)stamp=(stamp<<8)+input.ReadByte();
         var t=new DateTime(1904,1,1,0,0,0,DateTimeKind.Utc).AddSeconds(stamp).ToLocalTime();
         if(t.Year>=1980&&t<DateTime.Now.AddDays(1)&&(!upload.HasValue||t<=upload.Value.AddDays(1)))return t;
         return null;
       }
       input.Position=pos+length;
     }
   }}catch{}
   return null;
 }
 public static DateTime? Exif(string path){
    try{using(var im=Image.FromFile(path)){
       var bytes=im.GetPropertyItem(0x9003).Value;
       return Data.Date(Encoding.ASCII.GetString(bytes).TrimEnd('\0'));
    }}catch{return null;}
 }
}
class Backup {
 readonly Space space;readonly string root,logdir,run;
 readonly CancellationToken ct;readonly Action<object> ui;
 StreamWriter report,index;
 readonly Dictionary<string,Record> previous=new Dictionary<string,Record>();
 public int Saved,Skipped,Problems,Fallback,Read;
 public string ReportPath;
 public Backup(Space api,string path,CancellationToken token,Action<object> update){
   space=api;root=path;ct=token;ui=update;
   logdir=Path.Combine(root,"_备份记录");run=DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
 }
 void Row(params object[] fields){report.WriteLine(Data.Csv(fields));}
 void Issue(string album,string note){
   Problems++;Row("待核对",album,"","","","","","","","","","",note);
 }
 void Progress(int number,string status,int count,int total,int bad){
   ui(new{type="progress",number,status,count,total,bad,saved=Saved,skipped=Skipped,problems=Problems,fallback=Fallback,read=Read});
 }
 async Task<Record> Download(Album a,Item p,string dir,string id){
    string detailError="";
    if(p.Key!="" && (p.Video?!p.Choices().Any(x=>x.Key=="视频下载"):!p.Choices().Any(x=>x.Key=="原图链接"))){
      try{p.Detail=await space.Detail(a,p,ct);}
      catch(Exception e){ct.ThrowIfCancellationRequested();detailError=Data.Error(e);}
    }
    string temp=Path.Combine(logdir,run+"-"+id+".part");
    string reason=detailError==""?"未提供可下载的媒体地址":detailError;
    string ext="",level="";
    bool created=false;
    foreach(var c in p.Choices()){
      for(int attempt=0;attempt<2;attempt++){
        ct.ThrowIfCancellationRequested();
        if(attempt==1)await Task.Delay(1400,ct);
        try{
          var uri=Space.MediaUrl(c.Value);
          using(var file=new FileStream(temp,created?FileMode.Truncate:FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true)){
            created=true;await space.Fetch(uri,file,p.Video,ct);
          }
          ext=Record.TypeOf(temp,p.Video);level=c.Key;break;
        }catch(Exception ex){
          ct.ThrowIfCancellationRequested();
          reason=Data.Error(ex);
          if(ex is UnauthorizedAccessException||ex is PathTooLongException)throw;
          if(ex is Problem&&!reason.Contains("HTTP 5"))break;
          
        }
      }
      if(ext!="")break;
    }
    if(ext=="")throw new Problem(reason);
    DateTime? exif=p.Video?null:Record.Exif(temp);
    DateTime? shot=exif??p.Shoot,upload=p.Uploaded;
    DateTime? movie=(!shot.HasValue&&(ext==".mp4"||ext==".mov"))?Record.MovieCreated(temp,upload):null;
    DateTime? when=shot??movie??upload;
    string prefix=when.HasValue?when.Value.ToString("yyyyMMdd_HHmmss"):"时间未知";
    string basename=prefix+"_"+Data.Safe(p.Name==""?(p.Video?"视频":"照片"):p.Name,32)+"_"+p.Id;
    string name=basename+ext;int j=1;
    while(File.Exists(Path.Combine(dir,name)))name=basename+"_"+(++j)+ext;
    var record=new Record{id=id,folder=Path.GetFileName(dir),file=name,length=new FileInfo(temp).Length,
       quality=level,sha=Record.Digest(temp,ct),date=Data.Stamp(when),shoot=Data.Stamp(shot),upload=Data.Stamp(upload),
       source=exif.HasValue?"EXIF 拍摄时间":shot.HasValue?"空间拍摄时间":movie.HasValue?"视频容器创建时间":upload.HasValue?"上传时间":"未知"};
    if(when.HasValue){
       try{File.SetLastWriteTime(temp,when.Value);}catch{record.source+="（文件时间未设置）";}
    }
    File.Move(temp,Path.Combine(dir,name));
    index.WriteLine(Data.Json.Serialize(record));previous[id]=record;
    return record;
 }
 public async Task Execute(List<Album> list){
    Directory.CreateDirectory(logdir);
    string manifest=Path.Combine(logdir,"文件索引.jsonl");
    ReportPath=Path.Combine(logdir,"清单_"+run+".csv");
    using(var guard=new FileStream(Path.Combine(logdir,"backup.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
     if(File.Exists(manifest))foreach(string line in File.ReadLines(manifest)){
       ct.ThrowIfCancellationRequested();
       try{var record=Data.Json.Deserialize<Record>(line);if(record!=null&&record.id!=null)previous[record.id]=record;}catch{}
     }
     using(index=new StreamWriter(manifest,true,new UTF8Encoding(false)){AutoFlush=true})
     using(report=new StreamWriter(ReportPath,false,new UTF8Encoding(true)){AutoFlush=true}){
       index.WriteLine();
       Row("结果","相册","类型","空间名称","相对路径","版本","拍摄时间","上传时间","文件时间来源","字节数","SHA256","项目标识","说明");
       Row("开始","","","","","","","","","","","","本次发现 "+list.Count+" 个相册。末行有结束记录才表示扫描已结束");
       if(space.ScanNote!="")Issue("",space.ScanNote);
       for(int number=0;number<list.Count;number++){
         ct.ThrowIfCancellationRequested();
         Album a=list[number];int old=Problems,start=0,total=a.Total;
         var seen=new HashSet<string>();
         string dir=Path.Combine(root,a.Folder);
         Progress(number,"读取中",0,total,0);
         try{
           Directory.CreateDirectory(dir);
           if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)throw new Problem("相册目录为链接，已跳过");
           for(;;){
             var o=await space.Page(a,start,ct);
             int actual=o.Num("totalInAlbum","total");
             if(actual>=0)total=actual;
             var rows=o.Rows("photoList","photolist").ToList();
             if(rows.Count==0){
               if(total!=0&&(!o.ContainsKey("photoList")&&!o.ContainsKey("photolist")||start==0))throw new Problem("相册未返回可读取的项目");
               break;
             }
             int before=seen.Count;
             foreach(var row in rows){
               ct.ThrowIfCancellationRequested();
               var p=new Item(row);string id=Data.Hash(a.Id)+"-"+p.Id;
               if(p.Id==""){Issue(a.Name,"项目缺少可识别的编号和地址");continue;}
               if(!seen.Add(p.Id))continue;
               Read++;string kind=p.Video?"视频":"照片";
               Progress(number,"校验或下载"+kind,seen.Count-1,total,Problems-old);
               try{
                 Record rec;
                 bool exists=previous.TryGetValue(id,out rec)&&rec.folder==a.Folder&&rec.Valid(dir,ct);
                 if(!exists){rec=await Download(a,p,dir,id);Saved++;}
                 else Skipped++;
                 if(!p.Video&&rec.quality!="原图链接")Fallback++;
                 Row(exists?"已校验":"已保存",a.Name,kind,p.Name,Path.Combine(a.Folder,rec.file),rec.quality,rec.shoot,rec.upload,rec.source,rec.length,rec.sha,id,
                    rec.quality=="预览图"?"仅保存了预览图":rec.quality=="普通图"?"未取得原图":"");
               }catch(Exception e){
                 ct.ThrowIfCancellationRequested();Problems++;Row("失败",a.Name,kind,p.Name,"","","",Data.Stamp(p.Uploaded),"","","",id,Data.Error(e));
               }
             }
             start+=rows.Count;
             if(total>0&&seen.Count>=total)break;
             if(before==seen.Count)throw new Problem("网页返回重复分页或项目缺少标识");
           }
           if(total>=0&&seen.Count!=total)Issue(a.Name,"项目数不符，读取 "+seen.Count+"，网页报告 "+total);
           if(a.Total>=0&&total>=0&&a.Total!=total)Issue(a.Name,"相册首页显示 "+a.Total+"，分页显示 "+total);
           Row("相册统计",a.Name,"","",a.Folder,"","","","","","","","读取 "+seen.Count+"，列表 "+(total<0?"未知":total.ToString()));
         }catch(Exception e){ct.ThrowIfCancellationRequested();Issue(a.Name,Data.Error(e));}
         Progress(number,Problems>old?"待核对":"已处理",seen.Count,total,Problems-old);
       }
       Row("结束","","","","","","","","","","","","新保存 "+Saved+"，校验通过 "+Skipped+"，非原图 "+Fallback+"，失败或待核对 "+Problems);
     }
    }
 }

}

