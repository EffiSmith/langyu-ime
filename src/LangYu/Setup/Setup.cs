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
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LangYuSetup
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool silent = Array.IndexOf(args, "/S") >= 0;
            bool uninstall = Array.IndexOf(args, "/uninstall") >= 0;

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 装输入法要写 System32 和 HKLM，必须是管理员；不是就以管理员身份重启自己
            if (!IsAdmin())
            {
                if (Elevate(silent, uninstall)) return;
                if (!silent)
                {
                    MessageBox.Show(
                        "安装狼语输入法需要管理员权限。\n\n" +
                        "刚才的授权被取消了，安装没有进行。需要安装时再双击一次就好。",
                        "狼语输入法", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return;
            }

            if (uninstall)
            {
                string r = Installer.Uninstall(null);
                if (silent) Console.WriteLine(r);
                else
                {
                    MessageBox.Show(
                        r == "ok" || r.StartsWith("ok|")
                            ? "狼语输入法已卸载。\n\n你的设置和识别历史还在 %APPDATA%\\狼语输入法 里，\n要彻底清除可以自己删掉这个文件夹。"
                            : r,
                        "狼语输入法 卸载", MessageBoxButtons.OK,
                        r.StartsWith("ok") ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                }
                return;
            }

            if (silent)
            {
                Console.WriteLine(Installer.Run(null));
                return;
            }
            Application.Run(new SetupForm());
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

        static bool Elevate(bool silent, bool uninstall)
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
                Process.Start(psi);
                return true;
            }
            catch { return false; }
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

        public static bool WebView2Ready()
        {
            string[] keys = new string[]
            {
                @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}",
                @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"
            };
            foreach (string k in keys)
            {
                try
                {
                    using (var rk = Registry.LocalMachine.OpenSubKey(k))
                    {
                        if (rk != null)
                        {
                            object pv = rk.GetValue("pv");
                            if (pv != null && pv.ToString().Length > 3) return true;
                        }
                    }
                }
                catch { }
            }
            try
            {
                string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    @"Microsoft\EdgeWebView\Application");
                if (Directory.Exists(p) && Directory.GetDirectories(p).Length > 0) return true;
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
                ExtractZip(zip, TargetDir);
                try { File.Delete(zip); } catch { }

                p(28, "正在安装输入法组件…");
                string r = ImeSetup.Install(TargetDir, ImeDir, p);
                if (!(r == "ok" || r.StartsWith("ok|"))) return r;
                string note = r.Length > 3 ? r.Substring(3) : null;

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

        static void ExtractZip(string zip, string dir)
        {
            // .NET Framework 自带 ZipArchive 在 System.IO.Compression 里，避免依赖 ZipFile
            string rootFull = Path.GetFullPath(dir);
            if (!rootFull.EndsWith(Path.DirectorySeparatorChar.ToString())) rootFull += Path.DirectorySeparatorChar;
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
                    using (var es = entry.Open())
                    using (var of = File.Create(full))
                    {
                        byte[] buf = new byte[81920];
                        int n;
                        while ((n = es.Read(buf, 0, buf.Length)) > 0) of.Write(buf, 0, n);
                    }
                }
            }
        }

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

    class SetupForm : Form
    {
        readonly Label lTitle = new Label();
        readonly Label lInfo = new Label();
        readonly ProgressBar bar = new ProgressBar();
        readonly Button btnGo = new Button();
        readonly Button btnClose = new Button();
        readonly Label lHint = new Label();

        public SetupForm()
        {
            Text = "狼语输入法 安装程序";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(520, 320);
            BackColor = Color.White;
            Font = new Font("Microsoft YaHei UI", 9F);

            lTitle.Text = "狼语输入法";
            lTitle.Font = new Font("Microsoft YaHei UI", 20F, FontStyle.Bold);
            lTitle.ForeColor = Color.FromArgb(16, 20, 36);
            lTitle.SetBounds(34, 30, 300, 40);

            var sub = new Label();
            sub.Text = "按住快捷键说话，松开就上屏";
            sub.Font = new Font("Microsoft YaHei UI", 9.5F);
            sub.ForeColor = Color.FromArgb(120, 128, 145);
            sub.SetBounds(36, 72, 380, 24);

            lInfo.Text = "会装到 C:\\Program Files\\狼语输入法，装完在 Win+Space 里能选到“狼语输入法”打拼音。\n" +
                         "需要管理员授权，会弹一次确认。";
            lInfo.ForeColor = Color.FromArgb(90, 100, 120);
            lInfo.SetBounds(36, 104, 450, 44);

            bar.SetBounds(36, 156, 448, 8);
            bar.Style = ProgressBarStyle.Continuous;

            lHint.Text = "";
            lHint.ForeColor = Color.FromArgb(120, 128, 145);
            lHint.SetBounds(36, 170, 448, 24);

            btnGo.Text = "开始安装";
            btnGo.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            btnGo.ForeColor = Color.White;
            btnGo.BackColor = Color.FromArgb(77, 107, 254);
            btnGo.FlatStyle = FlatStyle.Flat;
            btnGo.FlatAppearance.BorderSize = 0;
            btnGo.SetBounds(36, 208, 150, 42);
            btnGo.Click += OnInstallClick;

            btnClose.Text = "退出";
            btnClose.ForeColor = Color.FromArgb(90, 100, 120);
            btnClose.BackColor = Color.FromArgb(244, 246, 251);
            btnClose.FlatStyle = FlatStyle.Flat;
            btnClose.FlatAppearance.BorderSize = 0;
            btnClose.SetBounds(198, 208, 90, 42);
            btnClose.Click += delegate { Close(); };

            Controls.AddRange(new Control[] { lTitle, sub, lInfo, bar, lHint, btnGo, btnClose });

            var legal = new Label();
            legal.Text = "本程序基于 小狼毫 / Weasel（Rime）改造，依 GNU GPL v3 发布，不提供任何担保。\n" +
                         "安装目录内附 LICENSE 与 NOTICE.md，源码随安装包提供。";
            legal.Font = new Font("Microsoft YaHei UI", 8F);
            legal.ForeColor = Color.FromArgb(150, 158, 172);
            legal.SetBounds(36, 264, 460, 34);
            Controls.Add(legal);
        }

        void StartInstall()
        {
            if (!Installer.WebView2Ready())
            {
                var r = MessageBox.Show(this,
                    "这台电脑还没有 WebView2 运行时（微软的网页组件），狼语输入法的界面需要它。\n\n" +
                    "点“是”我去打开微软官方下载页，装完再回来点开始安装。\n" +
                    "也可以先装，界面会退回到旧版样式。",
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
                            string extra = result.Length > 3 ? "\n\n⚠ " + result.Substring(3) : "";
                            lInfo.Text = "装好了。\n" +
                                         "① 按 Win+Space（或点任务栏右下角）切到“狼语输入法”就能打拼音；\n" +
                                         "② 在任何输入框里按一下右 Alt 说一句，说完再按一下就上屏；\n" +
                                         "③ 桌面点“狼语输入法”可以打开工作台调设置。" +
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
