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
using System.Text;

namespace LangYu
{
    // ===== 文本后处理管线 =====
    // 语音识别的原始结果先过这条管线，再决定怎么落进输入框。
    // 每个 Stage 都是可插拔的：以后要接本地纠错模型、大模型润色、公司术语库，
    // 只需要 Register 一个函数，不动主流程。
    class PipelineContext
    {
        public string Process = "";
        public Scene Scene = Scene.Other;
        public string Source = "asr";
    }

    static class TextPipeline
    {
        public delegate string Stage(string text, PipelineContext ctx);

        static readonly List<Stage> stages = new List<Stage>();

        static TextPipeline()
        {
            Register(Normalize);
            Register(Terminology);
            Register(Punctuate);
        }

        public static void Register(Stage s)
        {
            if (s != null) stages.Add(s);
        }

        public static string Run(string raw, PipelineContext ctx)
        {
            if (raw == null) return "";
            string text = raw;
            foreach (Stage s in stages)
            {
                try { text = s(text, ctx); }
                catch (Exception ex) { Paths.Log("文本管线阶段异常，已跳过：" + ex.Message); }
                if (text == null) text = "";
            }
            return text;
        }

        // 1) 规范空白：中文之间不该出现空格，多空格压成一个
        static string Normalize(string text, PipelineContext ctx)
        {
            text = text.Replace("\r", " ").Replace("\n", " ").Trim();
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == ' ')
                {
                    bool prevCjk = sb.Length > 0 && IsCjk(sb[sb.Length - 1]);
                    bool nextCjk = i + 1 < text.Length && IsCjk(text[i + 1]);
                    if (prevCjk || nextCjk) continue;
                    if (sb.Length > 0 && sb[sb.Length - 1] == ' ') continue;
                }
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        static bool IsCjk(char c)
        {
            return (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3000 && c <= 0x303F) || (c >= 0xFF00 && c <= 0xFFEF);
        }

        // 2) 术语纠正：语音最容易听错的那几个词。
        //    出厂为空表，避免把任何个人业务名词写进源码；要加就写一行 { "听成的样子", "正确写法" }，
        //    左值不等于右值才会生效。
        static readonly string[,] terms = new string[0, 0];

        static string Terminology(string text, PipelineContext ctx)
        {
            for (int i = 0; i < terms.GetLength(0); i++)
            {
                string from = terms[i, 0];
                string to = terms[i, 1];
                if (from != to && text.IndexOf(from, StringComparison.Ordinal) >= 0)
                    text = text.Replace(from, to);
            }
            return text;
        }

        // 3) 标点收尾：聊天/文档补句号，代码和终端不补
        static readonly char[] enders = new char[] { '。', '！', '？', '，', '.', '!', '?', ',', ';', '；', '：', ':', '）', ')', '】', ']' };

        static string Punctuate(string text, PipelineContext ctx)
        {
            if (text.Length == 0) return text;
            if (!AppProfile.WantsPunctuation(ctx.Scene)) return text;
            char last = text[text.Length - 1];
            foreach (char e in enders) if (last == e) return text;
            return text + "。";
        }
    }
}
