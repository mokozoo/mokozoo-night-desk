using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;

sealed class Art:IDisposable{
 public const int W=1120,H=490,Y=234;
 static Color C(int col){return Color.FromArgb(255,Color.FromArgb(col));}
 static Color A(int alpha,int c){return Color.FromArgb(alpha,Color.FromArgb(c));}
 public Bitmap panel=new Bitmap(W,H,PixelFormat.Format32bppPArgb);
 public Bitmap strip=new Bitmap(W,Y,PixelFormat.Format32bppPArgb);
 readonly Stream movie=Resource("toys");
 public int[] frames;
 readonly long[] offsets;
 readonly byte[] frame;
 public bool busy;
 public string feedback;
 readonly Bitmap logo,disk,wifi,pin;
 readonly FontFamily latin=new FontFamily("Segoe UI"), chinese=new FontFamily("Microsoft YaHei");
 public Sample data=new Sample();
 readonly List<double[]> points=new List<double[]>();
 readonly int[] palette={0xd6acff,0xffce99,0x93ffc9,0x62f5fc,0xff96df,0x95d9ff};
 public static readonly int[] controls={936,997,1058,731,795,859};
 public int scale=100;
 public bool ramHigh,driveHigh;
 public int HeaderHit(double x){
   for(int i=0;i<controls.Length;i++)if(Math.Abs(controls[i]-x)<=(i==4?35:26))return i;
   if(x>=234&&x<=678){
     if(busy)return -1;
     if(feedback!=null)return 7;
     if(driveHigh&&x>466)return 6;
     if(ramHigh||driveHigh||x<=414)return 6;
   }
   return -1;
 }
 public static Stream Resource(string id){return Assembly.GetExecutingAssembly().GetManifestResourceStream(id);}
 public Art(){
    using(var f=Resource("ui"))using(var b=new Bitmap(f)){
      logo=Asset(b,102,380,276,68);
      disk=Asset(b,698,482,78,65);
      wifi=Asset(b,1004,484,88,65);
      pin=Asset(b,1549,389,49,58);
    }
    // File-backed clip. Read just one animation frame into a reusable buffer.
    using(var rd=new BinaryReader(movie,System.Text.Encoding.UTF8,true)){
      if(rd.ReadInt32()!=W||rd.ReadInt32()!=Y)throw new InvalidDataException();
      int count=rd.ReadInt32(),max=0;
      if(count<=0||count>4096)throw new InvalidDataException();
      frames=new int[count];offsets=new long[count];
      for(int i=0;i<count;i++){
        int n=rd.ReadInt32();if(n<0||n>W*Y*10||n>movie.Length-movie.Position)throw new InvalidDataException();
        offsets[i]=movie.Position;frames[i]=n;max=Math.Max(max,n);
        movie.Position+=n;
      }
      frame=new byte[max];
    }
 }
 // Only the wordmark and hardware/control icons are drawn from the supplied design.
 static Bitmap Asset(Bitmap src,int x,int y,int w,int h){
   Bitmap a=new Bitmap(w,h,PixelFormat.Format32bppPArgb);
   for(int i=0;i<w;i++)for(int j=0;j<h;j++){
     var c=src.GetPixel(i+x,j+y);int m=Math.Max(c.R,Math.Max(c.G,c.B));if(m<80)continue;
     a.SetPixel(i,j,Color.FromArgb(Math.Min(255,(m-80)*4),c));
   }
   return a;
 }
 public unsafe void Animate(int index){
   movie.Position=offsets[index];
   for(int n=0;n<frames[index];){int len=movie.Read(frame,n,frames[index]-n);if(len<=0)throw new EndOfStreamException();n+=len;}
   var b=strip.LockBits(new Rectangle(0,0,W,Y),ImageLockMode.WriteOnly,PixelFormat.Format32bppPArgb);
   try{
     int* dest=(int*)b.Scan0;long* q=(long*)dest;
     for(int j=0;j<W*Y/2;j++)q[j]=0;
     fixed(byte* start=frame){
       byte* cur=start;byte* end=start+frames[index];
       while(cur+6<=end){
         int k=*(int*)cur;int n=*(ushort*)(cur+4);cur+=6;
         if(k<0||k>W*Y-n||cur+n*4>end)throw new InvalidDataException();
         int* src=(int*)cur;for(int j=0;j<n;j++)dest[k+j]=src[j];cur+=n*4;
       }
     }
   }finally{strip.UnlockBits(b);}
 }
 public void Push(Sample s){data=s;points.Add(s.Values());if(points.Count>40)points.RemoveAt(0);}
 static GraphicsPath Round(float x,float y,float w,float h,float r){
   GraphicsPath p=new GraphicsPath();float d=2*r;
   p.AddArc(x,y,d,d,180,90);p.AddArc(x+w-d,y,d,d,270,90);
   p.AddArc(x+w-d,y+h-d,d,d,0,90);p.AddArc(x,y+h-d,d,d,90,90);p.CloseFigure();return p;
 }
 static void Line(Graphics g,Color color,float width,float x,float y,float X,float Y){
   using(Pen p=new Pen(color,width)){p.StartCap=p.EndCap=LineCap.Round;g.DrawLine(p,x,y,X,Y);}
 }
 void Label(Graphics g,string text,float x,float y,float size,int color,float limit,bool cn=false,float bold=0){
   if(string.IsNullOrEmpty(text))return;
   using(var path=new GraphicsPath())using(var m=new Matrix()){
     path.AddString(text,cn?chinese:latin,(int)FontStyle.Bold,size,PointF.Empty,StringFormat.GenericTypographic);
     RectangleF r=path.GetBounds();if(r.Width<1)return;
     float k=Math.Min(1,limit/r.Width);
     m.Translate(x,y);m.Scale(k,k);m.Translate(-r.X-r.Width/2,-r.Y-r.Height/2);path.Transform(m);
     if(bold>0)using(var p=new Pen(C(color),bold)){p.LineJoin=LineJoin.Round;g.DrawPath(p,path);}
     using(var b=new SolidBrush(C(color)))g.FillPath(b,path);
   }
 }
 void Spark(Graphics g,int i,int cx){
    int color=palette[i];float bottom=445;
    Line(g,A(47,color),1.3f,cx-69,bottom,cx+69,bottom);
    double high=i==3?64000:100;
    if(i==3)foreach(var row in points)if(!double.IsNaN(row[i]))high=Math.Max(high,row[i]);
    var line=new List<PointF>();
    for(int j=0;j<points.Count;j++){
      double value=points[j][i];
      if(double.IsNaN(value)){line.Clear();continue;}
      double level=i==3?Math.Sqrt(value/high):value/high;
      line.Add(new PointF(cx+68-(points.Count-1-j)*136f/39,bottom-(float)(Math.Min(1,level)*20)));
    }
    if(line.Count==0)return;
    if(line.Count>=2){
      using(var p=new GraphicsPath()){
        p.AddLines(line.ToArray());p.AddLine(line[line.Count-1].X,bottom+2,line[0].X,bottom+2);p.CloseFigure();
        using(var b=new LinearGradientBrush(new RectangleF(cx-71,423,142,26),A(72,color),A(2,color),90f))g.FillPath(b,p);
      }
      for(int j=0;j<2;j++)using(var pen=new Pen(j==0?A(30,color):C(color),j==0?6:2.6f)){
        pen.LineJoin=LineJoin.Round;pen.StartCap=pen.EndCap=LineCap.Round;g.DrawLines(pen,line.ToArray());
      }
    }
    PointF last=line[line.Count-1];using(Brush b=new SolidBrush(C(color)))g.FillEllipse(b,last.X-2.7f,last.Y-2.7f,5.4f,5.4f);
 }
 static string Format(double n,string pattern,string unit){return double.IsNaN(n)?"—":n.ToString(pattern,CultureInfo.InvariantCulture)+unit;}
 public static string Rate(double n){
   if(double.IsNaN(n))return "—";
   if(n>=1e9)return Format(n/1e9,"0.##"," Gbps");
   if(n>=1e6)return Format(n/1e6,"0.#"," Mbps");
   return Format(n/1e3,n>=10000?"0":"0.#"," Kbps");
 }
 void Banner(Graphics g,int left,int width,string msg,bool hover){
    using(var path=Round(left,244,width,38,13))
    using(var bg=new SolidBrush(C(hover?0xffd592:0x553947)))g.FillPath(bg,path);
    int ink=hover?0x452431:0xffda98;
    Label(g,"!",left+20,263,22,ink,13,false,.6f);
    Label(g,msg,left+width/2,263,19,ink,width-58,true);
    Line(g,C(ink),2.3f,left+width-21,257,left+width-15,263);
    Line(g,C(ink),2.3f,left+width-21,269,left+width-15,263);
 }
 void Tools(Graphics g,int hot){
    var s=data;
    string remaining=Format(s.total-s.used,"0.0"," GB");
    if(busy||feedback!=null){
      using(var p=Round(234,244,444,38,15))
      using(var b=new SolidBrush(C(hot==7?0x366178:0x223e55)))g.FillPath(b,p);
      Label(g,busy?"正在检查内存和 C 盘…":feedback,456,263,20,0x99f5e3,425,true);
    }else if(driveHigh){
      Banner(g,234,224,ramHigh?"内存高 · 检查":"选择清理项目",hot==6);
      Banner(g,467,211,"C 盘已用 "+Format(s.storage,"0","%"),hot==6);
    }else if(ramHigh)Banner(g,234,444,"内存余 "+remaining+" · 点击选择清理",hot==6);
    else {
      using(var p=Round(234,244,180,38,16))
      using(var b=new SolidBrush(C(hot==6?0x4b7788:0x284758)))g.FillPath(b,p);
      Label(g,"点击选择清理",324,263,20,0xa5ffeb,159,true);
    }
    using(var p=Round(704,243,182,40,16))
    using(var fill=new SolidBrush(C(0x39375f)))g.FillPath(fill,p);
    if(hot>=3&&hot<=5){
      int width=hot==4?70:50;
      using(var p=Round(controls[hot]-width/2,244,width,38,13))
      using(var fill=new SolidBrush(C(0x655792)))g.FillPath(fill,p);
    }
    Label(g,scale+"%",795,263,21,0xfffaff,64);
    Line(g,scale<=60?C(0x9390ab):Color.White,3,722,263,740,263);
    Color plus=scale>=160?C(0x9390ab):Color.White;
    Line(g,plus,3,850,263,868,263);Line(g,plus,3,859,254,859,272);
    Line(g,A(135,0xb8addc),1,900,251,900,275);
 }
 public void DrawPanel(bool pinned,int hot){
   using(Graphics g=Graphics.FromImage(panel)){
     g.Clear(Color.Transparent);g.SmoothingMode=SmoothingMode.AntiAlias;g.InterpolationMode=InterpolationMode.HighQualityBicubic;
     using(var path=Round(20,235.5f,1080,237.5f,30)){
       for(int j=18;j>=2;j-=2)using(Pen pen=new Pen(A(15+(18-j)*2,0x9c67ff),j))g.DrawPath(pen,path);
       using(var b=new LinearGradientBrush(new Rectangle(20,233,1080,242),C(0x232449),C(0x141634),90f)){
         b.InterpolationColors=new ColorBlend{Colors=new[]{C(0x34305c),C(0x1f2046),C(0x131531),C(0x151735),C(0x2b2751)},Positions=new[]{0f,.09f,.27f,.92f,1f}};g.FillPath(b,path);
       }
       for(int k=17;k>=3;k-=3)using(var p=new Pen(A(13,0xa77fff),k))g.DrawPath(p,path);
       using(var p=new Pen(C(0xd8bdff),3.2f))g.DrawPath(p,path);
       using(var p=new Pen(C(0xf6eaff),1.24f))g.DrawPath(p,path);
     }
     Line(g,C(0x7168bf),1.3f,25,290,1095,290);
     g.DrawImage(logo,new Rectangle(46,243,168,42));
     Tools(g,hot);
     for(int j=0;j<3;j++){
       int x=controls[j];
       if(hot==j||j==0&&pinned)using(var b=new SolidBrush(j==2?C(0xbc4668):j==0&&pinned?C(0x7652c5):C(0x443e73)))
       using(var r=Round(x-23,241,46,42,12))g.FillPath(b,r);
     }
     g.DrawImage(pin,new Rectangle(922,245,28,33));
     Line(g,Color.White,3.5f,987,262,1007,262);
     Line(g,Color.White,3.5f,1049,253,1067,271);Line(g,Color.White,3.5f,1067,253,1049,271);
     if(hot==9)using(var p=Round(205,298,170,163,17))using(var b=new SolidBrush(A(45,0xffbf77)))g.FillPath(b,p);
     for(int i=1;i<6;i++)Line(g,C(0x7268ab),1.1f,20+180*i,308,20+180*i,455);
     var s=data;double[] v=s.Values();
     string[] names={"CPU","内存","磁盘 C:","Wi-Fi","GPU 0","GPU 1"};
     string[] labels={Format(s.ghz,"0.00"," GHz"),s.total>0?Format(s.used,"0.0"," / ")+Format(s.total,"0.0"," GB"):"—",double.IsNaN(s.storage)?s.diskType:"空间已用 "+Format(s.storage,"0.#","%"),"",Format(s.temp[0],"0","°C"),Format(s.temp[1],"0","°C")};
     for(int i=0;i<6;i++){
       int x=110+180*i;
       if(i==2)g.DrawImage(disk,new Rectangle(x-70,305,44,37));
       if(i==3)g.DrawImage(wifi,new Rectangle(x-68,304,51,38));
       if(i>3)using(var b=new SolidBrush(C(palette[i])))g.FillEllipse(b,x-59,312,21,21);
       Label(g,names[i],x+(i==2?25:i==3?24:i>3?16:0),322,i==2?24:26,0xfffbf8,104,i==1||i==2,i==2?0:.45f);
       if(i==3){
         if(s.ready&&s.net.Length==0)Label(g,"未连接",x,380,23,palette[i],145,true);
         else for(int d=0;d<2;d++){
           float cy=d==0?364:398,ax=x-64;int sign=d==0?1:-1;
           Line(g,C(palette[i]),2.7f,ax,cy-8,ax,cy+8);
           Line(g,C(palette[i]),2.7f,ax-7,cy+sign,ax,cy+sign*8);
           Line(g,C(palette[i]),2.7f,ax+7,cy+sign,ax,cy+sign*8);
           Label(g,Rate(d==0?s.down:s.up),x+12,cy,24,palette[i],120);
         }
       }else{
         Label(g,Format(v[i],"0","%"),x,368,54,i==1&&ramHigh?0xffc087:0xfffbf6,151,false,1.1f);
         Label(g,labels[i],x,407,i==2?20:22,(i==1&&ramHigh||i==2&&driveHigh)?0xffab79:palette[i],159,i==2);
       }
       Spark(g,i,x);
     }
   }
 }
 public void Dispose(){movie.Dispose();strip.Dispose();panel.Dispose();logo.Dispose();disk.Dispose();wifi.Dispose();pin.Dispose();latin.Dispose();chinese.Dispose();}
}