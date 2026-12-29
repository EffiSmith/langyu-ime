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
using System.Runtime.InteropServices;

namespace LangYu
{
    // ===== 场景感知层 =====
    // 说话时先判断用户正在哪个应用里，不同应用用不同的标点与输出策略。
    // 这是狼语输入法区别于普通语音工具的地方：不是一个固定行为，而是跟着场景走。
    enum Scene
    {
        Chat,      // 聊天 / 即时通讯
        Workload,  // 业务后台：工单、订单、审批这类系统
        Code,      // 编辑器 / IDE
        Terminal,  // 命令行 / 终端
        Document,  // 文档 / 表格
        Mail,      // 邮件
        Other
    }

    static class AppProfile
    {
        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder sb, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowTextW(IntPtr hWnd, System.Text.StringBuilder sb, int n);
        // 取进程名走 kernel32：比 Process.GetProcessById 轻一个数量级（后者每次 5-7ms）
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, System.Text.StringBuilder sb, ref uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr h);

        // pid → 进程名 缓存。进程名在进程生命周期内不会变，同一个 pid 只查一次。
        static readonly System.Collections.Generic.Dictionary<int, string> pidNames =
            new System.Collections.Generic.Dictionary<int, string>();

        static string ImageNameOf(int pid)
        {
            string v;
            if (pidNames.TryGetValue(pid, out v)) return v;
            string name = "";
            IntPtr h = OpenProcess(0x1000, false, (uint)pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (h != IntPtr.Zero)
            {
                try
                {
                    var sb = new System.Text.StringBuilder(1024);
                    uint sz = 1024;
                    if (QueryFullProcessImageNameW(h, 0, sb, ref sz))
                    {
                        string full = sb.ToString();
                        int i = full.LastIndexOf('\\');
                        name = (i >= 0) ? full.Substring(i + 1) : full;
                        if (name.Length > 4 && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            name = name.Substring(0, name.Length - 4);
                        name = name.ToLowerInvariant();
                    }
                }
                catch { }
                finally { try { CloseHandle(h); } catch { } }
            }
            if (name.Length == 0)
            {
                // 少数受保护进程拿不到路径，退回 .NET 口径（会慢，但只发生一次）
                try { using (var pr = Process.GetProcessById(pid)) name = (pr.ProcessName ?? "").ToLowerInvariant(); }
                catch { return ""; }
            }
            if (pidNames.Count > 256) pidNames.Clear();
            pidNames[pid] = name;
            return name;
        }

        public static string ForegroundProcess()
        {
            try
            {
                uint pid;
                IntPtr h = GetForegroundWindow();
                if (h == IntPtr.Zero) return "";
                GetWindowThreadProcessId(h, out pid);
                if (pid == 0) return "";
                return ImageNameOf((int)pid);
            }
            catch { return ""; }
        }

        // 只取窗口类名，不碰标题：判断「浏览器 / 聊天窗口 / 自绘应用」够用，不涉及内容
        public static string ForegroundClass()
        {
            try
            {
                IntPtr h = GetForegroundWindow();
                if (h == IntPtr.Zero) return "";
                var sb = new System.Text.StringBuilder(256);
                GetClassName(h, sb, 256);
                return sb.ToString().ToLowerInvariant();
            }
            catch { return ""; }
        }

        public static Scene Detect(string proc)
        {
            if (string.IsNullOrEmpty(proc)) return Scene.Other;
            // 业务后台优先判断：这类系统的会话窗口标题里也带「消息」，不能当成聊天
            if (Match(proc, "wms", "tms", "erp", "crm", "sap", "oa", "srm"))
                return Scene.Workload;
            if (Match(proc, "wechat", "weixin", "qq", "dingtalk", "feishu", "lark", "telegram",
                             "whatsapp", "wxwork", "wework", "slack", "discord"))
                return Scene.Chat;
            if (Match(proc, "code", "devenv", "qoder", "cursor", "atomcode", "sublime_text",
                             "notepad++", "idea64", "pycharm64", "webstorm64", "goland64", "rider64",
                             "android studio", "xcode"))
                return Scene.Code;
            if (Match(proc, "windowsterminal", "powershell", "pwsh", "cmd", "conhost", "putty",
                             "mobaxterm", "wt", "alacritty", "wezterm"))
                return Scene.Terminal;
            if (proc == "et") return Scene.Document;   // WPS 表格的进程名就叫 et；子串匹配会把一堆进程误判成文档
            if (Match(proc, "winword", "wps", "excel", "powerpnt", "wpp", "notepad",
                             "onenote", "acrobat", "acrord32", "typora", "obsidian",
                             "ksomisc", "ksolaunch", "wpspdf", "wpscloudsvr"))
                return Scene.Document;
            if (Match(proc, "outlook", "foxmail", "thunderbird", "hiri"))
                return Scene.Mail;
            return Scene.Other;
        }

        static bool Match(string proc, params string[] names)
        {
            foreach (string n in names)
                if (proc == n || proc.IndexOf(n, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        // ===== 第二档：标题闸门（L1，只答是/否）=====
        // 只在函数内部读一次窗口标题，做白名单匹配，然后立刻丢弃。
        // 对外只返回两样东西：命中的是哪个场景、命中的是白名单里的哪个词。
        // 标题原文不出这个函数，不写日志、不落盘、不进任何变量。

        static readonly string[] T_MAIL = new string[] {
            "收件箱", "写信", "草稿箱", "已发送", "re:", "fw:", "答复:" };
        static readonly string[] T_FILEDOC = new string[] {
            ".xlsx", ".xls", ".docx", ".pptx", ".ppt", ".csv", ".pdf",
            ".txt", ".md", ".wps" };
        static readonly string[] T_FILECODE = new string[] {
            ".tsx", ".jsx", ".py", ".cs", ".java", ".json", ".yaml", ".yml",
            ".sql", ".html", ".css", ".js", ".ts", ".cpp" };
        static readonly string[] T_CHAT = new string[] {
            "会话", "聊天", "群聊", "消息", "通讯录", "群成员" };
        static readonly string[] T_WORKLOAD = new string[] {
            "工单", "订单", "审批", "报销", "合同", "发票", "库存", "排期", "项目", "客户",
            "预算", "结算", "采购", "入库", "出库", "对账", "复核", "异常", "超时", "拦截",
            "派单", "接单", "催办", "退款", "售后" };

        // 返回标题给出的场景判断；Scene.Other 表示"标题没意见，按进程名走"
        // hit 只回传白名单里的那个词，不含标题任何其他内容
        public static Scene TitleScene(out string hit)
        {
            hit = "";
            try
            {
                IntPtr h = GetForegroundWindow();
                if (h == IntPtr.Zero) return Scene.Other;
                var sb = new System.Text.StringBuilder(512);
                int n = GetWindowTextW(h, sb, 512);
                if (n <= 0) return Scene.Other;
                Scene s = MatchTitle(sb.ToString(), out hit);
                sb = null;   // 到此为止，标题不再被引用
                return s;
            }
            catch { return Scene.Other; }
        }

        // 纯匹配函数，不碰任何窗口，方便单独验证规则
        internal static Scene MatchTitle(string title, out string hit)
        {
            hit = "";
            if (string.IsNullOrEmpty(title)) return Scene.Other;
            string t = title.ToLowerInvariant();
            Scene s = Scene.Other;
            string m;
            // 扩展名是最硬的信号，先看
            if ((m = FindIn(t, T_MAIL)) != null) { hit = m; s = Scene.Mail; }
            else if ((m = FindIn(t, T_FILECODE)) != null) { hit = m; s = Scene.Code; }
            else if ((m = FindIn(t, T_FILEDOC)) != null) { hit = m; s = Scene.Document; }
            else if ((m = FindIn(t, T_WORKLOAD)) != null) { hit = m; s = Scene.Workload; }
            else if ((m = FindIn(t, T_CHAT)) != null) { hit = m; s = Scene.Chat; }
            return s;
        }

        static string FindIn(string text, string[] words)
        {
            foreach (string w in words)
                if (text.IndexOf(w, StringComparison.Ordinal) >= 0) return w;
            return null;
        }

        public static string Name(Scene s)
        {
            switch (s)
            {
                case Scene.Chat: return "聊天";
                case Scene.Workload: return "工单系统";
                case Scene.Code: return "代码编辑器";
                case Scene.Terminal: return "终端";
                case Scene.Document: return "文档";
                case Scene.Mail: return "邮件";
                default: return "其他应用";
            }
        }

        // 代码与终端里说话，通常是在写注释或命令，不该硬塞中文句号
        public static bool WantsPunctuation(Scene s)
        {
            return s == Scene.Chat || s == Scene.Document || s == Scene.Mail
                || s == Scene.Other || s == Scene.Workload;
        }

        // 场景专属热词：在这些应用里说话，优先喂对应的专有名词，识别明显更稳
        public static string[] SceneHotwords(Scene s)
        {
            switch (s)
            {
                case Scene.Workload:
                    return new string[] { "会议", "方案", "确认", "截止", "排期", "复盘",
                                          "需求", "上线", "审批", "报销", "合同", "发票",
                                          "预算", "客户", "项目", "对接人", "工单编号", "异常处理" };
                case Scene.Code:
                    return new string[] { "函数", "变量", "接口", "编译", "报错", "日志", "分支", "提交", "部署" };
                case Scene.Terminal:
                    return new string[] { "ls", "cd", "git", "npm", "docker", "reboot" };
                case Scene.Chat:
                    return new string[] { "收到", "稍等", "麻烦", "辛苦", "已经处理" };
                default:
                    return new string[0];
            }
        }
    }
}
