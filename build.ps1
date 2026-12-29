# 狼语输入法 一键构建脚本
# 产物：build\out\狼语输入法.exe、狼语输入法安装程序.exe、WeaselDeployer.exe（桩）
# 输入法本体由 weasel-patch\build-ime.ps1 组装，改造方法与对应源码见 weasel-patch\README.md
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

$icoArg2 = @()
if (Test-Path $ico) { $icoArg2 = @("/win32icon:$ico") }

# 部署器入口桩：自己写的，源码在 src\LangYu\Tools\WeaselDeployerStub.cs
Write-Host "编译部署器桩程序…"
& $csc /nologo /target:winexe /optimize+ /out:"$out\WeaselDeployer.exe" `
  /r:System.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll `
  $icoArg2 (Join-Path $here "src\LangYu\Tools\WeaselDeployerStub.cs")
if ($LASTEXITCODE -ne 0) { exit 1 }

Write-Host "准备 payload…"
Copy-Item "$out\狼语输入法.exe" $payload -Force
Copy-Item (Join-Path $here "src\LangYu\UI\workbench.html") $payload -Force
Copy-Item "$wv\Microsoft.Web.WebView2.Core.dll" $payload -Force
Copy-Item "$wv\Microsoft.Web.WebView2.WinForms.dll" $payload -Force
Copy-Item "$wv\WebView2Loader.dll" $payload -Force
Copy-Item "$wv\runtimes\win-x64\native\WebView2Loader.dll" (Join-Path $payload "runtimes\win-x64\native") -Force
Copy-Item (Join-Path $here "LICENSE") $payload -Force
Copy-Item (Join-Path $here "NOTICE.md") $payload -Force
Copy-Item (Join-Path $here "weasel-patch\README.md") (Join-Path $payload "NOTICE-weasel-patch.md") -Force
$docSrc = Join-Path $here "docs\安装与使用说明.md"
if (-not (Test-Path $docSrc)) { $docSrc = Join-Path $here "安装与使用说明.md" }
if (Test-Path $docSrc) { Copy-Item $docSrc $payload -Force } else { Write-Host "  提示：未找到 安装与使用说明.md，安装包将不带使用说明" -ForegroundColor Yellow }
if (Test-Path $ico) { Copy-Item $ico $payload -Force }

# ---------- 输入法本体：真正的 TSF 输入法（进系统输入法列表 + 能打拼音） ----------
# 组装逻辑（取原始件 → 品牌化 → 桩程序 → 词库方案 → 注册表模板）都在 weasel-patch\build-ime.ps1
$baseline = $env:RIME_BASELINE
if (-not $baseline) { $baseline = "C:\Program Files\Rime\weasel-0.18.0" }
$imeDir = Join-Path $payload "ime"
if (Test-Path $baseline) {
  Write-Host "收集输入法本体…"
  $bp = @{
    RepoRoot    = $here
    BaselineDir = $baseline
    OutDir      = $imeDir
    StubExe     = (Join-Path $out "WeaselDeployer.exe")
  }
  # 本机构建时基线目录里的二进制已经是改造版，直接沿用，保证打的包和上一版一致；
  # 给外部重建留口子：设 RIME_BASELINE 指向纯净上游安装目录就会重新打补丁。
  if (-not $env:RIME_BASELINE) { $bp.NoRepatch = $true }
  & (Join-Path $here "weasel-patch\build-ime.ps1") @bp
} else {
  Write-Host "跳过输入法本体：找不到 $baseline（可用 RIME_BASELINE 指定基线目录，安装包将不含输入法）" -ForegroundColor Yellow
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
