using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Collections.Generic;

class Notch : Window {
 static string dir=AppDomain.CurrentDomain.BaseDirectory;
 static string data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AgentRelay");
 [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h,int cmd);
 [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
 [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
 EventWaitHandle stop;
 Process monitor;
 Border box=new Border();
 Canvas blobLayer=new Canvas{IsHitTestVisible=false,Opacity=0};
 StackPanel list=new StackPanel();
 ScrollViewer scroll=new ScrollViewer();
 [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd,int index);
 [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd,int index,int style);
 [StructLayout(LayoutKind.Sequential)] struct Pixel {public int X,Y;}
 [DllImport("user32.dll")] static extern bool GetCursorPos(out Pixel p);
 static void Overlay(Window w,bool passive){
   w.ShowInTaskbar=false;
   w.SourceInitialized+=delegate{
     var hwnd=new System.Windows.Interop.WindowInteropHelper(w).Handle;
     int style=GetWindowLong(hwnd,-20);
     SetWindowLong(hwnd,-20,(style & ~0x40000) | 0x80 | (passive?0x08000000:0));
   };
 }
 class Blob {
   public System.Windows.Shapes.Ellipse el;
   public TranslateTransform move;
   public ScaleTransform scale;
   public double r,x,y,vx,vy,baseSpeed,sBase,sAmp,sFreq,sPhase;
 }
 Blob[] blobs;
 double blobClock;
 DateTime blobTick=DateTime.UtcNow;
 static Blob MakeBlob(double r,double x,double y,double vx,double vy,double baseSpeed,double sBase,double sAmp,double sFreq,double sPhase,Color c0,Color c1){
   var brush=new RadialGradientBrush();
   brush.GradientStops.Add(new GradientStop(c0,0));
   brush.GradientStops.Add(new GradientStop(c1,0.48));
   brush.GradientStops.Add(new GradientStop(Color.FromArgb(0,c1.R,c1.G,c1.B),0.76));
   brush.Freeze();
   var sc=new ScaleTransform(sBase,sBase,r,r);
   var mv=new TranslateTransform(x-r,y-r);
   var group=new TransformGroup();group.Children.Add(sc);group.Children.Add(mv);
   var el=new System.Windows.Shapes.Ellipse{Width=r*2,Height=r*2,Fill=brush,RenderTransform=group,IsHitTestVisible=false};
   return new Blob{el=el,move=mv,scale=sc,r=r,x=x,y=y,vx=vx,vy=vy,baseSpeed=baseSpeed,sBase=sBase,sAmp=sAmp,sFreq=sFreq,sPhase=sPhase};
 }
 void InitBlobs(){
   double w=Wide+60,h=300;
   blobs=new[]{
     MakeBlob(140,w*.78,h*.22,34,24,38,1.04,.24,.9,0,Color.FromArgb(190,255,96,48),Color.FromArgb(78,255,58,92)),
     MakeBlob(150,w*.24,h*.78,-30,-26,36,1.02,.26,.72,2.1,Color.FromArgb(190,42,130,255),Color.FromArgb(84,56,210,255)),
     MakeBlob(110,w*.50,h*.50,26,-32,34,1.05,.30,1.12,4.2,Color.FromArgb(145,255,168,46),Color.FromArgb(48,255,90,54))
   };
   blobLayer.Effect=new BlurEffect{Radius=44,RenderingBias=RenderingBias.Performance};
   foreach(var b in blobs)blobLayer.Children.Add(b.el);
 }
 void StepBlobs(DateTime now){
   if(blobs==null)return;
   double dt=Math.Min(.05,Math.Max(.001,(now-blobTick).TotalSeconds));
   blobTick=now;
   if(mode==Mode.Idle)return;
   double w=Math.Max(240,box.ActualWidth),h=Math.Max(120,box.ActualHeight),margin=16;
   blobClock+=dt;
   foreach(var b in blobs){
     b.x+=b.vx*dt;b.y+=b.vy*dt;
     if(b.x<margin){b.x=margin;b.vx=Math.Abs(b.vx);}else if(b.x>w-margin){b.x=w-margin;b.vx=-Math.Abs(b.vx);}
     if(b.y<margin){b.y=margin;b.vy=Math.Abs(b.vy);}else if(b.y>h-margin){b.y=h-margin;b.vy=-Math.Abs(b.vy);}
   }
   for(int i=0;i<blobs.Length;i++)for(int j=i+1;j<blobs.Length;j++){
     var a=blobs[i];var b=blobs[j];
     double dx=b.x-a.x,dy=b.y-a.y,dist=Math.Sqrt(dx*dx+dy*dy);
     if(dist>.1&&dist<115){
       double push=((115-dist)/115)*20*dt,nx=dx/dist,ny=dy/dist;
       a.vx-=nx*push;a.vy-=ny*push;b.vx+=nx*push;b.vy+=ny*push;
     }
   }
   foreach(var b in blobs){
     double spd=Math.Sqrt(b.vx*b.vx+b.vy*b.vy);
     if(spd>b.baseSpeed){double s=Math.Max(b.baseSpeed,spd*Math.Exp(-2.8*dt))/spd;b.vx*=s;b.vy*=s;}
     else if(spd>.01&&spd<b.baseSpeed*.6){double s=Math.Min(b.baseSpeed,spd+b.baseSpeed*.8*dt)/spd;b.vx*=s;b.vy*=s;}
     double sc=b.sBase+Math.Sin(blobClock*b.sFreq+b.sPhase)*b.sAmp;
     b.scale.ScaleX=sc;b.scale.ScaleY=sc;
     b.move.X=b.x-b.r;b.move.Y=b.y-b.r;
   }
 }
 double Slim=154, Wide=442, Cap=26;
 int rowHeight=58,titleSize=14,speed=245,delay=275,reach=10,timeout=9,maxRows=6;
 bool activity=true,sound=true;
 string settingsFile=Path.Combine(dir,"style.ini");
 DateTime settingsTime;
 void ReadSettings(){
   try{
     var time=File.GetLastWriteTimeUtc(settingsFile);
     if(time==settingsTime||!File.Exists(settingsFile))return;
     var map=new Dictionary<string,int>();
     foreach(var line in File.ReadAllLines(settingsFile)){
       var pair=line.Split('=');int v;
       if(pair.Length==2&&Int32.TryParse(pair[1],out v))map[pair[0]]=v;
     }
     Func<string,int,int,int> get=(key,min,max)=>Math.Max(min,Math.Min(max,map[key]));
     string[] required={"slim","wide","cap","row","size","font","speed","delay","reach","timeout","limit","count","radius"};
     if(!required.All(map.ContainsKey))return;
     Slim=get("slim",100,240);Wide=get("wide",380,680);Cap=get("cap",18,40);
     rowHeight=get("row",54,86);titleSize=get("size",12,17);speed=get("speed",80,500);
     delay=get("delay",100,1000);reach=get("reach",0,50);timeout=get("timeout",2,30);
     maxRows=get("limit",1,10);activity=get("count",0,1)==1;
     if(map.ContainsKey("sound"))sound=get("sound",0,1)==1;
     int radius=get("radius",0,30);
     flareRadius=radius;Shape();
     FontFamily=new FontFamily(new[]{"Segoe UI Variable Text, Segoe UI","Segoe UI","Arial"}[get("font",0,2)]);
     Width=Wide+60;targetHeight=-1;last="";settingsTime=time;
     Center();ShowMode(mode,true);
   }catch(IOException){}catch(UnauthorizedAccessException){}
 }
 TextBlock head=Label("",12,"#F3F3F5");
 DispatcherTimer clock=new DispatcherTimer();
 DateTime leave,refreshAt;
 bool demo;
 enum Mode { Idle, Alert, List }
 Mode mode;
 double targetHeight=26,targetWidth=214;
 string last="",lastRaw="";
 bool offline;
 Border headBar=new Border();
 Border footBar=new Border();
 TextBlock serversFootLabel=Label("Servers",11,"#9696A8");
 Border serversFootWrap;
 TextBlock summary=Label("",12.5,"#E4E4EC");
 static string CountText(int n,string noun){return n+" "+noun+(n==1?"":"s");}
 class Choice {public string label{get;set;} public string description{get;set;} public bool recommended{get;set;}}
 class Question {public string text{get;set;} public bool multi{get;set;} public bool custom{get;set;} public Choice[] choices{get;set;}}
 class Request {public string provider{get;set;} public string project{get;set;} public string session{get;set;} public string cwd{get;set;} public string tool{get;set;} public object input{get;set;} public Question[] form{get;set;} public long expires{get;set;}}
 readonly System.Web.Script.Serialization.JavaScriptSerializer json=new System.Web.Script.Serialization.JavaScriptSerializer();
 readonly Dictionary<string,string> drafts=new Dictionary<string,string>();
 readonly Dictionary<string,long> hidden=new Dictionary<string,long>();
 readonly Dictionary<string,string> prevStatus=new Dictionary<string,string>();
 System.Security.Cryptography.RSACryptoServiceProvider signer;
 string expanded="";
 Action activeAllow,activeDeny;
 static long RowUpdated(string[] r){long v;return r.Length>13&&Int64.TryParse(r[13],out v)?v:0;}
 void LoadHidden(){
   if(demo)return;
   try{
     var f=Path.Combine(data,"hidden.tsv");
     if(!File.Exists(f))return;
     foreach(var line in File.ReadAllLines(f)){
       var p=line.Split('\t');long ts;
       if(p.Length==2&&Int64.TryParse(p[1],out ts))hidden[p[0]]=ts;
     }
   }catch{}
 }
 void SaveHidden(){
   if(demo)return;
   try{
     Directory.CreateDirectory(data);
     var f=Path.Combine(data,"hidden.tsv");
     File.WriteAllLines(f,hidden.Select(kv=>kv.Key+"\t"+kv.Value));
   }catch{}
 }
 void HideChat(string[] r){
   string id=r[5];
   hidden[id]=RowUpdated(r);
   SaveHidden();
   if(expanded==Key(r)){expanded="";SetTyping(false);}
   ApplyRows(lastRaw);
 }
 void PlayChime(){
   if(!sound||demo)return;
   try{System.Media.SystemSounds.Asterisk.Play();}catch{}
 }
 void InitKey(){
   signer=new System.Security.Cryptography.RSACryptoServiceProvider(2048);signer.PersistKeyInCsp=false;
   var pub=signer.ExportParameters(false);
   Func<byte[],string> enc=b=>Convert.ToBase64String(b).TrimEnd('=').Replace('+','-').Replace('/','_');
   File.WriteAllText(Path.Combine(data,"review-key.json"),json.Serialize(new{kty="RSA",n=enc(pub.Modulus),e=enc(pub.Exponent)}));
 }
 bool Respond(string id,string raw,string action,string[] answers){
   try{
     if(demo||signer==null||!Regex.IsMatch(id,"^[a-f0-9]{32}$"))return false;
     var req=Path.Combine(data,"requests",id+".txt");
     if(!File.Exists(req)||File.ReadAllText(req)!=raw||json.Deserialize<Request>(raw).expires<=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())return false;
     var payload=json.Serialize(new{action=action,answers=answers});
     var bytes=System.Text.Encoding.UTF8.GetBytes(id+"\n"+raw+"\n"+payload);
     string sig=Convert.ToBase64String(signer.SignData(bytes,"SHA256"));
     var file=Path.Combine(data,"responses",id+".txt");
     File.WriteAllText(file+".new",json.Serialize(new{payload=payload,signature=sig}));
     File.Move(file+".new",file);return true;
   }catch(Exception){return false;}
 }
 static TextBlock Wrap(string text,double size,string color){
   var v=Label(text,size,color);v.TextWrapping=TextWrapping.Wrap;v.TextTrimming=TextTrimming.None;v.Margin=new Thickness(0,3,0,5);return v;
 }
 void SetTyping(bool yes){
   var h=new System.Windows.Interop.WindowInteropHelper(this).Handle;
   if(h==IntPtr.Zero)return;
   int style=GetWindowLong(h,-20);
   SetWindowLong(h,-20,yes?style&~0x08000000:style|0x08000000);
 }
 bool Direct(string[] r){
   return r[0]=="waiting"&&Regex.IsMatch(r[6],"^[a-f0-9]{32}$")&&File.Exists(Path.Combine(data,"requests",r[6]+".txt"));
 }
 void Inspect(string[] r){
   AcknowledgeAll();
   if(!Direct(r)){if(!demo)Jump(r);return;}
   expanded=expanded==Key(r)?"":Key(r);
   SetTyping(expanded!="");
   ShowMode(Mode.List,true);
   if(expanded!="")Activate();
 }
 void Section(StackPanel panel,string[] row,string id,string raw,Request req,Question[] questions){
   var form=new StackPanel{Margin=new Thickness(0,0,0,8)};
   panel.Children.Add(new Border{Background=ColorOf("#D00C0D14"),BorderBrush=ColorOf("#1AFFFFFF"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Padding=new Thickness(13,10,13,4),Margin=new Thickness(2,0,2,8),Child=form});
   var inputs=new List<Func<string>>();
   var feedback=Wrap("",12,"#FFBA8B");feedback.Visibility=Visibility.Collapsed;
   var bar=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,6,0,0)};
   Action<string> warn=t=>{feedback.Text=t;feedback.Visibility=Visibility.Visible;};
   if(req!=null){
     form.Children.Add(Wrap(req.provider+"   /   "+req.tool+"   "+req.cwd,12,"#B6B7C6"));
   }
   if(req!=null&&questions.Length==0){
     form.Children.Add(Wrap("Allow this action once?",14,"#FFFFFF"));
     var args=Wrap(json.Serialize(req.input),12.5,"#D5D7E4");args.FontFamily=new FontFamily("Consolas");form.Children.Add(args);
     Action<string> send=decision=>{
       if(Respond(id,raw,decision,null)){bar.IsEnabled=false;activeAllow=null;activeDeny=null;warn("Response queued");}
       else warn("Request expired or unavailable. Check the agent.");
     };
     Action doDeny=delegate{if(bar.IsEnabled)send("deny");};
     bar.Children.Add(ActionBox("Deny [D]","#4A2B30",doDeny));
     bool armed=false;Border allow=null;
     Action doAllow=delegate{
       if(!bar.IsEnabled)return;
       if(!armed){armed=true;((TextBlock)allow.Child).Text="Confirm [A]";return;}
       send("allow");
     };
     allow=ActionBox("Allow [A]","#215A46",doAllow);bar.Children.Add(allow);
     if(activeAllow==null){activeAllow=doAllow;activeDeny=doDeny;}
   }else{
     for(int i=0;i<questions.Length;i++){
       var q=questions[i];var opts=q.choices??new Choice[0];
       string key=Key(row)+"|"+id+"|"+i+"|";
       var prompt=Wrap((questions.Length>1?(i+1)+". ":"")+q.text,14,"#FFFFFF");prompt.FontWeight=FontWeights.SemiBold;form.Children.Add(prompt);
       if(opts.Length>0)form.Children.Add(Wrap(q.multi?"Select one or more":"Select one",11.5,"#A6A6B1"));
       var checks=new List<System.Windows.Controls.Primitives.ToggleButton>();
       string group=Guid.NewGuid().ToString();
       TextBox answer=null;
       for(int j=0;j<opts.Length;j++){
         var opt=opts[j];string slot=key+j;
         System.Windows.Controls.Primitives.ToggleButton toggle=q.multi?(System.Windows.Controls.Primitives.ToggleButton)new CheckBox():new RadioButton{GroupName=group};
         var copy=new StackPanel{MaxWidth=Math.Max(160,Wide-120)};
         var title=Wrap(opt.label,13,"#F4F4F7");title.Margin=new Thickness(5,0,0,1);copy.Children.Add(title);
         if(opt.recommended&&!Regex.IsMatch(opt.label,@"(?i)\(recommended\)"))copy.Children.Add(Wrap("Recommended",11.5,"#9BC8FF"));
         if(!String.IsNullOrEmpty(opt.description))copy.Children.Add(Wrap(opt.description,12,"#B1B2BE"));
         toggle.Content=copy;toggle.IsChecked=drafts.ContainsKey(slot);toggle.Tag=opt.label;
         toggle.VerticalContentAlignment=VerticalAlignment.Center;toggle.Cursor=Cursors.Hand;
         var tile=new Border{Child=toggle,Background=ColorOf(toggle.IsChecked==true?"#2F3350":"#18FFFFFF"),CornerRadius=new CornerRadius(8),Padding=new Thickness(9,7,9,7),Margin=new Thickness(0,1,0,4)};
         toggle.Checked+=delegate{drafts[slot]="1";tile.Background=ColorOf("#2F3350");if(!q.multi&&answer!=null)answer.Clear();};
         toggle.Unchecked+=delegate{drafts.Remove(slot);tile.Background=ColorOf("#18FFFFFF");};
         checks.Add(toggle);form.Children.Add(tile);
       }
       if(opts.Length==0||q.custom){
         if(opts.Length!=0)form.Children.Add(Wrap("Other answer",12,"#ADAEBA"));
         string textKey=key+"text";
         answer=new TextBox{Text=drafts.ContainsKey(textKey)?drafts[textKey]:"",TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,MinHeight=34,MaxHeight=100,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(8,5,8,5),Margin=new Thickness(0,2,0,8),FontSize=13,Background=ColorOf("#24242A"),Foreground=Brushes.White,CaretBrush=Brushes.White,BorderBrush=ColorOf("#4D4D59")};
         answer.PreviewMouseDown+=delegate{SetTyping(true);Activate();answer.Focus();};
         answer.TextChanged+=delegate{drafts[textKey]=answer.Text;if(!q.multi&&answer.Text.Trim()!="")foreach(var chk in checks)chk.IsChecked=false;};
         form.Children.Add(answer);
       }
       inputs.Add(delegate{
         var picks=checks.Where(c=>c.IsChecked==true).Select(c=>(string)c.Tag).ToList();
         if(answer!=null&&answer.Text.Trim()!="")picks.Add(answer.Text.Trim());
         return String.Join(", ",picks);
       });
     }
     bar.Children.Add(ActionBox("Submit answers","#4545A4",delegate{
       var values=inputs.Select(fn=>fn()).ToArray();
       if(values.Any(String.IsNullOrWhiteSpace)){warn("Answer each question first.");return;}
       if(Respond(id,raw,"answer",values)){bar.IsEnabled=false;warn("Response queued");}
       else warn("Request expired. Answer in the agent.");
     }));
   }
   if(!demo)bar.Children.Insert(0,ActionBox("Open chat","#24FFFFFF",delegate{Jump(row);}));
   form.Children.Add(feedback);form.Children.Add(bar);
 }
 StackPanel Details(string[] r){
   activeAllow=null;activeDeny=null;
   var panel=new StackPanel();
   var ids=(r.Length>11&&r[11]!=""?r[11]:r[6]).Split(',').Where(x=>Regex.IsMatch(x,"^[a-f0-9]{32}$"));
   foreach(string id in ids){
     try{
       var raw=File.ReadAllText(Path.Combine(data,"requests",id+".txt"));
       var req=json.Deserialize<Request>(raw);
       if(req.provider+":"+req.session!=r[5]||req.expires<=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())continue;
       Section(panel,r,id,raw,req,req.form??new Question[0]);
     }catch(Exception){continue;}
   }
   return panel;
 }
 List<string[]> rows=new List<string[]>();
 HashSet<string> seen=new HashSet<string>();
 HashSet<string> dismissed=new HashSet<string>();
 List<string> pinnedKeys=new List<string>();
 static string Key(string[] r){return r[5]+"|"+(r.Length>12?r[12]:"")+"|"+(r[6]!=""?r[6]:r.Length>7?r[7]:"");}
 bool HasUnseenAlerts(){return rows.Any(r=>r[0]=="waiting"&&!dismissed.Contains(Key(r)));}
 void AcknowledgeAll(){foreach(var r in rows.Where(x=>x[0]=="waiting"))dismissed.Add(Key(r));}
 static Brush ColorOf(string c){return (Brush)new BrushConverter().ConvertFromString(c);}
 static TextBlock Label(string s,double size,string color){
   return new TextBlock{Text=s,FontSize=size,Foreground=ColorOf(color),TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
 }
 static Border ActionBox(string s,string color,Action act,double fixedWidth=0){
   var t=Label(s,fixedWidth>0?11:11.5,"#FFFFFF");t.FontWeight=FontWeights.SemiBold;
   t.HorizontalAlignment=HorizontalAlignment.Center;t.TextAlignment=TextAlignment.Center;
   var b=new Border{Background=ColorOf(color),Child=t,Padding=fixedWidth>0?new Thickness(0):new Thickness(11,5,11,6),CornerRadius=new CornerRadius(13),Margin=new Thickness(4,0,0,0),Cursor=Cursors.Hand,VerticalAlignment=VerticalAlignment.Center};
   if(fixedWidth>0){b.Width=fixedWidth;b.Height=26;}
   b.MouseLeftButtonUp+=(o,e)=>{e.Handled=true;act();};b.MouseEnter+=delegate{b.Opacity=.82;};b.MouseLeave+=delegate{b.Opacity=1;};return b;
 }
 // Open 5h limit arc (0..100%) with NO full-circle outline; red when weekly remaining <= 15%
 static FrameworkElement LimitArc(int pct,int weeklyRem){
   double clamped=Math.Max(2,Math.Min(99.8,pct));
   double rad=(clamped/100.0)*Math.PI*2.0;
   double r=4.4,cx=6,cy=6;
   double ex=cx+r*Math.Sin(rad),ey=cy-r*Math.Cos(rad);
   var geo=new StreamGeometry();
   using(var c=geo.Open()){
     c.BeginFigure(new Point(cx,cy-r),false,false);
     c.ArcTo(new Point(ex,ey),new Size(r,r),0,clamped>50,SweepDirection.Clockwise,true,false);
   }
   geo.Freeze();
   bool red=weeklyRem>=0&&weeklyRem<=15;
   var path=new System.Windows.Shapes.Path{
     Data=geo,Width=12,Height=12,Margin=new Thickness(5,1,5,0),VerticalAlignment=VerticalAlignment.Center,
     Stroke=ColorOf(red?"#FF453A":"#F0F0F5"),StrokeThickness=1.85,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
     ToolTip="5h limit: "+pct+"% used"+(weeklyRem>=0?"  \u00B7  Weekly: "+weeklyRem+"% left":"")
   };
   return path;
 }
 void Center(){
   var src=PresentationSource.FromVisual(this);
   double scale=src==null?1:src.CompositionTarget.TransformFromDevice.M11;
   Left=(GetSystemMetrics(0)*scale-Width)/2;Top=0;
 }
 static DoubleAnimation Motion(double end,int ms){
   return new DoubleAnimation(end,TimeSpan.FromMilliseconds(ms)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
 }
 int flareRadius=16;
 void Shape(){
   double w=box.ActualWidth,h=box.ActualHeight;
   if(w<62||h<1)return;
   double r=Math.Min(flareRadius,h/2),l=30,b=w-30,k=.5522847498*r;
   var g=new StreamGeometry();
   using(var c=g.Open()){
     c.BeginFigure(new Point(l-r,0),true,true);
     c.LineTo(new Point(b+r,0),true,false);
     c.BezierTo(new Point(b+r-k,0),new Point(b,r-k),new Point(b,r),true,false);
     c.LineTo(new Point(b,h-r),true,false);
     c.BezierTo(new Point(b,h-r+k),new Point(b-r+k,h),new Point(b-r,h),true,false);
     c.LineTo(new Point(l+r,h),true,false);
     c.BezierTo(new Point(l+r-k,h),new Point(l,h-r+k),new Point(l,h-r),true,false);
     c.LineTo(new Point(l,r),true,false);
     c.BezierTo(new Point(l,r-k),new Point(l-r+k,0),new Point(l-r,0),true,false);
   }
   g.Freeze();box.Clip=g;
 }
 Border settings;
 bool configuring,showingServers,busy;
 string pairingText="",serversText="",notice="";
 string[][] connections=new string[0][];
 string[][] servers=new string[0][];
 static readonly string[] KnownProviders={"T3","Codex","Claude","Antigravity","Cursor","VSCode"};
 static bool Paired(string status){return status=="Interactive"||status=="Configured"||status=="Read only";}
 static string Display(string name){return name=="T3"||name=="T3 Code"?"T3":name=="Claude"||name=="Claude Code"?"Claude":name=="VSCode"?"VS Code":name;}
 void LoadConnections(string raw){
   pairingText=raw;
   connections=raw.Split('\n').Select(x=>x.TrimEnd('\r').Split('\t')).Where(x=>x.Length==2&&KnownProviders.Contains(x[0])).ToArray();
 }
 void LoadServers(string raw){
   serversText=raw;
   servers=raw.Split('\n').Select(x=>x.TrimEnd('\r').Split('\t')).Where(x=>x.Length>=4&&x[0]!="").ToArray();
   serversFootLabel.Text=servers.Length>0?"Servers ("+servers.Length+")":"Servers";
   if(serversFootWrap!=null)serversFootWrap.Visibility=servers.Length>0?Visibility.Visible:Visibility.Collapsed;
 }
 void ToggleSettings(){
   if(busy)return;
   showingServers=false;configuring=!configuring;notice="";
   ShowMode(Mode.List,true);scroll.ScrollToTop();
   leave=DateTime.UtcNow.AddMilliseconds(900);
 }
 void ToggleServers(){
   if(busy)return;
   configuring=false;showingServers=!showingServers;notice="";
   ShowMode(Mode.List,true);scroll.ScrollToTop();
   leave=DateTime.UtcNow.AddMilliseconds(900);
 }
 Border EmptyCard(){
   int n=connections.Count(x=>Paired(x[1]));
   var dock=new DockPanel();
   var link=ActionBox(n==0?"Pair an app":"Connections",n==0?"#453FA5":"#1EFFFFFF",ToggleSettings);
   DockPanel.SetDock(link,Dock.Right);dock.Children.Add(link);
   var glyph=Label("\uE8BD",20,"#B4B5FF");glyph.FontFamily=new FontFamily("Segoe MDL2 Assets");glyph.HorizontalAlignment=HorizontalAlignment.Center;
   var tile=new Border{Width=38,Height=38,CornerRadius=new CornerRadius(12),Background=ColorOf("#1AFFFFFF"),Child=glyph,Margin=new Thickness(0,0,12,0)};
   DockPanel.SetDock(tile,Dock.Left);dock.Children.Add(tile);
   var lines=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)};
   var title=Label(offline?"Monitor offline":"No chats active",14.5,"#FAFAFC");title.FontWeight=FontWeights.SemiBold;lines.Children.Add(title);
   var desc=Label(offline?"Check your connections":n==0?"No apps paired yet":CountText(n,"app")+" paired  \u00B7  Listening",12,"#A8A8B8");
   desc.Margin=new Thickness(0,3,0,0);lines.Children.Add(desc);dock.Children.Add(lines);
   return new Border{Height=76,Padding=new Thickness(6,0,4,0),Child=dock};
 }
 void ChangePairing(string key,string flag){
   if(busy||demo)return;
   busy=true;notice="Updating "+Display(key)+"...";ShowMode(Mode.List,true);
   try{
     var start=new ProcessStartInfo(File.ReadAllText(Path.Combine(dir,"node.txt")).Trim(),"\""+Path.Combine(dir,"setup.cjs")+"\" --only="+key+" "+flag){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=dir};
     var proc=Process.Start(start);
     var poll=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(150)};
     poll.Tick+=delegate{
       if(!proc.HasExited)return;
       poll.Stop();busy=false;
       notice=proc.ExitCode!=0?"Check app settings and try again.":key=="T3"?"Updated. Checking the local reader...":"Restart "+Display(key)+" to load changes.";
       proc.Dispose();last="";leave=DateTime.UtcNow.AddSeconds(2);
       ShowMode(Mode.List,true);
     };
     poll.Start();
   }catch(Exception){busy=false;notice="Unable to start the local setup tool.";ShowMode(Mode.List,true);}
 }
 void ConnectionRows(){
   for(int idx=0;idx<connections.Length;idx++){
     var pair=connections[idx];
     string key=pair[0],status=pair[1];bool linked=Paired(status);
     var d=new DockPanel();
     if(!demo&&status!="Not found"&&status!="Check settings"){
       var toggle=ActionBox(linked?"Disconnect":"Connect",linked?"#1EFFFFFF":"#433D99",delegate{ChangePairing(key,linked?"--remove":"");});
       DockPanel.SetDock(toggle,Dock.Right);d.Children.Add(toggle);
       if(linked&&(key=="Claude"||key=="Codex")){
         var permissions=ActionBox(status=="Interactive"?"Alerts only":"Enable review","#1EFFFFFF",delegate{ChangePairing(key,status=="Interactive"?"":"--interactive");});
         DockPanel.SetDock(permissions,Dock.Right);d.Children.Add(permissions);
       }
     }
     var labels=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
     var name=Label(Display(key),13.5,"#FAFAFA");name.FontWeight=FontWeights.SemiBold;labels.Children.Add(name);
     string desc=status=="Interactive"?"Permission review & questions":status=="Configured"?"Activity & question hooks":status=="Read only"?"Local database":status=="Not found"?"Launch the app first":status=="Reader error"?"Check Python and T3":status;
     labels.Children.Add(Label(desc,11.5,linked?"#8ADBA6":"#A8A8B8"));
     d.Children.Add(labels);
     list.Children.Add(new Border{Height=52,Padding=new Thickness(4,0,2,0),Child=d,BorderBrush=ColorOf("#14FFFFFF"),BorderThickness=new Thickness(0,idx>0?1:0,0,0)});
   }
   var note=Label(notice!=""?notice:offline?"Monitor offline. Restart Relay.":connections.Length==0?"Checking local apps...":"Auto-pairs detected apps. Restart an app after first hook setup.",11.5,"#A8A8B8");
   note.Height=34;note.TextAlignment=TextAlignment.Center;note.ToolTip=note.Text;list.Children.Add(note);
 }
 void ServerRows(){
   for(int idx=0;idx<servers.Length;idx++){
     var srv=servers[idx];
     string port=srv[0],pidStr=srv[1],procName=srv[2],url=srv[3];
     var d=new DockPanel();
     var stopBtn=ActionBox("Stop","#36FF453A",delegate{
       if(demo)return;
       int pid;if(Int32.TryParse(pidStr,out pid)&&pid>0){try{Process.GetProcessById(pid).Kill();notice="Stopped localhost:"+port;ShowMode(Mode.List,true);}catch{notice="Could not stop PID "+pid;ShowMode(Mode.List,true);}}
     });
     DockPanel.SetDock(stopBtn,Dock.Right);d.Children.Add(stopBtn);
     var openBtn=ActionBox("Open","#1EFFFFFF",delegate{
       if(!demo)try{Process.Start(url);}catch{}
     });
     DockPanel.SetDock(openBtn,Dock.Right);d.Children.Add(openBtn);
     var labels=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
     var name=Label("localhost:"+port,13.5,"#FAFAFA");name.FontWeight=FontWeights.SemiBold;labels.Children.Add(name);
     labels.Children.Add(Label(procName+"  \u00B7  PID "+pidStr,11.5,"#8ADBA6"));
     d.Children.Add(labels);
     list.Children.Add(new Border{Height=52,Padding=new Thickness(4,0,2,0),Child=d,BorderBrush=ColorOf("#14FFFFFF"),BorderThickness=new Thickness(0,idx>0?1:0,0,0)});
   }
   var note=Label(notice!=""?notice:servers.Length==0?"No local dev servers detected.":"Listening localhost dev ports (3000-9999 & Studio).",11.5,"#A8A8B8");
   note.Height=34;note.TextAlignment=TextAlignment.Center;list.Children.Add(note);
 }
 void ShowMode(Mode next,bool redraw=false){
   if(next==Mode.Alert&&!HasUnseenAlerts())next=Mode.Idle;
   if(mode==next&&!redraw)return;
   bool changed=mode!=next;
   mode=next;
   bool idle=mode==Mode.Idle;
   int alertCount=rows.Count(r=>r[0]=="waiting");
   var unseen=rows.Where(r=>r[0]=="waiting"&&!dismissed.Contains(Key(r))).ToList();
   double extra=0,offset=0;
   list.Children.Clear();
   activeAllow=null;activeDeny=null;
   if(idle){configuring=false;showingServers=false;pinnedKeys.Clear();}
   bool drawer=configuring||showingServers;
   int shownCount=0;
   if(configuring)ConnectionRows();
   else if(showingServers)ServerRows();
   else if(!idle){
     List<string[]> displayRows;
     if(mode==Mode.Alert){
       displayRows=unseen.Count>0?unseen:rows.Where(r=>r[0]=="waiting").ToList();
       pinnedKeys=displayRows.Select(Key).ToList();
     }else{
       displayRows=rows.OrderBy(r=>{
         int p=pinnedKeys.IndexOf(Key(r));
         return p>=0?p:(r[0]=="waiting"?1000:2000);
       }).ToList();
     }
     shownCount=displayRows.Count;
     foreach(var r in displayRows){
       if(waitingExpanded(r))offset=list.Children.Count*rowHeight;
       list.Children.Add(Card(r,list.Children.Count>0));
       if(waitingExpanded(r)){
         var inner=Details(r);inner.Measure(new Size(Wide-28,Double.PositiveInfinity));
         extra=Math.Ceiling(inner.DesiredSize.Height);
         inner.ClipToBounds=true;
         inner.BeginAnimation(FrameworkElement.HeightProperty,new DoubleAnimation(0,extra,TimeSpan.FromMilliseconds(speed)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
         list.Children.Add(inner);
       }
     }
     if(list.Children.Count==0){
       list.Children.Add(EmptyCard());
     }
     if(changed)scroll.ScrollToTop();
   }
   double limit=Math.Floor(SystemParameters.PrimaryScreenHeight*.8);
   bool empty=!drawer&&rows.Count==0;
   bool alertMode=mode==Mode.Alert&&!drawer;
   bool showTopBar=!idle&&drawer;
   bool showFootBar=!idle&&!drawer&&!alertMode&&!empty;
   double headerH=drawer?38:0;
   double footH=showFootBar?26:0;
   headBar.Height=headerH;
   headBar.Visibility=showTopBar?Visibility.Visible:Visibility.Collapsed;
   footBar.Visibility=showFootBar?Visibility.Visible:Visibility.Collapsed;
   scroll.Margin=new Thickness(12,empty?0:showTopBar?headerH+2:6,12,empty?0:footH+4);
   summary.IsHitTestVisible=false;
   summary.Inlines.Clear();
   if(configuring){
     summary.Inlines.Add(new System.Windows.Documents.Run("Connections"){Foreground=ColorOf("#E4E4EC"),FontWeight=FontWeights.SemiBold});
   }else if(showingServers){
     summary.Inlines.Add(new System.Windows.Documents.Run("Local dev servers"){Foreground=ColorOf("#E4E4EC"),FontWeight=FontWeights.SemiBold});
   }
   summary.HorizontalAlignment=HorizontalAlignment.Left;
   summary.Margin=new Thickness(0,0,90,0);
   settings.Visibility=drawer?Visibility.Visible:Visibility.Collapsed;
   ((TextBlock)settings.Child).Text="Back";
   box.Background=idle?Brushes.Black:ColorOf("#090B13");
   double idleWidth=alertCount>0?Math.Max(Slim,188):Slim;
   double w=(idle?idleWidth:Wide)+60;
   int drawerRows=configuring?connections.Length:servers.Length;
   double h=idle?Cap:Math.Min(limit,empty?76:drawer?Math.Min(limit,headerH+drawerRows*52+40):headerH+footH+10+Math.Min(maxRows,shownCount)*rowHeight+extra);
   if(extra>0)scroll.ScrollToVerticalOffset(offset);
   if(changed||h!=targetHeight||w!=targetWidth){
     targetHeight=h;targetWidth=w;
     box.BeginAnimation(WidthProperty,Motion(w,idle?speed*4/5:speed));
     box.BeginAnimation(HeightProperty,Motion(h,idle?speed*4/5:speed));
     head.BeginAnimation(OpacityProperty,Motion(idle?1:0,idle?220:55));
     blobLayer.BeginAnimation(OpacityProperty,Motion(idle?0:.50,idle?180:320));
     headBar.BeginAnimation(OpacityProperty,Motion(showTopBar?1:0,idle?65:220));
     footBar.BeginAnimation(OpacityProperty,Motion(showFootBar?1:0,idle?65:220));
     scroll.BeginAnimation(OpacityProperty,Motion(idle?0:1,idle?65:235));
   }
   scroll.IsHitTestVisible=!idle;
 }
 FrameworkElement Indicator(string[] row,bool working){
   var indicator=new Grid{Width=20,Height=20,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(2,0,8,0),Background=Brushes.Transparent};
   if(working){
     indicator.IsHitTestVisible=false;
     var rotor=new RotateTransform();
     var arc=new System.Windows.Shapes.Path{
       Data=Geometry.Parse("M 7,1.5 A 5.5,5.5 0 1 1 1.5,7"),
       Width=14,Height=14,
       Stroke=ColorOf("#D7D9E0"),StrokeThickness=1.8,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
       RenderTransformOrigin=new Point(.5,.5),RenderTransform=rotor
     };
     indicator.Children.Add(arc);
     arc.Loaded+=delegate{rotor.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(850)){RepeatBehavior=RepeatBehavior.Forever});};
     arc.Unloaded+=delegate{rotor.BeginAnimation(RotateTransform.AngleProperty,null);};
   }else{
     var dot=new System.Windows.Shapes.Ellipse{Width=7,Height=7,Fill=ColorOf("#00D62E")};
     // 1.5x bigger red X (arm length 5.3px == 1.5 * 3.535px)
     var xMark=new System.Windows.Shapes.Path{
       Data=Geometry.Parse("M 3.25,3.25 L 10.75,10.75 M 10.75,3.25 L 3.25,10.75"),
       Width=14,Height=14,Opacity=0,
       Stroke=ColorOf("#FF453A"),StrokeThickness=1.85,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round
     };
     indicator.Children.Add(dot);
     indicator.Children.Add(xMark);
     indicator.Cursor=Cursors.Hand;
     indicator.ToolTip="Hide chat until new activity";
     indicator.MouseEnter+=delegate{dot.Opacity=0;xMark.Opacity=1;};
     indicator.MouseLeave+=delegate{dot.Opacity=1;xMark.Opacity=0;};
     indicator.MouseLeftButtonUp+=(o,e)=>{e.Handled=true;HideChat(row);};
   }
   return indicator;
 }
 bool waitingExpanded(string[] r){return r[0]=="waiting"&&expanded==Key(r);}
 Border Card(string[] r,bool divider){
   bool waiting=r[0]=="waiting",active=r[0]=="running";
   var outer=new Border{BorderBrush=ColorOf("#14FFFFFF"),BorderThickness=new Thickness(0,divider?1:0,0,0),Padding=new Thickness(0,1,0,1)};
   var card=new Border{Height=rowHeight-2,CornerRadius=new CornerRadius(10),Padding=new Thickness(6,0,6,0),Background=Brushes.Transparent,Cursor=Cursors.Hand};
   card.MouseEnter+=delegate{card.Background=ColorOf("#10FFFFFF");};
   card.MouseLeave+=delegate{card.Background=Brushes.Transparent;};
   card.MouseLeftButtonUp+=(o,e)=>{e.Handled=true;Inspect(r);};
   var dock=new DockPanel();card.Child=dock;
   string label=waiting?(waitingExpanded(r)?"Close":r.Length>14&&r[14]=="answer"?"Reply":"Review"):"Open chat";
   var action=ActionBox(label,waiting?"#783D22":"#1CFFFFFF",delegate{Inspect(r);},68);
   DockPanel.SetDock(action,Dock.Right);dock.Children.Add(action);
   var icon=Indicator(r,active);DockPanel.SetDock(icon,Dock.Right);dock.Children.Add(icon);
   var lines=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)};
   var titleRow=new DockPanel();
   string prov=Display(r[1]);
   string project=r[2]=="Session"||r[2]==""?prov:r[2];
   string branch=r.Length>15?r[15]:"";
   if(branch!=""){
     var bText=Label(branch,10.5,"#A3A8BD");bText.FontFamily=new FontFamily("Consolas, Segoe UI");bText.MaxWidth=110;
     var bBadge=new Border{Child=bText,Background=ColorOf("#14FFFFFF"),CornerRadius=new CornerRadius(5),Padding=new Thickness(5,1,5,1),Margin=new Thickness(6,1,0,0),VerticalAlignment=VerticalAlignment.Center};
     DockPanel.SetDock(bBadge,Dock.Right);titleRow.Children.Add(bBadge);
   }
   var name=Label(project,titleSize,"#F7F7FB");name.FontWeight=FontWeights.SemiBold;titleRow.Children.Add(name);
   lines.Children.Add(titleRow);

   int lim5h=-1,lim7d=-1;
   if(r.Length>17&&Int32.TryParse(r[17],out lim5h)){}else lim5h=-1;
   if(r.Length>18&&Int32.TryParse(r[18],out lim7d)){}else lim7d=-1;
   string tool=r.Length>16?r[16]:"";
   string detail=r.Length>7?r[7]:"";
   var subRow=new DockPanel{Margin=new Thickness(0,2,0,0)};
   var appLabel=Label(prov,titleSize-1.5,"#C4C4D2");appLabel.FontWeight=FontWeights.Medium;
   DockPanel.SetDock(appLabel,Dock.Left);subRow.Children.Add(appLabel);
   if(lim5h>=0){
     var arc=LimitArc(lim5h,lim7d);
     DockPanel.SetDock(arc,Dock.Left);subRow.Children.Add(arc);
   }
   string tail="";
   if(activity&&r[4].Contains("context"))tail+=(tail==""?"":"  \u00B7  ")+r[4];
   if(active&&tool!="")tail+=(tail==""?"":"  \u00B7  ")+"Running "+tool;
   if(detail!="")tail+=(tail==""?"":"  \u00B7  ")+detail;
   if(tail==""&&r[4]!=""&&!r[4].Contains("session log")&&!r[4].Contains("observer event"))tail=r[4];
   if(tail!=""){
     var line=Label((lim5h>=0?"":"  ")+"\u00B7  "+tail,titleSize-1.5,"#B2B2C0");
     line.ToolTip=prov+" \u00B7 "+tail;
     subRow.Children.Add(line);
   }
   lines.Children.Add(subRow);
   dock.Children.Add(lines);outer.Child=card;return outer;
 }
 void Jump(string[] r){
   int pid;
   string thread=r.Length>9&&r[9]!=""?r[9]:r[5];
   if(r.Length>8 && Regex.IsMatch(r[8],@"^[a-zA-Z0-9_-]{1,80}$") && Regex.IsMatch(thread,@"^T3:[a-zA-Z0-9_:-]{1,115}$") && Microsoft.Win32.Registry.ClassesRoot.OpenSubKey("t3code")!=null){
     try{Process.Start("t3code://threads/"+r[8]+"/"+Uri.EscapeDataString(thread.Substring(3)));return;}catch{}
   }
   try{
     if(r[1]=="Codex" && Regex.IsMatch(r[5],@"^Codex:[a-fA-F0-9]{8}(-[a-fA-F0-9]{4}){3}-[a-fA-F0-9]{12}$") && Microsoft.Win32.Registry.ClassesRoot.OpenSubKey("codex")!=null){
       try{Process.Start("codex://threads/"+r[5].Substring(6));return;}catch{}}
     if(Int32.TryParse(r[3],out pid)&&pid>0){
       var h=Process.GetProcessById(pid).MainWindowHandle;
       if(h!=IntPtr.Zero){if(IsIconic(h))ShowWindowAsync(h,9);if(SetForegroundWindow(h))return;}}
   }catch{}
   head.ToolTip="Open "+Display(r[1])+" manually";
 }
 void Refresh(){
   string file=Path.Combine(data,"state.tsv");
   string raw=demo?"waiting\tClaude\tConduit\t0\tDemo question\t1\t\tWhich monitor should receive the file?\t\t\t\t\t\t1000\tanswer\tmain\tBash\t82\t12\nwaiting\tCodex\tMeZO\t0\t32% context used\t2\t\tAllow npm test?\t\t\t\t\t\t1000\tpermission\ttopk-wt (wt)\tpython\t68\t66\nrunning\tT3\tRelay\t0\t18% context\t3\t\tRefining hover animation\t\t\t\t\t\t1000\t\tfeat/notch\tedit_file\t45\t74\ndone\tCursor\tPortfolio\t0\tDemo session\t4\t\tTests finished\t\t\t\t\t\t1000\t\tblobs\t\t\t":"";
   offline=!demo&&(!File.Exists(file)||(DateTime.UtcNow-File.GetLastWriteTimeUtc(file)).TotalSeconds>18);
   if(!demo&&!offline)raw=File.ReadAllText(file);
   string info=Path.Combine(data,"connections.tsv");
   string paired=demo?"T3\tRead only\nCodex\tInteractive\nClaude\tInteractive\nAntigravity\tConfigured\nCursor\tConfigured\nVSCode\tConfigured":File.Exists(info)?File.ReadAllText(info):"";
   if(pairingText!=paired){LoadConnections(paired);last="";}
   string srvFile=Path.Combine(data,"servers.tsv");
   string srvRaw=demo?"43771\t28896\tnode\thttp://127.0.0.1:43771/\n5173\t19420\tvite\thttp://127.0.0.1:5173/":File.Exists(srvFile)?File.ReadAllText(srvFile):"";
   if(serversText!=srvRaw){LoadServers(srvRaw);if(showingServers)last="";}
   if(last==raw+(offline?"!":"#"))return;last=raw+(offline?"!":"#");
   ApplyRows(raw);
 }
 void ApplyRows(string raw){
   lastRaw=raw;
   var parsed=raw.Split('\n').Select(x=>x.TrimEnd('\r').Split('\t')).Where(x=>x.Length>=7&&!x[5].StartsWith("process:")&&x[5]!="t3-offline").ToList();
   bool hiddenChanged=false;
   var filtered=new List<string[]>();
   foreach(var r in parsed){
     long hiddenTs;
     if(hidden.TryGetValue(r[5],out hiddenTs)){
       long ts=RowUpdated(r);
       if(ts>hiddenTs||r[0]=="running"){hidden.Remove(r[5]);hiddenChanged=true;}
       else continue;
     }
     filtered.Add(r);
   }
   if(hiddenChanged)SaveHidden();
   bool shouldChime=false;
   foreach(var r in filtered){
     string oldSt;
     if(prevStatus.TryGetValue(r[5],out oldSt)&&oldSt=="running"&&(r[0]=="done"||r[0]=="waiting"))shouldChime=true;
     prevStatus[r[5]]=r[0];
   }
   rows=filtered.OrderBy(x=>x[0]=="waiting"?0:1).ToList();
   var waits=rows.Where(x=>x[0]=="waiting").ToList();
   var incoming=waits.FirstOrDefault(r=>!seen.Contains(Key(r)));
   if(incoming!=null&&seen.Count>0)shouldChime=true;
   if(shouldChime)PlayChime();
   seen=new HashSet<string>(waits.Select(Key));
   dismissed.RemoveWhere(k=>!seen.Contains(k));
   head.Inlines.Clear();
   if(rows.Count>0){
     head.Inlines.Add(new System.Windows.Documents.Run(CountText(rows.Count,"chat")){Foreground=ColorOf("#F3F3F6")});
     if(waits.Count>0){
       head.Inlines.Add(new System.Windows.Documents.Run("  \u00B7  "){Foreground=ColorOf("#6E6E7A")});
       head.Inlines.Add(new System.Windows.Documents.Run(waits.Count+" to review"){Foreground=ColorOf("#FFB482"),FontWeight=FontWeights.SemiBold});
     }
   }
   string headPlain=rows.Count==0?"":CountText(rows.Count,"chat")+(waits.Count==0?"":"  \u00B7  "+waits.Count+" to review");
   double idleWidth=waits.Count>0?Math.Max(Slim,188):Slim;
   head.FontSize=Math.Min(12,(idleWidth-12)*1.8/Math.Max(1,headPlain.Length));
   if(expanded!=""&&!seen.Contains(expanded)){expanded="";SetTyping(false);}
   foreach(var key in drafts.Keys.Where(k=>!seen.Any(v=>k.StartsWith(v+"|"))).ToArray())drafts.Remove(key);
   if(incoming!=null&&!busy){configuring=false;showingServers=false;if(expanded=="")scroll.ScrollToTop();}
   if(mode!=Mode.List)ShowMode(HasUnseenAlerts()?Mode.Alert:Mode.Idle,true);
   else ShowMode(Mode.List,true);
 }
 void Proximity(bool near,DateTime now){
   if(busy)return;
   if(near){
     leave=now.AddMilliseconds(delay);
     AcknowledgeAll();
     if(mode!=Mode.List)ShowMode(Mode.List);
   }else if(now>leave&&!(Keyboard.FocusedElement is TextBox&&scroll.IsKeyboardFocusWithin)){
     bool wasDrawer=configuring||showingServers;configuring=false;showingServers=false;
     ShowMode(HasUnseenAlerts()?Mode.Alert:Mode.Idle,wasDrawer);
   }
 }
 void Browse(){
   AcknowledgeAll();
   if(mode==Mode.List)return;
   ShowMode(Mode.List);leave=DateTime.UtcNow.AddMilliseconds(550);
 }
 Notch(string[] args){
   demo=args.Contains("--demo");
   if(args.Length>0&&args[0].StartsWith(@"Local\Relay.")){try{stop=EventWaitHandle.OpenExisting(args[0]);}catch{}}
   LoadHidden();
   WindowStyle=WindowStyle.None;AllowsTransparency=true;Background=null;ResizeMode=ResizeMode.NoResize;
   Overlay(this,true);ShowActivated=false;Topmost=true;Width=Wide+60;SizeToContent=SizeToContent.Height;
   FontFamily=new FontFamily("Segoe UI Variable Text, Segoe UI");UseLayoutRounding=true;
   TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
   box.Background=Brushes.Black;box.Width=Slim+60;box.Height=Cap;box.HorizontalAlignment=HorizontalAlignment.Center;
   box.VerticalAlignment=VerticalAlignment.Top;box.Padding=new Thickness(30,0,30,0);box.SizeChanged+=delegate{Shape();};box.ClipToBounds=true;Content=box;
   var grid=new Grid();box.Child=grid;
   InitBlobs();grid.Children.Add(blobLayer);
   head.HorizontalAlignment=HorizontalAlignment.Center;head.FontWeight=FontWeights.Medium;head.IsHitTestVisible=false;grid.Children.Add(head);
   var headDock=new DockPanel{VerticalAlignment=VerticalAlignment.Center};
   settings=ActionBox("Back","#1EFFFFFF",delegate{if(showingServers)ToggleServers();else ToggleSettings();});
   settings.VerticalAlignment=VerticalAlignment.Center;settings.Margin=new Thickness(0);settings.Visibility=Visibility.Collapsed;
   DockPanel.SetDock(settings,Dock.Right);headDock.Children.Add(settings);
   summary.VerticalAlignment=VerticalAlignment.Center;summary.HorizontalAlignment=HorizontalAlignment.Left;summary.Margin=new Thickness(0,0,90,0);
   headDock.Children.Add(summary);
   headBar.Height=38;headBar.VerticalAlignment=VerticalAlignment.Top;headBar.Padding=new Thickness(18,0,18,0);
   headBar.BorderBrush=ColorOf("#14FFFFFF");headBar.BorderThickness=new Thickness(0,0,0,1);headBar.Opacity=0;headBar.Visibility=Visibility.Collapsed;
   headBar.Child=headDock;grid.Children.Add(headBar);
   scroll.Content=list;scroll.Opacity=0;scroll.IsHitTestVisible=false;scroll.VerticalScrollBarVisibility=ScrollBarVisibility.Hidden;
   scroll.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;scroll.Margin=new Thickness(12,6,12,30);grid.Children.Add(scroll);
   var footDock=new DockPanel{VerticalAlignment=VerticalAlignment.Center};
   var footBtn=Label("Connections",11,"#9696A8");footBtn.FontWeight=FontWeights.Medium;
   var footWrap=new Border{Child=footBtn,Padding=new Thickness(8,3,8,3),CornerRadius=new CornerRadius(10),Background=Brushes.Transparent,Cursor=Cursors.Hand,VerticalAlignment=VerticalAlignment.Center};
   footWrap.MouseEnter+=delegate{footBtn.Foreground=Brushes.White;footWrap.Background=ColorOf("#14FFFFFF");};
   footWrap.MouseLeave+=delegate{footBtn.Foreground=ColorOf("#9696A8");footWrap.Background=Brushes.Transparent;};
   footWrap.MouseLeftButtonUp+=(o,e)=>{e.Handled=true;ToggleSettings();};
   DockPanel.SetDock(footWrap,Dock.Right);footDock.Children.Add(footWrap);
   serversFootLabel.FontWeight=FontWeights.Medium;
   serversFootWrap=new Border{Child=serversFootLabel,Padding=new Thickness(8,3,8,3),CornerRadius=new CornerRadius(10),Background=Brushes.Transparent,Cursor=Cursors.Hand,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left,Visibility=Visibility.Collapsed};
   serversFootWrap.MouseEnter+=delegate{serversFootLabel.Foreground=Brushes.White;serversFootWrap.Background=ColorOf("#14FFFFFF");};
   serversFootWrap.MouseLeave+=delegate{serversFootLabel.Foreground=ColorOf("#9696A8");serversFootWrap.Background=Brushes.Transparent;};
   serversFootWrap.MouseLeftButtonUp+=(o,e)=>{e.Handled=true;ToggleServers();};
   footDock.Children.Add(serversFootWrap);
   footBar.Height=26;footBar.VerticalAlignment=VerticalAlignment.Bottom;footBar.Padding=new Thickness(12,0,12,2);
   footBar.Opacity=0;footBar.Visibility=Visibility.Collapsed;footBar.Child=footDock;grid.Children.Add(footBar);
   PreviewKeyDown+=(o,e)=>{
     if(Keyboard.FocusedElement is TextBox)return;
     if(e.Key==System.Windows.Input.Key.Escape){
       if(configuring||showingServers){configuring=false;showingServers=false;ShowMode(Mode.List,true);e.Handled=true;}
       else if(expanded!=""){expanded="";SetTyping(false);ShowMode(Mode.List,true);e.Handled=true;}
     }else if(e.Key==System.Windows.Input.Key.A&&activeAllow!=null){activeAllow();e.Handled=true;}
     else if(e.Key==System.Windows.Input.Key.D&&activeDeny!=null){activeDeny();e.Handled=true;}
   };
   box.PreviewMouseWheel+=(o,e)=>{
     if(mode!=Mode.List)Browse();
     else scroll.ScrollToVerticalOffset(scroll.VerticalOffset+(e.Delta<0?1:-1)*(expanded==""?rowHeight:35));
     e.Handled=true;
   };
   box.MouseLeftButtonUp+=delegate{if(mode==Mode.Alert)Browse();};
   Loaded+=delegate{Center();if(!demo){
     try{var pointer=Path.Combine(dir,"style-path.txt");if(File.Exists(pointer))settingsFile=File.ReadAllText(pointer).Trim();}catch(IOException){}
     InitKey();
     var start=new ProcessStartInfo(File.ReadAllText(Path.Combine(dir,"node.txt")).Trim(),"\""+Path.Combine(dir,"monitor.cjs")+"\""){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=dir};
     monitor=Process.Start(start);}
     clock.Interval=TimeSpan.FromMilliseconds(40);clock.Tick+=delegate{
       var now=DateTime.UtcNow;
       StepBlobs(now);
       if(now>=refreshAt){
         refreshAt=now.AddMilliseconds(320);
         if(stop!=null&&stop.WaitOne(0)){Close();return;}
         ReadSettings();Center();try{Refresh();}catch(IOException){}
       }
       Pixel point;if(GetCursorPos(out point)){
         Point p=PointFromScreen(new Point(point.X,point.Y));
         bool near=p.Y>=0&&p.Y<=box.ActualHeight+reach&&Math.Abs(p.X-ActualWidth/2)<=box.ActualWidth/2-30+Math.Max(reach*1.5,Math.Min(flareRadius,box.ActualHeight/2));
         Proximity(near,now);
       }
     };clock.Start();};
   Closed+=delegate{clock.Stop();if(signer!=null)signer.Dispose();try{if(monitor!=null&&!monitor.HasExited)monitor.Kill();}catch{}};
 }
 [STAThread] static void Main(string[] args){
   bool first;using(var mutex=new Mutex(true,@"Local\ParthAgentRelay"+(args.Contains("--demo")?"Demo":""),out first)){
   if(first)new Application().Run(new Notch(args));GC.KeepAlive(mutex);}
 }
}
