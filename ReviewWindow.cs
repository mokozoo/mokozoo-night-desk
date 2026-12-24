using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Diagnostics;

sealed class ReviewWindow : Form {
 readonly float factor;
 readonly bool automatic;
 readonly Func<Sample> read;
 readonly TrendWatch trends;
 readonly Action<Choice[]> submit;
 readonly Panel body=new Panel();
 readonly List<CheckBox> checks=new List<CheckBox>();
 readonly ToolTip tips=new ToolTip{AutoPopDelay=12000,InitialDelay=300,ReshowDelay=150};
 readonly ManualResetEvent cancelled=new ManualResetEvent(false);
 static Color C(int c){return Color.FromArgb(255,Color.FromArgb(c));}
 const int bg=0x191933,card=0x262747,ink=0xfcfaff,dim=0xc1c2e3,mint=0x8deacc,gold=0xffcf91;
 const int W=440,H=400;
 Label title,info,hint;
 Button confirm,back,retry,exit;
 bool running;
 int scanId;
 public bool Processing{get{return running;}}
 int D(int n){return (int)Math.Round(n*factor);}
 Rectangle R(int x,int y,int w,int h){return new Rectangle(D(x),D(y),D(w),D(h));}
 readonly Dictionary<int,Font> fonts=new Dictionary<int,Font>();
 Font F(int size,bool bold=false){
   int key=bold?-size:size;Font f;
   if(!fonts.TryGetValue(key,out f))fonts[key]=f=new Font("Microsoft YaHei UI",size*factor,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
   return f;
 }
 Label L(Control parent,string text,int x,int y,int w,int h,int size,int col,bool bold=false,ContentAlignment align=ContentAlignment.MiddleLeft){
   Label l=new Label{Text=text,AutoEllipsis=true,TextAlign=align,Bounds=R(x,y,w,h),Font=F(size,bold),ForeColor=C(col),UseMnemonic=false,BackColor=Color.Transparent};
   parent.Controls.Add(l);return l;
 }
 Button B(string name,string text,int x,int y,int w,int h,int fill,int col,Action act){
   Button b=new Button{Name=name,Text=text,Bounds=R(x,y,w,h),FlatStyle=FlatStyle.Flat,BackColor=C(fill),ForeColor=C(col),Font=F(14,true),Cursor=Cursors.Hand,UseVisualStyleBackColor=false};
   b.FlatAppearance.BorderSize=0;b.FlatAppearance.MouseOverBackColor=ControlPaint.Light(C(fill),.18f);
   b.Click+=(o,e)=>act();Controls.Add(b);return b;
 }
 protected override bool ShowWithoutActivation{get{return automatic;}}
 [System.Runtime.InteropServices.DllImport("user32.dll")]static extern bool ReleaseCapture();
 [System.Runtime.InteropServices.DllImport("user32.dll")]static extern IntPtr SendMessage(IntPtr hwnd,int msg,IntPtr p,IntPtr l);
 void MoveTitle(object sender,MouseEventArgs e){
   if(e.Button==MouseButtons.Left){ReleaseCapture();SendMessage(Handle,0xA1,(IntPtr)2,IntPtr.Zero);}
 }
 public ReviewWindow(Rectangle anchor,int dpi,Icon icon,bool auto,Func<Sample> get,TrendWatch watcher,Action<Choice[]> accept){
   read=get;automatic=auto;trends=watcher;submit=accept;
   var area=Screen.FromRectangle(anchor).WorkingArea;
   factor=Math.Min(dpi/96f,Math.Min((area.Width-18f)/W,(area.Height-18f)/H));
   AutoScaleMode=AutoScaleMode.None;FormBorderStyle=FormBorderStyle.None;StartPosition=FormStartPosition.Manual;
   ShowInTaskbar=false;TopMost=true;DoubleBuffered=true;KeyPreview=true;
   Text="Mokozoo · 清理确认";BackColor=C(bg);ClientSize=new Size(D(W),D(H));
   int x=anchor.Right-Width-D(8),y=anchor.Bottom+D(4);
   if(y+Height>area.Bottom-6)y=anchor.Top-Height-D(4);
   Location=new Point(Math.Max(area.Left+5,Math.Min(x,area.Right-Width-5)),Math.Max(area.Top+5,Math.Min(y,area.Bottom-Height-5)));
   using(var p=new GraphicsPath()){
     int d=D(28);p.AddArc(0,0,d,d,180,90);p.AddArc(Width-d,0,d,d,270,90);p.AddArc(Width-d,Height-d,d,d,0,90);p.AddArc(0,Height-d,d,d,90,90);p.CloseFigure();Region=new Region(p);
   }
   var avatar=new PictureBox{Image=icon.ToBitmap(),SizeMode=PictureBoxSizeMode.Zoom,Bounds=R(18,14,36,36)};
   Controls.Add(avatar);avatar.MouseDown+=MoveTitle;MouseDown+=MoveTitle;
   title=L(this,"选择清理项目",64,12,315,38,19,ink,true);title.MouseDown+=MoveTitle;
   tips.SetToolTip(title,"默认指令 · "+Cleanup.Request);
   exit=B("dismiss","×",388,13,35,35,bg,dim,()=>Close());
   info=L(this,"",20,56,400,27,14,gold,true);
   body.Name="items";body.Bounds=R(20,93,400,184);body.BackColor=C(card);body.AutoScroll=true;Controls.Add(body);
   hint=L(this,"",20,282,400,56,12,dim);
   retry=B("rescan","重新检查",16,347,94,36,bg,dim,()=>Scan());
   back=B("cancel","取消",213,347,78,36,0x343454,ink,()=>Close());
   confirm=B("confirm","确认清理",299,347,121,36,mint,bg,Confirm);
   confirm.FlatAppearance.MouseOverBackColor=C(0xb2ffe8);
   CancelButton=back;
   Shown+=(o,e)=>{if(scanId==0)Scan();};
   FormClosed+=(o,e)=>{cancelled.Set();tips.Dispose();avatar.Image.Dispose();foreach(var f in fonts.Values)f.Dispose();};
 }
 void ClearItems(){
   checks.Clear();body.AutoScrollPosition=Point.Empty;
   while(body.Controls.Count>0){Control c=body.Controls[0];body.Controls.RemoveAt(0);c.Dispose();}
 }
 void Status(){
   Sample s=read();info.Text=string.Format("内存已用 {0:0.0}%    可用 {1:0.00} GB    C 盘剩余 {2:0.#} GB",s.ram,s.total-s.used,s.freeDisk);
 }
 void Scan(){
   if(running)return;
   Status();ClearItems();int id=++scanId;
   confirm.Enabled=retry.Enabled=false;confirm.Text="确认清理";back.Focus();
   L(body,"正在检查空闲应用和过期临时文件…",8,62,384,56,14,ink,false,ContentAlignment.MiddleCenter);
   hint.Text="检查期间不会清理任何项目。你可以随时取消。";
   ThreadPool.QueueUserWorkItem(delegate(object unused){
     List<Choice> items=null;
     try{items=Cleanup.Preview(cancelled);}catch(SystemException){}
     if(cancelled.WaitOne(0))return;
     try{BeginInvoke((MethodInvoker)delegate{
       if(!IsDisposed&&id==scanId)ShowItems(items);
     });}catch(InvalidOperationException){}
   });
 }
 void ShowItems(List<Choice> items){
   Status();body.SuspendLayout();ClearItems();retry.Enabled=true;
   if(items==null||items.Count==0){
     L(body,items==null?"检查未完成，请稍后重试。":"当前没有适合清理的项目",8,29,384,36,16,ink,true,ContentAlignment.MiddleCenter);
     L(body,"可先把暂时不用的应用最小化，再点「重新检查」。",10,67,380,44,13,dim,false,ContentAlignment.MiddleCenter);
     L(body,"没有关闭软件或删除文件。",12,112,376,38,13,mint,false,ContentAlignment.MiddleCenter);
     hint.Text="专用内存占用较多的应用\n"+trends.Largest;
   }else{
     int y=4;bool hasFiles=items.Any(q=>q.IsFile);
     foreach(bool files in new[]{false,true}){
       var group=items.Where(i=>i.IsFile==files).ToArray();
       if(group.Length==0)continue;
       L(body,files?"删除临时文件 · 超过 14 天":"回收空闲应用内存 · 保留窗口",12,y,275,28,12,files?gold:mint,true);
       L(body,files?"文件大小":"当前占用",277,y,97,28,12,dim,false,ContentAlignment.MiddleRight);y+=28;
       foreach(Choice choice in group){
         string caption=files?choice.name.Substring(0,12)+"…"+choice.name.Substring(26):choice.name+"    ·    PID "+choice.pid;
         var box=new CheckBox{Name="choice"+checks.Count,Text=caption,Checked=!files,Tag=choice,AutoEllipsis=true,Bounds=R(13,y,274,36),ForeColor=C(ink),Font=F(files?12:14),Cursor=Cursors.Hand,UseMnemonic=false};
         tips.SetToolTip(box,files?"永久删除  %LOCALAPPDATA%\\Temp\\"+choice.name:"只回收可分页的驻留内存。应用变为活跃时自动跳过。");
         box.CheckedChanged+=(o,e)=>Selection();body.Controls.Add(box);checks.Add(box);
         var size=L(body,choice.Size,286,y,88,36,13,ink,false,ContentAlignment.MiddleRight);size.Cursor=Cursors.Hand;
         size.Click+=(o,e)=>box.Checked=!box.Checked;
         y+=36;
       }
     }
     if(!hasFiles){
       L(body,"临时文件",12,y+3,250,25,12,mint,true);
       L(body,"没有符合条件的过期文件",13,y+30,362,27,13,dim);
     }
     hint.Text="只处理勾选项，保留所有软件。实际可释放量取决于使用情况。\n"+(hasFiles?"勾选的临时文件将永久删除，默认未选中。":trends.Growth);
   }
   body.ResumeLayout(true);Selection();
 }
 void Selection(){
   int n=checks.Count(b=>b.Checked);
   confirm.Enabled=n>0;confirm.Text=n>0?"确认清理 ("+n+")":"确认清理";
 }
 void Confirm(){
   if(running||!confirm.Enabled)return;
   var plan=checks.Where(c=>c.Checked).Select(c=>(Choice)c.Tag).ToArray();if(plan.Length==0)return;
   running=true;scanId++;confirm.Enabled=false;retry.Enabled=false;back.Enabled=false;exit.Enabled=false;
   confirm.Text="清理中…";body.Enabled=false;hint.Text="正在复查应用和文件状态。已重新使用或发生变化的项目会跳过。";
   submit(plan);
 }
 protected override void OnFormClosing(FormClosingEventArgs e){
   if(running&&e.CloseReason==CloseReason.UserClosing)e.Cancel=true; base.OnFormClosing(e);
 }
 public void Result(CleanResult r){
   running=false;scanId++;ClearItems();body.Enabled=true;
   title.Text=r.problem?"部分项目未完成":r.touched.Count+r.files==0?"已跳过清理":"清理结果";
   info.Text="已处理 "+r.touched.Count+" 个应用，删除 "+r.files+" 个临时文件，跳过 "+r.skipped+" 项";
   string[] cols={"检查项目","清理前","清理后"};
   for(int i=0;i<3;i++)L(body,cols[i],i==0?16:35+117*i,4,i==0?132:102,33,13,dim,true,i==0?ContentAlignment.MiddleLeft:ContentAlignment.MiddleRight);
   double[,] vals={{r.before<0?double.NaN:r.before/1073741824.0,r.after<0?double.NaN:r.after/1073741824.0},{r.ramBefore,r.ramAfter},{r.diskBefore,r.diskAfter}};
   string[] fields={"可用内存","内存使用率","C 盘剩余空间"};
   for(int i=0;i<3;i++){
     int top=39+i*46;
     L(body,fields[i],16,top,132,41,14,ink);
     for(int j=0;j<2;j++){
       double value=vals[i,j];
       L(body,double.IsNaN(value)?"—":i==1?value.ToString("0.0")+"%":value.ToString("0.00")+" GB",152+117*j,top,102,41,14,j==0?ink:mint,true,ContentAlignment.MiddleRight);
     }
   }
   hint.Text=(r.touched.Count==0?"未回收应用内存":"已回收驻留内存 · "+string.Join("、",r.touched.Distinct()))+"\n"+trends.Growth;
   tips.SetToolTip(hint,r.Explain()+"\n"+trends.Growth);
   back.Visible=retry.Visible=false;exit.Enabled=true;confirm.Visible=false;
   var done=B("done","完成",299,347,121,36,mint,bg,()=>Close());CancelButton=done;done.Focus();
   B("report","查看详情",15,347,94,36,bg,dim,()=>MessageBox.Show(this,r.Explain()+"\r\n\r\n"+trends.Growth,"Mokozoo · 清理详情",MessageBoxButtons.OK,MessageBoxIcon.Information));
 }
}