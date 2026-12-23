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
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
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

        // Классический WorkerW, в котором живут значки рабочего стола (Win10 / часть сборок Win11).
        // Если его нет — вернёт IntPtr.Zero.
        public static IntPtr FindDesktopWorkerW()
        {
            IntPtr progman = FindWindow("Progman", null);
            if (progman != IntPtr.Zero) { IntPtr res; SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), IntPtr.Zero, 0, 1000, out res); }
            IntPtr found = IntPtr.Zero;
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                IntPtr she = FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (she != IntPtr.Zero)
                {
                    IntPtr w = FindWindowEx(IntPtr.Zero, h, "WorkerW", null);
                    if (w != IntPtr.Zero) { found = w; return false; }
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int CX, CY; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);

        public const int SW_RESTORE = 9;
        public const int SW_MINIMIZE = 6;
        public const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_BOTTOM = new IntPtr(-2);
    }

    // --------------------------------------------------------------- настройки
    // ------------------------------------------------------------------ локализация (русский / English)
    static class Loc
    {
        public static bool En;
        static readonly Dictionary<string, string> Map = new Dictionary<string, string>
        {
            { "  (клик — сбросить)", "  (click to reset)" },
            { " мин", " min" },
            { " мин)", " min)" },
            { " минут", " minutes" },
            { " минут, ваши файлы не затронуты, все работы сохранены.\nЯ спрячусь в трее", " minutes. Your files are untouched, work is saved.\nI will hide to tray" },
            { "RestTimer — экран выключен", "RestTimer — screen off" },
            { "Автозапуск с Windows", "Start with Windows" },
            { "Будильник", "Alarm" },
            { "В трей", "To tray" },
            { "Включить экран", "Turn screen on" },
            { "Выберите свой звук (wav)", "Choose your sound (wav)" },
            { "Выбрать свой звук (wav)…", "Choose your sound (wav)…" },
            { "Выход", "Exit" },
            { "Гасить монитор", "Turn monitor off" },
            { "Гонг", "Gong" },
            { "Громкость", "Volume" },
            { "Запустить", "Start" },
            { "Зафиксировать", "Pin in place" },
            { "Звук WAV (*.wav)|*.wav", "WAV sound (*.wav)|*.wav" },
            { "Звук уведомления", "Sound notification" },
            { "Здесь может быть ваша реклама", "Your ad could be here" },
            { "Колокол", "Bell" },
            { "Мягкий", "Soft" },
            { "На столе", "On desktop" },
            { "Настройки сохраняются автоматически", "Settings are saved automatically" },
            { "Настройки", "Settings" },
            { "Обычное", "Normal" },
            { "Окна восстановлены. Таймер готов к следующему запуску.", "Windows restored. The timer is ready for the next break." },
            { "Остановить таймер (", "Stop timer (" },
            { "Остановить таймер", "Stop timer" },
            { "Отдых через ", "Break in " },
            { "Открыть рекламу", "Open ad" },
            { "Открыть", "Open" },
            { "Отмена", "Cancel" },
            { "Отменить", "Cancel timer" },
            { "Пауза · осталось ", "Paused · " },
            { "Пауза", "Paused" },
            { "Пик-пик", "Beep-beep" },
            { "Плавающее", "Floating" },
            { "Поверх окон", "On top" },
            { "Положение окна", "Window mode" },
            { "Продолжить", "Resume" },
            { "РЕКЛАМА · клик — открыть", "AD · click to open" },
            { "РЕКЛАМА", "AD" },
            { "Реклама", "Ad" },
            { "Свернуть в трей", "Minimize to tray" },
            { "Светлая", "Light" },
            { "Свой звук: ", "Custom sound: " },
            { "Сворачивать окна", "Minimize other windows" },
            { "Своё время", "Custom time" },
            { "Своё…", "Custom…" },
            { "Связь: 963.sap@gmail.com", "Contact: 963.sap@gmail.com" },
            { "Сигнал", "Signal" },
            { "Скрыть окно", "Hide window" },
            { "Таймер на ", "Timer for " },
            { "Таймер отдыха", "Rest Timer" },
            { "Таймер: отсчёт", "Timer: countdown" },
            { "Тема", "Theme" },
            { "Только на столе", "Desktop only" },
            { "Тёмная", "Dark" },
            { "Часы на столе", "Desktop clock" },
            { "Часы: перемещение", "Clock: drag mode" },
            { "Через сколько напомнить, минут:", "Remind me in how many minutes:" },
            { "Экран включён", "Screen is on" },
            { "Экран выключен. Мышь его не разбудит — нажмите зелёную кнопку.", "Screen is off. The mouse will not wake it — press the green button." },
            { "Экран погаснет через ", "The screen will turn off in " },
            { "Я в трее. Клик по значку — открыть, правый клик — меню.", "I am in the tray. Click the icon to open, right-click for the menu." },
            { "января", "January" },
            { "февраля", "February" },
            { "марта", "March" },
            { "апреля", "April" },
            { "мая", "May" },
            { "июня", "June" },
            { "июля", "July" },
            { "августа", "August" },
            { "сентября", "September" },
            { "октября", "October" },
            { "ноября", "November" },
            { "декабря", "December" },
            { "до ", "until " },
            { "осталось ", "left " },
            { "реклама · ", "ad · " },
            { "текст|ссылка", "text|link" },
            { "‹ Назад", "‹ Back" },
            { "Язык", "Language" },
            { "Перерывы: сегодня ", "Breaks: today " },
            { " · за 7 дней ", " · last 7 days " },
        };
        public static string T(string ru)
        {
            if (!En || ru == null) return ru;
            string en;
            return Map.TryGetValue(ru, out en) ? en : ru;
        }
    }

    class Settings
    {
        public bool Light;              // тема: false — тёмная, true — светлая
        public int Mode;                // 0 — обычное окно, 1 — поверх всех окон, 2 — на рабочем столе
        public bool Sound = true;       // звуковое уведомление
        public bool MinimizeOthers = true; // сворачивать окна других программ по окончании таймера
        public bool MonitorOff;         // реально гасить монитор (мышь его разбудит)
        public bool AutoStart;          // автозапуск с Windows
        public int Signal;              // выбранный сигнал (индекс в Signals.Names)
        public bool Widget = true;      // показывать цифровые часы обратного отсчёта на рабочем столе
        public bool WidgetTop = true;   // часы: true — поверх всех окон, false — только на рабочем столе
        public bool WidgetPinned;       // часы: true — закреплены на месте (не перетаскиваются), false — плавающее окно
        public int WidgetX = -1, WidgetY = -1; // позиция часов (пиксели экрана)
        public string AdText = "";       // (устар.) текст рекламы; используется, если не заданы ad1..ad9
        public string AdLink = "";       // (устар.) ссылка рекламы
        public bool AdEnabled = true;    // показывать рекламный блок
        public bool AdOnMain = true;     // полоса рекламы внизу главного экрана (admain=1, по умолчанию вкл)
        public bool AdWin;               // отдельное плавающее окно рекламы на рабочем столе (adwin=1 — включить)
        public int AdWinX = -1, AdWinY = -1;   // позиция рекламного окна
        public string Lang = "";         // язык интерфейса: "ru" / "en" (пусто — по языку Windows)
        public List<string> Ads = new List<string>();   // креативы Loc.T("текст|ссылка") (ad1=..., ad2=...)
        public string AdKey = "";        // метка партнёра: уходит в ссылку как utm_content
        public int CustomMinutes = 45;   // «Своё…» — последнее своё значение, минут
        public bool Hotkey = true;       // глобальный хоткей Ctrl+Alt+R — быстрый запуск таймера
        public int HotkeyMinutes = 45;   // на сколько минут запускает хоткей
        public int SoundVolume = 100;    // громкость сигнала, %
        public string SoundFile = "";    // свой wav вместо встроенного сигнала (пусто — встроенный)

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
                        string val = line.Substring(eq + 1).Trim();
                        int hash = val.IndexOf(" #");
                        if (hash >= 0) val = val.Substring(0, hash).Trim();   // отрезаем комментарий в конце строки
                        if (val.StartsWith("#")) val = "";                    // пустое значение + комментарий
                        string v = val.ToLowerInvariant();
                        switch (k)
                        {
                            case "theme": s.Light = (v == "light" || v == "1"); break;
                            case "mode": s.Mode = v == "topmost" ? 1 : (v == "desktop" ? 2 : 0); break;
                            case "sound": s.Sound = Bool(v, true); break;
                            case "minimize": s.MinimizeOthers = Bool(v, true); break;
                            case "monitoroff": s.MonitorOff = Bool(v, false); break;
                            case "autostart": s.AutoStart = Bool(v, false); break;
                            case "signal":
                                int sig;
                                if (int.TryParse(v, out sig) && sig >= 0 && sig < Signals.Names.Length) s.Signal = sig;
                                break;
                            case "widget": s.Widget = Bool(v, true); break;
                            case "widgetmode": s.WidgetTop = (v != "desktop"); break;
                            case "widgetpinned": s.WidgetPinned = Bool(v, false); break;
                            case "widgetx": int wx; if (int.TryParse(v, out wx)) s.WidgetX = wx; break;
                            case "widgety": int wy; if (int.TryParse(v, out wy)) s.WidgetY = wy; break;
                            case "adtext": s.AdText = val; break;
                            case "adlink": s.AdLink = val; break;
                            case "adenable": s.AdEnabled = Bool(v, true); break;
                            case "admain": s.AdOnMain = Bool(v, true); break;
                            case "adwin": s.AdWin = Bool(v, false); break;
                            case "adwinx": int awx; if (int.TryParse(v, out awx)) s.AdWinX = awx; break;
                            case "adwiny": int awy; if (int.TryParse(v, out awy)) s.AdWinY = awy; break;
                            case "adkey": s.AdKey = val; break;
                            case "customminutes": int cm; if (int.TryParse(v, out cm) && cm >= 1 && cm <= 600) s.CustomMinutes = cm; break;
                            case "hotkey": s.Hotkey = Bool(v, true); break;
                            case "hotkeymin": int hm; if (int.TryParse(v, out hm) && hm >= 1 && hm <= 600) s.HotkeyMinutes = hm; break;
                            case "volume": int vol; if (int.TryParse(v, out vol) && vol >= 0 && vol <= 100) s.SoundVolume = vol; break;
                            case "soundfile": s.SoundFile = val; break;
                            case "lang": if (v == "en" || v == "ru") s.Lang = v; break;
                            default:
                                // креативы: ad1=текст|ссылка ... ad9=...
                                if (k.Length == 3 && k.StartsWith("ad") && k[2] >= '1' && k[2] <= '9') s.Ads.Add(val);
                                break;
                        }
                    }
                }
            }
            catch { }
            if (s.Ads.Count == 0 && s.AdText.Length > 0 && !s.AdText.StartsWith("#")) s.Ads.Add(s.AdText + "|" + s.AdLink);
            if (s.Lang != "ru" && s.Lang != "en") s.Lang = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? "ru" : "en";
            Loc.En = s.Lang == "en";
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
                sb.AppendLine(Loc.T("# RestTimer — настройки, можно править вручную"));
                sb.AppendLine("theme=" + (Light ? "light" : "dark"));
                sb.AppendLine("mode=" + (Mode == 1 ? "topmost" : (Mode == 2 ? "desktop" : "normal")));
                sb.AppendLine("sound=" + (Sound ? "1" : "0"));
                sb.AppendLine("minimize=" + (MinimizeOthers ? "1" : "0"));
                sb.AppendLine("monitoroff=" + (MonitorOff ? "1" : "0"));
                sb.AppendLine("autostart=" + (AutoStart ? "1" : "0"));
                sb.AppendLine("signal=" + Signal + Loc.T("   # 0 Мягкий, 1 Будильник, 2 Колокол, 3 Гонг, 4 Пик-пик"));
                sb.AppendLine("widget=" + (Widget ? "1" : "0"));
                sb.AppendLine("widgetmode=" + (WidgetTop ? "topmost" : "desktop"));
                sb.AppendLine("widgetpinned=" + (WidgetPinned ? "1" : "0") + Loc.T("   # 1 — часы закреплены на месте, 0 — плавающее окно"));
                sb.AppendLine("widgetx=" + WidgetX);
                sb.AppendLine("widgety=" + WidgetY);
                sb.AppendLine("adenable=" + (AdEnabled ? "1" : "0") + Loc.T("   # блок рекламы в настройках (0 — скрыть)"));
                sb.AppendLine("admain=" + (AdOnMain ? "1" : "0") + Loc.T("   # строка рекламы на главном экране"));
                sb.AppendLine("adwin=" + (AdWin ? "1" : "0") + Loc.T("   # маленькое рекламное окно на рабочем столе"));
                sb.AppendLine("adwinx=" + AdWinX);
                sb.AppendLine("adwiny=" + AdWinY);
                sb.AppendLine("adkey=" + AdKey + Loc.T("   # метка партнёра (utm_content в ссылке)"));
                if (Ads.Count == 0) sb.AppendLine(Loc.T("ad1=Здесь может быть ваша реклама|https://github.com/sapmsk/rest-timer"));
                for (int i = 0; i < Ads.Count && i < 9; i++) sb.AppendLine("ad" + (i + 1) + "=" + Ads[i]);
                sb.AppendLine("customminutes=" + CustomMinutes + Loc.T("   # последнее значение кнопки «Своё…»"));
                sb.AppendLine("hotkey=" + (Hotkey ? "1" : "0") + Loc.T("   # Ctrl+Alt+R — быстрый запуск таймера"));
                sb.AppendLine("hotkeymin=" + HotkeyMinutes + Loc.T("   # на сколько минут запускает хоткей"));
                sb.AppendLine("volume=" + SoundVolume + Loc.T("   # громкость сигнала, %"));
                sb.AppendLine("lang=" + Lang + "   # язык интерфейса: ru / en");
                sb.AppendLine("soundfile=" + SoundFile + Loc.T("   # свой wav (пусто — встроенный сигнал)"));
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

    // ------------------------------------------------------------- сигналы
    // Звуки синтезируются в памяти (WAV, 16 бит, моно, 22050 Гц) — никаких
    // приложенных mp3/wav, exe остаётся крошечным. Выбор — в настройках.
    static class Signals
    {
        public static readonly string[] Names = new string[] { "Мягкий", "Будильник", "Колокол", "Гонг", "Пик-пик" };   // не переводим здесь: массив инициализируется до выбора языка
        const int Rate = 22050;

        static System.Media.SoundPlayer player;

        public static void Play(int index)
        {
            Play(index, 100, "");
        }

        // volume: 0..100; file: путь к своему wav (пусто — встроенный сигнал)
        public static void Play(int index, int volume, string file)
        {
            try
            {
                Stop();
                if (volume < 0) volume = 0;
                if (volume > 100) volume = 100;
                if (file != null && file.Length > 0 && File.Exists(file))
                {
                    player = new System.Media.SoundPlayer(file);
                    player.Play();
                    return;
                }
                byte[] wav = Build(index);
                if (volume != 100) Scale(wav, volume);
                player = new System.Media.SoundPlayer(new MemoryStream(wav));
                player.Play();
            }
            catch { }
        }

        // масштабируем 16-битный моно-PCM (заголовок WAV — 44 байта)
        static void Scale(byte[] wav, int volume)
        {
            double k = volume / 100.0;
            for (int i = 44; i + 1 < wav.Length; i += 2)
            {
                short v = (short)(wav[i] | (wav[i + 1] << 8));
                v = (short)(v * k);
                wav[i] = (byte)(v & 0xFF);
                wav[i + 1] = (byte)((v >> 8) & 0xFF);
            }
        }

        public static void Stop()
        {
            try { if (player != null) { player.Stop(); player.Dispose(); player = null; } } catch { }
        }

        static byte[] Build(int index)
        {
            double[] a = new double[Rate * 4];
            int used = 0;
            switch (index)
            {
                case 0: // «Мягкий» — три нежных тона вверх: ми — соль — до
                    used = Note(a, 0.00, 0.55, 659.25, 0.55, 3.2, 0.012, 0.0);
                    used = Note(a, 0.17, 0.55, 783.99, 0.55, 3.2, 0.012, 0.0);
                    used = Note(a, 0.34, 0.95, 1046.50, 0.60, 2.6, 0.012, 0.0);
                    break;
                case 1: // «Будильник» — классические двойные пики
                    for (int g = 0; g < 3; g++)
                    {
                        double t0 = g * 0.66;
                        used = Note(a, t0, 0.22, 880.0, 0.50, 0.0, 0.006, 0.34);
                        used = Note(a, t0 + 0.26, 0.22, 880.0, 0.50, 0.0, 0.006, 0.34);
                    }
                    break;
                case 2: // «Колокол» — два удара с негармоническими обертонами
                    for (int k = 0; k < 2; k++)
                    {
                        double t0 = k * 0.55;
                        used = Note(a, t0, 1.40, 660.0, 0.50, 3.4, 0.004, 0.0);
                        used = Note(a, t0, 1.40, 660.0 * 2.76, 0.22, 6.0, 0.004, 0.0);
                        used = Note(a, t0, 1.40, 660.0 * 5.40, 0.10, 9.0, 0.004, 0.0);
                        used = Note(a, t0, 0.30, 1320.0, 0.18, 14.0, 0.002, 0.0);
                    }
                    break;
                case 3: // «Гонг» — низкий и долгий
                    used = Note(a, 0.00, 2.60, 147.0, 0.55, 1.5, 0.060, 0.18);
                    used = Note(a, 0.00, 2.60, 220.5, 0.30, 2.2, 0.060, 0.0);
                    used = Note(a, 0.00, 1.20, 441.0, 0.16, 5.0, 0.020, 0.0);
                    break;
                default: // «Пик-пик» — три коротких высоких сигнала
                    for (int k = 0; k < 3; k++)
                        used = Note(a, k * 0.13, 0.075, 2489.0, 0.45, 0.0, 0.002, 0.25);
                    break;
            }

            // фактическая длина — по последнему ненулевому сэмплу (нота могла быть короче предыдущей)
            used = a.Length;
            while (used > 0 && Math.Abs(a[used - 1]) < 1e-5) used--;

            double peak = 0.0001;
            for (int i = 0; i < used; i++) { double v = Math.Abs(a[i]); if (v > peak) peak = v; }
            double k2 = 0.88 / peak;

            int bytes = used * 2;
            byte[] wav = new byte[44 + bytes];
            using (MemoryStream ms = new MemoryStream(wav))
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + bytes); w.Write(Encoding.ASCII.GetBytes("WAVE"));
                w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(16);
                w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
                w.Write(Encoding.ASCII.GetBytes("data")); w.Write(bytes);
                for (int i = 0; i < used; i++)
                {
                    double v = a[i] * k2;
                    if (v > 1.0) v = 1.0;
                    if (v < -1.0) v = -1.0;
                    w.Write((short)(v * 32000));
                }
            }
            return wav;
        }

        // Одна нота: f — частота (Гц), amp — громкость, decay — затухание (1/с),
        // attack — длительность атаки (с), h3 — доля 3-й гармоники (тембр)
        static int Note(double[] a, double start, double dur, double f, double amp, double decay, double attack, double h3)
        {
            int i0 = (int)(start * Rate);
            int n = (int)(dur * Rate);
            double ph = 2 * Math.PI * f;
            for (int i = 0; i < n; i++)
            {
                double t = i / (double)Rate;
                double env = 1.0;
                if (attack > 0 && t < attack) env = t / attack;
                if (decay > 0) env *= Math.Exp(-decay * t);
                double tail = (dur - t) / 0.02;
                if (tail < 1.0) env *= (tail < 0 ? 0 : tail);
                if (env <= 0) continue;
                double s = Math.Sin(ph * t);
                if (h3 > 0) s += h3 * Math.Sin(3 * ph * t);
                int idx = i0 + i;
                if (idx < a.Length) a[idx] += amp * env * s;
            }
            int end = i0 + n;
            return end > a.Length ? a.Length : end;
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
        Rectangle clockR, digitalR, btnR, hintR, dateR;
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
            Text = Loc.T("RestTimer — экран выключен");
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
            // при выключении/перезагрузке Windows и закрытии из Диспетчера задач не мешаем
            bool system = e.CloseReason == CloseReason.WindowsShutDown;
            if (!allowClose && !system) { e.Cancel = true; return; }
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

            int d = (int)(Math.Min(pb.Width, pb.Height) * 0.42);
            d = Math.Max(110, Math.Min(d, 440));
            int dateH = Math.Max(14, (int)(d * 0.085));
            int gapD = Math.Max(8, (int)(d * 0.05));
            int digitalH = Math.Max(18, (int)(d * 0.13));
            int gap1 = Math.Max(8, (int)(d * 0.05));
            int gap2 = Math.Max(16, (int)(d * 0.085));
            int btnH = Math.Max(44, Math.Min(76, (int)(d * 0.28)));
            int btnW = Math.Max(190, Math.Min(360, (int)(d * 1.3)));
            int hintH = 18;
            int fixedPart = gapD + gap1 + gap2 + gap2 + digitalH + btnH + hintH;
            int total = dateH + fixedPart + d;
            if (total > pb.Height - 12)
            {
                // маленький экран — ужимаем часы
                d = Math.Max(80, pb.Height - 12 - dateH - fixedPart);
                total = dateH + fixedPart + d;
            }
            int top = Math.Max(6, cy - total / 2);
            dateR = new Rectangle(cx - 300, top, 600, dateH);
            clockR = new Rectangle(cx - d / 2, dateR.Bottom + gapD, d, d);
            digitalR = new Rectangle(cx - 200, clockR.Bottom + gap1, 400, digitalH);
            btnR = new Rectangle(cx - btnW / 2, digitalR.Bottom + gap2, btnW, btnH);
            hintR = new Rectangle(cx - 260, btnR.Bottom + gap2, 520, hintH);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PaintBlackout(e.Graphics);
        }

        // Для тестов и скриншотов: отрисовать экран в PNG, не показывая окно
        public void RenderToFile(string path)
        {
            Rectangle vs = SystemInformation.VirtualScreen;
            LayoutUi();
            using (Bitmap bmp = new Bitmap(vs.Width, vs.Height))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                PaintBlackout(g);
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        void PaintBlackout(Graphics g)
        {
            using (SolidBrush b = new SolidBrush(Color.Black)) g.FillRectangle(b, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;

            DateTime now = DateTime.Now;

            // дата над часами: 23.декабря.26 — тонким шрифтом, цвет как у цифр часов
            using (StringFormat sf = new StringFormat())
            using (Font f = new Font(ThinFamily(), Math.Max(11f, dateR.Height * 0.95f), FontStyle.Regular, GraphicsUnit.Pixel))
            using (SolidBrush b = new SolidBrush(ClkColor))
            {
                sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(DateText(now), f, b, dateR, sf);
            }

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
                g.DrawString(Loc.T("Включить экран"), f, b, btnR, sf);
            }

            // подсказка
            using (StringFormat sf = new StringFormat())
            using (Font f = new Font("Segoe UI", 13f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(80, 88, 104)))
            {
                sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                g.DrawString(Loc.T("Экран выключен. Мышь его не разбудит — нажмите зелёную кнопку."), f, b, hintR, sf);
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

        // Цвета часов на чёрном экране (как в референсе): цифры и стрелки — серо-голубые,
        // деления — приглушённые, секундная — красная.
        static readonly Color ClkColor = Color.FromArgb(0xA9, 0xB3, 0xC4);
        static readonly Color ClkTick = Color.FromArgb(0x5A, 0x64, 0x7A);
        static readonly Color ClkSec = Color.FromArgb(0xE2, 0x57, 0x4C);

        static readonly string[] Months = new string[] { Loc.T("января"), Loc.T("февраля"), Loc.T("марта"), Loc.T("апреля"), Loc.T("мая"), Loc.T("июня"), Loc.T("июля"), Loc.T("августа"), Loc.T("сентября"), Loc.T("октября"), Loc.T("ноября"), Loc.T("декабря") };

        static FontFamily thinFamily;
        static FontFamily ThinFamily()
        {
            if (thinFamily == null)
            {
                try { thinFamily = new FontFamily("Segoe UI Light"); }
                catch { try { thinFamily = new FontFamily("Segoe UI"); } catch { thinFamily = FontFamily.GenericSansSerif; } }
            }
            return thinFamily;
        }

        // «23.декабря.26» — день, месяц прописью, две цифры года
        public static string DateText(DateTime now)
        {
            return now.Day.ToString("00") + "." + Months[now.Month - 1] + "." + now.ToString("yy");
        }

        void DrawClock(Graphics g, Rectangle r, DateTime now)
        {
            if (r.Width < 20) return;
            float d = r.Width;
            float R = d / 2f;
            PointF c = new PointF(r.X + R, r.Y + R);

            g.TranslateTransform(c.X, c.Y);

            // деления по кругу: 60 маленьких точек, каждый пятый — короткий штрих
            for (int i = 0; i < 60; i++)
            {
                double ang = i * 6 * Math.PI / 180.0;
                float sn = (float)Math.Sin(ang), cs = (float)(-Math.Cos(ang));
                bool hour = i % 5 == 0;
                if (hour)
                {
                    using (Pen p = new Pen(ClkColor, Math.Max(1.6f, R * 0.022f)))
                    {
                        p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                        g.DrawLine(p, sn * R * 0.915f, cs * R * 0.915f, sn * R * 0.995f, cs * R * 0.995f);
                    }
                }
                else
                {
                    float dotR = Math.Max(0.8f, R * 0.0105f);
                    using (SolidBrush b = new SolidBrush(ClkTick))
                        g.FillEllipse(b, sn * R * 0.975f - dotR, cs * R * 0.975f - dotR, dotR * 2f, dotR * 2f);
                }
            }

            // цифры 1..12 — тонким шрифтом
            using (Font f = new Font(ThinFamily(), Math.Max(10f, d * 0.115f), FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sf = new StringFormat())
            using (SolidBrush b = new SolidBrush(ClkColor))
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                float rr = R * 0.80f;
                for (int h = 1; h <= 12; h++)
                {
                    double ang = h * 30 * Math.PI / 180.0;
                    g.DrawString(h.ToString(), f, b, new PointF((float)(Math.Sin(ang) * rr), (float)(-Math.Cos(ang) * rr)), sf);
                }
            }

            // стрелки: часовая и минутная — серые, секундная — тонкая красная
            double hAng = ((now.Hour % 12) + now.Minute / 60.0) * 30.0 * Math.PI / 180.0;
            double mAng = (now.Minute + now.Second / 60.0) * 6.0 * Math.PI / 180.0;
            double sAng = now.Second * 6.0 * Math.PI / 180.0;
            DrawHand(g, hAng, R * 0.50f, Math.Max(2.6f, R * 0.040f), R * 0.06f, ClkColor);
            DrawHand(g, mAng, R * 0.74f, Math.Max(1.8f, R * 0.026f), R * 0.08f, ClkColor);
            DrawHand(g, sAng, R * 0.86f, Math.Max(1.2f, R * 0.012f), R * 0.18f, ClkSec);

            using (SolidBrush b = new SolidBrush(ClkColor)) g.FillEllipse(b, -R * 0.028f, -R * 0.028f, R * 0.056f, R * 0.056f);
            g.ResetTransform();
        }

        void DrawHand(Graphics g, double ang, float len, float thick, float tail, Color col)
        {
            float sx = (float)Math.Sin(ang), sy = (float)(-Math.Cos(ang));
            using (Pen p = new Pen(col, thick))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                g.DrawLine(p, -sx * tail, -sy * tail, sx * len, sy * len);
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

    // ====================================================== часы обратного отсчёта
    // Маленькие цифровые часы обратного отсчёта на рабочем столе: остаток минут.
    // Фон полностью прозрачный (32-битный ARGB-слой через UpdateLayeredWindow) —
    // видны только тонкие цифры цвета подписи «до 05:11». Ни рамки, ни полоски прогресса.
    // Не забирают фокус, перетаскиваются мышью, позиция запоминается.
    // Режим — «поверх всех окон» или «только на рабочем столе» (переключается в настройках).
    class CountdownForm : Form
    {
        Settings st;
        Theme th;
        DateTime until;
        double leftSec;
        bool dragging, moved;
        Point downScreen, downLoc;
        Point restPos;           // последняя «нормальная» позиция (куда вернуть после сворачивания)
        IntPtr desktopParent = IntPtr.Zero;
        Rectangle pinR;          // кнопка-«булавка» в правом верхнем углу часов
        bool pinDown;

        public event EventHandler OpenRequested;
        public event EventHandler PinChanged;

        public CountdownForm(Settings s, Theme t)
        {
            st = s; th = t;
            Text = Loc.T("Таймер: отсчёт");
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.Black;
            Cursor = st.WidgetPinned ? Cursors.Hand : Cursors.SizeAll;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            IntPtr force = Handle;   // создаём окно, чтобы узнать DPI монитора
            float dpi = Dpi();
            Size = new Size((int)(120 * dpi), (int)(50 * dpi));
            PlaceDefault(dpi);
            restPos = Location;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_LAYERED
                cp.ExStyle |= 0x08000000 | 0x00000080 | 0x00080000;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0021) { m.Result = (IntPtr)3; return; } // WM_MOUSEACTIVATE -> MA_NOACTIVATE
            base.WndProc(ref m);
        }

        float Dpi()
        {
            try { uint d = Native.GetDpiForWindow(Handle); if (d >= 96) return d / 96f; } catch { }
            return 1f;
        }

        void PlaceDefault(float dpi)
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int x = wa.Right - Width - (int)(14 * dpi);
            int y = wa.Top + (int)(14 * dpi);
            if (st.WidgetX >= 0 && st.WidgetY >= 0)
            {
                Rectangle r = new Rectangle(st.WidgetX, st.WidgetY, Width, Height);
                foreach (Screen sc in Screen.AllScreens) if (sc.WorkingArea.IntersectsWith(r)) { x = st.WidgetX; y = st.WidgetY; break; }
            }
            Location = new Point(x, y);
        }

        public void SetTheme(Theme t) { th = t; Render(); }

        public void ShowTimer(int mins, DateTime deadline)
        {
            until = deadline;
            leftSec = Math.Max(0, (until - DateTime.Now).TotalSeconds);
            ApplyMode();
            if (!Visible) Show();
            Render();
            EnsureTopmost();
        }

        public void Refresh1()
        {
            leftSec = Math.Max(0, (until - DateTime.Now).TotalSeconds);
            Render();
        }

        // В режиме «поверх всех окон» периодически поднимаем часы на самый верх группы
        // topmost-окон: иначе другие всегда-сверху оверлеи (календари, часы, панели) их перекрывают.
        public void EnsureTopmost()
        {
            if (!st.WidgetTop || !IsHandleCreated || !Visible) return;
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        // Плавающее окно (перетаскивается мышью) или закреплено на одном месте
        public void ApplyInputMode()
        {
            Cursor = st.WidgetPinned ? Cursors.Hand : Cursors.SizeAll;
            if (st.WidgetPinned && dragging)
            {
                dragging = false; moved = false; Capture = false;
            }
        }

        // «Поверх всех окон» или «только на рабочем столе»
        public void ApplyMode()
        {
            if (st.WidgetTop)
            {
                DetachFromDesktop();
                TopMost = true;
            }
            else
            {
                TopMost = false;
                AttachToDesktop();
                if (desktopParent == IntPtr.Zero && IsHandleCreated && Visible)
                    Native.SetWindowPos(Handle, Native.HWND_BOTTOM, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            }
        }

        void AttachToDesktop()
        {
            if (desktopParent != IntPtr.Zero && Native.GetParent(Handle) == desktopParent) return;
            IntPtr workerw = Native.FindDesktopWorkerW();
            if (workerw == IntPtr.Zero) return;
            Point loc = Location; Size sz = Size;
            if (Native.SetParent(Handle, workerw) != IntPtr.Zero)
            {
                desktopParent = workerw;
                Native.SetWindowPos(Handle, IntPtr.Zero, loc.X, loc.Y, sz.Width, sz.Height, Native.SWP_NOACTIVATE | 0x0040);
            }
        }

        void DetachFromDesktop()
        {
            if (desktopParent == IntPtr.Zero) return;
            Rectangle b = Bounds;
            Native.SetParent(Handle, IntPtr.Zero);
            desktopParent = IntPtr.Zero;
            Bounds = b;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);

            // «Свернуть все окна» (Win+D / Win+M) и любое сворачивание не должны прятать часы:
            // сразу возвращаем их на прежнее место.
            if (WindowState == FormWindowState.Minimized)
            {
                Unminimize();
                return;
            }
            Render();
        }

        void Unminimize()
        {
            Native.ShowWindow(Handle, 4 /* SW_SHOWNOACTIVATE */);
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Location = restPos;
            EnsureTopmost();
            Render();
        }

        protected override void OnMove(EventArgs e)
        {
            base.OnMove(e);
            Render();
        }
        protected override void OnPaint(PaintEventArgs e) { Render(); }
        protected override void OnPaintBackground(PaintEventArgs e) { }

        // Рисуем сразу в 32-битный слой: фон alpha = 0 (полная прозрачность), только текст
        void Render()
        {
            if (IsDisposed || !IsHandleCreated) return;
            float dpi = Dpi();
            int W = Width, H = Height;
            if (W <= 0 || H <= 0) return;

            using (Bitmap bmp = new Bitmap(W, H, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAlias;
                    g.Clear(Color.FromArgb(0, 0, 0, 0));

                    // почти невидимая подложка (alpha 10 из 255): ловит мышь по всей площади,
                    // чтобы часы можно было тащить и кликать в любом месте
                    using (GraphicsPath p = BlackoutForm.Round(new Rectangle(0, 0, W, H), 13 * dpi))
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(1, 255, 255, 255))) g.FillPath(b, p);

                    int minsLeft = (int)Math.Ceiling(leftSec / 60.0);   // только минуты, без секунд

                    using (Font fMain = new Font("Segoe UI", 20 * dpi, FontStyle.Regular, GraphicsUnit.Pixel))
                    using (Font fSub = new Font("Segoe UI", 10.5f * dpi, FontStyle.Regular, GraphicsUnit.Pixel))
                    using (StringFormat sf = new StringFormat())
                    using (SolidBrush bMain = new SolidBrush(Color.FromArgb(235, th.Muted)))
                    using (SolidBrush bSub = new SolidBrush(Color.FromArgb(205, th.Muted)))
                    {
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        sf.FormatFlags = StringFormatFlags.NoWrap;
                        g.DrawString(minsLeft + Loc.T(" мин"), fMain, bMain, new RectangleF(0, 2 * dpi, W - 12 * dpi, 28 * dpi), sf);
                        g.DrawString(Loc.T("до ") + until.ToString("HH:mm"), fSub, bSub, new RectangleF(0, 28 * dpi, W - 12 * dpi, 16 * dpi), sf);
                    }

                    // булавка «закрепить / открепить» в правом верхнем углу часов
                    pinR = new Rectangle(W - (int)(21 * dpi), (int)(3 * dpi), (int)(18 * dpi), (int)(18 * dpi));
                    DrawPin(g, pinR);
                }

                IntPtr screenDc = Native.GetDC(IntPtr.Zero);
                IntPtr memDc = Native.CreateCompatibleDC(screenDc);
                IntPtr hBmp = bmp.GetHbitmap(Color.FromArgb(0));
                IntPtr old = Native.SelectObject(memDc, hBmp);

                Native.POINT dst = new Native.POINT(); dst.X = Left; dst.Y = Top;
                Native.SIZE sz = new Native.SIZE(); sz.CX = W; sz.CY = H;
                Native.POINT src = new Native.POINT();
                Native.BLENDFUNCTION blend = new Native.BLENDFUNCTION();
                blend.BlendOp = 0; blend.BlendFlags = 0; blend.SourceConstantAlpha = 255; blend.AlphaFormat = 1; // AC_SRC_ALPHA
                Native.UpdateLayeredWindow(Handle, screenDc, ref dst, ref sz, memDc, ref src, 0, ref blend, 2 /* ULW_ALPHA */);

                Native.SelectObject(memDc, old);
                Native.DeleteObject(hBmp);
                Native.DeleteDC(memDc);
                Native.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        // Булавка: залитая — часы закреплены на месте, контур — плавающее окно
        void DrawPin(Graphics g, Rectangle r)
        {
            float s = r.Width;
            float cx = r.X + s * 0.5f;
            float top = r.Y;
            bool on = st.WidgetPinned;
            Color col = on ? th.Accent : th.Muted;
            using (Pen pen = new Pen(col, Math.Max(1.2f, s * 0.085f)))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                // игла
                g.DrawLine(pen, cx, top + s * 0.54f, cx, top + s * 0.98f);
                // головка
                RectangleF head = new RectangleF(cx - s * 0.30f, top + s * 0.05f, s * 0.60f, s * 0.46f);
                using (GraphicsPath hp = BlackoutForm.Round(Rectangle.Round(head), s * 0.16f))
                {
                    if (on) { using (SolidBrush b = new SolidBrush(col)) g.FillPath(b, hp); }
                    else g.DrawPath(pen, hp);
                }
                // поясок
                g.DrawLine(pen, cx - s * 0.36f, top + s * 0.54f, cx + s * 0.36f, top + s * 0.54f);
            }
        }

        void TogglePin()
        {
            st.WidgetPinned = !st.WidgetPinned;
            st.Save();
            ApplyInputMode();
            Render();
            if (PinChanged != null) PinChanged(this, EventArgs.Empty);
        }

        // --- мышь: перетаскивание, клик — открыть окно таймера, клик по булавке — закрепить/открепить
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (pinR.Contains(e.Location)) { pinDown = true; return; }
                dragging = true; moved = false;
                downScreen = Cursor.Position; downLoc = Location;
                Capture = true;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging && !st.WidgetPinned)   // закреплённые часы не двигаются
            {
                Point cur = Cursor.Position;
                int dx = cur.X - downScreen.X, dy = cur.Y - downScreen.Y;
                if (!moved && (Math.Abs(dx) > 3 || Math.Abs(dy) > 3)) moved = true;
                if (moved) Location = new Point(downLoc.X + dx, downLoc.Y + dy);
            }
            Cursor c = (pinR.Contains(e.Location) || st.WidgetPinned) ? Cursors.Hand : Cursors.SizeAll;
            if (Cursor != c) Cursor = c;
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (pinDown)
                {
                    pinDown = false;
                    if (pinR.Contains(e.Location)) TogglePin();
                    return;
                }
                if (dragging)
                {
                    dragging = false;
                    Capture = false;
                    if (moved) { restPos = Location; st.WidgetX = Left; st.WidgetY = Top; st.Save(); }
                    else if (OpenRequested != null) OpenRequested(this, EventArgs.Empty);
                }
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture && dragging)
            {
                dragging = false;
                if (moved) { restPos = Location; st.WidgetX = Left; st.WidgetY = Top; st.Save(); }
            }
            base.OnMouseCaptureChanged(e);
        }
    }
    // ================================================================ главное окно

    // ------------------------------------------------------------------ окно рекламы
    // Маленькое безрамочное окно на рабочем столе — второй рекламный слот (первый — блок в настройках).
    class AdForm : Form
    {
        MainForm owner;
        bool hover;
        bool dragging;
        Point dragOffset;
        float k = 1f;

        public AdForm(MainForm o)
        {
            owner = o;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Text = Loc.T("Реклама");
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            try { float d = DeviceDpi / 96f; if (d >= 1f) k = d; } catch { }
            Size = new Size((int)(250 * k), (int)(58 * k));
            int x = owner.AdWinXVal(), y = owner.AdWinYVal();
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            if (x < -1000 || y < -1000 || x > wa.Right || y > wa.Bottom)
            {
                x = wa.Right - Width - (int)(14 * k);
                y = wa.Bottom - Height - (int)(14 * k);
            }
            Location = new Point(x, y);
            Cursor = Cursors.Hand;
            ContextMenuStrip cm = new ContextMenuStrip();
            cm.Items.Add(Loc.T("Открыть рекламу")).Click += delegate { owner.AdClickPublic(); };
            cm.Items.Add(Loc.T("Скрыть окно")).Click += delegate { owner.AdWinClose(); };
            ContextMenuStrip = cm;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            Theme t = owner.ThemeNow();
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath p = BlackoutForm.Round(r, 10f * k))
            {
                using (SolidBrush b = new SolidBrush(hover ? t.BtnHover : t.Btn)) g.FillPath(b, p);
                using (Pen pen = new Pen(t.Border, 1.3f)) g.DrawPath(pen, p);
            }
            using (Font f1 = new Font("Segoe UI", 8.5f * k, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font f2 = new Font("Segoe UI", 12.5f * k, FontStyle.Regular, GraphicsUnit.Pixel))
            using (SolidBrush mb = new SolidBrush(t.Muted))
            using (SolidBrush tb = new SolidBrush(t.Text))
            {
                g.DrawString(Loc.T("РЕКЛАМА · клик — открыть"), f1, mb, (float)(12 * k), (float)(6 * k));
                string txt = owner.AdTextPublic();
                if (txt.Length == 0) txt = Loc.T("Здесь может быть ваша реклама");
                RectangleF tr = new RectangleF((float)(12 * k), (float)(20 * k), Width - (float)(24 * k), Height - (float)(26 * k));
                StringFormat sf = new StringFormat();
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(txt, f2, tb, tr, sf);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { dragging = true; dragOffset = e.Location; Capture = true; }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging)
            {
                Point scr = PointToScreen(e.Location);
                Location = new Point(scr.X - dragOffset.X, scr.Y - dragOffset.Y);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && dragging)
            {
                dragging = false;
                Capture = false;
                bool moved = Math.Abs(e.Location.X - dragOffset.X) + Math.Abs(e.Location.Y - dragOffset.Y) > 4;
                if (moved) owner.AdPositionSave(Left, Top);
                else owner.AdClickPublic();
            }
            base.OnMouseUp(e);
        }
    }

    class MainForm : Form
    {
        Settings st = Settings.Load();
        static string AutoLang() { return System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? "ru" : "en"; }
        Theme th;

        NotifyIcon tray;
        ContextMenuStrip trayMenu;
        ToolStripMenuItem miStop;

        System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();
        DateTime deadline;
        bool running;
        int lastMinute = -1;
        int runMinutes;
        bool paused;
        TimeSpan pausedLeft;

        bool settingsOpen;
        bool exiting;
        bool balloonShown;

        BlackoutForm blackout;
        CountdownForm widget;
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
        const int ID_SIG_PREV = 940, ID_SIG_NEXT = 941, ID_SIG_PLAY = 942, ID_WIDGET = 943;
        const int ID_WMODE_TOPMOST = 944, ID_WMODE_DESKTOP = 945;
        const int ID_WMOVE_FLOAT = 947, ID_WMOVE_PIN = 948;
        const int ID_AD = 946;
        const int ID_CUSTOM = 950, ID_PAUSE = 951, ID_VOLUME = 952, ID_SNDFILE = 953, ID_MAIL = 954, ID_LANG0 = 955, ID_LANG1 = 956;
        const int HOTKEY_ID = 0x5254, WM_HOTKEY = 0x0312;

        public MainForm()
        {
            th = Theme.Get(st.Light);

            Text = Loc.T("Таймер отдыха");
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
            if (st.Hotkey) { try { Native.RegisterHotKey(Handle, HOTKEY_ID, 0x0003 /* Ctrl+Alt */, 0x52 /* R */); } catch { } }
            UpdateAdWindow();

            tick.Interval = 1000;
            tick.Tick += Tick_Tick;

            if (st.Mode == 2) AttachToDesktop(); else TopMost = st.Mode == 1;

            string[] args = Environment.GetCommandLineArgs();
            bool startHidden = false;
            foreach (string a in args)
            {
                string l = a.ToLowerInvariant();
                if (l == "/min") startHidden = true;
                if (l == "/settings") { settingsOpen = true; EnsureSettingsHeight(); }
                if (l == "/shot")
                {
                    string file = "blackout.png";
                    for (int k = 0; k < args.Length - 1; k++) if (args[k].ToLowerInvariant() == "/shot") file = args[k + 1];
                    using (BlackoutForm bf = new BlackoutForm()) bf.RenderToFile(file);
                    Environment.Exit(0);
                }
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
            ToolStripMenuItem miOpen = new ToolStripMenuItem(Loc.T("Открыть"));
            miOpen.Click += delegate { ShowFromTray(); };
            miStop = new ToolStripMenuItem(Loc.T("Остановить таймер"));
            miStop.Enabled = false;
            miStop.Click += delegate { CancelTimer(); };
            ToolStripMenuItem miSet = new ToolStripMenuItem(Loc.T("Настройки"));
            miSet.Click += delegate { ShowFromTray(); settingsOpen = true; EnsureSettingsHeight(); Invalidate(); };
            ToolStripMenuItem miExit = new ToolStripMenuItem(Loc.T("Выход"));
            miExit.Click += delegate { ExitApp(); };
            trayMenu.Items.AddRange(new ToolStripItem[] { miOpen, miStop, new ToolStripSeparator(), miSet, new ToolStripSeparator(), miExit });

            tray = new NotifyIcon();
            tray.Icon = Icon;
            tray.Text = Loc.T("Таймер отдыха");
            tray.ContextMenuStrip = trayMenu;
            tray.Visible = true;
            tray.MouseClick += delegate(object o, MouseEventArgs me)
            {
                if (me.Button == MouseButtons.Left)
                {
                    if (Visible) HideToTray(); else ShowFromTray();
                }
            };
            // клик по «облачку» открывает окно только когда таймер НЕ идёт (итоговое облачко),
            // иначе после нажатия «30 минут» клик по подсказке снова вытаскивал окно из трея
            tray.BalloonTipClicked += delegate { if (blackout == null && !running) ShowFromTray(); };
        }

        // ---------------------------------------------------------------- статистика перерывов
        // Файл %APPDATA%\RestTimer\stats.log: одна строка на завершённый перерыв «ГГГГ-ММ-ДД ЧЧ:ММ<таб>минут»
        static string StatsFile()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"RestTimer\stats.log");
        }

        void StatsAdd(int minutes)
        {
            try
            {
                string f = StatsFile();
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "\t" + minutes + "\r\n", Encoding.UTF8);
            }
            catch { }
        }

        void StatsCounts(out int today, out int week)
        {
            today = 0; week = 0;
            try
            {
                string f = StatsFile();
                if (!File.Exists(f)) return;
                DateTime t0 = DateTime.Today, w0 = t0.AddDays(-6);
                foreach (string ln in File.ReadAllLines(f, Encoding.UTF8))
                {
                    if (ln.Length < 10) continue;
                    DateTime d;
                    if (!DateTime.TryParseExact(ln.Substring(0, 10), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out d)) continue;
                    if (d == t0) today++;
                    if (d >= w0 && d <= t0) week++;
                }
            }
            catch { }
        }

        // ---------------------------------------------------------------- реклама
        // Креативы: ad1=текст|ссылка, ad2=... (до 9). Показывается один в сутки, по кругу.
        bool adShownCounted;
        AdForm adWin;

        // --- доступ для маленького рекламного окна
        public string AdTextPublic() { return AdTextNow(); }
        public Theme ThemeNow() { return th; }
        public int AdWinXVal() { return st.AdWinX; }
        public int AdWinYVal() { return st.AdWinY; }
        public void AdPositionSave(int x, int y) { st.AdWinX = x; st.AdWinY = y; st.Save(); }
        public void AdWinClose() { st.AdWin = false; st.Save(); if (adWin != null) adWin.Hide(); }
        public void AdClickPublic()
        {
            string adU = AdUrlWithUtm(AdUrlNow());
            if (adU.Length > 0) { AdHit("click"); try { Process.Start(adU); } catch { } }
        }

        // показать/скрыть маленькое рекламное окно (второй рекламный слот)
        public void UpdateAdWindow()
        {
            try
            {
                bool on = st.AdEnabled && st.AdWin && blackout == null;
                if (on)
                {
                    if (adWin == null) { adWin = new AdForm(this); }
                    if (!adWin.Visible) adWin.Show();
                    adWin.Invalidate();
                }
                else if (adWin != null && adWin.Visible) adWin.Hide();
            }
            catch { }
        }

        int AdIndex()
        {
            if (st.Ads == null || st.Ads.Count == 0) return -1;
            int d = DateTime.Today.DayOfYear + DateTime.Today.Year * 365;
            return ((d % st.Ads.Count) + st.Ads.Count) % st.Ads.Count;
        }

        string AdParts(int idx, out string url)
        {
            url = "";
            if (idx < 0 || idx >= st.Ads.Count) return "";
            string line = st.Ads[idx] ?? "";
            int bar = line.LastIndexOf('|');
            if (bar < 0) { url = st.AdLink; return line.Trim(); }
            url = line.Substring(bar + 1).Trim();
            return line.Substring(0, bar).Trim();
        }

        string AdTextNow() { string u; string tx = AdParts(AdIndex(), out u); return Loc.T(tx); }
        string AdUrlNow() { string u; AdParts(AdIndex(), out u); return u; }

        string AdUrlWithUtm(string url)
        {
            if (url.Length == 0) return url;
            string utm = "utm_source=resttimer&utm_medium=app" + (st.AdKey.Length > 0 ? "&utm_content=" + Uri.EscapeDataString(st.AdKey) : "");
            return url + (url.IndexOf('?') >= 0 ? "&" : "?") + utm;
        }

        // статистика показов и кликов: %APPDATA%\RestTimer\adstats.log (одна строка на событие)
        void AdHit(string what)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RestTimer");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "adstats.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\t" + what + "\tad" + (AdIndex() + 1) + "\r\n", Encoding.UTF8);
            }
            catch { }
        }

        public void NotifyTrayTip()
        {
            try { tray.ShowBalloonTip(2500, Loc.T("Таймер отдыха"), Loc.T("Я в трее. Клик по значку — открыть, правый клик — меню."), ToolTipIcon.Info); } catch { }
        }

        void UpdateTray()
        {
            if (running)
            {
                TimeSpan left = paused ? pausedLeft : (deadline - DateTime.Now);
                int m = (int)Math.Ceiling(Math.Max(0, left.TotalSeconds) / 60.0);
                string s = paused ? (Loc.T("Пауза · осталось ") + m + Loc.T(" мин")) : (Loc.T("Отдых через ") + m + Loc.T(" мин"));
                tray.Text = s.Length > 62 ? s.Substring(0, 62) : s;
                miStop.Enabled = true;
                miStop.Text = Loc.T("Остановить таймер (") + m + Loc.T(" мин)");
            }
            else
            {
                tray.Text = Loc.T("Таймер отдыха");
                miStop.Enabled = false;
                miStop.Text = Loc.T("Остановить таймер");
            }
        }

        // ---------------------------------------------------------------- таймер
        void StartTimer(int minutes)
        {
            running = true;
            paused = false;
            pausedLeft = TimeSpan.Zero;
            runMinutes = minutes;
            deadline = DateTime.Now.AddMinutes(minutes);
            lastMinute = -1;
            tick.Interval = 1000;
            tick.Start();
            UpdateTray();
            HideToTray();
            ShowWidget();     // маленькие цифровые часы обратного отсчёта на рабочем столе
            try
            {
                tray.ShowBalloonTip(3000, Loc.T("Таймер на ") + minutes + Loc.T(" минут"),
                    Loc.T("Экран погаснет через ") + minutes + Loc.T(" минут, ваши файлы не затронуты, все работы сохранены.\nЯ спрячусь в трее"), ToolTipIcon.Info);
            }
            catch { }
            Recalc();
            if (Visible) Invalidate();
            // страховка: если окно почему-то осталось видимым после нажатия — прячем в трей
            try { BeginInvoke((MethodInvoker)delegate { if (running && !settingsOpen && Visible) HideToTray(); }); } catch { }
        }

        void TogglePause()
        {
            if (!running) return;
            if (!paused)
            {
                paused = true;
                pausedLeft = deadline - DateTime.Now;
                if (pausedLeft < TimeSpan.Zero) pausedLeft = TimeSpan.Zero;
                tick.Stop();
                HideWidget();
            }
            else
            {
                paused = false;
                deadline = DateTime.Now + pausedLeft;
                tick.Start();
                ShowWidget();
            }
            UpdateTray();
            if (Visible) Invalidate();
        }

        void CancelTimer()
        {
            paused = false;
            pausedLeft = TimeSpan.Zero;
            running = false;
            tick.Stop();
            UpdateTray();
            HideWidget();
            Recalc();
            if (Visible) Invalidate();
        }

        // ---------------------------------------------- часы обратного отсчёта
        void ShowWidget()
        {
            if (!st.Widget || !running) return;
            if (widget == null)
            {
                widget = new CountdownForm(st, Theme.Get(st.Light));
                widget.OpenRequested += delegate { ShowFromTray(); };
                widget.PinChanged += delegate { if (Visible) Invalidate(); };
            }
            widget.ShowTimer(runMinutes, deadline);
        }

        void HideWidget()
        {
            if (widget != null && widget.Visible) widget.Hide();
        }

        void RefreshWidget()
        {
            if (widget != null && widget.Visible) widget.Refresh1();
        }

        void Tick_Tick(object sender, EventArgs e)
        {
            if (!running) { tick.Stop(); return; }
            if (widget != null && widget.Visible) widget.EnsureTopmost();   // не даём другим оверлеям перекрыть часы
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
                RefreshWidget();
                if (Visible) Invalidate();
            }
        }

        void OnTimeUp()
        {
            running = false;
            StatsAdd(runMinutes);
            lastMinute = -1;
            tick.Stop();
            UpdateTray();

            HideWidget();
            if (st.Sound) Signals.Play(st.Signal, st.SoundVolume, st.SoundFile);

            if (st.MinimizeOthers) MinimizeOtherWindows();
            HideToTray();
            ShowBlackout();
        }

        // ---------------------------------------------------- затемнение экрана
        void ShowBlackout()
        {
            if (blackout != null) return;
            blackout = new BlackoutForm();
            blackout.Wake += delegate { EndBlackout(); };
            if (adWin != null) adWin.Hide();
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
            UpdateAdWindow();
            UpdateTray();
            Recalc();
            if (Visible) Invalidate();
            try { tray.ShowBalloonTip(3000, Loc.T("Экран включён"), Loc.T("Окна восстановлены. Таймер готов к следующему запуску."), ToolTipIcon.Info); } catch { }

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
            Signals.Stop();
            if (widget != null) { try { widget.Close(); widget.Dispose(); } catch { } widget = null; }
            if (adWin != null) { try { adWin.Close(); adWin.Dispose(); } catch { } adWin = null; }
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            try { Native.UnregisterHotKey(Handle, HOTKEY_ID); } catch { }
            Close();
            Application.Exit();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // при выключении/перезагрузке Windows и закрытии из Диспетчера задач не мешаем — тихо выходим
            if (!exiting && e.CloseReason == CloseReason.WindowsShutDown)
            {
                exiting = true;
                tick.Stop();
                Signals.Stop();
                if (widget != null) { try { widget.Dispose(); } catch { } widget = null; }
                if (tray != null) { try { tray.Visible = false; } catch { } }
            }
            if (!exiting)
            {
                // клик по «X» (Alt+F4) — просто прячемся в трей
                e.Cancel = true;
                HideToTray();
                if (!balloonShown)
                {
                    balloonShown = true;
                    try { tray.ShowBalloonTip(2500, Loc.T("Таймер отдыха"), Loc.T("Я в трее. Клик по значку — открыть, правый клик — меню."), ToolTipIcon.Info); } catch { }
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
            if (m.Msg == WM_HOTKEY)
            {
                if (m.WParam.ToInt32() == HOTKEY_ID && !running) StartTimer(st.HotkeyMinutes > 0 ? st.HotkeyMinutes : 45);
                return;
            }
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

        // диалог «Своё…»: сколько минут
        int AskMinutes()
        {
            using (Form dlg = new Form())
            {
                dlg.Text = Loc.T("Своё время");
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.StartPosition = FormStartPosition.CenterScreen;
                dlg.MinimizeBox = false; dlg.MaximizeBox = false; dlg.ShowInTaskbar = false;
                dlg.ClientSize = new Size(270, 122);
                dlg.BackColor = th.Bg; dlg.ForeColor = th.Text;
                dlg.TopMost = true;
                Label lb = new Label();
                lb.Text = Loc.T("Через сколько напомнить, минут:"); lb.ForeColor = th.Text; lb.BackColor = Color.Transparent;
                lb.Bounds = new Rectangle(14, 12, 244, 20);
                NumericUpDown num = new NumericUpDown();
                num.Minimum = 1; num.Maximum = 600; num.Value = Math.Max(1, Math.Min(600, st.CustomMinutes));
                num.Bounds = new Rectangle(14, 42, 96, 26);
                Button ok = new Button(); ok.Text = Loc.T("Запустить"); ok.DialogResult = DialogResult.OK;
                ok.Bounds = new Rectangle(14, 82, 118, 28);
                Button cancel = new Button(); cancel.Text = Loc.T("Отмена"); cancel.DialogResult = DialogResult.Cancel;
                cancel.Bounds = new Rectangle(138, 82, 118, 28);
                dlg.AcceptButton = ok; dlg.CancelButton = cancel;
                dlg.Controls.AddRange(new Control[] { lb, num, ok, cancel });
                if (dlg.ShowDialog(this) == DialogResult.OK) return (int)num.Value;
                return 0;
            }
        }

        void HandleClick(int id)
        {
            if (id == 30 || id == 45 || id == 60) { StartTimer(id); return; }
            switch (id)
            {
                case ID_GEAR: settingsOpen = true; EnsureSettingsHeight(); Invalidate(); break;
                case ID_BACK: settingsOpen = false; adShownCounted = false; Invalidate(); break;
                case ID_CANCEL: CancelTimer(); break;
                case ID_HIDE: HideToTray(); break;
                case ID_MAIL:
                    try { Process.Start("mailto:963.sap@gmail.com?subject=" + Uri.EscapeDataString(Loc.T("Таймер отдыха"))); } catch { }
                    break;
                case ID_PAUSE: TogglePause(); break;
                case ID_VOLUME:
                    {
                        int[] steps = new int[] { 20, 40, 60, 80, 100 };
                        int next = steps[0];   // после 100% — снова 20%
                        for (int i = 0; i < steps.Length; i++) if (steps[i] > st.SoundVolume) { next = steps[i]; break; }
                        st.SoundVolume = next; st.Save();
                        Signals.Play(st.Signal, st.SoundVolume, st.SoundFile);
                        Invalidate();
                        break;
                    }
                case ID_SNDFILE:
                    {
                        if (st.SoundFile.Length > 0) { st.SoundFile = ""; st.Save(); Invalidate(); break; }
                        using (OpenFileDialog ofd = new OpenFileDialog())
                        {
                            ofd.Filter = Loc.T("Звук WAV (*.wav)|*.wav");
                            ofd.Title = Loc.T("Выберите свой звук (wav)");
                            if (ofd.ShowDialog(this) == DialogResult.OK) { st.SoundFile = ofd.FileName; st.Save(); Signals.Play(st.Signal, st.SoundVolume, st.SoundFile); Invalidate(); }
                        }
                        break;
                    }
                case ID_CUSTOM:
                    {
                        int m = AskMinutes();
                        if (m > 0) { st.CustomMinutes = m; st.Save(); StartTimer(m); }
                        break;
                    }
                case ID_LANG0: st.Lang = "ru"; Loc.En = false; st.Save(); UpdateTray(); Invalidate(); break;
                case ID_LANG1: st.Lang = "en"; Loc.En = true; st.Save(); UpdateTray(); Invalidate(); break;
                case ID_THEME0: st.Light = false; ApplyTheme(); break;
                case ID_THEME1: st.Light = true; ApplyTheme(); break;
                case ID_MODE0: st.Mode = 0; ApplyMode(); break;
                case ID_MODE1: st.Mode = 1; ApplyMode(); break;
                case ID_MODE2: st.Mode = 2; ApplyMode(); break;
                case ID_SOUND: st.Sound = !st.Sound; st.Save(); Invalidate(); break;
                case ID_MIN: st.MinimizeOthers = !st.MinimizeOthers; st.Save(); Invalidate(); break;
                case ID_MONOFF: st.MonitorOff = !st.MonitorOff; st.Save(); Invalidate(); break;
                case ID_AUTOSTART: st.AutoStart = !st.AutoStart; ApplyAutoStart(); st.Save(); Invalidate(); break;
                case ID_SIG_PREV: st.Signal = (st.Signal + Signals.Names.Length - 1) % Signals.Names.Length; st.Save(); Signals.Play(st.Signal, st.SoundVolume, st.SoundFile); Invalidate(); break;
                case ID_SIG_NEXT: st.Signal = (st.Signal + 1) % Signals.Names.Length; st.Save(); Signals.Play(st.Signal, st.SoundVolume, st.SoundFile); Invalidate(); break;
                case ID_SIG_PLAY: Signals.Play(st.Signal, st.SoundVolume, st.SoundFile); break;
                case ID_WIDGET:
                    st.Widget = !st.Widget; st.Save(); Invalidate();
                    if (!st.Widget) HideWidget(); else ShowWidget();
                    break;
                case ID_AD:
                    {
                        string adU = AdUrlWithUtm(AdUrlNow());
                        if (adU.Length > 0) { AdHit("click"); try { Process.Start(adU); } catch { } }
                        break;
                    }
                case ID_WMOVE_FLOAT: st.WidgetPinned = false; st.Save(); if (widget != null) widget.ApplyInputMode(); Invalidate(); break;
                case ID_WMOVE_PIN: st.WidgetPinned = true; st.Save(); if (widget != null) widget.ApplyInputMode(); Invalidate(); break;
                case ID_WMODE_TOPMOST: st.WidgetTop = true; st.Save(); if (widget != null) widget.ApplyMode(); Invalidate(); break;
                case ID_WMODE_DESKTOP: st.WidgetTop = false; st.Save(); if (widget != null) widget.ApplyMode(); Invalidate(); break;
            }
        }

        void ApplyTheme()
        {
            st.Save();
            th = Theme.Get(st.Light);
            BackColor = th.Bg;
            if (widget != null) widget.SetTheme(th);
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
                R = r, Id = mins, Text = mins + Loc.T(" минут"),
                FontPx = Math.Min(r.Height * 0.34f, 26 * s),
                Fill = th.Accent, Hover = th.AccentHover, TextColor = Color.White,
                Radius = Math.Min(r.Height * 0.3f, 16 * s), Bold = true
            };
        }

        // тонкая кнопка (тот же стиль, что и остальные, только ниже)
        Hot ThinHot(Rectangle r, float s, string text, int id)
        {
            return new Hot
            {
                R = r, Id = id, Text = text,
                FontPx = Math.Min(r.Height * 0.42f, 13 * s), Bold = true,
                Fill = th.Btn, Hover = th.BtnHover, TextColor = th.Text, Border = th.Border,
                Radius = Math.Min(r.Height * 0.3f, 10 * s)
            };
        }

        void PaintTimer(Graphics g, float s, int pad)
        {
            int W = ClientSize.Width, H = ClientSize.Height;
            bool land = W > H * 1.45f;
            int headH = (int)(26 * s);

            DrawStr(g, Loc.T("Таймер отдыха"), F(16 * s, true), th.Text, new Rectangle(pad, pad - (int)(2 * s), W - pad * 2 - (int)(40 * s), headH), StringAlignment.Near, StringAlignment.Center, false);

            int gs = (int)(30 * s);
            hits.Add(new Hot { R = new Rectangle(W - pad - gs, pad - (int)(2 * s), gs, gs), Id = ID_GEAR, Gear = true });

            int top = pad + (int)(36 * s);
            int hintH = (int)(34 * s);
            int bottom = H - pad - hintH;
            if (bottom - top < 60) bottom = top + 60;

            // полоса рекламы внизу главного экрана (admain=1) — тонкая, как кнопки «Свернуть в трей»
            string adLine = (!running && st.AdEnabled && st.AdOnMain) ? AdTextNow() : "";
            bool adBar = adLine.Trim().Length > 0;

            if (!running)
            {
                int[] mins = new int[] { 30, 45, 60 };
                int gap = (int)(12 * s);                                // единый зазор между всеми кнопками
                int smallH = Math.Max((int)(24 * s), (int)(30 * s));    // тонкие кнопки и полоса рекламы
                int adTotal = adBar ? (smallH + gap) : 0;
                int bBottom = H - pad - adTotal;                        // низ области кнопок
                int avail = bBottom - top;
                if (land)
                {
                    int bw = (W - pad * 2 - gap * 2) / 3;
                    int bh = Math.Min((int)(96 * s), Math.Max((int)(40 * s), (int)((avail - smallH - gap) * 0.72f)));
                    if (bh + gap + smallH > avail) bh = Math.Max((int)(24 * s), avail - gap - smallH);
                    int totalH = bh + gap + smallH;
                    int y = top + Math.Max(0, (avail - totalH) / 2);
                    for (int i = 0; i < 3; i++)
                        hits.Add(DurationHot(new Rectangle(pad + i * (bw + gap), y, bw, bh), mins[i], s));
                    int twL = (W - pad * 2 - gap) / 2;
                    hits.Add(ThinHot(new Rectangle(pad, y + bh + gap, twL, smallH), s, Loc.T("Своё время"), ID_CUSTOM));
                    hits.Add(ThinHot(new Rectangle(pad + twL + gap, y + bh + gap, W - pad * 2 - twL - gap, smallH), s, Loc.T("Свернуть в трей"), ID_HIDE));
                    if (adBar) { Hot adH = ThinHot(new Rectangle(pad, y + bh + gap + smallH + gap, W - pad * 2, smallH), s, adLine, ID_AD); adH.FontPx = Math.Min(smallH * 0.24f, 7f * s); hits.Add(adH); }
                }
                else
                {
                    int bh = Math.Min(Math.Max((avail - gap * 3 - smallH) / 3, (int)(40 * s)), (int)(96 * s));
                    int total = bh * 3 + gap * 3 + smallH;
                    int y = top + Math.Max(0, (avail - total) / 2);
                    for (int i = 0; i < 3; i++)
                        hits.Add(DurationHot(new Rectangle(pad, y + i * (bh + gap), W - pad * 2, bh), mins[i], s));
                    int twP = (W - pad * 2 - gap) / 2;
                    hits.Add(ThinHot(new Rectangle(pad, y + 3 * (bh + gap), twP, smallH), s, Loc.T("Своё время"), ID_CUSTOM));
                    hits.Add(ThinHot(new Rectangle(pad + twP + gap, y + 3 * (bh + gap), W - pad * 2 - twP - gap, smallH), s, Loc.T("Свернуть в трей"), ID_HIDE));
                    if (adBar) { Hot adH = ThinHot(new Rectangle(pad, y + 3 * (bh + gap) + smallH + gap, W - pad * 2, smallH), s, adLine, ID_AD); adH.FontPx = Math.Min(smallH * 0.24f, 7f * s); hits.Add(adH); }
                }
            }
            else
            {
                int bh = (int)(44 * s);
                int gap = (int)(10 * s);
                int by = bottom - bh;
                string pauseText = paused ? Loc.T("Продолжить") : Loc.T("Пауза");
                if (land)
                {
                    int bw = (W - pad * 2 - gap * 2) / 3;
                    hits.Add(new Hot { R = new Rectangle(pad, by, bw, bh), Id = ID_CANCEL, Text = Loc.T("Отменить"), FontPx = 14 * s, Bold = true, Fill = th.Btn, Hover = th.BtnHover, TextColor = th.Danger, Border = th.Danger, Radius = Math.Min(bh * 0.3f, 14 * s) });
                    hits.Add(new Hot { R = new Rectangle(pad + bw + gap, by, bw, bh), Id = ID_PAUSE, Text = pauseText, FontPx = 14 * s, Bold = true, Fill = th.Accent, Hover = th.AccentHover, TextColor = Color.White, Border = th.Accent, Radius = Math.Min(bh * 0.3f, 14 * s) });
                    hits.Add(new Hot { R = new Rectangle(pad + 2 * (bw + gap), by, bw, bh), Id = ID_HIDE, Text = Loc.T("В трей"), FontPx = 14 * s, Bold = true, Fill = th.Btn, Hover = th.BtnHover, TextColor = th.Text, Border = th.Border, Radius = Math.Min(bh * 0.3f, 14 * s) });
                }
                else
                {
                    hits.Add(new Hot { R = new Rectangle(pad, by, W - pad * 2, bh), Id = ID_CANCEL, Text = Loc.T("Отменить"), FontPx = 14 * s, Bold = true, Fill = th.Btn, Hover = th.BtnHover, TextColor = th.Danger, Border = th.Danger, Radius = Math.Min(bh * 0.3f, 14 * s) });
                    hits.Add(new Hot { R = new Rectangle(pad, by - gap - bh, W - pad * 2, bh), Id = ID_PAUSE, Text = pauseText, FontPx = 14 * s, Bold = true, Fill = th.Accent, Hover = th.AccentHover, TextColor = Color.White, Border = th.Accent, Radius = Math.Min(bh * 0.3f, 14 * s) });
                    hits.Add(new Hot { R = new Rectangle(pad, by - 2 * (gap + bh), W - pad * 2, bh), Id = ID_HIDE, Text = Loc.T("Свернуть в трей"), FontPx = 14 * s, Bold = true, Fill = th.Btn, Hover = th.BtnHover, TextColor = th.Text, Border = th.Border, Radius = Math.Min(bh * 0.3f, 14 * s) });
                }

                int areaTop = top;
                int areaBottom = (land ? by : by - 2 * (gap + bh)) - (int)(6 * s);
                if (areaBottom - areaTop < 40) areaBottom = areaTop + 40;
                int subH = (int)(22 * s);

                TimeSpan left = paused ? pausedLeft : (deadline - DateTime.Now); if (left < TimeSpan.Zero) left = TimeSpan.Zero;
                int minsLeft = (int)Math.Ceiling(left.TotalSeconds / 60.0);   // только минуты, без секунд

                string big = paused ? Loc.T("Пауза") : minsLeft + Loc.T(" мин");
                float px = Math.Max(20f, (areaBottom - areaTop - subH) * 0.86f);
                Font bf = F(px, true);
                SizeF ms = g.MeasureString(big, bf);
                float maxW = W - pad * 2;
                if (ms.Width > maxW) { px *= maxW / ms.Width; bf = F(px, true); }
                Rectangle numR = new Rectangle(pad, areaTop, W - pad * 2, areaBottom - areaTop - subH);
                DrawStr(g, big, bf, th.Text, numR, StringAlignment.Center, StringAlignment.Center, false);

                string sub = paused ? (Loc.T("осталось ") + minsLeft + Loc.T(" мин")) : (Loc.T("до ") + deadline.ToString("HH:mm"));
                DrawStr(g, sub, F(13 * s, false), th.Muted, new Rectangle(pad, numR.Bottom, W - pad * 2, subH), StringAlignment.Center, StringAlignment.Center, false);
            }
        }

        int SettingsHeight(float s)
        {
            // заголовок + строки настроек
            float h = 40 + (34 + 6) + (34 + 6) + 20 + (30 + 8) + 8 * (34 + 4) + (26 + 8) + (20 + 26 + 8) + (24 + 6) + (54 + 8) + (24 + 4) + 16;
            return (int)(h * s);
        }

        void EnsureSettingsHeight()
        {
            float dpi = Dpi();
            float s = Math.Max(0.82f, Math.Min(1.5f, ClientSize.Width / dpi / 292f)) * dpi;
            int need = SettingsHeight(s) + (int)(30 * s);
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
            hits.Add(new Hot { R = backR, Id = ID_BACK, Text = Loc.T("‹ Назад"), FontPx = 14 * s, Bold = false, TextColor = th.Accent, Hover = th.Btn, Radius = 8 * s });

            DrawStr(g, Loc.T("Настройки"), F(16 * s, true), th.Text, new Rectangle(backR.Right + (int)(6 * s), pad - (int)(2 * s), W - backR.Right - pad, headH), StringAlignment.Near, StringAlignment.Center, false);

            int y = pad + (int)(40 * s);
            int rowH = (int)(34 * s);

            // --- тема
            DrawStr(g, Loc.T("Тема"), F(14 * s, false), th.Text, new Rectangle(pad, y, W / 2, rowH), StringAlignment.Near, StringAlignment.Center, false);
            int segW = (int)(70 * s), segH = (int)(28 * s);
            int sx = W - pad - segW * 2;
            int sy = y + (rowH - segH) / 2;
            hits.Add(SegHot(new Rectangle(sx, sy, segW, segH), Loc.T("Тёмная"), ID_THEME0, !st.Light, s));
            hits.Add(SegHot(new Rectangle(sx + segW, sy, segW, segH), Loc.T("Светлая"), ID_THEME1, st.Light, s));
            y += rowH + (int)(6 * s);

            // --- язык интерфейса
            DrawStr(g, Loc.T("Язык"), F(14 * s, false), th.Text, new Rectangle(pad, y, W / 2, rowH), StringAlignment.Near, StringAlignment.Center, false);
            {
                int lw = (int)(46 * s);
                int ly = y + (rowH - segH) / 2;
                hits.Add(SegHot(new Rectangle(W - pad - lw * 2, ly, lw, segH), "РУ", ID_LANG0, st.Lang == "ru", s));
                hits.Add(SegHot(new Rectangle(W - pad - lw, ly, lw, segH), "EN", ID_LANG1, st.Lang == "en", s));
            }
            y += rowH + (int)(6 * s);

            // --- положение окна
            DrawStr(g, Loc.T("Положение окна"), F(12 * s, false), th.Muted, new Rectangle(pad, y, W - pad * 2, (int)(20 * s)), StringAlignment.Near, StringAlignment.Center, false);
            y += (int)(20 * s);
            int sw = (W - pad * 2 - (int)(8 * s)) / 3;
            int sh = (int)(30 * s);
            string[] modeNames = new string[] { Loc.T("Обычное"), Loc.T("Поверх окон"), Loc.T("На столе") };
            for (int i = 0; i < 3; i++)
                hits.Add(SegHot(new Rectangle(pad + i * (sw + (int)(4 * s)), y, sw, sh), modeNames[i], ID_MODE0 + i, st.Mode == i, s));
            y += sh + (int)(8 * s);

            // --- переключатели и выбор сигнала
            AddToggle(g, pad, ref y, rowH, s, Loc.T("Звук уведомления"), st.Sound, ID_SOUND);
            AddSignalRow(g, pad, ref y, rowH, s);
            AddVolumeRow(g, pad, ref y, rowH, s);
            AddSoundFileRow(g, pad, ref y, rowH, s);
            AddToggle(g, pad, ref y, rowH, s, Loc.T("Часы на столе"), st.Widget, ID_WIDGET);

            // режим часов: поверх всех окон или только на рабочем столе
            int cw = (W - pad * 2 - (int)(6 * s)) / 2;
            int ch = (int)(26 * s);
            string[] wmodes = new string[] { Loc.T("Поверх окон"), Loc.T("Только на столе") };
            for (int i = 0; i < 2; i++)
                hits.Add(SegHot(new Rectangle(pad + i * (cw + (int)(6 * s)), y, cw, ch), wmodes[i], ID_WMODE_TOPMOST + i, (i == 0) == st.WidgetTop, s));
            y += ch + (int)(8 * s);

            // перемещение часов: плавающее окно или закреплено на месте
            DrawStr(g, Loc.T("Часы: перемещение"), F(12 * s, false), th.Muted, new Rectangle(pad, y, W - pad * 2, (int)(20 * s)), StringAlignment.Near, StringAlignment.Center, false);
            y += (int)(20 * s);
            string[] wmove = new string[] { Loc.T("Плавающее"), Loc.T("Зафиксировать") };
            for (int i = 0; i < 2; i++)
                hits.Add(SegHot(new Rectangle(pad + i * (cw + (int)(6 * s)), y, cw, ch), wmove[i], ID_WMOVE_FLOAT + i, (i == 0) == !st.WidgetPinned, s));
            y += ch + (int)(8 * s);

            AddToggle(g, pad, ref y, rowH, s, Loc.T("Сворачивать окна"), st.MinimizeOthers, ID_MIN);
            AddToggle(g, pad, ref y, rowH, s, Loc.T("Гасить монитор"), st.MonitorOff, ID_MONOFF);
            AddToggle(g, pad, ref y, rowH, s, Loc.T("Автозапуск с Windows"), st.AutoStart, ID_AUTOSTART);

            // --- статистика перерывов
            {
                int stToday, stWeek;
                StatsCounts(out stToday, out stWeek);
                int sth = (int)(24 * s);
                DrawStr(g, Loc.T("Перерывы: сегодня ") + stToday + Loc.T(" · за 7 дней ") + stWeek, F(12 * s, false), th.Muted, new Rectangle(pad, y, W - pad * 2, sth), StringAlignment.Near, StringAlignment.Center, false);
                y += sth + (int)(6 * s);
            }

            // --- рекламный блок: креативы ad1..ad9 = текст|ссылка (adenable=0 — скрыть целиком)
            if (st.AdEnabled)
            {
                if (!adShownCounted) { adShownCounted = true; AdHit("imp"); }
                int adH = (int)(54 * s);
                Rectangle adR = new Rectangle(pad, y, W - pad * 2, adH);
                using (GraphicsPath ap = BlackoutForm.Round(adR, 10 * s))
                {
                    using (SolidBrush ab = new SolidBrush(hoverId == ID_AD ? th.BtnHover : th.Btn)) g.FillPath(ab, ap);
                    using (Pen apen = new Pen(th.Border, 1.4f)) { apen.DashStyle = DashStyle.Dash; g.DrawPath(apen, ap); }
                }
                DrawStr(g, Loc.T("РЕКЛАМА"), F(9 * s, true), th.Muted, new Rectangle(adR.X + (int)(10 * s), adR.Y + (int)(5 * s), adR.Width - (int)(20 * s), (int)(13 * s)), StringAlignment.Near, StringAlignment.Center, false);
                string adText = AdTextNow();
                bool adReal = adText.Length > 0;
                if (!adReal) adText = Loc.T("Здесь может быть ваша реклама");
                DrawStr(g, adText, F(12.5f * s, false), adReal ? th.Text : th.Muted,
                    new Rectangle(adR.X + (int)(10 * s), adR.Y + (int)(18 * s), adR.Width - (int)(20 * s), adR.Height - (int)(22 * s)), StringAlignment.Near, StringAlignment.Center, true);
                hits.Add(new Hot { R = adR, Id = ID_AD });
                y += adH + (int)(8 * s);
            }

            // --- связь с автором (клик — написать письмо)
            {
                int lh = (int)(24 * s);
                hits.Add(new Hot { R = new Rectangle(pad, y, W - pad * 2, lh), Id = ID_MAIL, Text = Loc.T("Связь: 963.sap@gmail.com"), FontPx = 12 * s, Bold = false, TextColor = hoverId == ID_MAIL ? th.Accent : th.Muted, Hover = th.Btn, Radius = 8 * s });
                y += lh + (int)(4 * s);
            }

            DrawStr(g, Loc.T("Настройки сохраняются автоматически"), F(11 * s, false), th.Muted,
                new Rectangle(pad, H - pad - (int)(24 * s), W - pad * 2, (int)(24 * s)), StringAlignment.Center, StringAlignment.Near, true);
        }

        void AddSignalRow(Graphics g, int pad, ref int y, int rowH, float s)
        {
            int W = ClientSize.Width;
            DrawStr(g, Loc.T("Сигнал"), F(14 * s, false), th.Text, new Rectangle(pad, y, W / 2, rowH), StringAlignment.Near, StringAlignment.Center, false);

            int arrowW = (int)(26 * s), h = (int)(28 * s), nameW = (int)(106 * s);
            int cy = y + (rowH - h) / 2;
            int right = W - pad;

            hits.Add(new Hot { R = new Rectangle(right - arrowW, cy, arrowW, h), Id = ID_SIG_NEXT, Text = "›", FontPx = 19 * s, Bold = true, TextColor = th.Accent, Hover = th.Btn, Radius = 7 * s });
            hits.Add(new Hot { R = new Rectangle(right - arrowW - nameW, cy, nameW, h), Id = ID_SIG_PLAY, Text = Loc.T(Signals.Names[st.Signal]), FontPx = 13 * s, Bold = false, TextColor = th.Text, Hover = th.BtnHover, Fill = th.Btn, Border = th.Border, Radius = 8 * s });
            hits.Add(new Hot { R = new Rectangle(right - arrowW * 2 - nameW, cy, arrowW, h), Id = ID_SIG_PREV, Text = "‹", FontPx = 19 * s, Bold = true, TextColor = th.Accent, Hover = th.Btn, Radius = 7 * s });
            y += rowH + (int)(4 * s);
        }

        void AddVolumeRow(Graphics g, int pad, ref int y, int rowH, float s)
        {
            int W = ClientSize.Width;
            DrawStr(g, Loc.T("Громкость"), F(14 * s, false), th.Text, new Rectangle(pad, y, W / 2, rowH), StringAlignment.Near, StringAlignment.Center, false);
            int bw = (int)(64 * s), bh = (int)(28 * s);
            int cy = y + (rowH - bh) / 2;
            hits.Add(new Hot { R = new Rectangle(W - pad - bw, cy, bw, bh), Id = ID_VOLUME, Text = st.SoundVolume + "%", FontPx = 13 * s, Bold = true, TextColor = th.Text, Hover = th.BtnHover, Fill = th.Btn, Border = th.Border, Radius = 8 * s });
            y += rowH + (int)(4 * s);
        }

        void AddSoundFileRow(Graphics g, int pad, ref int y, int rowH, float s)
        {
            int W = ClientSize.Width;
            bool has = st.SoundFile.Length > 0;
            string label = has ? (Loc.T("Свой звук: ") + Path.GetFileName(st.SoundFile) + Loc.T("  (клик — сбросить)")) : Loc.T("Выбрать свой звук (wav)…");
            int bh = (int)(28 * s);
            int cy = y + (rowH - bh) / 2;
            hits.Add(new Hot { R = new Rectangle(pad, cy, W - pad * 2, bh), Id = ID_SNDFILE, Text = label, FontPx = 12.5f * s, Bold = false, TextColor = has ? th.Accent : th.Muted, Hover = th.BtnHover, Fill = th.Btn, Border = th.Border, Radius = 8 * s });
            y += rowH + (int)(4 * s);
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
            // отдельное имя мьютекса для тестовых запусков (RESTTIMER_TEST=1) — чтобы тест не конфликтовал с рабочим экземпляром
            string mutexName = "RestTimer_SingleInstance_v1";
            if (Environment.GetEnvironmentVariable("RESTTIMER_TEST") == "1") mutexName += "_test_" + System.Diagnostics.Process.GetCurrentProcess().Id;
            mutex = new Mutex(true, mutexName, out created);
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
            public TrayContext(MainForm f)
        {
            owner = f;
            // запуск скрыто (автозапуск): коротко сообщаем, что работаем в трее
            System.Windows.Forms.Timer tip = new System.Windows.Forms.Timer();
            tip.Interval = 900;
            tip.Tick += delegate { tip.Stop(); tip.Dispose(); owner.NotifyTrayTip(); };
            tip.Start();
        }
        }
    }
}
