param([switch]$Repack)
$ErrorActionPreference='Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
# Zig 0.13.0 x86_64-windows and the installed .NET Framework compiler.
$zig=if(Test-Path .\ziglang\zig.exe){"$PWD\ziglang\zig.exe"}else{(Get-Command zig.exe).Source}
if ($Repack -or !(Test-Path moon.dat)) {
$ErrorActionPreference='Stop'
$src=[IO.File]::OpenRead("$PWD\night.bin")
$dest=[IO.File]::Create("$PWD\pets.frames")
$reader=[IO.Compression.DeflateStream]::new($src,[IO.Compression.CompressionMode]::Decompress)
try{$reader.CopyTo($dest)}finally{$reader.Dispose();$dest.Dispose();$src.Dispose()}
$art=Get-Content -Raw -Encoding UTF8 Art.cs
$art=$art.Replace('Label(g,scale+"%",795,263,21,0xfffaff,64);','')
$art=$art.Remove($art.IndexOf('    if(busy||feedback'),$art.IndexOf('    using(var p=Round(704')-$art.IndexOf('    if(busy||feedback'))
$art=$art.Remove($art.IndexOf('       if(i==3){'),$art.IndexOf('       Spark(g,i,x);')-$art.IndexOf('       if(i==3){'))
[IO.File]::WriteAllText("$PWD\SkinBake.cs",$art,[Text.Encoding]::UTF8)
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /platform:x64 /optimize+ /r:System.Drawing.dll /unsafe /resource:Reference.png,ui /resource:pets.frames,toys /out:Pack.exe Pack.cs SkinBake.cs Meters.cs
if($LASTEXITCODE -ne 0){throw 'Packing failed'}
.\Pack.exe
if($LASTEXITCODE -ne 0){throw 'Animation conversion failed'}
Get-Item moon.dat | Format-List Length
}
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /platform:x64 /optimize+ /r:System.Drawing.dll /r:System.Windows.Forms.dll /target:winexe /win32icon:Night.ico /out:LiteReview.exe LiteReview.cs ReviewWindow.cs Meters.cs Cleanup.cs
if($LASTEXITCODE -ne 0){throw 'Review build failed'}
& $zig rc /fo lite.res lite.rc
if($LASTEXITCODE -ne 0){throw 'Resource compile failed'}
& $zig cc -Os -municode '-Wl,--subsystem,windows' -s -o MokozooNightDesk.exe Lite.c lite.res -luser32 -lgdi32 -lpdh -lcomctl32 -liphlpapi -lshell32 -ladvapi32 -lpsapi
if($LASTEXITCODE -ne 0){throw 'Host build failed'}
} finally {Pop-Location}
