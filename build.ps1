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

# ---------- 输入法本体：真正的 TSF 输入法（进系统输入法列表 + 能打拼音） ----------
$rimeSrc = $env:RIME_SRC
if (-not $rimeSrc) { $rimeSrc = "C:\Program Files\Rime\weasel-0.18.0" }
$imeDir = Join-Path $payload "ime"
if (Test-Path $imeDir) { Remove-Item $imeDir -Recurse -Force }
if (Test-Path $rimeSrc) {
  Write-Host "收集输入法本体…"
  New-Item -ItemType Directory -Path $imeDir -Force | Out-Null
  $imeFiles = @(
    "weaselx64.dll", "weasel.dll", "rime.dll", "WeaselServer.exe", "WinSparkle.dll",
    "WeaselDeployer.exe", "WeaselSetup.exe", "uninstall.exe", "dpi.txt",
    "LICENSE.txt", "README.txt", "WeaselLanguageProfile.ps1"
  )
  foreach ($f in $imeFiles) {
    $src = Join-Path $rimeSrc $f
    if (Test-Path $src) { Copy-Item $src $imeDir -Force }
    else { Write-Host "  缺少 $f" -ForegroundColor Yellow }
  }
  # 改造版 WeaselDeployer 只留了界面、丢了 /deploy 命令行；无声部署仍用原版
  $depOrig = Join-Path $rimeSrc "WeaselDeployer.orig.exe"
  if (Test-Path $depOrig) { Copy-Item $depOrig (Join-Path $imeDir "WeaselDeployer.console.exe") -Force }
  else { Write-Host "  缺少 WeaselDeployer.orig.exe：首次部署会失败" -ForegroundColor Yellow }
  # Rime 方案与词库模板（首次部署从这份初始化到 %APPDATA%\Rime）
  $dataSrc = Join-Path $rimeSrc "data"
  if (Test-Path $dataSrc) { Copy-Item $dataSrc (Join-Path $imeDir "data") -Recurse -Force }
  # 上游 data 只有词典没有 *.schema.yaml，干净机器部署后会一个方案都没有、只能打字母。
  # 这里补上随包的默认方案，并把 default.yaml 的 schema_list 收敛到它。
  $rimeAssets = Join-Path $here "assets\rime"
  if (Test-Path $rimeAssets) {
    Copy-Item (Join-Path $rimeAssets "*") (Join-Path $imeDir "data") -Force
    Write-Host "  已补入默认方案 langyu_pinyin"
  } else { Write-Host "  警告：缺少 assets\rime，装到干净机器上将无法输入中文" -ForegroundColor Yellow }
  # 注册表模板
  $regDst = Join-Path $imeDir "reg"
  New-Item -ItemType Directory -Path $regDst -Force | Out-Null
  Copy-Item (Join-Path $here "assets\reg\*.reg") $regDst -Force
  $sz = (Get-ChildItem $imeDir -Recurse -File | Measure-Object Length -Sum).Sum
  Write-Host ("  输入法本体 " + [math]::Round($sz / 1MB, 1) + " MB")
} else {
  Write-Host "跳过输入法本体：找不到 $rimeSrc（可用 RIME_SRC 指定基线目录，安装包将不含输入法）" -ForegroundColor Yellow
}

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
  $icoArg2 (Join-Path $here "src\LangYu\Setup\Setup.cs") (Join-Path $here "src\LangYu\Setup\ImeSetup.cs")
if ($LASTEXITCODE -ne 0) { exit 1 }

Write-Host ""
Write-Host "完成，产物在：$out" -ForegroundColor Green
Get-ChildItem $out | ForEach-Object { "  " + $_.Name + "  " + $_.Length }
