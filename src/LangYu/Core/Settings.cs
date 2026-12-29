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
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace LangYu
{
    // ===== 配置与数据层：路径、用户配置、识别历史 =====
    static class Paths
    {
        static readonly string AppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        // 历史版本的配置目录，按新到旧排列；首次启动自动迁移一份过来
        static readonly string[] LegacyDirs = new string[]
        {
            Path.Combine(AppData, "狼语"),
            Path.Combine(AppData, "秒说")
        };
        public static readonly string Dir = Path.Combine(AppData, "狼语输入法");
        public static string CfgFile { get { return Path.Combine(Dir, "config.ini"); } }
        public static string LogFile { get { return Path.Combine(Dir, "asr.log"); } }
        public static string HistoryFile { get { return Path.Combine(Dir, "history.txt"); } }
        public static string IcoFile { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "langyu.ico"); } }

        static Paths()
        {
            try
            {
                if (Directory.Exists(Dir)) return;
                for (int i = 0; i < LegacyDirs.Length; i++)
                {
                    if (!Directory.Exists(LegacyDirs[i])) continue;
                    Directory.CreateDirectory(Dir);
                    foreach (string f in Directory.GetFiles(LegacyDirs[i]))
                    {
                        try { File.Copy(f, Path.Combine(Dir, Path.GetFileName(f)), true); }
                        catch { }
                    }
                    break;
                }
            }
            catch { }
        }

        public static void Ensure()
        {
            if (!Directory.Exists(Dir)) Directory.CreateDirectory(Dir);
        }

        static readonly object logGate = new object();

        // 日志按大小轮转：超过 1MB 就挪成 asr.log.1（只留一份旧的），
        // 常驻程序跑几周也不会把日志堆到几百兆。
        const long LogMaxBytes = 1024 * 1024;

        public static void Log(string msg)
        {
            try
            {
                lock (logGate)
                {
                    Ensure();
                    var fi = new FileInfo(LogFile);
                    if (fi.Exists && fi.Length > LogMaxBytes)
                    {
                        string old = LogFile + ".1";
                        try { if (File.Exists(old)) File.Delete(old); } catch { }
                        try { File.Move(LogFile, old); } catch { }
                    }
                    File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + msg + "\r\n", Encoding.UTF8);
                }
            }
            catch { }
        }
    }

    // ===== 密钥保护：用 Windows DPAPI（按当前用户）加密后再落盘 =====
    // 落盘格式 enc:v1:<base64>；读到不带前缀的值就当旧版明文，下次保存自动改写。
    static class Secrets
    {
        const string Prefix = "enc:v1:";

        // DPAPI 不可用时置 false，退化为不加密，至少不丢用户已填的密钥
        public static bool Available = true;

        // 上次加密失败的原因；界面据此提示"密钥没能加密保存"，不让用户误以为现在是密文
        public static string LastProblem = null;

        public static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            try
            {
                byte[] raw = Encoding.UTF8.GetBytes(plain);
                byte[] enc = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
                LastProblem = null;
                return Prefix + Convert.ToBase64String(enc);
            }
            catch (Exception ex)
            {
                Available = false;
                LastProblem = "密钥没能加密保存（系统加密接口不可用：" + ex.Message + "），现在是明文写在配置里";
                return plain;
            }
        }

        public static string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return "";
            if (!stored.StartsWith(Prefix, StringComparison.Ordinal)) return stored;   // 旧版明文
            try
            {
                byte[] enc = Convert.FromBase64String(stored.Substring(Prefix.Length));
                byte[] raw = ProtectedData.Unprotect(enc, null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(raw);
            }
            catch
            {
                // 换用户 / 换机器就解不开：回退空值让用户重填，不崩
                Available = false;
                Paths.Log("密钥解密失败，需要重新填写");
                return "";
            }
        }

        public static bool IsPlain(string stored)
        {
            return !string.IsNullOrEmpty(stored) && !stored.StartsWith(Prefix, StringComparison.Ordinal);
        }
    }

    class Config
    {
        public string AppId = "";
        public string ApiKey = "";
        public string ApiSecret = "";
        public string Host = "iat.cn-huabei-1.xf-yun.com";
        public string Path = "/v1";
        // provider：xfyun = 讯飞语音听写（流式）；openai = 任何兼容 OpenAI /audio/transcriptions 的服务
        public string Provider = "xfyun";
        public const string DefaultBase = "https://api.openai.com/v1";
        public string OpenAiBase = DefaultBase;
        public string OpenAiModel = "gpt-4o-transcribe";
        public string OpenAiKey = "";
        public string OutputMode = "input";   // input | clipboard
        public string Hotkey = "Alt";   // Alt = 左右都认；右Alt / 左Alt = 只认那一侧
        public string HotkeyMode = "tap";     // tap = 按一下开始/再按结束；hold = 按住说话
        public List<string> Hotwords = new List<string>();
        public bool AutoStart = true;
        public bool ContextAware = true;   // 场合感知：只读前台进程名与窗口类名
        public bool TitleGate = false;     // 第二档：读窗口标题做关键词匹配，命中即丢原文，默认关
        public int HudX = -1;
        public int HudY = -1;

        // 出厂不预置任何热词：热词是最容易带出个人业务痕迹的地方，
        // 公开版本一律留空，由使用者按自己的行业和常用词来加。
        public static string[] DefaultHotwords()
        {
            return new string[0];
        }

        // 接口地址只允许 https；http 只放行本机回环（本地自建 ASR 不出网）。
        // 返回空串表示该地址不可用，调用方应回退默认。
        public static string CheckBase(string b)
        {
            if (string.IsNullOrEmpty(b)) return "";
            b = b.Trim();
            Uri u;
            if (!Uri.TryCreate(b, UriKind.Absolute, out u)) return "";
            if (u.Scheme == Uri.UriSchemeHttps) return b;
            if (u.Scheme == Uri.UriSchemeHttp && u.IsLoopback) return b;
            return "";
        }

        public bool KeysReady
        {
            get
            {
                // 按当前引擎判断，别拿讯飞的三个值去卡选了 OpenAI 的用户
                if (Provider == "openai")
                    return !string.IsNullOrEmpty(OpenAiKey) && OpenAiKey.Length >= 8
                        && !string.IsNullOrEmpty(OpenAiModel) && !string.IsNullOrEmpty(OpenAiBase);
                if (string.IsNullOrEmpty(AppId) || string.IsNullOrEmpty(ApiKey) || string.IsNullOrEmpty(ApiSecret)) return false;
                if (AppId.Length < 6 || ApiKey.Length < 16 || ApiSecret.Length < 16) return false;
                return true;
            }
        }

        public static Config Load()
        {
            Paths.Ensure();
            var c = new Config();
            c.Hotwords.AddRange(DefaultHotwords());
            if (!File.Exists(Paths.CfgFile)) { try { c.Save(); } catch { } return c; }
            bool legacyPlain = false;
            string[] lines;
            try { lines = File.ReadAllLines(Paths.CfgFile, Encoding.UTF8); }
            catch (Exception ex)
            {
                // 读不出来就按默认值启动，别让一个坏文件把整个程序带崩
                Paths.Log("配置文件读取失败，按默认值启动：" + ex.Message);
                return c;
            }
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("[")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                string v = line.Substring(eq + 1).Trim();
                switch (k)
                {
                    case "appid": if (Secrets.IsPlain(v)) legacyPlain = true; c.AppId = Secrets.Unprotect(v); break;
                    case "apikey": if (Secrets.IsPlain(v)) legacyPlain = true; c.ApiKey = Secrets.Unprotect(v); break;
                    case "apisecret": if (Secrets.IsPlain(v)) legacyPlain = true; c.ApiSecret = Secrets.Unprotect(v); break;
                    case "host": c.Host = v; break;
                    case "path": c.Path = v; break;
                    case "provider": c.Provider = (v.ToLowerInvariant() == "openai") ? "openai" : "xfyun"; break;
                    case "openai_base":
                        if (v.Length > 0)
                        {
                            string safe = CheckBase(v);
                            if (safe.Length == 0)
                            {
                                Paths.Log("配置里的接口地址既不是 https 也不是本机回环，已回退默认");
                                c.OpenAiBase = DefaultBase;
                            }
                            else c.OpenAiBase = safe;
                        }
                        break;
                    case "openai_model": if (v.Length > 0) c.OpenAiModel = v; break;
                    case "openai_key": if (Secrets.IsPlain(v)) legacyPlain = true; c.OpenAiKey = Secrets.Unprotect(v); break;
                    case "output": c.OutputMode = v; break;
                    case "hotkey": if (v.Length > 0) c.Hotkey = v; break;
                    case "hotkeymode": c.HotkeyMode = (v == "hold" ? "hold" : "tap"); break;
                    case "autostart": c.AutoStart = (v == "1" || v.ToLowerInvariant() == "true"); break;
                    case "context": c.ContextAware = (v == "1" || v.ToLowerInvariant() == "true"); break;
                    case "titlegate": c.TitleGate = (v == "1" || v.ToLowerInvariant() == "true"); break;
                    case "hudx": { int q; if (int.TryParse(v, out q)) c.HudX = q; break; }
                    case "hudy": { int q; if (int.TryParse(v, out q)) c.HudY = q; break; }
                    case "hotwords":
                        // 这一行存在就代表用户明确给过值：空值 = 用户主动清空，不该再塞回默认热词
                        c.Hotwords.Clear();
                        foreach (var w in v.Split(new char[] { ' ', ',', '，', ';' }, StringSplitOptions.RemoveEmptyEntries))
                            c.Hotwords.Add(w);
                        break;
                }
            }
            // 旧版把密钥明文写在 config.ini 里：读到就顺手改写成 DPAPI 加密版
            if (legacyPlain)
            {
                if (Secrets.Available)
                {
                    try { c.Save(); Paths.Log("配置里的明文密钥已升级为加密存储"); }
                    catch (Exception ex)
                    {
                        Secrets.LastProblem = "密钥自动转成加密存储失败（" + ex.Message + "），请在工作台重新填一次密钥保存";
                    }
                }
                else if (Secrets.LastProblem == null)
                {
                    // 加密接口用不了 → 明文只能继续留着，但得让用户知道
                    Secrets.LastProblem = "配置里的密钥还是明文（系统加密接口不可用，没能升级成加密存储）";
                }
            }
            return c;
        }

        public void Save()
        {
            Paths.Ensure();
            var sb = new StringBuilder();
            sb.AppendLine("# 狼语输入法 配置文件");
            sb.AppendLine("# 语音识别：讯飞语音听写，或任何兼容 OpenAI /audio/transcriptions 的服务");
            sb.AppendLine("# 密钥用当前 Windows 账户的 DPAPI 加密存放（enc:v1: 开头的串），换账户或换电脑需要重填");
            sb.AppendLine("[asr]");
            sb.AppendLine("appid=" + Secrets.Protect(AppId));
            sb.AppendLine("apikey=" + Secrets.Protect(ApiKey));
            sb.AppendLine("apisecret=" + Secrets.Protect(ApiSecret));
            sb.AppendLine("host=" + Host);
            sb.AppendLine("path=" + Path);
            sb.AppendLine("# provider=xfyun 用上面三个讯飞的值；provider=openai 用下面的 BaseURL + Key + 模型名");
            sb.AppendLine("provider=" + Provider);
            sb.AppendLine("openai_base=" + OpenAiBase);
            sb.AppendLine("openai_model=" + OpenAiModel);
            sb.AppendLine("openai_key=" + Secrets.Protect(OpenAiKey));
            sb.AppendLine();
            sb.AppendLine("[output]");
            sb.AppendLine("# input = 识别完直接打字上屏；clipboard = 只复制到剪贴板");
            sb.AppendLine("output=" + OutputMode);
            sb.AppendLine("autostart=" + (AutoStart ? "1" : "0"));
            sb.AppendLine("# 场合感知：只读当前应用的进程名与窗口类名，用来切热词与标点，不读标题和内容");
            sb.AppendLine("context=" + (ContextAware ? "1" : "0"));
            sb.AppendLine("# 第二档：额外读窗口标题做关键词匹配（只看有没有业务词，原文当场丢弃，不落盘）。默认关");
            sb.AppendLine("titlegate=" + (TitleGate ? "1" : "0"));
            sb.AppendLine();
            sb.AppendLine("[hotkey]");
            sb.AppendLine("# 说话热键，写法：修饰键+按键。可用 Ctrl Alt Shift Win + A-Z 0-9 F1-F24 Space 等");
            sb.AppendLine("# 例：右Ctrl / 右Alt / F9 / F8 / Ctrl+Alt+Space");
            sb.AppendLine("# hotkeymode：tap = 按一下开始、再按一下结束；hold = 按住说、松开结束");
            sb.AppendLine("hotkey=" + Hotkey);
            sb.AppendLine("hotkeymode=" + HotkeyMode);
            sb.AppendLine();
            sb.AppendLine("[hotwords]");
            sb.AppendLine("# 用空格或逗号分隔，这些词会被加权，越贴近你的口语越好");
            sb.AppendLine("hotwords=" + string.Join(" ", Hotwords.ToArray()));
            sb.AppendLine();
            sb.AppendLine("[hud]");
            sb.AppendLine("# 语音浮条在屏幕上的位置，拖动后自动记住；-1 表示用默认位置");
            sb.AppendLine("hudx=" + HudX);
            sb.AppendLine("hudy=" + HudY);
            // 原子写：先落临时文件再替换，避免断电或崩溃时把密钥文件写成半截
            string tmp = Paths.CfgFile + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
            try
            {
                if (File.Exists(Paths.CfgFile)) File.Replace(tmp, Paths.CfgFile, null);
                else File.Move(tmp, Paths.CfgFile);
            }
            catch
            {
                File.Copy(tmp, Paths.CfgFile, true);
                try { File.Delete(tmp); } catch { }
            }
        }
    }

    class HistoryItem
    {
        public DateTime Time;
        public string Text;
    }

    static class History
    {
        public static event Action Changed;
        static readonly object gate = new object();

        public static void Add(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            lock (gate)
            {
                try
                {
                    Paths.Ensure();
                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "|" +
                        text.Replace("\r", " ").Replace("\n", " ").Replace("|", "/") + "\r\n";
                    File.AppendAllText(Paths.HistoryFile, line, Encoding.UTF8);
                    var all = File.ReadAllLines(Paths.HistoryFile, Encoding.UTF8);
                    if (all.Length > 300)
                    {
                        var keep = new string[280];
                        Array.Copy(all, all.Length - 280, keep, 0, 280);
                        File.WriteAllLines(Paths.HistoryFile, keep, Encoding.UTF8);
                    }
                }
                catch { }
            }
            Raise();
        }

        public static List<HistoryItem> Load(int max)
        {
            var list = new List<HistoryItem>();
            lock (gate)
            {
                try
                {
                    if (!File.Exists(Paths.HistoryFile)) return list;
                    var lines = File.ReadAllLines(Paths.HistoryFile, Encoding.UTF8);
                    for (int i = lines.Length - 1; i >= 0 && list.Count < max; i--)
                    {
                        var s = lines[i];
                        if (s.Length < 20) continue;
                        int bar = s.IndexOf('|');
                        if (bar < 19) continue;
                        var it = new HistoryItem();
                        it.Text = s.Substring(bar + 1);
                        DateTime t;
                        if (DateTime.TryParse(s.Substring(0, bar), out t)) it.Time = t;
                        if (it.Text.Length > 0) list.Add(it);
                    }
                }
                catch { }
            }
            return list;
        }

        public static int CountToday()
        {
            int n = 0;
            DateTime today = DateTime.Today;
            foreach (var it in Load(300)) if (it.Time >= today) n++;
            return n;
        }

        public static void Clear()
        {
            lock (gate)
            {
                try { if (File.Exists(Paths.HistoryFile)) File.Delete(Paths.HistoryFile); } catch { }
            }
            Raise();
        }

        static void Raise()
        {
            var h = Changed;
            if (h != null) { try { h(); } catch { } }
        }
    }
}
