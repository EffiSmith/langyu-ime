# -----------------------------------------------------------------------------
#  狼语输入法 (LangYu) — 改造版 Weasel 二进制：右键菜单重写与上游链接清理脚本
#  Copyright (C) 2026 EffiSmith — GNU GPL v3
#
#  作用：上游三张程序（WeaselServer.exe、weaselx64.dll、weasel.dll）都带右键菜单，
#        里面有「用户词典管理 / 用户资料同步 / 帮助文档 / 参加讨论 / 检查新版本」等入口，
#        分别打开 https://rime.im/docs/、https://rime.im/discuss/ 和上游 appcast。
#        display_tray_icon: false 只能藏服务托盘图标，管不到语言栏图标右击这张表。
#        本脚本做两件事：
#          1) 用 BeginUpdateResource/UpdateResource 把菜单整体重写为狼语菜单：
#             删除上述 5 项（ID 40010 / 40012 / 40009 / 40004 / 40003），
#             保留并品牌化为 6 项：
#               狼语设置 (&S) 40008 / 词库数据目录 (&C) 40007 / 程序安装目录 (&P) 40006
#               / 运行日志目录 (&L) 40016 / 重新部署 (&R) 40002 / 退出狼语 (&Q) 40001
#             TSF 语言栏版额外保留「重启输入服务 (&E)」40015。
#             菜单结构与本目录上级 weasel-menu-patch\（C++ 源码级补丁）逐项一致：
#             服务端 8 行（6 项 + 2 分隔线），TSF 10 行（7 项 + 3 分隔线）。
#          2) 原地覆盖二进制里写死的 rime.im / rime.github.io 链接为等长补零的
#             about:blank，字符串长度不变、不移动任何偏移。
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

    // 命令 ID（与 resource.h 一致）
    const int ID_QUIT = 40001;
    const int ID_DEPLOY = 40002;
    const int ID_INSTALLDIR = 40006;
    const int ID_USERCONFIG = 40007;
    const int ID_SETTINGS = 40008;
    const int ID_RERUN = 40015;
    const int ID_LOGDIR = 40016;
    const int SEP = -1;

    // 解析一个经典 MENU 资源，返回根弹窗头部长度与是否确实是狼语/上游主菜单
    static bool TryMatchWeaselMenu(byte[] b, out int rootHeaderLen)
    {
        rootHeaderLen = 0;
        if (b == null || b.Length < 16) return false;
        if (U16(b, 0) != 0) return false; // 仅处理 version=0 的标准菜单
        int pos = 4;
        ushort rootFlags = U16(b, pos);
        if ((rootFlags & 0x0010) == 0) return false; // 根必须是 popup
        int p = pos + 2;                 // 名称从偏移 6 开始（version+hdr+flags 之后）
        while (p + 1 < b.Length && !(b[p] == 0 && b[p + 1] == 0)) p += 2;
        if (p + 1 >= b.Length) return false;
        p += 2; // 经典 MENU 模板项按 WORD(2 字节) 对齐
        rootHeaderLen = p;

        bool hasMain = false;
        int q = p;
        int guard = 0;
        while (q + 4 <= b.Length && guard++ < 64)
        {
            ushort flags = U16(b, q);
            ushort id = U16(b, q + 2);
            q += 4;
            while (q + 1 < b.Length && !(b[q] == 0 && b[q + 1] == 0)) q += 2;
            if (q + 1 >= b.Length) break;
            q += 2;
            if (id == ID_DEPLOY || id == ID_SETTINGS || id == ID_QUIT) hasMain = true;
            if ((flags & 0x0080) != 0) break; // MF_END：子菜单结束
        }
        return hasMain;
    }

    // 按语言变体给出 6/7 项狼语菜单文案；lang 小节编号与 .rc 的资源块语言一致
    // variant: 0=简体, 1=繁体, 2=英文
    static List<KeyValuePair<int, string>> Items(int variant, bool tsf)
    {
        var list = new List<KeyValuePair<int, string>>();
        if (variant == 1) {
            list.Add(new KeyValuePair<int, string>(ID_SETTINGS, "狼語設定 (&S)"));
            list.Add(new KeyValuePair<int, string>(SEP, ""));
            list.Add(new KeyValuePair<int, string>(ID_USERCONFIG, "詞庫資料目錄 (&C)"));
            list.Add(new KeyValuePair<int, string>(ID_INSTALLDIR, "程式安裝目錄 (&P)"));
            list.Add(new KeyValuePair<int, string>(ID_LOGDIR, "執行日誌目錄 (&L)"));
            list.Add(new KeyValuePair<int, string>(SEP, ""));
            list.Add(new KeyValuePair<int, string>(ID_DEPLOY, "重新部署 (&R)"));
            if (tsf) {
                list.Add(new KeyValuePair<int, string>(SEP, ""));
                list.Add(new KeyValuePair<int, string>(ID_RERUN, "重啓輸入服務 (&E)"));
                list.Add(new KeyValuePair<int, string>(ID_QUIT, "退出輸入服務 (&Q)"));
            } else {
                list.Add(new KeyValuePair<int, string>(ID_QUIT, "退出狼語 (&Q)"));
            }
        } else if (variant == 2) {
            list.Add(new KeyValuePair<int, string>(ID_SETTINGS, "LangYu Settings (&S)"));
            list.Add(new KeyValuePair<int, string>(SEP, ""));
            list.Add(new KeyValuePair<int, string>(ID_USERCONFIG, "User Data Folder (&C)"));
            list.Add(new KeyValuePair<int, string>(ID_INSTALLDIR, "Install Folder (&P)"));
            list.Add(new KeyValuePair<int, string>(ID_LOGDIR, "Logs (&L)"));
            list.Add(new KeyValuePair<int, string>(SEP, ""));
            list.Add(new KeyValuePair<int, string>(ID_DEPLOY, "Redeploy (&R)"));
            if (tsf) {
                list.Add(new KeyValuePair<int, string>(SEP, ""));
                list.Add(new KeyValuePair<int, string>(ID_RERUN, "Restart Input Service (&E)"));
                list.Add(new KeyValuePair<int, string>(ID_QUIT, "Exit Input Service (&Q)"));
            } else {
                list.Add(new KeyValuePair<int, string>(ID_QUIT, "Exit LangYu (&Q)"));
            }
        } else {
            list.Add(new KeyValuePair<int, string>(ID_SETTINGS, "狼语设置 (&S)"));
            list.Add(new KeyValuePair<int, string>(SEP, ""));
            list.Add(new KeyValuePair<int, string>(ID_USERCONFIG, "词库数据目录 (&C)"));
            list.Add(new KeyValuePair<int, string>(ID_INSTALLDIR, "程序安装目录 (&P)"));
            list.Add(new KeyValuePair<int, string>(ID_LOGDIR, "运行日志目录 (&L)"));
            list.Add(new KeyValuePair<int, string>(SEP, ""));
            list.Add(new KeyValuePair<int, string>(ID_DEPLOY, "重新部署 (&R)"));
            if (tsf) {
                list.Add(new KeyValuePair<int, string>(SEP, ""));
                list.Add(new KeyValuePair<int, string>(ID_RERUN, "重启输入服务 (&E)"));
                list.Add(new KeyValuePair<int, string>(ID_QUIT, "退出输入服务 (&Q)"));
            } else {
                list.Add(new KeyValuePair<int, string>(ID_QUIT, "退出狼语 (&Q)"));
            }
        }
        return list;
    }

    // 按上游 rc.exe 实际生成的经典 MENU 模板重建子菜单（已实测比对原版资源字节）：
    //   普通项：flags(2) + id(2) + 宽字符串(含结尾 0)；整段天然 2 字节对齐
    //   分隔符：6 个零字节（flags=0、id=0、空字符串），与上游一致
    //   最后一项 flags 置 MF_END(0x0080)
    static byte[] BuildBrandMenu(byte[] orig, int rootHeaderLen, int variant, bool tsf)
    {
        var items = Items(variant, tsf);
        var body = new List<byte>();
        for (int i = 0; i < items.Count; i++)
        {
            bool isSep = items[i].Key == SEP;
            bool isLast = (i == items.Count - 1);
            ushort flags = isLast ? (ushort)0x0080 : (ushort)0;
            if (isSep)
            {
                body.AddRange(new byte[6]);   // flags=0, id=0, 空串
                continue;
            }
            body.AddRange(BitConverter.GetBytes(flags));
            body.AddRange(BitConverter.GetBytes((ushort)items[i].Key));
            body.AddRange(Encoding.Unicode.GetBytes(items[i].Value + "\0"));
        }
        byte[] result = new byte[rootHeaderLen + body.Count];
        Buffer.BlockCopy(orig, 0, result, 0, rootHeaderLen);
        body.CopyTo(result, rootHeaderLen);
        return result;
    }

    public static string Apply(string path)
    {
        bool tsf = path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        var targets = new List<KeyValuePair<IntPtr, ushort>>(); // (name ptr, lang)

        IntPtr mod = LoadLibraryEx(path, IntPtr.Zero, 2); // LOAD_LIBRARY_AS_DATAFILE
        if (mod == IntPtr.Zero) throw new Exception("LoadLibraryEx 失败 " + Marshal.GetLastWin32Error());

        IntPtr menuType = (IntPtr)4; // RT_MENU
        var names = new List<IntPtr>();
        EnumResProc nameCb = delegate(IntPtr m, IntPtr t, IntPtr name, IntPtr l) { names.Add(name); return true; };
        EnumResourceNames(mod, menuType, nameCb, IntPtr.Zero);

        // 逐个菜单资源取原根头；TSF 的三个资源分别对应 英/繁/简
        var plans = new List<object[]>();
        foreach (IntPtr name in names)
        {
            IntPtr r = FindResource(mod, name, menuType);
            if (r == IntPtr.Zero) continue;
            uint sz = SizeofResource(mod, r);
            byte[] b = new byte[sz];
            Marshal.Copy(LockResource(LoadResource(mod, r)), b, 0, b.Length);
            int hdrLen;
            if (!TryMatchWeaselMenu(b, out hdrLen)) continue;

            byte[] root = new byte[hdrLen];
            Buffer.BlockCopy(b, 0, root, 0, hdrLen);

            long resId = name.ToInt64();
            if (tsf)
            {
                // 105=英文, 108=繁体, 109=简体（与 WeaselTSF.rc 一致）
                int variant = resId == 109 ? 0 : (resId == 108 ? 1 : 2);
                plans.Add(new object[] { root, resId, variant, true });
            }
            else
            {
                plans.Add(new object[] { root, resId, 8, true }); // 8 表示"按语言槽决定"，见下
            }

            var langs = new List<ushort>();
            EnumLangProc langCb = delegate(IntPtr m, IntPtr t, IntPtr nm, ushort lang, IntPtr l) { langs.Add(lang); return true; };
            EnumResourceLanguages(mod, menuType, name, langCb, IntPtr.Zero);
            foreach (ushort lang in langs) targets.Add(new KeyValuePair<IntPtr, ushort>(name, lang));
        }
        FreeLibrary(mod);

        if (targets.Count == 0) return "未找到上游右键菜单（可能已处理过）";

        IntPtr hUpd = BeginUpdateResource(path, false);
        if (hUpd == IntPtr.Zero) throw new Exception("BeginUpdateResource 失败 " + Marshal.GetLastWin32Error());
        int okCount = 0;
        var menuCache = new Dictionary<string, byte[]>();
        foreach (var kv in targets)
        {
            // 找这个 name 对应的计划
            object[] plan = null;
            foreach (var pl in plans) { if ((long)pl[1] == kv.Key.ToInt64()) { plan = pl; break; } }
            if (plan == null) continue;

            byte[] root = (byte[])plan[0];
            int variantSlot = (int)plan[2];
            int variant;
            if (variantSlot == 8)
            {
                // 服务端：按语言槽决定文案（0x0804 简 / 0x0404 繁 / 其它英文）
                if (kv.Value == 0x0804) variant = 0;
                else if (kv.Value == 0x0404) variant = 1;
                else if (kv.Value == 0x0409) variant = 2;
                else variant = 0;
            }
            else
            {
                variant = variantSlot;
            }

            string key = variant.ToString() + "|" + tsf.ToString();
            byte[] newMenu;
            if (!menuCache.TryGetValue(key, out newMenu))
            {
                newMenu = BuildBrandMenu(root, root.Length, variant, tsf);
                menuCache[key] = newMenu;
            }

            IntPtr ptr = Marshal.AllocHGlobal(newMenu.Length);
            Marshal.Copy(newMenu, 0, ptr, newMenu.Length);
            bool ok = UpdateResource(hUpd, menuType, kv.Key, kv.Value, ptr, (uint)newMenu.Length);
            Marshal.FreeHGlobal(ptr);
            if (!ok) { EndUpdateResource(hUpd, true); throw new Exception("UpdateResource 失败，已回滚"); }
            okCount++;
        }
        if (okCount == 0) { EndUpdateResource(hUpd, true); return "没有可写入的菜单资源"; }
        if (!EndUpdateResource(hUpd, false)) throw new Exception("EndUpdateResource 写入失败");

        return "已重写 " + okCount + " 个菜单资源为狼语菜单（" + (tsf ? "TSF 7 项" : "服务端 6 项") + "，删除 5 项上游入口）";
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
    'https://rime.github.io/',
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
