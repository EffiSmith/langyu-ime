// -----------------------------------------------------------------------------
//  狼语输入法 (LangYu) — WeaselDeployer 桩程序
//  Copyright (C) 2026 EffiSmith — GNU GPL v3
//
//  安装目录 ime\WeaselDeployer.exe 就是这个桩。上游小狼毫里同名程序是品牌化的
//  设置界面，双击它会弹出一个和小狼毫风格的窗口，与本产品界面不一致。
//  这里用一个小程序接管「用户双击部署器」这个入口：
//    · 不带参数      → 打开狼语工作台的「输入法」页
//    · 带 /deploy    → 转交给真正的部署器 WeaselDeployer.console.exe（上游原版，
//                      只用于命令行部署，其窗口不会被用户看到）
//  本文件是狼语自己的代码，随源码包完整提供，可由 build.ps1 直接编译。
// -----------------------------------------------------------------------------
using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace LangYuTools
{
    static class WeaselDeployerStub
    {
        [STAThread]
        static int Main(string[] args)
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;

            bool wantsDeploy = false;
            foreach (string a in args)
            {
                string s = (a ?? "").Trim().ToLowerInvariant();
                if (s == "/deploy" || s == "-deploy" || s == "--deploy") { wantsDeploy = true; }
            }

            // /deploy：转交真正的部署器，等它跑完，把退出码原样传回去
            if (wantsDeploy)
            {
                string real = Path.Combine(dir, "WeaselDeployer.console.exe");
                if (!File.Exists(real))
                {
                    MessageBox.Show("找不到输入法部署器：" + real + "\n\n请重新安装狼语输入法。",
                        "狼语输入法", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 2;
                }
                try
                {
                    var psi = new ProcessStartInfo(real);
                    psi.WorkingDirectory = dir;
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    psi.Arguments = "/deploy";
                    using (var pr = Process.Start(psi))
                    {
                        if (pr == null) return 3;
                        pr.WaitForExit(180000);
                        return pr.HasExited ? pr.ExitCode : 0;
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show("调用输入法部署器失败：" + ex.Message,
                        "狼语输入法", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 3;
                }
            }

            // 普通双击：打开工作台的「输入法」页（页序号见 workbench.html 的 p0–p5）
            string app = Path.Combine(dir, "..", "狼语输入法.exe");
            try { app = Path.GetFullPath(app); } catch { }
            if (!File.Exists(app))
            {
                MessageBox.Show("找不到主程序：" + app + "\n\n请重新安装狼语输入法。",
                    "狼语输入法", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 2;
            }
            try
            {
                var psi = new ProcessStartInfo(app);
                psi.WorkingDirectory = Path.GetDirectoryName(app);
                psi.Arguments = "--workbench --page 4";
                psi.UseShellExecute = true;
                Process.Start(psi);
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show("打开工作台失败：" + ex.Message,
                    "狼语输入法", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 3;
            }
        }
    }
}
