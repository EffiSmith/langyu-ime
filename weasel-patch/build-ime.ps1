# -----------------------------------------------------------------------------
#  狼语输入法 (LangYu) — 组装安装包里的输入法本体目录 ime\
#  Copyright (C) 2026 EffiSmith — GNU GPL v3
#
#  输入法本体 = 上游 Weasel 0.18.0 的二进制组件 + 本项目的品牌化改造 + 本项目新增的
#  默认输入方案。本脚本把这三部分拼成一个可以直接塞进安装包的 ime\ 目录。
#
#  用法（两种都行）：
#    · 由仓库根目录的 build.ps1 自动调用
#    · 手工重建：
#        pwsh -File weasel-patch\build-ime.ps1 `
#             -RepoRoot . `
#             -BaselineDir "C:\Program Files\Rime\weasel-0.18.0" `
#             -OutDir ".\build\payload\ime"
#
#  -BaselineDir 可以是：
#    · 本仓库 weasel-patch\pristine\  —— 推荐，源码包里带齐了上游 0.18.0 的全部原样件
#      （二进制 + rime.dll + WinSparkle.dll + 脚本 + 整套 data 词库），干净机器上直接能跑
#    · 官方 Weasel 0.18.0 安装后的目录（小狼毫装在 C:\Program Files\Rime\weasel-0.18.0）
#  如果 BaselineDir 里存在 *.orig.* / *.bak-brand 这类备份文件，脚本优先用它们当原始件，
#  这样在同一台机器上重复执行不会把改造叠加两次。
#  任何一个上游原样件缺失都会直接报错中止，不会打出一个装上去不能用的包。
# -----------------------------------------------------------------------------
param(
    [string]$RepoRoot = (Split-Path -Parent $PSScriptRoot),
    [Parameter(Mandatory = $true)][string]$BaselineDir,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string]$DataDir,
    [string]$StubExe,
    [string]$IconPath,
    # 基线目录里的二进制已经是改造版（本机 main 分支的日常构建就是这种情况）：
    # 直接沿用，不再重打补丁，保证打出来的包和上一版逐字节一致。
    [switch]$NoRepatch
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $BaselineDir)) { throw "找不到上游目录 $BaselineDir" }
if (-not $IconPath) { $IconPath = Join-Path $RepoRoot 'assets\langyu.ico' }
if (-not (Test-Path -LiteralPath $IconPath)) { throw "找不到图标 $IconPath" }

if (Test-Path -LiteralPath $OutDir) { Remove-Item -LiteralPath $OutDir -Recurse -Force }
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null

# ---------- 1. 取原始二进制（优先用未改造的备份） ----------
function Get-Original([string]$dir, [string]$name) {
    $stem = [IO.Path]::GetFileNameWithoutExtension($name)
    $ext = [IO.Path]::GetExtension($name)
    $cands = @()
    if (-not $NoRepatch) {
        # 重打补丁时优先取未改造的备份，避免在已改造的文件上二次叠加
        $cands += (Join-Path $dir ($stem + '.orig' + $ext))
        $cands += (Join-Path $dir ($stem + $ext + '.bak-brand'))
    }
    $cands += (Join-Path $dir $name)
    foreach ($c in $cands) { if (Test-Path -LiteralPath $c) { return $c } }
    return $null
}

# 会上品牌的三个文件：两个 TSF DLL + 服务进程（托盘图标在这里）
$brandTargets = @('weaselx64.dll', 'weasel.dll', 'WeaselServer.exe')
# 原样带走的文件。一个都不能少：rime.dll 是输入法引擎本体，缺了装上去只能打字母
$plainFiles = @('rime.dll', 'WinSparkle.dll', 'dpi.txt', 'README.txt',
                'start_service.bat', 'stop_service.bat', 'WeaselLanguageProfile.ps1')

foreach ($f in $brandTargets) {
    $src = Get-Original $BaselineDir $f
    if (-not $src) { throw "上游目录缺少 $f" }
    Copy-Item -LiteralPath $src -Destination (Join-Path $OutDir $f) -Force
    Write-Host ("  取原始件 {0}  <-  {1}" -f $f, (Split-Path -Leaf $src))
}

# 原样件缺失一律中止：静默跳过会打出一个装上去不能用的包（v1.5.3 就吃过这个亏）
$missing = @()
foreach ($f in $plainFiles) {
    $src = Get-Original $BaselineDir $f
    if ($src) { Copy-Item -LiteralPath $src -Destination (Join-Path $OutDir $f) -Force }
    else { $missing += $f }
}
if ($missing.Count -gt 0) {
    throw ("基线目录缺少上游原样件：" + ($missing -join '、') + "。`n" +
           "  这些文件由 weasel-patch\pristine\ 提供，完整清单见 weasel-patch\README.md。`n" +
           "  rime.dll 是输入法引擎本体，缺了装上去打不出中文；data 词库缺了只剩字母。")
}

# 真正的部署器：必须取上游原版（构建机上 WeaselDeployer.exe 已经被桩替换掉了，
# 所以这里永远优先找 .orig.exe），改名成 console 版，只用它的 /deploy 命令行
$depSrc = $null
foreach ($c in @(
    (Join-Path $BaselineDir 'WeaselDeployer.orig.exe'),
    (Join-Path $PSScriptRoot 'pristine\WeaselDeployer.exe'),
    (Join-Path $BaselineDir 'WeaselDeployer.exe')
)) {
    if (Test-Path -LiteralPath $c) { $depSrc = $c; break }
}
if ($depSrc) {
    Copy-Item -LiteralPath $depSrc -Destination (Join-Path $OutDir 'WeaselDeployer.console.exe') -Force
} else {
    throw "缺少 WeaselDeployer.exe：首次部署会失败。请把它放进 weasel-patch\pristine\。"
}

# ---------- 2. 品牌化改造：字符串 + 图标 ----------
if ($NoRepatch) {
    Write-Host "  沿用基线目录里已改造好的二进制（-NoRepatch）"
} else {
    foreach ($f in $brandTargets) {
        & (Join-Path $PSScriptRoot 'patch-strings.ps1') -Target (Join-Path $OutDir $f)
    }
    foreach ($f in $brandTargets) {
        & (Join-Path $PSScriptRoot 'patch-icons.ps1') -Target (Join-Path $OutDir $f) -IconPath $IconPath -GroupId 100 -BaseIconId 20000
    }
    foreach ($f in $brandTargets) {
        & (Join-Path $PSScriptRoot 'patch-menu.ps1') -Target (Join-Path $OutDir $f)
    }
}

# ---------- 3. 双击部署器的入口：本项目自己的桩（由 build.ps1 编译） ----------
if ($StubExe -and (Test-Path -LiteralPath $StubExe)) {
    Copy-Item -LiteralPath $StubExe -Destination (Join-Path $OutDir 'WeaselDeployer.exe') -Force
} else {
    # 没有桩就把 console 版复制一份当入口，功能上等价（会弹上游风格的部署界面）
    if ($depSrc) { Copy-Item -LiteralPath $depSrc -Destination (Join-Path $OutDir 'WeaselDeployer.exe') -Force }
    Write-Host "  未提供桩程序，WeaselDeployer.exe 使用原版部署器" -ForegroundColor Yellow
}

# ---------- 4. 方案与词库 ----------
if (-not $DataDir) {
    if (Test-Path (Join-Path $BaselineDir 'data')) { $DataDir = Join-Path $BaselineDir 'data' }
    elseif (Test-Path (Join-Path $RepoRoot 'weasel-patch\pristine\data')) { $DataDir = Join-Path $RepoRoot 'weasel-patch\pristine\data' }
}
if ($DataDir -and (Test-Path -LiteralPath $DataDir)) {
    Copy-Item -LiteralPath $DataDir -Destination (Join-Path $OutDir 'data') -Recurse -Force
    # 上游 data 只有词典、没有 *.schema.yaml，干净机器部署后会一个方案都没有。
    # 这里补上本项目自带的默认方案，并把 default.yaml 的 schema_list 收敛到它。
    $rimeAssets = Join-Path $RepoRoot 'assets\rime'
    if (-not (Test-Path $rimeAssets)) { throw "缺少 assets\rime（默认方案 langyu_pinyin），装到干净机器上将无法输入中文" }
    # 必须 -Recurse：assets\rime\cn_dicts\ 里是随包的通用词库（约 27 MB），
    # 只拷一层文件的话词库进不去，装完打出来的词就只剩内置那几千条。
    Get-ChildItem -LiteralPath $rimeAssets | Copy-Item -Destination (Join-Path $OutDir 'data') -Recurse -Force
    Write-Host "  已补入默认方案 langyu_pinyin 与随包词库"
} else {
    throw ("找不到 data 词库目录（基线 $BaselineDir 与 weasel-patch\pristine\data 都没有）。`n" +
           "  data 是 Rime 的输入方案与词库（约 14 MB），请从 Weasel 0.18.0 官方安装包整个复制到 weasel-patch\pristine\data\。")
}

# ---------- 5. 注册表模板 ----------
$regDst = Join-Path $OutDir 'reg'
New-Item -ItemType Directory -Path $regDst -Force | Out-Null
Copy-Item (Join-Path $RepoRoot 'assets\reg\*.reg') $regDst -Force

# ---------- 6. 自检：打完的目录必须能独立跑起来 ----------
$imeFiles = Get-ChildItem $OutDir -File
$sz = (Get-ChildItem $OutDir -Recurse -File | Measure-Object Length -Sum).Sum
$dataFiles = @(Get-ChildItem (Join-Path $OutDir 'data') -Recurse -File -ErrorAction SilentlyContinue)
Write-Host ("  ime 目录 " + $imeFiles.Count + " 个文件 / " + $dataFiles.Count + " 个词库文件 / " + [math]::Round($sz / 1MB, 1) + " MB")

$must = @('weaselx64.dll', 'weasel.dll', 'WeaselServer.exe', 'WeaselDeployer.exe',
          'WeaselDeployer.console.exe', 'rime.dll', 'WeaselLanguageProfile.ps1',
          'data\default.yaml', 'data\essay.txt', 'data\langyu_pinyin.schema.yaml',
          'data\langyu.dict.yaml', 'data\cn_dicts\base.dict.yaml',
          'data\cn_dicts\ext.dict.yaml', 'data\cn_dicts\8105.dict.yaml')
$lack = @()
foreach ($m in $must) { if (-not (Test-Path -LiteralPath (Join-Path $OutDir $m))) { $lack += $m } }
if ($lack.Count -gt 0) { throw ("输入法本体缺件：" + ($lack -join '、')) }
Write-Host "  自检通过：引擎、词库、方案、部署器、注册脚本齐全" -ForegroundColor Green
