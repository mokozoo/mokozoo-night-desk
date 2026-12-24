param([int]$appPid,[int]$n=15)
Add-Type -TypeDefinition @"
using System;using System.Runtime.InteropServices;
public static class MemoryCheck{
 [DllImport("psapi.dll")]static extern bool QueryWorkingSet(IntPtr h,[Out]IntPtr[] buf,int bytes);
 public static long PrivateWS(IntPtr h){
  var data=new IntPtr[150000];
  if(!QueryWorkingSet(h,data,data.Length*IntPtr.Size))return -1;
  long k=0;for(int i=1;i<=data[0].ToInt64();i++)if((data[i].ToInt64()&0x100)==0)k++;return k*Environment.SystemPageSize;
 }
 [DllImport("user32.dll")]public static extern int GetGuiResources(IntPtr h,int kind);
}
"@
$p=Get-Process -Id $appPid
$t=[Diagnostics.Stopwatch]::StartNew()
$c=$p.TotalProcessorTime.TotalMilliseconds
$m=for($j=0;$j -lt $n;$j++){
 $p.Refresh()
 [pscustomobject]@{PrivateWS_MB=[math]::Round([MemoryCheck]::PrivateWS($p.Handle)/1MB,2);WS_MB=[math]::Round($p.WorkingSet64/1MB,2);Private_MB=[math]::Round($p.PrivateMemorySize64/1MB,2);CPU_ms=[math]::Round(($p.TotalProcessorTime.TotalMilliseconds-$c),1);Handles=$p.HandleCount;GDI=[MemoryCheck]::GetGuiResources($p.Handle,0)}
 if($j -lt $n-1){Start-Sleep -Milliseconds 1000}
}
$cpu=($p.TotalProcessorTime.TotalMilliseconds-$c)*100/($t.Elapsed.TotalMilliseconds*[Environment]::ProcessorCount)
$m | Select-Object -First 1 | Format-List
$m | Select-Object -Last 1 | Format-List
"Average CPU $([math]::Round($cpu,3))% / samples $n"
foreach($key in 'PrivateWS_MB','WS_MB','Private_MB'){"$key $(($m|Measure-Object $key -Average).Average)"}