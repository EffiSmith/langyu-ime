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
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LangYu
{
    // ===== 输入引擎层：热键解析、麦克风采集、识别传输、文本注入、托盘编排 =====
    class HotkeySpec
    {
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_SHIFT = 0x0004;
        public const uint MOD_WIN = 0x0008;

        public uint Mods;
        public uint Vk;
        public string Text;

        public static HotkeySpec Parse(string s)
        {
            var spec = new HotkeySpec();
            spec.Text = string.IsNullOrEmpty(s) ? "右Alt" : s.Trim();
            uint mods = 0;
            uint vk = 0;
            foreach (var raw in spec.Text.Split(new char[] { '+' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t = raw.Trim().ToLowerInvariant();
                if (t == "ctrl" || t == "control") mods |= MOD_CONTROL;
                else if (t == "alt") mods |= MOD_ALT;
                else if (t == "shift") mods |= MOD_SHIFT;
                else if (t == "win" || t == "windows") mods |= MOD_WIN;
                else { uint x = VkOf(t); if (x != 0) vk = x; }
            }
            if (vk == 0)
            {
                // 只写 Alt / Ctrl 时表示左右都认；写右Alt / 左Alt 就只认那一个
                if (mods == MOD_ALT) { mods = 0; vk = 0x12; spec.Text = "Alt"; }
                else if (mods == MOD_CONTROL) { mods = 0; vk = 0x11; spec.Text = "Ctrl"; }
                else if (mods == MOD_SHIFT) { mods = 0; vk = 0x10; spec.Text = "Shift"; }
                else if (mods == MOD_WIN) { mods = 0; vk = 0x5B; spec.Text = "Win"; }
                else { mods = 0; vk = 0xA5; spec.Text = "右Alt"; }
            }
            spec.Mods = mods;
            spec.Vk = vk;
            return spec;
        }

        static uint VkOf(string t)
        {
            if (t.Length == 1)
            {
                char ch = char.ToUpperInvariant(t[0]);
                if ((ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9')) return (uint)ch;
                if (ch == '`') return 0xC0;
                if (ch == '-') return 0xBD;
                if (ch == '=') return 0xBB;
            }
            if (t.Length >= 2 && t[0] == 'f')
            {
                int n;
                if (int.TryParse(t.Substring(1), out n) && n >= 1 && n <= 24) return (uint)(0x70 + n - 1);
            }
            switch (t)
            {
                case "space": return 0x20;
                case "esc":
                case "escape": return 0x1B;
                case "enter":
                case "return": return 0x0D;
                case "tab": return 0x09;
                case "backspace": return 0x08;
                case "capslock": return 0x14;
                case "insert": return 0x2D;
                case "home": return 0x24;
                case "end": return 0x23;
                case "pageup": return 0x21;
                case "pagedown": return 0x22;
                case "rcontrol":
                case "rctrl":
                case "右ctrl": return 0xA3;
                case "lcontrol":
                case "lctrl":
                case "左ctrl": return 0xA2;
                case "ralt":
                case "右alt": return 0xA5;
                case "lalt":
                case "左alt": return 0xA4;
                case "rshift":
                case "右shift": return 0xA1;
                case "lshift":
                case "左shift": return 0xA0;
                case "pause": return 0x13;
                case "scrolllock": return 0x91;
                case "apps": return 0x5D;
            }
            return 0;
        }
    }

    static class MicBoost
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            int OpenPropertyStore(int access, out IntPtr props);
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            int GetState(out int state);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(IntPtr p);
            int UnregisterControlChangeNotify(IntPtr p);
            int GetChannelCount(out int count);
            int SetMasterVolumeLevel(float level, ref Guid ctx);
            int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
            int GetMasterVolumeLevel(out float level);
            int GetMasterVolumeLevelScalar(out float level);
            int SetChannelVolumeLevel(uint ch, float level, ref Guid ctx);
            int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
            int GetChannelVolumeLevel(uint ch, out float level);
            int GetChannelVolumeLevelScalar(uint ch, out float level);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        public static string Boost()
        {
            try
            {
                var enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumerator());
                IMMDevice dev = null;
                int hr = enumerator.GetDefaultAudioEndpoint(1, 0, out dev);
                if (hr != 0 || dev == null) return "取默认麦克风失败 hr=" + hr;
                Guid iid = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
                object o = null;
                hr = dev.Activate(ref iid, 1, IntPtr.Zero, out o);
                if (hr != 0 || o == null) return "打开音量控制失败 hr=" + hr;
                var vol = (IAudioEndpointVolume)o;
                Guid ctx = Guid.Empty;
                float old = 0;
                vol.GetMasterVolumeLevelScalar(out old);
                bool mute = false;
                vol.GetMute(out mute);
                // 不做无条件的“强开麦到 100%”：用户音量正常时一律不动
                if (!mute && old >= 0.30f)
                {
                    return "麦克风音量 " + Math.Round(old * 100) + "%，静音 False，无需调整";
                }
                vol.SetMute(false, ref ctx);
                vol.SetMasterVolumeLevelScalar(1.0f, ref ctx);
                float now = 0;
                vol.GetMasterVolumeLevelScalar(out now);
                string id = "";
                try { dev.GetId(out id); } catch { }
                return "麦克风音量偏低或静音（" + Math.Round(old * 100) + "% / 静音 " + mute + "），已调到 " + Math.Round(now * 100) + "%";
            }
            catch (Exception ex)
            {
                return "麦克风音量调整失败：" + ex.Message;
            }
        }
    }

    class HudForm : Form
    {
        const int HUD_W = 272;
        const int HUD_H = 56;
        public Action StopRequested;
        public Action<int, int> PosChanged;
        public int WantX = -1;
        public int WantY = -1;
        bool dragging = false;
        bool moved = false;
        Point dragFrom = Point.Empty;
        Point dragOrigin = Point.Empty;
        int state = 0;   // 0 隐藏 1 录音 2 识别中 3 成功 4 失败
        string msg = "";
        string sub = "已上屏";
        int phase = 0;
        int rms = 0;
        float dpi = 1f;
        readonly System.Windows.Forms.Timer timer;
        readonly Font font;
        readonly Font fontSmall;
        DateTime since = DateTime.Now;

        [DllImport("user32.dll")] static extern uint GetDpiForSystem();
        [DllImport("user32.dll", EntryPoint="SetCapture")] static extern IntPtr HudCap(IntPtr h);
        [DllImport("user32.dll", EntryPoint="ReleaseCapture")] static extern bool HudRelCap();

        int S(int v) { return (int)Math.Round(v * dpi); }

        public HudForm()
        {
            try { uint d = GetDpiForSystem(); if (d >= 96) dpi = d / 96f; } catch { dpi = 1f; }

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(30, 32, 42);
            DoubleBuffered = true;
            Size = new Size(S(HUD_W), S(HUD_H));
            font = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Regular, GraphicsUnit.Point);
            fontSmall = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
            timer = new System.Windows.Forms.Timer();
            timer.Interval = 40;
            timer.Tick += delegate { phase++; TimerTick(); };
            IntPtr h = Handle;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            try
            {
                using (var p = Rounded(new Rectangle(0, 0, Width, Height), S(18)))
                    Region = new Region(p);
            }
            catch { }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE，不抢焦点
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
                return cp;
            }
        }

        public void ShowRecording()
        {
            if (InvokeRequired) { BeginInvoke(new Action(ShowRecording)); return; }
            state = 1; msg = ""; rms = 0; since = DateTime.Now;
            Place(); if (!Visible) Show(); timer.Start(); Invalidate();
        }

        public void ShowBusy()
        {
            if (InvokeRequired) { BeginInvoke(new Action(ShowBusy)); return; }
            state = 2; msg = ""; since = DateTime.Now;
            Place(); if (!Visible) Show(); timer.Start(); Invalidate();
        }

        public void ShowDone(string text)
        {
            ShowDoneLabel("已上屏", text);
        }

        public void ShowDoneLabel(string label, string text)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string, string>(ShowDoneLabel), label, text); return; }
            state = 3; sub = label; msg = Trim(text, 13); since = DateTime.Now;
            Place(); if (!Visible) Show(); timer.Start(); Invalidate();
        }

        public void ShowError(string text)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(ShowError), text); return; }
            state = 4; msg = Trim(text, 13); since = DateTime.Now;
            Place(); if (!Visible) Show(); timer.Start(); Invalidate();
        }

        public void HideNow()
        {
            if (InvokeRequired) { BeginInvoke(new Action(HideNow)); return; }
            state = 0; timer.Stop();
            try { Hide(); } catch { }
        }

        public void SetRms(int v) { rms = v; }

        static string Trim(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            return s.Length <= n ? s : s.Substring(0, n) + "…";
        }

        public void UseSavedPos(int x, int y)
        {
            WantX = x; WantY = y;
        }

        void Place()
        {
            try
            {
                var wa = Screen.PrimaryScreen.WorkingArea;
                int x = WantX, y = WantY;
                if (x < 0 || y < 0 || x > wa.Right - S(60) || y > wa.Bottom - S(30))
                {
                    x = wa.X + (wa.Width - Width) / 2;
                    y = wa.Bottom - Height - S(120);
                }
                Location = new Point(x, y);
            }
            catch { }
        }

        internal static void Dbg(string s)
        {
            try { File.AppendAllText(Paths.LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " HUD " + s + "\r\n", Encoding.UTF8); } catch { }
        }

        // 这个浮窗是 WS_EX_NOACTIVATE，WinForms 的 MouseUp 有时配不上对，
        // 所以点击直接走窗口消息，保证「点一下就停」永远有效。
        protected override void WndProc(ref Message m)
        {
            const int WM_LBUTTONDOWN = 0x0201;
            const int WM_LBUTTONUP = 0x0202;
            const int WM_LBUTTONDBLCLK = 0x0203;
            const int WM_MOUSEMOVE = 0x0200;
            const int WM_RBUTTONUP = 0x0205;

            if (m.Msg == WM_LBUTTONDOWN || m.Msg == WM_LBUTTONDBLCLK)
            {
                dragging = true;
                moved = false;
                dragFrom = Cursor.Position;
                dragOrigin = Location;
                try { HudCap(Handle); } catch { }
                return;
            }
            if (m.Msg == WM_MOUSEMOVE)
            {
                if (dragging)
                {
                    var now = Cursor.Position;
                    int dx = now.X - dragFrom.X, dy = now.Y - dragFrom.Y;
                    if (Math.Abs(dx) > 4 || Math.Abs(dy) > 4)
                    {
                        moved = true;
                        Location = new Point(dragOrigin.X + dx, dragOrigin.Y + dy);
                    }
                }
                base.WndProc(ref m);
                return;
            }
            if (m.Msg == WM_LBUTTONUP || m.Msg == WM_RBUTTONUP)
            {
                bool wasDrag = moved || Math.Abs(Cursor.Position.X - dragFrom.X) > 4 || Math.Abs(Cursor.Position.Y - dragFrom.Y) > 4;
                dragging = false;
                try { HudRelCap(); } catch { }
                if (wasDrag)
                {
                    WantX = Location.X; WantY = Location.Y;
                    if (PosChanged != null) { try { PosChanged(Location.X, Location.Y); } catch { } }
                    return;
                }
                if (state == 1)
                {
                    // 录音时点浮条任何地方都算「停」；点下去立刻切「识别中」，让手上有反馈
                    Dbg("click state=1");
                    state = 2; msg = ""; since = DateTime.Now; Invalidate();
                    if (StopRequested != null) { try { StopRequested(); } catch { } }
                }
                else if (state >= 2)
                {
                    HideNow();
                }
                return;
            }
            base.WndProc(ref m);
        }

        Rectangle StopRect()
        {
            return new Rectangle(Width - S(72), (Height - S(30)) / 2, S(60), S(30));
        }

        void TimerTick()
        {
            if (state == 3 || state == 4)
            {
                if ((DateTime.Now - since).TotalMilliseconds > 2200) { HideNow(); return; }
            }
            // 「识别中」最多挂 6 秒，防止极端情况下卡住不收
            if (state == 2 && (DateTime.Now - since).TotalMilliseconds > 6000) { HideNow(); return; }
            Invalidate();
        }

        internal Bitmap Snapshot(int st, int ph, int rmsv, string m)
        {
            int s0 = state, p0 = phase, r0 = rms;
            string m0 = msg;
            state = st; phase = ph; rms = rmsv; msg = m;
            var bmp = new Bitmap(Width, Height);
            using (var g = Graphics.FromImage(bmp))
            {
                using (var clip = Rounded(new Rectangle(0, 0, Width, Height), S(18)))
                    g.SetClip(clip);
                using (var pe = new PaintEventArgs(g, new Rectangle(0, 0, Width, Height)))
                    OnPaint(pe);
            }
            state = s0; phase = p0; rms = r0; msg = m0;
            return bmp;
        }

        static GraphicsPath Rounded(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = radius * 2;
            if (d > r.Height) d = r.Height;
            if (d > r.Width) d = r.Width;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            using (var bg = new LinearGradientBrush(new Rectangle(0, 0, Width, Height + 1),
                Color.FromArgb(255, 39, 43, 61), Color.FromArgb(255, 22, 25, 37), LinearGradientMode.Vertical))
                g.FillRectangle(bg, 0, 0, Width, Height);

            using (var hl = new Pen(Color.FromArgb(26, 255, 255, 255), Math.Max(1f, dpi)))
                g.DrawLine(hl, S(30), S(1), Width - S(30), S(1));

            var sfNear = new StringFormat();
            sfNear.LineAlignment = StringAlignment.Center;
            sfNear.Alignment = StringAlignment.Near;

            var accent = Color.FromArgb(91, 123, 255);
            var light = Color.FromArgb(143, 168, 255);
            var textMain = Color.FromArgb(238, 241, 250);
            var textDim = Color.FromArgb(152, 161, 184);
            int midY = Height / 2;

            if (state == 1)
            {
                int blink = 130 + (phase % 20) * 6;
                using (var ring = new SolidBrush(Color.FromArgb(60, 255, 91, 106)))
                    g.FillEllipse(ring, S(12), midY - S(8), S(16), S(16));
                using (var b = new SolidBrush(Color.FromArgb(Math.Min(255, blink), 255, 91, 106)))
                    g.FillEllipse(b, S(16), midY - S(4), S(8), S(8));

                double norm = Math.Min(1.0, rms / 1500.0);
                if (norm < 0.26) norm = 0.26;
                for (int i = 0; i < 13; i++)
                {
                    double w = 0.18 + 0.82 * Math.Abs(Math.Sin(phase * 0.19 + i * 0.52));
                    int hh = (int)(S(5) + S(20) * norm * w);
                    if (hh < S(5)) hh = S(5);
                    if (hh > S(25)) hh = S(25);
                    var rr = new Rectangle(S(35) + i * S(5), midY - hh / 2, S(2), hh);
                    int alpha = 120 + (i * 6) % 120;
                    using (var path = Rounded(rr, S(1)))
                    using (var b = new SolidBrush(Color.FromArgb(alpha, i % 3 == 0 ? light : accent)))
                        g.FillPath(b, path);
                }
                g.DrawString("正在听", font, new SolidBrush(textMain), new RectangleF(S(102), 0, S(96), Height), sfNear);

                var sr = StopRect();
                using (var p = Rounded(sr, S(15)))
                using (var b = new SolidBrush(Color.FromArgb(26, 255, 255, 255)))
                    g.FillPath(b, p);
                using (var p2 = Rounded(sr, S(15)))
                using (var pen = new Pen(Color.FromArgb(52, 255, 255, 255), Math.Max(1f, dpi)))
                    g.DrawPath(pen, p2);
                var sfC = new StringFormat();
                sfC.Alignment = StringAlignment.Center;
                sfC.LineAlignment = StringAlignment.Center;
                g.DrawString("停止", fontSmall, new SolidBrush(textMain), sr, sfC);
            }
            else if (state == 2)
            {
                for (int i = 0; i < 3; i++)
                {
                    int k = (phase / 3 + i) % 3;
                    int sz = k == 0 ? S(9) : S(6);
                    using (var b = new SolidBrush(Color.FromArgb(k == 0 ? 255 : 110, accent)))
                        g.FillEllipse(b, S(22) + i * S(14), midY - sz / 2, sz, sz);
                }
                g.DrawString("识别中…", font, new SolidBrush(textMain), new RectangleF(S(78), 0, Width - S(90), Height), sfNear);
            }
            else if (state == 3 || state == 4)
            {
                bool ok = state == 3;
                Color badge = ok ? Color.FromArgb(61, 213, 152) : Color.FromArgb(255, 159, 67);
                Color halo = ok ? Color.FromArgb(60, 61, 213, 152) : Color.FromArgb(60, 255, 159, 67);
                using (var b = new SolidBrush(halo))
                    g.FillEllipse(b, S(12), midY - S(14), S(28), S(28));
                using (var b = new SolidBrush(badge))
                    g.FillEllipse(b, S(17), midY - S(9), S(18), S(18));
                using (var p = new Pen(Color.White, Math.Max(1.6f, 2f * dpi)))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    if (ok)
                        g.DrawLines(p, new Point[] {
                            new Point(S(21), midY - S(1)),
                            new Point(S(24), midY + S(2)),
                            new Point(S(31), midY - S(5)) });
                    else
                    {
                        g.DrawLine(p, S(26), midY - S(4), S(26), midY + S(1));
                        g.DrawLine(p, S(26), midY + S(4), S(26), midY + S(5));
                    }
                }
                g.DrawString(msg.Length > 0 ? msg : (ok ? "已上屏" : "没听清"), font, new SolidBrush(textMain),
                    new RectangleF(S(48), 0, Width - S(58), Height), sfNear);
            }
        }
    }

    class WsClient : IDisposable
    {
        TcpClient tcp;
        Stream stream;
        readonly object sendLock = new object();
        static readonly System.Security.Cryptography.RandomNumberGenerator rngMask =
            System.Security.Cryptography.RandomNumberGenerator.Create();

        public void Connect(string url)
        {
            var uri = new Uri(url);
            string hostName = uri.Host;
            int port = uri.Scheme == "wss" ? 443 : 80;
            if (uri.Port > 0) port = uri.Port;
            tcp = new TcpClient();
            tcp.NoDelay = true;
            tcp.Connect(hostName, port);
            if (uri.Scheme == "wss")
            {
                var ssl = new System.Net.Security.SslStream(tcp.GetStream(), false);
                // 不写死协议版本：交给系统按双方能力协商（可上到 TLS 1.3，也可回落到服务端要求的 1.2）
                ssl.AuthenticateAsClient(hostName);
                stream = ssl;
            }
            else stream = tcp.GetStream();
            stream.ReadTimeout = 20000;
            stream.WriteTimeout = 20000;

            string key = Convert.ToBase64String(Guid.NewGuid().ToByteArray());
            string req = "GET " + uri.PathAndQuery + " HTTP/1.1\r\n" +
                         "Host: " + hostName + "\r\n" +
                         "Upgrade: websocket\r\n" +
                         "Connection: Upgrade\r\n" +
                         "Sec-WebSocket-Key: " + key + "\r\n" +
                         "Sec-WebSocket-Version: 13\r\n\r\n";
            var rb = Encoding.ASCII.GetBytes(req);
            stream.Write(rb, 0, rb.Length);
            stream.Flush();

            var head = new StringBuilder();
            var one = new byte[1];
            while (true)
            {
                int n = stream.Read(one, 0, 1);
                if (n <= 0) throw new Exception("握手无响应");
                head.Append((char)one[0]);
                if (head.Length >= 4 && head.ToString(head.Length - 4, 4) == "\r\n\r\n") break;
                if (head.Length > 8192) throw new Exception("握手响应异常");
            }
            string h = head.ToString();
            if (h.IndexOf(" 101 ") < 0) throw new Exception("握手失败: " + h.Split('\n')[0].Trim());
            // 校验服务端回执，防止中间人伪造 101 应答
            string expect = Convert.ToBase64String(
                System.Security.Cryptography.SHA1.Create().ComputeHash(
                    Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            if (h.IndexOf(expect) < 0) throw new Exception("握手校验失败：Sec-WebSocket-Accept 不匹配");
        }

        void WriteFrame(int opcode, byte[] payload)
        {
            var frame = new MemoryStream();
            frame.WriteByte((byte)(0x80 | opcode));
            int L = payload.Length;
            if (L < 126) frame.WriteByte((byte)(0x80 | L));
            else if (L < 65536) { frame.WriteByte((byte)(0x80 | 126)); frame.WriteByte((byte)(L >> 8)); frame.WriteByte((byte)(L & 0xFF)); }
            else
            {
                frame.WriteByte((byte)(0x80 | 127));
                for (int i = 7; i >= 0; i--) frame.WriteByte((byte)(((long)L) >> (8 * i)));
            }
            var mask = new byte[4];
            rngMask.GetBytes(mask);
            frame.Write(mask, 0, 4);
            for (int i = 0; i < payload.Length; i++) frame.WriteByte((byte)(payload[i] ^ mask[i % 4]));
            var data = frame.ToArray();
            lock (sendLock) { stream.Write(data, 0, data.Length); stream.Flush(); }
        }

        public void SendText(string text)
        {
            WriteFrame(1, Encoding.UTF8.GetBytes(text));
        }

        void ReadFull(byte[] buf, int len)
        {
            int got = 0;
            while (got < len)
            {
                int n = stream.Read(buf, got, len - got);
                if (n <= 0) throw new Exception("连接已断开");
                got += n;
            }
        }

        public string ReceiveText()
        {
            var ms = new MemoryStream();
            while (true)
            {
                int b0 = stream.ReadByte();
                if (b0 < 0) return null;
                int b1 = stream.ReadByte();
                if (b1 < 0) return null;
                bool fin = (b0 & 0x80) != 0;
                int opcode = b0 & 0x0F;
                long len = b1 & 0x7F;
                if (len == 126)
                {
                    var h2 = new byte[2]; ReadFull(h2, 2);
                    len = (h2[0] << 8) | h2[1];
                }
                else if (len == 127)
                {
                    var h8 = new byte[8]; ReadFull(h8, 8);
                    len = 0;
                    for (int i = 0; i < 8; i++) len = (len << 8) | h8[i];
                }
                bool masked = (b1 & 0x80) != 0;
                byte[] mask = null;
                if (masked) { mask = new byte[4]; ReadFull(mask, 4); }
                if (len > 4194304L) throw new Exception("帧过大，已断开");
                var buf = new byte[(int)len];
                if (len > 0) ReadFull(buf, (int)len);
                if (masked) for (int i = 0; i < buf.Length; i++) buf[i] ^= mask[i % 4];
                if (opcode == 8) return null;
                if (opcode == 9) { WriteFrame(10, buf); continue; }
                if (opcode == 10) continue;
                if (opcode == 1 || opcode == 0)
                {
                    ms.Write(buf, 0, buf.Length);
                    if (fin) return Encoding.UTF8.GetString(ms.ToArray());
                }
            }
        }

        public void Dispose()
        {
            try { if (stream != null) stream.Close(); } catch { }
            try { if (tcp != null) tcp.Close(); } catch { }
            stream = null; tcp = null;
        }
    }

    class AsrClient : IDisposable
    {
        readonly Config cfg;
        WsClient ws;
        OpenAiAsr http;   // provider=openai 时走这条，对外暴露的方法完全一致
        readonly StringBuilder text = new StringBuilder();
        readonly ManualResetEventSlim done = new ManualResetEventSlim(false);
        int seq = 0;
        public string Error = "";
        public int Code = -1;
        public bool EnableHotwords = true;
        public static readonly List<string> DebugRaw = new List<string>();

        public AsrClient(Config c) { cfg = c; }

        static string Rfc1123()
        {
            return DateTime.UtcNow.ToString("ddd, dd MMM yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + " GMT";
        }

        public string BuildUrl()
        {
            string date = Rfc1123();
            string origin = "host: " + cfg.Host + "\ndate: " + date + "\nGET " + cfg.Path + " HTTP/1.1";
            using (var hmac = new System.Security.Cryptography.HMACSHA256(Encoding.UTF8.GetBytes(cfg.ApiSecret)))
            {
                string sig = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(origin)));
                string authOrigin = "api_key=\"" + cfg.ApiKey + "\", algorithm=\"hmac-sha256\", headers=\"host date request-line\", signature=\"" + sig + "\"";
                string auth = Convert.ToBase64String(Encoding.UTF8.GetBytes(authOrigin));
                return "wss://" + cfg.Host + cfg.Path + "?host=" + cfg.Host +
                       "&date=" + Uri.EscapeDataString(date) + "&authorization=" + Uri.EscapeDataString(auth);
            }
        }

        static string JsonEscape(string s)
        {
            var sb = new StringBuilder();
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                        else sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }

        // 场景热词：由上层按当前应用注入，与用户热词合并后一起下发
        public string[] SceneWords = new string[0];

        string ContextParam()
        {
            if (!EnableHotwords) return "";
            var words = new List<string>();
            foreach (var w in cfg.Hotwords) if (!string.IsNullOrEmpty(w) && !words.Contains(w)) words.Add(w);
            foreach (var w in SceneWords) if (!string.IsNullOrEmpty(w) && !words.Contains(w)) words.Add(w);
            if (words.Count == 0) return "";
            var sb = new StringBuilder();
            sb.Append("{\"bias\":{\"hotword\":[");
            for (int i = 0; i < words.Count && i < 120; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append("{\"text\":\"").Append(JsonEscape(words[i])).Append("\",\"weight\":0.9}");
            }
            sb.Append("]}}");
            string inner = sb.ToString();
            if (inner.Length > 1900) return "";
            return ",\"context\":\"" + JsonEscape(inner) + "\"";
        }

        public void Connect()
        {
            if (cfg.Provider == "openai")
            {
                http = new OpenAiAsr(cfg, SceneWords, EnableHotwords);
                Paths.Log("ASR：OpenAI 兼容接口 " + cfg.OpenAiBase + "，模型=" + cfg.OpenAiModel);
                return;
            }
            ws = new WsClient();
            ws.Connect(BuildUrl());
            var t = new Thread(ReceiveLoop);
            t.IsBackground = true;
            t.Start();
        }

        void ReceiveLoop()
        {
            try
            {
                while (true)
                {
                    string m = ws.ReceiveText();
                    if (m == null) { Paths.Log("ASR：服务端关闭连接（未返回识别结果）"); return; }
                    HandleMessage(m);
                }
            }
            catch (Exception ex)
            {
                // 连接收尾时的主动关闭（Dispose / Abort / 关闭帧）会让阻塞中的 Receive 抛 IOException，
                // 这不是故障，记了只会污染日志、还会让上层误报「识别出错」。
                if (IsCloseNoise(ex)) { Paths.Log("ASR：连接已收尾（正常关闭）"); }
                else { Error = ex.Message; Paths.Log("ASR 异常: " + ex.Message); }
            }
            finally { done.Set(); }
        }

        static bool IsCloseNoise(Exception ex)
        {
            if (ex is ObjectDisposedException) return true;
            string m = (ex.Message == null) ? "" : ex.Message;
            return m.IndexOf("WSACancelBlockingCall", StringComparison.Ordinal) >= 0
                || m.IndexOf("封锁操作", StringComparison.Ordinal) >= 0
                || m.IndexOf("无法从传输连接中读取数据", StringComparison.Ordinal) >= 0
                || m.IndexOf("已中止", StringComparison.Ordinal) >= 0
                || m.IndexOf("aborted", StringComparison.OrdinalIgnoreCase) >= 0
                || m.IndexOf("closed", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void HandleMessage(string json)
        {
            DebugRaw.Add(json.Length > 400 ? json.Substring(0, 400) : json);
            Paths.Log("ASR帧[" + DebugRaw.Count + "]: " + json.Length + " 字节");
            int code = JsonInt(json, "\"code\"");
            if (code >= 0) Code = code;
            if (Code != 0 && Code != -1)
            {
                Error = "code=" + Code + " " + JsonStr(json, "\"message\"");
                done.Set();
                return;
            }
            string b64 = JsonStr(json, "\"text\"");
            if (!string.IsNullOrEmpty(b64))
            {
                try
                {
                    string inner = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
                    var words = new StringBuilder();
                    int p = 0;
                    while (true)
                    {
                        int idx = inner.IndexOf("\"w\":\"", p);
                        if (idx < 0) break;
                        int s = idx + 5;
                        int e = inner.IndexOf('"', s);
                        if (e < 0) break;
                        words.Append(inner.Substring(s, e - s));
                        p = e + 1;
                    }
                    if (words.Length > 0) { lock (text) { text.Append(words.ToString()); } }
                }
                catch { }
            }
            if (json.IndexOf("\"status\":2", StringComparison.Ordinal) >= 0) done.Set();
        }

        static int JsonInt(string json, string key)
        {
            int i = json.IndexOf(key, StringComparison.Ordinal);
            if (i < 0) return -1;
            i = json.IndexOf(':', i);
            if (i < 0) return -1;
            int j = i + 1;
            while (j < json.Length && (json[j] == ' ')) j++;
            int k = j;
            while (k < json.Length && (char.IsDigit(json[k]) || json[k] == '-')) k++;
            int v;
            if (int.TryParse(json.Substring(j, k - j), out v)) return v;
            return -1;
        }

        static string JsonStr(string json, string key)
        {
            int i = json.IndexOf(key, StringComparison.Ordinal);
            if (i < 0) return "";
            i = json.IndexOf(':', i);
            if (i < 0) return "";
            int q1 = json.IndexOf('"', i);
            if (q1 < 0) return "";
            int q2 = json.IndexOf('"', q1 + 1);
            if (q2 < 0) return "";
            return json.Substring(q1 + 1, q2 - q1 - 1);
        }

        void SendRaw(string json)
        {
            ws.SendText(json);
        }

        public void SendFirst(byte[] pcm)
        {
            if (http != null) { http.Append(pcm); return; }
            string b64 = Convert.ToBase64String(pcm);
            string json = "{\"header\":{\"app_id\":\"" + cfg.AppId + "\",\"status\":0},\"parameter\":{\"iat\":{" +
                "\"domain\":\"spark_asr_v2\",\"language\":\"zh_cn\",\"accent\":\"mandarin\"" + ContextParam() + "," +
                "\"result\":{\"encoding\":\"utf8\",\"compress\":\"raw\",\"format\":\"json\"}}}," +
                "\"payload\":{\"audio\":{\"encoding\":\"raw\",\"sample_rate\":16000,\"channels\":1,\"bit_depth\":16," +
                "\"seq\":" + (++seq) + ",\"status\":0,\"audio\":\"" + b64 + "\"}}}";
            SendRaw(json);
        }

        public void SendNext(byte[] pcm)
        {
            if (http != null) { http.Append(pcm); return; }
            string b64 = Convert.ToBase64String(pcm);
            string json = "{\"header\":{\"app_id\":\"" + cfg.AppId + "\",\"status\":1},\"payload\":{\"audio\":{" +
                "\"encoding\":\"raw\",\"sample_rate\":16000,\"channels\":1,\"bit_depth\":16,\"seq\":" + (++seq) +
                ",\"status\":1,\"audio\":\"" + b64 + "\"}}}";
            SendRaw(json);
        }

        public void SendLast()
        {
            if (http != null) { http.StartRequest(); return; }
            string json = "{\"header\":{\"app_id\":\"" + cfg.AppId + "\",\"status\":2},\"payload\":{\"audio\":{" +
                "\"encoding\":\"raw\",\"sample_rate\":16000,\"channels\":1,\"bit_depth\":16,\"seq\":" + (++seq) +
                ",\"status\":2,\"audio\":\"\"}}}";
            SendRaw(json);
        }

        public string WaitResult(int timeoutMs)
        {
            if (http != null)
            {
                string got = http.Wait(timeoutMs);
                if (got == null) Error = http.Error;
                return got;
            }
            if (!done.Wait(timeoutMs)) { Error = "等结果超时"; return null; }
            string s;
            lock (text) { s = text.ToString(); }
            return s;
        }

        public void Dispose()
        {
            try { if (ws != null) ws.Dispose(); } catch { }
            try { if (http != null) http.Dispose(); } catch { }
        }
    }

    class Mic : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct WAVEFORMATEX { public short wFormatTag; public short nChannels; public int nSamplesPerSec; public int nAvgBytesPerSec; public short nBlockAlign; public short wBitsPerSample; public short cbSize; }
        [StructLayout(LayoutKind.Sequential)]
        struct WAVEHDR { public IntPtr lpData; public int dwBufferLength; public int dwBytesRecorded; public IntPtr dwUser; public int dwFlags; public int dwLoops; public IntPtr lpNext; public IntPtr reserved; }
        delegate void WaveInProc(IntPtr hwi, int uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2);

        [DllImport("winmm.dll")] static extern int waveInGetNumDevs();
        [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr hwi, int uDeviceID, ref WAVEFORMATEX pwfx, WaveInProc cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr hwi, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr hwi, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInStart(IntPtr hwi);
        [DllImport("winmm.dll")] static extern int waveInStop(IntPtr hwi);
        [DllImport("winmm.dll")] static extern int waveInReset(IntPtr hwi);
        [DllImport("winmm.dll")] static extern int waveInClose(IntPtr hwi);

        const int WIM_DATA = 0x3C0;
        const int CALLBACK_FUNCTION = 0x30000;
        const int BUFFERS = 6;
        const int BUFSIZE = 3200; // 100ms @16k mono 16bit

        IntPtr hwi = IntPtr.Zero;
        readonly IntPtr[] hdrs = new IntPtr[BUFFERS];
        readonly IntPtr[] bufs = new IntPtr[BUFFERS];
        WaveInProc proc;
        public readonly MemoryStream Pcm = new MemoryStream();
        public volatile bool Overflow = false;
        public volatile bool Disposing = false;
        public volatile bool Stopped = false;
        public volatile int LastRms = 0;
        public volatile int CallbackCount = 0;
        public volatile int AddFailCount = 0;
        public volatile int LastAddError = 0;
        readonly object gate = new object();

        public bool Start()
        {
            if (waveInGetNumDevs() == 0) return false;
            var fmt = new WAVEFORMATEX();
            fmt.wFormatTag = 1; fmt.nChannels = 1; fmt.nSamplesPerSec = 16000;
            fmt.wBitsPerSample = 16; fmt.nBlockAlign = 2; fmt.nAvgBytesPerSec = 32000; fmt.cbSize = 0;
            proc = new WaveInProc(OnData);
            int rc = waveInOpen(out hwi, 0, ref fmt, proc, IntPtr.Zero, CALLBACK_FUNCTION);
            if (rc != 0) return false;
            int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
            for (int i = 0; i < BUFFERS; i++)
            {
                bufs[i] = Marshal.AllocHGlobal(BUFSIZE);
                IntPtr h = Marshal.AllocHGlobal(hdrSize);
                var hdr = new WAVEHDR();
                hdr.lpData = bufs[i]; hdr.dwBufferLength = BUFSIZE;
                Marshal.StructureToPtr(hdr, h, false);
                waveInPrepareHeader(hwi, h, hdrSize);
                waveInAddBuffer(hwi, h, hdrSize);
                hdrs[i] = h;
            }
            waveInStart(hwi);
            return true;
        }

        void OnData(IntPtr h, int msg, IntPtr inst, IntPtr param1, IntPtr param2)
        {
            if (msg != WIM_DATA) return;
            CallbackCount++;
            int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
            var hdr = (WAVEHDR)Marshal.PtrToStructure(param1, typeof(WAVEHDR));
            if (hdr.dwBytesRecorded > 0)
            {
                var tmp = new byte[hdr.dwBytesRecorded];
                Marshal.Copy(hdr.lpData, tmp, 0, tmp.Length);
                if (!Stopped)
                {
                    lock (gate)
                    {
                        if (Pcm.Length < 16000 * 2 * 58) Pcm.Write(tmp, 0, tmp.Length);
                        else Overflow = true;
                    }
                    long sq = 0;
                    int cnt = tmp.Length / 2;
                    for (int i = 0; i < cnt; i++)
                    {
                        short v = (short)(tmp[i * 2] | (tmp[i * 2 + 1] << 8));
                        sq += (long)v * v;
                    }
                    if (cnt > 0) LastRms = (int)Math.Sqrt(sq / (double)cnt);
                }
            }
            hdr.dwBytesRecorded = 0;
            hdr.dwFlags &= ~1; // 清掉 WHDR_DONE，保留 WHDR_PREPARED
            Marshal.StructureToPtr(hdr, param1, false);
            if (hwi != IntPtr.Zero && !Overflow && !Disposing)
            {
                int rc = waveInAddBuffer(hwi, param1, hdrSize);
                if (rc != 0) { AddFailCount++; LastAddError = rc; }
            }
        }

        public byte[] Snapshot(int from)
        {
            lock (gate)
            {
                long len = Pcm.Length;
                if (len <= from) return new byte[0];
                var arr = Pcm.ToArray();
                var outArr = new byte[len - from];
                Array.Copy(arr, from, outArr, 0, outArr.Length);
                return outArr;
            }
        }

        public int Length { get { lock (gate) { return (int)Pcm.Length; } } }

        public void Dispose()
        {
            if (hwi == IntPtr.Zero) return;
            Disposing = true;
            try { waveInStop(hwi); } catch { }
            Thread.Sleep(150);
            try { waveInReset(hwi); } catch { }
            Thread.Sleep(150);
            int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
            for (int i = 0; i < BUFFERS; i++)
            {
                if (hdrs[i] != IntPtr.Zero)
                {
                    try { waveInUnprepareHeader(hwi, hdrs[i], hdrSize); } catch { }
                    Marshal.FreeHGlobal(hdrs[i]);
                }
                if (bufs[i] != IntPtr.Zero) Marshal.FreeHGlobal(bufs[i]);
            }
            try { waveInClose(hwi); } catch { }
            hwi = IntPtr.Zero;
        }
    }

    static class Output
    {
        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        struct HARDWAREINPUT { public uint uMsg; public ushort wParamL; public ushort wParamH; }
        [StructLayout(LayoutKind.Explicit)]
        struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct INPUT { public int type; public INPUTUNION u; }

        [DllImport("user32.dll", SetLastError = true)]
        static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        const int INPUT_KEYBOARD = 1;
        const uint KEYEVENTF_UNICODE = 0x0004;
        const uint KEYEVENTF_KEYUP = 0x0002;

        public static bool TypeText(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            var list = new List<INPUT>();
            foreach (char ch in s)
            {
                INPUT down = new INPUT();
                down.type = INPUT_KEYBOARD;
                down.u.ki.wScan = (ushort)ch;
                down.u.ki.dwFlags = KEYEVENTF_UNICODE;
                list.Add(down);
                INPUT up = new INPUT();
                up.type = INPUT_KEYBOARD;
                up.u.ki.wScan = (ushort)ch;
                up.u.ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;
                list.Add(up);
            }
            var arr = list.ToArray();
            uint done = SendInput((uint)arr.Length, arr, Marshal.SizeOf(typeof(INPUT)));
            return done == (uint)arr.Length;
        }

        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr hWnd);

        // 把可能残留按住的修饰键放开，避免注入的字符被当成快捷键吞掉
        public static void ReleaseModifiers()
        {
            uint[] mods = new uint[] { 0x11, 0x12, 0x10, 0x5B, 0xA2, 0xA3, 0xA4, 0xA5, 0xA0, 0xA1, 0x5C };
            var list = new List<INPUT>();
            foreach (var vk in mods)
            {
                INPUT up = new INPUT();
                up.type = INPUT_KEYBOARD;
                up.u.ki.wVk = (ushort)vk;
                up.u.ki.dwFlags = KEYEVENTF_KEYUP;
                list.Add(up);
            }
            var arr = list.ToArray();
            SendInput((uint)arr.Length, arr, Marshal.SizeOf(typeof(INPUT)));
        }

        // 分小批发送，给 Chromium/Electron 这类应用留出处理时间；失败返回 false
        public static bool TypeTextChunked(string s, IntPtr target)
        {
            if (string.IsNullOrEmpty(s)) return false;
            try
            {
                ReleaseModifiers();
                IntPtr fg = GetForegroundWindow();
                if (target != IntPtr.Zero && fg != target)
                {
                    SetForegroundWindow(target);
                    for (int w = 0; w < 12; w++)
                    {
                        Thread.Sleep(25);
                        if (GetForegroundWindow() == target) break;
                    }
                }
                int i = 0;
                while (i < s.Length)
                {
                    int n = Math.Min(10, s.Length - i);
                    var list = new List<INPUT>();
                    for (int k = 0; k < n; k++)
                    {
                        char ch = s[i + k];
                        INPUT down = new INPUT();
                        down.type = INPUT_KEYBOARD;
                        down.u.ki.wScan = (ushort)ch;
                        down.u.ki.dwFlags = KEYEVENTF_UNICODE;
                        list.Add(down);
                        INPUT up = new INPUT();
                        up.type = INPUT_KEYBOARD;
                        up.u.ki.wScan = (ushort)ch;
                        up.u.ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;
                        list.Add(up);
                    }
                    var arr = list.ToArray();
                    uint ok = SendInput((uint)arr.Length, arr, Marshal.SizeOf(typeof(INPUT)));
                    if (ok != (uint)arr.Length) return false;
                    i += n;
                    Thread.Sleep(12);
                }
                return true;
            }
            catch { return false; }
        }

        public static void ToClipboard(string s)
        {
            try { Clipboard.SetText(s); } catch { }
        }
    }

    class TrayApp : ApplicationContext
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)] static extern IntPtr GetModuleHandle(string name);

        delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        const int WH_KEYBOARD_LL = 13;
        const int WM_KEYDOWN = 0x100;
        const int WM_KEYUP = 0x101;
        const int WM_SYSKEYDOWN = 0x104;
        const int WM_SYSKEYUP = 0x105;
        const int VK_CONTROL = 0x11;
        const int VK_MENU = 0x12;

        const uint MOD_ALT = 0x0001;
        const uint MOD_CONTROL = 0x0002;
        const int VK_SPACE = 0x20;

        NotifyIcon tray;
        ToolStripMenuItem modeItem;
        ToolStripMenuItem autoItem;
        ToolStripMenuItem startItem;
        ToolStripMenuItem tipItem;
        ToolStripMenuItem hkMenu;
        ToolStripMenuItem howMenu;
        ToolStripMenuItem howTap;
        ToolStripMenuItem howHold;
        ToolStripMenuItem pauseItem;
        bool paused = false;
        Config cfg;
        HotkeySpec hk;
        HotkeyWindow hotkeyWin;
        MessageWindow msgWin;
        IntPtr hook = IntPtr.Zero;
        LowLevelKeyboardProc hookProc;
        readonly object beginLock = new object();
        int beginTick = 0;
        volatile bool recording = false;
        volatile bool stopping = false;
        volatile bool ctrlDown = false;
        volatile bool altDown = false;
        volatile bool shiftDown = false;
        volatile bool winDown = false;
        DateTime lastKeyStamp = DateTime.MinValue;
        IntPtr targetHwnd = IntPtr.Zero;
        Scene sceneNow = Scene.Other;
        string recordProc = "";
        // 常驻场合感知：只读前台进程名与窗口类名，不读标题、不读内容
        System.Windows.Forms.Timer ctxTimer;
        Scene ctxScene = Scene.Other;
        string ctxProc = "";
        bool ctxLogged = false;
        int ctxTitleTick = 0;
        List<string> ctxHist = new List<string>();
        public string CtxName { get { return AppProfile.Name(ctxScene); } }
        public string CtxProc { get { return ctxProc; } }
        public string CtxHist { get { return string.Join("|", ctxHist.ToArray()); } }
        Mic mic;
        HudForm hud;
        System.Windows.Forms.Timer rmsTimer;
        System.Windows.Forms.Timer pollTimer;
        volatile bool pollDown = false;
        Icon icoIdle, icoRec, icoBusy;
        WorkbenchWeb bench;
        volatile bool fromBench = false;

        public Config Cfg { get { return cfg; } }
        public bool IsRecording { get { return recording; } }
        public bool IsStopping { get { return stopping; } }
        public int CurrentRms { get { return mic != null ? mic.LastRms : 0; } }
        public static int StartPage = 0;

        public string HotkeyText { get { return hk != null ? hk.Text : ""; } }
        public bool AutoStartOn { get { return IsAutoStart(); } }
        public volatile string LastKey = "";
        public volatile string LastKeyAt = "";

        public void ShowWorkbench()
        {
            ShowWorkbench(-1);
        }

        public void ShowWorkbench(int pg)
        {
            try
            {
                bool fresh = (bench == null || bench.IsDisposed);
                if (fresh)
                {
                    bench = new WorkbenchWeb(this);
                }
                if (pg >= 0) StartPage = pg;
                if (!bench.Visible) bench.Show();
                if (bench.WindowState == FormWindowState.Minimized) bench.WindowState = FormWindowState.Normal;
                bench.Activate();
                bench.BringToFront();
                if (pg >= 0 && bench != null) bench.GoPage(pg);
            }
            catch (Exception ex) { Paths.Log("工作台打开失败 " + ex.Message); }
        }

        public void StartRecordFromWorkbench()
        {
            fromBench = true;
            BeginRecord();
            MarkMenuChecked();
        }

        public void StopRecord()
        {
            if (!recording) return;
            stopping = true;
            if (mic != null) mic.Stopped = true;
            MarkMenuChecked();
        }

        public void SetOutputMode(string m)
        {
            cfg.OutputMode = m;
            cfg.Save();
            if (modeItem != null)
            {
                modeItem.Checked = m == "input";
                modeItem.Text = m == "input" ? "识别后直接打字上屏" : "识别后只复制到剪贴板";
            }
        }

        public void ToggleAutoStart()
        {
            SetAutoStart(!IsAutoStart());
            if (autoItem != null) autoItem.Checked = IsAutoStart();
        }

        public void SetContextAware(bool on)
        {
            cfg.ContextAware = on;
            try { cfg.Save(); } catch { }
            if (!on)
            {
                ctxProc = "";
                ctxScene = Scene.Other;
                ctxLogged = false;
                try { ctxHist.Clear(); } catch { }
            }
            Paths.Log("场合感知：" + (on ? "开" : "关"));
        }

        public void SetTitleGate(bool on)
        {
            cfg.TitleGate = on;
            try { cfg.Save(); } catch { }
            ctxLogged = false;   // 开关一变，重新记一次当前判断，方便核对
            Paths.Log("标题闸门：" + (on ? "开" : "关"));
            CtxPoll();
        }

        public void OpenConfigFolder()
        {
            try { Process.Start("explorer.exe", Paths.Dir); } catch (Exception ex) { Paths.Log("打开配置目录失败 " + ex.Message); }
        }

        public void OpenLog()
        {
            try { if (!File.Exists(Paths.LogFile)) File.WriteAllText(Paths.LogFile, "", Encoding.UTF8); Process.Start("notepad.exe", Paths.LogFile); }
            catch (Exception ex) { Paths.Log("打开日志失败 " + ex.Message); }
        }

        public void QuitApp()
        {
            try { ExitThread(); } catch { }
        }

        public void OpenReadme()
        {
            try
            {
                string p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "安装与使用说明.md");
                if (File.Exists(p)) { Process.Start(p); return; }
                OpenLog();
            }
            catch (Exception ex) { Paths.Log("打开说明失败 " + ex.Message); }
        }

        public void OpenLicense() { OpenDoc("LICENSE"); }
        public void OpenNotice() { OpenDoc("NOTICE.md"); }

        static void OpenDoc(string name)
        {
            try
            {
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                string p = Path.Combine(dir, name);
                if (File.Exists(p)) { Process.Start(p); return; }
                string up = Path.Combine(Path.GetDirectoryName(dir.TrimEnd('\\')), name);
                if (File.Exists(up)) { Process.Start(up); return; }
                Paths.Log("找不到文档 " + name);
            }
            catch (Exception ex) { Paths.Log("打开文档失败 " + ex.Message); }
        }

        public void NotifyWorkbenchHidden()
        {
            try { tray.ShowBalloonTip(1200, "狼语输入法", "工作台收进托盘了，语音输入还在后台跑", ToolTipIcon.Info); } catch { }
        }

        public void NotifyHotwordsChanged()
        {
            try { tray.ShowBalloonTip(1200, "狼语输入法", "热词已更新，下次说话就生效", ToolTipIcon.Info); } catch { }
        }

        public TrayApp()
        {
            cfg = Config.Load();
            hk = HotkeySpec.Parse(cfg.Hotkey);
            BuildIcons();
            hud = new HudForm();
            hud.UseSavedPos(cfg.HudX, cfg.HudY);
            hud.StopRequested = delegate
            {
                try
                {
                    Paths.Log("HUD 请求停止 rec=" + recording + " stop=" + stopping);
                    if (recording && !stopping) RequestStop(true);
                    Paths.Log("HUD 停止后 stop=" + stopping);
                }
                catch (Exception ex) { Paths.Log("HUD 停止异常 " + ex.Message); }
            };
            hud.PosChanged = delegate(int x, int y)
            {
                cfg.HudX = x; cfg.HudY = y;
                try { cfg.Save(); } catch { }
            };
            rmsTimer = new System.Windows.Forms.Timer();
            rmsTimer.Interval = 80;
            rmsTimer.Tick += delegate
            {
                try { if (mic != null) hud.SetRms(mic.LastRms); } catch { }
            };
            ctxTimer = new System.Windows.Forms.Timer();
            ctxTimer.Interval = 500;
            ctxTimer.Tick += delegate { CtxPoll(); };
            tray = new NotifyIcon();
            tray.Icon = icoIdle;
            tray.Text = TrayText();
            tray.Visible = true;
            var menu = new ContextMenuStrip();
            tipItem = new ToolStripMenuItem(TipText());
            tipItem.Enabled = false;
            menu.Items.Add(tipItem);
            menu.Items.Add(new ToolStripSeparator());
            startItem = new ToolStripMenuItem("开始说话（也可以按 " + hk.Text + "）");
            startItem.Click += delegate { Toggle(); };
            menu.Items.Add(startItem);
            pauseItem = new ToolStripMenuItem("暂停监听（开会用）");
            pauseItem.Click += delegate { TogglePause(); };
            menu.Items.Add(pauseItem);
            var benchItem = new ToolStripMenuItem("打开工作台");
            benchItem.Font = new Font(benchItem.Font, FontStyle.Bold);
            benchItem.Click += delegate { ShowWorkbench(); };
            menu.Items.Add(benchItem);
            menu.Items.Add(new ToolStripSeparator());

            hkMenu = new ToolStripMenuItem("快捷键");
            string[] presets = new string[] { "右Alt", "右Ctrl", "F9", "F8", "Ctrl+Alt+Space", "Ctrl+Shift+Space" };
            foreach (var p in presets)
            {
                string p2 = p;
                var it = new ToolStripMenuItem(p);
                it.Click += delegate { ApplyHotkey(p2); };
                hkMenu.DropDownItems.Add(it);
            }
            hkMenu.DropDownItems.Add(new ToolStripSeparator());
            var custom = new ToolStripMenuItem("自定义（改 config.ini 里的 hotkey=）");
            custom.Click += delegate { OpenConfig(); };
            hkMenu.DropDownItems.Add(custom);
            menu.Items.Add(hkMenu);

            howMenu = new ToolStripMenuItem("说话方式");
            howTap = new ToolStripMenuItem("按一下说（再按一下结束）");
            howTap.Click += delegate { ApplyHotkeyMode("tap"); };
            howHold = new ToolStripMenuItem("按住说话（松开结束）");
            howHold.Click += delegate { ApplyHotkeyMode("hold"); };
            howMenu.DropDownItems.Add(howTap);
            howMenu.DropDownItems.Add(howHold);
            menu.Items.Add(howMenu);

            modeItem = new ToolStripMenuItem("识别后直接打字上屏");
            modeItem.Checked = cfg.OutputMode == "input";
            modeItem.Click += delegate
            {
                cfg.OutputMode = cfg.OutputMode == "input" ? "clipboard" : "input";
                modeItem.Checked = cfg.OutputMode == "input";
                modeItem.Text = cfg.OutputMode == "input" ? "识别后直接打字上屏" : "识别后只复制到剪贴板";
                cfg.Save();
            };
            menu.Items.Add(modeItem);
            autoItem = new ToolStripMenuItem("开机自动启动");
            autoItem.Checked = IsAutoStart();
            autoItem.Click += delegate
            {
                SetAutoStart(!IsAutoStart());
                autoItem.Checked = IsAutoStart();
            };
            menu.Items.Add(autoItem);
            var hot = new ToolStripMenuItem("编辑热词");
            hot.Click += delegate { OpenConfig(); };
            menu.Items.Add(hot);
            var log = new ToolStripMenuItem("查看日志");
            log.Click += delegate { try { Process.Start("notepad.exe", Paths.LogFile); } catch { } };
            menu.Items.Add(log);
            menu.Items.Add(new ToolStripSeparator());
            var quit = new ToolStripMenuItem("退出");
            quit.Click += delegate { ExitThread(); };
            menu.Items.Add(quit);
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowWorkbench(); };

            hotkeyWin = new HotkeyWindow();
            hotkeyWin.Hotkey += OnHotkey;
            msgWin = new MessageWindow();
            msgWin.ShowBench += delegate(int pg) { ShowWorkbench(pg); };
            bool ok = hk.Mods == 0 && IsModifierKey((int)hk.Vk) ? true : RegisterHotKey(hotkeyWin.Handle, 1, hk.Mods, hk.Vk);

            hookProc = HookCallback;
            hook = SetWindowsHookEx(WH_KEYBOARD_LL, hookProc, GetModuleHandle(null), 0);
            StartKeyPoll();
            try { if (ctxTimer != null) ctxTimer.Start(); } catch { }
            Paths.Log("场合感知=" + (cfg.ContextAware ? "on" : "off")
                    + "，标题闸门=" + (cfg.TitleGate ? "on" : "off"));
            CtxPoll();
            Paths.Log("启动，热键=" + hk.Text + "，系统注册=" + (ok ? "ok" : "fail") + "，钩子=" + (hook != IntPtr.Zero ? "ok" : "fail") + "，按键轮询=on");
            MarkMenuChecked();
            Paths.Log("麦克风自检：" + MicBoost.Boost());
            if (cfg.AutoStart && !IsAutoStart()) SetAutoStart(true);
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--workbench") >= 0)
            {
                // 支持 --workbench --page N 直接落在某个页：0 语音 1 历史 2 词库 3 皮肤 4 输入法 5 设置
                int pg = 0;
                var av = Environment.GetCommandLineArgs();
                for (int i = 0; i < av.Length - 1; i++)
                {
                    if (av[i] == "--page") int.TryParse(av[i + 1], out pg);
                }
                StartPage = pg;
                ShowWorkbench();
            }
        }

        void MarkMenuChecked()
        {
            try
            {
                foreach (ToolStripItem it in hkMenu.DropDownItems)
                {
                    var mi = it as ToolStripMenuItem;
                    if (mi != null) mi.Checked = string.Equals(mi.Text, hk.Text, StringComparison.OrdinalIgnoreCase);
                }
                tipItem.Text = TipText();
                tray.Text = recording ? RecordingText() : TrayText();
                if (howTap != null) howTap.Checked = cfg.HotkeyMode != "hold";
                if (howHold != null) howHold.Checked = cfg.HotkeyMode == "hold";
                if (startItem != null)
                    startItem.Text = recording ? "结束并识别" : "开始说话（也可以按 " + hk.Text + "）";
            }
            catch { }
        }

        public string HotkeyModeText { get { return cfg.HotkeyMode; } }

        string TrayText()
        {
            if (paused) return "狼语输入法 · 已暂停（开会中）";
            string ctx = "";
            try
            {
                if (cfg.ContextAware && ctxScene != Scene.Other && ctxProc.Length > 0)
                    ctx = " · " + AppProfile.Name(ctxScene);
            }
            catch { }
            if (cfg.HotkeyMode == "hold") return "狼语输入法 · 按住 " + hk.Text + " 说话" + ctx;
            return "狼语输入法 · 按 " + hk.Text + " 说话" + ctx;
        }

        public bool IsPaused { get { return paused; } }

        public void TogglePause()
        {
            paused = !paused;
            try
            {
                if (paused)
                {
                    if (recording) RequestStop(true);
                    if (pollTimer != null) pollTimer.Stop();
                    if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
                }
                else
                {
                    if (hook == IntPtr.Zero)
                    {
                        hookProc = HookCallback;
                        hook = SetWindowsHookEx(WH_KEYBOARD_LL, hookProc, GetModuleHandle(null), 0);
                    }
                    if (pollTimer != null) { pollDown = false; pollTimer.Start(); }
                }
            }
            catch (Exception ex) { Paths.Log("暂停切换失败 " + ex.Message); }
            if (pauseItem != null)
            {
                pauseItem.Text = paused ? "恢复监听" : "暂停监听（开会用）";
                pauseItem.Checked = paused;
            }
            try { tray.Icon = paused ? icoBusy : icoIdle; tray.Text = TrayText(); } catch { }
            Paths.Log(paused ? "已暂停监听（不会录音）" : "已恢复监听");
        }

        string TipText()
        {
            if (cfg.HotkeyMode == "hold") return "按住 " + hk.Text + " 说话";
            return "按 " + hk.Text + " 开始说话（再按一下结束）";
        }

        string RecordingText()
        {
            if (cfg.HotkeyMode == "hold") return "狼语输入法 · 正在听…（松开结束）";
            return "狼语输入法 · 正在听…（再按一下结束）";
        }

        public void ApplyHotkeyMode(string m)
        {
            cfg.HotkeyMode = (m == "hold") ? "hold" : "tap";
            cfg.Save();
            MarkMenuChecked();
            try
            {
                tray.ShowBalloonTip(1600, "狼语输入法",
                    cfg.HotkeyMode == "hold"
                        ? "改成按住说了：按住 " + hk.Text + " 说，松开就上屏"
                        : "改成按一下说：按 " + hk.Text + " 开始，说完再按一下上屏",
                    ToolTipIcon.Info);
            }
            catch { }
        }

        void ApplyHotkey(string text)
        {
            if (ApplyHotkeySpec(text))
                tray.ShowBalloonTip(1800, "狼语输入法", "快捷键已改为 " + hk.Text, ToolTipIcon.Info);
            else
                tray.ShowBalloonTip(2200, "狼语输入法", "这个组合被占用了，换一个", ToolTipIcon.Warning);
        }

        public bool ApplyHotkeySpec(string text)
        {
            var spec = HotkeySpec.Parse(text);
            try { UnregisterHotKey(hotkeyWin.Handle, 1); } catch { }
            bool ok = spec.Mods == 0 && IsModifierKey((int)spec.Vk) ? true : RegisterHotKey(hotkeyWin.Handle, 1, spec.Mods, spec.Vk);
            hk = spec;
            pollDown = false;
            modDownPrev = false;
            holdFired = false;
            cfg.Hotkey = spec.Text;
            cfg.Save();
            MarkMenuChecked();
            Paths.Log("热键切换为 " + spec.Text + "，注册=" + (ok ? "ok" : "fail"));
            if (bench != null && !bench.IsDisposed) { try { bench.RefreshUi(); } catch { } }
            return ok;
        }

        void Toggle()
        {
            if (paused) { tray.ShowBalloonTip(1600, "狼语输入法", "现在是暂停状态，先点「恢复监听」", ToolTipIcon.Info); return; }
            if (!recording) { fromBench = false; BeginRecord(); }
            else RequestStop(true);
            MarkMenuChecked();
        }

        void RequestStop(bool force)
        {
            if (!recording) return;
            if (!force && Environment.TickCount - beginTick < 800) return;
            stopping = true;
            if (mic != null) mic.Stopped = true;
        }

        void OnHotkey(int id)
        {
            HotkeyDown("hotkey");
        }

        // 有效字数：只数字母和数字（含汉字），标点、空格、换行都不算
        static int WordLen(string s)
        {
            if (s == null) return 0;
            int n = 0;
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsLetterOrDigit(s[i])) n++;
            }
            return n;
        }

        static bool IsModifierKey(int vk)
        {
            return vk == 0x11 || vk == 0x12 || vk == 0x10 || vk == 0x5B || vk == 0x5C
                || vk == 0xA0 || vk == 0xA1 || vk == 0xA2 || vk == 0xA3 || vk == 0xA4 || vk == 0xA5;
        }

        static bool PhysDown(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        void StartKeyPoll()
        {
            if (pollTimer != null) return;
            pollTimer = new System.Windows.Forms.Timer();
            pollTimer.Interval = 55;
            pollTimer.Tick += delegate
            {
                long pfT0 = Stopwatch.GetTimestamp();
                try
                {
                    for (int i = 0; probeDone == 0 && i < ProbeKeys.Length && probeCount < 300; i++)
                    {
                        int pk = ProbeKeys[i];
                        bool pd = PhysDown(pk);
                        if (pd && !probeDown[pk])
                        {
                            probeDown[pk] = true;
                            string pn = KeyLabel(pk);
                            Paths.Log("按键侦察：" + (pn.Length > 0 ? pn : "?") + " vk=0x" + pk.ToString("X2"));
                            probeCount++;
                        }
                        else if (!pd) probeDown[pk] = false;
                    }
                    if (probeCount >= 300 && probeDone == 0) probeDone = 1;
                    var spec = hk;
                    if (spec == null) return;
                    bool singleMod = spec.Mods == 0 && IsModifierKey((int)spec.Vk);
                    if (singleMod)
                    {
                        bool anyDown = ModDown((int)spec.Vk);
                        if (anyDown && !modDownPrev)
                        {
                            modDownPrev = true; modCanceled = false; holdFired = false;
                            modDownAt = DateTime.Now;
                        }
                        if (anyDown && modDownPrev)
                        {
                            if (AnyOtherKeyDown((int)spec.Vk)) modCanceled = true;
                            if (cfg.HotkeyMode == "hold" && !modCanceled && !holdFired
                                && (DateTime.Now - modDownAt).TotalMilliseconds >= 150)
                            {
                                holdFired = true;
                                HotkeyDown("poll");
                            }
                        }
                        if (!anyDown && modDownPrev)
                        {
                            modDownPrev = false;
                            if (cfg.HotkeyMode == "hold")
                            {
                                if (holdFired) HotkeyUp();
                                holdFired = false;
                            }
                            else if (!modCanceled)
                            {
                                // 单击语义：松开时才触发，期间按过别的键就当作组合键忽略
                                HotkeyDown("poll");
                            }
                        }
                    }
                    else
                    {
                        bool ok = PhysDown((int)spec.Vk);
                        if (ok && (spec.Mods & HotkeySpec.MOD_CONTROL) != 0 && !(PhysDown(0x11) || PhysDown(0xA2) || PhysDown(0xA3))) ok = false;
                        if (ok && (spec.Mods & HotkeySpec.MOD_ALT) != 0 && !(PhysDown(0x12) || PhysDown(0xA4) || PhysDown(0xA5))) ok = false;
                        if (ok && (spec.Mods & HotkeySpec.MOD_SHIFT) != 0 && !(PhysDown(0x10) || PhysDown(0xA0) || PhysDown(0xA1))) ok = false;
                        if (ok && (spec.Mods & HotkeySpec.MOD_WIN) != 0 && !(PhysDown(0x5B) || PhysDown(0x5C))) ok = false;
                        if (ok && !pollDown) { pollDown = true; HotkeyDown("poll"); }
                        else if (!ok && pollDown) { pollDown = false; HotkeyUp(); }
                    }
                }
                catch { }
                PerfTick(Stopwatch.GetTimestamp() - pfT0);
            };
            pollTimer.Start();
        }

        // ---- 性能埋点（临时诊断用，问题定位完可整段删除）----
        // 每 30 秒往 asr.log 打一行：窗口秒数、tick 次数、单次 tick 平均耗时、折成每秒钟烧了多少毫秒 CPU。
        int pfLastAt = 0;
        long pfTicks = 0;
        long pfCost = 0;
        void PerfTick(long cost)
        {
            pfTicks++;
            pfCost += cost;
            int now = Environment.TickCount;
            if (pfLastAt == 0) { pfLastAt = now; return; }
            int span = now - pfLastAt;
            if (span < 30000) return;
            double sec = span / 1000.0;
            double totalMs = (double)pfCost * 1000.0 / (double)Stopwatch.Frequency;
            Paths.Log("perf: " + sec.ToString("0") + "s tick=" + pfTicks.ToString()
                    + " avg=" + (totalMs / (double)pfTicks).ToString("0.000") + "ms"
                    + " cpu=" + (totalMs / sec).ToString("0.00") + "ms/s");
            pfTicks = 0;
            pfCost = 0;
            pfLastAt = now;
        }

        // 常驻场合感知：每 500ms 看一眼前台应用，变了才记日志并刷新托盘提示。
        // 第一档只取进程名；第二档（开关，默认关）额外读一次窗口标题做白名单匹配，
        // 标题原文在 AppProfile.TitleScene 内部用完即丢，这里只拿到「命中了哪个词」。
        // 自己弹的窗（工作台/HUD）不算切换。
        void CtxPoll()
        {
            try
            {
                if (cfg != null && !cfg.ContextAware) return;
                string p = AppProfile.ForegroundProcess();
                if (p == null || p.Length == 0) return;
                if (p.IndexOf("狼语", StringComparison.Ordinal) >= 0) return;
                if (p == "textinputhost" || p == "applicationframehost" || p == "systemsettings") return;

                bool procChanged = (p != ctxProc);
                // 标题只做低频复核：切应用必读一次，同一应用内每秒最多读一次。
                // 这样既能跟住同一应用内换页（聊天窗切到工单面板），又不至于每 500ms 都碰一次窗口标题。
                ctxTitleTick++;
                bool readTitle = cfg.TitleGate && (procChanged || (ctxTitleTick % 2) == 0);
                // 进程没变又不到读标题的时候，就不用再算了
                if (!procChanged && !readTitle) return;

                string hit = "";
                Scene s = AppProfile.Detect(p);
                if (readTitle)
                {
                    Scene ts = AppProfile.TitleScene(out hit);
                    if (ts != Scene.Other) s = ts;
                }

                if (procChanged)
                {
                    ctxProc = p;
                    try
                    {
                        ctxHist.Remove(p);
                        ctxHist.Insert(0, p);
                        while (ctxHist.Count > 8) ctxHist.RemoveAt(ctxHist.Count - 1);
                    }
                    catch { }
                }

                bool changed = (s != ctxScene) || !ctxLogged;
                if (changed)
                {
                    ctxScene = s;
                    ctxLogged = true;
                    string extra = (hit.Length > 0) ? "，标题命中「" + hit + "」" : "";
                    Paths.Log("场合：" + AppProfile.Name(s) + "（" + p + extra + "）");
                    try { if (tray != null) tray.Text = TrayText(); } catch { }
                }
                if (changed || procChanged)
                {
                    try
                    {
                        if (bench != null && !bench.IsDisposed && bench.Visible) bench.RefreshContext();
                    }
                    catch { }
                }
            }
            catch { }
        }

        static readonly int[] ProbeKeys = new int[] { 0xA2, 0xA3, 0xA4, 0xA5, 0x11, 0x12, 0x10, 0x20, 0x5D, 0x78, 0x77, 0x76, 0x75 };
        readonly bool[] probeDown = new bool[256];
        int probeCount = 0;
        int probeDone = 0;
        bool modDownPrev = false;
        bool modCanceled = false;
        bool holdFired = false;
        DateTime modDownAt = DateTime.MinValue;
        DateTime lastTrig = DateTime.MinValue;
        DateTime lastRecEnd = DateTime.MinValue;

        static bool ModFamilyDown(int vk)
        {
            if (vk == 0x11 || vk == 0xA2 || vk == 0xA3) return PhysDown(0x11) || PhysDown(0xA2) || PhysDown(0xA3);
            if (vk == 0x12 || vk == 0xA4 || vk == 0xA5) return PhysDown(0x12) || PhysDown(0xA4) || PhysDown(0xA5);
            if (vk == 0x10 || vk == 0xA0 || vk == 0xA1) return PhysDown(0x10) || PhysDown(0xA0) || PhysDown(0xA1);
            return PhysDown(0x5B) || PhysDown(0x5C);
        }

        static bool ModDown(int vk)
        {
            // 精确到某一侧：优先读该侧键，读不到就靠「通用键按下、对侧没按」反推，避免个别键盘 0xA5 状态位不更新
            if (vk == 0xA5) return PhysDown(0xA5) || (PhysDown(0x12) && !PhysDown(0xA4));
            if (vk == 0xA4) return PhysDown(0xA4) || (PhysDown(0x12) && !PhysDown(0xA5));
            if (vk == 0xA3) return PhysDown(0xA3) || (PhysDown(0x11) && !PhysDown(0xA2));
            if (vk == 0xA2) return PhysDown(0xA2) || (PhysDown(0x11) && !PhysDown(0xA3));
            if (vk == 0xA1) return PhysDown(0xA1) || (PhysDown(0x10) && !PhysDown(0xA0));
            if (vk == 0xA0) return PhysDown(0xA0) || (PhysDown(0x10) && !PhysDown(0xA1));
            return ModFamilyDown(vk);
        }

        static bool SameKey(uint specVk, int vk)
        {
            if (specVk == (uint)vk) return true;
            if (specVk == 0x11) return vk == 0x11 || vk == 0xA2 || vk == 0xA3;
            if (specVk == 0x12) return vk == 0x12 || vk == 0xA4 || vk == 0xA5;
            if (specVk == 0x10) return vk == 0x10 || vk == 0xA0 || vk == 0xA1;
            if (specVk == 0x5B) return vk == 0x5B || vk == 0x5C;
            return false;
        }

        static bool AnyOtherKeyDown(int exceptVk)
        {
            for (int v = 8; v < 255; v++)
            {
                if (v == exceptVk || IsModifierKey(v)) continue;
                if (PhysDown(v)) return true;
            }
            return false;
        }

        bool CanTrigger()
        {
            var now = DateTime.Now;
            if ((now - lastTrig).TotalMilliseconds < 330) return false;
            lastTrig = now;
            return true;
        }

        void HotkeyDown(string src)
        {
            if (paused) return;
            Paths.Log("触发[" + src + "] rec=" + recording + " stop=" + stopping);
            if (!CanTrigger()) return;
            if (!recording && !stopping && (DateTime.Now - lastRecEnd).TotalSeconds < 0.9) return;
            if (hk != null) { LastKey = hk.Text; LastKeyAt = DateTime.Now.ToString("HH:mm:ss"); }
            if (cfg.HotkeyMode == "hold")
            {
                if (!recording) BeginRecord();
                return;
            }
            if (!recording) BeginRecord();
            else if (!stopping) RequestStop(true);
        }

        void HotkeyUp()
        {
            if (cfg.HotkeyMode == "hold" && recording) RequestStop(false);
        }

        void RecordKey(int vk)
        {
            string name = KeyLabel(vk);
            if (name.Length == 0) return;
            bool isCtrl = name == "Ctrl" || name == "左Ctrl" || name == "右Ctrl";
            bool isAlt = name == "Alt" || name == "左Alt" || name == "右Alt";
            bool isShift = name == "Shift" || name == "左Shift" || name == "右Shift";
            bool isWin = name == "Win" || name == "右Win";
            string prefix = "";
            if (ctrlDown && !isCtrl) prefix = prefix + "Ctrl+";
            if (altDown && !isAlt) prefix = prefix + "Alt+";
            if (shiftDown && !isShift) prefix = prefix + "Shift+";
            if (winDown && !isWin) prefix = prefix + "Win+";
            LastKey = prefix + name;
            LastKeyAt = DateTime.Now.ToString("HH:mm:ss");
        }

        static string KeyLabel(int vk)
        {
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            switch (vk)
            {
                case 0x20: return "Space";
                case 0x0D: return "Enter";
                case 0x09: return "Tab";
                case 0x1B: return "Esc";
                case 0x08: return "Backspace";
                case 0xA3: return "右Ctrl";
                case 0xA2: return "左Ctrl";
                case 0xA5: return "右Alt";
                case 0xA4: return "左Alt";
                case 0xA1: return "右Shift";
                case 0xA0: return "左Shift";
                case 0x11: return "Ctrl";
                case 0x12: return "Alt";
                case 0x10: return "Shift";
                case 0x5B: return "Win";
                case 0x5C: return "右Win";
                case 0x13: return "Pause";
                case 0x91: return "ScrollLock";
                case 0x5D: return "Menu";
                case 0xC0: return "`";
                case 0xBD: return "-";
                case 0xBB: return "=";
                case 0xBC: return ",";
                case 0xBE: return ".";
            }
            return "";
        }

        IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                int vk = Marshal.ReadInt32(lParam);
                bool isDown = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                bool isUp = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                if (vk == VK_CONTROL || vk == 0xA2 || vk == 0xA3) ctrlDown = isDown;
                if (vk == VK_MENU || vk == 0xA4 || vk == 0xA5) altDown = isDown;
                if (vk == 0x10 || vk == 0xA0 || vk == 0xA1) shiftDown = isDown;
                if (vk == 0x5B || vk == 0x5C) winDown = isDown;
                if (isDown) RecordKey(vk);

                // 本钩子只观察按键状态（修饰键跟踪 + 设置页捕获按键名），绝不吞键。
                // 吞掉后按键轮询有时读不到状态，会出现「按了完全没反应」，所以这里永远返回 CallNextHookEx。
            }
            return CallNextHookEx(hook, nCode, wParam, lParam);
        }

        bool IsAutoStart()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    return k != null && k.GetValue("狼语输入法") != null;
                }
            }
            catch { return false; }
        }

        void SetAutoStart(bool on)
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (on) k.SetValue("狼语输入法", "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue("狼语输入法", false);
                }
            }
            catch (Exception ex) { Paths.Log("自启设置失败 " + ex.Message); }
        }

        void OpenConfig()
        {
            try { Process.Start("notepad.exe", Paths.CfgFile); } catch { }
        }

        void BuildIcons()
        {
            icoIdle = LoadOrDraw(Color.FromArgb(77, 107, 254), Color.White);
            icoRec = LoadOrDraw(Color.FromArgb(255, 59, 48), Color.White);
            icoBusy = LoadOrDraw(Color.FromArgb(142, 142, 147), Color.White);
        }

        static Icon LoadOrDraw(Color bg, Color fg)
        {
            return DrawIcon(bg, fg);
        }

        // 狼语品牌标：两只尖耳 + 一张嚎叫的嘴（与 langyu.ico 同一套矢量几何）
        static Icon DrawIcon(Color bg, Color fg)
        {
            int s = 32;
            var bmp = new Bitmap(s, s);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                using (var path = RoundRect(new Rectangle(0, 0, s - 1, s - 1), 7))
                using (var b = new SolidBrush(bg))
                    g.FillPath(b, path);
                using (var b = new SolidBrush(fg))
                {
                    g.FillPolygon(b, new PointF[] {
                        new PointF(0.268f * s, 0.578f * s),
                        new PointF(0.372f * s, 0.232f * s),
                        new PointF(0.458f * s, 0.542f * s)
                    });
                    g.FillPolygon(b, new PointF[] {
                        new PointF(0.732f * s, 0.578f * s),
                        new PointF(0.628f * s, 0.232f * s),
                        new PointF(0.542f * s, 0.542f * s)
                    });
                    float mx = 0.300f * s, my = 0.636f * s;
                    float mw = 0.400f * s, mh = 0.114f * s;
                    if (mh < 1f) { mh = 1f; }
                    using (var mp = RoundRectF(mx, my, mw, mh, mh / 2f))
                        g.FillPath(b, mp);
                }
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        static GraphicsPath RoundRectF(float x, float y, float w, float h, float radius)
        {
            var p = new GraphicsPath();
            float d = radius * 2f;
            if (d > w) { d = w; }
            if (d > h) { d = h; }
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private const int ASR_SPEECH_RMS = 250;

        static int Rms(byte[] pcm)
        {
            int n = pcm.Length / 2;
            if (n == 0) return 0;
            long sum = 0;
            for (int i = 0; i < n; i++)
            {
                short s = (short)(pcm[i * 2] | (pcm[i * 2 + 1] << 8));
                sum += (long)s * s;
            }
            return (int)Math.Sqrt(sum / (double)n);
        }

        void BeginRecord()
        {
            // 密钥没配好就别开录：录完也识别不了，白让用户对着麦说一遍
            if (!cfg.KeysReady)
            {
                string tip = (cfg.Provider == "openai")
                    ? "还没填语音密钥：打开工作台 → 设置 → OpenAI 兼容，填接口地址、模型名和 Key"
                    : "还没填语音密钥：打开工作台 → 设置 → 讯飞听写，填 APPID、APIKey、APISecret";
                Paths.Log("开始录音被拦下：密钥未就绪 provider=" + cfg.Provider);
                try { tray.ShowBalloonTip(5000, "狼语输入法", tip, ToolTipIcon.Warning); } catch { }
                return;
            }
            lock (beginLock)
            {
                if (recording) return;
                recording = true;
                beginTick = Environment.TickCount;
            }
            stopping = false;
            try
            {
                IntPtr fg = Output.GetForegroundWindow();
                if (fg != IntPtr.Zero && (hud == null || fg != hud.Handle)) targetHwnd = fg;
            }
            catch { }
            // 记录"说这句话时在哪个应用"，后面的标点、热词、输出策略都按它走
            try
            {
                string fp = AppProfile.ForegroundProcess();
                // 自己弹窗占住前台时，用常驻感知的最后一次判断，别把自己当成应用
                if (fp.Length == 0 || fp.IndexOf("狼语", StringComparison.Ordinal) >= 0
                    || fp == "textinputhost")
                {
                    recordProc = ctxProc;
                    sceneNow = ctxScene;
                }
                else
                {
                    recordProc = fp;
                    sceneNow = AppProfile.Detect(fp);
                    ctxProc = fp;
                    ctxScene = sceneNow;
                }
                Paths.Log("场景识别：" + AppProfile.Name(sceneNow) + "（" + recordProc + "）");
            }
            catch { }
            mic = new Mic();
            if (!mic.Start())
            {
                recording = false;
                Paths.Log("录音设备打开失败");
                tray.ShowBalloonTip(2000, "狼语输入法", "找不到麦克风", ToolTipIcon.Warning);
                return;
            }
            tray.Icon = icoRec;
            tray.Text = RecordingText();
            hud.ShowRecording();
            rmsTimer.Start();
            Task.Run(new Action(RecogLoop));
        }

        void EndRecord()
        {
            Paths.Log("结束录音，已有字节=" + (mic != null ? mic.Length : 0));
            stopping = true;
            if (mic != null) mic.Stopped = true;
            tray.Icon = icoBusy;
            tray.Text = "狼语输入法 · 识别中…";
            rmsTimer.Stop();
            hud.ShowBusy();
        }

        void RecogLoop()
        {
            AsrClient asr = null;
            Mic m = mic;
            try
            {
                asr = new AsrClient(cfg);
                asr.SceneWords = AppProfile.SceneHotwords(sceneNow);
                asr.Connect();
                Paths.Log("已连接，开始边录边发");
                int sent = 0;
                bool first = true;
                bool hasSpeech = false;
                int silenceMs = 0;
                int maxRms = 0;
                var sw = Stopwatch.StartNew();
                while (true)
                {
                    int have = m.Length - sent;
                    if (have >= 1024)
                    {
                        var all = m.Snapshot(sent);
                        var chunk = new byte[1024];
                        Array.Copy(all, 0, chunk, 0, 1024);
                        if (first) { asr.SendFirst(chunk); first = false; }
                        else asr.SendNext(chunk);
                        sent += 1024;
                        if (sent % (1024 * 20) == 0) Paths.Log("发送进度 " + sent + " / " + m.Length);
                        if (sw.ElapsedMilliseconds > 62000) break;
                        // 自动结束：说过话之后静音 1.5 秒就收尾
                        if (!stopping)
                        {
                            int rms = Rms(chunk);
                            if (rms > maxRms) maxRms = rms;
                            if (rms > ASR_SPEECH_RMS) { hasSpeech = true; silenceMs = 0; }
                            else if (hasSpeech) { silenceMs += 60; if (silenceMs >= 1500 && sw.ElapsedMilliseconds > 1500) EndRecord(); }
                            if (sw.ElapsedMilliseconds > 45000) EndRecord();
                        }
                        Thread.Sleep(40);
                        continue;
                    }
                    if (stopping && (m.Length - sent) < 1024) break;
                    if (sw.ElapsedMilliseconds > 62000) break;
                    Thread.Sleep(15);
                }
                // 余量
                int rest = m.Length - sent;
                if (rest > 0)
                {
                    var all = m.Snapshot(sent);
                    var chunk = new byte[rest];
                    Array.Copy(all, 0, chunk, 0, rest);
                    if (first) { asr.SendFirst(chunk); first = false; }
                    else asr.SendNext(chunk);
                    sent = m.Length;
                }
                if (first) { asr.SendFirst(new byte[1024]); }
                Paths.Log("发送完成：已发 " + sent + " 字节，录到 " + m.Length + " 字节，峰值音量=" + maxRms + "，检测到人声=" + hasSpeech);
                asr.SendLast();
                Paths.Log("结束帧已发出，等识别…");
                string text = asr.WaitResult(9000);
                if (string.IsNullOrEmpty(text))
                {
                    string err = asr.Error;
                    lastRecEnd = DateTime.Now;
                    if (err == "") { Paths.Log("识别失败：没拿到结果（音频太短或连接已收尾）"); }
                    else { Paths.Log("识别失败: " + err); }
                    // 失败只在本机浮条里说一句，不再弹托盘气泡：气泡会抢焦点，别人正在打的字会被打断
                    hud.ShowError(err == "" ? "没听清，再说一次" : "识别出错");
                }
                else if (WordLen(text) < 2)
                {
                    // 「他有。」「那个。」这类单字结果，上屏只会让人多按一次退格
                    lastRecEnd = DateTime.Now;
                    Paths.Log("忽略：结果太短（" + (text == null ? 0 : text.Length) + " 字）");
                    hud.ShowError("只听到一个字，再说一次");
                }
                else
                {
                    lastRecEnd = DateTime.Now;
                    Paths.Log("识别成功: " + (text == null ? 0 : text.Length) + " 字");
                    var pctx = new PipelineContext();
                    pctx.Process = recordProc;
                    pctx.Scene = sceneNow;
                    text = TextPipeline.Run(text, pctx);
                    Paths.Log("后处理[" + AppProfile.Name(pctx.Scene) + "]: " + (text == null ? 0 : text.Length) + " 字");
                    History.Add(text);
                    if (fromBench || cfg.OutputMode == "clipboard")
                    {
                        Output.ToClipboard(text);
                        hud.ShowDoneLabel(fromBench ? "已复制（工作台）" : "已复制", text);
                    }
                    else
                    {
                        bool ok = Output.TypeTextChunked(text, targetHwnd);
                        if (ok)
                        {
                            hud.ShowDone(text);
                        }
                        else
                        {
                            Output.ToClipboard(text);
                            Paths.Log("上屏失败，已转剪贴板");
                            hud.ShowDoneLabel("没上屏，已复制", text);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Paths.Log("异常: " + ex.Message);
                hud.ShowError("出错：" + ex.Message);
                tray.ShowBalloonTip(2500, "狼语输入法", "出错：" + ex.Message, ToolTipIcon.Error);
            }
            finally
            {
                try { if (asr != null) asr.Dispose(); } catch { }
                try { if (m != null) m.Dispose(); } catch { }
                recording = false;
                stopping = false;
                fromBench = false;
                mic = null;
                tray.Icon = icoIdle;
                tray.Text = TrayText();
                try { if (startItem != null) startItem.Text = "开始说话（也可以按 " + (hk != null ? hk.Text : "快捷键") + "）"; } catch { }
            }
        }

        protected override void ExitThreadCore()
        {
            try { UnregisterHotKey(hotkeyWin.Handle, 1); } catch { }
            try { if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook); } catch { }
            try { if (rmsTimer != null) rmsTimer.Stop(); } catch { }
            try { if (pollTimer != null) pollTimer.Stop(); } catch { }
            try { if (hud != null) hud.HideNow(); } catch { }
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            base.ExitThreadCore();
        }
    }

    static class Ext
    {
        public static void DrawRoundedRectApprox(this Graphics g, float x, float y, float w, float h, float r, Pen p)
        {
            var path = new GraphicsPath();
            path.AddArc(x, y, r * 2, r * 2, 180, 90);
            path.AddArc(x + w - r * 2, y, r * 2, r * 2, 270, 90);
            path.AddArc(x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90);
            path.AddArc(x, y + h - r * 2, r * 2, r * 2, 90, 90);
            path.CloseFigure();
            g.DrawPath(p, path);
            path.Dispose();
        }
    }

    class HotkeyWindow : NativeWindow
    {
        public event Action<int> Hotkey;
        const int WM_HOTKEY = 0x0312;
        public HotkeyWindow()
        {
            CreateHandle(new CreateParams());
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                if (Hotkey != null) Hotkey(m.WParam.ToInt32());
            }
            base.WndProc(ref m);
        }
    }

    class WorkbenchWeb : Form
    {
        readonly TrayApp app;
        readonly Microsoft.Web.WebView2.WinForms.WebView2 view;
        bool ready = false;
        // 工作台页面的唯一合法路径（精确比较用，避免子串判定被绕过）
        string allowPath = "";
        System.Windows.Forms.Timer tick;
        string histSig = "";
        List<HistoryItem> hist = new List<HistoryItem>();
        bool pressSpeak = false;
        bool sentPage = false;
        int pendingPage = -1;
        int lastPushMs = 0;

        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern uint GetDpiForSystem();

        float dpi = 1f;
        int S(int v) { return (int)Math.Round(v * dpi); }
        int P(int px) { return (int)Math.Round(px / dpi); }

        public WorkbenchWeb(TrayApp owner)
        {
            app = owner;
            try { uint d = GetDpiForSystem(); if (d >= 96) dpi = d / 96f; } catch { dpi = 1f; }

            int w = 1180, h = 760;
            try
            {
                var wa = Screen.PrimaryScreen.WorkingArea;
                int maxW = P(wa.Width) - 60;
                int maxH = P(wa.Height) - 60;
                if (w > maxW) w = maxW;
                if (h > maxH) h = maxH;
                if (w < 900) w = 900;
                if (h < 640) h = 640;
            }
            catch { }

            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            Text = "狼语输入法";
            // 适配小屏：窗口不超出屏幕工作区，避免右侧被裁
            try
            {
                var wa = Screen.PrimaryScreen.WorkingArea;
                int mw = (int)Math.Round(wa.Width / dpi) - 40;
                int mh = (int)Math.Round(wa.Height / dpi) - 60;
                if (mw > 640 && w > mw) w = mw;
                if (mh > 480 && h > mh) h = mh;
            }
            catch { }
            ClientSize = new Size(S(w), S(h));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            view = new Microsoft.Web.WebView2.WinForms.WebView2();
            view.Dock = DockStyle.Fill;
            Controls.Add(view);

            tick = new System.Windows.Forms.Timer();
            tick.Interval = 180;
            tick.Tick += delegate { OnTick(); };
        }

        public void GoPage(int n)
        {
            pendingPage = n;
            ApplyPendingPage();
        }

        void ApplyPendingPage()
        {
            if (pendingPage < 0) return;
            try
            {
                if (view == null || view.CoreWebView2 == null) return;
                view.CoreWebView2.ExecuteScriptAsync("switchPage(" + pendingPage + ")");
                pendingPage = -1;
            }
            catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try
            {
                using (var p = Round(new Rectangle(0, 0, Width, Height), S(16)))
                    Region = new Region(p);
            }
            catch { }
            InitAsync();
            tick.Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            try { tick.Stop(); } catch { }
            try { if (view != null) view.Dispose(); } catch { }
            base.OnFormClosed(e);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (pressSpeak)
            {
                pressSpeak = false;
                app.StopRecord();
            }
        }

        static GraphicsPath Round(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = radius * 2;
            if (d > r.Height) d = r.Height;
            if (d > r.Width) d = r.Width;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        async void InitAsync()
        {
            try
            {
                Paths.Ensure();
                string html = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "workbench.html");
                if (!File.Exists(html))
                {
                    Paths.Log("工作台页面缺失：" + html);
                    return;
                }
                string udf = Path.Combine(Paths.Dir, "webview");
                var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, udf, null);
                await view.EnsureCoreWebView2Async(env);
                var cw = view.CoreWebView2;
                cw.Settings.AreDefaultContextMenusEnabled = false;
                cw.Settings.AreDevToolsEnabled = false;
                cw.Settings.IsStatusBarEnabled = false;
                cw.Settings.IsZoomControlEnabled = false;
                cw.Settings.AreBrowserAcceleratorKeysEnabled = false;
                allowPath = Path.GetFullPath(html);
                cw.WebMessageReceived += OnWebMessage;
                // 只允许停留在本地工作台页面：拦截外部跳转与新窗口，避免消息桥被别的页面接管
                cw.NavigationStarting += delegate(object s, Microsoft.Web.WebView2.Core.CoreWebView2NavigationStartingEventArgs ev)
                {
                    try
                    {
                        if (!IsWorkbenchUri(ev.Uri)) { ev.Cancel = true; Paths.Log("已拦截工作台跳转：" + ev.Uri); }
                    }
                    catch { ev.Cancel = true; }
                };
                cw.NewWindowRequested += delegate(object s, Microsoft.Web.WebView2.Core.CoreWebView2NewWindowRequestedEventArgs ev)
                {
                    ev.Handled = true;
                    try { Paths.Log("已拦截新窗口请求：" + ev.Uri); } catch { }
                };
                cw.NavigationCompleted += delegate
                {
                    ready = true;
                    PushState();
                };
                cw.Navigate(new Uri(html).AbsoluteUri);
                Paths.Log("工作台已加载 WebView2：" + (view.CoreWebView2.Environment.BrowserVersionString));
            }
            catch (Exception ex)
            {
                Paths.Log("工作台 WebView 初始化失败: " + ex.Message);
            }
        }

        void OnTick()
        {
            ApplyPendingPage();
            if (!ready || !Visible) return;
            int now = Environment.TickCount;
            if (app.IsRecording || now - lastPushMs > 400)
            {
                lastPushMs = now;
                PushState();
            }
        }

        static string Esc(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder();
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\r': break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("  "); break;
                    default:
                        if (c < ' ') sb.Append(' ');
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        void RefreshHistory()
        {
            string sig = "0";
            try
            {
                if (File.Exists(Paths.HistoryFile))
                {
                    var fi = new FileInfo(Paths.HistoryFile);
                    sig = fi.LastWriteTimeUtc.Ticks + ":" + fi.Length;
                }
            }
            catch { }
            if (sig != histSig)
            {
                histSig = sig;
                hist = History.Load(60);
            }
        }

        int TodayCount()
        {
            int n = 0;
            DateTime today = DateTime.Today;
            foreach (var it in hist) if (it.Time >= today) n++;
            return n;
        }

        string imeSkin; int imePage; string imePaging; bool imeFuzzy; bool imeLoaded;
        int imeWidth = 760; string imeSchemas = "";

        void LoadIme()
        {
            if (imeLoaded) return;
            imeLoaded = true;
            try
            {
                if (ImeBridge.NeedsInit())
                {
                    ImeBridge.ApplySkin("langyu_aurora");
                    DeployAsync("创意皮肤已写入输入法");
                }
                imeSkin = ImeBridge.CurrentSkin();
                imePage = ImeBridge.PageSize();
                imePaging = ImeBridge.Paging();
                imeFuzzy = ImeBridge.Fuzzy();
                imeWidth = ImeBridge.MaxWidth();
                imeSchemas = ImeBridge.Schemas();
            }
            catch { }
        }

        void DeployAsync(string done)
        {
            var th = new System.Threading.Thread(new System.Threading.ThreadStart(delegate
            {
                ImeBridge.Deploy();
                try { BeginInvoke(new Action(delegate { ToastJs(done); })); } catch { }
            }));
            th.IsBackground = true;
            th.Start();
        }

        public void RefreshContext()
        {
            try { PushState(); } catch { }
        }

        void PushState()
        {
            if (!ready) return;
            LoadIme();
            try
            {
                RefreshHistory();
                var sb = new StringBuilder();
                sb.Append("window.__state({");
                sb.Append("recording:").Append(app.IsRecording ? "true" : "false").Append(",");
                sb.Append("stopping:").Append(app.IsStopping ? "true" : "false").Append(",");
                sb.Append("rms:").Append(app.CurrentRms).Append(",");
                sb.Append("hotkey:\"").Append(Esc(app.HotkeyText)).Append("\",");
                sb.Append("lastkey:\"").Append(Esc(app.LastKey)).Append("\",");
                sb.Append("lastkeyt:\"").Append(Esc(app.LastKeyAt)).Append("\",");
                sb.Append("hkmode:\"").Append(Esc(app.HotkeyModeText)).Append("\",");
                sb.Append("output:\"").Append(Esc(app.Cfg.OutputMode)).Append("\",");
                sb.Append("autostart:").Append(app.AutoStartOn ? "true" : "false").Append(",");
                sb.Append("today:").Append(TodayCount()).Append(",");
                if (!sentPage) { sb.Append("page:").Append(TrayApp.StartPage).Append(","); sentPage = true; }
                sb.Append("hotwords:\"").Append(Esc(string.Join("  ", app.Cfg.Hotwords.ToArray()))).Append("\",");
                sb.Append("keysOk:").Append(app.Cfg.KeysReady ? "true" : "false").Append(",");
                sb.Append("provider:\"").Append(Esc(app.Cfg.Provider)).Append("\",");
                sb.Append("aibase:\"").Append(Esc(app.Cfg.OpenAiBase)).Append("\",");
                sb.Append("aimodel:\"").Append(Esc(app.Cfg.OpenAiModel)).Append("\",");
                sb.Append("skin:\"").Append(Esc(imeSkin)).Append("\",");
                sb.Append("pagesize:").Append(imePage).Append(",");
                sb.Append("paging:\"").Append(Esc(imePaging)).Append("\",");
                sb.Append("fuzzy:").Append(imeFuzzy ? "true" : "false").Append(",");
                sb.Append("maxwidth:").Append(imeWidth).Append(",");
                sb.Append("schemas:\"").Append(Esc(imeSchemas)).Append("\",");
                sb.Append("ctx:\"").Append(Esc(app.CtxName)).Append("\",");
                sb.Append("ctxproc:\"").Append(Esc(app.CtxProc)).Append("\",");
                sb.Append("ctxhist:\"").Append(Esc(app.CtxHist)).Append("\",");
                sb.Append("ctxaware:").Append(app.Cfg.ContextAware ? "true" : "false").Append(",");
                sb.Append("titlegate:").Append(app.Cfg.TitleGate ? "true" : "false").Append(",");
                sb.Append("history:[");
                for (int i = 0; i < hist.Count && i < 60; i++)
                {
                    if (i > 0) sb.Append(",");
                    sb.Append("{\"t\":\"").Append(hist[i].Time.ToString("MM-dd HH:mm")).Append("\",");
                    sb.Append("\"x\":\"").Append(Esc(hist[i].Text)).Append("\"}");
                }
                sb.Append("]})");
                view.CoreWebView2.ExecuteScriptAsync(sb.ToString());
            }
            catch { }
        }

        void ToastJs(string t)
        {
            if (!ready) return;
            try { view.CoreWebView2.ExecuteScriptAsync("window.__toast(\"" + Esc(t) + "\")"); }
            catch { }
        }

        // 判断一个 URI 是否就是本地那份 workbench.html（精确路径比较，不做子串匹配）
        bool IsWorkbenchUri(string u)
        {
            try
            {
                if (string.IsNullOrEmpty(u) || allowPath.Length == 0) return false;
                Uri x = new Uri(u);
                if (!x.IsFile) return false;
                string p = x.LocalPath;
                if (string.IsNullOrEmpty(p)) return false;
                return string.Equals(Path.GetFullPath(p), allowPath, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        void OnWebMessage(object sender, Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
        {
            // 来源校验：只接受来自本地工作台页面的消息，其它页面一律丢弃
            try
            {
                if (!IsWorkbenchUri(e.Source)) { Paths.Log("已丢弃非工作台来源的消息：" + e.Source); return; }
            }
            catch { return; }
            string s = "";
            try { s = e.TryGetWebMessageAsString(); } catch { }
            if (string.IsNullOrEmpty(s)) return;
            int bar = s.IndexOf('|');
            string cmd = bar > 0 ? s.Substring(0, bar) : s;
            string arg = bar > 0 ? s.Substring(bar + 1) : "";

            if (cmd == "drag")
            {
                ReleaseCapture();
                SendMessage(Handle, 0xA1, (IntPtr)0x2, IntPtr.Zero);
                return;
            }
            if (cmd == "min") { WindowState = FormWindowState.Minimized; return; }
            if (cmd == "close") { Hide(); app.NotifyWorkbenchHidden(); return; }
            if (cmd == "startRec") { pressSpeak = true; app.StartRecordFromWorkbench(); PushState(); return; }
            if (cmd == "stopRec") { pressSpeak = false; app.StopRecord(); PushState(); return; }
            if (cmd == "output") { app.SetOutputMode(arg); PushState(); return; }
            if (cmd == "autostart") { app.ToggleAutoStart(); PushState(); return; }
            if (cmd == "ctxaware") { app.SetContextAware(arg != "0"); PushState(); return; }
            if (cmd == "titlegate") { app.SetTitleGate(arg != "0"); PushState(); return; }
            if (cmd == "openDir") { app.OpenConfigFolder(); return; }
            if (cmd == "pollkey")
            {
                string js = "window.__keys({k:\"" + Esc(app.LastKey) + "\",t:\"" + Esc(app.LastKeyAt)
                          + "\",want:\"" + Esc(app.HotkeyText) + "\",m:\"" + Esc(app.Cfg.HotkeyMode) + "\"})";
                try { view.CoreWebView2.ExecuteScriptAsync(js); } catch { }
                return;
            }
            if (cmd == "openLog") { app.OpenLog(); return; }
            if (cmd == "openReadme") { app.OpenReadme(); return; }
            if (cmd == "openLicense") { app.OpenLicense(); return; }
            if (cmd == "openNotice") { app.OpenNotice(); return; }
            if (cmd == "quit") { app.QuitApp(); return; }
            if (cmd == "clearHistory") { History.Clear(); histSig = ""; PushState(); ToastJs("历史已清空"); return; }
            if (cmd == "resetHotwords")
            {
                app.Cfg.Hotwords.Clear();
                app.Cfg.Hotwords.AddRange(Config.DefaultHotwords());
                PushState();
                ToastJs("已恢复默认，记得点保存");
                return;
            }
            if (cmd == "saveHotwords")
            {
                var words = arg.Split(new char[] { ' ', ',', '，', ';', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                app.Cfg.Hotwords.Clear();
                foreach (var w in words) app.Cfg.Hotwords.Add(w);
                app.Cfg.Save();
                app.NotifyHotwordsChanged();
                PushState();
                ToastJs("热词已保存（" + app.Cfg.Hotwords.Count + " 个）");
                return;
            }
            if (cmd == "hotkeymode") { app.ApplyHotkeyMode(arg); return; }
            if (cmd == "hotkey")
            {
                if (string.IsNullOrEmpty(arg)) return;
                bool ok = app.ApplyHotkeySpec(arg);
                PushState();
                ToastJs(ok ? ("快捷键已改为 " + arg) : "这个组合被占用了，换一个");
                return;
            }
            if (cmd == "copy")
            {
                int idx;
                if (int.TryParse(arg, out idx) && idx >= 0 && idx < hist.Count)
                {
                    Output.ToClipboard(hist[idx].Text);
                    ToastJs("已复制到剪贴板");
                }
                return;
            }
            if (cmd == "saveKeys")
            {
                var ps = arg.Split('|');
                // 新格式：provider|appid|apiKey|apiSecret|aiBase|aiModel|aiKey
                if (ps.Length >= 7)
                {
                    app.Cfg.Provider = (ps[0].Trim() == "openai") ? "openai" : "xfyun";
                    app.Cfg.AppId = ps[1].Trim();
                    app.Cfg.ApiKey = ps[2].Trim();
                    app.Cfg.ApiSecret = ps[3].Trim();
                    app.Cfg.OpenAiBase = ps[4].Trim();
                    app.Cfg.OpenAiModel = ps[5].Trim();
                    app.Cfg.OpenAiKey = ps[6].Trim();
                }
                else if (ps.Length >= 3)
                {
                    // 兼容老格式：appid|apiKey|apiSecret
                    app.Cfg.AppId = ps[0].Trim();
                    app.Cfg.ApiKey = ps[1].Trim();
                    app.Cfg.ApiSecret = ps[2].Trim();
                }
                else { ToastJs("密钥没填全"); return; }
                app.Cfg.Save();
                PushState();
                ToastJs(app.Cfg.KeysReady ? "已保存，按快捷键说一句试试" : "还没填全：按当前引擎把对应几项填齐");
                return;
            }
            if (cmd == "openXF" || cmd == "openDoc")
            {
                string url = "https://console.xfyun.cn/services/iat";
                string tip = "console.xfyun.cn/services/iat";
                bool isAi = (app.Cfg.Provider == "openai");
                if (isAi)
                {
                    string b = (app.Cfg.OpenAiBase == null ? "" : app.Cfg.OpenAiBase.ToLowerInvariant());
                    if (b.IndexOf("siliconflow") >= 0)
                    {
                        url = "https://docs.siliconflow.cn/cn/api-reference/audio/create-audio-transcriptions";
                        tip = "docs.siliconflow.cn";
                    }
                    else if (b.IndexOf("dashscope") >= 0 || b.IndexOf("aliyun") >= 0)
                    {
                        url = "https://help.aliyun.com/zh/model-studio/speech-recognition-models";
                        tip = "help.aliyun.com/zh/model-studio";
                    }
                    else if (b.IndexOf("openai.com") >= 0 || b.Length == 0)
                    {
                        url = "https://platform.openai.com/docs/guides/speech-to-text";
                        tip = "platform.openai.com/docs";
                    }
                    else
                    {
                        url = "https://platform.openai.com/docs/api-reference/audio/createTranscription";
                        tip = "platform.openai.com/docs/api-reference/audio";
                    }
                }
                try { System.Diagnostics.Process.Start(url); }
                catch { ToastJs("浏览器没打开，地址：" + tip); }
                return;
            }
            if (cmd == "skin")
            {
                LoadIme();
                ImeBridge.ApplySkin(arg);
                imeSkin = ImeBridge.CurrentSkin();
                imeLoaded = true;
                PushState();
                SkinDef sd = ImeBridge.Skin(imeSkin);
                ToastJs("皮肤换成「" + (sd == null ? imeSkin : sd.Name) + "」，正在应用到输入法…");
                DeployAsync("候选窗已换上新皮肤");
                return;
            }
            if (cmd == "pagesize")
            {
                int n;
                if (!int.TryParse(arg, out n)) return;
                ImeBridge.SetPageSize(n);
                imePage = ImeBridge.PageSize();
                imeLoaded = true;
                PushState();
                ToastJs("一屏 " + imePage + " 个候选，正在重新部署");
                DeployAsync("候选数已生效");
                return;
            }
            if (cmd == "paging")
            {
                ImeBridge.SetPaging(arg);
                imePaging = ImeBridge.Paging();
                imeLoaded = true;
                PushState();
                ToastJs("翻页键已改，正在重新部署");
                DeployAsync("翻页键已生效");
                return;
            }
            if (cmd == "fuzzy")
            {
                bool on = arg == "1";
                ImeBridge.SetFuzzy(on);
                imeFuzzy = on;
                imeLoaded = true;
                PushState();
                ToastJs(on ? "模糊音已开：zh/z、n/l、an/ang 都认" : "模糊音已关，只认标准拼音");
                DeployAsync("拼写规则已生效");
                return;
            }
            if (cmd == "maxwidth")
            {
                int w;
                if (!int.TryParse(arg, out w)) return;
                ImeBridge.SetMaxWidth(w);
                imeWidth = ImeBridge.MaxWidth();
                imeLoaded = true;
                PushState();
                ToastJs("候选窗宽度改成 " + imeWidth + "，正在重新部署");
                DeployAsync("候选窗宽度已生效");
                return;
            }
            if (cmd == "schema")
            {
                string[] ab = (arg == null ? "" : arg).Split('|');
                if (ab.Length < 2) return;
                ImeBridge.SetSchema(ab[0], ab[1] == "1");
                imeSchemas = ImeBridge.Schemas();
                imeLoaded = true;
                PushState();
                ToastJs(ab[1] == "1" ? "方案已打开：" + ab[0] : "方案已关闭：" + ab[0]);
                DeployAsync("方案列表已生效");
                return;
            }
            if (cmd == "phrases")
            {
                var plist = ImeBridge.Phrases();
                var pb = new StringBuilder();
                pb.Append("window.__phrases([");
                for (int i = 0; i < plist.Count; i++)
                {
                    if (i > 0) pb.Append(",");
                    pb.Append("{\"c\":\"").Append(Esc(plist[i][0])).Append("\",");
                    pb.Append("\"t\":\"").Append(Esc(plist[i][1])).Append("\"}");
                }
                pb.Append("],").Append(ImeBridge.DictCount()).Append(",\"").Append(Esc(ImeBridge.SchemaName())).Append("\")");
                try { view.CoreWebView2.ExecuteScriptAsync(pb.ToString()); } catch { }
                return;
            }
            if (cmd == "phraseadd")
            {
                var ps = arg.Split(new char[] { '|' });
                if (ps.Length < 2) { ToastJs("编码和内容都要填"); return; }
                if (ImeBridge.AddPhrase(ps[0], ps[1]))
                {
                    string code = ps[0].Trim();
                    if (code.Length > 0 && code[0] != ';') code = ";" + code;
                    ToastJs("加好了，输入 " + code + " 就出这句");
                    DeployAsync("短语已生效");
                }
                else ToastJs("编码 2~3 个字母，内容别空着");
                return;
            }
            if (cmd == "phrasedel")
            {
                ImeBridge.DelPhrase(arg);
                ToastJs("已删掉 " + arg);
                DeployAsync("短语已生效");
                return;
            }
            if (cmd == "deploy")
            {
                ToastJs("正在重新部署词库…");
                DeployAsync("整理完成，词库已重新加载");
                return;
            }
            if (cmd == "openRimeDir")
            {
                try { System.Diagnostics.Process.Start("explorer.exe", ImeBridge.RimeDir); } catch { }
                return;
            }
        }

        public void RefreshUi()
        {
            if (InvokeRequired) { BeginInvoke(new Action(RefreshUi)); return; }
            PushState();
        }
    }

    class WorkbenchForm : Form
    {
        const int WB_W = 1080, WB_H = 700, NAV_W = 232, TITLE_H = 64, GAP = 36;
        const int NAV_TOP = 104, NAV_H = 46, NAV_STEP = 54;

        const int H_NONE = -1, H_MIN = 1, H_CLOSE = 2;
        const int H_NAV0 = 10, H_NAV1 = 11, H_NAV2 = 12, H_NAV3 = 13;
        const int H_SPEAK = 20, H_MODE_INPUT = 21, H_MODE_CLIP = 22, H_HKCHANGE = 23;
        const int H_SAVE_HOT = 30, H_RESET_HOT = 31, H_CLEAR_HIS = 32, H_CHIP = 33;
        const int H_OPEN_DIR = 40, H_OPEN_LOG = 41, H_AUTOSTART = 42, H_QUIT = 43, H_README = 44;
        const int H_COPY_BASE = 200, H_CHIP_BASE = 300;

        readonly TrayApp app;
        float dpi = 1f;
        int S(int v) { return (int)Math.Round(v * dpi); }
        int P(int px) { return (int)Math.Round(px / dpi); }

        Font fH1, fH2, fBody, fSmall, fTiny, fNav, fNum;
        int page = 0;
        int hover = H_NONE;
        int listOffset = 0;
        bool recordingHotkey = false;
        string hotkeyDraft = "";
        string toast = "";
        DateTime toastUntil = DateTime.MinValue;
        bool pressSpeak = false;

        System.Windows.Forms.Timer tick;
        TextBox hotBox;
        List<HistoryItem> history = new List<HistoryItem>();
        int today = 0;
        static readonly string[] ChipWords = new string[] {
            "会议","方案","确认","明天","预算","排期","复盘","客户","需求","上线",
            "审批","合同","发票","报销","对接人","工单编号","异常处理","优先级"
        };

        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public WorkbenchForm(TrayApp owner)
        {
            app = owner;
            float baseDpi = 1f;
            try { uint d = GetDpi(); if (d >= 96) baseDpi = d / 96f; } catch { baseDpi = 1f; }
            float fit = 1f;
            try
            {
                var wa = Screen.PrimaryScreen.WorkingArea;
                float fw = (float)wa.Width / (WB_W * baseDpi);
                float fh = (float)wa.Height / (WB_H * baseDpi);
                fit = Math.Min(1f, Math.Min(fw, fh));
                if (fit > 1f) fit = 1f;
                if (fit < 0.6f) fit = 0.6f;
            }
            catch { }
            dpi = baseDpi * fit;

            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            DoubleBuffered = true;
            KeyPreview = true;
            Text = "狼语输入法";
            ClientSize = new Size(S(WB_W), S(WB_H));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            fH1 = new Font("Microsoft YaHei UI", 21f, FontStyle.Bold, GraphicsUnit.Point);
            fH2 = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold, GraphicsUnit.Point);
            fBody = new Font("Microsoft YaHei UI", 12f, FontStyle.Regular, GraphicsUnit.Point);
            fSmall = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Regular, GraphicsUnit.Point);
            fTiny = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
            fNav = new Font("Microsoft YaHei UI", 12.5f, FontStyle.Regular, GraphicsUnit.Point);
            fNum = new Font("Microsoft YaHei UI", 26f, FontStyle.Bold, GraphicsUnit.Point);

            hotBox = new TextBox();
            hotBox.Multiline = true;
            hotBox.BorderStyle = BorderStyle.None;
            hotBox.BackColor = Color.White;
            hotBox.Font = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Regular, GraphicsUnit.Point);
            hotBox.ForeColor = Color.FromArgb(40, 46, 62);
            hotBox.ScrollBars = ScrollBars.Vertical;
            hotBox.Location = new Point(S(NAV_W + GAP + 36), S(242));
            hotBox.Size = new Size(S(WB_W - NAV_W - GAP * 2 - 72), S(188));
            hotBox.Visible = false;
            Controls.Add(hotBox);

            tick = new System.Windows.Forms.Timer();
            tick.Interval = 110;
            tick.Tick += delegate { OnTick(); };
            tick.Start();

            History.Changed += HistoryChanged;
            LoadData();
        }

        [DllImport("user32.dll")] static extern uint GetDpiForSystem();
        static uint GetDpi()
        {
            try { return GetDpiForSystem(); } catch { return 96; }
        }

        void HistoryChanged()
        {
            try
            {
                if (InvokeRequired) { BeginInvoke(new Action(HistoryChanged)); return; }
                LoadData();
                Invalidate();
            }
            catch { }
        }

        void LoadData()
        {
            history = History.Load(60);
            today = History.CountToday();
        }

        public void RefreshUi()
        {
            if (InvokeRequired) { BeginInvoke(new Action(RefreshUi)); return; }
            LoadData();
            Invalidate();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (pressSpeak)
            {
                pressSpeak = false;
                app.StopRecord();
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try
            {
                using (var p = Round(new Rectangle(0, 0, Width, Height), S(18)))
                    Region = new Region(p);
            }
            catch { }
            Activate();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            try { History.Changed -= HistoryChanged; } catch { }
            try { tick.Stop(); } catch { }
            base.OnFormClosed(e);
        }

        void OnTick()
        {
            bool active = app.IsRecording;
            if (active || recordingHotkey) Invalidate();
            if (toast != "" && DateTime.Now > toastUntil) { toast = ""; Invalidate(); }
        }

        void ShowToast(string s)
        {
            toast = s;
            toastUntil = DateTime.Now.AddMilliseconds(1800);
            Invalidate();
        }

        // ---------------------------------------------------------------- 绘制基础

        static GraphicsPath Round(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = radius * 2;
            if (d > r.Height) d = r.Height;
            if (d > r.Width) d = r.Width;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        void FillRound(Graphics g, Rectangle r, int radius, Color c)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (var p = Round(r, radius))
            using (var b = new SolidBrush(c))
                g.FillPath(b, p);
        }

        void StrokeRound(Graphics g, Rectangle r, int radius, Color c, float w)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (var p = Round(r, radius))
            using (var pen = new Pen(c, w))
                g.DrawPath(pen, p);
        }

        void DrawCard(Graphics g, Rectangle r)
        {
            FillRound(g, r, S(16), Color.White);
            StrokeRound(g, r, S(16), Color.FromArgb(233, 238, 247), Math.Max(1f, dpi));
        }

        void Txt(Graphics g, string s, Font f, Color c, int x, int y, int w, int h, StringAlignment al)
        {
            var sf = new StringFormat();
            sf.Alignment = al;
            sf.LineAlignment = StringAlignment.Center;
            sf.FormatFlags = StringFormatFlags.NoWrap;
            sf.Trimming = StringTrimming.EllipsisCharacter;
            using (var b = new SolidBrush(c))
                g.DrawString(s, f, b, new RectangleF(S(x), S(y), S(w), S(h)), sf);
            sf.Dispose();
        }

        void DrawPill(Graphics g, Rectangle r, Color bg, string text, Color fg, Font f)
        {
            FillRound(g, r, r.Height / 2, bg);
            var sf = new StringFormat();
            sf.Alignment = StringAlignment.Center;
            sf.LineAlignment = StringAlignment.Center;
            using (var b = new SolidBrush(fg))
                g.DrawString(text, f, b, new RectangleF(r.X, r.Y, r.Width, r.Height), sf);
            sf.Dispose();
        }

        void DrawToggle(Graphics g, Rectangle r, bool on)
        {
            FillRound(g, r, r.Height / 2, on ? Color.FromArgb(77, 107, 254) : Color.FromArgb(215, 222, 236));
            int pad = r.Height / 7;
            int d = r.Height - pad * 2;
            int cx = on ? r.Right - pad - d : r.X + pad;
            using (var b = new SolidBrush(Color.White))
                g.FillEllipse(b, cx, r.Y + pad, d, d);
        }

        void MicGlyph(Graphics g, RectangleF r, Color c)
        {
            float w = r.Width, h = r.Height;
            float bw = w * 0.30f, bh = h * 0.44f;
            float bx = r.X + (w - bw) / 2f, by = r.Y + h * 0.10f;
            FillRoundF(g, new RectangleF(bx, by, bw, bh), bw / 2f, c);
            float thick = Math.Max(1.4f, w * 0.085f);
            using (var pen = new Pen(c, thick))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                g.DrawArc(pen, bx - w * 0.11f, by + bh * 0.22f, bw + w * 0.22f, bh * 0.95f, 15, 150);
                g.DrawLine(pen, r.X + w / 2f, by + bh * 1.10f, r.X + w / 2f, r.Y + h * 0.90f);
                g.DrawLine(pen, r.X + w * 0.33f, r.Y + h * 0.92f, r.X + w * 0.67f, r.Y + h * 0.92f);
            }
        }

        void FillRoundF(Graphics g, RectangleF r, float radius, Color c)
        {
            int d = (int)(radius * 2);
            using (var p = new GraphicsPath())
            {
                p.AddArc(r.X, r.Y, d, d, 180, 90);
                p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                p.CloseFigure();
                using (var b = new SolidBrush(c)) g.FillPath(b, p);
            }
        }

        void ClockGlyph(Graphics g, RectangleF r, Color c)
        {
            float w = r.Width;
            using (var pen = new Pen(c, Math.Max(1.4f, w * 0.09f)))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                g.DrawEllipse(pen, r.X + w * 0.10f, r.Y + w * 0.10f, w * 0.80f, w * 0.80f);
                g.DrawLine(pen, r.X + w * 0.50f, r.Y + w * 0.30f, r.X + w * 0.50f, r.Y + w * 0.53f);
                g.DrawLine(pen, r.X + w * 0.50f, r.Y + w * 0.53f, r.X + w * 0.68f, r.Y + w * 0.63f);
            }
        }

        void HashGlyph(Graphics g, RectangleF r, Color c)
        {
            float w = r.Width;
            using (var pen = new Pen(c, Math.Max(1.4f, w * 0.09f)))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                g.DrawLine(pen, r.X + w * 0.38f, r.Y + w * 0.14f, r.X + w * 0.28f, r.Y + w * 0.86f);
                g.DrawLine(pen, r.X + w * 0.68f, r.Y + w * 0.14f, r.X + w * 0.58f, r.Y + w * 0.86f);
                g.DrawLine(pen, r.X + w * 0.18f, r.Y + w * 0.36f, r.X + w * 0.82f, r.Y + w * 0.36f);
                g.DrawLine(pen, r.X + w * 0.14f, r.Y + w * 0.64f, r.X + w * 0.78f, r.Y + w * 0.64f);
            }
        }

        void SliderGlyph(Graphics g, RectangleF r, Color c)
        {
            float w = r.Width, h = r.Height;
            using (var pen = new Pen(c, Math.Max(1.4f, w * 0.09f)))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                g.DrawLine(pen, r.X + w * 0.12f, r.Y + h * 0.32f, r.X + w * 0.88f, r.Y + h * 0.32f);
                g.DrawLine(pen, r.X + w * 0.12f, r.Y + h * 0.68f, r.X + w * 0.88f, r.Y + h * 0.68f);
            }
            using (var b = new SolidBrush(Color.White)) { }
            using (var b = new SolidBrush(c))
            {
                g.FillEllipse(b, r.X + w * 0.58f, r.Y + h * 0.32f - w * 0.10f, w * 0.20f, w * 0.20f);
                g.FillEllipse(b, r.X + w * 0.22f, r.Y + h * 0.68f - w * 0.10f, w * 0.20f, w * 0.20f);
            }
        }

        // ---------------------------------------------------------------- 主绘制

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.White);

            // 左导航底
            g.FillRectangle(new SolidBrush(Color.FromArgb(247, 249, 253)), 0, 0, S(NAV_W), Height);
            using (var pen = new Pen(Color.FromArgb(236, 241, 249), Math.Max(1f, dpi)))
                g.DrawLine(pen, S(NAV_W), 0, S(NAV_W), Height);
            using (var pen = new Pen(Color.FromArgb(236, 241, 249), Math.Max(1f, dpi)))
                g.DrawLine(pen, 0, S(TITLE_H), S(WB_W), S(TITLE_H));

            DrawTitleBar(g);
            DrawNav(g);

            if (page == 0) DrawPageVoice(g);
            else if (page == 1) DrawPageHistory(g);
            else if (page == 2) DrawPageHotwords(g);
            else DrawPageSettings(g);

            if (toast != "")
            {
                int tw = S(264), th = S(40);
                var tr = new Rectangle(S(WB_W / 2 - 132), S(WB_H - 84), tw, th);
                FillRound(g, tr, th / 2, Color.FromArgb(32, 36, 50));
                DrawCentered(g, toast, fSmall, Color.White, tr);
            }
        }

        void DrawTitleBar(Graphics g)
        {
            var icon = new Rectangle(S(24), S(18), S(28), S(28));
            FillRound(g, icon, S(9), Color.FromArgb(77, 107, 254));
            MicGlyph(g, new RectangleF(S(30), S(22), S(16), S(20)), Color.White);

            Txt(g, "狼语输入法", fH2, Color.FromArgb(26, 30, 44), 62, 14, 200, 24, StringAlignment.Near);
            Txt(g, "语音输入工作台", fTiny, Color.FromArgb(138, 147, 168), 62, 39, 200, 18, StringAlignment.Near);

            // 窗口按钮
            bool minHot = hover == H_MIN, closeHot = hover == H_CLOSE;
            var rMin = new Rectangle(S(WB_W - 92), S(16), S(30), S(30));
            var rClose = new Rectangle(S(WB_W - 54), S(16), S(30), S(30));
            if (minHot) FillRound(g, rMin, S(8), Color.FromArgb(240, 243, 250));
            if (closeHot) FillRound(g, rClose, S(8), Color.FromArgb(255, 231, 233));
            using (var pen = new Pen(Color.FromArgb(minHot ? 60 : 130, 70, 78), Math.Max(1.4f, 1.6f * dpi)))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                g.DrawLine(pen, rMin.X + S(10), rMin.Y + S(15), rMin.X + S(20), rMin.Y + S(15));
            }
            using (var pen = new Pen(Color.FromArgb(closeHot ? 235 : 130, closeHot ? 64 : 70, closeHot ? 68 : 78), Math.Max(1.4f, 1.6f * dpi)))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                g.DrawLine(pen, rClose.X + S(11), rClose.Y + S(10), rClose.X + S(19), rClose.Y + S(20));
                g.DrawLine(pen, rClose.X + S(19), rClose.Y + S(10), rClose.X + S(11), rClose.Y + S(20));
            }
        }

        void DrawNav(Graphics g)
        {
            string[] titles = new string[] { "语音输入", "识别历史", "热词", "设置" };
            for (int i = 0; i < 4; i++)
            {
                int y = NAV_TOP + i * NAV_STEP;
                var r = new Rectangle(S(14), S(y), S(NAV_W - 28), S(NAV_H));
                bool sel = page == i;
                int hid = H_NAV0 + i;
                if (sel) FillRound(g, r, S(12), Color.White);
                else if (hover == hid) FillRound(g, r, S(12), Color.FromArgb(240, 244, 251));
                if (sel) FillRound(g, new Rectangle(S(14), S(y + 13), S(3), S(20)), S(2), Color.FromArgb(77, 107, 254));

                var ico = new RectangleF(S(38), S(y + 14), S(18), S(18));
                Color ic = sel ? Color.FromArgb(77, 107, 254) : Color.FromArgb(140, 149, 170);
                if (i == 0) MicGlyph(g, new RectangleF(S(39), S(y + 12), S(15), S(21)), ic);
                else if (i == 1) ClockGlyph(g, ico, ic);
                else if (i == 2) HashGlyph(g, ico, ic);
                else SliderGlyph(g, ico, ic);

                Txt(g, titles[i], fNav, sel ? Color.FromArgb(30, 36, 54) : Color.FromArgb(92, 101, 122),
                    72, y + 2, 120, NAV_H - 4, StringAlignment.Near);
            }

            // 底部版本信息
            Txt(g, "v1.0 · 讯飞听写 V2.0", fTiny, Color.FromArgb(165, 173, 190), 24, WB_H - 44, 180, 20, StringAlignment.Near);
        }

        // ---------------------------------------------------------------- 页 0 语音

        void DrawPageVoice(Graphics g)
        {
            DrawHeader(g, "语音输入", "按住快捷键说话，松开自动识别并上屏");

            var cardA = new Rectangle(S(NAV_W + GAP), S(176), S(WB_W - NAV_W - GAP * 2), S(206));
            DrawCard(g, cardA);

            bool rec = app.IsRecording;
            bool busy = app.IsStopping;
            Color dot = busy ? Color.FromArgb(255, 159, 67) : (rec ? Color.FromArgb(255, 91, 106) : Color.FromArgb(77, 107, 254));
            var badge = new Rectangle(cardA.X + S(28), cardA.Y + S(32), S(56), S(56));
            FillRound(g, badge, S(18), Color.FromArgb(24, dot));
            MicGlyph(g, new RectangleF(badge.X + S(18), badge.Y + S(12), S(20), S(28)), dot);

            string title = busy ? "正在识别…" : (rec ? "正在听…" : "待命中");
            Txt(g, title, fH2, Color.FromArgb(28, 33, 48), (NAV_W + GAP) + 100, 194, 420, 30, StringAlignment.Near);
            string sub = rec ? "说完松开快捷键，或点下面的按钮结束" : (busy ? "很快就出结果" : "在任意输入框里按住快捷键就能说话");
            Txt(g, sub, fSmall, Color.FromArgb(130, 139, 160), (NAV_W + GAP) + 100, 228, 460, 24, StringAlignment.Near);

            // 波形 / 静止线
            int wx = (NAV_W + GAP) + 100, wy = 272, ww = 330, wh = 44;
            if (rec)
            {
                int rms = app.CurrentRms;
                double norm = Math.Min(1.0, rms / 1500.0);
                if (norm < 0.22) norm = 0.22;
                int bars = 34;
                for (int i = 0; i < bars; i++)
                {
                    double wv = 0.16 + 0.84 * Math.Abs(Math.Sin(Environment.TickCount * 0.004 + i * 0.42));
                    int hh = (int)(S(4) + S(wh - 8) * norm * wv);
                    if (hh > S(wh)) hh = S(wh);
                    int top = S(wy) + (S(wh) - hh) / 2;
                    var br = new Rectangle(S(wx) + i * S(9), top, S(4), hh);
                    FillRound(g, br, S(2), Color.FromArgb(120 + (i * 7) % 120, 109, 138, 255));
                }
            }
            else
            {
                using (var pen = new Pen(Color.FromArgb(232, 237, 246), Math.Max(1f, dpi)))
                    g.DrawLine(pen, S(wx), S(wy + wh / 2), S(wx + ww), S(wy + wh / 2));
            }

            // 快捷键 pill
            var hkPill = new Rectangle(cardA.Right - S(292), cardA.Y + S(28), S(260), S(44));
            FillRound(g, hkPill, S(12), Color.FromArgb(240, 244, 255));
            DrawKeyCaps(g, hkPill, app.HotkeyText);

            // 按住说话按钮
            var btn = new Rectangle(cardA.X + S(100), cardA.Y + S(124), S(160), S(44));
            Color btnBg = rec ? Color.FromArgb(255, 91, 106) : Color.FromArgb(77, 107, 254);
            FillRound(g, btn, S(14), hover == H_SPEAK && !rec ? Color.FromArgb(58, 88, 240) : btnBg);
            DrawCentered(g, rec ? "松开结束" : "按住说话", fBody, Color.White, btn);

            // 提示
            Txt(g, "识别完成后会自动输入到刚才的输入框里；也可以改成只复制到剪贴板。",
                fTiny, Color.FromArgb(150, 158, 176), (NAV_W + GAP) + 100, 352, 520, 22, StringAlignment.Near);

            // 两张小卡
            int halfW = (WB_W - NAV_W - GAP * 2 - 18) / 2;
            var c1 = new Rectangle(S(NAV_W + GAP), S(404), S(halfW), S(140));
            var c2 = new Rectangle(S(NAV_W + GAP + halfW + 18), S(404), S(halfW), S(140));
            DrawCard(g, c1); DrawCard(g, c2);

            Txt(g, "识别结果去向", fBody, Color.FromArgb(44, 50, 68), P(c1.X) + 24, 418, 200, 24, StringAlignment.Near);
            var segIn = new Rectangle(c1.X + S(24), c1.Y + S(56), S(126), S(40));
            var segCl = new Rectangle(c1.X + S(158), c1.Y + S(56), S(126), S(40));
            bool isInput = app.Cfg.OutputMode == "input";
            FillRound(g, segIn, S(10), isInput ? Color.FromArgb(77, 107, 254) : Color.FromArgb(243, 246, 252));
            FillRound(g, segCl, S(10), !isInput ? Color.FromArgb(77, 107, 254) : Color.FromArgb(243, 246, 252));
            DrawCentered(g, "直接上屏", fSmall, isInput ? Color.White : Color.FromArgb(104, 113, 134), segIn);
            DrawCentered(g, "只复制", fSmall, !isInput ? Color.White : Color.FromArgb(104, 113, 134), segCl);
            Txt(g, isInput ? "说完直接打进输入框" : "说完只放到剪贴板", fTiny, Color.FromArgb(152, 160, 178),
                P(c1.X) + 24, 504, 300, 20, StringAlignment.Near);

            Txt(g, "今日识别", fBody, Color.FromArgb(44, 50, 68), P(c2.X) + 24, 418, 200, 24, StringAlignment.Near);
            Txt(g, today + " 次", fNum, Color.FromArgb(77, 107, 254), P(c2.X) + 24, 448, 200, 48, StringAlignment.Near);
            Txt(g, "记录在 识别历史 里，点一下就能复制", fTiny, Color.FromArgb(152, 160, 178),
                P(c2.X) + 24, 506, 340, 20, StringAlignment.Near);

            Txt(g, "小提示：关掉这个窗口不会退出程序，语音输入还在托盘里跑着。",
                fTiny, Color.FromArgb(165, 173, 190), NAV_W + GAP, 574, 620, 22, StringAlignment.Near);
            string mode = app.Cfg.OutputMode == "input" ? "直接上屏" : "只复制到剪贴板";
            Txt(g, "引擎 讯飞语音听写 V2.0 · 输出 " + mode + " · 热词 " + app.Cfg.Hotwords.Count + " 个 · 快捷键 " + app.HotkeyText,
                fTiny, Color.FromArgb(178, 186, 202), NAV_W + GAP, 604, 700, 22, StringAlignment.Near);
        }

        void DrawHeader(Graphics g, string title, string sub)
        {
            Txt(g, title, fH1, Color.FromArgb(24, 28, 44), NAV_W + GAP, 96, 520, 40, StringAlignment.Near);
            Txt(g, sub, fSmall, Color.FromArgb(126, 136, 158), NAV_W + GAP, 140, 620, 24, StringAlignment.Near);
        }

        void DrawCentered(Graphics g, string s, Font f, Color c, Rectangle r)
        {
            var sf = new StringFormat();
            sf.Alignment = StringAlignment.Center;
            sf.LineAlignment = StringAlignment.Center;
            sf.FormatFlags = StringFormatFlags.NoWrap;
            using (var b = new SolidBrush(c))
                g.DrawString(s, f, b, new RectangleF(r.X, r.Y, r.Width, r.Height), sf);
            sf.Dispose();
        }

        void DrawKeyCaps(Graphics g, Rectangle pill, string text)
        {
            var parts = (text ?? "").Split(new char[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            int n = parts.Length;
            if (n == 0) { DrawCentered(g, "未设置", fSmall, Color.FromArgb(120, 130, 152), pill); return; }
            int capH = S(28);
            int gap = S(6);
            int padX = S(12);
            var font = fTiny;
            int total = 0;
            var widths = new int[n];
            for (int i = 0; i < n; i++)
            {
                var sz = g.MeasureString(parts[i], font);
                widths[i] = Math.Max(S(26), (int)sz.Width + padX * 2);
                total += widths[i] + (i > 0 ? gap : 0);
            }
            int x = pill.X + (pill.Width - total) / 2;
            for (int i = 0; i < n; i++)
            {
                var cap = new Rectangle(x, pill.Y + (pill.Height - capH) / 2, widths[i], capH);
                FillRound(g, cap, S(7), Color.White);
                StrokeRound(g, cap, S(7), Color.FromArgb(214, 223, 245), Math.Max(1f, dpi));
                DrawCentered(g, parts[i], font, Color.FromArgb(60, 74, 110), cap);
                x += widths[i] + gap;
            }
        }

        // ---------------------------------------------------------------- 页 1 历史

        void DrawPageHistory(Graphics g)
        {
            DrawHeader(g, "识别历史", "最近 60 条识别结果，点一行就复制到剪贴板");

            var card = new Rectangle(S(NAV_W + GAP), S(176), S(WB_W - NAV_W - GAP * 2), S(424));
            DrawCard(g, card);

            if (history.Count == 0)
            {
                Txt(g, "还没有记录。按住快捷键说一句话试试。", fBody, Color.FromArgb(150, 158, 176),
                    P(card.X) + 28, 340, 560, 30, StringAlignment.Near);
            }

            int rowH = 58;
            int visible = 6;
            int maxOffset = Math.Max(0, history.Count - visible);
            if (listOffset > maxOffset) listOffset = maxOffset;
            for (int i = 0; i < visible; i++)
            {
                int idx = i + listOffset;
                if (idx >= history.Count) break;
                var it = history[idx];
                var row = new Rectangle(card.X, card.Y + S(12) + i * S(rowH), card.Width, S(rowH));
                if (hover == H_COPY_BASE + i) FillRound(g, new Rectangle(row.X + S(12), row.Y, row.Width - S(24), S(rowH - 4)), S(10), Color.FromArgb(246, 249, 255));
                Txt(g, it.Time.ToString("MM-dd HH:mm"), fTiny, Color.FromArgb(150, 158, 176),
                    P(row.X) + 28, P(row.Y) + 6, 110, 20, StringAlignment.Near);
                Txt(g, it.Text, fBody, Color.FromArgb(38, 44, 60),
                    P(row.X) + 28, P(row.Y) + 24, P(card.Width) - 140, 28, StringAlignment.Near);
                if (hover == H_COPY_BASE + i)
                {
                    var cb = new Rectangle(row.Right - S(96), row.Y + S(14), S(72), S(30));
                    FillRound(g, cb, S(8), Color.FromArgb(240, 244, 255));
                    DrawCentered(g, "复制", fTiny, Color.FromArgb(77, 107, 254), cb);
                }
                else
                {
                    using (var pen = new Pen(Color.FromArgb(240, 243, 249), Math.Max(1f, dpi)))
                        g.DrawLine(pen, row.X + S(24), row.Bottom - S(2), row.Right - S(24), row.Bottom - S(2));
                }
            }

            if (history.Count > visible)
            {
                Txt(g, "滚轮翻页 · " + (listOffset + 1) + "-" + Math.Min(history.Count, listOffset + visible) + " / " + history.Count,
                    fTiny, Color.FromArgb(160, 168, 184), NAV_W + GAP + 4, 606, 320, 18, StringAlignment.Near);
            }

            var clear = new Rectangle(S(NAV_W + GAP), S(620), S(96), S(34));
            FillRound(g, clear, S(10), hover == H_CLEAR_HIS ? Color.FromArgb(255, 236, 238) : Color.FromArgb(246, 243, 244));
            DrawCentered(g, "清空", fTiny, Color.FromArgb(226, 88, 98), clear);
        }

        // ---------------------------------------------------------------- 页 2 热词

        void DrawPageHotwords(Graphics g)
        {
            DrawHeader(g, "热词", "把常说的词加进来，识别会明显更准");

            var box = new Rectangle(S(NAV_W + GAP), S(176), S(WB_W - NAV_W - GAP * 2), S(300));
            DrawCard(g, box);
            Txt(g, "每行一个词，或用空格分隔；改完点保存立刻生效",
                fTiny, Color.FromArgb(140, 149, 168), P(box.X) + 22, 188, 520, 22, StringAlignment.Near);
            StrokeRound(g, new Rectangle(box.X + S(20), box.Y + S(52), box.Width - S(40), S(222)), S(12), Color.FromArgb(228, 234, 245), Math.Max(1f, dpi));

            var save = new Rectangle(S(NAV_W + GAP), S(492), S(112), S(42));
            FillRound(g, save, S(12), hover == H_SAVE_HOT ? Color.FromArgb(58, 88, 240) : Color.FromArgb(77, 107, 254));
            DrawCentered(g, "保存热词", fSmall, Color.White, save);

            var reset = new Rectangle(S(NAV_W + GAP + 124), S(492), S(112), S(42));
            FillRound(g, reset, S(12), Color.FromArgb(243, 246, 252));
            DrawCentered(g, "恢复默认", fSmall, Color.FromArgb(96, 105, 126), reset);

            Txt(g, "常用词点一下就加进去：", fTiny, Color.FromArgb(140, 149, 168), NAV_W + GAP, 552, 260, 20, StringAlignment.Near);
            int x = NAV_W + GAP, y = 588;
            for (int i = 0; i < ChipWords.Length; i++)
            {
                var font = fTiny;
                int w = (int)(g.MeasureString(ChipWords[i], font).Width / dpi) + 22;
                if (x + w > WB_W - GAP) { x = NAV_W + GAP; y += 40; }
                var chip = new Rectangle(S(x), S(y), S(w), S(28));
                bool hot = hover == H_CHIP_BASE + i;
                FillRound(g, chip, S(14), hot ? Color.FromArgb(232, 238, 255) : Color.FromArgb(246, 248, 252));
                DrawCentered(g, ChipWords[i], font, hot ? Color.FromArgb(77, 107, 254) : Color.FromArgb(96, 105, 126), chip);
                x += w + S(8);
                if (y > 636) break;
            }
        }

        // ---------------------------------------------------------------- 页 3 设置

        void DrawPageSettings(Graphics g)
        {
            DrawHeader(g, "设置", "快捷键、开机自启和配置都在这里");

            int w = WB_W - NAV_W - GAP * 2;

            // 行 1：说话快捷键
            int y = 176;
            var r1 = new Rectangle(S(NAV_W + GAP), S(y), S(w), S(76));
            DrawCard(g, r1);
            Txt(g, "说话快捷键", fBody, Color.FromArgb(40, 46, 62), NAV_W + GAP + 24, y + 14, 200, 24, StringAlignment.Near);
            Txt(g, "按住它说话，松开结束；也可以换成 F8、Ctrl+Shift+V 等", fTiny,
                Color.FromArgb(146, 155, 174), NAV_W + GAP + 24, y + 42, 460, 20, StringAlignment.Near);
            var hkBtn = new Rectangle(r1.Right - S(196), r1.Y + S(18), S(172), S(40));
            FillRound(g, hkBtn, S(10), recordingHotkey ? Color.FromArgb(236, 242, 255) : Color.FromArgb(248, 250, 253));
            StrokeRound(g, hkBtn, S(10), recordingHotkey ? Color.FromArgb(77, 107, 254) : Color.FromArgb(224, 231, 244), Math.Max(1f, dpi));
            string hkTxt = recordingHotkey ? "按下新组合…（Esc 取消）" : app.HotkeyText;
            DrawCentered(g, hkTxt, fSmall, recordingHotkey ? Color.FromArgb(77, 107, 254) : Color.FromArgb(62, 72, 96), hkBtn);

            // 行 2：开机自启
            y = 264;
            var r2 = new Rectangle(S(NAV_W + GAP), S(y), S(w), S(76));
            DrawCard(g, r2);
            Txt(g, "开机自动启动", fBody, Color.FromArgb(40, 46, 62), NAV_W + GAP + 24, y + 14, 300, 24, StringAlignment.Near);
            Txt(g, "开机后自动驻留托盘，直接按快捷键就能说话", fTiny,
                Color.FromArgb(146, 155, 174), NAV_W + GAP + 24, y + 42, 460, 20, StringAlignment.Near);
            DrawToggle(g, new Rectangle(r2.Right - S(88), r2.Y + S(23), S(56), S(30)), app.AutoStartOn);

            // 行 3：输出去向
            y = 352;
            var r3 = new Rectangle(S(NAV_W + GAP), S(y), S(w), S(76));
            DrawCard(g, r3);
            Txt(g, "识别结果去向", fBody, Color.FromArgb(40, 46, 62), NAV_W + GAP + 24, y + 14, 300, 24, StringAlignment.Near);
            Txt(g, "直接上屏 = 打完字就出现在输入框；只复制 = 放到剪贴板自己粘贴", fTiny,
                Color.FromArgb(146, 155, 174), NAV_W + GAP + 24, y + 42, 500, 20, StringAlignment.Near);
            bool isInput = app.Cfg.OutputMode == "input";
            var segIn = new Rectangle(r3.Right - S(268), r3.Y + S(18), S(124), S(40));
            var segCl = new Rectangle(r3.Right - S(136), r3.Y + S(18), S(124), S(40));
            FillRound(g, segIn, S(10), isInput ? Color.FromArgb(77, 107, 254) : Color.FromArgb(243, 246, 252));
            FillRound(g, segCl, S(10), !isInput ? Color.FromArgb(77, 107, 254) : Color.FromArgb(243, 246, 252));
            DrawCentered(g, "直接上屏", fSmall, isInput ? Color.White : Color.FromArgb(104, 113, 134), segIn);
            DrawCentered(g, "只复制", fSmall, !isInput ? Color.White : Color.FromArgb(104, 113, 134), segCl);

            // 行 4：工具
            y = 440;
            var r4 = new Rectangle(S(NAV_W + GAP), S(y), S(w), S(76));
            DrawCard(g, r4);
            Txt(g, "打开配置文件夹", fSmall, Color.FromArgb(77, 107, 254), NAV_W + GAP + 24, y + 26, 160, 24, StringAlignment.Near);
            Txt(g, "查看运行日志", fSmall, Color.FromArgb(77, 107, 254), NAV_W + GAP + 188, y + 26, 140, 24, StringAlignment.Near);
            Txt(g, "使用说明", fSmall, Color.FromArgb(77, 107, 254), NAV_W + GAP + 332, y + 26, 140, 24, StringAlignment.Near);
            var quit = new Rectangle(r4.Right - S(140), r4.Y + S(20), S(116), S(36));
            FillRound(g, quit, S(10), hover == H_QUIT ? Color.FromArgb(255, 236, 238) : Color.FromArgb(248, 249, 252));
            DrawCentered(g, "退出程序", fTiny, Color.FromArgb(214, 92, 102), quit);

            // 行 5：关于
            y = 528;
            var r5 = new Rectangle(S(NAV_W + GAP), S(y), S(w), S(96));
            DrawCard(g, r5);
            Txt(g, "关于", fBody, Color.FromArgb(40, 46, 62), NAV_W + GAP + 24, y + 12, 200, 24, StringAlignment.Near);
            Txt(g, "狼语输入法 · 引擎：讯飞 语音听写大模型（中英）V2.0 · 约 0.0014 元/次", fTiny,
                Color.FromArgb(146, 155, 174), NAV_W + GAP + 24, y + 38, 700, 20, StringAlignment.Near);
            Txt(g, "录音只在本机，音频直接发往讯飞做转写，不经过任何第三方服务器。", fTiny,
                Color.FromArgb(146, 155, 174), NAV_W + GAP + 24, y + 62, 700, 20, StringAlignment.Near);
        }

        // ---------------------------------------------------------------- 交互

        Rectangle RectMin() { return new Rectangle(S(WB_W - 92), S(16), S(30), S(30)); }
        Rectangle RectClose() { return new Rectangle(S(WB_W - 54), S(16), S(30), S(30)); }
        Rectangle RectNav(int i) { return new Rectangle(S(14), S(NAV_TOP + i * NAV_STEP), S(NAV_W - 28), S(NAV_H)); }

        int HitTest(Point p)
        {
            if (RectMin().Contains(p)) return H_MIN;
            if (RectClose().Contains(p)) return H_CLOSE;
            for (int i = 0; i < 4; i++) if (RectNav(i).Contains(p)) return H_NAV0 + i;

            if (page == 0)
            {
                var cardA = new Rectangle(S(NAV_W + GAP), S(176), S(WB_W - NAV_W - GAP * 2), S(206));
                var btn = new Rectangle(cardA.X + S(100), cardA.Y + S(124), S(160), S(44));
                if (btn.Contains(p)) return H_SPEAK;
                int halfW = (WB_W - NAV_W - GAP * 2 - 18) / 2;
                var c1 = new Rectangle(S(NAV_W + GAP), S(404), S(halfW), S(140));
                var segIn = new Rectangle(c1.X + S(24), c1.Y + S(56), S(126), S(40));
                var segCl = new Rectangle(c1.X + S(158), c1.Y + S(56), S(126), S(40));
                if (segIn.Contains(p)) return H_MODE_INPUT;
                if (segCl.Contains(p)) return H_MODE_CLIP;
            }
            else if (page == 1)
            {
                var card = new Rectangle(S(NAV_W + GAP), S(176), S(WB_W - NAV_W - GAP * 2), S(424));
                for (int i = 0; i < 6; i++)
                {
                    var row = new Rectangle(card.X, card.Y + S(12) + i * S(58), card.Width, S(58));
                    if (row.Contains(p) && i + listOffset < history.Count) return H_COPY_BASE + i;
                }
                var clear = new Rectangle(S(NAV_W + GAP), S(620), S(96), S(34));
                if (clear.Contains(p)) return H_CLEAR_HIS;
            }
            else if (page == 2)
            {
                var save = new Rectangle(S(NAV_W + GAP), S(492), S(112), S(42));
                var reset = new Rectangle(S(NAV_W + GAP + 124), S(492), S(112), S(42));
                if (save.Contains(p)) return H_SAVE_HOT;
                if (reset.Contains(p)) return H_RESET_HOT;
                var chips = ChipRects();
                for (int i = 0; i < chips.Count; i++) if (chips[i].Contains(p)) return H_CHIP_BASE + i;
            }
            else
            {
                var r1 = new Rectangle(S(NAV_W + GAP), S(176), S(WB_W - NAV_W - GAP * 2), S(76));
                var hkBtn = new Rectangle(r1.Right - S(196), r1.Y + S(18), S(172), S(40));
                if (hkBtn.Contains(p)) return H_HKCHANGE;
                var r2 = new Rectangle(S(NAV_W + GAP), S(264), S(WB_W - NAV_W - GAP * 2), S(76));
                var tg = new Rectangle(r2.Right - S(88), r2.Y + S(23), S(56), S(30));
                if (tg.Contains(p)) return H_AUTOSTART;
                var r3 = new Rectangle(S(NAV_W + GAP), S(352), S(WB_W - NAV_W - GAP * 2), S(76));
                var segIn = new Rectangle(r3.Right - S(268), r3.Y + S(18), S(124), S(40));
                var segCl = new Rectangle(r3.Right - S(136), r3.Y + S(18), S(124), S(40));
                if (segIn.Contains(p)) return H_MODE_INPUT;
                if (segCl.Contains(p)) return H_MODE_CLIP;
                var r4 = new Rectangle(S(NAV_W + GAP), S(440), S(WB_W - NAV_W - GAP * 2), S(76));
                var openDir = new Rectangle(r4.X + S(16), r4.Y + S(18), S(160), S(40));
                var openLog = new Rectangle(r4.X + S(180), r4.Y + S(18), S(148), S(40));
                var openDoc = new Rectangle(r4.X + S(324), r4.Y + S(18), S(120), S(40));
                if (openDoc.Contains(p)) return H_README;
                var quit = new Rectangle(r4.Right - S(140), r4.Y + S(20), S(116), S(36));
                if (openDir.Contains(p)) return H_OPEN_DIR;
                if (openLog.Contains(p)) return H_OPEN_LOG;
                if (quit.Contains(p)) return H_QUIT;
            }
            return H_NONE;
        }

        List<Rectangle> ChipRects()
        {
            var list = new List<Rectangle>();
            using (var g = CreateGraphics())
            {
                int x = NAV_W + GAP, y = 588;
                for (int i = 0; i < ChipWords.Length; i++)
                {
                    int w = (int)(g.MeasureString(ChipWords[i], fTiny).Width / dpi) + 22;
                    if (x + w > WB_W - GAP) { x = NAV_W + GAP; y += 40; }
                    list.Add(new Rectangle(S(x), S(y), S(w), S(28)));
                    x += w + S(8);
                }
            }
            return list;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = HitTest(e.Location);
            if (hover != h)
            {
                bool wasChipRow = (hover >= H_COPY_BASE && hover < H_CHIP_BASE) || (hover >= H_CHIP_BASE);
                hover = h;
                if (wasChipRow || h >= H_COPY_BASE) Invalidate();
                else Invalidate();
            }
            Cursor = h == H_NONE ? Cursors.Default : Cursors.Hand;
            if (e.Y < S(TITLE_H) && h == H_NONE) Cursor = Cursors.SizeAll;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != H_NONE) { hover = H_NONE; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (e.Y < S(TITLE_H) && HitTest(e.Location) == H_NONE)
            {
                ReleaseCapture();
                SendMessage(Handle, 0xA1, (IntPtr)0x2, IntPtr.Zero);
                return;
            }
            int h = HitTest(e.Location);
            if (h == H_SPEAK) { pressSpeak = true; app.StartRecordFromWorkbench(); Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (pressSpeak)
            {
                pressSpeak = false;
                app.StopRecord();
                Invalidate();
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            if (pressSpeak) return;
            int h = HitTest(e.Location);
            if (h == H_NONE) return;

            if (h == H_MIN) { WindowState = FormWindowState.Minimized; return; }
            if (h == H_CLOSE) { Hide(); app.NotifyWorkbenchHidden(); return; }
            if (h >= H_NAV0 && h <= H_NAV3)
            {
                page = h - H_NAV0;
                hotBox.Visible = page == 2;
                if (page == 2) { hotBox.Text = string.Join("  ", app.Cfg.Hotwords.ToArray()); hotBox.Focus(); hotBox.SelectionStart = hotBox.TextLength; hotBox.SelectionLength = 0; }
                Invalidate();
                return;
            }
            if (h == H_MODE_INPUT || h == H_MODE_CLIP)
            {
                app.SetOutputMode(h == H_MODE_INPUT ? "input" : "clipboard");
                Invalidate();
                return;
            }
            if (h == H_SAVE_HOT) { SaveHotwords(); return; }
            if (h == H_RESET_HOT) { hotBox.Text = string.Join(" ", Config.DefaultHotwords()); ShowToast("已恢复默认，记得点保存"); return; }
            if (h == H_CLEAR_HIS) { History.Clear(); listOffset = 0; ShowToast("历史已清空"); return; }
            if (h == H_HKCHANGE)
            {
                recordingHotkey = true;
                hotkeyDraft = "";
                Focus();
                Invalidate();
                return;
            }
            if (h == H_AUTOSTART) { app.ToggleAutoStart(); Invalidate(); return; }
            if (h == H_OPEN_DIR) { app.OpenConfigFolder(); return; }
            if (h == H_OPEN_LOG) { app.OpenLog(); return; }
            if (h == H_README) { app.OpenReadme(); return; }
            if (h == H_QUIT) { app.QuitApp(); return; }
            if (h >= H_CHIP_BASE)
            {
                int idx = h - H_CHIP_BASE;
                if (idx >= 0 && idx < ChipWords.Length)
                {
                    var cur = hotBox.Text;
                    if (cur.IndexOf(ChipWords[idx]) < 0)
                    {
                        hotBox.Text = cur.Length == 0 ? ChipWords[idx] : cur.Trim() + "  " + ChipWords[idx];
                    }
                    Invalidate();
                }
                return;
            }
            if (h >= H_COPY_BASE && h < H_CHIP_BASE)
            {
                int idx = (h - H_COPY_BASE) + listOffset;
                if (idx < history.Count)
                {
                    Output.ToClipboard(history[idx].Text);
                    ShowToast("已复制到剪贴板");
                }
                return;
            }
        }

        void SaveHotwords()
        {
            var words = hotBox.Text.Split(new char[] { ' ', ',', '，', ';', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            app.Cfg.Hotwords.Clear();
            foreach (var w in words) app.Cfg.Hotwords.Add(w);
            app.Cfg.Save();
            app.NotifyHotwordsChanged();
            ShowToast("热词已保存（" + app.Cfg.Hotwords.Count + " 个）");
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (page == 1)
            {
                listOffset -= e.Delta > 0 ? 1 : -1;
                int maxOffset = Math.Max(0, history.Count - 6);
                if (listOffset < 0) listOffset = 0;
                if (listOffset > maxOffset) listOffset = maxOffset;
                Invalidate();
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (recordingHotkey)
            {
                var k = keyData & Keys.KeyCode;
                if (k == Keys.Escape) { recordingHotkey = false; hotkeyDraft = ""; Invalidate(); return true; }
                if (k == Keys.LControlKey || k == Keys.RControlKey || k == Keys.LMenu || k == Keys.RMenu ||
                    k == Keys.LShiftKey || k == Keys.RShiftKey || k == Keys.LWin || k == Keys.RWin ||
                    k == Keys.Control || k == Keys.Alt || k == Keys.Shift)
                    return true;
                var sb = new StringBuilder();
                if ((keyData & Keys.Control) == Keys.Control) sb.Append("Ctrl+");
                if ((keyData & Keys.Alt) == Keys.Alt) sb.Append("Alt+");
                if ((keyData & Keys.Shift) == Keys.Shift) sb.Append("Shift+");
                string name = k.ToString();
                if (k >= Keys.D0 && k <= Keys.D9) name = ((char)('0' + (k - Keys.D0))).ToString();
                else if (k >= Keys.NumPad0 && k <= Keys.NumPad9) name = ((char)('0' + (k - Keys.NumPad0))).ToString();
                else if (name.Length > 1 && name.StartsWith("Oem")) return true;
                sb.Append(name);
                string spec = sb.ToString();
                if (spec.EndsWith("+")) return true;
                if (app.ApplyHotkeySpec(spec))
                {
                    ShowToast("快捷键已改为 " + spec);
                }
                else ShowToast("这个组合被系统占用了，换一个");
                recordingHotkey = false;
                hotkeyDraft = "";
                Invalidate();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (recordingHotkey && hotkeyDraft == "")
                hotkeyDraft = e.KeyCode.ToString();
        }
    }

    class MessageWindow : NativeWindow
    {
        public const int WM_SHOWBENCH = 0x8000 + 7;
        public const int WM_QUITAPP = 0x8000 + 8;
        public event Action<int> ShowBench;

        public MessageWindow()
        {
            var cp = new CreateParams();
            cp.Caption = "狼语输入法消息窗口";
            CreateHandle(cp);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_SHOWBENCH)
            {
                var h = ShowBench;
                if (h != null) { try { h((int)m.WParam); } catch { } }
            }
            else if (m.Msg == WM_QUITAPP)
            {
                // 由第二个实例的 --quit 触发，真正结束已运行的这一份
                try { Paths.Log("收到退出请求，正在退出"); } catch { }
                try { Application.Exit(); } catch { }
            }
            base.WndProc(ref m);
        }
    }

    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string win);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        [STAThread]
        static void Main(string[] args)
        {
            bool dpiOk = false;
            try { dpiOk = SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { dpiOk = false; }
            if (!dpiOk) { try { dpiOk = SetProcessDPIAware(); } catch { } }
            try { Paths.Ensure(); } catch { }
            // 发行版不暴露调试入口：--file/--hudshot/--test/--type/--mic 仅在 LANGYU_DEBUG=1 时接受
            bool dbgOn = Environment.GetEnvironmentVariable("LANGYU_DEBUG") == "1";
            if (!dbgOn && args.Length >= 1 && args[0].StartsWith("--")
                && args[0] != "--workbench" && args[0] != "--page" && args[0] != "--quit")
            {
                args = new string[0];
            }
            // dpi.txt 只在调试模式且带参数时写，正常启动不落任何文件
            bool diag = dbgOn && (args.Length >= 1 && args[0].StartsWith("--"));
            if (diag)
            {
                try
                {
                    System.IO.File.WriteAllText(System.IO.Path.Combine(Paths.Dir, "dpi.txt"),
                        (dpiOk ? "aware=1" : "aware=0") + " time=" + DateTime.Now.ToString("HH:mm:ss"), Encoding.UTF8);
                }
                catch { }
            }
            if (args.Length >= 2 && args[0] == "--file")
            {
                Console.WriteLine(FileTest.Run(args[1]));
                return;
            }
            if (args.Length >= 2 && args[0] == "--hudshot")
            {
                Console.WriteLine(HudShot.Run(args[1]));
                return;
            }
            if (args.Length >= 1 && args[0] == "--test")
            {
                Console.WriteLine(FileTest.Run(""));
                return;
            }
            if (args.Length >= 2 && args[0] == "--type")
            {
                IntPtr fg = Output.GetForegroundWindow();
                bool ok = Output.TypeTextChunked(args[1], IntPtr.Zero);
                Console.WriteLine("前台窗口=" + fg + " 发送=" + (ok ? "ok" : "fail"));
                return;
            }
            if (args.Length >= 1 && args[0] == "--mic")
            {
                int sec = args.Length >= 2 ? int.Parse(args[1]) : 3;
                Console.WriteLine(MicTest.Run(sec));
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // ---- 全局异常兜底 ----
            // 常驻托盘程序不该因为一个漏网异常就消失，也不该弹任何错误框。
            // UI 线程：捕获后记一行日志，继续跑。
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object sender, System.Threading.ThreadExceptionEventArgs e)
            {
                try { Paths.Log("未处理异常(UI)：已忽略并继续 - " + e.Exception.Message); } catch { }
            };
            // 其他线程：.NET Framework 默认直接终止进程，这里至少把堆栈留在日志里
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
            {
                try
                {
                    Exception ex = e.ExceptionObject as Exception;
                    Paths.Log("未处理异常(后台)：" + (ex == null ? "非 Exception 对象" : ex.ToString())
                            + " 即将退出=" + e.IsTerminating);
                }
                catch { }
            };

            bool created;
            var mtx = new Mutex(true, "LangYu_SingleInstance", out created);
            if (!created)
            {
                IntPtr target = IntPtr.Zero;
                try { target = FindWindow(null, "狼语输入法消息窗口"); } catch { }
                if (target != IntPtr.Zero && Array.IndexOf(args, "--quit") >= 0)
                {
                    PostMessage(target, MessageWindow.WM_QUITAPP, IntPtr.Zero, IntPtr.Zero);
                    return;
                }
                int wantPage = -1;
                for (int i = 0; i < args.Length - 1; i++)
                {
                    if (args[i] == "--page") int.TryParse(args[i + 1], out wantPage);
                }
                if (target != IntPtr.Zero) PostMessage(target, MessageWindow.WM_SHOWBENCH, (IntPtr)wantPage, IntPtr.Zero);
                return;
            }
            Application.Run(new TrayApp());
        }
    }

    static class HudShot
    {
        public static string Run(string dir)
        {
            var hud = new HudForm();
            var shots = new Bitmap[] {
                hud.Snapshot(1, 7, 1100, ""),
                hud.Snapshot(2, 1, 0, ""),
                hud.Snapshot(3, 0, 0, "把这份方案发我确认一下"),
                hud.Snapshot(4, 0, 0, "没听清，再来一次")
            };
            int w = shots[0].Width, h = shots[0].Height, pad = (int)(48 * (h / 100.0)) ;
            int gap = (int)(26 * (h / 100.0));
            var canvas = new Bitmap(w + pad * 2, h * shots.Length + gap * (shots.Length - 1) + pad * 2);
            using (var g = Graphics.FromImage(canvas))
            {
                g.Clear(Color.FromArgb(58, 65, 82));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                for (int i = 0; i < shots.Length; i++)
                    g.DrawImage(shots[i], pad, pad + i * (h + gap));
            }
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string outPath = Path.Combine(dir, "hud_preview.png");
            canvas.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
            foreach (var s in shots) s.Dispose();
            canvas.Dispose();
            return "已生成 " + outPath;
        }
    }

    static class MicTest
    {
        public static string Run(int sec)
        {
            var cfg = Config.Load();
            var sb = new StringBuilder();
            var mic = new Mic();
            if (!mic.Start()) return "麦克风打开失败（waveInOpen 失败或无设备）";
            Thread.Sleep(sec * 1000);
            var pcm = mic.Snapshot(0);
            mic.Dispose();
            sb.AppendLine("录制 " + pcm.Length + " 字节 = " + (pcm.Length / 32000.0).ToString("F2") + " 秒");
            sb.AppendLine("回调 " + mic.CallbackCount + " 次, AddBuffer 失败 " + mic.AddFailCount + " 次, 最后错误 " + mic.LastAddError);
            var wav = Path.Combine(Paths.Dir, "rec_test.wav");
            WriteWav(wav, pcm);
            sb.AppendLine("已保存 " + wav);
            var asr = new AsrClient(cfg);
            try
            {
                asr.Connect();
                int off = 0; bool first = true;
                while (off < pcm.Length)
                {
                    int n = Math.Min(1024, pcm.Length - off);
                    var chunk = new byte[n];
                    Array.Copy(pcm, off, chunk, 0, n);
                    if (first) { asr.SendFirst(chunk); first = false; } else asr.SendNext(chunk);
                    off += n;
                    Thread.Sleep(30);
                }
                if (first) asr.SendFirst(new byte[1024]);
                asr.SendLast();
                string text = asr.WaitResult(15000);
                sb.AppendLine("识别: " + (string.IsNullOrEmpty(text) ? "(空)" : text));
                if (!string.IsNullOrEmpty(asr.Error)) sb.AppendLine("err: " + asr.Error);
            }
            catch (Exception ex) { sb.AppendLine("异常: " + ex.Message); }
            finally { asr.Dispose(); }
            return sb.ToString();
        }

        static void WriteWav(string path, byte[] pcm)
        {
            using (var fs = new FileStream(path, FileMode.Create))
            using (var bw = new BinaryWriter(fs))
            {
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(36 + pcm.Length);
                bw.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                bw.Write(16); bw.Write((short)1); bw.Write((short)1);
                bw.Write(16000); bw.Write(32000); bw.Write((short)2); bw.Write((short)16);
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write(pcm.Length);
                bw.Write(pcm);
            }
        }
    }

    static class FileTest
    {
        public static string Run(string wavPath)
        {
            var cfg = Config.Load();
            var sw = Stopwatch.StartNew();
            var log = new StringBuilder();
            byte[] pcm;
            if (string.IsNullOrEmpty(wavPath))
            {
                log.AppendLine("用法: 狼语输入法.exe --file <16k mono 16bit wav>");
                return log.ToString();
            }
            var bytes = File.ReadAllBytes(wavPath);
            int start = 44;
            for (int i = 12; i < bytes.Length - 8; i++)
            {
                if (bytes[i] == 0x64 && bytes[i + 1] == 0x61 && bytes[i + 2] == 0x74 && bytes[i + 3] == 0x61) { start = i + 8; break; }
            }
            pcm = new byte[bytes.Length - start];
            Array.Copy(bytes, start, pcm, 0, pcm.Length);
            log.AppendLine("音频 " + (pcm.Length / 32000.0).ToString("F2") + " 秒, " + pcm.Length + " 字节");

            var asr = new AsrClient(cfg);
            asr.EnableHotwords = true;
            try
            {
                asr.Connect();
                log.AppendLine("握手 " + sw.ElapsedMilliseconds + " ms");
                int off = 0; bool first = true;
                while (off < pcm.Length)
                {
                    int n = Math.Min(1024, pcm.Length - off);
                    var chunk = new byte[n];
                    Array.Copy(pcm, off, chunk, 0, n);
                    if (first) { asr.SendFirst(chunk); first = false; } else asr.SendNext(chunk);
                    off += n;
                    Thread.Sleep(40);
                }
                asr.SendLast();
                string text = asr.WaitResult(15000);
                log.AppendLine("耗时 " + sw.ElapsedMilliseconds + " ms");
                log.AppendLine("code=" + asr.Code + " err=" + asr.Error);
                log.AppendLine("结果: " + (text ?? "(空)"));
                log.AppendLine("原始消息 " + AsrClient.DebugRaw.Count + " 条:");
                foreach (var raw in AsrClient.DebugRaw) log.AppendLine("  " + raw);
                return log.ToString();
            }
            catch (Exception ex)
            {
                log.AppendLine("异常: " + ex.Message);
                return log.ToString();
            }
            finally { asr.Dispose(); }
        }
    }
}
