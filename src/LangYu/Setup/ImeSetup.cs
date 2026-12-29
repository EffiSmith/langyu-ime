// -----------------------------------------------------------------------------
//  狼语输入法 (LangYu) — 输入法本体安装/卸载（TSF 注册 + 系统目录部署）
//  Copyright (C) 2026 EffiSmith
//
//  本程序是在 小狼毫 / Weasel（Rime 输入法引擎的 Windows 前端，
//  https://github.com/rime/weasel ，遵循 GNU GPL v3）基础上改造而来，
//  属于该项目的衍生作品。原始作品的版权归其各自作者所有。
//  基线版本：Weasel 0.18.x（上游 tag 0.18.0），本项目修改起始于 2026 年 12 月。
//  上游完整源码：https://github.com/rime/weasel/tree/0.18.0
//
//  本程序是自由软件：你可以遵循自由软件基金会发布的 GNU 通用公共许可证
//  （第 3 版，或你选择的任何更新版本）的条款重新分发和/或修改它。
//
//  完整声明见随附的 NOTICE.md。
// -----------------------------------------------------------------------------
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace LangYuSetup
{
    /// <summary>
    /// 把 TSF 输入法本体装进系统：dll 落到 System32 / SysWOW64，
    /// 注册表写 CTF TIP + COM CLSID + 小狼毫根路径，注册表模板来自导出样本。
    /// 所有方法都要求当前进程是管理员。
    /// </summary>
    static class ImeSetup
    {
        public const string Clsid = "{A3F4CDED-B1E9-41EE-9CA6-7B4D0DE6CB0A}";
        public const string ProfileGuid = "{3D02CAB6-2B8E-4781-BA20-1C9267529467}";
        /// <summary>TSF 输入法标识串：语言 ID 0804（简体中文）+ CLSID + Profile GUID，三段连写。</summary>
        public const string Tip = "0804:" + Clsid + ProfileGuid;

        static string WindowsDir { get { return Path.GetDirectoryName(Environment.SystemDirectory); } }
        static string Sys32 { get { return Path.Combine(Environment.SystemDirectory, "weasel.dll"); } }
        static string SysWow { get { return Path.Combine(WindowsDir, "SysWOW64", "weasel.dll"); } }

        public static string BackupDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "狼语输入法", "backup");
            }
        }

        // ---------------------------------------------------------------- 安装

        /// <param name="installDir">程序目录，如 C:\Program Files\狼语输入法</param>
        /// <param name="imeDir">输入法本体目录，installDir\ime</param>
        /// <param name="log">进度回调 (百分比, 文字)</param>
        public static string Install(string installDir, string imeDir, Action<int, string> log)
        {
            Action<int, string> p = log != null ? log : delegate { };

            if (!File.Exists(Path.Combine(imeDir, "weaselx64.dll")))
                return "安装包不完整：缺少输入法本体（ime\\weaselx64.dll）";

            try
            {
                p(30, "正在停止旧的输入法服务…");
                StopServer();

                p(36, "正在备份系统原文件…");
                if (!Directory.Exists(BackupDir)) Directory.CreateDirectory(BackupDir);

                p(42, "正在部署 64 位输入法组件…");
                string err = null;
                if (!DeployDll(Path.Combine(imeDir, "weaselx64.dll"), Sys32, "System32-weasel.dll", out err))
                    return "无法写入 System32\\weasel.dll：" + err;

                p(50, "正在部署 32 位输入法组件…");
                if (!DeployDll(Path.Combine(imeDir, "weasel.dll"), SysWow, "SysWOW64-weasel.dll", out err))
                    return "无法写入 SysWOW64\\weasel.dll：" + err;

                p(58, "正在注册输入法…");
                if (!ImportReg(Path.Combine(imeDir, "reg", "tip.reg"), installDir, imeDir, out err))
                    return "注册输入法失败：" + err;
                if (!ImportReg(Path.Combine(imeDir, "reg", "clsid64.reg"), installDir, imeDir, out err))
                    return "注册 64 位 COM 组件失败：" + err;
                if (!ImportReg(Path.Combine(imeDir, "reg", "clsid32.reg"), installDir, imeDir, out err))
                    return "注册 32 位 COM 组件失败：" + err;
                if (!ImportReg(Path.Combine(imeDir, "reg", "weasel.reg"), installDir, imeDir, out err))
                    return "写入输入法路径失败：" + err;

                p(66, "正在启动输入法服务…");
                StartServer(imeDir, installDir);

                p(72, "正在把输入法加入你的输入法列表…");
                string lm;
                AddProfile(imeDir, false, out lm);

                p(80, "正在首次生成词库（可能要一两分钟）…");
                DeployRime(imeDir);

                p(92, "正在重启输入法服务…");
                StopServer();
                StartServer(imeDir, installDir);

                return lm == null ? "ok" : ("ok|" + lm);
            }
            catch (Exception ex)
            {
                return "安装输入法失败：" + ex.Message;
            }
        }

        // ---------------------------------------------------------------- 卸载

        public static string Uninstall(string installDir, string imeDir, Action<int, string> log)
        {
            Action<int, string> p = log != null ? log : delegate { };
            var notes = new List<string>();
            try
            {
                p(20, "正在停止输入法服务…");
                StopServer();

                p(35, "正在从输入法列表移除…");
                string lm;
                AddProfile(imeDir, true, out lm);

                p(50, "正在删除注册信息…");
                DeleteKey(@"HKLM\SOFTWARE\Microsoft\CTF\TIP\" + Clsid);
                DeleteKey(@"HKLM\SOFTWARE\Classes\CLSID\" + Clsid);
                DeleteKey(@"HKLM\SOFTWARE\Classes\WOW6432Node\CLSID\" + Clsid);
                DeleteKey(@"HKLM\SOFTWARE\WOW6432Node\Rime\Weasel");

                p(70, "正在还原系统文件…");
                RestoreDll(Sys32, "System32-weasel.dll", notes);
                RestoreDll(SysWow, "SysWOW64-weasel.dll", notes);

                return notes.Count == 0 ? "ok" : ("ok|" + string.Join("；", notes.ToArray()));
            }
            catch (Exception ex)
            {
                return "卸载输入法失败：" + ex.Message;
            }
        }

        // ---------------------------------------------------------------- 细节

        static void StopServer()
        {
            foreach (var pr in Process.GetProcessesByName("WeaselServer"))
            {
                try { pr.Kill(); pr.WaitForExit(4000); } catch { }
            }
            System.Threading.Thread.Sleep(1200);
        }

        static void StartServer(string imeDir, string installDir)
        {
            string srv = Path.Combine(imeDir, "WeaselServer.exe");
            if (!File.Exists(srv)) return;
            try
            {
                var psi = new ProcessStartInfo(srv);
                psi.WorkingDirectory = imeDir;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                Process.Start(psi);
            }
            catch { }
            // 服务也要登记一次，方便开机自启和托盘图标
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (k != null) k.SetValue("WeaselServer", "\"" + srv + "\"");
                }
            }
            catch { }
        }

        static bool DeployDll(string src, string dst, string backupName, out string err)
        {
            err = null;
            try
            {
                if (!File.Exists(src)) { err = "找不到源文件 " + src; return false; }
                if (File.Exists(dst))
                {
                    string bk = Path.Combine(BackupDir, backupName);
                    // 只在第一次备份：重复安装时不把已替换过的文件当成“原件”
                    if (!File.Exists(bk)) { File.Copy(dst, bk, true); }
                    string old = dst + ".replaced";
                    try { if (File.Exists(old)) File.Delete(old); } catch { }
                    try { File.Move(dst, old); } catch { }
                }
                File.Copy(src, dst, true);
                return true;
            }
            catch (Exception ex) { err = ex.Message; return false; }
        }

        static void RestoreDll(string dst, string backupName, List<string> notes)
        {
            try
            {
                string bk = Path.Combine(BackupDir, backupName);
                if (File.Exists(bk))
                {
                    string old = dst + ".replaced";
                    try { if (File.Exists(old)) File.Delete(old); } catch { }
                    try { if (File.Exists(dst)) File.Move(dst, old); } catch { }
                    File.Copy(bk, dst, true);
                    notes.Add("已还原原版 " + Path.GetFileName(WindowsDir) + "\\" + Path.GetFileName(dst));
                }
                else
                {
                    // 没有原件备份说明这台机器本来就没装过小狼毫，直接删掉自己放的
                    if (File.Exists(dst)) File.Delete(dst);
                    notes.Add("已删除 " + dst);
                }
            }
            catch (Exception ex) { notes.Add("还原 " + dst + " 失败：" + ex.Message); }
        }

        static bool ImportReg(string templatePath, string installDir, string imeDir, out string err)
        {
            err = null;
            string tmp = null;
            try
            {
                if (!File.Exists(templatePath)) { err = "缺少模板 " + Path.GetFileName(templatePath); return false; }
                string txt = File.ReadAllText(templatePath, Encoding.Unicode);
                txt = txt.Replace("__INSTALLDIR__", Esc(installDir)).Replace("__IMEROOT__", Esc(imeDir));
                tmp = Path.Combine(Path.GetTempPath(), "langyu_" + Guid.NewGuid().ToString("N") + ".reg");
                File.WriteAllText(tmp, txt, Encoding.Unicode);

                string reg = Path.Combine(Environment.SystemDirectory, "reg.exe");
                var psi = new ProcessStartInfo(reg, "import \"" + tmp + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                var pr = Process.Start(psi);
                string so = pr.StandardOutput.ReadToEnd();
                string se = pr.StandardError.ReadToEnd();
                if (!pr.WaitForExit(60000)) { err = "reg import 超时"; return false; }
                if (pr.ExitCode != 0)
                {
                    err = (se + so).Trim();
                    if (err.Length == 0) err = "reg import 返回 " + pr.ExitCode;
                    return false;
                }
                return true;
            }
            catch (Exception ex) { err = ex.Message; return false; }
            finally { try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); } catch { } }
        }

        static string Esc(string path) { return path.Replace("\\", "\\\\"); }

        static void DeleteKey(string key)
        {
            try
            {
                string reg = Path.Combine(Environment.SystemDirectory, "reg.exe");
                var psi = new ProcessStartInfo(reg, "delete \"" + key + "\" /f");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                var pr = Process.Start(psi);
                pr.StandardOutput.ReadToEnd();
                pr.StandardError.ReadToEnd();
                pr.WaitForExit(30000);
            }
            catch { }
        }

        /// <summary>
        /// 把本输入法加进/移出当前用户的输入法列表（就是 Win+Space 那个）。
        /// 用微软自己的 Set-WinUserLanguageList，比手改注册表可靠。
        /// 返回 null 表示成功，否则返回一句给用户看的说明。
        /// </summary>
        static string AddProfile(string imeDir, bool remove, out string msg)
        {
            msg = null;
            try
            {
                string ps1 = Path.Combine(imeDir, "WeaselLanguageProfile.ps1");
                if (!File.Exists(ps1)) { msg = "缺少 WeaselLanguageProfile.ps1，没能自动加入输入法列表"; return msg; }
                string ps = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
                string args = "-NoProfile -ExecutionPolicy Bypass -File \"" + ps1 + "\" -Tip \"" + Tip + "\""
                    + (remove ? " -Uninstall" : "");
                var psi = new ProcessStartInfo(ps, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                var pr = Process.Start(psi);
                string so = pr.StandardOutput.ReadToEnd();
                string se = pr.StandardError.ReadToEnd();
                if (!pr.WaitForExit(90000)) { msg = "加入输入法列表超时，可以手动在系统设置里添加"; return msg; }
                if (pr.ExitCode == 2)
                {
                    msg = "系统里没有“中文（简体）”这个语言，请先在设置里添加中文，再加入狼语输入法";
                    return msg;
                }
                if (pr.ExitCode != 0)
                {
                    msg = "加入输入法列表失败：" + ((se + so).Trim());
                    if (msg.Length > 160) msg = msg.Substring(0, 160) + "…";
                    return msg;
                }
                return null;
            }
            catch (Exception ex) { msg = "加入输入法列表失败：" + ex.Message; return msg; }
        }

        /// <summary>首次安装时生成用户词库目录 %APPDATA%\Rime，没有它打不出候选词。</summary>
        static void DeployRime(string imeDir)
        {
            string dep = Path.Combine(imeDir, "WeaselDeployer.console.exe");
            if (!File.Exists(dep)) return;
            string userRime = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rime");
            try
            {
                var psi = new ProcessStartInfo(dep, "/deploy");
                psi.WorkingDirectory = imeDir;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                var pr = Process.Start(psi);
                // 首次部署要建词典，最多等 3 分钟；超时就让它在后台继续，不阻塞安装
                pr.WaitForExit(180000);
            }
            catch { }
            try
            {
                if (!Directory.Exists(userRime)) Directory.CreateDirectory(userRime);
            }
            catch { }
        }
    }
}
