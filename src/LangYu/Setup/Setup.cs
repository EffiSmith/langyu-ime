// -----------------------------------------------------------------------------
//  狼语输入法 (LangYu) — 按住快捷键说话，松开就上屏的语音输入法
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
//  本程序的发布是希望它能有用，但不提供任何担保；甚至不包含适销性或
//  特定用途适用性的默示担保。详见 GNU 通用公共许可证。
//
//  你应该已经随本程序收到一份 GNU 通用公共许可证的副本；
//  如果没有，见 <https://www.gnu.org/licenses/>。
//
//  完整声明见随附的 NOTICE.md。
// -----------------------------------------------------------------------------
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LangYuSetup
{
    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        // 退出码约定：脚本 / winget / SCCM / Intune 全靠它判成败，任何失败都不能再返回 0。
        public const int ExitOk = 0;
        public const int ExitFail = 1;
        public const int ExitCancelled = 1602;   // ERROR_INSTALL_USEREXIT：用户点了 UAC 的“否”
        public const int ExitReboot = 3010;      // ERROR_SUCCESS_REBOOT_REQUIRED：装好了，但有文件等重启才换

        [STAThread]
        static int Main(string[] args)
        {
            // 200% 缩放的屏上必须声明 DPI 感知，否则窗口先按 96 DPI 画一遍再被系统拉伸，字就糊
            try { SetProcessDPIAware(); } catch { }

            bool silent = Array.IndexOf(args, "/S") >= 0;
            bool uninstall = Array.IndexOf(args, "/uninstall") >= 0;
            // --preview：仅用于预览界面外观，不要求管理员、不做任何安装动作
            bool preview = Array.IndexOf(args, "--preview") >= 0;

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 装输入法要写 System32 和 HKLM，必须是管理员；不是就以管理员身份重启自己
            if (!preview && !IsAdmin())
            {
                // 提权后必须等子进程跑完并把它的退出码交出去。
                // 以前这里启动完就 return，调用方拿到的是「安装还没开始」的 0，失败全被当成功。
                int? child = Elevate(silent, uninstall);
                if (child.HasValue) return child.Value;

                WriteLog(uninstall ? "uninstall" : "install",
                    "提权被取消，或无法启动提权进程，安装没有进行", ExitCancelled);
                if (!silent)
                {
                    MessageBox.Show(
                        "安装狼语输入法需要管理员权限。\n\n" +
                        "刚才的授权被取消了，安装没有进行。需要安装时再双击一次就好。",
                        "狼语输入法", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return ExitCancelled;
            }

            if (uninstall)
            {
                string r = Installer.Uninstall(null);
                bool ok = IsOk(r);
                int code = ok ? ExitOk : ExitFail;
                WriteLog("uninstall", r, code);
                if (silent)
                {
                    try { Console.Out.WriteLine(r); } catch { }
                }
                else
                {
                    MessageBox.Show(
                        ok
                            ? "狼语输入法已卸载。\n\n你的设置和识别历史还在 %APPDATA%\\狼语输入法 里，\n要彻底清除可以自己删掉这个文件夹。"
                            : r,
                        "狼语输入法 卸载", MessageBoxButtons.OK,
                        ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                }
                return code;
            }

            if (silent)
            {
                string r = Installer.Run(null);
                bool ok = IsOk(r);
                int code = !ok ? ExitFail : (Installer.LastZipDeferredCount > 0 ? ExitReboot : ExitOk);
                WriteLog("install", r, code);
                try { Console.Out.WriteLine(r); } catch { }
                return code;
            }
            Application.Run(new SetupForm());
            return ExitOk;
        }

        /// <summary>安装器内部约定：成功一律以 "ok" 开头（可以带 "|" 后的提示语）。</summary>
        static bool IsOk(string r)
        {
            return r == "ok" || (r != null && r.StartsWith("ok", StringComparison.Ordinal));
        }

        /// <summary>
        /// 静默安装没有界面，成败原因只能落到日志里给用户和分发渠道看。
        /// 位置：%ProgramData%\狼语输入法\install.log（管理员进程可写，普通用户可读）。
        /// </summary>
        static void WriteLog(string stage, string message, int code)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "狼语输入法");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                if (message != null && message.Length > 2000) message = message.Substring(0, 2000) + "…";
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                    + "  pid=" + Process.GetCurrentProcess().Id
                    + "  [" + stage + "]  exit=" + code + "  " + (message == null ? "" : message);
                File.AppendAllText(Path.Combine(dir, "install.log"), line + "\r\n",
                    new System.Text.UTF8Encoding(false));
            }
            catch { }
        }

        static bool IsAdmin()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                {
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        /// <summary>
        /// 以管理员身份重启自己，并等它跑完。
        /// 返回子进程退出码；UAC 被点“否”或提权进程根本起不来时返回 null。
        /// 必须等：静默安装的父进程提前退出，调用方拿到 0 就等于把失败当成功。
        /// </summary>
        static int? Elevate(bool silent, bool uninstall)
        {
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath);
                string a = "";
                if (silent) a += "/S ";
                if (uninstall) a += "/uninstall ";
                psi.Arguments = a.Trim();
                psi.Verb = "runas";
                psi.UseShellExecute = true;
                var pr = Process.Start(psi);
                if (pr == null) return null;
                pr.WaitForExit();
                try { return pr.ExitCode; } catch { return null; }
            }
            catch { return null; }
        }
    }

    static class Installer
    {
        /// <summary>装到 Program Files：输入法组件要写系统目录，程序本身放同一棵树里更好管。</summary>
        public static string TargetDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "狼语输入法");
            }
        }

        public static string ImeDir { get { return Path.Combine(TargetDir, "ime"); } }
        public static string ExePath { get { return Path.Combine(TargetDir, "狼语输入法.exe"); } }
        public static string UninstExe { get { return Path.Combine(TargetDir, "卸载狼语输入法.exe"); } }

        /// <summary>产品版本：界面、卸载项、日志共用这一个值，别再各处手写。</summary>
        public const string AppVersion = "1.5.16";

        public static bool WebView2Ready()
        {
            string[] keys = new string[]
            {
                @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}",
                @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"
            };
            // HKLM 与 HKCU 都要看：per-user 安装的 WebView2 运行时只写在 HKCU
            foreach (string k in keys)
            {
                if (HasRuntime(Registry.LocalMachine, k)) return true;
                if (HasRuntime(Registry.CurrentUser, k)) return true;
            }
            try
            {
                string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    @"Microsoft\EdgeWebView\Application");
                if (Directory.Exists(p) && Directory.GetDirectories(p).Length > 0) return true;
            }
            catch { }
            try
            {
                string p2 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"Microsoft\EdgeWebView\Application");
                if (Directory.Exists(p2) && Directory.GetDirectories(p2).Length > 0) return true;
            }
            catch { }
            return false;
        }

        static bool HasRuntime(RegistryKey root, string subKey)
        {
            try
            {
                using (var rk = root.OpenSubKey(subKey))
                {
                    if (rk != null)
                    {
                        object pv = rk.GetValue("pv");
                        if (pv != null && pv.ToString().Length > 3) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public static string Run(Action<int, string> progress)
        {
            Action<int, string> p = progress != null ? progress : delegate { };
            try
            {
                p(3, "正在结束旧版本…");
                KillByName("狼语输入法");
                KillByName("WeaselServer");

                p(8, "正在清理旧版目录…");
                CleanOldInstall();

                p(11, "正在检查文件占用…");
                // 装之前先问一遍：DLL 被宿主进程映射着的话，覆盖和改名都会失败
                string locked = ImeSetup.ProbeLocked(TargetDir);

                p(12, "正在准备安装目录…");
                if (!Directory.Exists(TargetDir)) Directory.CreateDirectory(TargetDir);

                p(16, "正在解压程序文件…");
                var asm = Assembly.GetExecutingAssembly();
                string resName = null;
                foreach (string n in asm.GetManifestResourceNames())
                {
                    if (n.EndsWith("payload.zip", StringComparison.OrdinalIgnoreCase)) { resName = n; break; }
                }
                if (resName == null) return "安装包损坏：找不到内部数据";

                string zip = Path.Combine(Path.GetTempPath(), "langyu_payload_" + Guid.NewGuid().ToString("N") + ".zip");
                using (var s = asm.GetManifestResourceStream(resName))
                using (var f = File.Create(zip))
                {
                    byte[] buf = new byte[81920];
                    int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0) f.Write(buf, 0, n);
                }

                p(24, "正在写入文件…");
                string skipped = ExtractZip(zip, TargetDir);
                try { File.Delete(zip); } catch { }

                var extra = new List<string>();
                if (skipped != null)
                {
                    string s = skipped.Length > 150 ? skipped.Substring(0, 150) + "…" : skipped;
                    extra.Add("以下文件在多次重试并登记重启替换后仍写不进去：" + s + "；请重启电脑后再运行一次本安装程序即可补齐");
                }
                if (LastZipDeferredCount > 0)
                    extra.Add("有 " + LastZipDeferredCount + " 个文件正被其他程序占用，已登记在重启后自动替换为新版（不影响本次已更新的主程序与配置）");
                if (locked != null) extra.Add("安装前检测到仍被占用的组件：" + locked);

                p(28, "正在安装输入法组件…");
                string r = ImeSetup.Install(TargetDir, ImeDir, p);
                if (!(r == "ok" || r.StartsWith("ok|"))) return r;
                string note = r.Length > 3 ? r.Substring(3) : null;
                if (extra.Count > 0)
                {
                    string ex = string.Join("；", extra.ToArray());
                    note = note == null ? ex : note + "；" + ex;
                }

                p(94, "正在创建快捷方式…");
                CreateShortcuts();

                p(96, "正在注册开机启动…");
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(
                        @"Software\Microsoft\Windows\CurrentVersion\Run", true))
                    {
                        if (k != null) k.SetValue("狼语输入法", "\"" + ExePath + "\"");
                    }
                }
                catch { }

                WriteUninstaller();
                // 「设置 → 应用」里的卸载入口 + 把上游小狼毫那一项的名字改回去，别和它抢入口
                WriteUninstallEntry();
                DetachUpstreamUninstallName();

                p(99, "正在启动狼语输入法…");
                try
                {
                    var psi = new ProcessStartInfo(ExePath);
                    psi.WorkingDirectory = TargetDir;
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                }
                catch { }

                p(100, "安装完成");
                return note == null ? "ok" : "ok|" + note;
            }
            catch (Exception ex)
            {
                return "安装失败：" + ex.Message;
            }
        }

        public static string Uninstall(Action<int, string> progress)
        {
            Action<int, string> p = progress != null ? progress : delegate { };
            try
            {
                p(10, "正在结束程序…");
                KillByName("狼语输入法");

                p(25, "正在移除输入法组件…");
                string r = ImeSetup.Uninstall(TargetDir, ImeDir, p);
                if (!(r == "ok" || r.StartsWith("ok|"))) return r;
                string note = r.Length > 3 ? r.Substring(3) : null;

                p(80, "正在清理快捷方式和开机启动…");
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(
                        @"Software\Microsoft\Windows\CurrentVersion\Run", true))
                    {
                        if (k != null) { k.DeleteValue("狼语输入法", false); k.DeleteValue("WeaselServer", false); }
                    }
                }
                catch { }
                RemoveShortcuts();

                p(90, "正在删除程序文件…");
                RemoveUninstallEntry();
                try
                {
                    // 只删自己装的东西；用户配置在 %APPDATA%，不动
                    if (Directory.Exists(TargetDir)) Directory.Delete(TargetDir, true);
                }
                catch { note = (note == null ? "" : note + "；") + "程序目录没能完全删除，可以手动删 " + TargetDir; }

                return note == null ? "ok" : "ok|" + note;
            }
            catch (Exception ex)
            {
                return "卸载失败：" + ex.Message;
            }
        }

        static void KillByName(string name)
        {
            try
            {
                foreach (var pr in Process.GetProcessesByName(name))
                {
                    try { pr.Kill(); pr.WaitForExit(2000); } catch { }
                }
            }
            catch { }
        }

        /// <summary>旧版装在 %LOCALAPPDATA%\狼语输入法，新版搬进 Program Files，这里清掉旧的那份。</summary>
        static void CleanOldInstall()
        {
            try
            {
                string old = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "狼语输入法");
                if (Directory.Exists(old) && !string.Equals(old, TargetDir, StringComparison.OrdinalIgnoreCase))
                {
                    try { Directory.Delete(old, true); } catch { }
                }
            }
            catch { }
        }

        /// <summary>
        /// 解压 payload。返回重启后仍写不进去的文件清单（null = 全部写入成功或已登记重启替换）。
        /// 覆盖顺序：直接写 → 改名挪开旧文件再写 → 暂存 .pending-new 并用 MoveFileEx 登记重启后替换。
        /// 这样 WeaselDeployer.exe / rime.dll 等被别的进程映射住时，不再「升级覆盖失败」留半新半旧状态。
        /// </summary>
        static string ExtractZip(string zip, string dir)
        {
            var skipped = new List<string>();
            int deferred = 0;
            string stagedDir = Path.Combine(Path.GetTempPath(), "langyu_staged_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagedDir);
            string rootFull = Path.GetFullPath(dir);
            if (!rootFull.EndsWith(Path.DirectorySeparatorChar.ToString())) rootFull += Path.DirectorySeparatorChar;
            try
            {
                using (var fs = File.OpenRead(zip))
                using (var za = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Read))
                {
                    foreach (var entry in za.Entries)
                    {
                        // Zip Slip 防护：路径解析后必须仍在安装目录内，否则中止
                        string full = Path.GetFullPath(Path.Combine(dir, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                            throw new Exception("安装包内含非法路径，已中止：" + entry.FullName);
                        if (entry.Name.Length == 0)
                        {
                            Directory.CreateDirectory(full);
                            continue;
                        }
                        string parent = Path.GetDirectoryName(full);
                        if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent)) Directory.CreateDirectory(parent);
                        string tmp = Path.Combine(stagedDir, Guid.NewGuid().ToString("N") + ".tmp");
                        bool done = false;
                        for (int i = 0; i < 4 && !done; i++)
                        {
                            try
                            {
                                if (i > 0) System.Threading.Thread.Sleep(300);
                                using (var es = entry.Open())
                                using (var of = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                                {
                                    byte[] buf = new byte[81920];
                                    int n;
                                    while ((n = es.Read(buf, 0, buf.Length)) > 0) of.Write(buf, 0, n);
                                }
                                // 先改名挪开旧文件（Windows 允许重命名被加载的 DLL/exe），再搬入新文件
                                if (File.Exists(full))
                                {
                                    string old = full + ".old-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                                    try { File.Move(full, old); try { File.Delete(old); } catch { } }
                                    catch { }
                                }
                                File.Copy(tmp, full, true);
                                done = true;
                            }
                            catch { }
                        }
                        if (!done)
                        {
                            // 连改名腾位都被拒时，登记重启后替换，用户重启一次即可拿到新版
                            string pending = full + ".pending-new";
                            try
                            {
                                File.Copy(tmp, pending, true);
                                if (MoveFileEx(pending, full, MOVEFILE_REPLACE_EXISTING | MOVEFILE_DELAY_UNTIL_REBOOT))
                                {
                                    deferred++;
                                    continue;
                                }
                            }
                            catch { }
                            skipped.Add(entry.FullName.Replace('/', '\\'));
                        }
                        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                    }
                }
            }
            finally
            {
                try { Directory.Delete(stagedDir, true); } catch { }
            }
            LastZipDeferredCount = deferred;
            return skipped.Count == 0 ? null : string.Join("、", skipped.ToArray());
        }

        public static int LastZipDeferredCount;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string lpExistingFileName, string lpNewFileName, int dwFlags);
        const int MOVEFILE_REPLACE_EXISTING = 1;
        const int MOVEFILE_DELAY_UNTIL_REBOOT = 4;

        static void CreateShortcuts()
        {
            try
            {
                var t = Type.GetTypeFromProgID("WScript.Shell");
                dynamic shell = Activator.CreateInstance(t);
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string sm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "狼语输入法");
                if (!Directory.Exists(sm)) Directory.CreateDirectory(sm);
                string[] targets = new string[]
                {
                    Path.Combine(desktop, "狼语输入法.lnk"),
                    Path.Combine(sm, "狼语输入法.lnk")
                };
                foreach (string lnk in targets)
                {
                    dynamic sc = shell.CreateShortcut(lnk);
                    sc.TargetPath = ExePath;
                    sc.Arguments = "--workbench";
                    sc.WorkingDirectory = TargetDir;
                    sc.IconLocation = Path.Combine(TargetDir, "langyu.ico");
                    sc.Description = "狼语输入法 · 按住快捷键说话，秒上屏";
                    sc.Save();
                }
            }
            catch { }
        }

        static void RemoveShortcuts()
        {
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string sm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "狼语输入法");
                string[] files = new string[] { Path.Combine(desktop, "狼语输入法.lnk") };
                foreach (string f in files) { try { if (File.Exists(f)) File.Delete(f); } catch { } }
                try { if (Directory.Exists(sm)) Directory.Delete(sm, true); } catch { }
            }
            catch { }
        }

        /// <summary>「设置 → 应用」里自己那一项，统一放在这个键下。</summary>
        const string OwnUninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\LangYuIME";

        /// <summary>
        /// 写自己的卸载项。
        /// 以前完全没写：用户只能翻到程序目录里找那个 .bat，而装过官方小狼毫的机器上，
        /// 「设置 → 应用」里唯一像狼语的那一项其实是上游的（点它跑的是上游卸载器，
        /// 会把 WeaselServer 和 System32\weasel.dll 一起拆掉）。
        /// </summary>
        static void WriteUninstallEntry()
        {
            try
            {
                long size = 0;
                try
                {
                    foreach (string f in Directory.GetFiles(TargetDir, "*", SearchOption.AllDirectories))
                        size += new FileInfo(f).Length;
                }
                catch { }
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = hklm.CreateSubKey(OwnUninstallKey, true))
                {
                    if (k == null) return;
                    k.SetValue("DisplayName", "狼语输入法");
                    k.SetValue("DisplayVersion", AppVersion);
                    k.SetValue("Publisher", "EffiSmith");
                    k.SetValue("InstallLocation", TargetDir);
                    k.SetValue("DisplayIcon", Path.Combine(TargetDir, "langyu.ico"));
                    k.SetValue("UninstallString", "\"" + UninstExe + "\" /uninstall");
                    k.SetValue("QuietUninstallString", "\"" + UninstExe + "\" /uninstall /S");
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    if (size > 0) k.SetValue("EstimatedSize", (int)(size / 1024), RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        static void RemoveUninstallEntry()
        {
            foreach (var view in new RegistryView[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                        hklm.DeleteSubKeyTree(OwnUninstallKey, false);
                }
                catch { }
            }
        }

        /// <summary>
        /// 装过官方小狼毫的机器：它自己的卸载项 DisplayName 被品牌化脚本改成了「狼语输入法」。
        /// 那不是我们的项（Publisher 是上游的、UninstallString 指向 Rime 目录），
        /// 名字改回「小狼毫」，别让用户点了以后把输入法本体拆坏。
        /// </summary>
        static void DetachUpstreamUninstallName()
        {
            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = hklm.OpenSubKey(
                    @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Weasel", true))
                {
                    if (k == null) return;
                    string name = Convert.ToString(k.GetValue("DisplayName"));
                    string pub = Convert.ToString(k.GetValue("Publisher"));
                    if (string.IsNullOrEmpty(name)) return;
                    if (name.IndexOf("狼语", StringComparison.Ordinal) < 0) return;
                    if (pub != null && pub.IndexOf("EffiSmith", StringComparison.OrdinalIgnoreCase) >= 0) return;
                    k.SetValue("DisplayName", "小狼毫");
                }
            }
            catch { }
        }

        static void WriteUninstaller()
        {
            try
            {
                // 把安装程序复制一份当卸载器：它认 /uninstall，会自己提权
                try { File.Copy(Application.ExecutablePath, UninstExe, true); } catch { }

                string bat = Path.Combine(TargetDir, "卸载狼语输入法.bat");
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("@echo off");
                sb.AppendLine("chcp 65001 >nul");
                sb.AppendLine("echo 正在卸载狼语输入法，会弹一次管理员确认…");
                sb.AppendLine("copy /y \"" + UninstExe + "\" \"%TEMP%\\langyu_uninst.exe\" >nul");
                sb.AppendLine("powershell -NoProfile -ExecutionPolicy Bypass -Command \"Start-Process '%TEMP%\\langyu_uninst.exe' -ArgumentList '/uninstall' -Verb RunAs -Wait\"");
                sb.AppendLine("echo 卸载流程已结束。");
                sb.AppendLine("pause");
                File.WriteAllText(bat, sb.ToString(), System.Text.Encoding.UTF8);
            }
            catch { }
        }
    }

    // ── 自绘小控件：圆角卡片 / 圆角按钮 / 细进度条 ─────────────────────────
    static class Gfx
    {
        public static GraphicsPath Round(Rectangle r, int rad)
        {
            var p = new GraphicsPath();
            if (rad <= 0) { p.AddRectangle(r); return p; }
            int d = rad * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    class Card : Panel
    {
        public Color Fill = Color.FromArgb(247, 248, 251);
        public int R = 12;
        public Card()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                     | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.White;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.White);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = Gfx.Round(new Rectangle(0, 0, Width - 1, Height - 1), R))
            using (var b = new SolidBrush(Fill))
                e.Graphics.FillPath(b, p);
        }
    }

    class RoundBtn : Button
    {
        public Color Fill = Color.FromArgb(77, 107, 254);
        public Color Hover = Color.FromArgb(64, 92, 232);
        public Color TextColor = Color.White;
        public int R = 10;
        bool hot;
        public RoundBtn()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                     | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            FlatAppearance.BorderColor = Color.White;
            BackColor = Color.White;
            UseVisualStyleBackColor = false;
        }
        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color face = !Enabled ? Color.FromArgb(203, 208, 218) : (hot ? Hover : Fill);
            using (var p = Gfx.Round(new Rectangle(0, 0, Width - 1, Height - 1), R))
            using (var b = new SolidBrush(face))
                e.Graphics.FillPath(b, p);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, TextColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    class SlimBar : Control
    {
        int _v;
        public int Value
        {
            get { return _v; }
            set { int n = value; if (n < 0) n = 0; if (n > 100) n = 100; _v = n; Invalidate(); }
        }
        public SlimBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                     | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.White;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.White);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int h = 6, y = (Height - h) / 2;
            using (var bp = Gfx.Round(new Rectangle(0, y, Width, h), h / 2))
            using (var bb = new SolidBrush(Color.FromArgb(233, 236, 243)))
                e.Graphics.FillPath(bb, bp);
            int w = (int)((Width - 2) * (_v / 100.0));
            if (w > 4)
            {
                using (var fp = Gfx.Round(new Rectangle(1, y, w, h), h / 2))
                using (var fb = new SolidBrush(Color.FromArgb(77, 107, 254)))
                    e.Graphics.FillPath(fb, fp);
            }
        }
    }

    class SetupForm : Form
    {
        readonly Label lTitle = new Label();
        readonly Label lInfo = new Label();
        readonly SlimBar bar = new SlimBar();
        readonly RoundBtn btnGo = new RoundBtn();
        readonly RoundBtn btnClose = new RoundBtn();
        readonly Label lHint = new Label();

        public SetupForm()
        {
            Text = "狼语输入法 安装程序";
            try { this.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(600, 430);
            BackColor = Color.White;
            Font = new Font("Microsoft YaHei UI", 9F);
            DoubleBuffered = true;
            // 关掉 WinForms 自动缩放，改在构造末尾按真实 DPI 手动 Scale 一次
            AutoScaleMode = AutoScaleMode.None;

            // 品牌区：图标 + 名称 + 版本
            var logo = new PictureBox();
            logo.SizeMode = PictureBoxSizeMode.Zoom;
            logo.BackColor = Color.Transparent;
            logo.SetBounds(32, 30, 50, 50);
            try { if (Icon != null) logo.Image = Icon.ToBitmap(); } catch { }

            lTitle.Text = "狼语输入法";
            lTitle.Font = new Font("Microsoft YaHei UI", 22F, FontStyle.Bold);
            lTitle.ForeColor = Color.FromArgb(16, 20, 36);
            lTitle.BackColor = Color.Transparent;
            lTitle.SetBounds(96, 30, 300, 34);

            var ver = new Label();
            ver.Text = "v" + Installer.AppVersion + " · GNU GPL v3";
            ver.Font = new Font("Microsoft YaHei UI", 8.5F);
            ver.ForeColor = Color.FromArgb(152, 160, 176);
            ver.BackColor = Color.Transparent;
            ver.SetBounds(98, 64, 240, 18);

            var sub = new Label();
            sub.Text = "按住快捷键说话，松开就上屏 —— 同时也是一个能打拼音的中文输入法";
            sub.Font = new Font("Microsoft YaHei UI", 9.5F);
            sub.ForeColor = Color.FromArgb(120, 128, 145);
            sub.BackColor = Color.Transparent;
            sub.SetBounds(32, 98, 540, 22);

            // 三条要点卡片
            var card = new Card();
            card.SetBounds(32, 132, 536, 112);
            string[] pts = new string[] {
                "①   装到 C:\\Program Files\\狼语输入法（约 54 MB，含 27 MB 词库）",
                "②   装完在 Win+Space 里选「狼语输入法」，直接打拼音",
                "③   安装需要管理员授权，会弹一次确认"
            };
            for (int i = 0; i < pts.Length; i++)
            {
                var pl = new Label();
                pl.Text = pts[i];
                pl.Font = new Font("Microsoft YaHei UI", 9.5F);
                pl.ForeColor = Color.FromArgb(58, 66, 84);
                pl.BackColor = Color.Transparent;
                pl.SetBounds(18, 12 + i * 32, 500, 24);
                card.Controls.Add(pl);
            }

            // 安装状态与进度
            lInfo.Text = "";
            lInfo.ForeColor = Color.FromArgb(90, 100, 120);
            lInfo.BackColor = Color.Transparent;
            lInfo.SetBounds(32, 248, 536, 22);
            bar.SetBounds(32, 274, 536, 14);
            lHint.Text = "";
            lHint.ForeColor = Color.FromArgb(120, 128, 145);
            lHint.BackColor = Color.Transparent;
            lHint.SetBounds(32, 294, 536, 22);

            // 按钮
            btnGo.Text = "开始安装";
            btnGo.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            btnGo.SetBounds(32, 338, 152, 44);
            btnGo.Click += OnInstallClick;

            btnClose.Text = "退出";
            btnClose.Font = new Font("Microsoft YaHei UI", 9.5F);
            btnClose.Fill = Color.FromArgb(244, 246, 251);
            btnClose.Hover = Color.FromArgb(232, 235, 244);
            btnClose.TextColor = Color.FromArgb(90, 100, 120);
            btnClose.SetBounds(196, 338, 96, 44);
            btnClose.Click += delegate { Close(); };

            // 法务
            var legal = new Label();
            legal.Text = "基于 小狼毫 / Weasel（Rime）改造 · GNU GPL v3 发布 · 不提供任何担保\n" +
                         "安装目录内附 LICENSE 与 NOTICE.md，源码随安装包提供";
            legal.Font = new Font("Microsoft YaHei UI", 8F);
            legal.ForeColor = Color.FromArgb(162, 170, 184);
            legal.BackColor = Color.Transparent;
            legal.SetBounds(32, 392, 536, 32);

            Controls.AddRange(new Control[] { logo, lTitle, ver, sub, card, lInfo, bar, lHint, btnGo, btnClose, legal });

            // 上面全部按 96 DPI 布置，这里按这台屏的真实缩放整体放大一次（200% 屏 → 2.0）
            try
            {
                using (var g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    float s = g.DpiX / 96f;
                    if (s > 1.01f || s < 0.99f) Scale(new SizeF(s, s));
                }
            }
            catch { }
        }

        void StartInstall()
        {
            if (!Installer.WebView2Ready())
            {
                var r = MessageBox.Show(this,
                    "这台电脑还没有 WebView2 运行时（微软的网页组件），狼语输入法的界面需要它。\n\n" +
                    "点“是”我去打开微软官方下载页，装完再回来点开始安装。\n" +
                    "也可以先装：语音输入照常能用，工作台界面暂时打不开，事后再补这个运行时就行。",
                    "缺少 WebView2 运行时", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Information);
                if (r == DialogResult.Yes)
                {
                    try { Process.Start("https://go.microsoft.com/fwlink/p/?LinkId=2124703"); }
                    catch { }
                    return;
                }
                if (r == DialogResult.Cancel) return;
            }

            btnGo.Enabled = false;
            btnClose.Enabled = false;
            lInfo.Text = "正在安装，请稍等（首次要生成词库，可能一两分钟）…";

            var th = new Thread(delegate()
            {
                string result = Installer.Run(delegate(int pct, string msg)
                {
                    try
                    {
                        BeginInvoke(new Action(delegate()
                        {
                            bar.Value = Math.Min(100, pct);
                            lHint.Text = msg;
                        }));
                    }
                    catch { }
                });
                try
                {
                    BeginInvoke(new Action(delegate()
                    {
                        bool ok = result == "ok" || result.StartsWith("ok|");
                        if (ok)
                        {
                            bar.Value = 100;
                            lHint.Text = "安装完成";
                            string extra = result.Length > 3 ? "\n\n提示：" + result.Substring(3) : "";
                            lInfo.Text = "装好了（狼语已放到输入法方案第一位）。\n" +
                                         "① 按 Win+Space（或点任务栏右下角）切到“狼语输入法”就能打拼音；\n" +
                                         "② 在任何输入框里按一下右 Alt 说一句，说完再按一下就上屏；\n" +
                                         "③ 桌面点“狼语输入法”打开工作台调设置、换皮肤；输入法图标右击只保留“重新部署”。" +
                                         extra;
                            btnGo.Text = "完成";
                            btnGo.Enabled = true;
                            btnClose.Enabled = true;
                            btnGo.Click -= OnInstallClick;
                            btnGo.Click += OnFinishClick;
                        }
                        else
                        {
                            lInfo.Text = result;
                            lHint.Text = "";
                            btnGo.Text = "重试";
                            btnGo.Enabled = true;
                            btnClose.Enabled = true;
                            btnGo.Click -= OnFinishClick;
                            btnGo.Click += OnInstallClick;
                        }
                    }));
                }
                catch { }
            });
            th.IsBackground = true;
            th.Start();
        }

        void OnInstallClick(object sender, EventArgs e)
        {
            StartInstall();
        }

        void OnFinishClick(object sender, EventArgs e)
        {
            try
            {
                var psi = new ProcessStartInfo(Installer.ExePath);
                psi.WorkingDirectory = Installer.TargetDir;
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch { }
            Close();
        }
    }
}
