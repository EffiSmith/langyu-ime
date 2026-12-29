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
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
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
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (silent)
            {
                string msg = Installer.Run(null);
                Console.WriteLine(msg);
                return;
            }
            Application.Run(new SetupForm());
        }
    }

    static class Installer
    {
        public static string TargetDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "狼语输入法");
            }
        }

        public static string ExePath { get { return Path.Combine(TargetDir, "狼语输入法.exe"); } }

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
                p(5, "正在结束旧版本…");
                try
                {
                    foreach (var pr in Process.GetProcessesByName("狼语输入法"))
                    {
                        try { pr.Kill(); pr.WaitForExit(1500); } catch { }
                    }
                }
                catch { }

                p(15, "正在准备安装目录…");
                if (!Directory.Exists(TargetDir)) Directory.CreateDirectory(TargetDir);

                p(30, "正在解压程序文件…");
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

                p(55, "正在写入文件…");
                ExtractZip(zip, TargetDir);
                try { File.Delete(zip); } catch { }

                p(75, "正在创建快捷方式…");
                CreateShortcuts();

                p(88, "正在注册开机启动…");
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

                p(100, "安装完成");
                return "ok";
            }
            catch (Exception ex)
            {
                return "安装失败：" + ex.Message;
            }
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

        static void WriteUninstaller()
        {
            try
            {
                string bat = Path.Combine(TargetDir, "卸载狼语输入法.bat");
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("@echo off");
                sb.AppendLine("chcp 65001 >nul");
                sb.AppendLine("echo 正在卸载狼语输入法…");
                sb.AppendLine("taskkill /f /im \"狼语输入法.exe\" >nul 2>nul");
                sb.AppendLine("reg delete \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run\" /v \"狼语输入法\" /f >nul 2>nul");
                sb.AppendLine("del /f /q \"%USERPROFILE%\\Desktop\\狼语输入法.lnk\" >nul 2>nul");
                sb.AppendLine("del /f /q \"%APPDATA%\\Microsoft\\Windows\\Start Menu\\Programs\\狼语输入法\\狼语输入法.lnk\" >nul 2>nul");
                sb.AppendLine("rd /s /q \"%APPDATA%\\Microsoft\\Windows\\Start Menu\\Programs\\狼语输入法\" >nul 2>nul");
                sb.AppendLine("cd /d \"%TEMP%\"");
                sb.AppendLine("rd /s /q \"" + TargetDir + "\" >nul 2>nul");
                sb.AppendLine("echo 已卸载（配置和历史保留在 %APPDATA%\\狼语输入法，如需彻底清除请手动删除）");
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
            ClientSize = new Size(520, 300);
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

            lInfo.Text = "点开始安装，会装到当前账户下，不需要管理员权限。";
            lInfo.ForeColor = Color.FromArgb(90, 100, 120);
            lInfo.SetBounds(36, 108, 450, 24);

            bar.SetBounds(36, 138, 448, 8);
            bar.Style = ProgressBarStyle.Continuous;

            lHint.Text = "";
            lHint.ForeColor = Color.FromArgb(120, 128, 145);
            lHint.SetBounds(36, 152, 448, 24);

            btnGo.Text = "开始安装";
            btnGo.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            btnGo.ForeColor = Color.White;
            btnGo.BackColor = Color.FromArgb(77, 107, 254);
            btnGo.FlatStyle = FlatStyle.Flat;
            btnGo.FlatAppearance.BorderSize = 0;
            btnGo.SetBounds(36, 200, 150, 42);
            btnGo.Click += delegate { StartInstall(); };

            btnClose.Text = "退出";
            btnClose.ForeColor = Color.FromArgb(90, 100, 120);
            btnClose.BackColor = Color.FromArgb(244, 246, 251);
            btnClose.FlatStyle = FlatStyle.Flat;
            btnClose.FlatAppearance.BorderSize = 0;
            btnClose.SetBounds(198, 200, 90, 42);
            btnClose.Click += delegate { Close(); };

            Controls.AddRange(new Control[] { lTitle, sub, lInfo, bar, lHint, btnGo, btnClose });

            var legal = new Label();
            legal.Text = "本程序基于 小狼毫 / Weasel（Rime）改造，依 GNU GPL v3 发布，不提供任何担保。\n" +
                         "安装目录内附 LICENSE 与 NOTICE.md，源码随安装包提供。";
            legal.Font = new Font("Microsoft YaHei UI", 8F);
            legal.ForeColor = Color.FromArgb(150, 158, 172);
            legal.SetBounds(36, 254, 460, 34);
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
            lInfo.Text = "正在安装，请稍等…";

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
                        if (result == "ok")
                        {
                            bar.Value = 100;
                            lHint.Text = "安装完成，马上启动";
                            lInfo.Text = "以后在桌面、开始菜单点“狼语输入法”就能打开工作台；\n" +
                                         "在任何输入框里按一下 Alt（左边右边都行）说一句，说完再按一下就上屏；\n" +
                                         "不想说了点浮条上的「停止」，浮条可以拖到顺手的地方，位置会记住。";
                            btnGo.Text = "完成";
                            btnGo.Enabled = true;
                            btnClose.Enabled = true;
                            btnGo.Click -= OnGoClick;
                            btnGo.Click += OnGoClick;
                        }
                        else
                        {
                            lInfo.Text = result;
                            lHint.Text = "";
                            btnGo.Enabled = true;
                            btnClose.Enabled = true;
                        }
                    }));
                }
                catch { }
            });
            th.IsBackground = true;
            th.Start();
        }

        void OnGoClick(object sender, EventArgs e)
        {
            try { Process.Start(Installer.ExePath, "--workbench"); }
            catch { }
            Close();
        }
    }
}
