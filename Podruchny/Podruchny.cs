using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Подручный")]
[assembly: System.Reflection.AssemblyProduct("Подручный")]

static class Native
{
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
    [DllImport("user32.dll")] public static extern uint SendInput(uint n, INPUT[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit)]
    public struct UNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT { public uint type; public UNION u; }
}

// What the autoclicker presses: a mouse button or a keyboard key.
class Target
{
    public int Mouse;      // 0 = keyboard, 1 = left, 2 = right, 3 = middle
    public int Vk, Scan;
    public bool Extended;

    public string Name
    {
        get
        {
            if (Mouse == 1) return "Левая кнопка мыши";
            if (Mouse == 2) return "Правая кнопка мыши";
            if (Mouse == 3) return "Средняя кнопка мыши";
            return "Клавиша " + ((Keys)Vk).ToString();
        }
    }

    public void Send(bool down)
    {
        var i = new Native.INPUT();
        if (Mouse != 0)
        {
            uint[] d = { 0x0002, 0x0008, 0x0020 }, u = { 0x0004, 0x0010, 0x0040 };
            i.type = 0;
            i.u.mi.flags = down ? d[Mouse - 1] : u[Mouse - 1];
        }
        else
        {
            i.type = 1;
            i.u.ki.vk = (ushort)Vk;
            i.u.ki.scan = (ushort)Scan;   // games often read the scan code
            i.u.ki.flags = (Extended ? 1u : 0u) | (down ? 0u : 2u);
        }
        Native.SendInput(1, new[] { i }, Marshal.SizeOf(typeof(Native.INPUT)));
    }
}

// Waits for one key press (and optionally a mouse button).
class CaptureForm : Form, IMessageFilter
{
    public Target Result;
    readonly bool allowMouse;
    readonly Label label;

    public CaptureForm(bool mouse)
    {
        allowMouse = mouse;
        Text = "Назначение клавиши";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(380, 130);
        label = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            Text = mouse ? "Нажмите любую клавишу\nили кликните здесь нужной кнопкой мыши\n\n(закрыть окно — отмена)"
                         : "Нажмите клавишу\n\n(закрыть окно — отмена)" };
        label.MouseDown += (s, e) =>
        {
            if (!allowMouse) return;
            int b = e.Button == MouseButtons.Left ? 1 : e.Button == MouseButtons.Right ? 2 : e.Button == MouseButtons.Middle ? 3 : 0;
            if (b != 0) Done(new Target { Mouse = b });
        };
        Controls.Add(label);
        Shown += (s, e) => Application.AddMessageFilter(this);
        FormClosed += (s, e) => Application.RemoveMessageFilter(this);
    }

    public bool PreFilterMessage(ref Message m)
    {
        bool down = m.Msg == 0x100 || m.Msg == 0x104;
        bool printScreen = (m.Msg == 0x101) && (int)m.WParam == 0x2C;
        if (!down && !printScreen) return false;
        long l = m.LParam.ToInt64();
        Done(new Target { Vk = (int)m.WParam, Scan = (int)((l >> 16) & 0xFF), Extended = ((l >> 24) & 1) != 0 });
        return true;
    }

    void Done(Target t) { Result = t; DialogResult = DialogResult.OK; Close(); }
}

// Darkened screenshot; the user drags a rectangle.
class SelectForm : Form
{
    public Bitmap Result;
    public Rectangle Area;
    readonly Bitmap shot;
    Point start; Rectangle sel; bool dragging;

    public SelectForm()
    {
        Rectangle b = SystemInformation.VirtualScreen;
        shot = new Bitmap(b.Width, b.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = b;
        TopMost = true; ShowInTaskbar = false; DoubleBuffered = true; KeyPreview = true;
        Cursor = Cursors.Cross;
        KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Shown += (s, e) => Activate();
        FormClosed += (s, e) => shot.Dispose();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) { Close(); return; }
        dragging = true; start = e.Location;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!dragging) return;
        sel = Rectangle.FromLTRB(Math.Min(start.X, e.X), Math.Min(start.Y, e.Y), Math.Max(start.X, e.X), Math.Max(start.Y, e.Y));
        Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (!dragging) return;
        dragging = false;
        sel.Intersect(new Rectangle(Point.Empty, shot.Size));
        if (sel.Width > 5 && sel.Height > 5) { Result = shot.Clone(sel, shot.PixelFormat); Area = sel; Area.Offset(Location); DialogResult = DialogResult.OK; }
        Close();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.DrawImage(shot, new Rectangle(Point.Empty, shot.Size));
        using (var dim = new SolidBrush(Color.FromArgb(100, 0, 0, 0))) e.Graphics.FillRectangle(dim, ClientRectangle);
        if (sel.Width > 0 && sel.Height > 0)
        {
            e.Graphics.DrawImage(shot, sel, sel, GraphicsUnit.Pixel);
            e.Graphics.DrawRectangle(Pens.Lime, sel);
        }
    }
}

// Translation drawn over the selected area. Does not take focus from the game or program.
class Overlay : Form
{
    readonly string text;
    readonly Font font;
    readonly int pad;
    const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

    public Overlay(string value, Rectangle area)
    {
        text = value;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false; TopMost = true; DoubleBuffered = true;
        BackColor = Theme.Back; Cursor = Cursors.Hand;
        Opacity = 0.72;   // semi-transparent so the original stays visible underneath

        float k;
        using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
        pad = (int)(10 * k);
        Rectangle screen = Screen.FromRectangle(area).WorkingArea;
        int width = Math.Min(screen.Width, Math.Max(area.Width, (int)(280 * k)));
        float size = 13f;
        Font f; Size need;
        while (true)
        {
            f = new Font("Segoe UI", size);
            need = TextRenderer.MeasureText(text, f, new Size(width - 2 * pad, int.MaxValue), Flags);
            if (need.Height + 2 * pad <= screen.Height || size <= 8f) break;
            // too tall: first widen, then shrink the font
            f.Dispose();
            if (width < screen.Width * 2 / 3) width = screen.Width * 2 / 3; else size -= 1f;
        }
        font = f;
        int height = Math.Min(screen.Height, Math.Max(area.Height, need.Height + 2 * pad));
        int x = Math.Max(screen.Left, Math.Min(area.X, screen.Right - width));
        int y = Math.Max(screen.Top, Math.Min(area.Y, screen.Bottom - height));
        Bounds = new Rectangle(x, y, width, height);

        MouseClick += (s, e) =>
        {
            if (e.Button == MouseButtons.Right) { try { Clipboard.SetText(text); } catch { } }
            Close();
        };
        FormClosed += (s, e) => font.Dispose();
    }

    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80 | 0x8; return p; }  // no-activate, tool window, topmost
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        using (var pen = new Pen(Theme.Accent, 2)) e.Graphics.DrawRectangle(pen, 1, 1, Width - 2, Height - 2);
        TextRenderer.DrawText(e.Graphics, text, font, new Rectangle(pad, pad, Width - 2 * pad, Height - 2 * pad), Theme.Text, Theme.Back, Flags);
    }
}

static class Translator
{
    const string OcrScript = @"
param([string]$img, [string]$lang, [string]$out)
$ErrorActionPreference = 'Stop'
$enc = New-Object System.Text.UTF8Encoding($false)
try {
  Add-Type -AssemblyName System.Runtime.WindowsRuntime
  $asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
  function Await($op, $type) { $t = $asTask.MakeGenericMethod($type).Invoke($null, @($op)); $t.Wait(-1) | Out-Null; $t.Result }
  $null = [Windows.Storage.StorageFile, Windows.Storage, ContentType=WindowsRuntime]
  $null = [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType=WindowsRuntime]
  $null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics, ContentType=WindowsRuntime]
  $null = [Windows.Globalization.Language, Windows.Globalization, ContentType=WindowsRuntime]
  if ($lang -eq 'auto') { $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages() }
  else { $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage((New-Object Windows.Globalization.Language $lang)) }
  if ($engine -eq $null) { [IO.File]::WriteAllText($out, 'NOLANG', $enc); exit }
  $file = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync($img)) ([Windows.Storage.StorageFile])
  $stream = Await ($file.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
  $decoder = Await ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
  $bmp = Await ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
  $res = Await ($engine.RecognizeAsync($bmp)) ([Windows.Media.Ocr.OcrResult])
  $text = ($res.Lines | ForEach-Object { $_.Text }) -join [Environment]::NewLine
  $stream.Dispose()
  [IO.File]::WriteAllText($out, 'OK' + [char]10 + $text, $enc)
} catch {
  [IO.File]::WriteAllText($out, 'ERR' + [char]10 + $_.Exception.Message, $enc)
}
";

    public static string Ocr(Bitmap src, string lang)
    {
        string dir = Path.Combine(Path.GetTempPath(), "PCHelper_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string img = Path.Combine(dir, "shot.png"), ps = Path.Combine(dir, "ocr.ps1"), res = Path.Combine(dir, "out.txt");
            // enlarge small text for better recognition, staying within the OCR size limit
            double k = Math.Min(2.0, 2500.0 / Math.Max(src.Width, src.Height));
            using (var big = new Bitmap(Math.Max(40, (int)(src.Width * k)), Math.Max(40, (int)(src.Height * k))))
            {
                using (var g = Graphics.FromImage(big))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(src, 0, 0, big.Width, big.Height);
                }
                big.Save(img, ImageFormat.Png);
            }
            File.WriteAllText(ps, OcrScript, Encoding.ASCII);
            var psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + ps + "\" \"" + img + "\" " + lang + " \"" + res + "\"")
            { UseShellExecute = false, CreateNoWindow = true };
            using (var p = Process.Start(psi))
                if (!p.WaitForExit(30000)) { p.Kill(); throw new Exception("Распознавание не ответило за 30 секунд."); }
            if (!File.Exists(res)) throw new Exception("PowerShell не вернул результат (возможно, его запуск запрещён).");
            string[] parts = File.ReadAllText(res, Encoding.UTF8).Split(new char[] { '\n' }, 2);
            if (parts[0] == "NOLANG")
                throw new Exception("В Windows не установлен язык распознавания " + lang + ".\nПараметры → Время и язык → Язык → добавьте этот язык.");
            if (parts[0] != "OK") throw new Exception("Ошибка распознавания: " + (parts.Length > 1 ? parts[1] : ""));
            return parts.Length > 1 ? parts[1].Trim() : "";
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // OCR returns text broken into visual lines. Translating line by line gives broken sentences,
    // so lines that belong to one sentence are joined back into paragraphs first.
    public static string Clean(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\u00A0', ' ');
        string[] lines = text.Split(new char[] { '\n' });
        var sb = new StringBuilder();
        for (int i = 0; i < lines.Length; i++)
        {
            string line = System.Text.RegularExpressions.Regex.Replace(lines[i].Trim(), @"[ \t]{2,}", " ");
            if (line.Length == 0) continue;
            if (sb.Length == 0) { sb.Append(line); continue; }
            char last = sb[sb.Length - 1];
            bool endOfSentence = ".!?…:;»\"".IndexOf(last) >= 0;
            if (last == '-' && sb.Length > 1 && char.IsLetter(sb[sb.Length - 2]) && char.IsLower(line[0]))
                { sb.Length--; sb.Append(line); }                       // word hyphenated at line end
            else if (endOfSentence && (char.IsUpper(line[0]) || char.IsDigit(line[0]) || line[0] == '-' || line[0] == '•'))
                sb.Append('\n').Append(line);                            // new sentence on a new line: keep break
            else
                sb.Append(' ').Append(line);                             // same sentence continues
        }
        return sb.ToString();
    }

    public static string Translate(string text, string from, string to)
    {
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
        text = Clean(text);
        string sl = from == "auto" ? "auto" : from.Split(new char[] { '-' })[0];
        if (sl == to) return text.Replace("\n", "\r\n");
        using (var wc = new WebClient { Encoding = Encoding.UTF8 })
        {
            wc.Headers[HttpRequestHeader.ContentType] = "application/x-www-form-urlencoded;charset=UTF-8";
            string json = wc.UploadString("https://translate.googleapis.com/translate_a/single?client=gtx&dt=t&ie=UTF-8&oe=UTF-8&sl=" + sl + "&tl=" + to,
                "q=" + Uri.EscapeDataString(text));
            return Parse(json);
        }
    }

    public static string Parse(string json)
    {
        var root = (object[])new JavaScriptSerializer().DeserializeObject(json);
        var sb = new StringBuilder();
        foreach (object[] seg in (object[])root[0]) sb.Append(seg[0] as string);
        return sb.ToString().Replace("\n", "\r\n");
    }
}

static class CursorNative
{
    [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint winIni);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, UIntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
    public static void Apply()
    {
        SystemParametersInfo(0x0057, 0, IntPtr.Zero, 0x0002 | 0x0001);
        IntPtr result; SendMessageTimeout(new IntPtr(0xffff), 0x001A, UIntPtr.Zero, "Control Panel\\Cursors", 2, 1000, out result);
    }
}

class MainForm : Form
{
    const int HK_TRANSLATE = 1, HK_CLICK = 2, HK_MUSIC = 4, HK_ESC = 5;   // номер 3 свободен (раньше Happ)
    Overlay overlay;
    readonly string cfgPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PCHelper", "settings.ini");
    readonly Dictionary<string, string> cfg = new Dictionary<string, string>();

    Target target = new Target { Mouse = 1 };
    readonly Target[] hot = new Target[6];
    readonly RoundButton[] hotBtn = new RoundButton[6];
    RoundButton targetBtn, clickBtn;
    readonly bool[] on = new bool[6];
    readonly Toggle[] toggle = new Toggle[6];
    Toggle master;
    NumericUpDown interval;
    ComboBox from, to;
    Label status;
    volatile bool clicking;
    Thread clicker;
    bool translating;
    RoundButton recognizeButton;
    PictureBox trackCover;
    RoundButton copyTrackButton;
    string currentCoverUrl = "";
    bool recognizingMusic;
    System.Windows.Forms.Timer trackRevealTimer;
    Stopwatch trackRevealClock;
    Point[] trackRevealTargets;
    Panel buildPage;
    Panel pageTranslate, pageTools, pageMusic, pageSettings, pageCursor, pageVoice;
    RoundButton navTranslate, navTools, navMusic, navSettings, navCursor, navVoice;
    Label cursorStatus;
    Label trackTitle, trackArtist;

    // wallpapers and appearance
    WallpaperEngine wall;
    WallpaperList wallList;
    RoundButton wallRemove;
    Slider dimSlider, glassSlider;
    Label dimValue, glassValue;
    Toggle animToggle;
    bool wallListLoaded;

    // colour theme and visible tabs
    int themeIndex;                                   // index in Theme.Presets, or Presets.Length = own colour
    Color customColor = Color.FromArgb(120, 160, 255);
    ThemePicker themePicker;
    IconPreview iconPreview;
    RoundButton iconReset;
    Label themeName;
    Segmented settingsTabs;
    Panel setLook, setWall, setTabs, setUpd, currentPage;
    NotifyIcon tray; ContextMenuStrip trayMenu; ToolStripMenuItem trayClickerItem; Toggle trayToggle; bool exiting, trayHintShown;
    SoundWave musicWave; Label updVersion, updStatus; RoundButton updCheck, updInstall; Toggle updAuto; ProgressBar updBar; UpdateInfo updFound;
    readonly bool[] tabOn = { true, true, true, true, true };     // translate, autoclicker, music, cursors, voice
    readonly Toggle[] tabToggle = new Toggle[5];
    static readonly int[] TabHk = { HK_TRANSLATE, HK_CLICK, HK_MUSIC, -1, -1 };   // у «Курсоров» и «Голоса» горячей клавиши нет
    static string TabKey(int i) { return i == 3 ? "tabcur" : i == 4 ? "tabvoice" : "tab" + i; }
    int dimSetting = 35, glassSetting = 16;

    // изменение голоса
    readonly VoiceEngine voice = new VoiceEngine();
    readonly RoundButton[] voiceBtn = new RoundButton[VoicePresets.Names.Length];
    EqPanel eqPanel; Slider pitchSlider; Label pitchValue;
    ComboBox micCombo, outCombo; Toggle monToggle; RoundButton voiceStart; LevelMeter meter;
    System.Windows.Forms.Timer voiceTimer; ToolStripMenuItem trayVoiceItem;
    int voicePreset, voiceEffect; bool voiceBuilding;
    ScrollView voiceView;
    bool studioOn; RoundButton studioBtn; Slider stNoise, stComp, stClar; Label stNoiseV, stCompV, stClarV;
    bool animSetting = true;

    public MainForm()
    {
        Load_();
        Theme.ApplyIndex(themeIndex, customColor);
        Theme.CardAlpha = 255 - glassSetting * 255 / 100;
        wall = new WallpaperEngine();
        wall.Dim = dimSetting;
        wall.Animate = animSetting;
        wall.Changed += OnWallChanged;
        wall.Failed += OnWallFailed;
        Backdrop.Engine = wall;

        Text = "Подручный";
        AppIcon.Load();
        AppIcon.Apply(this);
        if (Icon == null) try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        AutoScaleDimensions = new Size(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        ClientSize = new Size(1020, 720);
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;
        AllowDrop = true;

        var sidebar = new Sidebar { Left = 0, Top = 0, Width = 240, Height = 720 };
        Controls.Add(sidebar);
        sidebar.Controls.Add(new Label { Text = "РАЗДЕЛЫ", Left = 20, Top = 84, AutoSize = true, ForeColor = Theme.Muted, BackColor = Color.Transparent, Font = new Font("Segoe UI", 8f, FontStyle.Bold) });
        navTranslate = Nav(sidebar, "Перевод экрана", 108, 0, ShowTranslatePage);
        navTools = Nav(sidebar, "Автокликер", 158, 1, ShowToolsPage);
        navMusic = Nav(sidebar, "Музыка", 208, 2, ShowMusicPage);
        navCursor = Nav(sidebar, "Курсоры", 258, 5, ShowCursorPage);
        navVoice = Nav(sidebar, "Голос", 308, 6, ShowVoicePage);
        navSettings = Nav(sidebar, "Настройки", 540, 4, ShowSettingsPage);
        sidebar.Controls.Add(new Label { Text = "Все горячие клавиши", Left = 20, Top = 666, AutoSize = true, ForeColor = Theme.Muted, BackColor = Color.Transparent });
        sidebar.Controls.Add(new Label { Text = "Версия " + Updater.CurrentText, Left = 20, Top = 630, AutoSize = true, ForeColor = Theme.Muted, BackColor = Color.Transparent });
        master = new Toggle { Left = 180, Top = 663, Width = 44, Height = 24, Checked = Get("master", "1") == "1" };
        sidebar.Controls.Add(master);
        master.CheckedChanged += (s, e) => HotkeysChanged();

        pageTranslate = NewPage();
        pageTools = NewPage();
        pageMusic = NewPage();
        pageSettings = NewPage(); pageCursor = NewPage(); pageVoice = NewPage();
        Controls.Add(pageTranslate); Controls.Add(pageTools); Controls.Add(pageMusic); Controls.Add(pageSettings); Controls.Add(pageCursor); Controls.Add(pageVoice);

        // Экран перевода
        buildPage = pageTranslate;
        Header(pageTranslate, "Перевод экрана", "Выделите текст на экране и получите перевод поверх него");
        var g1 = Section("Языки", 104, 232);
        Lbl(g1, "Язык текста", 20, 60);
        from = Combo(g1, 200, 56, new[] { "Английский|en-US", "Русский|ru-RU", "Как в Windows|auto" }, Get("from", "0"));
        Lbl(g1, "Переводить на", 20, 100);
        to = Combo(g1, 200, 96, new[] { "Русский|ru", "Английский|en" }, Get("to", "0"));
        var tr = Btn(g1, "Выделить область и перевести", 20, 150, 684, DoTranslate); tr.Primary = true; tr.Height = 48;
        var k1 = Section("Горячая клавиша", 352, 108); HotRow(k1, HK_TRANSLATE, 56);
        Note(pageTranslate, "Клик по переводу или Esc закрывает его. Правый клик копирует текст.", 476);

        // Автокликер
        buildPage = pageTools;
        Header(pageTools, "Автокликер", "Нажимает кнопку мыши или клавишу за вас");
        var g2 = Section("Настройка", 104, 232);
        Lbl(g2, "Что нажимать", 20, 60);
        targetBtn = Btn(g2, "", 200, 54, 384, ChooseTarget);
        Lbl(g2, "Интервал, мс", 20, 100);
        interval = new NumericUpDown { Left = 200, Top = 96, Width = 504, Minimum = 10, Maximum = 3600000,
            BackColor = Theme.Field, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
        int ms; if (!int.TryParse(Get("interval", "100"), out ms)) ms = 100;
        interval.Value = Math.Max(10, Math.Min(3600000, ms));
        g2.Controls.Add(interval);
        clickBtn = Btn(g2, "Старт", 20, 150, 684, ToggleClicker); clickBtn.Height = 48;
        var k2 = Section("Горячая клавиша", 352, 108); HotRow(k2, HK_CLICK, 56);

        // Музыка: только распознавание, обложка и копирование результата.
        buildPage = pageMusic;
        pageMusic.AutoScroll = true;
        Header(pageMusic, "Музыка", "Распознай композицию, которая сейчас играет на компьютере");

        var musicCard = Section("Распознавание музыки", 104, 300);
        musicCard.MaxAlpha = 105;   // светлее подложка под кнопкой: обои лучше просвечивают
        recognizeButton = Btn(musicCard, "Распознать музыку (12 секунд)", 20, 48, 260, RecognizePcMusic);
        recognizeButton.Primary = true; recognizeButton.Height = 42;

        musicWave = new SoundWave { Left = 20, Top = 100, Width = 684, Height = 190 };
        musicCard.Controls.Add(musicWave);

        // Результат полностью скрыт до успешного распознавания.
        trackCover = new PictureBox { Left = 20, Top = 108, Width = 150, Height = 150, BackColor = Theme.Field, SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle, Visible = false };
        musicCard.Controls.Add(trackCover);
        trackTitle = new Label { Left = 190, Top = 112, Width = 510, Height = 56, Text = "", ForeColor = Theme.Text, BackColor = Color.Transparent, Font = new Font("Segoe UI", 14f, FontStyle.Bold), AutoEllipsis = true, Visible = false };
        musicCard.Controls.Add(trackTitle);
        trackArtist = new Label { Left = 190, Top = 174, Width = 510, Height = 44, Text = "", ForeColor = Theme.Muted, BackColor = Color.Transparent, Font = new Font("Segoe UI", 10f), AutoEllipsis = true, Visible = false };
        musicCard.Controls.Add(trackArtist);
        copyTrackButton = Btn(musicCard, "Копировать", 190, 224, 150, CopyRecognizedTrack);
        copyTrackButton.Height = 40; copyTrackButton.Enabled = false; copyTrackButton.Visible = false;

        // Установка курсоров — отдельная вкладка.
        buildPage = pageCursor;
        Header(pageCursor, "Установка курсоров", "Установите собственный курсор Windows из файла .cur или .ani");
        var cursorCard = Section("Курсор Windows", 104, 270);
        cursorStatus = new Label { Left = 20, Top = 55, Width = 680, Height = 48, Text = "Выберите файл курсора (.cur или .ani).\r\nФайл будет скопирован в папку программы пользователя.", ForeColor = Theme.Muted, BackColor = Color.Transparent, Font = new Font("Segoe UI", 9.5f) };
        cursorCard.Controls.Add(cursorStatus);
        var chooseCursor = Btn(cursorCard, "Выбрать и установить курсор", 20, 118, 330, InstallCursor); chooseCursor.Primary = true; chooseCursor.Height = 44;
        var restoreCursor = Btn(cursorCard, "Вернуть стандартный", 370, 118, 314, RestoreCursor); restoreCursor.Height = 44;
        var choosePack = Btn(cursorCard, "Установить пак курсоров (.zip)", 20, 174, 664, InstallCursorPack); choosePack.Primary = true; choosePack.Height = 44;
        Note(pageCursor, "Поддерживаются .cur и .ani. Для пакета выберите ZIP с файлами курсоров; программа распознает роли по именам файлов и применит найденные курсоры.", 400);

        BuildVoicePage();

        // Настройки
        buildPage = pageSettings;
        Header(pageSettings, "Настройки", "Оформление программы и список вкладок");
        settingsTabs = new Segmented { Left = 28, Top = 98, Width = 680, Height = 38, Items = new[] { "Оформление", "Обои", "Вкладки", "Обновления" } };
        settingsTabs.Changed += (s, e) => ShowSettingsTab(settingsTabs.Selected);
        pageSettings.Controls.Add(settingsTabs);
        setLook = NewSub(); setWall = NewSub(); setTabs = NewSub(); setUpd = NewSub();

        // --- Оформление: цвет и прозрачность
        buildPage = setLook;
        var gc = Section("Цвет интерфейса", 0, 130);
        themePicker = new ThemePicker { Left = 20, Top = 48, Width = 664, Height = 44, Custom = customColor, Selected = themeIndex };
        themePicker.Picked += ThemePicked;
        themePicker.Hot += i => themeName.Text = "Тема: " + Theme.ThemeName(i >= 0 ? i : themeIndex);
        gc.Controls.Add(themePicker);
        themeName = new Label { Left = 20, Top = 98, AutoSize = true, Text = "Тема: " + Theme.ThemeName(themeIndex), ForeColor = Theme.Muted, BackColor = Color.Transparent };
        gc.Controls.Add(themeName);

        var ga = Section("Оформление", 140, 166);
        Lbl(ga, "Затемнение обоев", 20, 60);
        dimSlider = new Slider { Left = 200, Top = 56, Width = 430, Minimum = 0, Maximum = 85 };
        dimSlider.Value = dimSetting;
        dimValue = new Label { Left = 638, Top = 60, Width = 46, Height = 20, Text = dimSetting + "%", TextAlign = ContentAlignment.MiddleRight, ForeColor = Theme.Text, BackColor = Color.Transparent };
        dimSlider.ValueChanged += (s, e) => { dimSetting = dimSlider.Value; dimValue.Text = dimSetting + "%"; wall.Dim = dimSetting; };
        dimSlider.Committed += (s, e) => Save_();
        ga.Controls.Add(dimSlider); ga.Controls.Add(dimValue);
        Lbl(ga, "Прозрачность панелей", 20, 96);
        glassSlider = new Slider { Left = 200, Top = 92, Width = 430, Minimum = 0, Maximum = 70 };
        glassSlider.Value = glassSetting;
        glassValue = new Label { Left = 638, Top = 96, Width = 46, Height = 20, Text = glassSetting + "%", TextAlign = ContentAlignment.MiddleRight, ForeColor = Theme.Text, BackColor = Color.Transparent };
        glassSlider.ValueChanged += (s, e) =>
        {
            glassSetting = glassSlider.Value; glassValue.Text = glassSetting + "%";
            Theme.CardAlpha = 255 - glassSetting * 255 / 100;
            Invalidate(true);
        };
        glassSlider.Committed += (s, e) => Save_();
        ga.Controls.Add(glassSlider); ga.Controls.Add(glassValue);
        Lbl(ga, "Анимировать живые обои", 20, 132);
        animToggle = new Toggle { Left = 540, Top = 128, Width = 44, Height = 24, Checked = animSetting };
        animToggle.CheckedChanged += (s, e) => { animSetting = animToggle.Checked; wall.Animate = animSetting; Save_(); };
        ga.Controls.Add(animToggle);

        var gi = Section("Иконка программы", 316, 100);
        iconPreview = new IconPreview { Left = 20, Top = 40, Width = 52, Height = 52 };
        gi.Controls.Add(iconPreview);
        var iconPick = Btn(gi, "Выбрать свою…", 88, 44, 240, ChooseIcon); iconPick.Primary = true; iconPick.Height = 40;
        iconReset = Btn(gi, "Вернуть стандартную", 340, 44, 244, ResetIcon); iconReset.Height = 40; iconReset.Enabled = AppIcon.IsCustom;

        // --- Обои
        buildPage = setWall;
        var gw = Section("Обои", 0, 268);
        gw.Controls.Add(new Label { Text = "Картинки, GIF и видео. Файлы можно перетащить в окно", Left = 244, Top = 14, Width = 340, Height = 24,
            TextAlign = ContentAlignment.MiddleRight, ForeColor = Theme.Muted, BackColor = Color.Transparent, Font = new Font("Segoe UI", 8.5f) });
        wallList = new WallpaperList { Left = 20, Top = 50, Width = 664, Height = 154 };
        wallList.SelectedChanged += (s, e) => WallpaperPicked();
        gw.Controls.Add(wallList);
        var add = Btn(gw, "Добавить обои…", 20, 214, 250, AddWallpapers); add.Primary = true; add.Height = 38;
        wallRemove = Btn(gw, "Удалить", 282, 214, 130, RemoveWallpaper); wallRemove.Height = 38; wallRemove.Enabled = false;
        var folder = Btn(gw, "Открыть папку", 524, 214, 160, OpenWallFolder); folder.Height = 38;

        // --- Вкладки: что показывать в боковом меню
        buildPage = setTabs;
        var gt = Section("Вкладки в боковом меню", 0, 330);
        string[] tabNames = { "Перевод экрана", "Автокликер", "Музыка", "Курсоры", "Голос" };
        string[] tabInfo = { "Перевод текста с экрана", "Нажимает кнопку мыши или клавишу", "Узнаёт песню, которая играет на компьютере", "Установка своего курсора Windows", "Меняет голос микрофона и чистит звук: шумодав, студийная обработка, эквалайзер" };
        int[] tabIcon = { 0, 1, 2, 5, 6 };
        for (int i = 0; i < 5; i++)
        {
            int y = 54 + i * 54, idx = i;
            gt.Controls.Add(new IconBox { Kind = tabIcon[i], Left = 20, Top = y + 7, Width = 22, Height = 22 });
            gt.Controls.Add(new Label { Text = tabNames[i], Left = 56, Top = y, AutoSize = true, UseMnemonic = false, ForeColor = Theme.Text, BackColor = Color.Transparent, Font = new Font("Segoe UI", 10.5f) });
            gt.Controls.Add(new Label { Text = tabInfo[i], Left = 56, Top = y + 24, AutoSize = true, UseMnemonic = false, ForeColor = Theme.Muted, BackColor = Color.Transparent, Font = new Font("Segoe UI", 8.5f) });
            tabToggle[i] = new Toggle { Left = 640, Top = y + 6, Width = 44, Height = 24, Checked = tabOn[i] };
            tabToggle[i].CheckedChanged += (s, e) => TabToggled(idx);
            gt.Controls.Add(tabToggle[i]);
        }
        Note(setTabs, "Скрытая вкладка пропадает из меню, а её горячая клавиша отключается.", 342);
        Note(setTabs, "Вкладку «Настройки» скрыть нельзя, чтобы всё можно было вернуть обратно.", 366);

        // --- Обновления
        buildPage = setUpd;
        var gu = Section("Обновления", 0, 190);
        Lbl(gu, "Установленная версия", 20, 52);
        updVersion = new Label { Left = 220, Top = 52, AutoSize = true, Text = Updater.CurrentText, ForeColor = Theme.Text, BackColor = Color.Transparent };
        gu.Controls.Add(updVersion);
        updStatus = new Label { Left = 20, Top = 84, Width = 664, Height = 22, Text = "Нажмите «Проверить», чтобы узнать о новой версии.", ForeColor = Theme.Muted, BackColor = Color.Transparent, AutoEllipsis = true };
        gu.Controls.Add(updStatus);
        updBar = new ProgressBar { Left = 20, Top = 112, Width = 664, Height = 8, Visible = false };
        gu.Controls.Add(updBar);
        updCheck = Btn(gu, "Проверить обновления", 20, 134, 230, () => CheckUpdates(true));
        updInstall = Btn(gu, "Скачать и установить", 262, 134, 230, InstallUpdate); updInstall.Primary = true; updInstall.Enabled = false;
        var gp = Section("Поведение", 200, 112);
        Lbl(gp, "Проверять обновления при запуске", 20, 36);
        updAuto = new Toggle { Left = 640, Top = 32, Width = 44, Height = 24, Checked = Get("autoupdate", "1") == "1" };
        updAuto.CheckedChanged += (s, e) => Save_();
        gp.Controls.Add(updAuto);
        Lbl(gp, "При закрытии окна прятать в трей (рядом с часами)", 20, 72);
        trayToggle = new Toggle { Left = 640, Top = 68, Width = 44, Height = 24, Checked = Get("tray", "1") == "1" };
        trayToggle.CheckedChanged += (s, e) => Save_();
        gp.Controls.Add(trayToggle);
        BuildTray();
        ShowSettingsTab(0);
        ApplyTabs();
        if (updAuto.Checked)
        {
            var delay = new System.Windows.Forms.Timer { Interval = 4000 };
            delay.Tick += (s, e) => { delay.Stop(); delay.Dispose(); CheckUpdates(false); };
            delay.Start();
        }

        status = new Label { Left = 274, Top = 686, Width = 700, Height = 20, Text = "Готово", ForeColor = Theme.Muted, BackColor = Color.Transparent, AutoEllipsis = true };
        Controls.Add(status);
        HookDrop(this);
        ShowFirstVisible();
        Refresh_();
    }

    // ---------- layout helpers ----------
    Panel NewPage() { return new Surface { Left = 240, Top = 0, Width = 780, Height = 680, Visible = false }; }
    // sub-page of the settings page, below the segmented switch
    Panel NewSub() { var p = new Surface { Left = 0, Top = 140, Width = 780, Height = 520, Visible = false }; pageSettings.Controls.Add(p); return p; }
    void Header(Panel page, string title, string subtitle)
    {
        page.Controls.Add(new Label { Text = title, Left = 28, Top = 20, AutoSize = true, Font = new Font("Segoe UI", 19f, FontStyle.Bold), ForeColor = Theme.Text, BackColor = Color.Transparent });
        page.Controls.Add(new Label { Text = subtitle, Left = 31, Top = 64, AutoSize = true, ForeColor = Theme.Muted, BackColor = Color.Transparent });
    }
    RoundButton Nav(Panel parent, string caption, int y, int icon, Action action)
    {
        var b = new RoundButton { Text = caption, Nav = true, IconKind = icon, Left = 10, Top = y, Width = 220, Height = 42 };
        b.Click += (s, e) => action(); parent.Controls.Add(b); return b;
    }
    void ActivatePage(Panel page, RoundButton selected)
    {
        if (page == null) return;
        bool same = currentPage == page && page.Visible;   // повторный клик по той же вкладке не перезапускает анимацию
        currentPage = page;
        page.Left = 240;
        pageTranslate.Visible = page == pageTranslate; pageTools.Visible = page == pageTools;
        pageMusic.Visible = page == pageMusic; pageSettings.Visible = page == pageSettings; pageCursor.Visible = page == pageCursor; pageVoice.Visible = page == pageVoice;
        foreach (var b in new[] { navTranslate, navTools, navMusic, navCursor, navVoice, navSettings }) b.Active = b == selected;
        // карточки страницы по очереди всплывают на место (см. Entrance в UiKit.cs)
        if (!same) Entrance.Play(page);
    }
    void ShowTranslatePage() { ActivatePage(pageTranslate, navTranslate); }
    void ShowToolsPage() { ActivatePage(pageTools, navTools); }
    void ShowMusicPage() { ActivatePage(pageMusic, navMusic); }
    void ShowCursorPage() { ActivatePage(pageCursor, navCursor); }
    void ShowVoicePage() { ActivatePage(pageVoice, navVoice); if (!voice.Running) RefreshVoiceDevices(); }
    void ShowSettingsPage()
    {
        ActivatePage(pageSettings, navSettings);
        if (!wallListLoaded) ReloadWallList();
    }
    void ShowSettingsTab(int i)
    {
        Panel target = i == 0 ? setLook : i == 1 ? setWall : i == 2 ? setTabs : setUpd;
        bool changed = !target.Visible;
        setLook.Visible = i == 0; setWall.Visible = i == 1; setTabs.Visible = i == 2; setUpd.Visible = i == 3;
        settingsTabs.Selected = i;
        if (changed) Entrance.Play(target);
    }
    void ShowFirstVisible()
    {
        if (tabOn[0]) ShowTranslatePage(); else if (tabOn[1]) ShowToolsPage(); else if (tabOn[2]) ShowMusicPage(); else if (tabOn[3]) ShowCursorPage(); else if (tabOn[4]) ShowVoicePage();
        else ShowSettingsPage();
    }

    void InstallCursor()
    {
        using (var d = new OpenFileDialog { Title = "Выберите курсор Windows", Filter = "Файлы курсоров (*.cur;*.ani)|*.cur;*.ani", CheckFileExists = true })
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PCHelper", "Cursors");
                Directory.CreateDirectory(dir);
                string dest = Path.Combine(dir, Path.GetFileName(d.FileName));
                File.Copy(d.FileName, dest, true);
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Control Panel\Cursors")) k.SetValue("Arrow", dest, RegistryValueKind.String);
                CursorNative.Apply();
                cursorStatus.Text = "Курсор установлен:\r\n" + dest;
            }
            catch (Exception ex) { MessageBox.Show(this, "Не удалось установить курсор: " + ex.Message, "Курсоры", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
    }
    void InstallCursorPack()
    {
        using (var d = new OpenFileDialog { Title = "Выберите ZIP-пак курсоров", Filter = "Архивы ZIP (*.zip)|*.zip", CheckFileExists = true })
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PCHelper", "Cursors");
                string packDir = Path.Combine(root, "Pack_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                Directory.CreateDirectory(packDir);
                var roles = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                {
                    { "Arrow", new[] { "arrow", "normal", "обыч", "основн", "default" } },
                    { "Help", new[] { "help", "справ" } },
                    { "AppStarting", new[] { "appstarting", "working", "занят", "запуск" } },
                    { "Wait", new[] { "wait", "busy", "ожидан", "занят" } },
                    { "Crosshair", new[] { "cross", "precision", "прицел" } },
                    { "IBeam", new[] { "ibeam", "text", "текст" } },
                    { "NWPen", new[] { "pen", "handwriting", "перо" } },
                    { "No", new[] { "no", "unavailable", "запрет", "недоступ" } },
                    { "SizeNS", new[] { "sizens", "vertical", "vert", "вертик" } },
                    { "SizeWE", new[] { "sizewe", "horizontal", "горизонт" } },
                    { "SizeNWSE", new[] { "sizenwse", "nwse", "diagonal1" } },
                    { "SizeNESW", new[] { "sizenesw", "nesw", "diagonal2" } },
                    { "SizeAll", new[] { "sizeall", "move", "перемещ" } },
                    { "UpArrow", new[] { "uparrow", "up_arrow" } },
                    { "Hand", new[] { "hand", "link", "ссылка" } }
                };
                int copied = 0;
                using (var archive = ZipFile.OpenRead(d.FileName))
                {
                    foreach (var entry in archive.Entries)
                    {
                        string ext = Path.GetExtension(entry.FullName);
                        if (!ext.Equals(".cur", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".ani", StringComparison.OrdinalIgnoreCase)) continue;
                        if (String.IsNullOrEmpty(entry.Name)) continue;
                        string dest = Path.Combine(packDir, Path.GetFileName(entry.Name));
                        string baseName = Path.GetFileNameWithoutExtension(entry.Name);
                        int suffix = 1;
                        while (File.Exists(dest)) dest = Path.Combine(packDir, baseName + "_" + suffix++ + ext);
                        using (var input = entry.Open()) using (var output = File.Create(dest)) input.CopyTo(output);
                        copied++;
                    }
                }
                if (copied == 0) throw new InvalidDataException("В архиве не найдены файлы .cur или .ani.");

                var installed = new List<string>();
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Control Panel\Cursors"))
                {
                    foreach (string file in Directory.GetFiles(packDir))
                    {
                        string name = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
                        foreach (var role in roles)
                        {
                            bool match = false;
                            foreach (string token in role.Value)
                                if (name.Contains(token)) { match = true; break; }
                            if (!match) continue;
                            key.SetValue(role.Key, file, RegistryValueKind.String);
                            installed.Add(role.Key);
                            break;
                        }
                    }
                }
                CursorNative.Apply();
                cursorStatus.Text = "Пак установлен: " + copied + " файлов.\r\nНазначено системных ролей: " + installed.Count + (installed.Count > 0 ? " (" + String.Join(", ", installed.ToArray()) + ")" : ". Имена файлов не совпали с известными ролями.");
                if (!installed.Contains("Arrow"))
                    MessageBox.Show(this, "Файлы скопированы, но основной курсор (Arrow) не распознан. Переименуйте файл основного курсора в arrow.cur и установите пак повторно.", "Пак курсоров", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { MessageBox.Show(this, "Не удалось установить пак курсоров: " + ex.Message, "Курсоры", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
    }

    void RestoreCursor()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Control Panel\Cursors")) k.SetValue("Arrow", "%SystemRoot%\\cursors\\aero_arrow.cur", RegistryValueKind.String);
            CursorNative.Apply(); cursorStatus.Text = "Стандартный курсор Windows восстановлен.";
        }
        catch (Exception ex) { MessageBox.Show(this, "Не удалось восстановить курсор: " + ex.Message, "Курсоры", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    // ---------- значок в трее ----------
    void BuildTray()
    {
        trayMenu = new ContextMenuStrip { Font = new Font("Segoe UI", 9.5f), ShowImageMargin = false, Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors()) { RoundedEdges = false } };
        var open = new ToolStripMenuItem("Открыть Подручного") { Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
        open.Click += (s, e) => ShowFromTray();
        trayMenu.Items.Add(open);
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add(TrayItem("Перевести текст с экрана", () => DoTranslate()));
        trayClickerItem = TrayItem("Включить автокликер", () => ToggleClicker());
        trayMenu.Items.Add(trayClickerItem);
        trayVoiceItem = TrayItem("Включить изменение голоса", () => ToggleVoice());
        trayMenu.Items.Add(trayVoiceItem);
        trayMenu.Items.Add(TrayItem("Распознать музыку", () => { ShowFromTray(); ShowMusicPage(); RecognizePcMusic(); }));
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add(TrayItem("Проверить обновления", () => { ShowFromTray(); ShowSettingsPage(); ShowSettingsTab(3); CheckUpdates(true); }));
        trayMenu.Items.Add(TrayItem("Выход", () => { exiting = true; Close(); }));
        trayMenu.Opening += (s, e) =>
        {
            trayMenu.BackColor = Theme.Card; trayMenu.ForeColor = Theme.Text;
            trayClickerItem.Text = clicking ? "Выключить автокликер" : "Включить автокликер";
            trayVoiceItem.Text = voice.Running ? "Выключить изменение голоса" : "Включить изменение голоса";
            trayVoiceItem.Visible = tabOn[4];
        };
        tray = new NotifyIcon { Text = "Подручный", ContextMenuStrip = trayMenu, Visible = true };
        if (Icon != null) tray.Icon = Icon;
        tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };
    }
    ToolStripMenuItem TrayItem(string text, Action a)
    {
        var it = new ToolStripMenuItem(text);
        it.Click += (s, e) => a();
        return it;
    }
    void ShowFromTray()
    {
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        wall.Resume();
        Activate(); BringToFront();
    }

    // ---------- обновления ----------
    void CheckUpdates(bool manual)
    {
        if (manual) { updStatus.Text = "Проверяю…"; updCheck.Enabled = false; }
        Updater.Check(info =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke((Action)(() =>
            {
                updCheck.Enabled = true;
                if (!info.Ok) { if (manual) updStatus.Text = info.Error; return; }
                if (!info.Newer)
                {
                    updFound = null; updInstall.Enabled = false;
                    if (manual) updStatus.Text = "У вас последняя версия (" + Updater.CurrentText + ").";
                    return;
                }
                updFound = info; updInstall.Enabled = true;
                updStatus.Text = "Доступна версия " + info.Version + ". Нажмите «Скачать и установить».";
                if (!manual)
                {
                    status.Text = "Доступно обновление " + info.Version + " — Настройки → Обновления";
                    if (MessageBox.Show(this, "Доступна новая версия " + info.Version + " (у вас " + Updater.CurrentText + ").\n\nОбновить сейчас? Программа перезапустится.",
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes) InstallUpdate();
                }
            }));
        });
    }

    void InstallUpdate()
    {
        if (updFound == null) return;
        updInstall.Enabled = false; updCheck.Enabled = false;
        updBar.Value = 0; updBar.Visible = true;
        updStatus.Text = "Скачиваю версию " + updFound.Version + "…";
        Updater.DownloadAndRun(updFound,
            p => { if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)(() => updBar.Value = Math.Max(0, Math.Min(100, p)))); },
            err =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() =>
                {
                    if (err == null) { updStatus.Text = "Устанавливаю… программа перезапустится."; Application.Exit(); return; }
                    updBar.Visible = false; updCheck.Enabled = true; updInstall.Enabled = true;
                    updStatus.Text = "Не удалось обновить: " + err;
                }));
            });
    }

    // ---------- program icon ----------
    void ChooseIcon()
    {
        using (var d = new OpenFileDialog { Title = "Выберите иконку", Filter = "Картинки|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico|Все файлы|*.*" })
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            try { AppIcon.SetCustom(d.FileName); }
            catch (Exception ex) { MessageBox.Show(this, "Не удалось взять эту картинку: " + ex.Message, "Иконка"); return; }
        }
        IconChanged("Иконка заменена");
    }
    void ResetIcon() { AppIcon.Reset(); IconChanged("Возвращена стандартная иконка"); }
    void IconChanged(string message)
    {
        AppIcon.Apply(this);
        if (tray != null && Icon != null) tray.Icon = Icon;
        iconReset.Enabled = AppIcon.IsCustom;
        Invalidate(true);
        status.Text = message;
    }

    // ---------- colour theme ----------
    void ThemePicked(int i)
    {
        if (i >= Theme.Presets.Length)
        {
            using (var d = new ColorDialog { Color = customColor, FullOpen = true, AnyColor = true })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                customColor = d.Color;
            }
            themePicker.Custom = customColor;
        }
        themeIndex = i;
        themePicker.Selected = i;
        ChangeTheme();
        status.Text = "Цвет интерфейса: " + Theme.ThemeName(i);
    }
    void ChangeTheme()
    {
        Color[] before = Theme.Palette();
        Theme.ApplyIndex(themeIndex, customColor);
        Recolor(this, before, Theme.Palette());
        themeName.Text = "Тема: " + Theme.ThemeName(themeIndex);
        wall.ThemeChanged();
        Invalidate(true);
        Save_();
    }
    // controls keep the colours they were created with, so swap the old palette for the new one
    static Color MapColor(Color c, Color[] from, Color[] to)
    {
        int v = c.ToArgb();
        for (int i = 0; i < from.Length; i++) if (from[i].ToArgb() == v) return to[i];
        return c;
    }
    static void Recolor(Control c, Color[] from, Color[] to)
    {
        Color f = MapColor(c.ForeColor, from, to), b = MapColor(c.BackColor, from, to);
        if (f.ToArgb() != c.ForeColor.ToArgb()) c.ForeColor = f;
        if (b.ToArgb() != c.BackColor.ToArgb()) c.BackColor = b;
        foreach (Control child in c.Controls) Recolor(child, from, to);
    }

    // ---------- голос ----------
    void BuildVoicePage()
    {
        buildPage = pageVoice;
        Header(pageVoice, "Голос", "Меняет голос микрофона в реальном времени: студийный шумодав, пресеты, высота тона и эквалайзер");
        // всё содержимое — в собственной прокручиваемой области под заголовком (см. ScrollView в UiKit.cs)
        voiceView = new ScrollView { Left = 0, Top = 100, Width = 780, Height = 580 };
        voiceView.Content.Height = 782;
        pageVoice.Controls.Add(voiceView);
        buildPage = voiceView.Content;
        voiceBuilding = true;

        int n;
        voicePreset = int.TryParse(Get("vpreset", "0"), out n) && n >= 0 && n < VoicePresets.Names.Length ? n : 0;
        voiceEffect = int.TryParse(Get("veffect", ""), out n) && n >= 0 && n <= VoicePresets.FxCave ? n : VoicePresets.Effect[voicePreset];
        int pitch = int.TryParse(Get("vpitch", ""), out n) ? Math.Max(-12, Math.Min(12, n)) : VoicePresets.Pitch[voicePreset];
        var eqv = (int[])VoicePresets.Eq[voicePreset].Clone();
        string[] saved = Get("veq", "").Split(new char[] { ',' });
        if (saved.Length == 5)
            for (int i = 0; i < 5; i++) if (int.TryParse(saved[i], out n)) eqv[i] = Math.Max(-EqPanel.Range, Math.Min(EqPanel.Range, n));

        // пресеты
        // студийный микрофон: одна кнопка включает всю цепочку
        studioOn = Get("vstudio", "0") == "1";
        var gs = Section("Студийный микрофон", 4, 190);
        studioBtn = Btn(gs, "", 20, 44, 300, ToggleStudio);
        studioBtn.Height = 38;
        Lbl(gs, "Срез низов, шумодав, компрессор, деэссер, лимитер", 340, 54);
        stNoise = StudioSlider(gs, "Шумоподавление", 96, "vnoise", 60, out stNoiseV);
        stComp = StudioSlider(gs, "Компрессия", 124, "vcomp", 50, out stCompV);
        stClar = StudioSlider(gs, "Чёткость голоса", 152, "vclar", 50, out stClarV);
        UpdateStudioButton();

        var gp = Section("Голос", 202, 142);
        for (int i = 0; i < VoicePresets.Names.Length; i++)
        {
            int idx = i;
            var b = Btn(gp, VoicePresets.Names[i], 20 + (i % 4) * 174, 46 + (i / 4) * 48, 162, () => ApplyVoicePreset(idx));
            b.Height = 38; b.Primary = i == voicePreset;
            voiceBtn[i] = b;
        }

        // эквалайзер и высота
        var ge = Section("Эквалайзер", 352, 206);
        eqPanel = new EqPanel { Left = 20, Top = 44, Width = 684, Height = 122 };
        eqPanel.SetGains(eqv);
        eqPanel.Changed += (s, e) => { if (!voiceBuilding) PushVoice(); };
        eqPanel.Committed += (s, e) => Save_();
        ge.Controls.Add(eqPanel);
        Lbl(ge, "Высота, полутоны", 20, 176);
        pitchSlider = new Slider { Left = 200, Top = 170, Width = 430, Minimum = -12, Maximum = 12 };
        pitchSlider.Value = pitch;
        pitchValue = new Label { Left = 638, Top = 176, Width = 46, Height = 20, TextAlign = ContentAlignment.MiddleRight, ForeColor = Theme.Text, BackColor = Color.Transparent };
        UpdatePitchLabel();
        pitchSlider.ValueChanged += (s, e) => { UpdatePitchLabel(); if (!voiceBuilding) PushVoice(); };
        pitchSlider.Committed += (s, e) => Save_();
        ge.Controls.Add(pitchSlider); ge.Controls.Add(pitchValue);

        // устройства и запуск
        var gd = Section("Устройства", 566, 196);
        Lbl(gd, "Микрофон", 20, 50);
        micCombo = Combo(gd, 200, 44, new[] { "По умолчанию|-1" }, "0");
        Lbl(gd, "Вывод (куда отправить)", 20, 88);
        outCombo = Combo(gd, 200, 82, new[] { "По умолчанию|-1" }, "0");
        Lbl(gd, "Слышать себя (лучше в наушниках)", 20, 126);
        monToggle = new Toggle { Left = 640, Top = 122, Width = 44, Height = 24, Checked = Get("vmon", "0") == "1" };
        monToggle.CheckedChanged += (s, e) => { if (voiceBuilding) return; Save_(); if (voice.Running) RestartVoice(); };
        gd.Controls.Add(monToggle);
        voiceStart = Btn(gd, "Включить изменение голоса", 20, 152, 440, ToggleVoice);
        voiceStart.Primary = true; voiceStart.Height = 36;
        meter = new LevelMeter { Left = 476, Top = 152, Width = 228, Height = 36 };
        gd.Controls.Add(meter);
        micCombo.SelectedIndexChanged += (s, e) => { if (voiceBuilding) return; Save_(); if (voice.Running) RestartVoice(); };
        outCombo.SelectedIndexChanged += (s, e) => { if (voiceBuilding) return; Save_(); if (voice.Running) RestartVoice(); };

        voiceTimer = new System.Windows.Forms.Timer { Interval = 40 };
        voiceTimer.Tick += (s, e) =>
        {
            if (!voice.Running) return;
            if (voice.Faulted) { StopVoice(); status.Text = "Звук остановился: устройство перестало отвечать. Включите изменение голоса заново."; return; }
            if (Visible && currentPage == pageVoice) meter.SetPeak(voice.Level);
        };

        FillVoiceDevices(Get("vin", null), Get("vout", null));
        voiceBuilding = false;
        PushVoice();
    }

    void FillDevices(ComboBox c, List<string> names, string keep, bool preferVirtual)
    {
        var codes = new List<string>();
        c.Items.Clear();
        c.Items.Add("По умолчанию"); codes.Add("-1");
        for (int i = 0; i < names.Count; i++) { c.Items.Add(names[i]); codes.Add(i.ToString()); }
        int sel = 0;
        if (keep != null)
        {
            for (int i = 0; i < names.Count; i++) if (names[i] == keep) { sel = i + 1; break; }
        }
        else if (preferVirtual)
        {
            for (int i = 0; i < names.Count; i++)
                if (names[i].IndexOf("CABLE Input", StringComparison.OrdinalIgnoreCase) >= 0 || names[i].IndexOf("VoiceMeeter Input", StringComparison.OrdinalIgnoreCase) >= 0) { sel = i + 1; break; }
        }
        c.Tag = codes.ToArray();
        c.SelectedIndex = sel;
    }
    void FillVoiceDevices(string keepIn, string keepOut)
    {
        FillDevices(micCombo, VoiceEngine.InputDevices(), keepIn, false);
        FillDevices(outCombo, VoiceEngine.OutputDevices(), keepOut, true);
    }
    // обновить списки при открытии вкладки (например, после подключения гарнитуры или VB-Cable)
    void RefreshVoiceDevices()
    {
        if (micCombo == null || outCombo == null) return;
        string mi = micCombo.SelectedItem as string, mo = outCombo.SelectedItem as string;
        bool was = voiceBuilding; voiceBuilding = true;
        try { FillVoiceDevices(mi ?? Get("vin", null), mo ?? Get("vout", null)); }
        finally { voiceBuilding = was; }
    }

    void UpdatePitchLabel()
    {
        int v = pitchSlider.Value;
        pitchValue.Text = v > 0 ? "+" + v : v.ToString();
    }
    void PushVoice() { voice.SetParams(pitchSlider.Value, eqPanel.Gains, voiceEffect); PushStudio(); }
    void PushStudio()
    {
        if (stNoise == null || stComp == null || stClar == null) return;
        voice.SetStudio(studioOn, stNoise.Value, stComp.Value, stClar.Value);
    }
    Slider StudioSlider(Control p, string text, int y, string key, int def, out Label valueLabel)
    {
        int v;
        if (!int.TryParse(Get(key, def.ToString()), out v)) v = def;
        Lbl(p, text, 20, y + 6);
        var sl = new Slider { Left = 200, Top = y, Width = 430, Minimum = 0, Maximum = 100 };
        sl.Value = Math.Max(0, Math.Min(100, v));
        var lab = new Label { Left = 638, Top = y + 6, Width = 46, Height = 20, TextAlign = ContentAlignment.MiddleRight, ForeColor = Theme.Text, BackColor = Color.Transparent, Text = sl.Value + "%" };
        sl.ValueChanged += (s, e) => { lab.Text = sl.Value + "%"; if (!voiceBuilding) PushStudio(); };
        sl.Committed += (s, e) => Save_();
        p.Controls.Add(sl); p.Controls.Add(lab);
        valueLabel = lab;
        return sl;
    }
    void UpdateStudioButton()
    {
        studioBtn.Text = studioOn ? "Студийный звук: включён" : "Студийный звук: выключен";
        studioBtn.Primary = !studioOn;
        studioBtn.Invalidate();
    }
    void ToggleStudio()
    {
        studioOn = !studioOn;
        UpdateStudioButton();
        PushStudio(); Save_();
        if (!studioOn) { status.Text = "Студийная обработка выключена"; return; }
        if (!voice.Running)
        {
            // Автозапуск только если голос уходит на виртуальный кабель. Иначе он пошёл бы в динамики/наушники — вы бы слышали себя.
            int outDev; int.TryParse(Code(outCombo), out outDev);
            if (outDev < 0)
            {
                status.Text = "Студийный звук включён. Чтобы он заработал, выберите «Вывод» — виртуальный кабель (например CABLE Input) — и нажмите «Включить изменение голоса». На динамики по умолчанию я его не запускаю: вы бы слышали себя.";
                return;
            }
            ToggleVoice();
            return;
        }
        status.Text = "Студийная обработка включена: шумодав, компрессор и коррекция тембра работают на лету.";
    }
    void ApplyVoicePreset(int i)
    {
        voicePreset = i; voiceEffect = VoicePresets.Effect[i];
        voiceBuilding = true;
        pitchSlider.Value = VoicePresets.Pitch[i];
        eqPanel.SetGains(VoicePresets.Eq[i]);
        voiceBuilding = false;
        UpdatePitchLabel();
        for (int k = 0; k < voiceBtn.Length; k++) { voiceBtn[k].Primary = k == i; voiceBtn[k].Invalidate(); }
        PushVoice(); Save_();
    }
    void SaveVoice()
    {
        if (eqPanel == null || pitchSlider == null || micCombo == null || outCombo == null || monToggle == null) return;
        cfg["vpreset"] = voicePreset.ToString();
        cfg["veffect"] = voiceEffect.ToString();
        cfg["vpitch"] = pitchSlider.Value.ToString();
        cfg["veq"] = string.Join(",", Array.ConvertAll(eqPanel.Gains, g => g.ToString()));
        string mi = micCombo.SelectedItem as string, mo = outCombo.SelectedItem as string;
        if (mi != null) cfg["vin"] = mi;
        if (mo != null) cfg["vout"] = mo;
        cfg["vmon"] = monToggle.Checked ? "1" : "0";
        if (stNoise != null && stComp != null && stClar != null)
        {
            cfg["vstudio"] = studioOn ? "1" : "0";
            cfg["vnoise"] = stNoise.Value.ToString(); cfg["vcomp"] = stComp.Value.ToString(); cfg["vclar"] = stClar.Value.ToString();
        }
    }
    void ToggleVoice()
    {
        if (voice.Running) { StopVoice(); status.Text = "Изменение голоса выключено"; return; }
        if (!tabOn[4]) return;
        PushVoice();
        int inDev, outDev;
        int.TryParse(Code(micCombo), out inDev);
        int.TryParse(Code(outCombo), out outDev);
        string err = voice.Start(inDev, outDev, monToggle.Checked ? -1 : -2);
        if (err != null)
        {
            status.Text = err;
            if (Visible) MessageBox.Show(this, err, "Голос", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        voiceStart.Text = "Выключить изменение голоса"; voiceStart.Primary = false; voiceStart.Invalidate();
        meter.Active = true; meter.Clear();
        voiceTimer.Start();
        status.Text = outDev < 0
            ? "Голос идёт на динамики по умолчанию: используйте наушники, иначе будет эхо."
            : "Голос идёт на «" + outCombo.SelectedItem + "». В Discord или игре выберите соответствующий вход как микрофон (для VB-Cable — «CABLE Output»).";
    }
    void StopVoice()
    {
        if (voiceTimer != null) voiceTimer.Stop();
        voice.Stop();
        if (voiceStart != null) { voiceStart.Text = "Включить изменение голоса"; voiceStart.Primary = true; voiceStart.Invalidate(); }
        if (meter != null) { meter.Active = false; meter.Clear(); }
    }
    void RestartVoice() { StopVoice(); ToggleVoice(); }

    // ---------- tabs ----------
    bool HkActive(int id)
    {
        if (id < 1 || id >= on.Length || master == null) return false;
        int tab = Array.IndexOf(TabHk, id);
        if (tab < 0 || tab >= tabOn.Length) return false;
        return master.Checked && on[id] && tabOn[tab] && hot[id] != null;
    }
    void TabToggled(int i)
    {
        tabOn[i] = tabToggle[i].Checked;
        if (i == 4 && !tabOn[4]) StopVoice();
        if (i == 1 && !tabOn[1]) StopClicker();   // no way to stop it from the keyboard or window afterwards
        ApplyTabs();
        Unregister(); if (IsHandleCreated) Register();
        Refresh_(); Save_();
        status.Text = tabOn[i] ? "Вкладка показана" : "Вкладка скрыта, её горячая клавиша отключена";
    }
    // show/hide sidebar items and close the gaps
    void ApplyTabs()
    {
        RoundButton[] navs = { navTranslate, navTools, navMusic, navCursor, navVoice };
        Panel[] pages = { pageTranslate, pageTools, pageMusic, pageCursor, pageVoice };
        float sc = navTranslate.Height / 42f;   // 1 before the window is scaled, the DPI factor afterwards
        int y = 108;
        for (int i = 0; i < 5; i++)
        {
            navs[i].Visible = tabOn[i];
            if (tabOn[i]) { navs[i].Top = (int)Math.Round(y * sc); y += 48; }
        }
        for (int i = 0; i < 5; i++)
            if (!tabOn[i] && currentPage == pages[i]) { ShowFirstVisible(); break; }
    }

    Card Section(string t, int top, int h) { var c = new Card { Text = t, Left = 28, Top = top, Width = 724, Height = h }; buildPage.Controls.Add(c); return c; }
    void Note(Control p, string t, int y) { p.Controls.Add(new Label { Text = t, Left = 31, Top = y, AutoSize = true, ForeColor = Theme.Muted, BackColor = Color.Transparent }); }
    void Lbl(Control p, string t, int x, int y) { p.Controls.Add(new Label { Text = t, Left = x, Top = y, AutoSize = true, UseMnemonic = false, BackColor = Color.Transparent, ForeColor = Theme.Muted }); }
    RoundButton Btn(Control p, string t, int x, int y, int w, Action a)
    {
        var b = new RoundButton { Text = t, Left = x, Top = y, Width = w, Height = 32 };
        b.Click += (s, e) => a();
        p.Controls.Add(b);
        return b;
    }
    Toggle Switch(Control p, int x, int y, bool value)
    {
        var t = new Toggle { Left = x, Top = y, Width = 44, Height = 24, Checked = value };
        t.CheckedChanged += (s, e) => HotkeysChanged();
        p.Controls.Add(t);
        return t;
    }
    // "hotkey: [F8] [switch]" row at the bottom of a card
    void HotRow(Control p, int id, int y)
    {
        Lbl(p, "Нажмите на клавишу, чтобы сменить", 20, y + 8);
        hotBtn[id] = Btn(p, "", 524, y, 96, () => Rebind(id));
        hotBtn[id].Cap = true;
        hotBtn[id].Height = 36;
        toggle[id] = Switch(p, 640, y + 6, on[id]);
    }
    void HotkeysChanged()
    {
        if (toggle[HK_MUSIC] == null) return;   // still building the window
        for (int i = 1; i <= 4; i++) on[i] = toggle[i].Checked;
        Unregister();
        status.Text = master.Checked ? "Настройки горячих клавиш сохранены" : "Все горячие клавиши отключены";
        if (IsHandleCreated) Register();
        Refresh_(); Save_();
    }
    ComboBox Combo(Control p, int x, int y, string[] items, string index)
    {
        var c = new FlatCombo { Left = x, Top = y, Width = 484, Height = 30, BackColor = Theme.Field, ForeColor = Theme.Text };
        foreach (var i in items) c.Items.Add(i.Split(new char[] { '|' })[0]);
        var codes = new string[items.Length];
        for (int n = 0; n < items.Length; n++) codes[n] = items[n].Split(new char[] { '|' })[1];
        c.Tag = codes;
        int sel; int.TryParse(index, out sel);
        c.SelectedIndex = sel >= 0 && sel < items.Length ? sel : 0;
        Theme.StyleCombo(c);
        p.Controls.Add(c);
        return c;
    }
    static string Code(ComboBox c) { return ((string[])c.Tag)[c.SelectedIndex]; }

    // ---------- window painting ----------
    protected override void OnPaintBackground(PaintEventArgs e) { Backdrop.Paint(e.Graphics, this, false); }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        float k = g.DpiX / 96f;
        int x = (int)(240 * k), y = (int)(680 * k);
        using (var b = new SolidBrush(Color.FromArgb(Backdrop.Active ? 65 : 28, 8, 9, 13)))
            g.FillRectangle(b, x, y, ClientSize.Width - x, ClientSize.Height - y);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, 256 * k, 696 * k, 8 * k, 8 * k);
    }
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        wall.Resize(ClientSize);
        string name = Get("wall", "");
        string file = name.Length > 0 ? Path.Combine(WallpaperLibrary.Dir, name) : null;
        if (file != null && File.Exists(file)) wall.Load(file); else wall.Load(null);
    }
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (wall == null) return;
        if (WindowState == FormWindowState.Minimized) wall.Pause(); else wall.Resume();
    }

    // ---------- wallpapers ----------
    void OnWallChanged()
    {
        if (IsHandleCreated && Visible && WindowState != FormWindowState.Minimized) Invalidate(true);
    }
    void OnWallFailed(string message)
    {
        cfg["wall"] = "";
        if (wallList != null) wallList.Selected = 0;
        if (wallRemove != null) wallRemove.Enabled = false;
        status.Text = "Обои остановлены: " + message.Replace("\n", " ");
        Save_();
        MessageBox.Show(this, message, "Обои");
    }
    void ReloadWallList()
    {
        wallListLoaded = true;
        foreach (var it in wallList.Items) if (it.Thumb != null) it.Thumb.Dispose();
        wallList.Items.Clear();
        string current = Get("wall", "");
        int sel = 0;
        foreach (string f in WallpaperLibrary.List())
        {
            WallKind kind = WallpaperLibrary.KindOf(f);
            Bitmap thumb = null;
            try { thumb = WallpaperLibrary.Thumb(f, kind, 266, 150); } catch { }
            wallList.Items.Add(new WallpaperList.Item { Path = f, Kind = kind, Thumb = thumb, Name = Path.GetFileNameWithoutExtension(f) });
            if (Path.GetFileName(f) == current) sel = wallList.Items.Count;
        }
        wallList.Selected = sel;
        wallRemove.Enabled = sel > 0;
    }
    void WallpaperPicked()
    {
        int i = wallList.Selected;
        ApplyWallpaper(i <= 0 ? null : wallList.Items[i - 1].Path);
    }
    void ApplyWallpaper(string file)
    {
        status.Text = file == null ? "Обои отключены" : "Загружаю обои…";
        bool ok = wall.Load(file);
        if (!ok)
        {
            file = null;
            wallList.Selected = 0;
            MessageBox.Show(this, "Не удалось показать обои: " + wall.Error, "Обои");
        }
        cfg["wall"] = file == null ? "" : Path.GetFileName(file);
        wallRemove.Enabled = file != null;
        if (ok) status.Text = file == null ? "Обои отключены" : "Обои применены: " + Path.GetFileNameWithoutExtension(file);
        Save_();
    }
    void AddWallpapers()
    {
        using (var d = new OpenFileDialog { Title = "Выберите обои", Filter = WallpaperLibrary.Filter, Multiselect = true })
            if (d.ShowDialog(this) == DialogResult.OK) AddWallpaperFiles(d.FileNames);
    }
    void AddWallpaperFiles(string[] files)
    {
        string last = null;
        var bad = new List<string>();
        foreach (string f in files)
        {
            try { last = WallpaperLibrary.Add(f); }
            catch (Exception ex) { bad.Add(Path.GetFileName(f) + ": " + ex.Message); }
        }
        if (last != null)
        {
            cfg["wall"] = Path.GetFileName(last);
            ReloadWallList();
            ApplyWallpaper(last);
            wallList.Selected = wallList.Items.FindIndex(it => it.Path == last) + 1;
        }
        if (bad.Count > 0) MessageBox.Show(this, "Не добавлено:\n" + string.Join("\n", bad.ToArray()), "Обои");
    }
    void RemoveWallpaper()
    {
        int i = wallList.Selected;
        if (i <= 0) return;
        string file = wallList.Items[i - 1].Path;
        if (MessageBox.Show(this, "Удалить обои «" + Path.GetFileNameWithoutExtension(file) + "» из программы?", "Обои", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        wall.Load(null);   // release the file first
        cfg["wall"] = "";
        try { File.Delete(file); status.Text = "Обои удалены"; }
        catch (Exception ex) { status.Text = "Не удалось удалить файл: " + ex.Message; }
        ReloadWallList();
        Save_();
    }
    void OpenWallFolder()
    {
        try
        {
            Directory.CreateDirectory(WallpaperLibrary.Dir);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + WallpaperLibrary.Dir + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) { status.Text = "Не удалось открыть папку: " + ex.Message; }
    }
    // files dragged from Explorer onto the window become wallpapers
    void HookDrop(Control c)
    {
        c.AllowDrop = true;
        c.DragEnter += (s, e) => { e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
        c.DragDrop += (s, e) =>
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null) return;
            ShowSettingsPage();
            ShowSettingsTab(1);
            AddWallpaperFiles(files);
        };
        foreach (Control child in c.Controls) if (child is Panel) HookDrop(child);
    }

    // ---------- settings ----------
    string Get(string k, string def) { string v; return cfg.TryGetValue(k, out v) ? v : def; }
    static string Pack(Target t) { return t.Mouse + "," + t.Vk + "," + t.Scan + "," + (t.Extended ? 1 : 0); }
    static Target Unpack(string s, Target def)
    {
        try { var p = s.Split(new char[] { ',' }); return new Target { Mouse = int.Parse(p[0]), Vk = int.Parse(p[1]), Scan = int.Parse(p[2]), Extended = p[3] == "1" }; }
        catch { return def; }
    }
    void Load_()
    {
        try
        {
            foreach (var line in File.ReadAllLines(cfgPath, Encoding.UTF8))
            { int i = line.IndexOf('='); if (i > 0) cfg[line.Substring(0, i)] = line.Substring(i + 1); }
        }
        catch { }
        target = Unpack(Get("target", ""), new Target { Mouse = 1 });
        hot[HK_TRANSLATE] = Unpack(Get("hk1", ""), new Target { Vk = (int)Keys.F8 });
        hot[HK_CLICK] = Unpack(Get("hk2", ""), new Target { Vk = (int)Keys.F6 });
        hot[HK_MUSIC] = Unpack(Get("hk4", ""), new Target { Vk = (int)Keys.F7 });
        for (int i = 1; i <= 4; i++) on[i] = Get("on" + i, "1") == "1";   // 3 не используется
        int n;
        dimSetting = int.TryParse(Get("dim", "35"), out n) ? Math.Max(0, Math.Min(85, n)) : 35;
        glassSetting = int.TryParse(Get("glass", "16"), out n) ? Math.Max(0, Math.Min(70, n)) : 16;
        animSetting = Get("anim", "1") == "1";
        themeIndex = int.TryParse(Get("theme", "0"), out n) && n >= 0 && n <= Theme.Presets.Length ? n : 0;
        int rgb;
        if (int.TryParse(Get("color", ""), System.Globalization.NumberStyles.HexNumber, null, out rgb))
            customColor = Color.FromArgb(unchecked((int)0xFF000000) | (rgb & 0xFFFFFF));
        for (int i = 0; i < 5; i++) tabOn[i] = Get(TabKey(i), "1") == "1";
    }
    void Save_()
    {
        try
        {
            cfg["target"] = Pack(target);
            for (int i = 1; i <= 4; i++) { if (hot[i] == null) continue; cfg["hk" + i] = Pack(hot[i]); cfg["on" + i] = on[i] ? "1" : "0"; }
            cfg["master"] = master.Checked ? "1" : "0";
            cfg["interval"] = ((int)interval.Value).ToString();
            cfg["from"] = from.SelectedIndex.ToString();
            cfg["to"] = to.SelectedIndex.ToString();
            cfg["dim"] = dimSetting.ToString();
            cfg["glass"] = glassSetting.ToString();
            cfg["anim"] = animSetting ? "1" : "0";
            cfg["theme"] = themeIndex.ToString();
            cfg["color"] = (customColor.ToArgb() & 0xFFFFFF).ToString("X6");
            for (int i = 0; i < 5; i++) cfg[TabKey(i)] = tabOn[i] ? "1" : "0";
            SaveVoice();
            cfg.Remove("happ"); cfg.Remove("hk3"); cfg.Remove("on3");
            if (updAuto != null) cfg["autoupdate"] = updAuto.Checked ? "1" : "0";
            if (trayToggle != null) cfg["tray"] = trayToggle.Checked ? "1" : "0";
            var lines = new List<string>();
            foreach (var kv in cfg) lines.Add(kv.Key + "=" + kv.Value);
            Directory.CreateDirectory(Path.GetDirectoryName(cfgPath));
            File.WriteAllLines(cfgPath, lines.ToArray(), Encoding.UTF8);
        }
        catch { }
    }
    void Refresh_()
    {
        // Refresh can be requested while the form is still being constructed.
        if (targetBtn != null) targetBtn.Text = target != null ? target.Name : "Левая кнопка мыши";
        for (int i = 1; i <= 4; i++)
        {
            if (hotBtn[i] == null) continue;
            bool active = HkActive(i);
            hotBtn[i].Text = hot[i] != null ? ((Keys)hot[i].Vk).ToString() : "—";
            hotBtn[i].ForeColor = active ? Theme.Text : Theme.Muted;
            hotBtn[i].Invalidate();
        }
        RoundButton[] navs = { navTranslate, navTools, navMusic };
        int[] ids = { HK_TRANSLATE, HK_CLICK, HK_MUSIC };
        for (int n = 0; n < navs.Length; n++)
        {
            if (navs[n] == null) continue;
            navs[n].Hint = HkActive(ids[n]) && hot[ids[n]] != null ? ((Keys)hot[ids[n]].Vk).ToString() : "";
            navs[n].Invalidate();
        }
        if (clickBtn != null)
        {
            clickBtn.Text = clicking ? "Стоп" : "Старт";
            clickBtn.Primary = !clicking; clickBtn.Color = Theme.Danger;
            clickBtn.Invalidate();
        }
        if (targetBtn != null) targetBtn.Invalidate();
    }

    // ---------- hotkeys ----------
    void Register()
    {
        var failed = new List<string>();
        for (int i = 1; i <= 4; i++)
            if (HkActive(i) && !Native.RegisterHotKey(Handle, i, 0x4000, (uint)hot[i].Vk)) failed.Add(((Keys)hot[i].Vk).ToString());
        if (failed.Count > 0) status.Text = "Заняты другой программой: " + string.Join(", ", failed.ToArray());
    }
    void Unregister() { for (int i = 1; i <= 4; i++) Native.UnregisterHotKey(Handle, i); }
    protected override void OnShown(EventArgs e) { base.OnShown(e); Register(); }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { int dark = 1; Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4); } catch { }   // dark title bar
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x312)
        {
            int id = (int)m.WParam;
            if (id == HK_TRANSLATE) DoTranslate();
            else if (id == HK_CLICK) ToggleClicker();
            else if (id == HK_MUSIC) RecognizePcMusic();
            else if (id == HK_ESC) CloseOverlay();
        }
        base.WndProc(ref m);
    }
    Target CaptureKey(bool mouse)
    {
        StopClicker();
        Unregister();
        try { using (var f = new CaptureForm(mouse)) return f.ShowDialog(this) == DialogResult.OK ? f.Result : null; }
        finally { Register(); }
    }
    void Rebind(int id)
    {
        var t = CaptureKey(false);
        if (t == null) return;
        bool busy = target.Mouse == 0 && target.Vk == t.Vk;
        for (int i = 1; i <= 4; i++) if (i != id && hot[i].Vk == t.Vk) busy = true;
        if (busy) { MessageBox.Show(this, "Эта клавиша уже используется.", Text); return; }
        Unregister(); hot[id] = t; status.Text = "Клавиша назначена"; Register();
        Refresh_(); Save_();
    }
    void ChooseTarget()
    {
        var t = CaptureKey(true);
        if (t == null) return;
        if (t.Mouse == 0)
            for (int i = 1; i <= 4; i++)
                if (hot[i].Vk == t.Vk) { MessageBox.Show(this, "Эта клавиша назначена горячей. Сначала смените горячую клавишу.", Text); return; }
        target = t; Refresh_(); Save_();
    }

    // ---------- autoclicker ----------
    void ToggleClicker()
    {
        if (clicking) { StopClicker(); return; }
        if (clicker != null && clicker.IsAlive) return;
        var t = target;
        int ms = (int)interval.Value;
        clicking = true;
        clicker = new Thread(() =>
        {
            // short pause so that the Start button is not clicked by the clicker itself
            for (int i = 0; i < 100 && clicking; i++) Thread.Sleep(10);
            while (clicking)
            {
                t.Send(true);
                Thread.Sleep(Math.Min(20, ms / 2));
                t.Send(false);
                var sw = Stopwatch.StartNew();
                long rest = ms - Math.Min(20, ms / 2);
                while (clicking && sw.ElapsedMilliseconds < rest) Thread.Sleep((int)Math.Min(10, Math.Max(1, rest - sw.ElapsedMilliseconds)));
            }
        }) { IsBackground = true };
        clicker.Start();
        status.Text = HkActive(HK_CLICK) ? "Автокликер включён (начнёт через 1 сек)" : "Клавиша выключена: остановить можно кнопкой «Стоп»";
        Refresh_(); Save_();
    }
    void StopClicker()
    {
        if (!clicking) return;
        clicking = false;
        if (clicker != null) clicker.Join(500);
        status.Text = "Автокликер остановлен";
        Refresh_();
    }

    // ---------- translation ----------
    void DoTranslate()
    {
        if (translating) return;
        translating = true;
        CloseOverlay();
        StopClicker();
        Save_();
        Opacity = 0;
        Application.DoEvents(); Thread.Sleep(150);
        Bitmap shot = null;
        Rectangle area = Rectangle.Empty;
        try { using (var f = new SelectForm()) if (f.ShowDialog() == DialogResult.OK) { shot = f.Result; area = f.Area; } }
        catch (Exception ex) { status.Text = ex.Message; }
        Opacity = 1;
        if (shot == null) { translating = false; return; }
        string lang = Code(from), dest = Code(to);
        status.Text = "Распознаю и перевожу…";
        ThreadPool.QueueUserWorkItem(_ =>
        {
            string result;
            try
            {
                string original = Translator.Ocr(shot, lang).Replace("\r\n", "\n");
                if (original == "") result = "Текст не найден. Выделите область покрупнее.";
                else result = Translator.Translate(original, lang, dest);
            }
            catch (WebException ex) { result = "Нет связи с сервисом перевода: " + ex.Message; }
            catch (Exception ex) { result = ex.Message; }
            finally { shot.Dispose(); }
            BeginInvoke((Action)(() => { translating = false; status.Text = "Готово. Клик по переводу или Esc закрывает его"; ShowOverlay(result, area); }));
        });
    }
    void ShowOverlay(string text, Rectangle area)
    {
        CloseOverlay();
        overlay = new Overlay(text, area);
        overlay.FormClosed += (s, e) => { Native.UnregisterHotKey(Handle, HK_ESC); overlay = null; };
        Native.RegisterHotKey(Handle, HK_ESC, 0, (uint)Keys.Escape);   // only while the translation is visible
        overlay.Show();
    }
    void CloseOverlay() { if (overlay != null) overlay.Close(); }

    // ---------- recognize music playing on this PC using Shazam's catalog ----------
    void RecognizePcMusic()
    {
        if (recognizingMusic) return;
        string helper = GetMusicHelper();
        if (helper == null)
        {
            status.Text = "В этой сборке нет модуля распознавания (он собирается через GitHub). Показываю только анимацию.";
            musicWave.Begin();
            var demo = new System.Windows.Forms.Timer { Interval = 6000 };
            demo.Tick += (s2, e2) => { demo.Stop(); demo.Dispose(); musicWave.End(); };
            demo.Start();
            return;
        }
        recognizingMusic = true;
        if (trackCover != null) trackCover.Visible = false;
        if (trackTitle != null) trackTitle.Visible = false;
        if (trackArtist != null) trackArtist.Visible = false;
        if (copyTrackButton != null) { copyTrackButton.Visible = false; copyTrackButton.Enabled = false; }
        if (trackRevealTimer != null) trackRevealTimer.Stop();
        recognizeButton.Text = "Запись и распознавание…";
        recognizeButton.Enabled = false;
        musicWave.Begin();
        status.Text = "Включите музыку на компьютере. Записываю системный звук…";
        ThreadPool.QueueUserWorkItem(_ =>
        {
            string output = "";
            try
            {
                var psi = new ProcessStartInfo(helper)
                {
                    WorkingDirectory = Application.StartupPath,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using (var proc = Process.Start(psi))
                {
                    string stderr = proc.StandardError.ReadToEnd();
                    output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit();
                    if (proc.ExitCode != 0 && output.Trim() == "") output = stderr;
                }
            }
            catch (Exception ex) { output = ex.Message; }
            string title = "", artist = "", url = "", imageUrl = "", message = "";
            string resultStatus = "error";
            try
            {
                var lines = output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var line in lines)
                {
                    var obj = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(line);
                    object v;
                    if (!obj.TryGetValue("status", out v)) continue;
                    resultStatus = Convert.ToString(v);
                    if (obj.TryGetValue("title", out v)) title = Convert.ToString(v);
                    if (obj.TryGetValue("artist", out v)) artist = Convert.ToString(v);
                    if (obj.TryGetValue("url", out v)) url = Convert.ToString(v);
                    if (obj.TryGetValue("image", out v)) imageUrl = Convert.ToString(v);
                    if (obj.TryGetValue("message", out v)) message = Convert.ToString(v);
                }
            }
            catch { message = output.Trim(); }
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke((Action)(() =>
            {
                recognizingMusic = false;
                musicWave.End();
                recognizeButton.Enabled = true;
                recognizeButton.Text = "Распознать музыку (12 секунд)";
                if (resultStatus == "success")
                {
                    status.Text = "Найдено: " + artist + " — " + title;
                    trackTitle.Text = title;
                    trackArtist.Text = artist;
                    currentCoverUrl = imageUrl;
                    copyTrackButton.Enabled = true;
                    LoadTrackCover(imageUrl);
                    AnimateTrackReveal();
                }
                else status.Text = message.Length > 0 ? message : "Не удалось распознать музыку. Проверьте, что звук ПК воспроизводится.";
            }));
        });
    }

    // The music helper is embedded inside Podruchny.exe, so the program is one self-contained file.
    // It is unpacked to %LOCALAPPDATA%\Podruchny on first use; no Python, BAT or other files are needed.
    static string GetMusicHelper()
    {
        try
        {
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            using (var res = asm.GetManifestResourceStream("Podruchny.music_recognizer.exe"))
            {
                if (res == null) return null;
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Podruchny");
                Directory.CreateDirectory(dir);
                string target = Path.Combine(dir, "music_recognizer.exe");
                if (!File.Exists(target) || new FileInfo(target).Length != res.Length)
                    using (var f = new FileStream(target, FileMode.Create, FileAccess.Write))
                        res.CopyTo(f);
                return target;
            }
        }
        catch { return null; }
    }

    void CopyRecognizedTrack()
    {
        if (trackTitle == null || trackTitle.Text == "Пока ничего не распознано") return;
        string value = (trackArtist.Text + " — " + trackTitle.Text).Trim(' ', '—');
        try { Clipboard.SetText(value); status.Text = "Скопировано: " + value; }
        catch (Exception ex) { status.Text = "Не удалось скопировать: " + ex.Message; }
    }

    void AnimateTrackReveal()
    {
        // Плавное появление найденной композиции: карточка как бы выезжает снизу.
        if (trackCover == null || trackTitle == null || trackArtist == null) return;
        Control[] controls = new Control[] { trackCover, trackTitle, trackArtist, copyTrackButton };
        trackCover.Visible = true;
        trackTitle.Visible = true;
        trackArtist.Visible = true;
        copyTrackButton.Visible = true;
        trackRevealTargets = new Point[controls.Length];
        for (int i = 0; i < controls.Length; i++)
        {
            trackRevealTargets[i] = controls[i].Location;
            controls[i].Location = new Point(controls[i].Left, controls[i].Top + 16);
        }
        if (trackRevealTimer == null)
        {
            trackRevealTimer = new System.Windows.Forms.Timer();
            trackRevealTimer.Interval = 10;
            trackRevealTimer.Tick += (sender, args) =>
            {
                Control[] moving = new Control[] { trackCover, trackTitle, trackArtist, copyTrackButton };
                double t = Math.Min(1.0, trackRevealClock.Elapsed.TotalMilliseconds / 360.0);
                double eased = t < 0.5
                    ? 16.0 * t * t * t * t * t
                    : 1.0 - Math.Pow(-2.0 * t + 2.0, 5.0) / 2.0;
                for (int i = 0; i < moving.Length; i++)
                {
                    if (moving[i] == null || moving[i].IsDisposed) continue;
                    int y = trackRevealTargets[i].Y + (int)Math.Round(16.0 * (1.0 - eased));
                    moving[i].Location = new Point(trackRevealTargets[i].X, y);
                }
                if (t >= 1.0)
                {
                    for (int i = 0; i < moving.Length; i++)
                        if (moving[i] != null && !moving[i].IsDisposed) moving[i].Location = trackRevealTargets[i];
                    trackRevealTimer.Stop();
                    trackRevealClock = null;
                }
            };
        }
        trackRevealTimer.Stop();
        trackRevealClock = Stopwatch.StartNew();
        trackRevealTimer.Start();
    }

    void LoadTrackCover(string imageUrl)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        if (trackCover == null) return;
        if (trackCover.Image != null) { var old = trackCover.Image; trackCover.Image = null; old.Dispose(); }
        if (String.IsNullOrWhiteSpace(imageUrl)) { status.Text = "Трек найден, но сервис не предоставил обложку."; return; }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Image downloaded = null;
            try
            {
                using (var wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120 Safari/537.36";
                    wc.Headers[HttpRequestHeader.Accept] = "image/avif,image/webp,image/apng,image/*,*/*;q=0.8";
                    byte[] data = wc.DownloadData(imageUrl);
                    using (var ms = new MemoryStream(data)) using (var source = Image.FromStream(ms)) downloaded = new Bitmap(source);
                }
            }
            catch { }
            if (IsDisposed || !IsHandleCreated) { if (downloaded != null) downloaded.Dispose(); return; }
            BeginInvoke((Action)(() =>
            {
                if (trackCover == null || trackCover.IsDisposed) { if (downloaded != null) downloaded.Dispose(); return; }
                if (downloaded != null)
                {
                    if (trackCover.Image != null) trackCover.Image.Dispose();
                    trackCover.Image = downloaded;
                }
                else status.Text = "Трек найден. Не удалось загрузить обложку, проверь интернет.";
            }));
        });
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!exiting && e.CloseReason == CloseReason.UserClosing && trayToggle != null && trayToggle.Checked && tray != null)
        {
            e.Cancel = true;
            Hide(); wall.Pause(); Save_();
            if (!trayHintShown)
            {
                trayHintShown = true;
                tray.ShowBalloonTip(3000, "Подручный работает в трее", "Горячие клавиши продолжают работать. Значок — рядом с часами; правый клик — меню, «Выход» — закрыть совсем.", ToolTipIcon.Info);
            }
            return;
        }
        if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
        CloseOverlay(); StopClicker(); StopVoice(); Unregister(); Save_();
        wall.Dispose();
        if (trackRevealTimer != null) { trackRevealTimer.Stop(); trackRevealTimer.Dispose(); }
        if (trackCover != null && trackCover.Image != null) trackCover.Image.Dispose();
        base.OnFormClosing(e);
    }

    [STAThread]
    static void Main()
    {
        // any crash is shown on screen and saved to error.txt, so the program never dies silently
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (s, e) => Report(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (s, e) => Report(e.ExceptionObject as Exception);
        bool first;
        using (var mutex = new Mutex(true, "Podruchny_SingleInstance_" + Environment.UserName, out first))
        {
            if (!first)
            {
                MessageBox.Show("Подручный уже запущен. Он в трее — значок рядом с часами (если не виден, нажмите стрелку ^).", "Подручный");
                return;
            }
            try { Start(); }
            catch (Exception ex) { Report(ex); }
        }
    }

    static void Start()
    {
        try { Native.SetProcessDPIAware(); } catch { }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
    }

    static void Report(Exception ex)
    {
        string text = ex == null ? "Неизвестная ошибка" : ex.ToString();
        try { File.WriteAllText(Path.Combine(Application.StartupPath, "error.txt"), text, Encoding.UTF8); } catch { }
        MessageBox.Show(text, "Подручный: ошибка");
    }
}
