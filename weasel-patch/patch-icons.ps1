# -----------------------------------------------------------------------------
#  狼语输入法 (LangYu) — 改造版 Weasel 二进制：图标资源替换脚本
#  Copyright (C) 2026 EffiSmith — GNU GPL v3
#
#  作用：把一张 .ico 的全部尺寸写进目标 PE 文件的图标资源（RT_ICON + RT_GROUP_ICON），
#        不重新编译、不改代码段，只动 .rsrc 资源。
#  用法：pwsh -File patch-icons.ps1 -Target "C:\path\weaselx64.dll" -IconPath "..\assets\langyu.ico"
#        可选 -GroupId（默认 100）、-BaseIconId（默认 20000）
#  说明：这是对上游 Weasel 0.18.0 官方发布二进制所做的改造之一，见 README.md。
# -----------------------------------------------------------------------------
param(
    [Parameter(Mandatory = $true)][string]$Target,
    [Parameter(Mandatory = $true)][string]$IconPath,
    [int]$GroupId = 100,
    [int]$BaseIconId = 20000
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $Target)) { throw "找不到目标文件 $Target" }
if (-not (Test-Path -LiteralPath $IconPath)) { throw "找不到图标文件 $IconPath" }

Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public static class IcoPatcher
{
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr BeginUpdateResource(string pFileName, bool bDeleteExistingResources);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool UpdateResource(IntPtr hUpdate, IntPtr lpType, IntPtr lpName, ushort wLanguage, byte[] lpData, uint cbData);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool EndUpdateResource(IntPtr hUpdate, bool fDiscard);

    public static string Patch(string exePath, string icoPath, int groupId, int baseIconId)
    {
        byte[] bytes = File.ReadAllBytes(icoPath);
        int count = BitConverter.ToUInt16(bytes, 4);
        List<byte[]> imgs = new List<byte[]>();
        List<int[]> metas = new List<int[]>();
        for (int i = 0; i < count; i++)
        {
            int off = 6 + i * 16;
            int w = bytes[off], h = bytes[off + 1], cc = bytes[off + 2], rs = bytes[off + 3];
            int planes = BitConverter.ToUInt16(bytes, off + 4);
            int bitCount = BitConverter.ToUInt16(bytes, off + 6);
            int size = (int)BitConverter.ToUInt32(bytes, off + 8);
            int imgOff = (int)BitConverter.ToUInt32(bytes, off + 12);
            byte[] img = new byte[size];
            Array.Copy(bytes, imgOff, img, 0, size);
            imgs.Add(img);
            metas.Add(new int[] { w, h, cc, rs, planes, bitCount, size });
        }

        IntPtr hRes = BeginUpdateResource(exePath, false);
        if (hRes == IntPtr.Zero) throw new Exception("BeginUpdateResource failed: " + Marshal.GetLastWin32Error());

        bool okAll = true;
        int failCode = 0;
        for (int i = 0; i < imgs.Count; i++)
        {
            IntPtr name = (IntPtr)(baseIconId + i);
            if (!UpdateResource(hRes, (IntPtr)3, name, 0, imgs[i], (uint)imgs[i].Length))
            {
                okAll = false; failCode = Marshal.GetLastWin32Error(); break;
            }
        }

        byte[] g = new byte[6 + 14 * imgs.Count];
        g[2] = 1;
        g[4] = (byte)(imgs.Count & 0xFF);
        g[5] = (byte)((imgs.Count >> 8) & 0xFF);
        for (int i = 0; i < imgs.Count; i++)
        {
            int o = 6 + i * 14;
            g[o] = (byte)metas[i][0]; g[o + 1] = (byte)metas[i][1];
            g[o + 2] = (byte)metas[i][2]; g[o + 3] = (byte)metas[i][3];
            g[o + 4] = (byte)(metas[i][4] & 0xFF); g[o + 5] = (byte)((metas[i][4] >> 8) & 0xFF);
            g[o + 6] = (byte)(metas[i][5] & 0xFF); g[o + 7] = (byte)((metas[i][5] >> 8) & 0xFF);
            int sz = metas[i][6];
            g[o + 8] = (byte)(sz & 0xFF); g[o + 9] = (byte)((sz >> 8) & 0xFF);
            g[o + 10] = (byte)((sz >> 16) & 0xFF); g[o + 11] = (byte)((sz >> 24) & 0xFF);
            int id = baseIconId + i;
            g[o + 12] = (byte)(id & 0xFF); g[o + 13] = (byte)((id >> 8) & 0xFF);
        }

        if (okAll)
        {
            if (!UpdateResource(hRes, (IntPtr)14, (IntPtr)groupId, 0, g, (uint)g.Length))
            {
                okAll = false; failCode = Marshal.GetLastWin32Error();
            }
        }

        if (!EndUpdateResource(hRes, !okAll))
        {
            throw new Exception("EndUpdateResource failed: " + Marshal.GetLastWin32Error());
        }
        if (!okAll) throw new Exception("UpdateResource failed: " + failCode);
        return "patched group #" + groupId + " with " + imgs.Count + " sizes, icon ids " + baseIconId + "-" + (baseIconId + imgs.Count - 1);
    }
}
'@

$before = (Get-Item -LiteralPath $Target).Length
$r = [IcoPatcher]::Patch($Target, $IconPath, $GroupId, $BaseIconId)
$after = (Get-Item -LiteralPath $Target).Length
Write-Host ("{0}: {1}  {2} -> {3} B" -f (Split-Path -Leaf $Target), $r, $before, $after)
