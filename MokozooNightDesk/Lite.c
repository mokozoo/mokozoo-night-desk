// Mokozoo, compact Win32 host. All monitoring is read-only.
#define UNICODE
#define _UNICODE
#define WIN32_LEAN_AND_MEAN

#include <winsock2.h>
#include <windows.h>
#include <ws2tcpip.h>
#include <iphlpapi.h>
#include <netioapi.h>
#include <pdh.h>
#include <psapi.h>
#include <commctrl.h>
#include <shellapi.h>
#include <stdint.h>
#include <stdio.h>
#include <wchar.h>
#include <math.h>
typedef uint32_t Pixel;
typedef long long i64;
typedef unsigned long long u64;
typedef unsigned char u8;
#define len(a) (sizeof(a)/sizeof((a)[0]))
#define fmt(s,...) swprintf(s,len(s),__VA_ARGS__)
static HWND win,tip;
static HINSTANCE inst;
static int dpi,zoom=60,pinned,limit=80,climit=78,xpos,ypos,width,height,bar,hot=-1;
static wchar_t dir[MAX_PATH],config[MAX_PATH];
static double clamp(double x){return x<0?0:x>100?100:x;}
typedef struct {int handle,vendor,device,nodes;LUID luid; i64 prev[128],last;double use,temp;} Adapter;
static Adapter cards[2];
static int nCards;
typedef LONG(WINAPI *KMT)(void*);
static KMT kEnum,kInfo,kStats,kClose;
static int info(int handle,int type,int size,int offset){
 DWORD buf[16]={0};
 struct{int h,type;void* data;int bytes;} p={handle,type,buf,size};
 return kInfo(&p)==0?(int)buf[offset/4]:-1;
}
static void closeAdapters(void){
 for(int i=0;i<nCards;i++)kClose(&cards[i].handle);
 nCards=0;ZeroMemory(cards,sizeof cards);
}
typedef struct {int kind; LUID luid;HANDLE process;union{i64 run;struct{int segs,nodes;};};u8 pad[768];int node;int reserved;} Query;
_Static_assert(sizeof(Query)==0x328,"KMT x64");
static void openAdapters(void){
 closeAdapters();
 HMODULE g=GetModuleHandleW(L"gdi32.dll");
 kEnum=(KMT)GetProcAddress(g,"D3DKMTEnumAdapters"); kInfo=(KMT)GetProcAddress(g,"D3DKMTQueryAdapterInfo");
 kStats=(KMT)GetProcAddress(g,"D3DKMTQueryStatistics"); kClose=(KMT)GetProcAddress(g,"D3DKMTCloseAdapter");
 if(!kEnum||!kStats||!kClose||!kInfo)return;
 struct{int count;struct{int handle;LUID luid;int sources,flags;} entries[16];} data={0};
 if(kEnum(&data)!=0)return;
 for(int j=0;j<data.count&&j<16;j++){
   Adapter a={.handle=data.entries[j].handle,.luid=data.entries[j].luid,.use=-1,.temp=-1};
   a.vendor=info(a.handle,31,28,4);a.device=info(a.handle,31,28,8);
   Query s={.luid=a.luid};
   if(a.vendor<=0||a.vendor==0x1414||nCards>=2||kStats(&s)!=0||s.nodes<=0||s.nodes>128){kClose(&a.handle);continue;}
   a.nodes=s.nodes;cards[nCards++]=a;
 }
 if(nCards==2&&cards[0].vendor>cards[1].vendor){Adapter tmp=cards[0];cards[0]=cards[1];cards[1]=tmp;}
}
static void updateGPU(void){
 static int fails;
 if(fails>=4){openAdapters();fails=0;}
 LARGE_INTEGER now,hz;QueryPerformanceCounter(&now);QueryPerformanceFrequency(&hz);
 int valid=0;
 for(int i=0;i<nCards;i++){
   Adapter *a=cards+i;int temp=info(a->handle,62,64,56);
   a->temp=temp>0&&temp<1400?temp*.1:-1;
   i64 peak=-1;
   for(int k=0;k<a->nodes;k++){
     Query q={.kind=5,.luid=a->luid,.node=k};
     if(kStats(&q)!=0){a->prev[k]=INT64_MIN;continue;}
     if(a->last&&a->prev[k]!=INT64_MIN&&q.run>=a->prev[k]&&q.run-a->prev[k]>peak)peak=q.run-a->prev[k];
     a->prev[k]=q.run;
   }
   a->use=peak<0?-1:clamp((double)peak*hz.QuadPart/(now.QuadPart-a->last)/100000.);
   a->last=now.QuadPart;if(peak>=0)valid++;
 }
 fails=valid&&valid==nCards?0:fails+1;
}
static PDH_HQUERY pdh;
static PDH_HCOUNTER cpuPerf,cpuUtility,diskIdle;
static double nominal=4.2,ram=-1,used,capacity,cPct=-1,cFree=-1,ghz=-1,values[6]={-1,-1,-1,-1,-1,-1},hist[6][40],up=-1,down=-1;
static int signalCount,wifiOn;
static int ready;
static void initMeters(void){
 DWORD mhz=0,bytes=4;
 if(RegGetValueW(HKEY_LOCAL_MACHINE,L"HARDWARE\\DESCRIPTION\\System\\CentralProcessor\\0",L"~MHz",RRF_RT_REG_DWORD,NULL,&mhz,&bytes)==0&&mhz)nominal=mhz*.001;
 if(!PdhOpenQueryW(NULL,0,&pdh)){
   PdhAddEnglishCounterW(pdh,L"\\Processor Information(_Total)\\% Processor Performance",0,&cpuPerf);
   PdhAddEnglishCounterW(pdh,L"\\Processor Information(_Total)\\% Processor Utility",0,&cpuUtility);
   PdhAddEnglishCounterW(pdh,L"\\LogicalDisk(C:)\\% Idle Time",0,&diskIdle);
 }
 openAdapters();
}
static double perf(PDH_HCOUNTER counter){
 PDH_FMT_COUNTERVALUE v;
 return counter&&!PdhGetFormattedCounterValue(counter,PDH_FMT_DOUBLE|PDH_FMT_NOCAP100,NULL,&v)&&v.CStatus<=1?v.doubleValue:-1;
}
static void network(void){
 static NET_LUID luid;
 static u64 before,rx,tx;
 MIB_IF_ROW2 z={0};z.InterfaceLuid=luid;
 if(!luid.Value||GetIfEntry2(&z)||z.OperStatus!=IfOperStatusUp){
   luid.Value=0;before=0;PMIB_IF_TABLE2 table=NULL;
   if(!GetIfTable2(&table)){
     for(ULONG j=0;j<table->NumEntries;j++){
       MIB_IF_ROW2 *r=&table->Table[j];
       if(r->Type!=71||r->OperStatus!=IfOperStatusUp||wcsstr(r->Description,L"Wi-Fi Direct"))continue;
       z=*r;luid=z.InterfaceLuid;
       if(!_wcsicmp(z.Alias,L"WLAN"))break;
     }
     FreeMibTable(table);
   }
 }
 wifiOn=luid.Value!=0;up=down=-1;
 if(!wifiOn)return;
 u64 now=GetTickCount64();
 if(before&&now>before&&z.InOctets>=rx&&z.OutOctets>=tx){
   down=(z.InOctets-rx)*8000.0/(now-before);up=(z.OutOctets-tx)*8000.0/(now-before);
 }
 before=now;rx=z.InOctets;tx=z.OutOctets;
}
static void sample(void){
 static i64 prevTime,prevIdle;
 LARGE_INTEGER idle,k,u;double cpu=-1;
 if(GetSystemTimes((FILETIME*)&idle,(FILETIME*)&k,(FILETIME*)&u)){
   i64 total=k.QuadPart+u.QuadPart;
   if(prevTime&&total>prevTime)cpu=clamp(100-100.0*(idle.QuadPart-prevIdle)/(total-prevTime));
   prevTime=total;prevIdle=idle.QuadPart;
 }
 values[2]=-1;ghz=-1;
 if(pdh&&!PdhCollectQueryData(pdh)){
   double a=perf(cpuPerf),b=perf(cpuUtility),c=perf(diskIdle);
   if(a>0)ghz=nominal*a/100;if(b>=0)cpu=clamp(b);if(c>=0)values[2]=clamp(100-c);
 }
 MEMORYSTATUSEX m={.dwLength=sizeof m};
 ram=-1;if(GlobalMemoryStatusEx(&m)){capacity=m.ullTotalPhys/1073741824.;used=capacity-m.ullAvailPhys/1073741824.;ram=100*used/capacity;}
 ULARGE_INTEGER cap,avail;
 if(GetDiskFreeSpaceExW(L"C:\\",NULL,&cap,&avail)&&cap.QuadPart){
    cFree=avail.QuadPart/1073741824.;cPct=100.-(double)avail.QuadPart*100/cap.QuadPart;
 }else cPct=-1;
 network();updateGPU();
 values[0]=cpu;values[1]=ram;values[3]=down+up;
 for(int j=0;j<2;j++)values[j+4]=j<nCards?cards[j].use:-1;
 for(int j=0;j<6;j++){
   memmove(hist[j],hist[j]+1,39*sizeof(double));hist[j][39]=values[j];
 }
 if(signalCount<40)signalCount++;ready=1;
}

#define SW 672
#define SH 140
#define PW 1120
#define PH 256
#define FRAMES 48
static HDC canvas,base;
static HBITMAP screenBmp,baseBmp;
static HGDIOBJ canvasPrev,basePrev;
static Pixel *out,*panel,strip[SW*SH];
static const Pixel *back,*frames[FRAMES],*ends[FRAMES];
static HFONT fonts[5];
static const int centers[]={936,997,1058,731,795,859};
static const Pixel accents[]={0xd6acff,0xffce99,0x93ffc9,0x62f5fc,0xff96df,0x95d9ff};
static int ramHigh,driveHigh,busy,done,dirty=1,frameIndex=-1;
static u64 doneUntil;
static wchar_t feedback[100];
static COLORREF rgb(Pixel x){return RGB(x>>16,x>>8,x);}
static HBITMAP dib(int w,int h,Pixel **data){
 BITMAPINFO info={.bmiHeader={sizeof(BITMAPINFOHEADER),w,-h,1,32,BI_RGB}};
 return CreateDIBSection(NULL,&info,DIB_RGB_COLORS,(void**)data,NULL,0);
}
static int openSkin(void){
 HRSRC rs=FindResourceW(inst,MAKEINTRESOURCEW(111),RT_RCDATA);
 if(!rs)return 0;
 back=LockResource(LoadResource(inst,rs));
 const Pixel *p=back+PW*PH,*end=back+SizeofResource(inst,rs)/4;
 for(int i=0;i<FRAMES;i++){
   if(p>=end)return 0;
   int size=*p++;if(size<=0||size%4||size/4>end-p)return 0;
   frames[i]=p;ends[i]=p+size/4;p=ends[i];
 }
 canvas=CreateCompatibleDC(NULL);base=CreateCompatibleDC(NULL);
 baseBmp=dib(PW,PH,&panel);basePrev=SelectObject(base,baseBmp);
 SetBkMode(base,TRANSPARENT);SetTextAlign(base,TA_CENTER|TA_TOP);
 int sizes[]={54,23,20,24,19};
 for(int i=0;i<5;i++)fonts[i]=CreateFontW(-sizes[i],0,0,0,FW_BOLD,0,0,0,DEFAULT_CHARSET,0,0,ANTIALIASED_QUALITY,0,i==4?L"Microsoft YaHei":L"Segoe UI");
 return canvas&&base&&baseBmp;
}
static void text(int x,int y,int font,int col,const wchar_t *s){
 HGDIOBJ old=SelectObject(base,fonts[font]);SIZE sz;int n=(int)wcslen(s);
 GetTextExtentPoint32W(base,s,n,&sz);SetTextColor(base,rgb(col));
 TextOutW(base,x,y-234-sz.cy/2-1,s,n);SelectObject(base,old);
}
static void box(int x,int y,int w,int h,int r,int fill){
 HGDIOBJ p=SelectObject(base,GetStockObject(NULL_PEN)),b=SelectObject(base,GetStockObject(DC_BRUSH));
 SetDCBrushColor(base,rgb(fill));RoundRect(base,x,y-234,x+w,y+h-234,r,r);
 SelectObject(base,p);SelectObject(base,b);
}
static void line(int x,int y,int xx,int yy,int w,Pixel c){
 HPEN p=CreatePen(PS_SOLID,w,rgb(c));HGDIOBJ old=SelectObject(base,p);
 MoveToEx(base,x,y-234,NULL);LineTo(base,xx,yy-234);SelectObject(base,old);DeleteObject(p);
}
static void graph(int j,int x){
 double high=j==3?64000:100;
 if(j==3)for(int k=40-signalCount;k<40;k++)if(hist[j][k]>high)high=hist[j][k];
 int px=0,py=0;
 line(x-69,445,x+69,445,1,0x3e405e);
 for(int i=40-signalCount;i<40;i++){
   if(hist[j][i]<0){px=0;continue;}
   double u=hist[j][i]/high;
   int nx=x+68-(39-i)*136/39,ny=445-(int)(20*(j==3?sqrt(u):u)+.5);
   if(px)line(px,py,nx,ny,3,accents[j]);
   px=nx;py=ny;
 }
 if(px)box(px-3,py-3,7,7,7,accents[j]);
}
static void rate(wchar_t *s,double n){
 if(n<0)wcscpy(s,L"—");
 else if(n>=1e9)swprintf(s,64,L"%.2f Gbps",n/1e9);
 else if(n>=1e6)swprintf(s,64,L"%.1f Mbps",n/1e6);
 else swprintf(s,64,n>=1e4?L"%.0f Kbps":L"%.1f Kbps",n/1e3);
}
static void drawBase(void){
 GdiFlush();memcpy(panel,back,PW*PH*4);
 wchar_t s[100];
 if(hot>=0&&hot<6)line(centers[hot]-12,283,centers[hot]+12,283,3,hot==2?0xff96a6:0xd7baff);
 if(pinned)box(950,242,10,10,10,0x88ffb4);
 fmt(s,L"%d%%",zoom);text(795,263,2,0xfffaff,s);
 if(busy||done){
   box(234,244,444,38,28,hot==7?0x376678:0x233f58);
   text(456,263,4,0x99f5e3,busy?L"正在检查内存和 C 盘…":feedback);
 }else if(ramHigh||driveHigh){
   if(ramHigh&&driveHigh)fmt(s,L"内存余 %.1f GB  ·  C 盘已用 %.0f%%  ·  选择清理",capacity-used,cPct);
   else if(ramHigh)fmt(s,L"!    内存余 %.1f GB   ·   点击选择清理     ›",capacity-used);
   else fmt(s,L"!    C 盘已用 %.0f%%   ·   点击选择清理     ›",cPct);
   box(234,244,444,38,28,hot==6?0xffd592:0x553947);text(456,263,4,hot==6?0x452431:0xffda98,s);
 }else{
   box(234,244,180,38,28,hot==6?0x487587:0x284758);text(324,263,4,0xa5ffeb,L"点击选择清理");
 }
 if(hot==9)line(229,460,351,460,3,0xffc087);
 for(int i=0;i<6;i++){
  int x=110+180*i;
  if(i==3){
    if(!wifiOn&&ready)text(x,380,4,accents[3],L"未连接");
    else for(int d=0;d<2;d++){
      int cy=d?398:364,ax=x-64,sg=d?-1:1;
      line(ax,cy-8,ax,cy+8,3,accents[3]);line(ax-7,cy,ax,cy+8*sg,3,accents[3]);line(ax+7,cy,ax,cy+8*sg,3,accents[3]);
      rate(s,d?up:down);text(x+12,cy,wcslen(s)>9?2:1,accents[3],s);
    }
  }else{
    if(values[i]<0)wcscpy(s,L"—");else fmt(s,L"%.0f%%",values[i]);
    text(x,368,0,i==1&&ramHigh?0xffc087:0xfffbf6,s);
    wcscpy(s,L"—");
    if(i==0&&ghz>0)fmt(s,L"%.2f GHz",ghz);
    if(i==1&&ram>=0)fmt(s,L"%.1f / %.1f GB",used,capacity);
    if(i==2&&cPct>=0)fmt(s,L"空间已用 %.1f%%",cPct);
    if(i>3&&i-4<nCards&&cards[i-4].temp>=0)fmt(s,L"%.0f°C",cards[i-4].temp);
    text(x,407,i==2?4:i==1?2:1,(i==1&&ramHigh)||(i==2&&driveHigh)?0xffab79:accents[i],s);
  }
  graph(i,x);
 }
 GdiFlush();
 for(int y=6;y<=227;y++)for(int x=32;x<1088;x++)panel[PW*y+x]|=0xff000000;
}
static inline Pixel lerp(Pixel a,Pixel b,int u){
 const Pixel m=0x00ff00ff;
 return ((((a&m)*(256-u)+(b&m)*u)>>8)&m)|((((a>>8)&m)*(256-u)+((b>>8)&m)*u)&~m);
}
static void scalePixels(Pixel* dst,int dw,int dh,const Pixel* src,int sw,int sh){
 if(sw==dw&&sh==dh){memcpy(dst,src,sw*sh*4);return;}
 int sx=sw*65536/dw,sy=sh*65536/dh;
 for(int j=0;j<dh;j++){
   int yy=max(0,min((sh-1)*65536-1,j*sy+sy/2-32768)),v=(yy>>8)&255;
   const Pixel* row=src+sw*(yy>>16);
   for(int k=0;k<dw;k++){
      int xx=max(0,min((sw-1)*65536-1,k*sx+sx/2-32768)),u=(xx>>8)&255;
      const Pixel *p=row+(xx>>16);
      *dst++=lerp(lerp(p[0],p[1],u),lerp(p[sw],p[sw+1],u),v);
   }
 }
}
static void paint(void){
 if(!out||IsIconic(win))return;
 int fr=(int)(GetTickCount64()%8000*FRAMES/8000);
 if(!dirty&&fr==frameIndex)return;
 if(dirty){
   drawBase();scalePixels(out+width*bar,width,height-bar,panel,PW,PH);dirty=0;
 }
 if(fr!=frameIndex){
   frameIndex=fr;
   memset(strip,0,sizeof strip);
   for(const Pixel *p=frames[fr];p+2<=ends[fr];){
     unsigned start=*p++,count=*p++;
     if(start>=SW*SH||count>SW*SH-start||count>ends[fr]-p)break;
     memcpy(strip+start,p,count*4);p+=count;
   }
   scalePixels(out,width,bar,strip,SW,SH);
 }
 POINT pos={xpos,ypos},zero={0};SIZE size={width,height};
 BLENDFUNCTION blend={AC_SRC_OVER,0,255,AC_SRC_ALPHA};
 UpdateLayeredWindow(win,NULL,&pos,&size,canvas,&zero,0,&blend,ULW_ALPHA);
}

typedef struct{wchar_t largest[512],growth[512],result[128],report[2048];LONG state;} Shared;
static Shared *sh;
static HANDLE mapping,child;
static DWORD childId;
static HICON icon;
static NOTIFYICONDATAW note;
static int hasNote;
static void trends(u64 now){
 typedef struct{DWORD pid;u64 birth;int n;int mb[11];int seen;} Series;
 typedef struct{wchar_t name[70];int total;} Group;
 static Series series[512];
 static u64 last;
 if(last&&now-last<60000)return;
 if(now-last>100000)memset(series,0,sizeof series);
 last=now;
 DWORD ids[4096],bytes,session;
 if(!EnumProcesses(ids,sizeof ids,&bytes)||!ProcessIdToSessionId(GetCurrentProcessId(),&session))return;
 Group groups[512];int ng=0,susp=0,complete=0;
 wchar_t growth[512]=L"近 10 分钟持续增长，建议检查 ";
 for(int i=0;i<len(series);i++)series[i].seen=0;
 for(DWORD k=0;k<bytes/4;k++){
  DWORD sid;
  if(!ids[k]||!ProcessIdToSessionId(ids[k],&sid)||sid!=session)continue;
  HANDLE h=OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION,FALSE,ids[k]);if(!h)continue;
  PROCESS_MEMORY_COUNTERS_EX mem={.cb=sizeof mem};
  wchar_t path[512];DWORD n=len(path);FILETIME t,other;
  BOOL ok=GetProcessMemoryInfo(h,(PROCESS_MEMORY_COUNTERS*)&mem,sizeof mem)&&mem.PrivateUsage>=32*1048576&&
   QueryFullProcessImageNameW(h,0,path,&n)&&GetProcessTimes(h,&t,&other,&other,&other);
  CloseHandle(h);if(!ok)continue;
  wchar_t *name=wcsrchr(path,L'\\');name=name?name+1:path;
  wchar_t *dot=wcsrchr(name,L'.');if(dot)*dot=0;
  if(wcslen(name)>65)name[65]=0;
  int j=0,mb=(int)(mem.PrivateUsage/1048576);
  for(;j<ng;j++)if(!_wcsicmp(groups[j].name,name))break;
  if(j==ng&&ng<512){wcscpy(groups[j].name,name);groups[j].total=0;ng++;}
  if(j<ng)groups[j].total+=mb;
  u64 birth=((u64)t.dwHighDateTime<<32)|t.dwLowDateTime;
  Series *s=NULL;
  for(int i=0;i<len(series);i++){
   if(series[i].pid==ids[k]&&series[i].birth==birth){s=series+i;break;}
   if(!s&&!series[i].pid)s=series+i;
  }
  if(!s)continue;
  s->seen=1;s->pid=ids[k];s->birth=birth;
  if(s->n==11){memmove(s->mb,s->mb+1,10*sizeof(int));s->n--;}
  s->mb[s->n++]=mb;
  if(s->n<11)continue;
  complete=1;
  if(susp>=3||mb-s->mb[0]<256)continue;
  int rises=0;
  for(int i=1;i<11;i++){
   int d=s->mb[i]-s->mb[i-1];
   if(d>4)rises++;else if(d< -32){rises=0;break;}
  }
  if(rises>=8){
    wchar_t item[125];fmt(item,L"%ls%ls (PID %lu) +%d MB",susp?L"，":L"",name,ids[k],mb-s->mb[0]);wcscat(growth,item);susp++;
  }
 }
 for(int i=0;i<len(series);i++)if(!series[i].seen)memset(series+i,0,sizeof(Series));
 wchar_t biggest[512]=L"";
 for(int k=0;k<3&&k<ng;k++){
   int m=0;for(int j=1;j<ng;j++)if(groups[j].total>groups[m].total)m=j;
   wchar_t tmp[125];fmt(tmp,L"%ls%ls %.1f GB",k?L"，":L"",groups[m].name,groups[m].total/1024.);wcscat(biggest,tmp);groups[m].total=0;
 }
 wcscpy(sh->largest,ng?biggest:L"正在采样");
 if(susp)wcscat(growth,L"。增长本身不能证明泄漏。");
 wcscpy(sh->growth,susp?growth:complete?L"近 10 分钟未发现明显持续增长。":L"采样中，连续运行 10 分钟后显示趋势。");
}
static BOOL CALLBACK activate(HWND h,LPARAM unused){
 DWORD pid;GetWindowThreadProcessId(h,&pid);
 if(pid!=childId||!IsWindowVisible(h))return TRUE;
 if(IsIconic(h))ShowWindow(h,SW_RESTORE);
 SetForegroundWindow(h);return FALSE;
}
static void checkReview(void){
 if(!child)return;
 LONG state=InterlockedCompareExchange(&sh->state,0,2);
 busy=state==1;
 if(state==2){
    lstrcpynW(feedback,sh->result,len(feedback));done=1;doneUntil=GetTickCount64()+12000;
 }
 if(WaitForSingleObject(child,0)==WAIT_OBJECT_0){
   CloseHandle(child);child=NULL;busy=0;InterlockedExchange(&sh->state,0);
 }
}
static void review(int automatic){
 checkReview();
 if(child){if(!automatic)EnumWindows(activate,0);return;}
 wchar_t file[512],cmd[700];fmt(file,L"%ls\\LiteReview.exe",dir);
 fmt(cmd,L"\"%ls\" %lu %d %d %d %d %d %d",file,GetCurrentProcessId(),automatic,dpi,xpos,ypos,width,height);
 STARTUPINFOW si={.cb=sizeof si};PROCESS_INFORMATION pi={0};
 if(!CreateProcessW(file,cmd,NULL,NULL,FALSE,NORMAL_PRIORITY_CLASS,NULL,dir,&si,&pi)){
    MessageBoxW(win,L"清理确认窗未能启动。没有执行清理。",L"Mokozoo",MB_ICONWARNING);return;
 }
 child=pi.hProcess;childId=pi.dwProcessId;CloseHandle(pi.hThread);
}
static void details(void){
 wchar_t msg[4096];
 fmt(msg,L"默认指令\r\n查看我的内存和磁盘，有什么可以优化的，把垃圾和内存泄漏都给我解决了\r\n\r\n内存可用 %.1f / %.1f GB，C 盘剩余 %.1f GB。\r\n主要应用的专用提交量（按名称合计）\r\n%ls\r\n%ls\r\n\r\n%ls\r\n\r\n确认后会尝试回收已最小化的空闲应用驻留内存，不关闭软件。仅删除勾选的过期临时文件。软件内部泄漏需要定位到具体程序修复。",capacity-used,capacity,cFree,sh->largest,sh->growth,sh->report[0]?sh->report:L"还没有执行清理。");
 MessageBoxW(win,msg,L"Mokozoo · 内存与磁盘检查",MB_ICONINFORMATION);
}
typedef struct{u64 since,last,cool;int active;} Alert;
static Alert memAlert,diskAlert;
static int alert(Alert *a,double pct,int threshold,int strict,u64 now){
 if(now-a->last>4000)a->since=0;
 a->last=now;
 if(pct<0||(a->active?pct>=threshold-3:pct<threshold||(strict&&pct==threshold))){a->since=0;return 0;}
 if(!a->since)a->since=now;
 if(now-a->since<10000)return 0;
 a->active=!a->active;a->since=0;
 if(!a->active||now<a->cool)return 0;
 a->cool=now+1800000;return 1;
}
static void update(void){
 u64 now=GetTickCount64();
 sample();trends(now);checkReview();
 if(now>doneUntil)done=0;
 int mem=alert(&memAlert,ram,limit,1,now),disk=alert(&diskAlert,cPct,climit,0,now);
 ramHigh=memAlert.active&&ram>=0;driveHigh=diskAlert.active&&cPct>=0;
 dirty=1;
 if(mem)review(1);
 if(disk){
   note.cbSize=sizeof note;note.hWnd=win;note.uID=1;note.uCallbackMessage=WM_APP+2;note.hIcon=icon;
   note.uFlags=NIF_ICON|NIF_TIP|NIF_MESSAGE;wcscpy(note.szTip,L"Mokozoo · 点击检查可清理项目");
   if(!hasNote)hasNote=Shell_NotifyIconW(NIM_ADD,&note);
   note.uFlags=NIF_INFO;note.dwInfoFlags=NIIF_WARNING;
   wcscpy(note.szInfoTitle,L"Mokozoo · C 盘空间提醒");
   fmt(note.szInfo,L"C 盘已用 %.1f%%，还剩 %.1f GB。点击查看可清理项目。",cPct,cFree);
   Shell_NotifyIconW(NIM_MODIFY,&note);
 }
 if(hasNote&&!driveHigh){Shell_NotifyIconW(NIM_DELETE,&note);hasNote=0;}
}

static RECT area(POINT pt){
 MONITORINFO m={.cbSize=sizeof m};
 GetMonitorInfoW(MonitorFromPoint(pt,MONITOR_DEFAULTTONEAREST),&m);return m.rcWork;
}
static void confine(RECT r){
 xpos=max(r.left,min(r.right-width,xpos));ypos=max(r.top,min(r.bottom-height,ypos));
}
static void save(void){
 FILE *f=_wfopen(config,L"w");if(!f)return;
 fprintf(f,"%d\n%d\n%d\n%d\n%d\n%d\n0\nreview1\n",xpos,ypos,zoom,pinned,limit,climit);fclose(f);
}
static void resize(int z,int anchor){
 z=max(60,min(160,z));
 RECT r=area((POINT){xpos+width/2,ypos+height/2});
 int w=min((r.bottom-r.top-8)*1120/490,min(r.right-r.left-8,MulDiv(1120*dpi,z,14400)));
 w=max(250,w);int h=MulDiv(w,490,1120);
 Pixel *data;HBITMAP b=dib(w,h,&data);if(!b)return;
 HGDIOBJ old=SelectObject(canvas,b);
 if(!screenBmp)canvasPrev=old;
 else{
   DeleteObject(screenBmp);
   xpos+=anchor<0?width-w:MulDiv(width-w,centers[anchor],1120);
   ypos+=anchor<0?height-h:MulDiv(height-h,263,490);
 }
 zoom=z;width=w;height=h;bar=MulDiv(w,234,1120);out=data;screenBmp=b;
 confine(r);dirty=1;frameIndex=-1;paint();
 if(tip)save();
}
static void pin(void){
 pinned=!pinned;
 SetWindowPos(win,pinned?HWND_TOPMOST:HWND_NOTOPMOST,0,0,0,0,SWP_NOSIZE|SWP_NOMOVE|SWP_NOACTIVATE);
 dirty=1;save();paint();
}
static int hit(LPARAM lp){
 int x=MulDiv((short)LOWORD(lp),1120,width),y=MulDiv((short)HIWORD(lp),490,height);
 if(y>=235&&y<=290){
   for(int i=0;i<6;i++)if(abs(x-centers[i])<=29)return i;
   if(x>=234&&x<=(done||busy||ramHigh||driveHigh?678:414))return done&&!busy?7:6;
 }
 return y>290&&y<=476&&x>=20&&x<1100?8+(x-20)/180:-1;
}
static TOOLINFOW ti;
static wchar_t help[160];
static void hover(int id){
 if(hot==id)return;
 hot=id;dirty=1;
 const wchar_t *tips[]={pinned?L"取消置顶":L"置顶",L"最小化到任务栏",L"关闭小窗",L"缩小 10%",L"恢复到 100%",L"放大 10%",L"检查可清理项目，确认后才执行",L"查看清理详情和内存趋势",L"CPU 使用率与运行频率",L"",L"",L"Wi-Fi · ↓ 接收  ↑ 发送"};
 if(id==9)fmt(help,L"点击选择清理项目 · 可用 %.1f GB",capacity-used);
 else if(id==10)fmt(help,L"C 盘 · 上方为读写活跃时间，剩余空间 %.1f GB",cFree);
 else if(id==12||id==13){
    Adapter *a=cards+id-12;
    fmt(help,L"%ls · 占用率与温度",a->vendor==0x1002?L"AMD Radeon Graphics":a->vendor==0x10de?(a->device==0x2d05?L"NVIDIA GeForce RTX 5060":L"NVIDIA"):L"GPU");
 }
 else wcscpy(help,id<0?L"拖动移动 · 右键设置":tips[id]);
 SendMessageW(tip,TTM_UPDATETIPTEXTW,0,(LPARAM)&ti);
}
static void submenu(HMENU menu,int id,const wchar_t *name,int current){
 HMENU sub=CreatePopupMenu();wchar_t s[64];
 for(int z=id==100?60:70;z<=(id==100?160:95);z+=5){
   if(id==400&&z==80)AppendMenuW(sub,MF_STRING|(current==78?MF_CHECKED:0),478,L"78%");
   fmt(s,L"%d%%",z);AppendMenuW(sub,MF_STRING|(z==current?MF_CHECKED:0),id+z,s);
 }
 fmt(s,L"%ls    %d%%",name,current);AppendMenuW(menu,MF_POPUP,(UINT_PTR)sub,s);
}
static void menu(void){
 HMENU m=CreatePopupMenu();POINT p;GetCursorPos(&p);
 AppendMenuW(m,MF_GRAYED|MF_CHECKED,0,L"最低占用模式");
 AppendMenuW(m,MF_SEPARATOR,0,NULL);
 AppendMenuW(m,MF_STRING,1,L"选择清理项目…");
 AppendMenuW(m,MF_STRING,2,L"清理详情与内存趋势");
 AppendMenuW(m,MF_STRING,3,L"打开任务管理器");
 AppendMenuW(m,MF_STRING,4,L"查看 C 盘存储");
 AppendMenuW(m,MF_SEPARATOR,0,NULL);
 AppendMenuW(m,MF_STRING,5,pinned?L"取消置顶":L"置顶");
 submenu(m,100,L"窗口大小",zoom);
 submenu(m,300,L"内存提醒",limit);submenu(m,400,L"C 盘空间提醒",climit);
 AppendMenuW(m,MF_SEPARATOR,0,NULL);AppendMenuW(m,MF_STRING,6,L"最小化");AppendMenuW(m,MF_STRING,7,L"关闭");
 int id=TrackPopupMenu(m,TPM_RETURNCMD|TPM_RIGHTBUTTON,p.x,p.y,0,win,NULL);DestroyMenu(m);
 if(id>400&&climit!=id-400){climit=id-400;diskAlert=(Alert){0};driveHigh=0;save();}
 else if(id>300&&id<400&&limit!=id-300){limit=id-300;memAlert=(Alert){0};ramHigh=0;save();}
 else if(id>100&&id<300)resize(id-100,-1);
 else switch(id){
   case 1:review(0);break;case 2:details();break;
   case 3:{wchar_t task[512];GetSystemDirectoryW(task,MAX_PATH);wcscat(task,L"\\Taskmgr.exe");ShellExecuteW(win,L"open",task,NULL,NULL,SW_SHOW);break;}
   case 4:ShellExecuteW(win,L"open",L"ms-settings:storagesense",NULL,NULL,SW_SHOW);break;
   case 5:pin();break;case 6:ShowWindow(win,SW_MINIMIZE);break;case 7:PostMessageW(win,WM_CLOSE,0,0);break;
 }
}

static LRESULT CALLBACK proc(HWND h,UINT msg,WPARAM wp,LPARAM lp){
 static POINT start,orig;
 static int pressed=-2,drag;
 switch(msg){
 case WM_TIMER:
   if(wp==2)update();paint();return 0;
 case WM_DISPLAYCHANGE:if(out)resize(zoom,-1);return 0;
 case WM_SIZE:
   if(!out)return 0;
   if(wp==SIZE_MINIMIZED){KillTimer(h,1);SetTimer(h,2,2000,NULL);}
   else if(wp==SIZE_RESTORED){SetTimer(h,1,156,NULL);SetTimer(h,2,1000,NULL);dirty=1;}
   return 0;
 case WM_APP+1:if(IsIconic(h))ShowWindow(h,SW_RESTORE);SetForegroundWindow(h);return 0;
 case WM_APP+2:if(lp==NIN_BALLOONUSERCLICK||lp==WM_LBUTTONUP)review(0);return 0;
 case WM_SETCURSOR:
   if(LOWORD(lp)==HTCLIENT){SetCursor(LoadCursorW(NULL,drag?IDC_SIZEALL:(hot>=0&&hot<=7)||hot==9?IDC_HAND:IDC_ARROW));return TRUE;}break;
 case WM_MOUSEMOVE:{
    if(pressed!=-2&&GetCapture()==h&&(pressed<0||pressed>=8)){
      POINT pt={(short)LOWORD(lp),(short)HIWORD(lp)};ClientToScreen(h,&pt);
      if(!drag&&abs(pt.x-start.x)+abs(pt.y-start.y)>GetSystemMetrics(SM_CXDRAG))drag=1;
      if(drag){
        xpos=orig.x+pt.x-start.x;ypos=orig.y+pt.y-start.y;confine(area(pt));
        SetWindowPos(h,NULL,xpos,ypos,0,0,SWP_NOSIZE|SWP_NOZORDER|SWP_NOACTIVATE);return 0;
      }
    }
    TRACKMOUSEEVENT t={sizeof t,TME_LEAVE,h,0};TrackMouseEvent(&t);hover(hit(lp));return 0;}
 case WM_MOUSELEAVE:hover(-1);return 0;
 case WM_MOUSEWHEEL:if(wp&MK_CONTROL)resize(zoom+((short)HIWORD(wp)>0?5:-5),-1);return 0;
 case WM_LBUTTONDOWN:
    pressed=hit(lp);start=(POINT){(short)LOWORD(lp),(short)HIWORD(lp)};ClientToScreen(h,&start);
    orig=(POINT){xpos,ypos};drag=0;SetCapture(h);SendMessageW(tip,TTM_POP,0,0);return 0;
 case WM_CAPTURECHANGED:pressed=-2;drag=0;return 0;
 case WM_LBUTTONUP:{
    int id=pressed,wasDrag=drag;ReleaseCapture();
    if(wasDrag){save();return 0;}
    if(id!=hit(lp))return 0;
    switch(id){
      case 0:pin();break;
      case 1:ShowWindow(h,SW_MINIMIZE);break;
      case 2:PostMessageW(h,WM_CLOSE,0,0);break;
      case 3:case 4:case 5:resize(id==4?100:zoom+(id==3?-10:10),id);break;
      case 6:case 9:review(0);break;
      case 7:details();break;
    }return 0;}
 case WM_RBUTTONUP:menu();return 0;
 case WM_ENDSESSION:if(wp)save();return 0;
 case WM_CLOSE:
   if(InterlockedCompareExchange(&sh->state,1,1)==1){EnumWindows(activate,0);return 0;}
   save();DestroyWindow(h);return 0;
 case WM_DESTROY:
   KillTimer(h,1);KillTimer(h,2);if(hasNote)Shell_NotifyIconW(NIM_DELETE,&note);PostQuitMessage(0);return 0;
#ifdef QA
 case WM_APP+10:{
  FILE *f=_wfopen(L"native.bgra",L"wb");fwrite(out,4,width*height,f);fclose(f);
  f=_wfopen(L"readings.txt",L"w");fprintf(f,"%dx%d DPI%d CPU %.2f GHz %.2f RAM %.1f / %.1f Disk %.1f used %.1f WiFi %.2f %.2f GPU %.2f %.2f Temps %.2f %.2f frame %d",width,height,dpi,values[0],ghz,used,capacity,values[2],cPct,down,up,values[4],values[5],cards[0].temp,cards[1].temp,frameIndex);fclose(f);
  f=_wfopen(L"trend.txt",L"wb");fwrite(sh,1,2048,f);fclose(f);return 1;}
#endif
 }
 return DefWindowProcW(h,msg,wp,lp);
}
int WINAPI wWinMain(HINSTANCE app,HINSTANCE previous,PWSTR command,int show){
 SetProcessDPIAware();inst=app;
 #ifdef QA
 const wchar_t cls[]=L"MokoLiteTest";
 #else
 const wchar_t cls[]=L"MokoLite";
 #endif
 HANDLE single=CreateMutexW(NULL,FALSE,cls);
 if(single&&GetLastError()==ERROR_ALREADY_EXISTS){
    HWND first=FindWindowW(cls,NULL);if(first)PostMessageW(first,WM_APP+1,0,0);return 0;
 }
 GetModuleFileNameW(NULL,dir,len(dir));*wcsrchr(dir,L'\\')=0;
 fmt(config,L"%ls\\position.txt",dir);
 HDC display=GetDC(NULL);dpi=GetDeviceCaps(display,LOGPIXELSX);ReleaseDC(NULL,display);
 RECT r=area((POINT){0,0});xpos=r.right-22-1120*dpi/240;ypos=r.bottom-12-490*dpi/240;
 FILE *f=_wfopen(config,L"r");
 if(f){
   int x,y,z,p,m,d;char mark[20]={0};
   if(fscanf(f,"%d%d%d%d%d%d%*d%19s",&x,&y,&z,&p,&m,&d,mark)>=6){
      xpos=x;ypos=y;zoom=z;pinned=p==1;
      if(!strcmp(mark,"review1")&&m>=65&&m<=95)limit=m;
      if(d>=65&&d<=95)climit=d;
   }
   fclose(f);
 }
 wchar_t key[90];fmt(key,L"Local\\MokozooLite_%lu",GetCurrentProcessId());
 mapping=CreateFileMappingW(INVALID_HANDLE_VALUE,NULL,PAGE_READWRITE,0,sizeof(Shared),key);
 sh=MapViewOfFile(mapping,FILE_MAP_ALL_ACCESS,0,0,sizeof(Shared));if(!sh)return 2;
 INITCOMMONCONTROLSEX ic={sizeof ic,ICC_WIN95_CLASSES};InitCommonControlsEx(&ic);
 icon=LoadIconW(app,MAKEINTRESOURCEW(101));
 WNDCLASSW wc={.lpfnWndProc=proc,.hInstance=inst,.hIcon=icon,.hCursor=LoadCursorW(NULL,IDC_ARROW),.lpszClassName=cls};
 if(!RegisterClassW(&wc)||!openSkin())return 3;
 win=CreateWindowExW(WS_EX_LAYERED|WS_EX_APPWINDOW|(pinned?WS_EX_TOPMOST:0),cls,L"Mokozoo 星夜性能小窗",
   WS_POPUP|WS_MINIMIZEBOX|WS_SYSMENU,xpos,ypos,1,1,NULL,NULL,inst,NULL);
 if(!win)return 4;
 resize(zoom,-1);
 tip=CreateWindowExW(WS_EX_TOPMOST,TOOLTIPS_CLASSW,NULL,WS_POPUP|TTS_ALWAYSTIP|TTS_NOPREFIX,0,0,0,0,win,NULL,inst,NULL);
 ti.cbSize=sizeof ti;ti.uFlags=TTF_IDISHWND|TTF_SUBCLASS;ti.hwnd=win;ti.uId=(UINT_PTR)win;ti.lpszText=help;
 wcscpy(help,L"拖动移动 · 右键设置");SendMessageW(tip,TTM_ADDTOOLW,0,(LPARAM)&ti);
 ShowWindow(win,SW_SHOWNOACTIVATE);
 SetPriorityClass(GetCurrentProcess(),BELOW_NORMAL_PRIORITY_CLASS);
 initMeters();update();paint();SetTimer(win,1,156,NULL);SetTimer(win,2,1000,NULL);
 MSG msg;while(GetMessageW(&msg,NULL,0,0)>0){TranslateMessage(&msg);DispatchMessageW(&msg);}
 closeAdapters();if(pdh)PdhCloseQuery(pdh);
 SelectObject(base,basePrev);SelectObject(canvas,canvasPrev);DeleteDC(canvas);DeleteDC(base);
 DeleteObject(screenBmp);DeleteObject(baseBmp);for(int i=0;i<5;i++)DeleteObject(fonts[i]);
 if(child)CloseHandle(child);
 UnmapViewOfFile(sh);CloseHandle(mapping);CloseHandle(single);
 return 0;
}
