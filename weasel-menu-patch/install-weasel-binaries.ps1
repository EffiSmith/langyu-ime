#requires -Version 5.1
<#
.SYNOPSIS
  把新编译的 WeaselServer.exe / weaselx64.dll / weasel.dll 安全覆盖到安装目录并重新部署。
.DESCRIPTION
  - 先结束旧 WeaselServer.exe（文件锁持有者之一）。
  - 语言栏 DLL（weaselx64.dll / weasel.dll）常被 explorer.exe 等宿主进程加载占用；
    Windows 允许“重命名已加载中的 DLL”，因此采用“先改名腾位、再拷入新文件”的方式绕过占用，
    旧文件在系统重启后或进程释放后可删除。无需强制重启 explorer。
  - 替换完成后启动 WeaselServer.exe 并执行 WeaselDeployer.exe /deploy 触发 Rime 部署。
  - 修改前自动把旧二进制备份到 <InstallDir>\_menu_backup_<时间戳>\，可回滚。
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\install-weasel-binaries.ps1 -SourceDir .\output
.EXAMPLE
  # 只换了 WeaselServer.exe（服务端托盘菜单），不动语言栏 DLL：
  powershell -ExecutionPolicy Bypass -File .\install-weasel-binaries.ps1 -SourceDir .\output -ServerOnly
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory = $true)]
  [string]$SourceDir,

  # 留空则自动从注册表 HKLM\SOFTWARE\Rime\Weasel 的 WeaselRoot 读取
  [string]$InstallDir = "",

  # 只替换 WeaselServer.exe，不替换语言栏 weasel*.dll
  [switch]$ServerOnly
)

$ErrorActionPreference = "Stop"

function Get-WeaselInstallDir {
  $candidates = @(
    'HKLM:\SOFTWARE\Rime\Weasel',
    'HKLM:\SOFTWARE\WOW6432Node\Rime\Weasel'
  )
  foreach ($key in $candidates) {
    if (Test-Path $key) {
      $val = (Get-ItemProperty -Path $key -Name 'WeaselRoot' -ErrorAction SilentlyContinue).WeaselRoot
      if ($val -and (Test-Path $val)) { return $val.TrimEnd('\') }
    }
  }
  throw "无法从注册表 HKLM\SOFTWARE\Rime\Weasel\WeaselRoot 定位安装目录，请用 -InstallDir 手动指定。"
}

function Replace-WithRenameFallback([string]$src, [string]$dst, [string]$stamp, [System.Collections.Generic.List[string]]$renameBackups) {
  if (-not (Test-Path -LiteralPath $dst)) {
    Copy-Item -LiteralPath $src -Destination $dst -Force
    Write-Host "  [新增] $dst"
    return
  }
  try {
    Copy-Item -LiteralPath $src -Destination $dst -Force -ErrorAction Stop
    Write-Host "  [覆盖] $dst"
  } catch {
    # 文件被宿主进程加载占用：先改名把原路径让出来，再拷入新文件
    $oldName = "$dst.locked_$stamp"
    Rename-Item -LiteralPath $dst -NewName (Split-Path $oldName -Leaf) -Force -ErrorAction Stop
    try {
      Copy-Item -LiteralPath $src -Destination $dst -Force -ErrorAction Stop
      $renameBackups.Add($oldName) | Out-Null
      Write-Host "  [改名腾位覆盖] $dst（旧文件被占用，已改名移出原路径；已加载旧 DLL 的进程需重启进程/注销重登后才会加载新版）"
    } catch {
      # 拷入失败则把旧文件改回去，避免留下没有 DLL 的目录
      Rename-Item -LiteralPath $oldName -NewName (Split-Path $dst -Leaf) -Force -ErrorAction SilentlyContinue
      throw
    }
  }
}

$SourceDir = (Resolve-Path -LiteralPath $SourceDir).Path
if ([string]::IsNullOrWhiteSpace($InstallDir)) {
  $InstallDir = Get-WeaselInstallDir
}
$InstallDir = $InstallDir.TrimEnd('\')
if (-not (Test-Path -LiteralPath $InstallDir)) { throw "安装目录不存在：$InstallDir" }

$srcExe = Join-Path $SourceDir 'WeaselServer.exe'
if (-not (Test-Path -LiteralPath $srcExe)) { throw "SourceDir 中找不到 WeaselServer.exe：$srcExe" }

$stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
$backupDir = Join-Path $InstallDir "_menu_backup_$stamp"
New-Item -ItemType Directory -Force -Path $backupDir | Out-Null

$targets = New-Object System.Collections.Generic.List[string]
$targets.Add('WeaselServer.exe')
if (-not $ServerOnly) {
  $targets.Add('weaselx64.dll')
  $targets.Add('weasel.dll')
  # 如果编译了部署器，也可一并覆盖（非必须）
  if (Test-Path -LiteralPath (Join-Path $SourceDir 'WeaselDeployer.exe')) { $targets.Add('WeaselDeployer.exe') }
}

Write-Host "== 1. 备份现有二进制到 $backupDir =="
foreach ($name in $targets) {
  $dst = Join-Path $InstallDir $name
  if (Test-Path -LiteralPath $dst) { Copy-Item -LiteralPath $dst -Destination $backupDir -Force }
}

Write-Host "== 2. 结束旧 WeaselServer.exe 进程 =="
$running = Get-Process -Name 'WeaselServer' -ErrorAction SilentlyContinue
if ($running) {
  $running | Stop-Process -Force
  Start-Sleep -Seconds 2
  if (Get-Process -Name 'WeaselServer' -ErrorAction SilentlyContinue) {
    Write-Warning "WeaselServer.exe 仍在运行，再次强杀..."
    Get-Process -Name 'WeaselServer' -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 1
  }
} else {
  Write-Host "  当前无 WeaselServer.exe 在运行"
}
# 建议先切走或关闭正在输入的窗口；其余宿主进程对 DLL 的占用由改名腾位机制处理

Write-Host "== 3. 覆盖新二进制 =="
$renameBackups = New-Object System.Collections.Generic.List[string]
foreach ($name in $targets) {
  $src = Join-Path $SourceDir $name
  if (-not (Test-Path -LiteralPath $src)) {
    Write-Host "  [跳过] $SourceDir 未提供 $name"
    continue
  }
  $dst = Join-Path $InstallDir $name
  # 注意：若安装目录在 System32（官方 Weasel 默认装在 %ProgramFiles%\Rime\weasel-0.x.y，TSF DLL 才拷到 System32）
  # 请同时检查 System32\weaselx64.dll / SysWOW64\weasel.dll 是否需要同步更新。
  Replace-WithRenameFallback $src $dst $stamp $renameBackups
}

# 若 System32 / SysWOW64 中存在对应的 TSF 注册 DLL，提醒同步替换（语言栏右击菜单在这里）
$sysPaths = @("$env:WINDIR\System32\weaselx64.dll", "$env:WINDIR\SysWOW64\weasel.dll")
foreach ($sysDll in $sysPaths) {
  if (Test-Path -LiteralPath $sysDll) {
    $name = Split-Path $sysDll -Leaf
    $src = Join-Path $SourceDir $name
    if ((Test-Path -LiteralPath $src) -and -not $ServerOnly) {
      Write-Host "  [同步系统目录 TSF DLL] $sysDll"
      Replace-WithRenameFallback $src $sysDll $stamp $renameBackups
    } else {
      Write-Host "  [提示] 检测到 $sysDll，当前语言栏右击可能加载的是它；若菜单未变请把新编译的 $name 一并覆盖到该路径。"
    }
  }
}

Write-Host "== 4. 启动新服务并触发重新部署 =="
$dstExe = Join-Path $InstallDir 'WeaselServer.exe'
$proc = Start-Process -FilePath $dstExe -WorkingDirectory $InstallDir -PassThru
Start-Sleep -Seconds 2
$alive = Get-Process -Id $proc.Id -ErrorAction SilentlyContinue
Write-Host "  WeaselServer.exe 已启动: PID=$($proc.Id), 存活=$([bool]$alive)"

$deployer = Join-Path $InstallDir 'WeaselDeployer.exe'
if (Test-Path -LiteralPath $deployer) {
  Start-Process -FilePath $deployer -ArgumentList '/deploy' -WorkingDirectory $InstallDir -Wait -WindowStyle Hidden
  Write-Host "  已执行 WeaselDeployer.exe /deploy"
} else {
  Write-Host "  未找到 WeaselDeployer.exe，跳过 /deploy（可在新菜单里手动点“重新部署”）"
}

if ($renameBackups.Count -gt 0) {
  Write-Host ""
  Write-Warning "有 $($renameBackups.Count) 个旧 DLL 因被进程占用已改名保留："
  $renameBackups | ForEach-Object { Write-Host "    $_" }
  Write-Host "  已运行中的 explorer / 浏览器等进程内仍映射旧菜单代码，重启这些进程或注销重新登录 Windows 后完全生效。"
  Write-Host "  回滚方式：停止服务后从 $backupDir 把原文件拷回 $InstallDir。"
}
Write-Host "完成。"
