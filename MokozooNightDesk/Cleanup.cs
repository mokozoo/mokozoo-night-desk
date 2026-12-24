using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

sealed class TrendWatch {
 const long MB=1048576;
 sealed class Series{public long birth;public Queue<long> samples=new Queue<long>();}
 readonly Dictionary<int,Series> history=new Dictionary<int,Series>();
 readonly int session=Process.GetCurrentProcess().SessionId;
 public volatile string Largest="正在采样", Growth="需要连续观察 10 分钟。";
 long last=-60000;
 internal static bool Growing(long[] x){
    if(x.Length!=11||x[10]-x[0]<256*MB)return false;
    int rises=0;for(int i=1;i<x.Length;i++){if(x[i]-x[i-1]>4*MB)rises++;if(x[i]<x[i-1]-32*MB)return false;}
    return rises>=8;
 }
 public void Sample(long now){
   if(now-last<60000)return;
   if(now-last>100000)history.Clear();
   last=now;
   var totals=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
   var seen=new HashSet<int>();
   var growing=new List<string>();bool ready=false;
   foreach(Process p in Process.GetProcesses())using(p){
     try{
       long bytes=p.PrivateMemorySize64;
       if(bytes<32*MB||p.SessionId!=session)continue;
       string name=p.ProcessName;int id=p.Id;
       long prev;totals.TryGetValue(name,out prev);totals[name]=prev+bytes;
       long birth=p.StartTime.Ticks;Series h;
       if(!history.TryGetValue(id,out h)||h.birth!=birth)history[id]=h=new Series{birth=birth};
       seen.Add(id);h.samples.Enqueue(bytes);
       if(h.samples.Count>11)h.samples.Dequeue();
       if(h.samples.Count==11){
         ready=true;if(Growing(h.samples.ToArray()))growing.Add(name+" (PID "+id+")  +"+(bytes-h.samples.Peek())/MB+" MB");
       }
     }catch(SystemException){}
   }
   foreach(int id in history.Keys.Where(k=>!seen.Contains(k)).ToArray())history.Remove(id);
   Largest=string.Join("，",totals.OrderByDescending(t=>t.Value).Take(3).Select(t=>t.Key+" "+(t.Value/1073741824.0).ToString("F1")+" GB"));
   Growth=growing.Count!=0?"近 10 分钟持续增长，建议检查："+string.Join("，",growing.Take(3))+"。增长本身不能证明泄漏。":ready?"近 10 分钟未发现明显持续增长。":"采样中，连续运行 10 分钟后显示趋势。";
 }
}

sealed class Choice{
 public int pid;
 public long birth,bytes;
 public string name,key;
 public bool IsFile{get{return pid==0;}}
 public string Size{get{return bytes>=1073741824?(bytes/1073741824.0).ToString("F2")+" GB":bytes<1048576?(bytes/1024.0).ToString("0.#")+" KB":(bytes/1048576.0).ToString("0")+" MB";}}
}
sealed class CleanResult{
 public double ramBefore=double.NaN,ramAfter=double.NaN,diskBefore=double.NaN,diskAfter=double.NaN;
 public int requestedApps,requestedFiles;
 public int skipped{get{return (int)Math.Max(0,requestedApps+requestedFiles-touched.Count-files);}}
 public void Capture(bool finish){
   double ram,free=double.NaN;long bytesFree=Meters.FreeMemory(out ram);
   try{free=new DriveInfo(@"C:\").TotalFreeSpace/1073741824.0;}catch(SystemException){}
   if(finish){after=bytesFree;ramAfter=ram;diskAfter=free;}
   else{before=bytesFree;ramBefore=ram;diskBefore=free;}
 }
 public long before=-1,after=-1,files,bytes;
 public bool problem;
 public readonly List<string> touched=new List<string>();
 public string Summary{
   get{
     if(problem)return "部分项目未完成 · 查看详情";
     if(touched.Count==0&&files==0)return "项目状态已变，已跳过 · 详情";
     if(requestedApps==0)return "已清理 "+files+" 个临时文件 · 详情";
     if(before<0||after<0)return "已完成 · 查看详情";
     long delta=(after-before)/1048576;
     return delta>0?"可用内存增加 "+delta+" MB · 详情":"可用内存未增加 · 查看详情";
   }
 }
 public string Explain(){
   string value=before<0||after<0?"未读到完整内存数据":string.Format("可用内存 {0:F2} GB → {1:F2} GB",before/1073741824.0,after/1073741824.0);
   return value+"\r\n"+(touched.Count==0?"未回收应用内存。":"已尝试回收 "+string.Join("、",touched.Distinct())+" 的驻留内存。")+
   "\r\n清理了 "+files+" 个过期临时文件（"+(bytes/1048576.0).ToString("0.##")+" MB）。跳过 "+skipped+" 项。"+
   (problem?"有项目未能完成。":"")+"\r\n变化包含同时运行的其他程序。再次使用应用时，数据会按需读回。";
 }
}

static class Cleanup{
 public const string Request="查看我的内存和磁盘，有什么可以优化的，把垃圾和内存泄漏都给我解决了";
 const long MB=1048576;
 delegate bool Visitor(IntPtr hwnd,IntPtr unused);
 [DllImport("user32.dll")]static extern bool EnumWindows(Visitor f,IntPtr l);
 [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll")]static extern bool IsIconic(IntPtr h);
 [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")]static extern int GetWindowThreadProcessId(IntPtr h,out int pid);
 [DllImport("kernel32.dll")]static extern SafeProcessHandle OpenProcess(int rights,bool inherit,int pid);
 [DllImport("psapi.dll")]static extern bool EmptyWorkingSet(SafeProcessHandle p);
 [StructLayout(LayoutKind.Sequential)]struct IO{public ulong reads,writes,other,readBytes,writeBytes,otherBytes;}
 [DllImport("kernel32.dll")]static extern bool GetProcessIoCounters(SafeProcessHandle p,out IO data);
 [DllImport("kernel32.dll")]static extern bool GetProcessTimes(SafeProcessHandle p,out long birth,out long exit,out long kernel,out long user);
 // No process terminate, suspend, VM read or VM write access.
 sealed class Candidate:IDisposable{
    public int id;public string name;public long cpu,birth,bytes;public IO io;public SafeProcessHandle handle;
    public void Dispose(){if(handle!=null)handle.Dispose();}
 }
 static HashSet<int> Minimized(){
   var candidates=new HashSet<int>();var visible=new HashSet<int>();int focus;
   GetWindowThreadProcessId(GetForegroundWindow(),out focus);visible.Add(focus);
   bool ok=EnumWindows(delegate(IntPtr h,IntPtr unused){
     if(!IsWindowVisible(h))return true;
     int pid;GetWindowThreadProcessId(h,out pid);
     if(IsIconic(h))candidates.Add(pid);else visible.Add(pid);
     return true;
   },IntPtr.Zero);
   if(!ok)candidates.Clear();candidates.ExceptWith(visible);return candidates;
 }
 static readonly HashSet<string> supported=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
   "chrome","msedge","firefox","brave","opera","vivaldi","Fork","Unity Hub","steamwebhelper",
   "Weixin","WeChat","QQ","Discord","Slack","ChatGPT","Telegram","Spotify","Teams","ms-teams","Feishu","DingTalk"
 };
 static bool Snapshot(Candidate c,out long cpu,out IO io){
   long start,end,kernel,user;cpu=0;io=new IO();
   if(!GetProcessTimes(c.handle,out start,out end,out kernel,out user)||end!=0||!GetProcessIoCounters(c.handle,out io))return false;
   cpu=kernel+user;return start==c.birth;
 }
 static void VisitApps(CleanResult r,WaitHandle stop,List<Choice> preview,Choice[] allowed){
   var candidates=new List<Candidate>();
   using(var self=Process.GetCurrentProcess()){
    int session=self.SessionId;
    try{
     foreach(int pid in Minimized()){
       if(allowed!=null&&!allowed.Any(x=>x.pid==pid))continue;
       if(stop.WaitOne(0))return;
       try{using(var p=Process.GetProcessById(pid)){
         if(p.SessionId!=session||p.WorkingSet64<64*MB||!supported.Contains(p.ProcessName)||p.MainWindowHandle==IntPtr.Zero||!IsIconic(p.MainWindowHandle))continue;
         long birth=p.StartTime.ToFileTimeUtc();
         if(allowed!=null&&!allowed.Any(x=>x.pid==pid&&x.birth==birth&&x.name==p.ProcessName))continue;
         var c=new Candidate{id=pid,name=p.ProcessName,birth=birth,bytes=p.WorkingSet64,handle=OpenProcess(preview==null?0x1100:0x1000,false,pid)};
         if(c.handle.IsInvalid||!Snapshot(c,out c.cpu,out c.io)||p.HasExited){c.Dispose();continue;}
         candidates.Add(c);
       }}catch(SystemException){}
     }
     if(candidates.Count==0||stop.WaitOne(1300))return;
     foreach(var c in candidates){
       if(stop.WaitOne(0))return;
       long t;IO z;
       if(!Snapshot(c,out t,out z)||t<c.cpu||t-c.cpu>900000||z.readBytes-c.io.readBytes>1048576||z.writeBytes-c.io.writeBytes>262144)continue;
       if(!Minimized().Contains(c.id))continue;
       if(preview!=null)preview.Add(new Choice{pid=c.id,birth=c.birth,name=c.name,bytes=c.bytes});
       else if(allowed!=null&&allowed.Any(x=>x.pid==c.id&&x.birth==c.birth)&&!stop.WaitOne(0)&&EmptyWorkingSet(c.handle))r.touched.Add(c.name);
     }
    }finally{foreach(var c in candidates)c.Dispose();}
   }
 }
 // Only automatically named, disposable, stale files directly under the local user's Temp.
 internal static bool Disposable(string name,FileAttributes attrs,DateTime created,DateTime modified,DateTime now){
   Guid id;
   return name.Length==40 && name.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase)
     && Guid.TryParseExact(name.Substring(0,36),"D",out id)
     && (attrs & ~(FileAttributes.Archive|FileAttributes.Temporary|FileAttributes.Normal|FileAttributes.NotContentIndexed))==0
     && created<now.AddDays(-14) && modified<now.AddDays(-14) && created.Year>=2000 && modified.Year>=2000;
 }
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint attributes,IntPtr template);
 [StructLayout(LayoutKind.Sequential)]struct FileInfoNative{
   public uint attrs;public System.Runtime.InteropServices.ComTypes.FILETIME created,access,modified;
   public uint volume,high,low,links,fileHigh,fileLow;
 }
 [DllImport("kernel32.dll")]static extern bool GetFileInformationByHandle(SafeFileHandle h,out FileInfoNative info);
 [DllImport("kernel32.dll")]static extern bool SetFileInformationByHandle(SafeFileHandle h,int type,ref int value,uint length);
 static DateTime Utc(System.Runtime.InteropServices.ComTypes.FILETIME f){return DateTime.FromFileTimeUtc(((long)f.dwHighDateTime<<32)|(uint)f.dwLowDateTime);}
 internal static void VisitTemps(DirectoryInfo folder,CleanResult r,WaitHandle stop,List<Choice> preview,Choice[] allowed){
   DateTime now=DateTime.UtcNow;
   if(!folder.Exists||(folder.Attributes&FileAttributes.ReparsePoint)!=0)return;
   foreach(var file in folder.EnumerateFiles("*.tmp",SearchOption.TopDirectoryOnly)){
     if(stop.WaitOne(0)||(preview!=null&&preview.Count>=200))return;
     if(allowed!=null&&!allowed.Any(x=>x.IsFile&&x.name==file.Name))continue;
     try{
       if(!Disposable(file.Name,file.Attributes,file.CreationTimeUtc,file.LastWriteTimeUtc,now))continue;
       // Exclusive handle, open link itself, recheck identity/age and never follow links.
       using(var h=CreateFile(file.FullName,preview==null?0x10080u:0x80u,0,IntPtr.Zero,3,0x200000,IntPtr.Zero)){
         FileInfoNative info;
         if(h.IsInvalid||!GetFileInformationByHandle(h,out info)||info.links!=1||info.high!=0||info.low>64*MB||
            !Disposable(file.Name,(FileAttributes)info.attrs,Utc(info.created),Utc(info.modified),now))continue;
         string key=string.Join("/",info.volume,info.fileHigh,info.fileLow,Utc(info.created).Ticks,Utc(info.modified).Ticks,info.low);
         if(preview!=null){preview.Add(new Choice{name=file.Name,key=key,bytes=info.low});continue;}
         if(allowed==null||!allowed.Any(x=>x.IsFile&&x.name==file.Name&&x.key==key)||stop.WaitOne(0))continue;
         int remove=1;
         if(SetFileInformationByHandle(h,4,ref remove,4)){r.files++;r.bytes+=info.low;}
       }
     }catch(SystemException){}
   }
 }
 static DirectoryInfo TempFolder(){
   var folder=new DirectoryInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp"));
   return string.Equals(folder.FullName.TrimEnd('\\'),Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)?folder:null;
 }
 public static List<Choice> Preview(WaitHandle stop){
   var items=new List<Choice>();
   VisitApps(null,stop,items,null);
   var folder=TempFolder();
   if(folder!=null)VisitTemps(folder,null,stop,items,null);
   return items.OrderBy(x=>x.IsFile).ThenByDescending(x=>x.bytes).ToList();
 }
 public static CleanResult Run(WaitHandle stop,Choice[] selected){
   if(selected==null||selected.Length==0)throw new ArgumentException("Empty selection");
   var r=new CleanResult{requestedApps=selected.Count(x=>!x.IsFile),requestedFiles=selected.Count(x=>x.IsFile)};
   r.Capture(false);
   try{if(r.requestedApps>0)VisitApps(r,stop,null,selected);}catch(SystemException){r.problem=true;}
   if(r.requestedFiles>0&&!stop.WaitOne(0))try{
     var folder=TempFolder();if(folder!=null)VisitTemps(folder,r,stop,null,selected);
   }catch(SystemException){r.problem=true;}
   if(!stop.WaitOne(1400))r.Capture(true);
   return r;
 }
}