using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
static class LiteReview{
 sealed class Activity:IMessageFilter {
   public bool touched;
   public bool PreFilterMessage(ref Message m){
     if(m.Msg==0x201||m.Msg==0x204||m.Msg==0x20a||m.Msg==0x100||m.Msg==0xA1)touched=true;
     return false;
   }
 }
 [DllImport("user32.dll")]static extern bool SetProcessDPIAware();
 static MemoryMappedViewAccessor view;
 static string Get(int offset){
   var b=new byte[1024];view.ReadArray(offset,b,0,b.Length);return Encoding.Unicode.GetString(b).Split('\0')[0];
 }
 static void Put(int offset,int chars,string s){
   var b=Encoding.Unicode.GetBytes(s.Substring(0,Math.Min(s.Length,chars-1))+"\0");view.WriteArray(offset,b,0,b.Length);
 }
 static Sample Read(){
   var s=new Sample();var free=Meters.FreeMemory(out s.ram)/1073741824.0;
   s.total=free;s.used=0;
   try{s.freeDisk=new DriveInfo(@"C:\").TotalFreeSpace/1073741824.0;}catch(SystemException){}
   return s;
 }
 [STAThread]static void Main(string[] args){
   if(args.Length!=7)return;
   try{
     SetProcessDPIAware();Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
     int[] a=Array.ConvertAll(args,int.Parse);
     using(var parent=Process.GetProcessById(a[0]))
     using(var map=MemoryMappedFile.OpenExisting("Local\\MokozooLite_"+a[0]))
     using(view=map.CreateViewAccessor())
     using(var icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath))
     using(var stop=new ManualResetEvent(false))
     using(var poll=new System.Windows.Forms.Timer{Interval=1000}){
       var trends=new TrendWatch{Largest=Get(0),Growth=Get(1024)};
       ReviewWindow f=null;
       f=new ReviewWindow(new Rectangle(a[3],a[4],a[5],a[6]),a[2],icon,a[1]!=0,Read,trends,selected=>{
          if(parent.HasExited){Application.ExitThread();return;}
          if(selected==null||selected.Length==0)return;
          view.Write(6400,1);
          ThreadPool.QueueUserWorkItem(delegate{
             CleanResult r;
             try{r=Cleanup.Run(stop,selected);}catch{r=new CleanResult{problem=true};}
             try{f.BeginInvoke((MethodInvoker)delegate{
               Put(2048,128,r.Summary);Put(2304,2048,r.Explain());Thread.MemoryBarrier();view.Write(6400,2);
               f.Result(r);
             });}catch(InvalidOperationException){}
          });
       });
       var activity=new Activity{touched=a[1]==0};
       Application.AddMessageFilter(activity);
       int elapsed=0;
       poll.Tick+=(s,e)=>{
          if(parent.HasExited){if(!f.Processing)f.Close();return;}
          if(f.Processing)activity.touched=true;
          elapsed++;
          if(!activity.touched&&elapsed>=60&&!f.Bounds.Contains(Cursor.Position)){f.Close();return;}
          if(elapsed%60==0){trends.Largest=Get(0);trends.Growth=Get(1024);}
       };
       poll.Start();Application.Run(f);Application.RemoveMessageFilter(activity);stop.Set();
     }
   }catch(Exception ex){MessageBox.Show("无法打开清理确认窗。"+ex.Message,"Mokozoo");}
 }
}