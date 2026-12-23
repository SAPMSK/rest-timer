// RestTimer — портативный таймер отдыха.
// Один exe, .NET Framework 4.x (уже есть в Windows 10/11), без установки и зависимостей.
// Сборка: build.cmd (csc.exe из состава Windows). Синтаксис — C# 5 (совместим со старым csc).
//
// Идея: выбрал 30/45/60 минут -> окно прячется в трей -> по истечении времени
// остальные окна сворачиваются, экран затемняется (часы + зелёная кнопка),
// процессор больше ничего не делает.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RestTimer
{
    // ------------------------------------------------------------------ Win32
    static class Native
    {
        public delegate bool EnumProc(IntPtr h, IntPtr l);

        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowLong(IntPtr h, int idx);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] public static extern IntPtr SetParent(IntPtr child, IntPtr parent);
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr h, int msg, IntPtr w, IntPtr l, int flags, int timeout, out IntPtr result);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int val, int size);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

        public const int SW_RESTORE = 9;
        public const int SW_MINIMIZE = 6;
        public const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_BOTTOM = new IntPtr(-2);
    }

    // --------------------------------------------------------------- настройки
    class Settings
    {
        public bool Light;              // тема: false — тёмная, true — светлая
        public int Mode;                // 0 — обычное окно, 1 — поверх всех окон, 2 — на рабочем столе
        public bool Sound = true;       // звуковое уведомление
        public bool MinimizeOthers = true; // сворачивать окна других программ по окончании таймера
        public bool MonitorOff;         // реально гасить монитор (мышь его разбудит)
        public bool AutoStart;          // автозапуск с Windows

        string path;

        public static Settings Load()
        {
            Settings s = new Settings();
            // По умолчанию настройки лежат в %APPDATA%\RestTimer — рядом с exe ничего не появляется,
            // поэтому программу можно держать одним файлом где угодно (рабочий стол, флешка).
            // Если рядом с exe положить RestTimer.ini — используется он (портативный режим).
            string exe = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "RestTimer.ini");
            string app = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"RestTimer\RestTimer.ini");
            s.path = app;
            if (File.Exists(exe)) s.path = exe;
            try
            {
                if (File.Exists(s.path))
                {
                    foreach (string raw in File.ReadAllLines(s.path, Encoding.UTF8))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                        int eq = line.IndexOf('=');
                        if (eq < 0) continue;
                        string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                        string v = line.Substring(eq + 1).Trim().ToLowerInvariant();
                        switch (k)
                        {
                            case "theme": s.Light = (v == "light" || v == "1"); break;
                            case "mode": s.Mode = v == "topmost" ? 1 : (v == "desktop" ? 2 : 0); break;
                            case "sound": s.Sound = Bool(v, true); break;
                            case "minimize": s.MinimizeOthers = Bool(v, true); break;
                            case "monitoroff": s.MonitorOff = Bool(v, false); break;
                            case "autostart": s.AutoStart = Bool(v, false); break;
                        }
                    }
                }
            }
            catch { }
            return s;
        }

        static bool Bool(string v, bool def)
        {
            if (v == "1" || v == "true" || v == "on" || v == "yes") return true;
            if (v == "0" || v == "false" || v == "off" || v == "no") return false;
            return def;
        }

        public void Save()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# RestTimer — настройки, можно править вручную");
                sb.AppendLine("theme=" + (Light ? "light" : "dark"));
                sb.AppendLine("mode=" + (Mode == 1 ? "topmost" : (Mode == 2 ? "desktop" : "normal")));
                sb.AppendLine("sound=" + (Sound ? "1" : "0"));
                sb.AppendLine("minimize=" + (MinimizeOthers ? "1" : "0"));
                sb.AppendLine("monitoroff=" + (MonitorOff ? "1" : "0"));
                sb.AppendLine("autostart=" + (AutoStart ? "1" : "0"));
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
                }
                catch
                {
                    // папка с exe только для чтения — уходим в %APPDATA%
                    string app = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"RestTimer\RestTimer.ini");
                    Directory.CreateDirectory(Path.GetDirectoryName(app));
                    File.WriteAllText(app, sb.ToString(), Encoding.UTF8);
                    path = app;
                }
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------- тема
    class Theme
    {
        public Color Bg, Card, Text, Muted, Accent, AccentHover, Btn, BtnHover, Border, Green, GreenHover, Danger, TrackOff, Knob;

        static Color C(int rgb) { return Color.FromArgb(unchecked((int)(0xFF000000 | (uint)rgb))); }

        public static Theme Get(bool light)
        {
            Theme t = new Theme();
            if (!light)
            {
                t.Bg = C(0x15171D); t.Card = C(0x1E222C); t.Text = C(0xEEF1F6); t.Muted = C(0x8B93A5);
                t.Accent = C(0x3B82F6); t.AccentHover = C(0x5B97FF);
                t.Btn = C(0x242834); t.BtnHover = C(0x2F3546); t.Border = C(0x343B4B);
                t.Green = C(0x2EC263); t.GreenHover = C(0x41D877); t.Danger = C(0xF0656E);
                t.TrackOff = C(0x3A4152); t.Knob = C(0xFFFFFF);
            }
            else
            {
                t.Bg = C(0xF1F3F8); t.Card = C(0xFFFFFF); t.Text = C(0x121620); t.Muted = C(0x69718A);
                t.Accent = C(0x2F6FEB); t.AccentHover = C(0x4B86F6);
                t.Btn = C(0xFFFFFF); t.BtnHover = C(0xE4ECFA); t.Border = C(0xD3DAE8);
                t.Green = C(0x1FA855); t.GreenHover = C(0x2BBF69); t.Danger = C(0xCF3A45);
                t.TrackOff = C(0xC5CFDF); t.Knob = C(0xFFFFFF);
            }
            return t;
        }
    }

    // ---------------------------------------------------------- элемент «кнопка»
    class Hot
    {
        public Rectangle R;
        public int Id;
        public string Text = "";
        public Color Fill = Color.Empty, Hover = Color.Empty, TextColor = Color.Empty, Border = Color.Empty;
        public float FontPx = 14f;
        public float Radius = 10f;
        public bool Bold = true;
        public bool Switch, On;
        public bool Seg, Selected;
        public bool Gear;
    }

    // ================================================================= Blackout
    // Чёрный полноэкранный слой: аналоговые часы + зелёная кнопка «Включить экран».
    // Пока он висит поверх всего, мышь работает (курсор, кнопка), но экран не включается.
    class BlackoutForm : Form
    {
        System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
        Rectangle clockR, digitalR, btnR, hintR;
        bool hoverBtn, allowClose;

        public event EventHandler Wake;

        public BlackoutForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = SystemInformation.VirtualScreen;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.Black;
            KeyPreview = true;
            Cursor = Cursors.Default;
            Text = "RestTimer — экран выключен";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.Opaque, true);
            t.Interval = 1000 - DateTime.Now.Millisecond;
            t.Tick += delegate
            {
                if (IsDisposed || Disposing || !IsHandleCreated) { t.Stop(); return; }
                t.Interval = 1000;
                // держим слой поверх всего (вдруг какое-то окно всплыло) и перерисовываем часы
                Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                Invalidate();
            };
        }

        public void AllowCloseNow() { allowClose = true; }

        public void TurnMonitorOff()
        {
            Native.SendMessage(Handle, 0x0112 /* WM_SYSCOMMAND */, new IntPtr(0xF170 /* SC_MONITORPOWER */), new IntPtr(2));
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); t.Start(); }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!allowClose) { e.Cancel = true; return; }
            t.Stop();
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            try { t.Dispose(); } catch { }
            base.OnFormClosed(e);
        }

        protected override void WndProc(ref Message m)
        {
            // Alt+F4 и «закрыть» из системного меню игнорируем
            if (m.Msg == 0x0112 && (unchecked((int)m.WParam.ToInt64()) & 0xFFF0) == 0xF060) return;
            base.WndProc(ref m);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutUi(); Invalidate(); }

        void LayoutUi()
        {
            Rectangle pb = Screen.PrimaryScreen.Bounds;
            int cx = pb.X + pb.Width / 2 - Left;
            int cy = pb.Y + pb.Height / 2 - Top;

            int d = (int)(Math.Min(pb.Width, pb.Height) * 0.44);
            d = Math.Max(110, Math.Min(d, 460));
            int digitalH = Math.Max(18, (int)(d * 0.15));
            int gap1 = Math.Max(8, (int)(d * 0.05));
            int gap2 = Math.Max(16, (int)(d * 0.09));
            int btnH = Math.Max(44, Math.Min(76, (int)(d * 0.28)));
            int btnW = Math.Max(190, Math.Min(360, (int)(d * 1.3)));
            int hintH = 18;
            int total = d + gap1 + digitalH + gap2 + btnH + gap2 + hintH;
            if (total > pb.Height - 12)
            {
                // маленький экран — ужимаем часы
                total = pb.Height - 12;
                d = total - gap1 - digitalH - gap2 - btnH - gap2 - hintH;
            }
            int top = Math.Max(6, cy - total / 2);
            clockR = new Rectangle(cx - d / 2, top, d, d);
            digitalR = new Rectangle(cx - 200, clockR.Bottom + gap1, 400, digitalH);
            btnR = new Rectangle(cx - btnW / 2, digitalR.Bottom + gap2, btnW, btnH);
            hintR = new Rectangle(cx - 260, btnR.Bottom + gap2, 520, hintH);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            using (SolidBrush b = new SolidBrush(Color.Black)) g.FillRectangle(b, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            DateTime now = DateTime.Now;
            DrawClock(g, clockR, now);

            // цифровое время (мелко, под часами)
            using (StringFormat sf = new StringFormat())
            using (Font f = new Font("Segoe UI", Math.Max(14f, digitalR.Height * 0.95f), FontStyle.Regular, GraphicsUnit.Pixel))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(150, 160, 178)))
            {
                sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                g.DrawString(now.ToString("HH:mm"), f, b, digitalR, sf);
            }

            // зелёная кнопка
            float rad = Math.Min(btnR.Height * 0.32f, 22f);
            using (GraphicsPath p = Round(btnR, rad))
            {
                using (SolidBrush b = new SolidBrush(hoverBtn ? Color.FromArgb(0x45, 0xDD, 0x7C) : Color.FromArgb(0x2E, 0xC2, 0x63)))
                    g.FillPath(b, p);
                using (Pen pen = new Pen(Color.FromArgb(60, 255, 255, 255), 1f)) g.DrawPath(pen, p);
            }
            using (StringFormat sf = new StringFormat())
            using (Font f = new Font("Segoe UI", Math.Max(15f, btnR.Height * 0.40f), FontStyle.Bold, GraphicsUnit.Pixel))
            using (SolidBrush b = new SolidBrush(Color.White))
            {
                sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                g.DrawString("Включить экран", f, b, btnR, sf);
            }

            // подсказка
            using (StringFormat sf = new StringFormat())
            using (Font f = new Font("Segoe UI", 13f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(80, 88, 104)))
            {
                sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                g.DrawString("Экран выключен. Мышь его не разбудит — нажмите зелёную кнопку.", f, b, hintR, sf);
            }
        }

        public static GraphicsPath Round(Rectangle r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = rad * 2f;
            if (rad <= 0.5f) { p.AddRectangle(r); return p; }
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        void DrawClock(Graphics g, Rectangle r, DateTime now)
        {
            if (r.Width < 20) return;
            float d = r.Width;
            PointF c = new PointF(r.X + d / 2f, r.Y + d / 2f);

            using (SolidBrush b = new SolidBrush(Color.FromArgb(13, 16, 22))) g.FillEllipse(b, r);
            using (Pen ring = new Pen(Color.FromArgb(42, 50, 66), Math.Max(1.5f, d * 0.014f))) g.DrawEllipse(ring, r.X + 1.5f, r.Y + 1.5f, d - 3f, d - 3f);

            g.TranslateTransform(c.X, c.Y);

            // деления: на маленьком экране только часовые
            for (int i = 0; i < 60; i++)
            {
                bool hour = i % 5 == 0;
                if (!hour && d < 170) continue;
                double ang = i * 6 * Math.PI / 180.0;
                float r1 = hour ? d * 0.40f : d * 0.425f;
                float r2 = d * 0.455f;
                float thick = hour ? Math.Max(2f, d * 0.020f) : Math.Max(1f, d * 0.008f);
                using (Pen p = new Pen(hour ? Color.FromArgb(228, 234, 244) : Color.FromArgb(72, 82, 100), thick))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    g.DrawLine(p, (float)(Math.Sin(ang) * r1), (float)(-Math.Cos(ang) * r1), (float)(Math.Sin(ang) * r2), (float)(-Math.Cos(ang) * r2));
                }
            }

            // цифры 12 / 3 / 6 / 9
            if (d >= 150)
            {
                using (Font f = new Font("Segoe UI", d * 0.085f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sf = new StringFormat())
                using (SolidBrush b = new SolidBrush(Color.FromArgb(188, 198, 214)))
                {
                    sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                    float rr = d * 0.5f * 0.64f;
                    g.DrawString("12", f, b, new PointF(0, -rr), sf);
                    g.DrawString("3", f, b, new PointF(rr, 0), sf);
                    g.DrawString("6", f, b, new PointF(0, rr), sf);
                    g.DrawString("9", f, b, new PointF(-rr, 0), sf);
                }
            }

            double hAng = ((now.Hour % 12) + now.Minute / 60.0) * 30.0 * Math.PI / 180.0;
            double mAng = (now.Minute + now.Second / 60.0) * 6.0 * Math.PI / 180.0;
            double sAng = now.Second * 6.0 * Math.PI / 180.0;
            DrawHand(g, hAng, d * 0.27f, Math.Max(3f, d * 0.046f), Color.FromArgb(238, 243, 250));
            DrawHand(g, mAng, d * 0.38f, Math.Max(2f, d * 0.028f), Color.FromArgb(238, 243, 250));
            DrawHand(g, sAng, d * 0.42f, Math.Max(1.2f, d * 0.012f), Color.FromArgb(52, 199, 89));

            using (SolidBrush b = new SolidBrush(Color.FromArgb(52, 199, 89))) g.FillEllipse(b, -d * 0.026f, -d * 0.026f, d * 0.052f, d * 0.052f);
            g.ResetTransform();
        }

        void DrawHand(Graphics g, double ang, float len, float thick, Color col)
        {
            float sx = (float)Math.Sin(ang), sy = (float)(-Math.Cos(ang));
            using (Pen p = new Pen(col, thick))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                g.DrawLine(p, -sx * len * 0.18f, -sy * len * 0.18f, sx * len, sy * len);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool h = btnR.Contains(e.Location);
            if (h != hoverBtn) { hoverBtn = h; Cursor = h ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && btnR.Contains(e.Location)) { RaiseWake(); return; }
            base.OnMouseDown(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { RaiseWake(); return; }
            base.OnKeyDown(e);
        }

        // Экран возвращаем сразу (прячем слой), а закрываем его уже после выхода из обработчика
        void RaiseWake()
        {
            allowClose = true;
            try { t.Stop(); } catch { }
            Hide();
            if (Wake != null) Wake(this, EventArgs.Empty);
        }
    }

    // ================================================================ главное окно
    class MainForm : Form
    {
        Settings st = Settings.Load();
        Theme th;

        NotifyIcon tray;
        ContextMenuStrip trayMenu;
        ToolStripMenuItem miStop;

        System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();
        DateTime deadline;
        bool running;
        int lastMinute = -1;

        bool settingsOpen;
        bool exiting;
        bool balloonShown;

        BlackoutForm blackout;
        List<IntPtr> minimized = new List<IntPtr>();

        List<Hot> hits = new List<Hot>();
        Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        int hoverId = -1, downId = -1;

        IntPtr desktopParent = IntPtr.Zero;

        // id кнопок
        const int ID_GEAR = 900, ID_BACK = 901, ID_CANCEL = 902, ID_HIDE = 903;
        const int ID_THEME0 = 910, ID_THEME1 = 911;
        const int ID_MODE0 = 920, ID_MODE1 = 921, ID_MODE2 = 922;
        const int ID_SOUND = 930, ID_MIN = 931, ID_MONOFF = 932, ID_AUTOSTART = 933;

        public MainForm()
        {
            th = Theme.Get(st.Light);

            Text = "Таймер отдыха";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
            BackColor = th.Bg;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            IntPtr force = Handle; // создаём окно, чтобы узнать реальный DPI монитора
            float dpi = Dpi();
            MinimumSize = new Size((int)(230 * dpi), (int)(250 * dpi));
            ClientSize = new Size((int)(292 * dpi), (int)(366 * dpi));
            Icon = MakeIcon();

            InitTray();

            tick.Interval = 1000;
            tick.Tick += Tick_Tick;

            if (st.Mode == 2) AttachToDesktop(); else TopMost = st.Mode == 1;

            string[] args = Environment.GetCommandLineArgs();
            bool startHidden = false;
            foreach (string a in args)
            {
                string l = a.ToLowerInvariant();
                if (l == "/min") startHidden = true;
                if (l == "/settings") { settingsOpen = true; }
                if (l == "/end")
                {
                    System.Windows.Forms.Timer one = new System.Windows.Forms.Timer();
                    one.Interval = 1200;
                    one.Tick += delegate { one.Stop(); one.Dispose(); OnTimeUp(); };
                    one.Start();
                }
            }
            if (startHidden) { /* просто не показываем: Visible=false до Show() */ }
        }

        // ---------------------------------------------------------------- DPI/шрифты
        float Dpi()
        {
            try
            {
                if (IsHandleCreated)
                {
                    uint d = Native.GetDpiForWindow(Handle);
                    if (d >= 96) return d / 96f;
                }
            }
            catch { }
            return DeviceDpi / 96f;
        }

        Font F(float px, bool bold)
        {
            int p = Math.Max(6, (int)Math.Round(px));
            string key = p.ToString() + (bold ? "b" : "n");
            Font f;
            if (!fonts.TryGetValue(key, out f))
            {
                f = new Font("Segoe UI", p, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
                fonts[key] = f;
            }
            return f;
        }

        // ---------------------------------------------------------------- иконка
        static Icon MakeIcon()
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    // оранжевый значок: плашка + белый циферблат
                    using (GraphicsPath p = BlackoutForm.Round(new Rectangle(1, 1, 30, 30), 8)) using (SolidBrush b = new SolidBrush(Color.FromArgb(0xF9, 0x73, 0x16))) g.FillPath(b, p);
                    using (Pen pen = new Pen(Color.White, 2.4f)) g.DrawEllipse(pen, 6.5f, 6.5f, 19f, 19f);
                    using (Pen pen = new Pen(Color.White, 2.4f)) { pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; g.DrawLine(pen, 16f, 16f, 16f, 9f); }
                    using (Pen pen = new Pen(Color.White, 2.4f)) { pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; g.DrawLine(pen, 16f, 16f, 21.5f, 18.5f); }
                    using (SolidBrush b = new SolidBrush(Color.White)) g.FillEllipse(b, 14f, 14f, 4f, 4f);
                }
                IntPtr h = bmp.GetHicon();
                Icon ico = (Icon)Icon.FromHandle(h).Clone();
                Native.DestroyIcon(h);
                return ico;
            }
        }

        // ---------------------------------------------------------------- трей
        void InitTray()
        {
            trayMenu = new ContextMenuStrip();
            ToolStripMenuItem miOpen = new ToolStripMenuItem("Открыть");
            miOpen.Click += delegate { ShowFromTray(); };
            miStop = new ToolStripMenuItem("Остановить таймер");
            miStop.Enabled = false;
            miStop.Click += delegate { CancelTimer(); };
            ToolStripMenuItem miSet = new ToolStripMenuItem("Настройки");
            miSet.Click += delegate { ShowFromTray(); settingsOpen = true; EnsureSettingsHeight(); Invalidate(); };
            ToolStripMenuItem miExit = new ToolStripMenuItem("Выход");
            miExit.Click += delegate { ExitApp(); };
            trayMenu.Items.AddRange(new ToolStripItem[] { miOpen, miStop, new ToolStripSeparator(), miSet, new ToolStripSeparator(), miExit });

            tray = new NotifyIcon();
            tray.Icon = Icon;
            tray.Text = "Таймер отдыха";
            tray.ContextMenuStrip = trayMenu;
            tray.Visible = true;
            tray.MouseClick += delegate(object o, MouseEventArgs me)
            {
                if (me.Button == MouseButtons.Left)
                {
                    if (Visible) HideToTray(); else ShowFromTray();
                }
            };
            tray.BalloonTipClicked += delegate { if (blackout == null) ShowFromTray(); };
        }

        void UpdateTray()
        {
            if (running)
            {
                TimeSpan left = deadline - DateTime.Now;
                int m = (int)Math.Ceiling(Math.Max(0, left.TotalSeconds) / 60.0);
                string s = "Отдых через " + m + " мин";
                tray.Text = s.Length > 62 ? s.Substring(0, 62) : s;
                miStop.Enabled = true;
                miStop.Text = "Остановить таймер (" + m + " мин)";
            }
            else
            {
                tray.Text = "Таймер отдыха";
                miStop.Enabled = false;
                miStop.Text = "Остановить таймер";
            }
        }

        // ---------------------------------------------------------------- таймер
        void StartTimer(int minutes)
        {
            running = true;
            deadline = DateTime.Now.AddMinutes(minutes);
            lastMinute = -1;
            tick.Interval = 1000;
            tick.Start();
            UpdateTray();
            HideToTray();
            try { tray.ShowBalloonTip(3000, "Таймер на " + minutes + " мин", "Я спрятался в трей. Экран погаснет в " + deadline.ToString("HH:mm") + ".", ToolTipIcon.Info); } catch { }
            Recalc();
            if (Visible) Invalidate();
        }

        void CancelTimer()
        {
            running = false;
            tick.Stop();
            UpdateTray();
            Recalc();
            if (Visible) Invalidate();
        }

        void Tick_Tick(object sender, EventArgs e)
        {
            if (!running) { tick.Stop(); return; }
            TimeSpan left = deadline - DateTime.Now;
            if (left.TotalMilliseconds <= 0)
            {
                running = false;
                tick.Stop();
                OnTimeUp();
                return;
            }
            int m = (int)Math.Ceiling(left.TotalSeconds / 60.0);
            if (m != lastMinute)   // трей обновляем раз в минуту, не чаще — экономим CPU
            {
                lastMinute = m;
                UpdateTray();
                if (Visible) Invalidate();
            }
        }

        void OnTimeUp()
        {
            running = false;
            lastMinute = -1;
            tick.Stop();
            UpdateTray();

            if (st.Sound) PlaySound();

            if (st.MinimizeOthers) MinimizeOtherWindows();
            HideToTray();
            ShowBlackout();
        }

        void PlaySound()
        {
            try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
        }

        // ---------------------------------------------------- затемнение экрана
        void ShowBlackout()
        {
            if (blackout != null) return;
            blackout = new BlackoutForm();
            blackout.Wake += delegate { EndBlackout(); };
            blackout.Show();
            blackout.Activate();
            if (st.MonitorOff) blackout.TurnMonitorOff();
        }

        void EndBlackout()
        {
            BlackoutForm b = blackout;
            if (b == null) return;
            blackout = null;

            RestoreWindows();
            running = false;
            UpdateTray();
            Recalc();
            if (Visible) Invalidate();
            try { tray.ShowBalloonTip(3000, "Экран включён", "Окна восстановлены. Таймер готов к следующему запуску.", ToolTipIcon.Info); } catch { }

            // закрываем затемнение асинхронно: событие пришло изнутри его же обработчика мыши
            MethodInvoker closeIt = delegate
            {
                try { b.AllowCloseNow(); b.Close(); b.Dispose(); } catch { }
            };
            if (IsHandleCreated) BeginInvoke(closeIt); else closeIt();
        }

        // ---------------------------------------------- свернуть чужие окна
        static readonly string[] skipClasses = new string[] { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow", "ApplicationManager_DesktopShellWindow", "MultitaskingViewFrame", "ForegroundStaging", "Shell_InputSwitchTopLevelWindow" };

        bool IsShellClass(string cls)
        {
            for (int i = 0; i < skipClasses.Length; i++) if (cls == skipClasses[i]) return true;
            return false;
        }

        void MinimizeOtherWindows()
        {
            minimized.Clear();
            uint me = (uint)Process.GetCurrentProcess().Id;
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (h == Handle) return true;
                if (!Native.IsWindowVisible(h)) return true;
                if (Native.IsIconic(h)) return true;
                if (Native.GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true;

                int ex = Native.GetWindowLong(h, -20);
                if ((ex & 0x00000080 /* WS_EX_TOOLWINDOW */) != 0) return true;

                int style = Native.GetWindowLong(h, -16);
                if ((style & 0x00020000 /* WS_MINIMIZEBOX */) == 0) return true;

                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (pid == me) return true;

                int cloaked = 0;
                try { Native.DwmGetWindowAttribute(h, 14, out cloaked, 4); } catch { }
                if (cloaked != 0) return true;

                StringBuilder cls = new StringBuilder(96);
                Native.GetClassName(h, cls, cls.Capacity);
                if (IsShellClass(cls.ToString())) return true;

                StringBuilder title = new StringBuilder(8);
                if (Native.GetWindowText(h, title, title.Capacity) <= 0) return true;

                Native.ShowWindow(h, Native.SW_MINIMIZE);
                minimized.Add(h);
                return true;
            }, IntPtr.Zero);
        }

        void RestoreWindows()
        {
            foreach (IntPtr h in minimized)
            {
                if (Native.IsWindow(h) && Native.IsIconic(h)) Native.ShowWindow(h, Native.SW_RESTORE);
            }
            minimized.Clear();
        }

        // -------------------------------------------------- окно в трее / показ
        void HideToTray()
        {
            Hide();
        }

        void ShowFromTray()
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (st.Mode == 2) { AttachToDesktop(); PushToDesktopBottom(); }
            else { TopMost = st.Mode == 1; Activate(); BringToFront(); }
            Invalidate();
        }

        // ------------------------------------------ режим «на рабочем столе»
        void ApplyMode()
        {
            st.Save();
            if (st.Mode == 2)
            {
                TopMost = false;
                UpdateStyles();          // добавляем WS_EX_NOACTIVATE
                AttachToDesktop();
                PushToDesktopBottom();
            }
            else
            {
                DetachFromDesktop();
                UpdateStyles();          // снимаем WS_EX_NOACTIVATE
                TopMost = st.Mode == 1;
                if (Visible) { Activate(); BringToFront(); }
            }
            Invalidate();
        }

        // Режим «на рабочем столе»: если прижаться к слою значков (WorkerW) не удалось,
        // просто держим окно в самом низу z-порядка — его закрывают другие окна.
        void PushToDesktopBottom()
        {
            if (st.Mode != 2 || desktopParent != IntPtr.Zero || !IsHandleCreated || !Visible) return;
            Native.SetWindowPos(Handle, Native.HWND_BOTTOM, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        void AttachToDesktop()
        {
            if (desktopParent != IntPtr.Zero && Native.GetParent(Handle) == desktopParent) return;

            IntPtr progman = Native.FindWindow("Progman", null);
            if (progman != IntPtr.Zero)
            {
                IntPtr res;
                Native.SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), IntPtr.Zero, 0, 1000, out res);
            }

            IntPtr workerw = FindWorkerW();
            if (workerw == IntPtr.Zero && progman != IntPtr.Zero)
            {
                IntPtr res;
                Native.SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out res);
                workerw = FindWorkerW();
            }
            // Классический WorkerW (Win10 / часть сборок Win11). Если его нет —
            // окно остаётся обычным, но прижатым к низу z-порядка (PushToDesktopBottom).
            if (workerw == IntPtr.Zero) return;

            Point loc = Location;
            Size sz = Size;
            if (Native.SetParent(Handle, workerw) != IntPtr.Zero)
            {
                desktopParent = workerw;
                Native.SetWindowPos(Handle, IntPtr.Zero, loc.X, loc.Y, sz.Width, sz.Height, Native.SWP_NOACTIVATE | 0x0040 /* SWP_SHOWWINDOW */); // HWND_TOP внутри слоя рабочего стола
            }
        }

        static IntPtr FindWorkerW()
        {
            IntPtr found = IntPtr.Zero;
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                IntPtr she = Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (she != IntPtr.Zero)
                {
                    IntPtr w = Native.FindWindowEx(IntPtr.Zero, h, "WorkerW", null);
                    if (w != IntPtr.Zero) { found = w; return false; }
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        void DetachFromDesktop()
        {
            if (desktopParent == IntPtr.Zero) return;
            Rectangle b = Bounds;
            Native.SetParent(Handle, IntPtr.Zero);
            desktopParent = IntPtr.Zero;
            Bounds = b;
        }

        void ApplyAutoStart()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (k == null) return;
                    if (st.AutoStart) k.SetValue("RestTimer", "\"" + Application.ExecutablePath + "\" /min");
                    else k.DeleteValue("RestTimer", false);
                }
            }
            catch { }
        }

        void ExitApp()
        {
            exiting = true;
            if (blackout != null)
            {
                blackout.AllowCloseNow();
                blackout.Close();
                blackout = null;
                RestoreWindows();
            }
            tick.Stop();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            Close();
            Application.Exit();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting)
            {
                // клик по «X» (Alt+F4) — просто прячемся в трей
                e.Cancel = true;
                HideToTray();
                if (!balloonShown)
                {
                    balloonShown = true;
                    try { tray.ShowBalloonTip(2500, "Таймер отдыха", "Я в трее. Клик по значку — открыть, правый клик — меню.", ToolTipIcon.Info); } catch { }
                }
                return;
            }
            base.OnFormClosing(e);
        }

        // ------------------------------------------------------------ геометрия
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Win11: аккуратные скруглённые углы средствами DWM; на старых ОС — область-регион
            try
            {
                int pref = 2; // DWMWCP_ROUND
                if (Native.DwmSetWindowAttribute(Handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref pref, 4) != 0) ApplyRoundRegion();
            }
            catch { ApplyRoundRegion(); }
        }

        void ApplyRoundRegion()
        {
            try
            {
                using (GraphicsPath p = BlackoutForm.Round(new Rectangle(0, 0, Width, Height), 12 * Dpi()))
                {
                    Region old = Region;
                    Region = new Region(p);
                    if (old != null) old.Dispose();
                }
            }
            catch { }
        }

        protected override bool ShowWithoutActivation { get { return st.Mode == 2; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                if (st != null && st.Mode == 2) cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE — окно-виджет не забирает фокус
                return cp;
            }
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); PushToDesktopBottom(); }

        protected override void OnActivated(EventArgs e) { base.OnActivated(e); PushToDesktopBottom(); }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            // «Свернуть все окна» (Win+D) не должно прятать виджет с рабочего стола
            if (st.Mode == 2 && WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
                PushToDesktopBottom();
            }
            Invalidate();
        }

        void Recalc() { Invalidate(); }

        bool OverControl(Point p)
        {
            for (int i = 0; i < hits.Count; i++) if (hits[i].R.Contains(p)) return true;
            return false;
        }

        int HitAt(Point p)
        {
            for (int i = hits.Count - 1; i >= 0; i--) if (hits[i].R.Contains(p)) return hits[i].Id;
            return -1;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084 /* WM_NCHITTEST */)
            {
                base.WndProc(ref m);
                if (unchecked((int)m.Result.ToInt64()) == 1 /* HTCLIENT */)
                {
                    long v = m.LParam.ToInt64();
                    int sx = (short)(v & 0xFFFF);
                    int sy = (short)((v >> 16) & 0xFFFF);
                    Point p = PointToClient(new Point(sx, sy));
                    int b = (int)(6 * Dpi());
                    bool l = p.X <= b, r = p.X >= ClientSize.Width - b, t = p.Y <= b, bo = p.Y >= ClientSize.Height - b;
                    int res = 0;
                    if (t && l) res = 13; else if (t && r) res = 14; else if (bo && l) res = 16; else if (bo && r) res = 17;
                    else if (l) res = 10; else if (r) res = 11; else if (t) res = 12; else if (bo) res = 15;
                    if (res != 0) { m.Result = (IntPtr)res; return; }
                    if (!OverControl(p)) m.Result = (IntPtr)2; // HTCAPTION — тянем окно за свободное место
                }
                return;
            }
            base.WndProc(ref m);
        }

        // ---------------------------------------------------------------- мышь
        protected override void OnMouseMove(MouseEventArgs e)
        {
            int id = HitAt(e.Location);
            if (id != hoverId)
            {
                hoverId = id;
                Cursor = id >= 0 ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (hoverId != -1) { hoverId = -1; Cursor = Cursors.Default; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                downId = HitAt(e.Location);
                if (downId != -1) Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && downId != -1)
            {
                int id = HitAt(e.Location);
                if (id == downId) HandleClick(id);
                downId = -1;
            }
            base.OnMouseUp(e);
        }

        void HandleClick(int id)
        {
            if (id == 30 || id == 45 || id == 60) { StartTimer(id); return; }
            switch (id)
            {
                case ID_GEAR: settingsOpen = true; EnsureSettingsHeight(); Invalidate(); break;
                case ID_BACK: settingsOpen = false; Invalidate(); break;
                case ID_CANCEL: CancelTimer(); break;
                case ID_HIDE: HideToTray(); break;
                case ID_THEME0: st.Light = false; ApplyTheme(); break;
                case ID_THEME1: st.Light = true; ApplyTheme(); break;
                case ID_MODE0: st.Mode = 0; ApplyMode(); break;
                case ID_MODE1: st.Mode = 1; ApplyMode(); break;
                case ID_MODE2: st.Mode = 2; ApplyMode(); break;
                case ID_SOUND: st.Sound = !st.Sound; st.Save(); Invalidate(); break;
                case ID_MIN: st.MinimizeOthers = !st.MinimizeOthers; st.Save(); Invalidate(); break;
                case ID_MONOFF: st.MonitorOff = !st.MonitorOff; st.Save(); Invalidate(); break;
                case ID_AUTOSTART: st.AutoStart = !st.AutoStart; ApplyAutoStart(); st.Save(); Invalidate(); break;
            }
        }

        void ApplyTheme()
        {
            st.Save();
            th = Theme.Get(st.Light);
            BackColor = th.Bg;
            Invalidate();
        }

        // ------------------------------------------------------------ отрисовка
        void DrawStr(Graphics g, string text, Font f, Color col, Rectangle r, StringAlignment ha, StringAlignment va, bool wrap)
        {
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = ha; sf.LineAlignment = va;
                if (!wrap) { sf.FormatFlags = StringFormatFlags.NoWrap; sf.Trimming = StringTrimming.EllipsisCharacter; }
                sf.HotkeyPrefix = HotkeyPrefix.None;
                using (SolidBrush b = new SolidBrush(col)) g.DrawString(text, f, b, r, sf);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            th = Theme.Get(st.Light);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (SolidBrush b = new SolidBrush(th.Bg)) g.FillRectangle(b, ClientRectangle);

            hits.Clear();
            float dpi = Dpi();
            float s = Math.Max(0.82f, Math.Min(1.5f, ClientSize.Width / dpi / 292f)) * dpi;
            int pad = (int)(16 * s);

            if (!settingsOpen) PaintTimer(g, s, pad);
            else PaintSettings(g, s, pad);

            for (int i = 0; i < hits.Count; i++) DrawHot(g, hits[i]);
        }

        Hot DurationHot(Rectangle r, int mins, float s)
        {
            return new Hot
            {
                R = r, Id = mins, Text = mins + " минут",
                FontPx = Math.Min(r.Height * 0.34f, 26 * s),
                Fill = th.Accent, Hover = th.AccentHover, TextColor = Color.White,
                Radius = Math.Min(r.Height * 0.3f, 16 * s), Bold = true
            };
        }

        void PaintTimer(Graphics g, float s, int pad)
        {
            int W = ClientSize.Width, H = ClientSize.Height;
            bool land = W > H * 1.45f;
            int headH = (int)(26 * s);

            DrawStr(g, "Таймер отдыха", F(16 * s, true), th.Text, new Rectangle(pad, pad - (int)(2 * s), W - pad * 2 - (int)(40 * s), headH), StringAlignment.Near, StringAlignment.Center, false);

            int gs = (int)(30 * s);
            hits.Add(new Hot { R = new Rectangle(W - pad - gs, pad - (int)(2 * s), gs, gs), Id = ID_GEAR, Gear = true });

            int top = pad + (int)(36 * s);
            int hintH = (int)(34 * s);
            int bottom = H - pad - hintH;
            if (bottom - top < 60) bottom = top + 60;

            if (!running)
            {
                int[] mins = new int[] { 30, 45, 60 };
                if (land)
                {
                    int gap = (int)(10 * s);
                    int bw = (W - pad * 2 - gap * 2) / 3;
                    int bh = Math.Max((int)(50 * s), Math.Min((int)(100 * s), (int)((bottom - top) * 0.6f)));
                    int y = top + (bottom - top - bh) / 2;
                    for (int i = 0; i < 3; i++)
                        hits.Add(DurationHot(new Rectangle(pad + i * (bw + gap), y, bw, bh), mins[i], s));
                }
                else
                {
                    int gap = (int)(12 * s);
                    int bh = Math.Min((bottom - top - gap * 2) / 3, (int)(96 * s));
                    bh = Math.Max(bh, (int)(42 * s));
                    int total = bh * 3 + gap * 2;
                    int y = top + Math.Max(0, (bottom - top - total) / 2);
                    for (int i = 0; i < 3; i++)
                        hits.Add(DurationHot(new Rectangle(pad, y + i * (bh + gap), W - pad * 2, bh), mins[i], s));
                }
                DrawStr(g, "Нажмите время — окно спрячется в трей", F(12 * s, false), th.Muted,
                    new Rectangle(pad, H - pad - hintH + (int)(4 * s), W - pad * 2, hintH), StringAlignment.Center, StringAlignment.Near, true);
            }
            else
            {
                int bh = (int)(44 * s);
                int gap = (int)(10 * s);
                int by = bottom - bh;
                if (land)
                {
                    int bw = (W - pad * 2 - gap) / 2;
                    hits.Add(new Hot { R = new Rectangle(pad, by, bw, bh), Id = ID_CANCEL, Text = "Отменить", FontPx = 14 * s, Bold = true, Fill = th.Btn, Hover = th.BtnHover, TextColor = th.Danger, Border = th.Danger, Radius = Math.Min(bh * 0.3f, 14 * s) });
                    hits.Add(new Hot { R = new Rectangle(pad + bw + gap, by, bw, bh), Id = ID_HIDE, Text = "В трей", FontPx = 14 * s, Bold = true, Fill = th.Btn, Hover = th.BtnHover, TextColor = th.Text, Border = th.Border, Radius = Math.Min(bh * 0.3f, 14 * s) });
                }
                else
                {
                    hits.Add(new Hot { R = new Rectangle(pad, by, W - pad * 2, bh), Id = ID_CANCEL, Text = "Отменить", FontPx = 14 * s, Bold = true, Fill = th.Btn, Hover = th.BtnHover, TextColor = th.Danger, Border = th.Danger, Radius = Math.Min(bh * 0.3f, 14 * s) });
                    hits.Add(new Hot { R = new Rectangle(pad, by - gap - bh, W - pad * 2, bh), Id = ID_HIDE, Text = "Свернуть в трей", FontPx = 14 * s, Bold = true, Fill = th.Btn, Hover = th.BtnHover, TextColor = th.Text, Border = th.Border, Radius = Math.Min(bh * 0.3f, 14 * s) });
                }

                int areaTop = top;
                int areaBottom = (land ? by : by - gap - bh) - (int)(6 * s);
                if (areaBottom - areaTop < 40) areaBottom = areaTop + 40;
                int subH = (int)(22 * s);

                TimeSpan left = deadline - DateTime.Now; if (left < TimeSpan.Zero) left = TimeSpan.Zero;
                int minsLeft = (int)Math.Ceiling(left.TotalSeconds / 60.0);   // только минуты, без секунд

                string big = minsLeft + " мин";
                float px = Math.Max(20f, (areaBottom - areaTop - subH) * 0.86f);
                Font bf = F(px, true);
                SizeF ms = g.MeasureString(big, bf);
                float maxW = W - pad * 2;
                if (ms.Width > maxW) { px *= maxW / ms.Width; bf = F(px, true); }
                Rectangle numR = new Rectangle(pad, areaTop, W - pad * 2, areaBottom - areaTop - subH);
                DrawStr(g, big, bf, th.Text, numR, StringAlignment.Center, StringAlignment.Center, false);

                string sub = "до " + deadline.ToString("HH:mm");
                DrawStr(g, sub, F(13 * s, false), th.Muted, new Rectangle(pad, numR.Bottom, W - pad * 2, subH), StringAlignment.Center, StringAlignment.Center, false);
            }
        }

        int SettingsHeight(float s)
        {
            // заголовок + строки настроек
            float h = 40 + 34 + 6 + 20 + 34 + 8 + 4 * (34 + 4) + 16;
            return (int)(h * s);
        }

        void EnsureSettingsHeight()
        {
            float dpi = Dpi();
            float s = Math.Max(0.82f, Math.Min(1.5f, ClientSize.Width / dpi / 292f)) * dpi;
            int need = SettingsHeight(s) + (int)(8 * s);
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            int maxH = Math.Max(wa.Height - 40, MinimumSize.Height);
            if (ClientSize.Height < need)
            {
                int nh = Math.Min(need, maxH);
                ClientSize = new Size(ClientSize.Width, nh);
            }
        }

        void PaintSettings(Graphics g, float s, int pad)
        {
            int W = ClientSize.Width, H = ClientSize.Height;

            // «назад»
            int backW = (int)(78 * s), headH = (int)(28 * s);
            Rectangle backR = new Rectangle(pad - (int)(6 * s), pad - (int)(4 * s), backW, headH);
            hits.Add(new Hot { R = backR, Id = ID_BACK, Text = "‹ Назад", FontPx = 14 * s, Bold = false, TextColor = th.Accent, Hover = th.Btn, Radius = 8 * s });

            DrawStr(g, "Настройки", F(16 * s, true), th.Text, new Rectangle(backR.Right + (int)(6 * s), pad - (int)(2 * s), W - backR.Right - pad, headH), StringAlignment.Near, StringAlignment.Center, false);

            int y = pad + (int)(40 * s);
            int rowH = (int)(34 * s);

            // --- тема
            DrawStr(g, "Тема", F(14 * s, false), th.Text, new Rectangle(pad, y, W / 2, rowH), StringAlignment.Near, StringAlignment.Center, false);
            int segW = (int)(70 * s), segH = (int)(28 * s);
            int sx = W - pad - segW * 2;
            int sy = y + (rowH - segH) / 2;
            hits.Add(SegHot(new Rectangle(sx, sy, segW, segH), "Тёмная", ID_THEME0, !st.Light, s));
            hits.Add(SegHot(new Rectangle(sx + segW, sy, segW, segH), "Светлая", ID_THEME1, st.Light, s));
            y += rowH + (int)(6 * s);

            // --- положение окна
            DrawStr(g, "Положение окна", F(12 * s, false), th.Muted, new Rectangle(pad, y, W - pad * 2, (int)(20 * s)), StringAlignment.Near, StringAlignment.Center, false);
            y += (int)(20 * s);
            int sw = (W - pad * 2 - (int)(8 * s)) / 3;
            int sh = (int)(30 * s);
            string[] modeNames = new string[] { "Обычное", "Поверх окон", "На столе" };
            for (int i = 0; i < 3; i++)
                hits.Add(SegHot(new Rectangle(pad + i * (sw + (int)(4 * s)), y, sw, sh), modeNames[i], ID_MODE0 + i, st.Mode == i, s));
            y += sh + (int)(8 * s);

            // --- переключатели
            AddToggle(g, pad, ref y, rowH, s, "Звук уведомления", st.Sound, ID_SOUND);
            AddToggle(g, pad, ref y, rowH, s, "Сворачивать окна", st.MinimizeOthers, ID_MIN);
            AddToggle(g, pad, ref y, rowH, s, "Гасить монитор", st.MonitorOff, ID_MONOFF);
            AddToggle(g, pad, ref y, rowH, s, "Автозапуск с Windows", st.AutoStart, ID_AUTOSTART);

            DrawStr(g, "Настройки сохраняются в RestTimer.ini рядом с программой", F(11 * s, false), th.Muted,
                new Rectangle(pad, H - pad - (int)(26 * s), W - pad * 2, (int)(26 * s)), StringAlignment.Center, StringAlignment.Near, true);
        }

        void AddToggle(Graphics g, int pad, ref int y, int rowH, float s, string label, bool on, int id)
        {
            int W = ClientSize.Width;
            DrawStr(g, label, F(14 * s, false), th.Text, new Rectangle(pad, y, W - pad * 2 - (int)(58 * s), rowH), StringAlignment.Near, StringAlignment.Center, false);
            int tw = (int)(46 * s), thh = (int)(26 * s);
            hits.Add(new Hot { R = new Rectangle(W - pad - tw, y + (rowH - thh) / 2, tw, thh), Id = id, Switch = true, On = on, Radius = thh / 2f });
            y += rowH + (int)(4 * s);
        }

        Hot SegHot(Rectangle r, string text, int id, bool selected, float s)
        {
            return new Hot
            {
                R = r, Id = id, Text = text, FontPx = Math.Min(13 * s, r.Height * 0.46f), Bold = selected, Seg = true, Selected = selected,
                Fill = selected ? th.Accent : th.Btn, Hover = selected ? th.AccentHover : th.BtnHover,
                TextColor = selected ? Color.White : th.Muted, Border = selected ? Color.Empty : th.Border,
                Radius = Math.Min(9 * s, r.Height * 0.32f)
            };
        }

        void DrawHot(Graphics g, Hot h)
        {
            bool hov = h.Id == hoverId;
            if (h.Switch) { DrawSwitch(g, h, hov); return; }
            if (h.Gear) { DrawGear(g, h, hov); return; }

            Color fill = (hov && !h.Hover.IsEmpty) ? h.Hover : h.Fill;
            if (!fill.IsEmpty)
            {
                using (GraphicsPath p = BlackoutForm.Round(h.R, h.Radius))
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
            }
            if (!h.Border.IsEmpty)
            {
                using (GraphicsPath p = BlackoutForm.Round(h.R, h.Radius))
                using (Pen pen = new Pen(h.Border, 1.4f)) g.DrawPath(pen, p);
            }
            if (h.Text.Length > 0) DrawStr(g, h.Text, F(h.FontPx, h.Bold), h.TextColor, h.R, StringAlignment.Center, StringAlignment.Center, false);
        }

        void DrawSwitch(Graphics g, Hot h, bool hov)
        {
            using (GraphicsPath p = BlackoutForm.Round(h.R, h.Radius))
            using (SolidBrush b = new SolidBrush(h.On ? (hov ? th.GreenHover : th.Green) : th.TrackOff)) g.FillPath(b, p);

            int kd = h.R.Height - (int)(6 * Dpi());
            int kx = h.On ? h.R.Right - kd - (int)(3 * Dpi()) : h.R.X + (int)(3 * Dpi());
            int ky = h.R.Y + (h.R.Height - kd) / 2;
            using (SolidBrush b = new SolidBrush(th.Knob)) g.FillEllipse(b, kx, ky, kd, kd);
        }

        void DrawGear(Graphics g, Hot h, bool hov)
        {
            Color col = hov ? th.Text : th.Muted;
            float cx = h.R.X + h.R.Width / 2f, cy = h.R.Y + h.R.Height / 2f;
            float R = h.R.Width * 0.5f;
            using (Pen pen = new Pen(col, Math.Max(1.6f, R * 0.14f)))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                g.DrawEllipse(pen, cx - R * 0.42f, cy - R * 0.42f, R * 0.84f, R * 0.84f);
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    float c = (float)Math.Cos(a), sn = (float)Math.Sin(a);
                    g.DrawLine(pen, cx + c * R * 0.54f, cy + sn * R * 0.54f, cx + c * R * 0.80f, cy + sn * R * 0.80f);
                }
            }
        }
    }

    // -------------------------------------------------------------------- вход
    static class Program
    {
        static Mutex mutex;

        [STAThread]
        static void Main(string[] args)
        {
            bool created;
            mutex = new Mutex(true, "RestTimer_SingleInstance_v1", out created);
            if (!created) return;   // уже запущено

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool startMin = false;
            for (int i = 0; i < args.Length; i++) if (args[i].ToLowerInvariant() == "/min") startMin = true;

            MainForm form = new MainForm();
            if (startMin)
            {
                // стартуем скрыто в трее: форма не показывается, живёт только значок
                Application.Run(new TrayContext(form));
            }
            else
            {
                Application.Run(form);
            }
        }

        // Минимальный контекст: форма не показывается, приложение живёт в трее
        class TrayContext : ApplicationContext
        {
            MainForm owner;
            public TrayContext(MainForm f) { owner = f; }
        }
    }
}
