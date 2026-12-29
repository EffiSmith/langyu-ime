# -----------------------------------------------------------------------------
#  狼语输入法 (LangYu) — 改造版 Weasel 二进制：右键菜单与上游链接清理脚本
#  Copyright (C) 2026 EffiSmith — GNU GPL v3
#
#  作用：上游三张程序（WeaselServer.exe、weaselx64.dll、weasel.dll）都带同一张右键菜单
#        （根弹窗名 WeaselTray），里面有「帮助文档 / 参加讨论 / 检查新版本」等入口，
#        分别打开 https://rime.im/docs/、https://rime.im/discuss/ 和上游 appcast。
#        display_tray_icon: false 只能藏服务托盘图标，管不到语言栏图标右击这张表。
#        本脚本：
#          1) 用 BeginUpdateResource/UpdateResource 把这张右键菜单重写成只含一项
#             「重新部署 (&R)」（保留原命令 ID 40002，不新增代码路径）；
#          2) 原地覆盖二进制里写死的 rime.im 与 rime.github.io 链接为等长补零的 about:blank，
#             字符串长度不变、不移动任何偏移。
#  用法：pwsh -File patch-menu.ps1 -Target "C:\path\weaselx64.dll"
#  说明：这是对上游 Weasel 0.18.0 官方发布二进制所做的改造之一，见 README.md。
# -----------------------------------------------------------------------------
param(
    [Parameter(Mandatory = $true)][string]$Target
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $Target)) { throw "找不到目标文件 $Target" }

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class LangYuMenuPatcher
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public delegate bool EnumResProc(IntPtr mod, IntPtr type, IntPtr name, IntPtr l);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public delegate bool EnumLangProc(IntPtr mod, IntPtr type, IntPtr name, ushort lang, IntPtr l);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr LoadLibraryEx(string f, IntPtr h, uint flags);
    [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr m);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool EnumResourceNames(IntPtr mod, IntPtr type, EnumResProc cb, IntPtr l);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool EnumResourceLanguages(IntPtr mod, IntPtr type, IntPtr name, EnumLangProc cb, IntPtr l);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindResource(IntPtr mod, IntPtr name, IntPtr type);
    [DllImport("kernel32.dll")] static extern IntPtr LoadResource(IntPtr mod, IntPtr r);
    [DllImport("kernel32.dll")] static extern IntPtr LockResource(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint SizeofResource(IntPtr mod, IntPtr r);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr BeginUpdateResource(string file, bool deleteExisting);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool UpdateResource(IntPtr h, IntPtr type, IntPtr name, ushort lang, IntPtr data, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool EndUpdateResource(IntPtr h, bool discard);

    static ushort U16(byte[] b, int p) { return BitConverter.ToUInt16(b, p); }

    // 解析一个经典 MENU 资源，返回根弹窗头部长度与是否包含指定命令 ID
    static bool TryMatchWeaselMenu(byte[] b, out int rootHeaderLen)
    {
        rootHeaderLen = 0;
        if (b == null || b.Length < 16) return false;
        if (U16(b, 0) != 0) return false; // 仅处理 version=0 的标准菜单
        int pos = 4;
        ushort rootFlags = U16(b, pos);
        if ((rootFlags & 0x0010) == 0) return false; // 根必须是 popup
        int p = pos + 4;
        while (p + 1 < b.Length && !(b[p] == 0 && b[p + 1] == 0)) p += 2;
        if (p + 1 >= b.Length) return false;
        p += 2; // 经典 MENU 模板项按 2 字节对齐，串长为偶数字节，p 已对齐
        rootHeaderLen = p;

        bool hasHelp = false, hasRedeploy = false;
        // 扫描根弹窗子项（直到 flags & MF_END(0x0080)）
        int q = p;
        int guard = 0;
        while (q + 4 <= b.Length && guard++ < 64)
        {
            ushort flags = U16(b, q);
            ushort id = U16(b, q + 2);
            q += 4;
            int st = q;
            while (q + 1 < b.Length && !(b[q] == 0 && b[q + 1] == 0)) q += 2;
            if (q + 1 >= b.Length) break;
            string text = Encoding.Unicode.GetString(b, st, q - st);
            q += 2;
            if (id == 0x9C49 || text.Contains("帮助文档") || text.Contains("Help")) hasHelp = true;
            if (id == 0x9C42) hasRedeploy = true;
            if ((flags & 0x0080) != 0) break; // MF_END：子菜单结束
        }
        return hasHelp && hasRedeploy;
    }

    static byte[] BuildMinimalMenu(byte[] orig, int rootHeaderLen)
    {
        // 子项：flags = 0x0080 (MF_END，子菜单最后一项), id = 0x9C42 (40002, 重新部署)
        string label = "重新部署 (&R)";
        byte[] labelBytes = Encoding.Unicode.GetBytes(label + "\0");
        int itemRaw = 4 + labelBytes.Length;
        int itemAligned = (itemRaw + 1) & ~1; // 偶数字节对齐
        byte[] result = new byte[rootHeaderLen + itemAligned];
        Buffer.BlockCopy(orig, 0, result, 0, rootHeaderLen);
        BitConverter.GetBytes((ushort)0x0080).CopyTo(result, rootHeaderLen);
        BitConverter.GetBytes((ushort)0x9C42).CopyTo(result, rootHeaderLen + 2);
        Buffer.BlockCopy(labelBytes, 0, result, rootHeaderLen + 4, labelBytes.Length);
        return result;
    }

    public static string Apply(string path)
    {
        var targets = new List<KeyValuePair<IntPtr, ushort>>(); // (name ptr, lang)
        IntPtr mod = LoadLibraryEx(path, IntPtr.Zero, 2); // LOAD_LIBRARY_AS_DATAFILE
        if (mod == IntPtr.Zero) throw new Exception("LoadLibraryEx 失败");

        IntPtr menuType = (IntPtr)4; // RT_MENU
        var names = new List<IntPtr>();
        EnumResProc nameCb = delegate(IntPtr m, IntPtr t, IntPtr name, IntPtr l) { names.Add(name); return true; };
        EnumResourceNames(mod, menuType, nameCb, IntPtr.Zero);

        foreach (IntPtr name in names)
        {
            IntPtr r = FindResource(mod, name, menuType);
            if (r == IntPtr.Zero) continue;
            uint sz = SizeofResource(mod, r);
            IntPtr mem = LockResource(LoadResource(mod, r));
            byte[] b = new byte[sz];
            Marshal.Copy(mem, b, 0, b.Length);
            int hdrLen;
            if (!TryMatchWeaselMenu(b, out hdrLen)) continue;

            var langs = new List<ushort>();
            EnumLangProc langCb = delegate(IntPtr m, IntPtr t, IntPtr nm, ushort lang, IntPtr l) { langs.Add(lang); return true; };
            EnumResourceLanguages(mod, menuType, name, langCb, IntPtr.Zero);
            foreach (ushort lang in langs) targets.Add(new KeyValuePair<IntPtr, ushort>(name, lang));
        }
        FreeLibrary(mod);

        if (targets.Count == 0) return "未找到上游右键菜单（可能已处理过）";

        byte[] sample = new byte[] { 0 };
        // 用每个目标自己的原根头重建（不同资源根名可能一致，这里统一从文件里重新取一遍对应的根头）
        // 简单可靠：直接用同一份根头（所有匹配资源的根头字节相同：version=0, MF_POPUP, id=87, 'WeaselTray'）
        byte[] rootSample = null;
        IntPtr mod2 = LoadLibraryEx(path, IntPtr.Zero, 2);
        IntPtr sampleRes = FindResource(mod2, targets[0].Key, menuType);
        uint sz2 = SizeofResource(mod2, sampleRes);
        byte[] sb = new byte[sz2];
        Marshal.Copy(LockResource(LoadResource(mod2, sampleRes)), sb, 0, sb.Length);
        int sl;
        TryMatchWeaselMenu(sb, out sl);
        rootSample = new byte[sl];
        Buffer.BlockCopy(sb, 0, rootSample, 0, sl);
        FreeLibrary(mod2);
        byte[] newMenu = BuildMinimalMenu(rootSample, rootSample.Length);

        IntPtr hUpd = BeginUpdateResource(path, false);
        if (hUpd == IntPtr.Zero) throw new Exception("BeginUpdateResource 失败");
        int okCount = 0;
        foreach (var kv in targets)
        {
            IntPtr ptr = Marshal.AllocHGlobal(newMenu.Length);
            Marshal.Copy(newMenu, 0, ptr, newMenu.Length);
            bool ok = UpdateResource(hUpd, menuType, kv.Key, kv.Value, ptr, (uint)newMenu.Length);
            Marshal.FreeHGlobal(ptr);
            if (!ok) { EndUpdateResource(hUpd, true); throw new Exception("UpdateResource 失败，已回滚"); }
            okCount++;
        }
        if (!EndUpdateResource(hUpd, false)) throw new Exception("EndUpdateResource 写入失败");

        return "已重写 " + okCount + " 个语言版本的右键菜单（只留：重新部署）";
    }
}
'@

# 1) 先改菜单资源（UpdateResource 会重建 .rsrc，可能移动 .rdata 偏移，必须放在原地改字符串之前）
$msg = [LangYuMenuPatcher]::Apply((Resolve-Path -LiteralPath $Target).Path)
Write-Host ("  {0}: {1}" -f (Split-Path -Leaf $Target), $msg)

# 2) 再原地覆盖写死的上游 URL（等长补零，不改任何偏移）
$urls = @(
    'http://rime.github.io/release/weasel/appcast.xml',
    'http://rime.github.io/testing/weasel/appcast.xml',
    'https://rime.im/discuss/',
    'https://rime.im/docs/',
    'https://rime.im/'
)
$replacement = 'about:blank'
$bytes = [IO.File]::ReadAllBytes($Target)
$totalHits = 0
foreach ($u in $urls) {
    foreach ($enc in @([Text.Encoding]::Unicode, [Text.Encoding]::ASCII)) {
        $pat = $enc.GetBytes($u)
        $rep = $enc.GetBytes($replacement)
        if ($rep.Length -gt $pat.Length) { continue }
        $pad = New-Object byte[] ($pat.Length - $rep.Length)
        for ($i = 0; $i -le $bytes.Length - $pat.Length; $i++) {
            if ($bytes[$i] -ne $pat[0]) { continue }
            $ok = $true
            for ($k = 1; $k -lt $pat.Length; $k++) { if ($bytes[$i + $k] -ne $pat[$k]) { $ok = $false; break } }
            if (-not $ok) { continue }
            [Array]::Copy($rep, 0, $bytes, $i, $rep.Length)
            [Array]::Copy($pad, 0, $bytes, $i + $rep.Length, $pad.Length)
            $totalHits++
            $i += $pat.Length - 1
        }
    }
}
if ($totalHits -gt 0) { [IO.File]::WriteAllBytes($Target, $bytes) }
Write-Host ("  {0}: 清理上游 URL {1} 处，当前文件 {2} B" -f (Split-Path -Leaf $Target), $totalHits, $bytes.Length)
