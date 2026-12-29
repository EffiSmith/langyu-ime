# 狼语输入法 一键构建脚本
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc  = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path $csc)) { Write-Host "找不到 csc.exe，请确认系统已安装 .NET Framework 4.x" -ForegroundColor Red; exit 1 }

$out = Join-Path $here "build\out"
$payload = Join-Path $here "build\payload"
New-Item -ItemType Directory -Path $out -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $payload "runtimes\win-x64\native") -Force | Out-Null

$wv = Join-Path $here "lib\WebView2"
if (-not (Test-Path (Join-Path $wv "Microsoft.Web.WebView2.Core.dll"))) {
  Write-Host ""
  Write-Host "缺少 WebView2 托管 DLL。" -ForegroundColor Red
  Write-Host "请把以下两个文件放进：$wv"
  Write-Host "  Microsoft.Web.WebView2.Core.dll"
  Write-Host "  Microsoft.Web.WebView2.WinForms.dll"
  Write-Host "来源：NuGet 包 Microsoft.Web.WebView2 的 lib\net45 目录，或已安装 WebView2 应用的安装目录。"
  exit 1
}
$core = @(Join-Path $here "src\LangYu\Engine\InputEngine.cs") + `
        (Get-ChildItem (Join-Path $here "src\LangYu\Core") -Filter *.cs | ForEach-Object { $_.FullName })

$ico = Join-Path $here "assets\langyu.ico"
$icoArg = @()
if (Test-Path $ico) { $icoArg = @("/win32icon:$ico"); Copy-Item $ico (Join-Path $out "langyu.ico") -Force }

Write-Host "编译主程序…"
& $csc /nologo /target:winexe /optimize+ /warn:4 /out:"$out\狼语输入法.exe" `
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Security.dll `
  /r:"$wv\Microsoft.Web.WebView2.Core.dll" /r:"$wv\Microsoft.Web.WebView2.WinForms.dll" `
  $icoArg $core
if ($LASTEXITCODE -ne 0) { exit 1 }

$ico2 = Join-Path $here "assets\langyu.ico"
$icoArg2 = @()
if (Test-Path $ico2) { $icoArg2 = @("/win32icon:$ico2") }

Write-Host "准备 payload…"
Copy-Item "$out\狼语输入法.exe" $payload -Force
Copy-Item (Join-Path $here "src\LangYu\UI\workbench.html") $payload -Force
Copy-Item "$wv\Microsoft.Web.WebView2.Core.dll" $payload -Force
Copy-Item "$wv\Microsoft.Web.WebView2.WinForms.dll" $payload -Force
Copy-Item "$wv\WebView2Loader.dll" $payload -Force
Copy-Item "$wv\runtimes\win-x64\native\WebView2Loader.dll" (Join-Path $payload "runtimes\win-x64\native") -Force
Copy-Item (Join-Path $here "LICENSE") $payload -Force
Copy-Item (Join-Path $here "NOTICE.md") $payload -Force
$docSrc = Join-Path $here "安装与使用说明.md"
if (-not (Test-Path $docSrc)) { $docSrc = Join-Path $here "docs\安装与使用说明.md" }
if (Test-Path $docSrc) { Copy-Item $docSrc $payload -Force } else { Write-Host "  提示：未找到 安装与使用说明.md，安装包将不带使用说明" -ForegroundColor Yellow }
Copy-Item $ico2 $payload -Force

Write-Host "打包 payload.zip…"
$zip = Join-Path $here "build\payload.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($payload, $zip)

Write-Host "编译安装程序…"
& $csc /nologo /target:winexe /out:"$out\狼语输入法安装程序.exe" `
  "/resource:$zip,payload.zip" `
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
  /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:Microsoft.CSharp.dll `
  $icoArg2 (Join-Path $here "src\LangYu\Setup\Setup.cs")
if ($LASTEXITCODE -ne 0) { exit 1 }

Write-Host ""
Write-Host "完成，产物在：$out" -ForegroundColor Green
Get-ChildItem $out | ForEach-Object { "  " + $_.Name + "  " + $_.Length }
