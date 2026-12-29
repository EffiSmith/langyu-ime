# 狼语输入法 一键构建脚本
# 产物：build\out\狼语输入法.exe、狼语输入法安装程序.exe、WeaselDeployer.exe（桩）
# 输入法本体由 weasel-patch\build-ime.ps1 组装，改造方法与对应源码见 weasel-patch\README.md
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc  = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path $csc)) { Write-Host "找不到 csc.exe，请确认系统已安装 .NET Framework 4.x" -ForegroundColor Red; exit 1 }

$out = Join-Path $here "build\out"
$payload = Join-Path $here "build\payload"
if (Test-Path -LiteralPath $payload) { Remove-Item -LiteralPath $payload -Recurse -Force }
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
# 出厂候选窗外观：装完由安装器写进 %APPDATA%\Rime\weasel.custom.yaml。
# 不放 ime\ 里 —— 那是输入法本体目录，皮肤属于用户配置，安装时才落位。
Copy-Item (Join-Path $here "assets\skin\weasel.custom.yaml") (Join-Path $payload "langyu-skin.yaml") -Force
$docSrc = Join-Path $here "docs\安装与使用说明.md"
if (-not (Test-Path $docSrc)) { $docSrc = Join-Path $here "安装与使用说明.md" }
if (Test-Path $docSrc) { Copy-Item $docSrc $payload -Force } else { Write-Host "  提示：未找到 安装与使用说明.md，安装包将不带使用说明" -ForegroundColor Yellow }
if (Test-Path $ico) { Copy-Item $ico $payload -Force }

# ---------- 输入法本体：真正的 TSF 输入法（进系统输入法列表 + 能打拼音） ----------
# 组装逻辑（取原始件 → 品牌化 → 桩程序 → 词库方案 → 注册表模板）都在 weasel-patch\build-ime.ps1
# 基线默认用仓库自带的 weasel-patch\pristine\（上游 0.18.0 原样件全集 + 词库），
# 这样本机、干净机、评审者解压源码包后走的都是同一条构建路径。
$baseline = $env:RIME_BASELINE
if (-not $baseline) { $baseline = Join-Path $here "weasel-patch\pristine" }
if (-not (Test-Path -LiteralPath $baseline)) {
  Write-Host "找不到构建基线：$baseline" -ForegroundColor Red
  Write-Host "源码包应自带 weasel-patch\pristine\；若被删，请从 Weasel 0.18.0 官方安装包补齐（清单见 weasel-patch\README.md）。"
  exit 1
}
$imeDir = Join-Path $payload "ime"
Write-Host "收集输入法本体（基线：$baseline）…"
$bp = @{
  RepoRoot    = $here
  BaselineDir = $baseline
  OutDir      = $imeDir
  StubExe     = (Join-Path $out "WeaselDeployer.exe")
}
# 默认每次都从 pristine 重新打补丁：产物不依赖构建机上残留的改造版，才有可复现性。
# 只有显式设 LANGYU_NOREPATCH=1 才沿用基线里已改造的二进制（给特殊场合留的口子）。
if ($env:LANGYU_NOREPATCH -eq "1") { $bp.NoRepatch = $true }
& (Join-Path $here "weasel-patch\build-ime.ps1") @bp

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
