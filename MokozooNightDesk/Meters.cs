using System;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Globalization;

sealed class Gpu:IDisposable {
 // Native WDDM structures, Windows x64.
 [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters(IntPtr p);
 [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref int h);
 [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref Info query);
 [DllImport("gdi32.dll")] static extern int D3DKMTQueryStatistics(ref Stats stats);
 [StructLayout(LayoutKind.Sequential)] struct Info {public int h,type; public IntPtr data;public int size;}
 [StructLayout(LayoutKind.Explicit, Size=0x328)] struct Stats {
   [FieldOffset(0)]public int type;
   [FieldOffset(4)]public long luid;
   [FieldOffset(24)]public long time;
   [FieldOffset(28)]public int count;
   [FieldOffset(0x320)]public int node;
 }
 public int h,vendor,dev;public long luid;
 long[] previous;
 long last;
 public double use=double.NaN, temp=double.NaN;
 public string name{get{return vendor==0x1002?(dev==0x164e?"AMD Radeon Graphics":"AMD Radeon"):vendor==0x10de?(dev==0x2d05?"NVIDIA GeForce RTX 5060":"NVIDIA"):"GPU";}}
 public static List<Gpu> Open(){
   var list=new List<Gpu>();
   IntPtr p=Marshal.AllocHGlobal(512);
   try {
     Marshal.Copy(new byte[512],0,p,512);
     if(D3DKMTEnumAdapters(p)!=0)return list;
     for(int i=0;i<Math.Min(16,Marshal.ReadInt32(p));i++){
       int pos=4+20*i;
       Gpu a=new Gpu{h=Marshal.ReadInt32(p,pos),luid=Marshal.ReadInt64(p,pos+4)};
       a.vendor=a.Query(31,28,4);a.dev=a.Query(31,28,8);
       Stats s=new Stats{luid=a.luid};
       if(a.vendor==0x1414||a.vendor<=0||D3DKMTQueryStatistics(ref s)!=0||s.count<=0||s.count>128){a.Dispose();continue;}
       a.previous=new long[s.count];list.Add(a);
     }
   } finally {Marshal.FreeHGlobal(p);}
   list.Sort((a,b)=>a.vendor.CompareTo(b.vendor));
   return list;
 }
 int Query(int kind,int len,int offset){
    IntPtr p=Marshal.AllocHGlobal(len);
    try{
      Marshal.Copy(new byte[len],0,p,len);var info=new Info{h=h,type=kind,size=len,data=p};
      return D3DKMTQueryAdapterInfo(ref info)==0?Marshal.ReadInt32(p,offset):-1;
    } finally {Marshal.FreeHGlobal(p);}
 }
 public void Read(){
    int t=Query(62,64,56);temp=t>0&&t<1400?t*.1:double.NaN;
    long now=Stopwatch.GetTimestamp(); double seconds=(now-last)/(double)Stopwatch.Frequency;
    long max=-1;
    for(int i=0;i<previous.Length;i++){
       Stats s=new Stats{luid=luid,type=5,node=i};
       if(D3DKMTQueryStatistics(ref s)==0){
          if(last!=0&&previous[i]!=long.MinValue&&s.time>=previous[i])max=Math.Max(max,s.time-previous[i]);
          previous[i]=s.time;
       }else previous[i]=long.MinValue;
    }
    last=now;use=max>=0&&seconds>0?Math.Min(100,max/100000.0/seconds):double.NaN;
 }
 public void Dispose(){if(h!=0){D3DKMTCloseAdapter(ref h);h=0;}}
 public override string ToString(){return name+"  "+luid.ToString("X")+"  "+previous.Length+" nodes: "+string.Join(",",previous)+" usage "+use.ToString("F2")+" temp "+temp;}
}
sealed class Sample {
 public double cpu=double.NaN,ghz=double.NaN,ram=double.NaN,used,total,disk=double.NaN,down=double.NaN,up=double.NaN;
 public double[] gpu={double.NaN,double.NaN},temp={double.NaN,double.NaN};
 public string[] names={"GPU 0","GPU 1"};
 public double storage=double.NaN,freeDisk=double.NaN;
 public string net="",diskType="";public bool ready;
 public double[] Values(){return new double[]{cpu,ram,disk,down+up,gpu[0],gpu[1]};}
}
sealed class Meters:IDisposable{
 [DllImport("pdh.dll",CharSet=CharSet.Unicode)] static extern int PdhOpenQuery(string src,IntPtr u,out IntPtr q);
 [DllImport("pdh.dll",CharSet=CharSet.Unicode,EntryPoint="PdhAddEnglishCounterW",ExactSpelling=true)] static extern int Add(IntPtr q,string path,IntPtr u,out IntPtr c);
 [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr q);
 [DllImport("pdh.dll")] static extern int PdhGetFormattedCounterValue(IntPtr c,uint format,IntPtr type,out Value value);
 [DllImport("pdh.dll")] static extern int PdhCloseQuery(IntPtr q);
 [StructLayout(LayoutKind.Sequential)] struct Value{public int status;public double number;}
 [StructLayout(LayoutKind.Sequential)] struct Memory{public uint size,load;public ulong total,available,page,freepage,virt,freevirt,extended;}
 [DllImport("kernel32.dll")]static extern bool GlobalMemoryStatusEx(ref Memory m);
 public static long FreeMemory(out double usage){
   Memory m=new Memory{size=64};usage=double.NaN;
   if(!GlobalMemoryStatusEx(ref m)||m.total==0)return -1;
   usage=100.0*(m.total-m.available)/m.total;return (long)m.available;
 }
 [DllImport("kernel32.dll")]static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
 IntPtr query,perf,utility,idleDisk;
 long oldIdle,oldTime;
 double nominal=4.2;
 public List<Gpu> cards;
 long before,bytesIn,bytesOut;NetworkInterface wifi;
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr sec,uint mode,uint flags,IntPtr template);
 [DllImport("kernel32.dll")]static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h,uint code,byte[] input,int size,byte[] output,int len,out int returned,IntPtr async);
 static string DiskName(){
   try{using(var h=CreateFile(@"\\.\C:",0,7,IntPtr.Zero,3,0,IntPtr.Zero)){
     if(!h.IsInvalid){
       int n;var buf=new byte[2048];var input=new byte[12];
       if(DeviceIoControl(h,0x2d1400,input,12,buf,buf.Length,out n,IntPtr.Zero)&&n>=32&&BitConverter.ToInt32(buf,28)==17)return "NVMe SSD";
       input[0]=7;
       if(DeviceIoControl(h,0x2d1400,input,12,buf,buf.Length,out n,IntPtr.Zero)&&n>=9)return buf[8]==0?"SSD":"HDD";
     }
   }}catch{}
   return "活动时间";
 }
 string diskName=DiskName();
 public Meters(){
   try{nominal=Convert.ToDouble(Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0","~MHz",4200))/1000;}catch{}
   if(PdhOpenQuery(null,IntPtr.Zero,out query)==0){
     Add(query,@"\Processor Information(_Total)\% Processor Performance",IntPtr.Zero,out perf);
     Add(query,@"\Processor Information(_Total)\% Processor Utility",IntPtr.Zero,out utility);
     Add(query,@"\LogicalDisk(C:)\% Idle Time",IntPtr.Zero,out idleDisk);
   }
   try{cards=Gpu.Open();}catch{cards=new List<Gpu>();}
 }
 static double Read(IntPtr c){Value v;return c!=IntPtr.Zero&&PdhGetFormattedCounterValue(c,0x8200,IntPtr.Zero,out v)==0&&v.status<=1?v.number:double.NaN;}
 static double pct(double x){return Math.Max(0,Math.Min(100,x));}
 void Network(Sample s){
   NetworkInterface active=null;
   foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
     if(nic.NetworkInterfaceType!=NetworkInterfaceType.Wireless80211||nic.OperationalStatus!=OperationalStatus.Up)continue;
     if(nic.Description.IndexOf("Wi-Fi Direct",StringComparison.OrdinalIgnoreCase)>=0)continue;
     active=nic;if(nic.Name=="WLAN")break;
   }
   if(active==null){before=0;wifi=null;return;}
   var z=active.GetIPStatistics();long now=Stopwatch.GetTimestamp();double dt=(now-before)/(double)Stopwatch.Frequency;
   if(before!=0&&wifi!=null&&wifi.Id==active.Id&&dt>0){
     s.down=Math.Max(0,z.BytesReceived-bytesIn)*8.0/dt;s.up=Math.Max(0,z.BytesSent-bytesOut)*8.0/dt;
   }
   wifi=active;s.net=wifi.Name;before=now;bytesIn=z.BytesReceived;bytesOut=z.BytesSent;
 }
 public Sample Read(){
   Sample s=new Sample();
   long idle,k,u;if(GetSystemTimes(out idle,out k,out u)){
     if(oldTime>0&&k+u>oldTime)s.cpu=pct(100*(1-(idle-oldIdle)/(double)(k+u-oldTime)));
     oldIdle=idle;oldTime=k+u;
   }
   if(query!=IntPtr.Zero&&PdhCollectQueryData(query)==0){
     double cpu=Read(utility);if(!double.IsNaN(cpu))s.cpu=pct(cpu);
     s.ghz=nominal*Read(perf)/100;s.disk=pct(100-Read(idleDisk));
   }
   Memory m=new Memory{size=64};
   if(GlobalMemoryStatusEx(ref m)){s.total=m.total/1073741824.0;s.used=(m.total-m.available)/1073741824.0;s.ram=100*s.used/s.total;}
   try{Network(s);}catch{before=0;}
   for(int j=0;j<Math.Min(2,cards.Count);j++){
     var a=cards[j];a.Read();s.gpu[j]=a.use;s.temp[j]=a.temp;s.names[j]=a.name;
   }
   try{
     var drive=new System.IO.DriveInfo(@"C:\");
     long total=drive.TotalSize,free=drive.TotalFreeSpace;
     if(total>0&&free>=0&&free<=total){
       s.storage=100.0*(total-free)/total;
       s.freeDisk=free/1073741824.0;
     }
   }catch(System.IO.IOException){}catch(UnauthorizedAccessException){}
   s.diskType=diskName;s.ready=true;
   return s;
 }
 public void Dispose(){if(query!=IntPtr.Zero)PdhCloseQuery(query);foreach(var g in cards)g.Dispose();}
}

// Elapsed time is monotonic, in milliseconds. A single spike never triggers a notification.
sealed class UsageAlert{
 public int Limit{get;private set;}
 public bool Active{get;private set;}
 long above=-1,below=-1,previous=-1,next;
 readonly bool strict;
 public UsageAlert(int percent,bool strict=false){this.strict=strict;SetLimit(percent);}
 public void SetLimit(int percent){
   Limit=percent;Active=false;above=below=previous=-1;next=0;
 }
 public bool Update(double percent,long now){
   if(previous>=0 && now-previous>4000)above=below=-1;
   previous=now;
   if(double.IsNaN(percent)||percent<0||percent>100){
     above=below=-1;return false;
   }
   if(Active){
     if(percent<Limit-3){
       if(below<0)below=now;
       if(now-below>=10000){Active=false;above=below=-1;}
     }else below=-1;
     return false;
   }
   if(percent<Limit||(strict&&percent==Limit)){above=-1;return false;}
   if(above<0)above=now;
   if(now-above<10000)return false;
   Active=true;below=-1;
   if(now<next)return false;
   next=now+1800000;return true;
 }
}