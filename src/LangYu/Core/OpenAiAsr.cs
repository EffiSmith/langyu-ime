// 狼语输入法 · OpenAI 兼容语音识别
// Copyright (C) 2026 EffiSmith
//
// 本程序是在 小狼毫 / Weasel（https://github.com/rime/weasel ，GNU GPL v3）
// 基础上改造而来，属于该项目的衍生作品。原始版权归其各自作者所有。
//  基线版本：Weasel 0.18.x（上游 tag 0.18.0），本项目修改起始于 2026 年 12 月。
//  上游完整源码：https://github.com/rime/weasel/tree/0.18.0
//
// 本程序是自由软件：你可以依据 GNU 通用公共许可证（GPL）第 3 版或更高版本
// 的自由软件基金会发布的条款重新分发和/或修改它。
//
// 本程序分发时希望它有用，但不提供任何担保；甚至不提供适销性或特定用途
// 适用性的默示担保。详见 GNU 通用公共许可证。
//
// 兼容范围：任何实现 POST {base}/audio/transcriptions 的服务，例如
//   OpenAI 官方        https://api.openai.com/v1
//   硅基流动           https://api.siliconflow.cn/v1
//   阿里云百炼兼容模式 https://dashscope.aliyuncs.com/compatible-mode/v1
//   其它中转/自建服务  自行填 BaseURL
//
// 与讯飞的差别：讯飞是 WebSocket 边录边发，这里是整段攒完一次性上传，
// 所以录音期间不产生网络请求，停止后才开始联网。

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace LangYu
{
class OpenAiAsr
{
    readonly Config cfg;
    readonly string[] sceneWords;
    readonly bool hotwords;
    readonly MemoryStream pcm = new MemoryStream();
    readonly ManualResetEventSlim done = new ManualResetEventSlim(false);
    string text = "";
    public string Error = "";

    public OpenAiAsr(Config c, string[] sw, bool hw)
    {
        cfg = c;
        sceneWords = (sw == null) ? new string[0] : sw;
        hotwords = hw;
    }

    // 录音期间只攒数据，不发网络请求
    public void Append(byte[] b)
    {
        if (b == null || b.Length == 0) return;
        lock (pcm) pcm.Write(b, 0, b.Length);
    }

    public void StartRequest()
    {
        var t = new Thread(Upload);
        t.IsBackground = true;
        t.Start();
    }

    public string Wait(int timeoutMs)
    {
        if (!done.Wait(timeoutMs))
        {
            if (string.IsNullOrEmpty(Error)) Error = "等结果超时";
            return null;
        }
        if (text.Length == 0)
        {
            if (string.IsNullOrEmpty(Error)) Error = "没识别出内容（可能没说话或麦克风没声）";
            return null;
        }
        return text;
    }

    // 返回空串表示接口地址不可用（非 https 且非本机回环），此时不能发请求
    string BaseUrl()
    {
        string b = cfg.OpenAiBase;
        if (b == null || b.Trim().Length == 0) return Config.DefaultBase;
        b = Config.CheckBase(b.Trim());
        if (b.Length == 0) return "";
        while (b.Length > 8 && b.EndsWith("/")) b = b.Substring(0, b.Length - 1);
        return b;
    }

    string BuildPrompt()
    {
        if (!hotwords) return "";
        var words = new List<string>();
        foreach (var w in cfg.Hotwords) if (!string.IsNullOrEmpty(w) && !words.Contains(w)) words.Add(w);
        foreach (var w in sceneWords) if (!string.IsNullOrEmpty(w) && !words.Contains(w)) words.Add(w);
        if (words.Count == 0) return "";
        var sb = new StringBuilder();
        for (int i = 0; i < words.Count && i < 60; i++)
        {
            if (i > 0) sb.Append("、");
            sb.Append(words[i]);
            if (sb.Length > 300) break;
        }
        return sb.ToString();
    }

    void Upload()
    {
        try
        {
            byte[] audio;
            lock (pcm) audio = pcm.ToArray();
            // 0.1 秒以下基本是误触，直接判失败，省一次请求
            if (audio.Length < 3200) { Error = "录音太短"; return; }

            byte[] wav = WrapWav(audio, 16000, 1, 16);
            string baseUrl = BaseUrl();
            if (baseUrl.Length == 0)
            {
                Error = "接口地址必须是 https（本机 127.0.0.1 / localhost 除外），已拒绝发送";
                Paths.Log("openai: 拒绝非 https 的接口地址，未发起请求");
                return;
            }
            string url = baseUrl + "/audio/transcriptions";
            string bd = "----LangYuBoundary" + DateTime.Now.Ticks.ToString("x");

            var pre = new StringBuilder();
            pre.Append("--").Append(bd).Append("\r\n");
            pre.Append("Content-Disposition: form-data; name=\"file\"; filename=\"audio.wav\"\r\n");
            pre.Append("Content-Type: audio/wav\r\n\r\n");
            byte[] preB = Encoding.UTF8.GetBytes(pre.ToString());

            var post = new StringBuilder();
            post.Append("\r\n--").Append(bd).Append("\r\n");
            post.Append("Content-Disposition: form-data; name=\"model\"\r\n\r\n");
            post.Append(cfg.OpenAiModel).Append("\r\n");
            // 百炼兼容模式不认 language 字段，按服务地址判断而不是猜模型名
            bool isDashscope = baseUrl.IndexOf("dashscope", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!isDashscope)
            {
                post.Append("--").Append(bd).Append("\r\n");
                post.Append("Content-Disposition: form-data; name=\"language\"\r\n\r\nzh\r\n");
            }
            string prompt = BuildPrompt();
            if (prompt.Length > 0)
            {
                post.Append("--").Append(bd).Append("\r\n");
                post.Append("Content-Disposition: form-data; name=\"prompt\"\r\n\r\n");
                post.Append(prompt).Append("\r\n");
            }
            post.Append("--").Append(bd).Append("--\r\n");
            byte[] postB = Encoding.UTF8.GetBytes(post.ToString());

            Paths.Log("openai: 上传 " + wav.Length + " 字节 → " + url + "  模型=" + cfg.OpenAiModel);

            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "multipart/form-data; boundary=" + bd;
            req.Headers.Add("Authorization", "Bearer " + cfg.OpenAiKey);
            // 长句上传 + 远端识别都要时间：底 30 秒，再按音频时长追加（音频 1 秒 ≈ 32128 字节）
            int extra = (int)(audio.Length / 32.0) ;
            int budget = 30000 + (extra > 120000 ? 120000 : extra);
            req.Timeout = budget;
            req.ReadWriteTimeout = budget;
            req.KeepAlive = false;
            req.ContentLength = preB.Length + wav.Length + postB.Length;

            using (var s = req.GetRequestStream())
            {
                s.Write(preB, 0, preB.Length);
                s.Write(wav, 0, wav.Length);
                s.Write(postB, 0, postB.Length);
            }

            string resp = "";
            using (var r = (HttpWebResponse)req.GetResponse())
            {
                using (var sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                    resp = sr.ReadToEnd();
            }

            string got = JsonStr(resp, "\"text\"");
            if (got.Length == 0)
            {
                Error = "返回里没有 text 字段";
                Paths.Log("openai: 响应异常 " + Cut(resp, 300));
                return;
            }
            text = got;
            Paths.Log("openai: 识别成功 " + (text == null ? 0 : text.Length) + " 字");
        }
        catch (WebException we)
        {
            string detail = "";
            try
            {
                if (we.Response != null)
                {
                    using (var sr = new StreamReader(we.Response.GetResponseStream(), Encoding.UTF8))
                        detail = sr.ReadToEnd();
                }
            }
            catch { }
            string code = (we.Response != null)
                ? ((HttpWebResponse)we.Response).StatusCode.ToString()
                : we.Status.ToString();
            Error = "HTTP " + code + (detail.Length > 0 ? "：" + Cut(detail, 200) : "");
            Paths.Log("openai: 失败 " + Error);
        }
        catch (Exception ex)
        {
            Error = (ex.Message == null ? "" : ex.Message);
            Paths.Log("openai: 异常 " + Error);
        }
        finally { try { done.Set(); } catch { } }
    }

    static string Cut(string s, int n)
    {
        if (s == null) return "";
        return s.Length <= n ? s : s.Substring(0, n) + "…";
    }

    // 16 位单声道 PCM 前加 44 字节 WAV 头
    static byte[] WrapWav(byte[] pcmData, int rate, int channels, int bits)
    {
        int len = pcmData.Length;
        var o = new byte[44 + len];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(o, 0);
        BitConverter.GetBytes(36 + len).CopyTo(o, 4);
        Encoding.ASCII.GetBytes("WAVE").CopyTo(o, 8);
        Encoding.ASCII.GetBytes("fmt ").CopyTo(o, 12);
        BitConverter.GetBytes(16).CopyTo(o, 16);
        BitConverter.GetBytes((short)1).CopyTo(o, 20);
        BitConverter.GetBytes((short)channels).CopyTo(o, 22);
        BitConverter.GetBytes(rate).CopyTo(o, 24);
        BitConverter.GetBytes(rate * channels * bits / 8).CopyTo(o, 28);
        BitConverter.GetBytes((short)(channels * bits / 8)).CopyTo(o, 32);
        BitConverter.GetBytes((short)bits).CopyTo(o, 34);
        Encoding.ASCII.GetBytes("data").CopyTo(o, 36);
        BitConverter.GetBytes(len).CopyTo(o, 40);
        Buffer.BlockCopy(pcmData, 0, o, 44, len);
        return o;
    }

    // 取 JSON 里某个字符串字段。只认「键」的位置（前面是 { 或 ,），
    // 免得别的字段值里恰好出现同样的词就取错；转义按标准还原。
    static string JsonStr(string json, string key)
    {
        int from = 0;
        while (true)
        {
            int i = json.IndexOf(key, from, StringComparison.Ordinal);
            if (i < 0) return "";
            int p = i - 1;
            while (p >= 0 && (json[p] == ' ' || json[p] == '\t' || json[p] == '\r' || json[p] == '\n')) p--;
            if (p >= 0 && (json[p] == '{' || json[p] == ','))
            {
                int c = json.IndexOf(':', i + key.Length);
                if (c >= 0)
                {
                    int q = c + 1;
                    while (q < json.Length && (json[q] == ' ' || json[q] == '\t' || json[q] == '\r' || json[q] == '\n')) q++;
                    if (q < json.Length && json[q] == '"') return JsonUnescape(json, q + 1);
                }
            }
            from = i + key.Length;
        }
    }

    static string JsonUnescape(string json, int start)
    {
        var sb = new StringBuilder();
        for (int k = start; k < json.Length; k++)
        {
            char ch = json[k];
            if (ch == '\\')
            {
                if (k + 1 >= json.Length) break;
                char e = json[++k];
                if (e == 'n') sb.Append('\n');
                else if (e == 'r') sb.Append('\r');
                else if (e == 't') sb.Append('\t');
                else if (e == 'b') sb.Append('\b');
                else if (e == 'f') sb.Append('\f');
                else if (e == 'u' && k + 4 < json.Length)
                {
                    int cp;
                    if (int.TryParse(json.Substring(k + 1, 4), System.Globalization.NumberStyles.HexNumber,
                                     System.Globalization.CultureInfo.InvariantCulture, out cp))
                    {
                        sb.Append((char)cp);
                        k += 4;
                    }
                }
                else sb.Append(e);
            }
            else if (ch == '"') break;
            else sb.Append(ch);
        }
        return sb.ToString();
    }

    public void Dispose()
    {
        try { done.Dispose(); } catch { }
        try { lock (pcm) { pcm.Dispose(); } } catch { }
    }
}

}
