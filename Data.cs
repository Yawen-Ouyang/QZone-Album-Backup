using System;
using System.Web.Script.Serialization;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Net;
using System.Linq;
using System.IO;
using System.Globalization;
using System.Security.Cryptography;
using Obj=System.Collections.Generic.Dictionary<string,object>;

class Problem:Exception { public Problem(string msg):base(msg){} }
static class Data {
 public static JavaScriptSerializer Json {get{return new JavaScriptSerializer{MaxJsonLength=33554432};}}
 public static string S(this Obj o,params string[] keys){
    foreach(var k in keys){ object v;
        if(o!=null && o.TryGetValue(k,out v) && v!=null && !(v is Obj || v is object[])){
            string x=Convert.ToString(v,CultureInfo.InvariantCulture).Trim();
            if(x!="")return x;
        }
    }return "";
 }
 public static int Num(this Obj o,params string[] keys){int n;return int.TryParse(o.S(keys),out n)?n:-1;}
 public static Obj Child(this Obj o,string key){object v;return o!=null && o.TryGetValue(key,out v)? v as Obj:null;}
 public static IEnumerable<Obj> Rows(this Obj o,params string[] keys){
    foreach(var k in keys){object v;if(o==null||!o.TryGetValue(k,out v)||!(v is object[]))continue;
      foreach(var row in (object[])v) {if(!(row is Obj))throw new Problem("列表有无法解析的项目");yield return (Obj)row;}
    }
 }
 public static Obj Unwrap(string text){
    int a=text.IndexOf('{'), b=text.LastIndexOf('}');
    if(a<0 || b<=a || text.TrimStart().StartsWith("<"))throw new Problem("未收到相册数据，请重新登录后再试");
    Obj o;
    try{o=Json.DeserializeObject(text.Substring(a,b-a+1)) as Obj;}
    catch{throw new Problem("无法解析 QQ 空间响应，请稍后重试");}
    if(o==null)throw new Problem("响应为空");
    foreach(string key in new[]{"code","ret","subcode","errno","errorCode"}){
       int n;if(int.TryParse(o.S(key),out n)&&n!=0)throw new Problem("QQ 空间返回 "+key+" "+n+"，请检查登录、访问权限或稍后重试");
    }
    var data=o.Child("data");if(data==null)throw new Problem("未返回列表，请检查登录或访问权限");
    return data;
 }
 public static string Hex(byte[] data){return BitConverter.ToString(data).Replace("-","").ToLowerInvariant();}
 public static string Hash(string key){using(var sha=SHA256.Create())return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Substring(0,16);}
 public static string Safe(string s,int n){
    string clean=Regex.Replace(WebUtility.HtmlDecode(s),@"[\\/:*?""<>|\p{Cc}\p{Cf}]","_").Trim().Trim('.');
    if(clean.Length>n)clean=clean.Substring(0,n-(char.IsHighSurrogate(clean[n-1])?1:0));
    clean=clean.TrimEnd(' ','.');
    if(Regex.IsMatch(clean,@"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)",RegexOptions.IgnoreCase))clean="_"+clean;
    return clean==""?"未命名":clean;
 }
 public static DateTime? Date(params string[] values){
   foreach(string raw in values){
     if(String.IsNullOrWhiteSpace(raw))continue;
     string s=raw.Trim();DateTime d;long stamp;
     if((s.Length==10||s.Length==13||s.Length==9)&&long.TryParse(s,out stamp)&&stamp>0){
        try{d=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddMilliseconds(s.Length==13?stamp:stamp*1000).ToLocalTime();}catch{continue;}
     }else{
        s=Regex.Replace(s,@"^(\d{4}):(\d\d):(\d\d)","$1-$2-$3");
        if(!Regex.IsMatch(s,@"^\d{4}[-/年]\d{1,2}[-/月]\d{1,2}")||!DateTime.TryParse(s,CultureInfo.InvariantCulture,DateTimeStyles.AllowWhiteSpaces|DateTimeStyles.AssumeLocal,out d))continue;
     }
     if(d.Year>=1900&&d<DateTime.Now.AddDays(2))return d;
   }return null;
 }
 public static string Stamp(DateTime? t){return t.HasValue?t.Value.ToString("yyyy-MM-dd HH:mm:ss"):"";}
 public static string Csv(params object[] cells){return String.Join(",",cells.Select(x=>{
   string s=Regex.Replace(Convert.ToString(x),@"[\r\n\t]"," ");
   if(Regex.IsMatch(s,@"^\s*[+=@-]"))s="'"+s;
   return "\""+s.Replace("\"","\"\"")+"\"";}));
 }
 public static string Error(Exception e){
   if(e is Problem)return e.Message;
   if(e is UnauthorizedAccessException)return "目录无写入权限或文件被占用";
   if(e is PathTooLongException)return "路径过长，请选择更短的目录";
   if(e is IOException)return "文件或网络读写失败，请检查磁盘空间和连接";
   if(e is OperationCanceledException || e is System.Net.Http.HttpRequestException)return "请求超时或连接失败";
   return "处理失败 ("+e.GetType().Name+")";
 }
}
class Album {
 public string Id,Name; public int Total;
 public string Folder {get{return Data.Safe(Name,44)+" ["+Data.Hash(Id).Substring(0,10)+"]";}}
}
class Item {
 public Obj P, Detail;
 public string Key,Name,Id;
 public bool Video;
 public Item(Obj p){
   P=p;Key=p.S("picKey","lloc","sloc","pic_key");
   Name=p.S("name","filename","title");
   Video=Regex.IsMatch(p.S("is_video","isVideo"),"^(1|true)$",RegexOptions.IgnoreCase)||p.S("phototype","type")=="video"||p.Child("video_info").S("video_url","download_url","vid")!=""||p.S("video_url","video_download_url")!="";
   string k=Key!=""?Key:p.S("id","photoId","vid","picId");
   if(k==""){
     string url=p.S("raw","url","origin_url","pre","video_url");
     if(url!="")k=url.Split('?')[0]+"|"+Name+"|"+p.S("uploadtime");
   }
   Id=k==""?"":Data.Hash((Video?"v:":"p:")+k);
 }
 public DateTime? Shoot {get{
   foreach(var o in new[]{P,Detail}){
     var ex=o.Child("exif");
     var dt=Data.Date(ex.S("originalTime"),ex.S("DateTimeOriginal"),o.S("rawshoottime"),o.S("shootTime"),o.S("shoottime"),o.S("shoot_time"));
     if(dt.HasValue)return dt;
   }return null;
 }}
 public DateTime? Uploaded {get{return Data.Date(P.S("uploadtime"),P.S("uploadTime"),P.S("upload_time"),Detail.S("uploadtime"));}}
 public IEnumerable<KeyValuePair<string,string>> Choices(){
   var visited=new HashSet<string>();
   var keys=Video?new[]{"download_url","video_download_url","downloadUrl","video_url","video_play_url","play_url","url"}:
     new[]{"raw","origin_url","original_url","raw_url","originUrl","originalUrl","url","custom_url","big_url","pre"};
   foreach(var k in keys)foreach(var o in new[]{Detail,P}){
     string u=Video?o.Child("video_info").S(k):o.S(k);
     if(Video && u=="" && k!="url")u=o.S(k);
     if(!Regex.IsMatch(u,@"^(https?:)?//",RegexOptions.IgnoreCase)||!visited.Add(u))continue;
     string level=Video?(k.Contains("download")?"视频下载":"视频播放"):(k=="pre"?"预览图":k=="url"||k=="custom_url"||k=="big_url"?"普通图":"原图链接");
     yield return new KeyValuePair<string,string>(level,u);
   }
 }
}
