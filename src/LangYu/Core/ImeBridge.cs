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
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace LangYu
{
    // 一套候选窗配色（对应 Rime 的 preset_color_schemes 条目）
    class SkinDef
    {
        public string Id, Name, Note;
        public string Back, Border, Shadow, Text, Label, Comment;
        public string HiliteText, HiliteBack, HiliteCandBack, HiliteCandText, HiliteCandLabel, HiliteComment;

        public SkinDef(string id, string name, string note,
                       string back, string border, string shadow,
                       string text, string label, string comment,
                       string hiliteBack, string hiliteText,
                       string hiliteCandBack, string hiliteCandText,
                       string hiliteCandLabel, string hiliteComment)
        {
            Id = id; Name = name; Note = note;
            Back = back; Border = border; Shadow = shadow;
            Text = text; Label = label; Comment = comment;
            HiliteText = hiliteText; HiliteBack = hiliteBack;
            HiliteCandBack = hiliteCandBack; HiliteCandText = hiliteCandText;
            HiliteCandLabel = hiliteCandLabel; HiliteComment = hiliteComment;
        }
    }

    // 狼语 ↔ Rime / Weasel 的配置桥：皮肤、候选数、翻页、模糊音、站务短语
    static class ImeBridge
    {
        public static readonly List<SkinDef> Skins = new List<SkinDef>(new SkinDef[] {
            new SkinDef("langyu_aurora", "极简白", "白卡片 · 墨字 · 品牌蓝",
                "0xFFFFFFF5", "0x00000012", "0x0000001A",
                "0x1C1C1EFF", "0x8E8E93FF", "0xC7C7CCFF",
                "0x00000000", "0x1C1C1EFF",
                "0x4D6BFEFF", "0xFFFFFFFF", "0xE8ECFFFF", "0xD7DEFFFF"),
            new SkinDef("langyu_wolf", "狼烟", "暖纸底 · 浓墨 · 琥珀",
                "0xFBF6EDF5", "0x00000014", "0x2B1A0019",
                "0x2B2620FF", "0x9A8F80FF", "0xC4B8A6FF",
                "0x00000000", "0x2B2620FF",
                "0xC8862AFF", "0xFFFFFFFF", "0xFFF2DCFF", "0xFFE6C2FF"),
            new SkinDef("langyu_deep", "深海", "夜航蓝底 · 冷白字 · 电光蓝",
                "0x121A2BF2", "0xFFFFFF14", "0x00000066",
                "0xE8EFFAFF", "0x6C7A93FF", "0x43506BFF",
                "0x00000000", "0xE8EFFAFF",
                "0x3D7BF7FF", "0xFFFFFFFF", "0xC8DCFFFF", "0xD3E3FFFF"),
            new SkinDef("langyu_pine", "松林", "草木底 · 深绿字 · 松针绿",
                "0xF4FAF6F5", "0x00000012", "0x0E3A2219",
                "0x14271EFF", "0x7E9488FF", "0xB6C8BEFF",
                "0x00000000", "0x14271EFF",
                "0x1F8A5BFF", "0xFFFFFFFF", "0xD8F3E6FF", "0xC9E8DAFF"),
            new SkinDef("langyu_steel", "钢青", "冷灰底 · 钢蓝字 · 石墨",
                "0xEDF1F6F5", "0x00000012", "0x0B162019",
                "0x1B2430FF", "0x7C8899FF", "0xB3BDC9FF",
                "0x00000000", "0x1B2430FF",
                "0x37536BFF", "0xFFFFFFFF", "0xDCE6F0FF", "0xCFDCE8FF"),
            new SkinDef("langyu_ink", "墨夜", "纯黑底 · 亮白字 · 冰蓝",
                "0x000000F2", "0xFFFFFF1A", "0x00000080",
                "0xF5F7FAFF", "0x7A828EFF", "0x4A5058FF",
                "0x00000000", "0xF5F7FAFF",
                "0x2B6BFFFF", "0xFFFFFFFF", "0xE4EEFFFF", "0xD6E4FFFF"),
            new SkinDef("dsh_day", "晨光", "白卡片 · 灰阶 · 品牌蓝胶囊",
                "0xFFFFFFF5", "0x00000012", "0x0000001A",
                "0x1C1C1EFF", "0x8E8E93FF", "0xC7C7CCFF",
                "0x00000000", "0x1C1C1EFF",
                "0x4D6BFEFF", "0xFFFFFFFF", "0xE8ECFFFF", "0xD7DEFFFF"),
            new SkinDef("dsh_night", "夜阑", "深色卡片 · 冷白字 · 电光蓝",
                "0x1C1C1EF2", "0xFFFFFF1A", "0x00000059",
                "0xF2F2F7FF", "0x8E8E93FF", "0x5A5A5EFF",
                "0x00000000", "0xF2F2F7FF",
                "0x5B76FFFF", "0xFFFFFFFF", "0xE8ECFFFF", "0xD7DEFFFF")
        });

        public static SkinDef Skin(string id)
        {
            foreach (var s in Skins) { if (s.Id == id) return s; }
            return null;
        }

        public static string RimeDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rime"); }
        }

        static string F(string name) { return Path.Combine(RimeDir, name); }

        static string Read(string name)
        {
            string p = F(name);
            if (!File.Exists(p)) return "";
            try { return File.ReadAllText(p, Encoding.UTF8); } catch { return ""; }
        }

        /// <summary>改写用户 Rime 配置前，留一份首次原件（.bak-langyu），只留一份不堆积。</summary>
        static void BackupOnce(string p)
        {
            try
            {
                if (!File.Exists(p)) return;
                string bk = p + ".bak-langyu";
                if (File.Exists(bk)) return;   // 首次原件只留一份，永不覆盖
                // 若当前文件已经是狼语自己铺的皮肤模板，备份它只会污染「用户原件」槽位，卸载时还原回我们自己的皮肤
                if (string.Equals(Path.GetFileName(p), "weasel.custom.yaml", StringComparison.OrdinalIgnoreCase))
                {
                    string cur = File.ReadAllText(p, Encoding.UTF8);
                    if (cur.IndexOf("狼语输入法 外观", StringComparison.Ordinal) >= 0
                        || cur.IndexOf("preset_color_schemes/langyu_", StringComparison.Ordinal) >= 0) return;
                }
                File.Copy(p, bk, true);
            }
            catch { }
        }

        static void Write(string name, string text)
        {
            try
            {
                string p = F(name);
                if (!Directory.Exists(RimeDir)) Directory.CreateDirectory(RimeDir);
                // 这些文件可能是用户自己配好的（雾凇、小狼毫），改之前先留底
                BackupOnce(p);
                File.WriteAllText(p, text, new UTF8Encoding(false));
            }
            catch { }
        }

        // ---------------- 部署 ----------------
        /// <summary>
        /// 找真正能执行 /deploy 的部署器。顺序按「本产品自己的安装位置」优先，
        /// 最后才退到上游小狼毫的老目录 —— 干净机器上没有 C:\Program Files\Rime，
        /// 只认那里会导致配置写进 custom.yaml 却从没被部署，界面还提示成功。
        /// </summary>
        public static string DeployerPath()
        {
            // 1) 主程序自己目录里的输入法本体（正常安装的唯一位置）
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string[] local = new string[]
                {
                    Path.Combine(baseDir, @"ime\WeaselDeployer.console.exe"),
                    Path.Combine(baseDir, "WeaselDeployer.console.exe")
                };
                foreach (string c in local) { if (File.Exists(c)) return c; }
            }
            catch { }

            // 2) 安装时写进注册表的 WeaselRoot（用户改过安装目录也能找到）
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\WOW6432Node\Rime\Weasel"))
                {
                    if (k != null)
                    {
                        object root = k.GetValue("WeaselRoot");
                        if (root != null && root.ToString().Length > 0)
                        {
                            string p = Path.Combine(root.ToString(), "WeaselDeployer.console.exe");
                            if (File.Exists(p)) return p;
                            p = Path.Combine(root.ToString(), "WeaselDeployer.exe");
                            if (File.Exists(p)) return p;
                        }
                    }
                }
            }
            catch { }

            // 3) 默认安装目录
            try
            {
                string std = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"狼语输入法\ime");
                string p = Path.Combine(std, "WeaselDeployer.console.exe");
                if (File.Exists(p)) return p;
            }
            catch { }

            // 4) 上游小狼毫（兼容老环境）
            try
            {
                string root = @"C:\Program Files\Rime";
                if (Directory.Exists(root))
                {
                    var dirs = Directory.GetDirectories(root, "weasel-*");
                    Array.Sort(dirs);
                    for (int i = dirs.Length - 1; i >= 0; i--)
                    {
                        string exe = Path.Combine(dirs[i], "WeaselDeployer.exe");
                        if (File.Exists(exe)) return exe;
                        exe = Path.Combine(dirs[i], "WeaselDeployer.console.exe");
                        if (File.Exists(exe)) return exe;
                    }
                    string direct = Path.Combine(root, "WeaselDeployer.exe");
                    if (File.Exists(direct)) return direct;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 执行一次部署。返回 true 表示部署器真的跑完了；
        /// 失败时 err 里是给用户看的原因，调用方必须把它显示出来，不能再说"已生效"。
        /// </summary>
        public static bool Deploy(out string err)
        {
            err = null;
            string exe = DeployerPath();
            if (exe == null)
            {
                err = "没找到输入法部署器（ime\\WeaselDeployer.console.exe）。配置已经存进配置文件，重装狼语输入法后会自动生效。";
                return false;
            }
            try
            {
                var psi = new ProcessStartInfo(exe, "/deploy");
                psi.WorkingDirectory = Path.GetDirectoryName(exe);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                using (var p = Process.Start(psi))
                {
                    if (p == null) { err = "部署器没能启动"; return false; }
                    if (!p.WaitForExit(120000))
                    {
                        err = "部署器超过两分钟没有结束（可能在生成词库），稍后重启输入法生效";
                        return false;
                    }
                    if (p.ExitCode != 0)
                    {
                        err = "部署器返回错误码 " + p.ExitCode + "，配置已保存，重启输入法后生效";
                        return false;
                    }
                }
                dictCached = -1;   // 部署可能改了词库，让词库规模缓存下次重新统计
                return true;
            }
            catch (Exception ex)
            {
                err = "调用部署器失败：" + ex.Message + "；配置已保存，重启输入法后生效";
                return false;
            }
        }

        // ---------------- 皮肤 ----------------
        static string SkinYaml(SkinDef s)
        {
            var sb = new StringBuilder();
            sb.Append("  preset_color_schemes/").Append(s.Id).Append(":\r\n");
            sb.Append("    name: \"").Append(s.Name).Append("\"\r\n");
            sb.Append("    author: \"狼语\"\r\n");
            sb.Append("    color_format: rgba\r\n");
            sb.Append("    back_color: ").Append(s.Back).Append("\r\n");
            sb.Append("    border_color: ").Append(s.Border).Append("\r\n");
            sb.Append("    shadow_color: ").Append(s.Shadow).Append("\r\n");
            sb.Append("    candidate_text_color: ").Append(s.Text).Append("\r\n");
            sb.Append("    text_color: ").Append(s.Text).Append("\r\n");
            sb.Append("    label_color: ").Append(s.Label).Append("\r\n");
            sb.Append("    comment_text_color: ").Append(s.Comment).Append("\r\n");
            sb.Append("    hilited_text_color: ").Append(s.HiliteText).Append("\r\n");
            sb.Append("    hilited_back_color: ").Append(s.HiliteBack).Append("\r\n");
            sb.Append("    hilited_candidate_back_color: ").Append(s.HiliteCandBack).Append("\r\n");
            sb.Append("    hilited_candidate_text_color: ").Append(s.HiliteCandText).Append("\r\n");
            sb.Append("    hilited_candidate_label_color: ").Append(s.HiliteCandLabel).Append("\r\n");
            sb.Append("    hilited_comment_text_color: ").Append(s.HiliteComment).Append("\r\n");
            sb.Append("    hilited_candidate_border_color: 0x00000000\r\n");
            sb.Append("    hilited_mark_color: 0x00000000\r\n");
            return sb.ToString();
        }

        public static bool NeedsInit()
        {
            string t = Read("weasel.custom.yaml");
            return t.IndexOf("preset_color_schemes/langyu_aurora:", StringComparison.Ordinal) < 0;
        }

        public static string CurrentSkin()
        {
            string t = Read("weasel.custom.yaml");
            var m = Regex.Match(t, @"(?m)^[ \t]*style/color_scheme:[ \t]*([^\r\n#]+)");
            if (m.Success)
            {
                string v = m.Groups[1].Value.Trim();
                if (Skin(v) != null) return v;
            }
            return "langyu_steel";   // 出厂默认，与 assets/skin 里的 style/color_scheme 保持一致
        }

        public static void ApplySkin(string id)
        {
            SkinDef s = Skin(id);
            if (s == null) return;
            string path = F("weasel.custom.yaml");
            string t;
            if (File.Exists(path)) t = Read("weasel.custom.yaml");
            else t = "patch:\r\n";
            if (t.Length == 0) t = "patch:\r\n";
            // 文件存在但没有 patch 顶层（用户自己写坏的、或空文件），补一个，否则下面的子键无处可挂
            if (t.IndexOf("patch:", StringComparison.Ordinal) < 0) t = "patch:\r\n" + t;

            // 配色定义缺失就补一份，已存在就不重复追加
            if (t.IndexOf("preset_color_schemes/" + s.Id + ":", StringComparison.Ordinal) < 0)
                t = t.TrimEnd() + "\r\n\r\n" + SkinYaml(s);

            // 关键：干净机器的 weasel.custom.yaml 里根本没有 style/color_scheme 这一行。
            // 只做替换的话，点皮肤只会把配色定义写进去、从不把当前配色指过去，外观一直不变。
            // 另外正则不能写 [^\r\n]*$ —— 行尾是 \r\n 时 .NET 的 $ 匹配不到 \r 前面，替换会静默失败。
            if (Regex.IsMatch(t, @"(?m)^[ \t]*style/color_scheme_dark:"))
                t = Regex.Replace(t, @"(?m)^([ \t]*)style/color_scheme_dark:[^\r\n]*",
                                  "$1style/color_scheme_dark: " + s.Id);
            else
                t = t.TrimEnd() + "\r\n  style/color_scheme_dark: " + s.Id;

            if (Regex.IsMatch(t, @"(?m)^[ \t]*style/color_scheme:"))
                t = Regex.Replace(t, @"(?m)^([ \t]*)style/color_scheme:[^\r\n]*",
                                  "$1style/color_scheme: " + s.Id);
            else
                t = t.TrimEnd() + "\r\n  style/color_scheme: " + s.Id;

            Write("weasel.custom.yaml", t);
        }

        // ---------------- 候选数 ----------------
        public static int PageSize()
        {
            string t = Read("default.custom.yaml");
            var m = Regex.Match(t, @"(?m)^[ \t]*menu/page_size:[ \t]*(\d+)");
            if (m.Success)
            {
                int n;
                if (int.TryParse(m.Groups[1].Value, out n) && n >= 3 && n <= 10) return n;
            }
            return 5;
        }

        public static void SetPageSize(int n)
        {
            if (n < 3) n = 3;
            if (n > 10) n = 10;
            string t = Read("default.custom.yaml");
            if (t.Length == 0) t = "patch:\r\n";
            if (Regex.IsMatch(t, @"(?m)^[ \t]*menu/page_size:"))
                t = Regex.Replace(t, @"(?m)^([ \t]*)menu/page_size:[ \t]*\d+",
                                  "$1menu/page_size: " + n);
            else
                t = Regex.Replace(t, @"(?m)^(patch:[ \t]*)$",
                                  "$1\r\n  menu/page_size: " + n, RegexOptions.None);
            Write("default.custom.yaml", t);
        }

        // ---------------- 候选窗宽度 ----------------
        public static int MaxWidth()
        {
            string t = Read("weasel.custom.yaml");
            var m = Regex.Match(t, @"(?m)^[ \t]*max_width:[ \t]*(\d+)");
            if (!m.Success) m = Regex.Match(t, @"(?m)^[ \t]*style/max_width:[ \t]*(\d+)");
            if (m.Success)
            {
                int n;
                if (int.TryParse(m.Groups[1].Value, out n) && n >= 300 && n <= 1400) return n;
            }
            return 760;
        }

        public static void SetMaxWidth(int px)
        {
            if (px < 300) px = 300;
            if (px > 1400) px = 1400;
            string path = F("weasel.custom.yaml");
            string t = File.Exists(path) ? Read("weasel.custom.yaml") : "patch:\r\n";
            if (t.Length == 0) t = "patch:\r\n";

            bool hit = false;
            // 新版写法：style/layout 里的 max_width，实际生效的是这一处
            if (Regex.IsMatch(t, @"(?m)^[ \t]*max_width:[ \t]*\d+"))
            {
                t = Regex.Replace(t, @"(?m)^([ \t]*)max_width:[ \t]*\d+", "$1max_width: " + px);
                hit = true;
            }
            // 旧版写法：style/max_width，一起同步，避免两处不一致
            if (Regex.IsMatch(t, @"(?m)^[ \t]*style/max_width:[ \t]*\d+"))
            {
                t = Regex.Replace(t, @"(?m)^([ \t]*)style/max_width:[ \t]*\d+", "$1style/max_width: " + px);
                hit = true;
            }
            if (!hit)
            {
                if (Regex.IsMatch(t, @"(?m)^([ \t]*)style/layout:[ \t]*$"))
                    t = Regex.Replace(t, @"(?m)^([ \t]*)style/layout:[ \t]*$",
                                      "$1style/layout:\r\n$1  max_width: " + px);
                else
                    t = Regex.Replace(t, @"(?m)^([ \t]*)style:", "$1style:\r\n$1  max_width: " + px);
            }
            Write("weasel.custom.yaml", t);
        }

        // ---------------- 输入方案开关 ----------------
        public static bool SchemaOn(string id)
        {
            string t = Read("default.custom.yaml");
            return Regex.IsMatch(t, @"(?m)^[ \t]*-[ \t]*schema:[ \t]*" + Regex.Escape(id) + @"[ \t]*(#.*)?$");
        }

        public static string Schemas()
        {
            string t = Read("default.custom.yaml");
            var ms = Regex.Matches(t, @"(?m)^[ \t]*-[ \t]*schema:[ \t]*([A-Za-z0-9_\-]+)");
            var sb = new StringBuilder();
            foreach (Match m in ms)
            {
                if (sb.Length > 0) sb.Append(",");
                sb.Append(m.Groups[1].Value);
            }
            return sb.ToString();
        }

        public static void SetSchema(string id, bool on)
        {
            string t = Read("default.custom.yaml");
            if (t.Length == 0) t = "patch:\r\n";
            if (on)
            {
                if (SchemaOn(id)) return;
                var m = Regex.Match(t, @"(?m)^([ \t]*)#[ \t]*(-[ \t]*schema:[ \t]*" + Regex.Escape(id) + @"[^\r\n]*)$");
                if (m.Success)
                    t = t.Remove(m.Index, m.Length).Insert(m.Index, m.Groups[1].Value + m.Groups[2].Value);
                else
                    t = Regex.Replace(t, @"(?m)^([ \t]*schema_list:[ \t]*)$",
                                      "$1\r\n$1  - schema: " + id);
            }
            else
            {
                if (!SchemaOn(id)) return;
                if (Schemas().Split(',').Length <= 1) return;
                var m = Regex.Match(t, @"(?m)^([ \t]*)(-[ \t]*schema:[ \t]*" + Regex.Escape(id) + @"[^\r\n]*)$");
                if (m.Success)
                    t = t.Remove(m.Index, m.Length).Insert(m.Index, m.Groups[1].Value + "#" + m.Groups[2].Value);
            }
            Write("default.custom.yaml", t);
        }

        // ---------------- 翻页 ----------------
        public static string Paging()
        {
            string t = Read("default.custom.yaml");
            if (t.IndexOf("accept: bracketleft", StringComparison.Ordinal) >= 0) return "bracket";
            if (t.IndexOf("accept: comma", StringComparison.Ordinal) >= 0) return "punct";
            if (t.IndexOf("accept: Tab", StringComparison.Ordinal) >= 0) return "tab";
            return "punct";
        }

        public static void SetPaging(string mode)
        {
            var sb = new StringBuilder();
            sb.Append("    - { when: has_menu, accept: Next,      send: Page_Down }\r\n");
            sb.Append("    - { when: has_menu, accept: Prior,     send: Page_Up }\r\n");
            if (mode == "tab")
            {
                sb.Append("    - { when: has_menu, accept: Tab,       send: Page_Down }\r\n");
                sb.Append("    - { when: has_menu, accept: Shift+Tab, send: Page_Up }\r\n");
            }
            else if (mode == "bracket")
            {
                sb.Append("    - { when: has_menu, accept: bracketright, send: Page_Down }\r\n");
                sb.Append("    - { when: has_menu, accept: bracketleft,  send: Page_Up }\r\n");
            }
            else
            {
                sb.Append("    - { when: has_menu, accept: comma,     send: Page_Up }\r\n");
                sb.Append("    - { when: has_menu, accept: period,    send: Page_Down }\r\n");
            }
            string block = sb.ToString();

            string t = Read("default.custom.yaml");
            if (t.Length == 0) t = "patch:\r\n";
            if (Regex.IsMatch(t, @"(?m)^[ \t]*key_binder/bindings/\+:"))
            {
                t = Regex.Replace(t, @"(?ms)^([ \t]*key_binder/bindings/\+:[ \t]*\r?\n)(?:[ \t]*- [^\r\n]*\r?\n)+",
                                  delegate(Match m) { return m.Groups[1].Value + block; });
            }
            else
            {
                t = t.TrimEnd() + "\r\n\r\n  key_binder/bindings/+:\r\n" + block;
            }
            Write("default.custom.yaml", t);
        }

        // ---------------- 模糊音 ----------------
        static readonly string FuzzyBlock =
            "  speller/algebra/+:\r\n" +
            "    - derive/^([zcs])h/$1/      # zh ch sh → z c s\r\n" +
            "    - derive/^l/n/              # l → n\r\n" +
            "    - derive/^n/l/              # n → l\r\n" +
            "    - derive/ang$/an/           # ang → an\r\n" +
            "    - derive/eng$/en/           # eng → en\r\n" +
            "    - derive/ing$/in/           # ing → in\r\n";

        public static bool Fuzzy()
        {
            string t = Read("rime_ice.custom.yaml");
            return Regex.IsMatch(t, @"(?m)^[ \t]*speller/algebra/\+:");
        }

        public static void SetFuzzy(bool on)
        {
            string t = Read("rime_ice.custom.yaml");
            if (t.Length == 0) t = "patch:\r\n";

            bool has = Regex.IsMatch(t, @"(?m)^[ \t]*speller/algebra/\+:");
            if (on && !has)
            {
                // 若存在被注释的示例块，先清掉，避免重复
                t = Regex.Replace(t, @"(?ms)^([ \t]*#\s*speller/algebra/\+:[ \t]*\r?\n)(?:[ \t]*#[^\r\n]*\r?\n)+", "");
                t = t.TrimEnd() + "\r\n\r\n" + FuzzyBlock;
            }
            else if (!on && has)
            {
                t = Regex.Replace(t, @"(?ms)^([ \t]*speller/algebra/\+:[ \t]*\r?\n)((?:[ \t]+-[^\r\n]*\r?\n)+)",
                                  delegate(Match m)
                                  {
                                      var body = m.Groups[2].Value.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                                      var sb = new StringBuilder();
                                      sb.Append("# ").Append(m.Groups[1].Value);
                                      foreach (var ln in body)
                                      {
                                          if (ln.Trim().Length == 0) continue;
                                          sb.Append("# ").Append(ln.TrimEnd()).Append("\r\n");
                                      }
                                      return sb.ToString();
                                  });
            }
            Write("rime_ice.custom.yaml", t);
        }

        // ---------------- 站务短语 ----------------
        public static List<string[]> Phrases()
        {
            var list = new List<string[]>();
            string p = F("work_phrase.txt");
            if (!File.Exists(p)) return list;
            try
            {
                foreach (var line in File.ReadAllLines(p, Encoding.UTF8))
                {
                    if (line.Length == 0 || line[0] == '#') continue;
                    var parts = line.Split('\t');
                    if (parts.Length < 2) continue;
                    string txt = parts[0].Trim();
                    string code = parts[1].Trim();
                    if (txt.Length == 0 || code.Length == 0) continue;
                    list.Add(new string[] { code, txt });
                }
            }
            catch { }
            return list;
        }

        public static bool AddPhrase(string code, string text)
        {
            code = (code == null ? "" : code.Trim());
            text = (text == null ? "" : text.Trim());
            if (code.Length == 0 || text.Length == 0) return false;
            if (code[0] != ';') code = ";" + code;
            code = code.Replace(" ", "").Replace("\t", "");
            if (code.Length < 2) return false;
            DelPhrase(code);

            string p = F("work_phrase.txt");
            string t = File.Exists(p) ? Read("work_phrase.txt") : "# Rime table\r\n";
            t = t.TrimEnd() + "\r\n" + text.Replace("\t", " ") + "\t" + code + "\t100\r\n";
            Write("work_phrase.txt", t);
            return true;
        }

        public static void DelPhrase(string code)
        {
            string p = F("work_phrase.txt");
            if (!File.Exists(p)) return;
            code = (code == null ? "" : code.Trim());
            var keep = new List<string>();
            try
            {
                foreach (var line in File.ReadAllLines(p, Encoding.UTF8))
                {
                    bool hit = false;
                    if (line.Length > 0 && line[0] != '#')
                    {
                        var parts = line.Split('\t');
                        if (parts.Length >= 2 && parts[1].Trim() == code) hit = true;
                    }
                    if (!hit) keep.Add(line);
                }
                BackupOnce(p);
                File.WriteAllText(p, string.Join("\r\n", keep.ToArray()) + "\r\n", new UTF8Encoding(false));
            }
            catch { }
        }

        // ---------------- 词库规模 ----------------
        static int dictCached = -1;

        public static int DictCount()
        {
            if (dictCached >= 0) return dictCached;
            int n = 0;
            // 两处都要数：随包词库在程序目录 ime\data\cn_dicts（每台机器装完都一样），
            // 用户自己另外挂的在自己目录 cn_dicts。只数用户目录的话，干净机器永远显示 0 条。
            var dirs = new List<string>();
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                dirs.Add(Path.Combine(baseDir, @"ime\data\cn_dicts"));
                dirs.Add(Path.Combine(baseDir, @"data\cn_dicts"));
            }
            catch { }
            dirs.Add(Path.Combine(RimeDir, "cn_dicts"));

            try
            {
                var seen = new List<string>();
                foreach (string d in dirs)
                {
                    if (!Directory.Exists(d)) continue;
                    foreach (string f in Directory.GetFiles(d, "*.dict.yaml"))
                    {
                        string key = Path.GetFileName(f);
                        if (seen.Contains(key)) continue;   // 同名只算一次
                        seen.Add(key);
                        n += CountDict(f);
                    }
                }
            }
            catch { }
            dictCached = n;
            return n;
        }

        static int CountDict(string path)
        {
            int n = 0;
            try
            {
                using (var sr = new StreamReader(path, Encoding.UTF8))
                {
                    string line;
                    bool body = false;
                    while ((line = sr.ReadLine()) != null)
                    {
                        if (!body)
                        {
                            if (line.Trim() == "...") body = true;
                            continue;
                        }
                        if (line.Length == 0 || line[0] == '#') continue;
                        if (line.IndexOf('\t') < 0) continue;
                        n++;
                    }
                }
            }
            catch { }
            return n;
        }

        public static string SchemaName()
        {
            string t = Read("default.custom.yaml");
            if (t.IndexOf("rime_ice", StringComparison.Ordinal) >= 0) return "雾凇拼音 · 全拼";
            return "默认方案";
        }
    }
}
