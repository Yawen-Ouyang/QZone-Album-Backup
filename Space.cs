using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Obj=System.Collections.Generic.Dictionary<string,object>;

sealed class Space:IDisposable {
 readonly HttpClient http;
 readonly string auth,csrf;
 string ticket="";
 public readonly string User;
 public Space(Dictionary<string,string> session,string agent,HttpMessageHandler handler=null){
    string u,sk;
    if(!session.TryGetValue("p_uin",out u)||String.IsNullOrWhiteSpace(u)||u.TrimStart('o','0')=="")session.TryGetValue("uin",out u);
    User=(u??"").TrimStart('o','0');
    if(!Regex.IsMatch(User,@"^[1-9]\d{4,13}$")||!session.TryGetValue("p_skey",out sk)||String.IsNullOrEmpty(sk))
      throw new Problem("尚未检测到登录，请用手机 QQ 扫码并在手机上确认，再点读取相册");
    uint x=5381;foreach(char c in sk)x=unchecked(33*x+c);
    csrf=(x&2147483647).ToString();
    auth=String.Join("; ",session.Where(k=>new[]{"uin","p_uin","skey","p_skey"}.Contains(k.Key)&&!Regex.IsMatch(k.Value,@"[;\r\n]")).Select(k=>k.Key+"="+k.Value));
    http=new HttpClient(handler??new HttpClientHandler{UseCookies=false,AllowAutoRedirect=false,AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate});
    http.Timeout=TimeSpan.FromSeconds(42);
    http.MaxResponseContentBufferSize=33554432;
    http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",agent);
    http.DefaultRequestHeaders.Referrer=new Uri("https://user.qzone.qq.com/"+User);
    http.DefaultRequestHeaders.Add("Origin","https://user.qzone.qq.com");
 }
 public void Dispose(){http.Dispose();}
 static string E(string s){return Uri.EscapeDataString(s);}
 async Task<Obj> Call(string path,string extra,CancellationToken ct){
    string host=path=="cgi_list_photo"?"h5":"user";
    for(int i=0;;i++){
      await Task.Delay(280+1200*i,ct);
      string url="https://"+host+".qzone.qq.com/proxy/domain/photo.qzone.qq.com/fcgi-bin/"+path+
        "?g_tk="+csrf+"&hostUin="+User+"&uin="+User+"&appid=4&source=qzone&plat=qzone&inCharset=utf-8&outCharset=utf-8&format=jsonp&callbackFun=shine0&callback=shine0_Callback&notice=0&idcNum=4&t="+DateTime.UtcNow.Ticks+extra;
      try{
       using(var req=new HttpRequestMessage(HttpMethod.Get,url)){
        req.Headers.Add("Cookie",auth+ticket);
        using(var resp=await http.SendAsync(req,ct)){
          if(!resp.IsSuccessStatusCode)throw new Problem("相册请求 HTTP "+(int)resp.StatusCode);
          IEnumerable<string> headers;
          if(resp.Headers.TryGetValues("Set-Cookie",out headers))foreach(var line in headers){
            var m=Regex.Match(line,@"^qq_photo_key=([^;,\s]+)");if(m.Success)ticket="; qq_photo_key="+m.Groups[1].Value;
          }
          return Data.Unwrap(await resp.Content.ReadAsStringAsync());
        }
       }
      }catch(Exception ex){ct.ThrowIfCancellationRequested();if(i>0||ex is Problem && !ex.Message.Contains("HTTP 5"))throw;}
    }
 }
 public int Expected=-1;
 public string ScanNote="";
 public async Task<List<Album>> Albums(CancellationToken ct){
   var list=new List<Album>();var seen=new HashSet<string>();Expected=-1;ScanNote="";
   var classes=new HashSet<string>();
   Action<Obj> add=row=>{
      string id=row.S("id","albumid","albumId","topicId");
      if(id==""){ScanNote="部分相册缺少标识";return;}
      if(seen.Add(id))list.Add(new Album{Id=id,Name=WebUtility.HtmlDecode(row.S("name","albumname","albumName")),Total=row.Num("total","picnum","photoCount")});
   };
   for(int pass=0;pass<2;pass++){
     var passIds=new HashSet<string>();int offset=0;
     for(;;){
       Obj o;
       try{o=await Call("fcg_list_album_v3","&filter=1&handset=4&needUserInfo=1&pageNumModeSort=40&pageNumModeClass=15"+
        (pass==1&&offset==0?"":"&mode=2&sortOrder=2&pageStart="+offset+"&pageNum=40"),ct);}
       catch(Exception e){ct.ThrowIfCancellationRequested();if(pass==0)break;if(list.Count==0)throw;ScanNote=Data.Error(e);break;}
       Expected=Math.Max(Expected,o.Num("albumsInUser","totalAlbum","albumCount"));
       foreach(var group in o.Rows("albumListModeClass")){
          string key=group.S("classId","classid","id");
          if(key!="")classes.Add(key);
          foreach(var entry in group.Rows("albumList"))add(entry);
       }
       var rows=o.Rows("albumListModeSort").ToList();
       if(rows.Count==0)rows=o.Rows("albumList","albumlist").ToList();
       bool grouped=rows.Count==0 && o.ContainsKey("albumListModeClass");
       if(grouped)rows=o.Rows("albumListModeClass").SelectMany(c=>c.Rows("albumList")).ToList();
       int before=passIds.Count;
       foreach(var r in rows){
         string id=r.S("id","albumid","albumId","topicId");if(id==""){ScanNote="部分相册缺少标识";continue;}
         passIds.Add(id);
         add(r);
       }
       if(Expected>0&&seen.Count>=Expected){if(seen.Count>Expected)ScanNote="相册总数与读取结果不一致";return list;}
       if(rows.Count==0||passIds.Count==before){
         if(Expected<0 && rows.Count==0&&list.Count>0&&o.Keys.Any(k=>k.StartsWith("albumList")||k=="albumlist"))return list;
         break;
       }
       offset+=rows.Count;
       if(grouped&&pass==1)break;
     }
   }
   // Some accounts only return the first page per category in the combined view.
   foreach(var classId in classes){
     if(Expected>0 && seen.Count>=Expected)break;
     var pageIds=new HashSet<string>();int offset=0;
     for(;;){
       Obj page;
       try{page=await Call("fcg_list_album_v3","&mode=4&classId="+E(classId)+"&sortOrder=1&needUserInfo=1&pageStart="+offset+"&pageNum=40",ct);}
       catch(Exception err){ct.ThrowIfCancellationRequested();ScanNote=Data.Error(err);break;}
       var entries=page.Rows("albumList","albumlist").ToList();
       int before=pageIds.Count;
       foreach(var entry in entries){pageIds.Add(entry.S("id","albumid","albumId","topicId"));add(entry);}
       if(pageIds.Count==before || (Expected>0&&seen.Count>=Expected))break;
       offset+=entries.Count;
     }
   }
   if(list.Count==0)throw new Problem(Expected==0?"该账号未返回任何相册，请核对账号":"未读到相册，请确认已进入自己的空间，稍后重新登录");
   if(Expected<=0||list.Count!=Expected)ScanNote="相册列表可能不完整，已读取 "+list.Count+(Expected<0?" 个，网页未给总数":" / "+Expected);
   return list;
 }
 public Task<Obj> Page(Album a,int start,CancellationToken ct){
    return Call("cgi_list_photo","&mode=0&noTopic=0&topicId="+E(a.Id)+"&pageStart="+start+
      "&pageNum=30&skipCmtCount=0&singleurl=1&batchId=&question=&answer=&outstyle=json&json_esc=1",ct);
 }
 public async Task<Obj> Detail(Album a,Item p,CancellationToken ct){
    var o=await Call("cgi_floatview_photo_list_v2","&topicId="+E(a.Id)+"&picKey="+E(p.Key)+
      "&cmtOrder=1&fupdate=1&cmtNum=1&likeNum=0&offset=0&number=1&isFirst=1&sortOrder=1&showMode=1&prevNum=0&postNum=0",ct);
    return o.Rows("photos").FirstOrDefault(x=>x.S("picKey")==p.Key||x.S("lloc")==p.Key||x.S("sloc")==p.Key);
 }
 static bool Under(string host,string domain){return host==domain||host.EndsWith("."+domain,StringComparison.OrdinalIgnoreCase);}
 public static Uri MediaUrl(string input){
    Uri url;
    if(!Uri.TryCreate(input.StartsWith("//")?"https:"+input:input,UriKind.Absolute,out url)||
       !(url.Scheme=="https"||url.Scheme=="http")||!url.IsDefaultPort||url.UserInfo!=""||
       !new[]{"qq.com","qpic.cn","gtimg.cn","gtimg.com","qlogo.cn","qzone.com","qcloud.com","myqcloud.com","video.qq.com","tc.qq.com","v.smtcdns.com"}.Any(d=>Under(url.IdnHost,d)))
       throw new Problem("未识别的媒体地址，已跳过");
    return url.Scheme=="https"?url:new UriBuilder(url){Scheme="https",Port=-1}.Uri;
 }
 async Task<HttpResponseMessage> Get(Uri start,CancellationToken ct){
    Uri uri=start;
    for(int n=0;n<6;n++){
      uri=MediaUrl(uri.AbsoluteUri);
      using(var req=new HttpRequestMessage(HttpMethod.Get,uri)){
        string host=uri.IdnHost;
        if(Under(host,"photo.qq.com")||Under(host,"store.qq.com")||Under(host,"qzone.qq.com"))
          req.Headers.Add("Cookie",auth+ticket);
        else if(Under(host,"qpic.cn") && ticket!="")req.Headers.Add("Cookie",ticket.Substring(2));
        var res=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
        if(res.StatusCode==HttpStatusCode.OK)return res;
        using(res){
          int code=(int)res.StatusCode;
          if(code<300||code>=400||res.Headers.Location==null)throw new Problem("媒体 HTTP "+code);
          uri=new Uri(uri,res.Headers.Location);
        }
      }
    }throw new Problem("媒体地址重定向次数过多");
 }
 async Task Copy(HttpResponseMessage r,FileStream f,CancellationToken ct,bool segment){
    using(var input=await r.Content.ReadAsStreamAsync())
    using(var limit=CancellationTokenSource.CreateLinkedTokenSource(ct))
    using(limit.Token.Register(()=>r.Dispose())){
      byte[] bytes=new byte[81920];long size=0;
      while(true){
        limit.CancelAfter(45000);
        int count=await input.ReadAsync(bytes,0,bytes.Length,limit.Token);
        if(count==0)break;
        if(segment&&size==0&&(bytes[0]=='<'||bytes[0]=='{'||bytes[0]=='#'))throw new Problem("视频分段响应无效");
        await f.WriteAsync(bytes,0,count,ct);size+=count;
      }
      if(size==0||r.Content.Headers.ContentLength.HasValue&&size!=r.Content.Headers.ContentLength.Value)throw new Problem("下载长度不符");
    }
 }
 public async Task Fetch(Uri uri,FileStream file,bool video,CancellationToken ct,int depth=0){
    using(var r=await Get(uri,ct)){
      Uri source=r.RequestMessage.RequestUri;
      string mime=Convert.ToString(r.Content.Headers.ContentType).ToLowerInvariant();
      if(!video||!(source.AbsolutePath.ToLowerInvariant().Contains(".m3u8")||mime.Contains("mpegurl"))){
         await Copy(r,file,ct,false);return;
      }
      if(depth>2)throw new Problem("视频列表嵌套过深");
      string playlist;
      using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct))
      using(timeout.Token.Register(()=>r.Dispose())){
        timeout.CancelAfter(45000);
        await r.Content.LoadIntoBufferAsync(4194304);
        playlist=await r.Content.ReadAsStringAsync();
      }
      if(!playlist.TrimStart('\uFEFF',' ','\r','\n').StartsWith("#EXTM3U"))throw new Problem("视频播放列表无效");
      if(Regex.IsMatch(playlist,@"#EXT-X-(KEY:(?!METHOD=NONE)|SESSION-KEY|BYTERANGE|MEDIA:TYPE=AUDIO|GAP|DISCONTINUITY)"))
        throw new Problem("该视频分段含加密或特殊轨道，需要手动核对");
      string[] lines=playlist.Split('\n').Select(t=>t.Trim()).Where(t=>t.Length>0).ToArray();
      int best=-1;string pick=null;
      for(int i=0;i+1<lines.Length;i++)if(lines[i].StartsWith("#EXT-X-STREAM-INF:")){
        int rate;int.TryParse(Regex.Match(lines[i],@"BANDWIDTH=(\d+)").Groups[1].Value,out rate);
        if(rate>best){best=rate;pick=lines[i+1];}
      }
      if(pick!=null){await Fetch(new Uri(source,pick),file,true,ct,depth+1);return;}
      if(!lines.Contains("#EXT-X-ENDLIST"))throw new Problem("视频分段列表不完整");
      var parts=lines.Where(t=>!t.StartsWith("#")).ToList();
      string init=Regex.Match(playlist,"#EXT-X-MAP:URI=\"([^\"]+)\"").Groups[1].Value;
      if(init!="")parts.Insert(0,init);
      if(parts.Count==0)throw new Problem("视频分段为空");
      foreach(var part in parts)using(var sub=await Get(new Uri(source,part),ct)){
         await Copy(sub,file,ct,true);
      }
    }
 }
}
