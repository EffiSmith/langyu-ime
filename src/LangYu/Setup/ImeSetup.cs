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
using System.Runtime.InteropServices;
using Microsoft.Win32;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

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

        // ---------------------------------------------------------------- 接管与还原
        // 本输入法复用上游的 CLSID / Profile GUID，安装时必然要接管下面这些位置。
        // 接管前先导出成 .reg 备份，卸载时原样导回；本来不存在的项记一个 .absent 标记，
        // 卸载时就把自己写进去的删掉。这样装了官方小狼毫的用户卸载狼语后能回到原样。
        static readonly string[] TakeoverKeys = new string[]
        {
            @"HKLM\SOFTWARE\Microsoft\CTF\TIP\" + Clsid,
            @"HKLM\SOFTWARE\Classes\CLSID\" + Clsid,
            @"HKLM\SOFTWARE\Classes\WOW6432Node\CLSID\" + Clsid,
            @"HKLM\SOFTWARE\WOW6432Node\Rime\Weasel"
        };

        static readonly string[] TakeoverSlugs = new string[]
        {
            "ctf-tip", "clsid64", "clsid32", "rime-weasel"
        };

        static string RegBackupDir { get { return Path.Combine(BackupDir, "reg"); } }
        static string RunSubKey { get { return @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"; } }
        static string RunBackupFile { get { return Path.Combine(BackupDir, "hklm-run-weaselserver.txt"); } }

        /// <summary>
        /// 判断某个待接管的项当前是不是本程序自己写进去的。
        /// 是的话绝不能导出成“原件备份”——那等于把自己当原件，卸载时原样导回，卸载不干净。
        /// 升级重装、或备份目录被删过再装，都会踩这一条。
        /// </summary>
        static bool IsOurReg(int i)
        {
            string tipSub = @"SOFTWARE\Microsoft\CTF\TIP\" + Clsid + @"\LanguageProfile\0x00000804\" + ProfileGuid;
            try
            {
                string slug = TakeoverSlugs[i];
                if (slug == "rime-weasel") return RegContains(@"SOFTWARE\WOW6432Node\Rime\Weasel", "InstallDir", "狼语");
                // 两个 CLSID 视图的 InprocServer32 都指向 System32\weasel.dll，和上游一模一样，
                // 无法单凭它区分；它们和 TIP 是同一批写入，用 TIP 的归属代表整组。
                return RegContains(tipSub, "Description", "狼语");
            }
            catch { return false; }
        }

        static bool RegContains(string subKey, string name, string needle)
        {
            using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(subKey))
            {
                if (k == null) return false;
                object v = k.GetValue(name);
                if (v == null) return false;
                return v.ToString().IndexOf(needle, StringComparison.Ordinal) >= 0;
            }
        }

        /// <summary>导出将被接管的注册表项。已存在的备份不覆盖，避免重复安装时把改造版当成原件。</summary>
        static void BackupReg()
        {
            try
            {
                if (!Directory.Exists(RegBackupDir)) Directory.CreateDirectory(RegBackupDir);
                for (int i = 0; i < TakeoverKeys.Length; i++)
                {
                    string file = Path.Combine(RegBackupDir, TakeoverSlugs[i] + ".reg");
                    string mark = Path.Combine(RegBackupDir, TakeoverSlugs[i] + ".absent");
                    string self = Path.Combine(RegBackupDir, TakeoverSlugs[i] + ".self");
                    if (File.Exists(file) || File.Exists(mark) || File.Exists(self)) continue;

                    if (IsOurReg(i))
                    {
                        // 装之前这些项就已经是狼语写的（之前装过、或首次安装时备份目录被清掉），
                        // 没有真正的“原件”可备份，记 .self，卸载时直接清掉自己写的这部分。
                        try { File.WriteAllText(self, "", Encoding.UTF8); } catch { }
                        try { if (File.Exists(file)) File.Delete(file); } catch { }
                        continue;
                    }

                    string outp;
                    if (RunReg("export \"" + TakeoverKeys[i] + "\" \"" + file + "\" /y", out outp))
                    {
                        try { if (File.Exists(mark)) File.Delete(mark); } catch { }
                    }
                    else
                    {
                        // 项不存在：干净机器，记个标记，卸载时直接删自己写的
                        try { File.WriteAllText(mark, "", Encoding.UTF8); } catch { }
                        try { if (File.Exists(file)) File.Delete(file); } catch { }
                    }
                }
            }
            catch { }
        }

        /// <summary>卸载时把备份的注册表项导回；没有备份的按“本来没有”处理，删掉自己写的那份。</summary>
        static void RestoreReg(List<string> notes)
        {
            for (int i = 0; i < TakeoverKeys.Length; i++)
            {
                try
                {
                    string file = Path.Combine(RegBackupDir, TakeoverSlugs[i] + ".reg");
                    string mark = Path.Combine(RegBackupDir, TakeoverSlugs[i] + ".absent");
                    string self = Path.Combine(RegBackupDir, TakeoverSlugs[i] + ".self");
                    if (File.Exists(file))
                    {
                        string outp;
                        if (RunReg("import \"" + file + "\"", out outp))
                        {
                            notes.Add("已还原注册表 " + TakeoverSlugs[i]);
                            try { File.Delete(file); } catch { }
                        }
                        else
                        {
                            notes.Add("还原注册表 " + TakeoverSlugs[i] + " 失败：" + Brief(outp));
                        }
                    }
                    else
                    {
                        DeleteKey(TakeoverKeys[i]);
                        if (File.Exists(self)) notes.Add("已清除 " + TakeoverSlugs[i] + "（装之前就是狼语自己写的，没有原件可还原）");
                    }
                    try { if (File.Exists(mark)) File.Delete(mark); } catch { }
                    try { if (File.Exists(self)) File.Delete(self); } catch { }
                }
                catch (Exception ex) { notes.Add("还原注册表 " + TakeoverSlugs[i] + " 失败：" + ex.Message); }
            }
        }

        /// <summary>
        /// 官方小狼毫会写 HKLM Run\WeaselServer 自启。我们写的是 HKCU 同名值，开机两个
        /// server 会抢同一命名管道。这里把 HKLM 那份备份后撤掉，卸载时放回去。
        /// </summary>
        static bool TakeOverRun()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(RunSubKey, true))
                {
                    if (k == null) return false;
                    object v = k.GetValue("WeaselServer");
                    if (v == null) return false;
                    string val = v.ToString();
                    if (val.IndexOf("狼语", StringComparison.OrdinalIgnoreCase) >= 0) return false; // 本来就是我们的
                    if (!File.Exists(RunBackupFile)) File.WriteAllText(RunBackupFile, val, Encoding.UTF8);
                    k.DeleteValue("WeaselServer", false);
                    return true;
                }
            }
            catch { return false; }
        }

        static void RestoreRun(List<string> notes)
        {
            try
            {
                if (!File.Exists(RunBackupFile)) return;
                string path = File.ReadAllText(RunBackupFile, Encoding.UTF8).Trim();
                if (path.Length > 0)
                {
                    using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(RunSubKey, true))
                    {
                        if (k != null) k.SetValue("WeaselServer", path);
                    }
                    notes.Add("已还原原小狼毫的开机自启项");
                }
                File.Delete(RunBackupFile);
            }
            catch { }
        }

        static string Brief(string s)
        {
            s = (s == null ? "" : s.Replace("\r", " ").Replace("\n", " ").Trim());
            if (s.Length > 120) s = s.Substring(0, 120) + "…";
            return s.Length == 0 ? "(无输出)" : s;
        }

        static bool RunReg(string args, out string output)
        {
            output = "";
            try
            {
                string reg = Path.Combine(Environment.SystemDirectory, "reg.exe");
                var psi = new ProcessStartInfo(reg, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                var pr = Process.Start(psi);
                string so = pr.StandardOutput.ReadToEnd();
                string se = pr.StandardError.ReadToEnd();
                if (!pr.WaitForExit(60000)) { output = "reg 命令超时"; return false; }
                output = (se + " " + so).Trim();
                return pr.ExitCode == 0;
            }
            catch (Exception ex) { output = ex.Message; return false; }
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
                // 接管前先备份注册表与开机自启项，卸载时还原
                BackupReg();
                bool tookRun = TakeOverRun();

                p(42, "正在部署 64 位输入法组件…");
                string err = null;
                bool pend64 = false, pend32 = false;
                if (!DeployDll(Path.Combine(imeDir, "weaselx64.dll"), Sys32, "System32-weasel.dll", out err, out pend64))
                    return "无法写入 System32\\weasel.dll：" + err;

                p(50, "正在部署 32 位输入法组件…");
                if (!DeployDll(Path.Combine(imeDir, "weasel.dll"), SysWow, "SysWOW64-weasel.dll", out err, out pend32))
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

                // 只留简体大陆一个语言项，并把老版本多发的那几条清掉
                int trimmed = TrimLanguageProfiles();

                p(62, "正在自检输入法注册…");
                bool regOk, regOk2;
                string regRep;
                CheckRegistrationNow(pend64, pend32, out regRep, out regOk);
                if (!regOk)
                {
                    // 一次重试：常见原因是刚部署的 dll 被杀软锁住、或别家安装器同时写了这些键
                    p(64, "注册自检没通过，正在重写一次…");
                    ImportReg(Path.Combine(imeDir, "reg", "tip.reg"), installDir, imeDir, out err);
                    ImportReg(Path.Combine(imeDir, "reg", "clsid64.reg"), installDir, imeDir, out err);
                    ImportReg(Path.Combine(imeDir, "reg", "clsid32.reg"), installDir, imeDir, out err);
                    ImportReg(Path.Combine(imeDir, "reg", "weasel.reg"), installDir, imeDir, out err);
                    TrimLanguageProfiles();
                    CheckRegistrationNow(pend64, pend32, out regRep, out regOk2);
                    regOk = regOk2;
                }
                if (!regOk)
                {
                    // 装出来的东西切不过去，宁可让用户看到失败，也不要让他自己去猜
                    return "输入法注册自检没通过（" + regRep + "）；装出来的输入法在 Win+Space 里会切不过去，请把这段报错发我";
                }

                CloseUpdateCheck();
                // 清掉旧版安装包漏进来的上游/备份残留（新包装进老目录时不会自动删旧文件）
                foreach (string junk in new string[] { "WeaselServer.exe.bak-brand", "uninstall.exe" })
                {
                    try { string jp = Path.Combine(imeDir, junk); if (File.Exists(jp)) File.Delete(jp); } catch { }
                }
                // 服务保持停止状态完成外观、方案、词库三件事：服务在跑时铺配置并部署，
                // 部署是后台异步跑的，这时重启服务会把编译中的词典杀掉重来，用户装完打字就像空的。
                p(68, "正在铺候选窗外观…");
                string skinNote = DeploySkin(installDir);

                p(72, "正在接入狼语的拼音方案…");
                string listNote = EnsureSchemaList();

                p(76, "正在生成词库（首次安装可能要一两分钟，请不要中途关闭）…");
                string buildNote = DeployRime(imeDir);

                p(92, "正在启动输入法服务…");
                StartServer(imeDir, installDir);
                p(94, "正在把输入法加入你的输入法列表…");
                string lm;
                AddProfile(imeDir, false, out lm);

                var all = new List<string>();
                if (pend64 || pend32)
                {
                    var pl = new List<string>();
                    if (pend64) pl.Add("System32\\weasel.dll");
                    if (pend32) pl.Add("SysWOW64\\weasel.dll");
                    all.Add("以下系统组件正被占用，已安排在重启后替换：" + string.Join("、", pl.ToArray()) + "；重启后打一次字才会用上新版本");
                }
                if (tookRun)
                {
                    all.Add("检测到本机原先装过小狼毫，接管前已备份它；建议先卸载小狼毫，避免两套服务抢同一个命名管道");
                }
                if (listNote != null) all.Add(listNote);
                if (skinNote != null) all.Add(skinNote);
                if (buildNote != null) all.Add(buildNote);
                if (lm != null) all.Add(lm);
                all.Add("注册自检：" + regRep + (trimmed > 0 ? "；已清掉 " + trimmed + " 个多余语言项" : ""));
                return all.Count == 0 ? "ok" : ("ok|" + string.Join("；", all.ToArray()));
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

                p(50, "正在还原注册信息…");
                RestoreReg(notes);
                RestoreRun(notes);
                RestoreSkin(notes);

                p(70, "正在还原系统文件…");
                RestoreDll(Sys32, "System32-weasel.dll", notes);
                RestoreDll(SysWow, "SysWOW64-weasel.dll", notes);
                CleanupReplaced(notes);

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

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string existing, string newName, int flags);
        const int MOVEFILE_REPLACE_EXISTING = 1;
        const int MOVEFILE_DELAY_UNTIL_REBOOT = 4;

        /// <summary>能以独占方式打开 = 没有进程映射着这个文件。</summary>
        static bool CanExclusive(string path)
        {
            try
            {
                if (!File.Exists(path)) return true;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                return true;
            }
            catch { return false; }
        }

        /// <summary>安装前探测会被占用的关键文件，返回逗号分隔清单；没有占用返回 null。</summary>
        public static string ProbeLocked(string installDir)
        {
            var locked = new List<string>();
            string ime = Path.Combine(installDir, "ime");
            foreach (string f in new string[] { "weaselx64.dll", "weasel.dll", "WeaselServer.exe", "WeaselDeployer.console.exe" })
            {
                if (!CanExclusive(Path.Combine(ime, f))) locked.Add("ime\\" + f);
            }
            if (!CanExclusive(Sys32)) locked.Add("System32\\weasel.dll");
            if (!CanExclusive(SysWow)) locked.Add("SysWOW64\\weasel.dll");
            return locked.Count == 0 ? null : string.Join("、", locked.ToArray());
        }

        // 判断已存在的二进制是不是本产品品牌化过的版本（含 UTF-16LE 的“狼语”）。
        // 之前用「文件长度相等」判断：官方原件恰好等长时会被误判成自己的、跳过备份，
        // 卸载时就还原不回官方原件了。这里改为扫描品牌标记，更可靠，也与 patch-strings 的改造一致。
        static bool ContainsBrand(string path)
        {
            try
            {
                byte[] pat = new byte[] { 0xFC, 0x72, 0xED, 0x8B }; // “狼语” 的 UTF-16LE 字节
                byte[] data;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length > 32L * 1024 * 1024) return false; // 异常大文件不扫，保守当外部原件
                    data = new byte[fs.Length];
                    int off = 0;
                    while (off < data.Length)
                    {
                        int n = fs.Read(data, off, data.Length - off);
                        if (n <= 0) break;
                        off += n;
                    }
                }
                for (int i = 0; i <= data.Length - pat.Length; i++)
                {
                    if (data[i] != pat[0]) continue;
                    bool ok = true;
                    for (int k = 1; k < pat.Length; k++) { if (data[i + k] != pat[k]) { ok = false; break; } }
                    if (ok) return true;
                }
                return false;
            }
            catch { return false; }
        }

        /// <summary>
        /// 把 src 铺到 dst。
        /// 旧版这里的两个毛病：①只在"备份文件不存在"时才备份，升级第二次起会把已经替换过的
        /// 狼语 DLL 当成小狼毫原件存进备份目录，卸载时"还原"回狼语版、上游原件永久丢失；
        /// ②改名失败（DLL 正被输入法宿主映射）后异常被吞，紧接着直接覆盖同一个文件必然抛
        /// IOException，整个安装卡在"部署组件"这步。现在：备份前先认出目标是不是我们自己的
        /// 文件；改名失败改为重试，仍不行就登记成重启后替换（pending），不再让安装中断。
        /// </summary>
        static bool DeployDll(string src, string dst, string backupName, out string err, out bool pending)
        {
            err = null;
            pending = false;
            try
            {
                if (!File.Exists(src)) { err = "找不到源文件 " + src; return false; }
                if (File.Exists(dst))
                {
                    string bk = Path.Combine(BackupDir, backupName);
                    bool dstIsOurs = ContainsBrand(dst);
                    if (!dstIsOurs && !File.Exists(bk))
                    {
                        try { File.Copy(dst, bk, true); }
                        catch { /* 备份失败不阻断安装：后续若覆盖失败会登记重启后替换 */ }
                    }

                    // 旧文件常被 GUI 进程映射着，改名后的目标名若与上次的 .replaced 撞车且删不掉，
                    // File.Move 会因目标已存在而失败 —— 这里每次用唯一名字，绝不复用 .replaced。
                    string old = dst + ".old-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                    bool moved = false;
                    try { File.Move(dst, old); moved = true; } catch { }
                    for (int i = 0; i < 5 && !moved; i++)
                    {
                        System.Threading.Thread.Sleep(300);
                        old = dst + ".old-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                        try { File.Move(dst, old); moved = true; } catch { }
                    }
                    if (!moved)
                    {
                        // 连改名都失败（极少见）：登记成重启后替换，不中断安装
                        string staged = dst + ".new";
                        try
                        {
                            File.Copy(src, staged, true);
                            if (MoveFileEx(staged, dst, MOVEFILE_REPLACE_EXISTING | MOVEFILE_DELAY_UNTIL_REBOOT))
                            {
                                pending = true;
                                return true;
                            }
                        }
                        catch { }
                        err = "文件正被其它程序占用（" + Path.GetFileName(dst) + "），重启电脑后再装一次";
                        return false;
                    }
                }
                File.Copy(src, dst, true);
                // 顺手清掉上次失败留下的 .new / .replaced（删不掉的说明被占用，留着不影响）
                foreach (string tail in new string[] { ".new", ".replaced" })
                {
                    try { if (File.Exists(dst + tail)) File.Delete(dst + tail); } catch { }
                }
                return true;
            }
            catch (Exception ex) { err = ex.Message; return false; }
        }

        /// <summary>
        /// 关掉上游 WeaselServer 里的 WinSparkle 自动检查更新。
        /// WinSparkle 0.9.2 只认 REG_SZ 的 CheckForUpdates（settings.cpp 里读了类型不是 REG_SZ 就 return 0），
        /// 写别的名字或写 DWORD 等于没写；值不存在时它还会在第二次启动弹「是否检查更新」的授权框。
        /// </summary>
        static void CloseUpdateCheck()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Rime\Weasel\Updates"))
                {
                    if (k != null)
                    {
                        k.SetValue("CheckForUpdates", "0", Microsoft.Win32.RegistryValueKind.String);
                        // v1.5.8 误写的那个 DWORD，顺手清掉，免得留在注册表里误导排查
                        try { k.DeleteValue("check_update", false); } catch { }
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// 确保上游 WeaselServer 不建托盘图标。
        /// 那个托盘右键菜单（输入法设定 / 用户词典管理 / 用户资料同步 / 帮助文档 / 参加讨论 /
        /// 检查新版本 / 退出算法服务）整块都是上游程序自己的，在狼语里没有一项能用，
        /// 其中「检查新版本」「参加讨论」还会把用户带去上游站点。
        /// 用户那份 custom 里 style/display_tray_icon 一项就能关掉它，这里只动这一行，其余原样保留。
        /// </summary>
        static void EnsureTrayHidden()
        {
            string dst = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rime", "weasel.custom.yaml");
            if (!File.Exists(dst)) return;
            string cur = null;
            try
            {
                cur = File.ReadAllText(dst, Encoding.UTF8);
                Match m = Regex.Match(cur, @"(?m)^([ \t]*)['""]?style/display_tray_icon['""]?[ \t]*:[^\r\n]*");
                string next;
                if (m.Success)
                {
                    if (m.Value.IndexOf("false", StringComparison.OrdinalIgnoreCase) >= 0) return;   // 已经是关的
                    next = cur.Substring(0, m.Index) + m.Groups[1].Value + "style/display_tray_icon: false"
                         + cur.Substring(m.Index + m.Length);
                }
                else
                {
                    // 缺这一行时必须插进 patch: 块里，不能追加到文件尾
                    // （文件尾通常是某个 preset_color_schemes 配色段落，追加过去就挂错缩进层级了）
                    Match p = Regex.Match(cur, @"(?m)^patch:[^\r\n]*");
                    if (p.Success)
                        next = cur.Insert(p.Index + p.Length, "\r\n  style/display_tray_icon: false");
                    else
                        next = "patch:\r\n  style/display_tray_icon: false\r\n" + cur;
                }
                if (next == cur) return;
                try { string bak = dst + ".bak-langyu"; if (!File.Exists(bak)) File.Copy(dst, bak, true); } catch { }
                File.WriteAllText(dst, next, new UTF8Encoding(false));
            }
            catch
            {
                // 写入失败回滚原文，绝不让用户的 weasel.custom.yaml 留半份
                try { if (cur != null) File.WriteAllText(dst, cur, new UTF8Encoding(false)); } catch { }
            }
        }

        /// <summary>
        /// 用户目录里如果有 default.custom.yaml，它里面的 schema_list 会盖掉随包 default.yaml 的收敛结果。
        /// 装过雾凇的人这一项基本只写着 rime_ice，装完狼语打出来的还是他自己那套词库 ——
        /// 这正是一台机器一个打法、跟出厂对不上的原因。
        /// 这里只做一件事：把 langyu_pinyin 插到 schema_list 第一位，别的方案原样留着。
        /// </summary>
        static string EnsureSchemaList()
        {
            try
            {
                string rimeDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rime");
                string dst = Path.Combine(rimeDir, "default.custom.yaml");
                if (!File.Exists(dst)) return null;

                string cur = File.ReadAllText(dst, Encoding.UTF8);
                Match m = Regex.Match(cur, @"(?m)^([ \t]*)schema_list:[^\r\n]*");
                if (!m.Success) return null;
                // flow 风格（schema_list: [{schema: rime_ice}]）按行插入会把 YAML 写坏，
                // 这种情况宁可不改，也不能让用户装完一个候选都没有。
                if (m.Value.IndexOf('[') >= 0)
                    return "你的方案列表是单行写法，狼语拼音没能自动加进去；打字时在方案菜单里选「狼语拼音」即可";
                string indent = m.Groups[1].Value + "  ";

                // 已有 langyu_pinyin 就先摘掉，再统一插回第一位，避免重复行
                Match old = Regex.Match(cur, @"(?m)^[ \t]*-[ \t]*schema:[ \t]*langyu_pinyin[^\r\n]*\r?\n?");
                string work = old.Success ? cur.Remove(old.Index, old.Length) : cur;
                Match m2 = Regex.Match(work, @"(?m)^([ \t]*)schema_list:[^\r\n]*");
                if (!m2.Success) return null;

                string body = work.Insert(m2.Index + m2.Length,
                    "\r\n" + indent + "- schema: langyu_pinyin");
                if (body == cur) return null;   // 本来就在第一位，不动

                string bak = dst + ".bak-langyu";
                try { if (!File.Exists(bak)) File.Copy(dst, bak, true); } catch { }
                File.WriteAllText(dst, body, new UTF8Encoding(false));
                return old.Success
                    ? "已把「狼语拼音」挪到你方案列表的第一位（原来的方案都还在）"
                    : "已把「狼语拼音」加到你方案列表的第一位（原来的方案都还在）";
            }
            catch { return null; }
        }

        static void RestoreDll(string dst, string backupName, List<string> notes)
        {
            try
            {
                string bk = Path.Combine(BackupDir, backupName);
                if (File.Exists(bk))
                {
                    string old = MoveAsideWithRetry(dst);
                    try
                    {
                        File.Copy(bk, dst, true);
                        if (old != null) { try { File.Delete(old); } catch { } }
                        notes.Add("已还原原版 " + Path.GetFileName(WindowsDir) + "\\" + Path.GetFileName(dst));
                    }
                    catch
                    {
                        // 占用导致覆盖失败：把备份放到临时位置，登记重启后替换
                        string staged = dst + ".restore-tmp";
                        File.Copy(bk, staged, true);
                        if (MoveFileEx(staged, dst, MOVEFILE_REPLACE_EXISTING | MOVEFILE_DELAY_UNTIL_REBOOT))
                            notes.Add("原版 " + Path.GetFileName(dst) + " 已登记重启后自动还原");
                        else
                            notes.Add("还原 " + Path.GetFileName(dst) + " 未成功（正被占用），请重启后重试卸载");
                    }
                }
                else
                {
                    // 没有原件备份说明这台机器本来就没装过小狼毫，把自己放的那份去掉。
                    try
                    {
                        if (File.Exists(dst))
                        {
                            string old = MoveAsideWithRetry(dst);
                            if (old != null)
                            {
                                try { if (File.Exists(old)) File.Delete(old); } catch { }
                            }
                            // 只有真的不在了才算删掉；改名/删除都被占用挡住时如实告知
                            if (File.Exists(dst))
                            {
                                try { MoveFileEx(dst, null, MOVEFILE_DELAY_UNTIL_REBOOT); } catch { }
                                notes.Add("系统组件 " + Path.GetFileName(dst) + " 正被占用，已安排在重启后删除");
                            }
                            else
                            {
                                notes.Add("已删除 " + dst);
                            }
                        }
                        else
                        {
                            notes.Add("已删除 " + dst);
                        }
                    }
                    catch (Exception ex) { notes.Add("移除 " + dst + " 失败：" + ex.Message); }
                }
            }
            catch (Exception ex) { notes.Add("还原 " + dst + " 失败：" + ex.Message); }
        }

        /// <summary>把 dst 改名挪开（每次唯一名字，最多重试 6 次），成功返回改名后的路径，失败返回 null。</summary>
        static string MoveAsideWithRetry(string dst)
        {
            if (!File.Exists(dst)) return null;
            for (int i = 0; i < 6; i++)
            {
                string old = dst + ".old-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                try { File.Move(dst, old); return old; } catch { }
                System.Threading.Thread.Sleep(300);
            }
            return null;
        }

        /// <summary>清掉部署期间留下的 .replaced / .old-* 改名文件（被占用删不掉的等重启后再清）。</summary>
        static void CleanupReplaced(List<string> notes)
        {
            foreach (string dst in new string[] { Sys32, SysWow })
            {
                var list = new List<string>();
                list.Add(dst + ".replaced");
                list.Add(dst + ".new");
                string dir = Path.GetDirectoryName(dst);
                string stem = Path.GetFileName(dst) + ".old-*";
                try { list.AddRange(Directory.GetFiles(dir, stem)); } catch { }
                foreach (string f in list)
                {
                    try { if (File.Exists(f)) File.Delete(f); } catch { }
                }
            }
        }

        /// <summary>
        /// 把出厂的候选窗外观写进当前用户的 Rime 目录。
        /// Rime 只认 %APPDATA%\Rime\weasel.custom.yaml；共享目录里那份上游 weasel.yaml 的默认是
        /// aqua（竖排、小字、系统蓝条）。不写这个文件，装到一台新电脑上候选窗就跟产品不是同一个
        /// 东西——用户看到的就是"皮肤完全没有了"。
        /// </summary>
        static string DeploySkin(string installDir)
        {
            try
            {
                string src = Path.Combine(installDir, "langyu-skin.yaml");
                if (!File.Exists(src)) return "安装包里没有 langyu-skin.yaml，候选窗只能用输入法默认外观";

                string rimeDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rime");
                if (!Directory.Exists(rimeDir)) Directory.CreateDirectory(rimeDir);
                string dst = Path.Combine(rimeDir, "weasel.custom.yaml");
                string body = File.ReadAllText(src, Encoding.UTF8);

                if (File.Exists(dst))
                {
                    string cur = File.ReadAllText(dst, Encoding.UTF8);
                    if (NormalizeSkin(cur) == NormalizeSkin(body)) { EnsureTrayHidden(); return null; }   // 已经是这一版外观

                    // 里面已经有 langyu_ 的配色，说明是我们铺过的旧版，直接升级
                    bool ours = cur.IndexOf("preset_color_schemes/langyu_", StringComparison.Ordinal) >= 0
                             || cur.IndexOf("狼语输入法 外观", StringComparison.Ordinal) >= 0;
                    if (!ours)
                    {
                        // 用户自己配过 weasel.custom.yaml：不整份覆盖他的字体、布局与配色选择，
                        // 只把狼语的配色键补进去（没指定配色时才顺带指到默认钢青）。
                        string bak0 = dst + ".bak-langyu-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                        try { File.Copy(dst, bak0, true); } catch { }
                        string merged = MergeSkinPresets(cur, body);
                        File.WriteAllText(dst, merged, new UTF8Encoding(false));
                        EnsureTrayHidden();
                        return "检测到你自己配过的候选窗外观，已保留没动；狼语的配色已放进配色列表，可到工作台“皮肤”页一键切换";
                    }

                    string bak = dst + ".bak-langyu-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                    try { File.Copy(dst, bak, true); } catch { }
                    File.WriteAllText(dst, body, new UTF8Encoding(false));
                    EnsureTrayHidden();
                    return "候选窗外观已更新（旧配置备份为 " + Path.GetFileName(bak) + "）";
                }

                File.WriteAllText(dst, body, new UTF8Encoding(false));
                EnsureTrayHidden();
                return "已装好狼语的候选窗外观，打字就是这个样子";
            }
            catch (Exception ex) { return "候选窗外观没铺上：" + ex.Message; }
        }

        static string NormalizeSkin(string s)
        {
            if (s == null) return "";
            return s.Replace("\r", "").Replace("\n", "").Trim();
        }

        static bool HasLangYuSkinMarker(string s)
        {
            if (s == null) return false;
            return s.IndexOf("狼语输入法 外观", StringComparison.Ordinal) >= 0
                || s.IndexOf("preset_color_schemes/langyu_", StringComparison.Ordinal) >= 0;
        }

        /// <summary>把出厂配色键并入用户自己的 weasel.custom.yaml，不动他的字体、布局和已选配色。</summary>
        static string MergeSkinPresets(string cur, string factoryBody)
        {
            if (!Regex.IsMatch(cur, @"(?m)^patch:[^\r\n]*")) cur = "patch:\r\n" + cur;
            string missing = "";
            foreach (Match bm in Regex.Matches(factoryBody, @"(?ms)^  preset_color_schemes/[^\r\n]+\r?\n(?:[ \t]{4,}[^\r\n]*\r?\n?)+"))
            {
                string block = bm.Value.TrimEnd('\r', '\n');
                string keyLine = block.Split(new char[] { '\n' })[0].Trim();
                string key = keyLine.Substring(0, keyLine.Length - 1); // 去掉末尾冒号
                string pat = @"(?m)^[ \t]*" + Regex.Escape(key) + @"\s*:";
                if (!Regex.IsMatch(cur, pat)) missing += block + "\r\n";
            }
            string result = cur;
            if (missing.Length > 0)
            {
                int pos = PatchBlockEnd(result);
                result = result.Insert(pos, missing);
            }
            // 只在用户完全没写 color_scheme 时补默认配色，且插进 patch: 块内
            Match pm = Regex.Match(result, @"(?m)^patch:[^\r\n]*");
            if (!Regex.IsMatch(result, @"(?m)^[ \t]*style/color_scheme[ \t]*:") && pm.Success)
                result = result.Insert(pm.Index + pm.Length, "\r\n  style/color_scheme: langyu_steel\r\n  style/color_scheme_dark: langyu_steel");
            return result;
        }

        /// <summary>返回 patch: 映射块的末尾位置（下一个顶层键之前，或文件尾）。</summary>
        static int PatchBlockEnd(string yaml)
        {
            Match p = Regex.Match(yaml, @"(?m)^patch:[^\r\n]*(\r?\n|$)");
            if (!p.Success) return yaml.Length;
            int start = p.Index + p.Length;
            Match n = Regex.Match(yaml.Substring(start), @"(?m)^[^\s#][^\r\n:]*:");
            return n.Success ? start + n.Index : yaml.Length;
        }

        /// <summary>卸载时还原用户的候选窗配置；只处理我们自己写进去的那份。</summary>
        static void RestoreSkin(List<string> notes)
        {
            try
            {
                string rimeDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rime");
                string dst = Path.Combine(rimeDir, "weasel.custom.yaml");
                if (!File.Exists(dst)) return;
                string cur = File.ReadAllText(dst, Encoding.UTF8);
                if (!HasLangYuSkinMarker(cur)) return;   // 用户自己的，不动

                // 按修改时间取最近的一份「不是我们自己写的」备份；若备份也全是狼语配色，就删掉不还原。
                string[] baks = Directory.GetFiles(rimeDir, "weasel.custom.yaml.bak-langyu*");
                Array.Sort(baks, delegate(string a, string b) { return File.GetLastWriteTime(b).CompareTo(File.GetLastWriteTime(a)); });
                string clean = null;
                foreach (string b in baks)
                {
                    try
                    {
                        string bt = File.ReadAllText(b, Encoding.UTF8);
                        if (!HasLangYuSkinMarker(bt)) { clean = b; break; }
                    }
                    catch { }
                }
                if (clean != null)
                {
                    File.Copy(clean, dst, true);
                    foreach (string b in baks) { try { File.Delete(b); } catch { } }
                    notes.Add("已还原你原来的候选窗配置");
                }
                else
                {
                    File.Delete(dst);
                    foreach (string b in baks) { try { File.Delete(b); } catch { } }
                    notes.Add("已移除狼语候选窗配置（备份里已无更早的原版外观可还原）");
                }
            }
            catch { }
        }

        static bool ImportReg(string templatePath, string installDir, string imeDir, out string err)
        {
            err = null;
            string tmp = null;
            try
            {
                if (!File.Exists(templatePath)) { err = "缺少模板 " + Path.GetFileName(templatePath); return false; }

                // 四个占位符必须先有值：任何一个解析成空，写进去的就是 @=""，
                // 结果是系统里看得见名字、Win+Space 切不过去（COM 找不到 DLL、服务找不到安装目录）。
                // 宁可当场失败，也不要静默装出一个坏掉的输入法。
                if (string.IsNullOrWhiteSpace(installDir) || string.IsNullOrWhiteSpace(imeDir)
                    || string.IsNullOrWhiteSpace(Sys32) || string.IsNullOrWhiteSpace(SysWow))
                {
                    err = string.Format("占位符取到了空值（安装目录={0}，本体目录={1}），为避免写坏注册已中止",
                        installDir ?? "空", imeDir ?? "空");
                    return false;
                }

                string txt = File.ReadAllText(templatePath, Encoding.Unicode);
                txt = txt.Replace("__INSTALLDIR__", Esc(installDir))
                         .Replace("__IMEROOT__", Esc(imeDir))
                         .Replace("__SYS32__", Esc(Sys32))
                         .Replace("__SYSWOW64__", Esc(SysWow));

                // 替换完还有占位符残留，说明模板里写了没实现的键，导入出去就是字面量 __XXX__。
                Match left = Regex.Match(txt, "__[A-Z0-9]{2,}__");
                if (left.Success) { err = "模板 " + Path.GetFileName(templatePath) + " 里还有没人替换的占位符 " + left.Value; return false; }

                // 模板里若出现空默认值，导入就是空注册值，同样会切不过去。
                if (Regex.IsMatch(txt, @"(?m)^@=""[ \t]*""")) { err = "模板 " + Path.GetFileName(templatePath) + " 里有空的默认值 @=\"\""; return false; }

                // 留一份实际导入的 .reg，装出问题能直接看写进去的到底是什么。
                try
                {
                    string keep = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "狼语输入法", "reg-last");
                    if (!Directory.Exists(keep)) Directory.CreateDirectory(keep);
                    File.WriteAllText(Path.Combine(keep, Path.GetFileName(templatePath)), txt, Encoding.Unicode);
                }
                catch { }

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

        // ---------------------------------------------------------------- 注册自检
        // 装完必须自己读回来验一遍：CLSID 指向的核心 DLL、Rime\Weasel 的安装目录、
        // 语言项的图标文件。三处任意一处为空，用户看到的就是「列表里有名字、切不过去」。
        // 不靠「reg import 返回 0」当成功——它没报错也可能是空值。

        static string ReadStr(string subKey, string valueName)
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(subKey))
                {
                    if (k == null) return null;
                    object o = k.GetValue(valueName);
                    return o == null ? null : o.ToString();
                }
            }
            catch { return null; }
        }

        /// <summary>逐项读回注册值；report 是给人看的清单，allOk 决定安装是否算成功。</summary>
        static bool CheckRegistrationNow(bool pend64, bool pend32, out string report, out bool allOk)
        {
            var bad = new List<string>();
            var parts = new List<string>();

            string dll64 = ReadStr(@"SOFTWARE\Classes\CLSID\" + Clsid + @"\InprocServer32", null);
            bool ok64 = !string.IsNullOrWhiteSpace(dll64) && (File.Exists(dll64) || pend64);
            parts.Add("64 位组件" + (ok64 ? "√" : "×"));
            if (!ok64) bad.Add("CLSID\\InprocServer32 = " + (string.IsNullOrWhiteSpace(dll64) ? "空" : dll64));

            string dll32 = ReadStr(@"SOFTWARE\Classes\WOW6432Node\CLSID\" + Clsid + @"\InprocServer32", null);
            bool ok32 = !string.IsNullOrWhiteSpace(dll32) && (File.Exists(dll32) || pend32);
            parts.Add("32 位组件" + (ok32 ? "√" : "×"));
            if (!ok32) bad.Add("WOW6432Node CLSID\\InprocServer32 = " + (string.IsNullOrWhiteSpace(dll32) ? "空" : dll32));

            string root = ReadStr(@"SOFTWARE\WOW6432Node\Rime\Weasel", "WeaselRoot");
            string inst = ReadStr(@"SOFTWARE\WOW6432Node\Rime\Weasel", "InstallDir");
            bool okRoot = !string.IsNullOrWhiteSpace(root) && !string.IsNullOrWhiteSpace(inst);
            parts.Add("安装目录" + (okRoot ? "√" : "×"));
            if (!okRoot) bad.Add("Rime\\Weasel 的 WeaselRoot/InstallDir = " + (string.IsNullOrWhiteSpace(root) ? "空" : root) + " / " + (string.IsNullOrWhiteSpace(inst) ? "空" : inst));

            string icon = ReadStr(@"SOFTWARE\Microsoft\CTF\TIP\" + Clsid + @"\LanguageProfile\0x00000804\" + ProfileGuid, "IconFile");
            bool okIcon = !string.IsNullOrWhiteSpace(icon) && File.Exists(icon);
            parts.Add("语言项" + (okIcon ? "√" : "×"));
            if (!okIcon) bad.Add("语言项 IconFile = " + (string.IsNullOrWhiteSpace(icon) ? "空" : icon));

            string prof = ReadStr(@"SOFTWARE\Microsoft\CTF\TIP\" + Clsid + @"\LanguageProfile\0x00000804", null);
            bool okProf = prof != null || Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\CTF\TIP\" + Clsid + @"\LanguageProfile\0x00000804") != null;
            if (!okProf) bad.Add("语言项 0x00000804 整块缺失");

            allOk = ok64 && ok32 && okRoot && okIcon && okProf;
            report = string.Join("、", parts.ToArray()) + (bad.Count == 0 ? "" : "；问题：" + string.Join("；", bad.ToArray()));
            return allOk;
        }

        /// <summary>模板里只留简体大陆（0x00000804）；老版本装出来的 0404/0c04/1004/1404 一并清掉。</summary>
        static int TrimLanguageProfiles()
        {
            int n = 0;
            foreach (string lid in new string[] { "0x00000404", "0x00000c04", "0x00001004", "0x00001404" })
            {
                string sub = @"SOFTWARE\Microsoft\CTF\TIP\" + Clsid + @"\LanguageProfile\" + lid;
                try
                {
                    using (RegistryKey k = Registry.LocalMachine.OpenSubKey(sub))
                    {
                        if (k == null) continue;
                    }
                    DeleteKey("HKLM\\" + sub);
                    n++;
                }
                catch { }
            }
            return n;
        }

        // .reg 文件的 REG_SZ 字符串值里反斜杠不转义（对照 reg export 的原样输出：单反斜杠）。
        // 早先这里把 \ 翻成 \\，会让导入后的 InstallDir/Sys32/SysWOW64 变成带双反斜杠的路径。
        static string Esc(string path) { return path; }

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

        /// <summary>
        /// 本机是否已经有一份不属于本产品的 Rime 配置（老 Rime/小狼毫用户）。
        /// 这种情况 %APPDATA%\Rime\default.yaml 不会被安装包里的覆盖，方案列表沿用他们原来的，
        /// 装完要给用户一句说明，别让人以为没装上。
        /// </summary>
        static bool HasOwnRimeConfig()
        {
            try
            {
                string p = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rime", "default.yaml");
                if (!File.Exists(p)) return false;
                string txt = File.ReadAllText(p, Encoding.UTF8);
                return txt.IndexOf("langyu_pinyin", StringComparison.Ordinal) < 0;
            }
            catch { return false; }
        }

        /// <summary>
        /// 生成用户词库目录并跑首次部署。必须在 WeaselServer 停止时调用。
        /// WeaselDeployer.console.exe /deploy 有时会把活交出去自己先退出（实测 0.5 秒就返回），
        /// 所以不能只看进程退出：要盯 user.yaml 的 last_build_time 和 build\ 下的产物。
        /// 返回 null 表示已就绪；非 null 为提示语。
        /// </summary>
        static string DeployRime(string imeDir)
        {
            string dep = Path.Combine(imeDir, "WeaselDeployer.console.exe");
            if (!File.Exists(dep)) return null;
            string userRime = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rime");
            string buildDir = Path.Combine(userRime, "build");
            string userYaml = Path.Combine(userRime, "user.yaml");
            string tableBin = Path.Combine(buildDir, "langyu.table.bin");
            string schemaYaml = Path.Combine(buildDir, "langyu_pinyin.schema.yaml");
            string defaultYaml = Path.Combine(buildDir, "default.yaml");
            string weaselYaml = Path.Combine(buildDir, "weasel.yaml");
            try
            {
                if (!Directory.Exists(userRime)) Directory.CreateDirectory(userRime);
                long t0 = ReadLastBuildTime(userYaml);

                var psi = new ProcessStartInfo(dep, "/deploy");
                psi.WorkingDirectory = imeDir;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                var pr = Process.Start(psi);

                DateTime deadline = DateTime.Now.AddSeconds(240);
                DateTime started = DateTime.Now;
                DateTime lastChange = DateTime.Now;
                long lastSig = -1;
                while (DateTime.Now < deadline)
                {
                    Thread.Sleep(1500);
                    long sig = BuildSignature(buildDir);
                    if (sig != lastSig) { lastSig = sig; lastChange = DateTime.Now; }

                    long tNow = ReadLastBuildTime(userYaml);
                    bool filesReady = File.Exists(schemaYaml) && File.Exists(tableBin)
                        && new FileInfo(tableBin).Length > 0 && File.Exists(defaultYaml)
                        && File.Exists(weaselYaml);
                    // 关键：deployer 常把活交给后台、自己 0.5 秒就退出（见上面注释）。
                    // 以前只判 pr.HasExited + 静默 2 秒，老用户升级时第一次轮询就判“就绪”，
                    // 紧接着 StartServer 把正在编译的词库杀掉 —— 用户看到的是「装完打字是空的」。
                    // 现在必须：没有编译进程活着 + build 目录安静 5 秒 + 至少跑够 5 秒。
                    bool buildRunning = BuildProcessAlive();
                    bool settled = !buildRunning
                        && (DateTime.Now - lastChange).TotalSeconds >= 5
                        && (DateTime.Now - started).TotalSeconds >= 5;
                    bool freshTable = false;
                    try
                    {
                        freshTable = File.Exists(tableBin)
                            && new FileInfo(tableBin).LastWriteTime >= started.AddSeconds(-2);
                    }
                    catch { }
                    bool buildStampAdvanced = tNow > t0 && settled && freshTable;
                    bool quietAndReady = filesReady && settled;
                    if (buildStampAdvanced || quietAndReady)
                    {
                        return null;
                    }
                }
                return "词库还在后台生成，装完稍等半分钟再打一次字就有了";
            }
            catch { return null; }
            finally
            {
                try { if (!Directory.Exists(userRime)) Directory.CreateDirectory(userRime); } catch { }
            }
        }

        /// <summary>
        /// 是否还有编译进程在跑：deployer 本体、它的 console 版，以及被它拉起来干活的 server。
        /// 判断“词库是不是真的编完了”要靠这一条，不能只看自己起的那个进程退没退。
        /// </summary>
        static bool BuildProcessAlive()
        {
            foreach (string n in new string[] { "WeaselDeployer", "WeaselServer", "rime_deployer" })
            {
                try { if (Process.GetProcessesByName(n).Length > 0) return true; } catch { }
            }
            return false;
        }

        static long ReadLastBuildTime(string userYaml)
        {
            try
            {
                if (!File.Exists(userYaml)) return 0;
                Match m = Regex.Match(File.ReadAllText(userYaml), @"last_build_time:\s*(\d+)");
                long v; return m.Success && long.TryParse(m.Groups[1].Value, out v) ? v : 0;
            }
            catch { return 0; }
        }

        static long BuildSignature(string buildDir)
        {
            try
            {
                if (!Directory.Exists(buildDir)) return 0;
                var files = Directory.GetFiles(buildDir);
                long acc = files.Length;
                foreach (string f in files)
                {
                    FileInfo fi = new FileInfo(f);
                    acc += fi.Length + fi.LastWriteTimeUtc.Ticks;
                }
                return acc;
            }
            catch { return 0; }
        }
    }
}
