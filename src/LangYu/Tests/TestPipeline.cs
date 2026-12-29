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

namespace LangYu
{
    static class TestPipeline
    {
        static void Main()
        {
            string[] cases = new string[]
            {
                "这个 项目 明天 上线 记得 复核",
                "把 会议 纪要 发到 群里",
                "这份 方案 需要 客户 确认",
                "审批 单 已经 提交 了"
            };
            foreach (string c in cases)
            {
                var chat = new PipelineContext();
                chat.Scene = Scene.Chat;
                var code = new PipelineContext();
                code.Scene = Scene.Code;
                Console.WriteLine("[in ] " + c);
                Console.WriteLine("[chat] " + TextPipeline.Run(c, chat));
                Console.WriteLine("[code] " + TextPipeline.Run(c, code));
                Console.WriteLine();
            }
            Console.WriteLine("scene(powershell) = " + AppProfile.Detect("powershell"));
            Console.WriteLine("scene(notepad)    = " + AppProfile.Detect("notepad"));
            Console.WriteLine("scene(wechat)     = " + AppProfile.Detect("wechat"));
            Console.WriteLine("scene(code)       = " + AppProfile.Detect("code"));
            Console.WriteLine("wantPunct(Code)   = " + AppProfile.WantsPunctuation(Scene.Code));
            Console.WriteLine("wantPunct(Chat)   = " + AppProfile.WantsPunctuation(Scene.Chat));
        }
    }
}
