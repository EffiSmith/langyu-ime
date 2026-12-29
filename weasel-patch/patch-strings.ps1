# -----------------------------------------------------------------------------
#  狼语输入法 (LangYu) — 改造版 Weasel 二进制：品牌字符串替换脚本
#  Copyright (C) 2026 EffiSmith — GNU GPL v3
#
#  作用：在目标 PE 文件里按 UTF-16LE 字节模式查找中文品牌串，替换为狼语品牌串。
#        替换后的串长度不超过原串，剩余位置用 0x0000 补齐，因此不会移动任何
#        资源、不改变文件结构，也不需要重新编译。
#  用法：pwsh -File patch-strings.ps1 -Target "C:\path\WeaselServer.exe"
#        可用 -Map 传入自定义替换表（有序，长串在前）
#  说明：这是对上游 Weasel 0.18.0 官方发布二进制所做的改造之一，见 README.md。
# -----------------------------------------------------------------------------
param(
    [Parameter(Mandatory = $true)][string]$Target,
    [System.Collections.Specialized.OrderedDictionary]$Map
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $Target)) { throw "找不到目标文件 $Target" }

if ($null -eq $Map -or $Map.Count -eq 0) {
    $Map = [ordered]@{
        '小狼毫輸入法' = '狼語輸入法'
        '小狼毫输入法' = '狼语输入法'
        '小狼毫設置'   = '狼语设置'
        '小狼毫设置'   = '狼语设置'
        '小狼毫'       = '狼语'
    }
}

$bytes = [IO.File]::ReadAllBytes($Target)
$u16 = [Text.Encoding]::Unicode
$total = 0

foreach ($from in $Map.Keys) {
    $to = [string]$Map[$from]
    if ($to.Length -gt $from.Length) {
        throw "替换串「$to」比原串「$from」长，会撑破资源长度，请改用更短的词"
    }
    $pat = $u16.GetBytes($from)
    $rep = $u16.GetBytes($to)
    $pad = New-Object byte[] ($pat.Length - $rep.Length)

    $hits = 0
    $limit = $bytes.Length - $pat.Length
    for ($i = 0; $i -le $limit; $i++) {
        if ($bytes[$i] -ne $pat[0]) { continue }
        $ok = $true
        for ($k = 1; $k -lt $pat.Length; $k++) {
            if ($bytes[$i + $k] -ne $pat[$k]) { $ok = $false; break }
        }
        if (-not $ok) { continue }
        [Array]::Copy($rep, 0, $bytes, $i, $rep.Length)
        [Array]::Copy($pad, 0, $bytes, $i + $rep.Length, $pad.Length)
        $hits++
        $i += $pat.Length - 1
    }
    if ($hits -gt 0) {
        Write-Host ("  {0} -> {1}  {2} 处" -f $from, $to, $hits)
        $total += $hits
    }
}

if ($total -eq 0) {
    Write-Host ("{0}: 没有匹配的品牌串（可能已经是改造版）" -f (Split-Path -Leaf $Target))
    return
}

[IO.File]::WriteAllBytes($Target, $bytes)
Write-Host ("{0}: 共替换 {1} 处，文件 {2} B" -f (Split-Path -Leaf $Target), $total, (Get-Item -LiteralPath $Target).Length)
