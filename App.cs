using System;
using System.Windows.Forms;
using System.Drawing;
using System.IO;
using System.Net;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;

class App:Form {
 [System.Runtime.InteropServices.DllImport("user32.dll")]static extern bool SetProcessDPIAware();
 [STAThread] public static void Main(){
   SetProcessDPIAware();Application.EnableVisualStyles();
   ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
   Application.Run(new App());
 }
 internal static WebView2 Browser(){
   return new WebView2{Dock=DockStyle.Fill,CreationProperties=new CoreWebView2CreationProperties{
     UserDataFolder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"QAlbumBackup","WebView2-v11"),
     IsInPrivateModeEnabled=true,ProfileName="LocalBackup"}};
 }
 internal readonly WebView2 view=Browser();
 Space api;List<Album> list;
 string root=Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),report;
 bool busy=false,closing=false;
 CancellationTokenSource stop;
 string Target{get{return Path.Combine(root,"QQ空间备份"+(api!=null?"_"+api.User:""));}}
 public App(){
   Text="QQ 空间相册备份  1.1";StartPosition=FormStartPosition.CenterScreen;
   AutoScaleMode=AutoScaleMode.Dpi;AutoScaleDimensions=new SizeF(96,96);
   ClientSize=new Size(980,704);MinimumSize=new Size(790,600);
   var screen=Screen.FromPoint(Cursor.Position).WorkingArea;
   if(Width>screen.Width||Height>screen.Height)WindowState=FormWindowState.Maximized;
   if(String.IsNullOrEmpty(root))root=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
   Controls.Add(view);
   Shown+=async delegate{
     try{
       await view.EnsureCoreWebView2Async(null);
       var w=view.CoreWebView2;
       w.Settings.AreDefaultContextMenusEnabled=false;w.Settings.AreDevToolsEnabled=false;
       w.Settings.IsZoomControlEnabled=false;w.Settings.AreBrowserAcceleratorKeysEnabled=false;
       w.NewWindowRequested+=(s,e)=>e.Handled=true;
       w.NavigationStarting+=(s,e)=>{if(e.Uri!="about:blank"&&!e.Uri.StartsWith("data:text/html"))e.Cancel=true;};
       // Defer modal windows until the WebView2 callback has returned.
       w.WebMessageReceived+=(s,e)=>{
         var action=e.TryGetWebMessageAsString();
         BeginInvoke((Action)(async ()=>{
           if(IsDisposed||Disposing)return;
           try{await Command(action);}
           catch(Exception err){if(!IsDisposed)Status(Data.Error(err),"请检查保存位置或重新登录。",true,false);}
         }));
       };
       using(var reader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("Home.html")))
          w.NavigateToString(reader.ReadToEnd());
     }catch(Exception ex){
       MessageBox.Show("启动失败，请检查 WebView2 运行时和程序旁的 DLL。\n"+ex.GetType().Name,Text);Close();
     }
   };
   FormClosing+=(s,e)=>{if(busy){e.Cancel=true;closing=true;stop.Cancel();}};
   FormClosed+=delegate{if(api!=null)api.Dispose();};
 }
 internal void Post(object data){
   if(!IsDisposed && view.CoreWebView2!=null)view.CoreWebView2.PostWebMessageAsJson(Data.Json.Serialize(data));
 }
 void LocationInfo(){Post(new{type="path",path=Target,exists=Directory.Exists(Target)});}
 void Status(string text,string hint,bool warn=false,bool done=false){
   LocationInfo();Post(new{type="status",busy,text,hint,warn,done,report=!busy&&File.Exists(report)});
 }
 async Task Command(string action){
   if(action=="ready"){LocationInfo();return;}
   if(action=="open"&&Directory.Exists(Target)){Process.Start("explorer.exe","\""+Target+"\"");return;}
   if(busy){if(action=="stop")stop.Cancel();return;}
   if(action=="report"&&File.Exists(report)){Process.Start("explorer.exe","/select,\""+report+"\"");return;}
   if(action=="choose"){
      using(var dialog=new OpenFileDialog{Title="选择保存位置，进入目标文件夹后点「打开」",CheckFileExists=false,ValidateNames=false,CheckPathExists=true,FileName="保存到当前文件夹",InitialDirectory=root}){
        if(dialog.ShowDialog(this)==DialogResult.OK){
          string pick=Path.GetDirectoryName(dialog.FileName);
          if(!Directory.Exists(pick)||pick.StartsWith(@"\\")||new DriveInfo(Path.GetPathRoot(pick)).DriveType==DriveType.Network)throw new Problem("请选择本机硬盘或移动硬盘上的文件夹");
          root=pick;report=null;Status("已更改保存位置","将自动在该位置创建按 QQ 号命名的备份文件夹。");
        }
      }return;
   }
   if(action=="login"){
     using(var login=new Login()){
       if(login.ShowDialog(this)!=DialogResult.OK)return;
       if(api!=null)api.Dispose();
       api=login.Result;list=login.Albums;report=null;
       Post(new{type="albums",list,user=api.User});
       Status(api.ScanNote==""?"已读取 "+list.Count+" 个相册":api.ScanNote,"请核对账号和保存位置，准备好后开始备份。",api.ScanNote!="");
     }return;
   }
   if(action!="start"||api==null||list==null)return;
   if(Target.Length>100)throw new Problem("保存路径过长，请选择较短的上级文件夹");
   busy=true;stop=new CancellationTokenSource();report=null;
   Status("正在准备备份","停止后可再次开始，程序会校验并跳过已完成的文件。");
   var job=new Backup(api,Target,stop.Token,msg=>BeginInvoke((Action)(()=>Post(msg))));
   string text,hint;bool warn=true,done=false;
   try{
     await Task.Run(()=>job.Execute(list));
     warn=job.Problems>0;done=true;
     text=warn?"备份已结束，有 "+job.Problems+" 项失败或待核对":"已处理全部已列出的相册";
     hint="已保存 "+job.Saved+" 项，校验通过 "+job.Skipped+" 项。"+(warn||job.Fallback>0?"请在清单中核对失败记录和图片版本。":"可打开文件夹抽查照片和视频。");
   }catch(Exception ex){
     text=stop.IsCancellationRequested?"已停止，已完成的文件会保留":Data.Error(ex);
     hint="重新开始可校验已有文件并补下缺失项。请确认目录可写且未被其他任务占用。";
   }finally{busy=false;stop.Dispose();}
   report=job.ReportPath;Status(text,hint,warn,done);
   if(closing)Close();
 }
}
class Login:Form {
 internal WebView2 page=App.Browser();
 internal Space Result;internal List<Album> Albums;
 readonly Label label=new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,Text="正在初始化登录窗口…"};
 readonly Button read=new Button{Dock=DockStyle.Right,Width=210,Text="已登录，读取全部相册",BackColor=Color.FromArgb(0,120,104),ForeColor=Color.White,FlatStyle=FlatStyle.Flat,Enabled=false};
 CancellationTokenSource cancel=new CancellationTokenSource();
 public Login(){
   Text="QQ 空间官方登录  1.1  ·  qzone.qq.com";StartPosition=FormStartPosition.CenterParent;
   Font=new Font("Microsoft YaHei UI",10);ClientSize=new Size(1060,730);
   var area=Screen.FromPoint(Cursor.Position).WorkingArea;
   Size=new Size(Math.Min(Width,area.Width),Math.Min(Height,area.Height));
   var top=new Panel{Dock=DockStyle.Top,Height=66,Padding=new Padding(16,11,16,11),BackColor=Color.White};
   top.Controls.Add(label);top.Controls.Add(read);Controls.Add(page);Controls.Add(top);
   FormClosed+=delegate{cancel.Cancel();};
   Shown+=async delegate{
     try{
       await page.EnsureCoreWebView2Async(null);
       var web=page.CoreWebView2;
       web.Settings.IsWebMessageEnabled=false;
       web.Settings.IsPasswordAutosaveEnabled=false;
       web.Settings.IsGeneralAutofillEnabled=false;
       web.NewWindowRequested+=(s,e)=>e.Handled=true;
       web.DownloadStarting+=(s,e)=>e.Cancel=true;
       web.NavigationStarting+=(s,e)=>{
         Uri u;if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out u)||u.Scheme!="https"||!u.IdnHost.EndsWith(".qq.com"))e.Cancel=true;
         else Text="QQ 空间官方登录  1.1  ·  https://"+u.IdnHost;
       };
       web.NavigationCompleted+=(s,e)=>{
         if(cancel.IsCancellationRequested||IsDisposed||!read.Enabled)return;
         if(!e.IsSuccess){label.Text="页面加载未完成，请检查网络或按 Ctrl+R 重试。";return;}
         Uri current;
         if(Uri.TryCreate(web.Source,UriKind.Absolute,out current)&&current.Host=="user.qzone.qq.com"){
           label.Text="空间页面已打开，正在检查是否已登录。";
           BeginInvoke((Action)(async ()=>{if(!IsDisposed && read.Enabled)await LoadAlbums();}));
         }else label.Text="请用手机 QQ 扫码确认。如未自动返回，请在登录后点击右侧按钮。";
       };
       label.Text="正在打开 QQ 空间官方页面…";
       web.Navigate("https://qzone.qq.com/");read.Enabled=true;
     }catch{label.Text="登录窗口初始化失败，请检查 WebView2。";}
   };
   read.Click+=async delegate{await LoadAlbums();};
 }
 async Task LoadAlbums(){
      if(!read.Enabled || cancel.IsCancellationRequested)return;
      read.Enabled=false;Space fresh=null;
      try{
        var web=page.CoreWebView2;
        var session=(await web.CookieManager.GetCookiesAsync("https://user.qzone.qq.com/"))
          .Where(c=>new[]{"p_uin","uin","p_skey","skey"}.Contains(c.Name)).GroupBy(c=>c.Name).ToDictionary(g=>g.Key,g=>g.First().Value);
        fresh=new Space(session,web.Settings.UserAgent);
        label.Text="正在读取相册列表，请稍候…";
        Albums=await fresh.Albums(cancel.Token);
        cancel.Token.ThrowIfCancellationRequested();Result=fresh;fresh=null;DialogResult=DialogResult.OK;
      }catch(Exception ex){if(!IsDisposed){label.Text=Data.Error(ex);read.Enabled=true;}}
      finally{if(fresh!=null)fresh.Dispose();}
 }
}
