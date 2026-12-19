using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// ---------- Плавные переходы ----------
// Один общий таймер (~60 к/с) на всё окно. Движение считается по времени, а не по числу кадров,
// поэтому оно остаётся ровным, даже если какой-то кадр задержался.
static class Motion
{
    static readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 15 };
    static readonly List<Tween> live = new List<Tween>();
    static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

    static Motion() { timer.Tick += Tick; }
    public static double Now { get { return clock.Elapsed.TotalMilliseconds; } }

    public static void Add(Tween t)
    {
        if (!live.Contains(t)) live.Add(t);
        if (!timer.Enabled) timer.Start();
    }

    static void Tick(object sender, EventArgs e)
    {
        double now = Now;
        for (int i = live.Count - 1; i >= 0; i--)
        {
            if (i >= live.Count) continue;
            Tween t = live[i];
            if (!t.Step(now) && i < live.Count && live[i] == t) live.RemoveAt(i);
        }
        if (live.Count == 0) timer.Stop();
    }

    public static double Clamp(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
    public static double OutCubic(double t) { double u = 1 - t; return 1 - u * u * u; }
    public static double OutQuart(double t) { double u = 1 - t; return 1 - u * u * u * u; }
    // с лёгким «пружинящим» перелётом: для галочек, ползунков и маркеров
    public static double OutBack(double t) { return Back(t, 1.9); }
    public static double OutBackSoft(double t) { return Back(t, 1.0); }
    static double Back(double t, double c1) { double u = t - 1, c3 = c1 + 1; return 1 + c3 * u * u * u + c1 * u * u; }
}

// Одно плавно меняющееся число (0..1 или любое другое). Владелец перерисовывается сам.
class Tween
{
    public double Value;
    public Action<double> OnValue;      // вызывается при каждом изменении значения
    readonly Control owner;
    readonly Func<double, double> ease;
    double from, to, start, dur;
    bool running;

    public Tween(Control owner, double initial) : this(owner, initial, Motion.OutCubic) { }
    public Tween(Control owner, double initial, Func<double, double> ease)
    {
        this.owner = owner; this.ease = ease; Value = from = to = initial;
    }
    public bool Running { get { return running; } }

    // мгновенно, без анимации
    public void Jump(double v)
    {
        running = false; Value = from = to = v;
        if (OnValue != null) OnValue(Value);
        if (owner != null && !owner.IsDisposed) owner.Invalidate();
    }

    public void To(double target, double ms) { To(target, ms, 0); }
    public void To(double target, double ms, double delay)
    {
        if (target == to && (running || Value == target)) return;
        // пока элемент не показан, анимировать нечего: просто ставим значение
        if (owner == null || owner.IsDisposed || !owner.IsHandleCreated || !owner.Visible || ms <= 0) { Jump(target); return; }
        from = Value; to = target; start = Motion.Now + delay; dur = ms; running = true;
        Motion.Add(this);
    }

    internal bool Step(double now)
    {
        if (!running) return false;
        if (owner == null || owner.IsDisposed) { running = false; return false; }
        if (now < start) return true;
        double p = (now - start) / dur;
        if (p >= 1) { running = false; Value = to; }
        else Value = from + (to - from) * ease(p);
        if (OnValue != null) OnValue(Value);
        owner.Invalidate();
        return running;
    }
}

// Появление страницы: элементы по очереди (сверху вниз) мягко всплывают на своё место.
static class Entrance
{
    static readonly List<KeyValuePair<Control, Tween>> items = new List<KeyValuePair<Control, Tween>>();

    public static void Play(Control page)
    {
        if (page == null) return;
        ScrollView sv = null;
        foreach (Control c in page.Controls) { sv = c as ScrollView; if (sv != null) break; }
        // то, что ещё не доехало на этой странице, сразу ставим на место
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var kv = items[i];
            if (kv.Key.IsDisposed || !kv.Value.Running) { items.RemoveAt(i); continue; }
            if (kv.Key.Parent == page || (sv != null && kv.Key.Parent == sv.Content)) { kv.Value.Jump(1); items.RemoveAt(i); }
        }
        // положение элемента на странице (для порядка появления); карточки внутри прокручиваемой области считаем отдельно
        var kids = new List<Control>();
        var pos = new Dictionary<Control, int>();
        foreach (Control c in page.Controls)
            if (c.Visible && c.Dock == DockStyle.None && !(c is ScrollView)) { kids.Add(c); pos[c] = c.Top; }
        if (sv != null)
            foreach (Control c in sv.Content.Controls)
                if (c.Visible && c.Dock == DockStyle.None) { kids.Add(c); pos[c] = c.Top + sv.Top + sv.Content.Top; }
        kids.Sort((a, b) => pos[a] != pos[b] ? pos[a].CompareTo(pos[b]) : a.Left.CompareTo(b.Left));

        double k = Theme.K;
        int rise = (int)Math.Round(18 * k), step = -1, prevTop = int.MinValue / 2;
        foreach (Control c in kids)
        {
            Control ctl = c;
            int rest = ctl.Top;
            if (pos[ctl] - prevTop > 10 * k) step++;          // элементы одной строки стартуют вместе
            prevTop = pos[ctl];
            var tw = new Tween(ctl, 0, Motion.OutQuart);
            tw.OnValue = v => ctl.Top = rest + (int)Math.Round(rise * (1 - v));
            tw.Jump(0);
            tw.To(1, 520, Math.Min(step, 6) * 45.0);
            if (tw.Running) items.Add(new KeyValuePair<Control, Tween>(ctl, tw));
        }
    }
}

// Anything that tints the wallpaper behind its children (cards, sidebar).
interface IBackdrop { Color Tint { get; } }

static class Theme
{
    // The palette is not readonly: the user can switch the colour theme in Settings (see Apply).
    public static Color Back = Color.FromArgb(43, 49, 62), Side = Color.FromArgb(35, 41, 54), Card = Color.FromArgb(58, 66, 82),
        Field = Color.FromArgb(69, 78, 96), Line = Color.FromArgb(86, 96, 116), Text = Color.FromArgb(237, 238, 242), Muted = Color.FromArgb(150, 156, 174),
        Accent = Color.FromArgb(245, 182, 66), AccentDark = Color.FromArgb(226, 142, 38), Ink = Color.FromArgb(31, 23, 6), Danger = Color.FromArgb(236, 94, 101);
    public static Color GradTop = Color.FromArgb(48, 56, 73), GradBottom = Color.FromArgb(29, 35, 48);

    public class Preset
    {
        public string Name; public Color Accent; public float Hue, Sat;
        public Preset(string name, int r, int g, int b, float hue, float sat) { Name = name; Accent = Color.FromArgb(r, g, b); Hue = hue; Sat = sat; }
    }
    // Hue/Sat describe the tint of the dark background. The first theme is the original look of the program.
    public static readonly Preset[] Presets = {
        new Preset("Янтарь",  245, 182,  66, 228, 0.16f),
        new Preset("Океан",    86, 160, 250, 215, 0.22f),
        new Preset("Фиалка",  166, 128, 255, 258, 0.20f),
        new Preset("Мята",     74, 208, 156, 165, 0.18f),
        new Preset("Роза",    244, 114, 182, 328, 0.18f),
        new Preset("Бирюза",   45, 200, 212, 187, 0.20f),
        new Preset("Лайм",    163, 210,  74,  80, 0.16f),
        new Preset("Серебро", 200, 206, 220, 225, 0.05f)
    };

    // colours that change with the theme, in a fixed order (used to repaint controls that cache colours)
    public static Color[] Palette() { return new[] { Back, Side, Card, Field, Line, Muted, Accent, AccentDark, Ink }; }

    public static string ThemeName(int index) { return index >= 0 && index < Presets.Length ? Presets[index].Name : "Свой цвет"; }

    // index below Presets.Length: a ready theme; otherwise own accent colour
    public static void ApplyIndex(int index, Color custom)
    {
        if (index >= 0 && index < Presets.Length) { var p = Presets[index]; Apply(p.Accent, p.Hue, p.Sat, index == 0); }
        else Apply(custom, custom.GetHue(), custom.GetSaturation() < 0.12f ? 0.04f : 0.16f, false);
    }

    public static void Apply(Color accent, float hue, float sat, bool original)
    {
        Accent = accent;
        if (original)
        {
            Back = Color.FromArgb(43, 49, 62); Side = Color.FromArgb(35, 41, 54); Card = Color.FromArgb(58, 66, 82);
            Field = Color.FromArgb(69, 78, 96); Line = Color.FromArgb(86, 96, 116); Muted = Color.FromArgb(150, 156, 174);
            GradTop = Color.FromArgb(48, 56, 73); GradBottom = Color.FromArgb(29, 35, 48);
            AccentDark = Color.FromArgb(226, 142, 38); Ink = Color.FromArgb(31, 23, 6);
            return;
        }
        Back = Hsl(hue, sat, 0.112f); Side = Hsl(hue, sat, 0.074f); Card = Hsl(hue, sat, 0.159f);
        Field = Hsl(hue, sat, 0.222f); Line = Hsl(hue, sat, 0.257f); Muted = Hsl(hue, sat * 0.85f, 0.635f);
        GradTop = Hsl(hue, sat * 1.15f, 0.149f); GradBottom = Hsl(hue, sat * 1.15f, 0.076f);
        AccentDark = Hsl(accent.GetHue(), accent.GetSaturation(), accent.GetBrightness() * 0.80f);
        Ink = accent.GetBrightness() > 0.5f ? Color.FromArgb(20, 22, 28) : Color.White;
    }

    public static Color Hsl(float h, float s, float l)
    {
        s = Math.Max(0f, Math.Min(1f, s)); l = Math.Max(0f, Math.Min(1f, l));
        h = ((h % 360f) + 360f) % 360f;
        float c = (1f - Math.Abs(2f * l - 1f)) * s, x = c * (1f - Math.Abs((h / 60f) % 2f - 1f)), m = l - c / 2f;
        float r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; } else if (h < 120) { r = x; g = c; } else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; } else if (h < 300) { r = x; b = c; } else { r = c; b = x; }
        return Color.FromArgb((int)Math.Round((r + m) * 255f), (int)Math.Round((g + m) * 255f), (int)Math.Round((b + m) * 255f));
    }

    // 0..255 opacity of cards over a wallpaper (without a wallpaper they are always solid)
    public static int CardAlpha = 215;
    public static int CardTint { get { return Backdrop.Active ? CardAlpha : 255; } }
    public static int SideTint { get { return Backdrop.Active ? Math.Min(255, CardAlpha + 25) : 255; } }

    static float k;
    public static float K
    {
        get
        {
            if (k == 0) using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
            return k;
        }
    }

    public static Color A(int alpha, Color c) { return Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), c); }

    // плавный переход между двумя цветами: t = 0 даёт a, t = 1 даёт b
    public static Color Mix(Color a, Color b, double t)
    {
        t = t < 0 ? 0 : t > 1 ? 1 : t;
        return Color.FromArgb((int)Math.Round(a.A + (b.A - a.A) * t), (int)Math.Round(a.R + (b.R - a.R) * t),
            (int)Math.Round(a.G + (b.G - a.G) * t), (int)Math.Round(a.B + (b.B - a.B) * t));
    }

    public static GraphicsPath Round(Rectangle r, int radius)
    {
        int d = Math.Max(2, radius * 2);
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
    public static void Fill(Graphics g, Rectangle r, int radius, Color c)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = Round(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), radius))
        using (var b = new SolidBrush(c)) g.FillPath(b, p);
    }
    public static void FillGradient(Graphics g, Rectangle r, int radius, Color top, Color bottom)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = Round(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), radius))
        using (var b = new LinearGradientBrush(new Rectangle(r.X, r.Y, r.Width, Math.Max(2, r.Height)), top, bottom, 90f)) g.FillPath(b, p);
    }
    public static void Outline(Graphics g, Rectangle r, int radius, Color c, float width)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = Round(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), radius))
        using (var pen = new Pen(c, width)) g.DrawPath(pen, p);
    }
    // a keyboard key: darker base under a lighter cap
    public static void KeyCap(Graphics g, Rectangle r, string text, Font f, Color fore)
    {
        int k = Math.Max(2, r.Height / 10);
        Fill(g, r, r.Height / 5, Side);
        var cap = new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, r.Height - k - 1);
        Fill(g, cap, r.Height / 5, Field);
        TextRenderer.DrawText(g, text, f, cap, fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }

    // small line icons for the sidebar: 0 translate, 1 clicker, 2 music, 3 launch, 4 settings, 5 cursors, 6 microphone
    public static void Icon(Graphics g, int kind, Rectangle r, Color c)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = r.Width, x = r.X, y = r.Y, k = g.DpiX / 96f;
        using (var pen = new Pen(c, 1.8f * k))
        using (var br = new SolidBrush(c))
        {
            pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
            switch (kind)
            {
                case 0:
                    float a = s * 0.30f, m = s * 0.08f;
                    g.DrawLines(pen, new[] { new PointF(x + m, y + m + a), new PointF(x + m, y + m), new PointF(x + m + a, y + m) });
                    g.DrawLines(pen, new[] { new PointF(x + s - m - a, y + m), new PointF(x + s - m, y + m), new PointF(x + s - m, y + m + a) });
                    g.DrawLines(pen, new[] { new PointF(x + s - m, y + s - m - a), new PointF(x + s - m, y + s - m), new PointF(x + s - m - a, y + s - m) });
                    g.DrawLines(pen, new[] { new PointF(x + m + a, y + s - m), new PointF(x + m, y + s - m), new PointF(x + m, y + s - m - a) });
                    g.DrawLine(pen, x + s * 0.30f, y + s * 0.42f, x + s * 0.70f, y + s * 0.42f);
                    g.DrawLine(pen, x + s * 0.30f, y + s * 0.58f, x + s * 0.55f, y + s * 0.58f);
                    break;
                case 1:
                    g.FillPolygon(br, new[] {
                        new PointF(x + s * 0.22f, y + s * 0.08f), new PointF(x + s * 0.22f, y + s * 0.84f), new PointF(x + s * 0.41f, y + s * 0.66f),
                        new PointF(x + s * 0.55f, y + s * 0.94f), new PointF(x + s * 0.67f, y + s * 0.88f), new PointF(x + s * 0.53f, y + s * 0.60f),
                        new PointF(x + s * 0.80f, y + s * 0.58f) });
                    break;
                case 2:
                    g.FillEllipse(br, x + s * 0.12f, y + s * 0.62f, s * 0.30f, s * 0.24f);
                    g.DrawLine(pen, x + s * 0.40f, y + s * 0.72f, x + s * 0.40f, y + s * 0.14f);
                    g.DrawBezier(pen, x + s * 0.40f, y + s * 0.14f, x + s * 0.62f, y + s * 0.20f, x + s * 0.82f, y + s * 0.30f, x + s * 0.78f, y + s * 0.52f);
                    break;
                case 3:
                    g.DrawEllipse(pen, x + s * 0.08f, y + s * 0.08f, s * 0.84f, s * 0.84f);
                    g.FillPolygon(br, new[] { new PointF(x + s * 0.42f, y + s * 0.32f), new PointF(x + s * 0.42f, y + s * 0.68f), new PointF(x + s * 0.70f, y + s * 0.50f) });
                    break;
                case 5:
                    // контурная стрелка-курсор и «круги» клика рядом
                    g.DrawPolygon(pen, new[] {
                        new PointF(x + s * 0.16f, y + s * 0.10f), new PointF(x + s * 0.16f, y + s * 0.70f), new PointF(x + s * 0.33f, y + s * 0.54f),
                        new PointF(x + s * 0.45f, y + s * 0.80f), new PointF(x + s * 0.57f, y + s * 0.75f), new PointF(x + s * 0.45f, y + s * 0.50f),
                        new PointF(x + s * 0.67f, y + s * 0.48f) });
                    g.DrawArc(pen, x + s * 0.54f, y + s * 0.18f, s * 0.26f, s * 0.26f, 230, 130);
                    g.DrawArc(pen, x + s * 0.62f, y + s * 0.10f, s * 0.30f, s * 0.30f, 230, 130);
                    break;
                case 6:
                    // микрофон: капсула, дужка и стойка
                    float cw = s * 0.28f, ch = s * 0.50f, cx0 = x + s * 0.36f, cy0 = y + s * 0.04f;
                    g.DrawArc(pen, cx0, cy0, cw, cw, 180, 180);
                    g.DrawArc(pen, cx0, cy0 + ch - cw, cw, cw, 0, 180);
                    g.DrawLine(pen, cx0, cy0 + cw / 2, cx0, cy0 + ch - cw / 2);
                    g.DrawLine(pen, cx0 + cw, cy0 + cw / 2, cx0 + cw, cy0 + ch - cw / 2);
                    g.DrawArc(pen, x + s * 0.20f, y + s * 0.28f, s * 0.60f, s * 0.50f, 0, 180);
                    g.DrawLine(pen, x + s * 0.50f, y + s * 0.78f, x + s * 0.50f, y + s * 0.94f);
                    g.DrawLine(pen, x + s * 0.34f, y + s * 0.94f, x + s * 0.66f, y + s * 0.94f);
                    break;
                default:
                    for (int i = 0; i < 3; i++)
                    {
                        float yy = y + s * (0.22f + 0.28f * i);
                        float kx = x + s * (i == 0 ? 0.64f : i == 1 ? 0.34f : 0.72f);
                        g.DrawLine(pen, x + s * 0.08f, yy, x + s * 0.92f, yy);
                        g.FillEllipse(br, kx - s * 0.10f, yy - s * 0.10f, s * 0.20f, s * 0.20f);
                    }
                    break;
            }
        }
    }

    public static void StyleCombo(ComboBox c)
    {
        c.DrawMode = DrawMode.OwnerDrawFixed;
        c.ItemHeight = (int)(26 * K);
        c.DrawItem += (s, e) =>
        {
            if (e.Index < 0) return;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            bool cur = e.Index == ((ComboBox)s).SelectedIndex;
            using (var b = new SolidBrush(Field)) e.Graphics.FillRectangle(b, e.Bounds);
            if (sel || cur)
            {
                var row = new Rectangle(e.Bounds.X + (int)(3 * K), e.Bounds.Y + (int)(2 * K), e.Bounds.Width - (int)(6 * K), e.Bounds.Height - (int)(4 * K));
                Fill(e.Graphics, row, (int)(6 * K), sel ? Accent : A(45, Accent));
            }
            var rect = new Rectangle(e.Bounds.X + (int)(12 * K), e.Bounds.Y, e.Bounds.Width - (int)(16 * K), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, ((ComboBox)s).Items[e.Index].ToString(), e.Font, rect, sel ? Ink : Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        };
    }
}

// Paints the background of any control: the (dimmed) wallpaper section behind it plus the tints of the cards and panels around it.
static class Backdrop
{
    public static WallpaperEngine Engine;
    public static bool Active { get { return Engine != null && Engine.HasWallpaper; } }

    public static void Paint(Graphics g, Control c, bool includeSelf)
    {
        Paint(g, c, includeSelf, new Rectangle(Point.Empty, c.ClientSize));
    }

    // area — часть клиентской области контрола, которую нужно закрасить (для длинных прокручиваемых областей)
    public static void Paint(Graphics g, Control c, bool includeSelf, Rectangle r)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        Bitmap frame = Engine != null ? Engine.Frame : null;
        if (frame == null)
        {
            using (var b = new SolidBrush(Theme.Back)) g.FillRectangle(b, r);
        }
        else
        {
            Point o = Point.Empty;
            for (Control p = c; p != null && !(p is Form); p = p.Parent) { o.X += p.Left; o.Y += p.Top; }
            g.DrawImage(frame, r, o.X + r.X, o.Y + r.Y, r.Width, r.Height, GraphicsUnit.Pixel);
        }
        var chain = new List<IBackdrop>();
        for (Control p = includeSelf ? c : c.Parent; p != null && !(p is Form); p = p.Parent)
        {
            var b = p as IBackdrop;
            if (b != null) chain.Insert(0, b);
        }
        foreach (var b in chain)
        {
            Color t = b.Tint;
            if (t.A == 0) continue;
            using (var br = new SolidBrush(t)) g.FillRectangle(br, r);
        }
    }

    // The background used when there is no wallpaper: a deep gradient with a warm glow.
    public static void DrawDefault(Graphics g, Size s)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var br = new LinearGradientBrush(new Rectangle(0, 0, s.Width, s.Height), Theme.GradTop, Theme.GradBottom, 55f))
            g.FillRectangle(br, 0, 0, s.Width, s.Height);
        using (var path = new GraphicsPath())
        {
            path.AddEllipse(s.Width * 0.30f, -s.Height * 0.55f, s.Width * 0.95f, s.Height * 1.25f);
            using (var pb = new PathGradientBrush(path))
            {
                pb.CenterColor = Color.FromArgb(44, Theme.Accent);
                pb.SurroundColors = new[] { Color.FromArgb(0, Theme.Accent) };
                g.FillPath(pb, path);
            }
        }
    }
}

// Transparent container: draws the wallpaper itself.
class Surface : Panel, IBackdrop
{
    public Surface()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    public virtual Color Tint { get { return Color.Transparent; } }
    protected override void OnPaintBackground(PaintEventArgs e) { Backdrop.Paint(e.Graphics, this, true); }
}

// ---------- прокручиваемая область без системной полосы ----------
// Системный AutoScroll сдвигает уже нарисованные пиксели вместе с фоном-обоями, из-за чего карточки «дёргаются».
// Здесь содержимое двигается целиком и перерисовывается за один проход, а обои остаются на месте.
class ScrollContent : Surface
{
    public ScrollView Owner;
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        int vh = Parent != null ? Parent.Height : Height;
        Rectangle vis = Rectangle.Intersect(ClientRectangle, new Rectangle(0, -Top, Width, vh));
        vis = Rectangle.Intersect(vis, e.ClipRectangle);
        if (vis.Width > 0 && vis.Height > 0) Backdrop.Paint(e.Graphics, this, true, vis);
    }
    protected override void OnPaint(PaintEventArgs e) { if (Owner != null) Owner.PaintBar(e.Graphics); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && Owner != null && Owner.BarHit(e.X)) Owner.BeginDrag();
        base.OnMouseDown(e);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (Owner != null) { if (Owner.Dragging) Owner.DragTo(); else Cursor = Owner.BarHit(e.X) ? Cursors.Hand : Cursors.Default; }
        base.OnMouseMove(e);
    }
    protected override void OnMouseUp(MouseEventArgs e) { if (Owner != null) Owner.EndDrag(); base.OnMouseUp(e); }
}

class ScrollView : Surface
{
    [DllImport("user32.dll", EntryPoint = "SendMessage")] static extern IntPtr SendMsg(IntPtr h, int msg, IntPtr w, IntPtr l);
    public readonly ScrollContent Content = new ScrollContent();
    readonly Tween pos;
    double target;
    bool drag;
    public bool Dragging { get { return drag; } }

    public ScrollView()
    {
        Content.Owner = this;
        Controls.Add(Content);
        pos = new Tween(this, 0, Motion.OutCubic);
        pos.OnValue = v => Apply((int)Math.Round(v));
        WheelRouter.Register(this);
    }
    int MaxScroll { get { return Math.Max(0, Content.Height - Height); } }
    int Current { get { return -Content.Top; } }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Content.Width = Width;
        if (Current > MaxScroll) { target = MaxScroll; pos.Jump(MaxScroll); }
    }

    void Apply(int y)
    {
        y = Math.Max(0, Math.Min(MaxScroll, y));
        if (Content.Top == -y) return;
        bool live = IsHandleCreated && Visible;
        if (live) SendMsg(Handle, 0x000B, IntPtr.Zero, IntPtr.Zero);   // WM_SETREDRAW off: не показываем промежуточный кадр
        Content.Top = -y;
        if (live) SendMsg(Handle, 0x000B, new IntPtr(1), IntPtr.Zero);
        Content.Invalidate(true);
        if (live) Content.Update();
    }

    public void ScrollBy(double px)
    {
        target = Math.Max(0, Math.Min(MaxScroll, target + px));
        pos.To(target, 220);
    }
    public void Reset() { target = 0; pos.Jump(0); }

    // колесо мыши; true — событие обработано
    public bool WheelBy(int delta)
    {
        if (MaxScroll <= 0) return false;
        ScrollBy(-delta / 120.0 * 90 * Theme.K);
        return true;
    }

    float ThumbH { get { return Math.Max(28 * Theme.K, Height * (float)Height / Math.Max(1, Content.Height)); } }
    public bool BarHit(int contentX) { return MaxScroll > 0 && contentX >= Width - 22 * Theme.K; }
    public void BeginDrag() { drag = true; DragTo(); }
    public void EndDrag() { if (drag) { drag = false; Content.Invalidate(); } }
    public void DragTo()
    {
        float th = ThumbH;
        double y = PointToClient(Cursor.Position).Y - th / 2;
        double t = y / Math.Max(1, Height - th);
        double v = Math.Max(0, Math.Min(1, t)) * MaxScroll;
        target = v;
        pos.Jump(v);
    }

    public void PaintBar(Graphics g)
    {
        if (MaxScroll <= 0) return;
        float k = Theme.K, th = ThumbH;
        double frac = (double)Current / MaxScroll;
        float y = Current + 3 * k + (float)((Height - th - 6 * k) * frac);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Theme.Fill(g, new Rectangle(Width - (int)(11 * k), (int)y, (int)(4 * k), (int)th), (int)(2 * k), Theme.A(drag ? 210 : 120, Theme.Muted));
    }
}

// Колесо мыши для ScrollView: перехватывается на уровне приложения, чтобы прокручивать страницу над любым элементом
// (кроме ползунков и эквалайзера, которые используют колесо сами, и открытых списков).
class WheelRouter : IMessageFilter
{
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    static WheelRouter inst;
    public static void Register(ScrollView v)
    {
        if (inst == null) { inst = new WheelRouter(); Application.AddMessageFilter(inst); }
    }
    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != 0x020A) return false;
        Control c = Control.FromHandle(WindowFromPoint(Cursor.Position));
        for (Control p = c; p != null; p = p.Parent)
        {
            if (p is EqPanel || p is Slider) return false;
            var sv = p as ScrollView;
            if (sv != null) return sv.WheelBy((short)((long)m.WParam >> 16));
        }
        return false;
    }
}

class Sidebar : Surface
{
    public override Color Tint { get { return Theme.A(Theme.SideTint, Theme.Side); } }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float k = g.DpiX / 96f;
        var logo = new Rectangle((int)(18 * k), (int)(18 * k), (int)(42 * k), (int)(42 * k));
        if (AppIcon.Image != null)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(AppIcon.Image, logo);
        }
        else
        {
            Theme.FillGradient(g, logo, (int)(11 * k), Theme.Accent, Theme.AccentDark);
            using (var f = new Font("Segoe UI", 15f, FontStyle.Bold))
                TextRenderer.DrawText(g, "П", f, logo, Theme.Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        using (var f = new Font("Segoe UI", 14f, FontStyle.Bold))
            TextRenderer.DrawText(g, "Подручный", f, new Point((int)(68 * k), (int)(17 * k)), Theme.Text);
        using (var f = new Font("Segoe UI", 8.5f))
            TextRenderer.DrawText(g, "всё под одной клавишей", f, new Point((int)(69 * k), (int)(42 * k)), Theme.Muted);
        using (var pen = new Pen(Theme.A(90, Theme.Line)))
        {
            g.DrawLine(pen, (int)(20 * k), (int)(78 * k), Width - (int)(20 * k), (int)(78 * k));
            g.DrawLine(pen, (int)(20 * k), Height - (int)(112 * k), Width - (int)(20 * k), Height - (int)(112 * k));
        }
    }
}

// Rounded panel with a title; slightly see-through over a wallpaper.
class Card : Panel, IBackdrop
{
    public Card()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        ForeColor = Theme.Text;
    }
    // верхний предел непрозрачности поверх обоев (255 = как у остальных карточек); меньше число — светлее фон
    public int MaxAlpha = 255;
    public Color Tint { get { return Theme.A(Backdrop.Active ? Math.Min(Theme.CardTint, MaxAlpha) : Theme.CardTint, Theme.Card); } }
    protected override void OnPaintBackground(PaintEventArgs e) { Backdrop.Paint(e.Graphics, this, false); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float k = g.DpiX / 96f;
        Theme.Fill(g, ClientRectangle, (int)(14 * k), Tint);
        Theme.Outline(g, ClientRectangle, (int)(14 * k), Theme.A(80, Theme.Line), 1f);
        using (var bar = new SolidBrush(Theme.Accent)) { g.SmoothingMode = SmoothingMode.AntiAlias; g.FillEllipse(bar, 20 * k, 22 * k, 7 * k, 7 * k); }
        using (var f = new Font("Segoe UI", 11.5f, FontStyle.Bold))
            TextRenderer.DrawText(g, Text, f, new Point((int)(34 * k), (int)(16 * k)), Theme.Text);
    }
}

// Flat rounded button. Never takes focus, so autoclicked Space/Enter cannot press it.
class RoundButton : Button
{
    Color? custom;
    public bool Primary;      // accent button: always uses the current theme colour
    // null/unset = field colour of the theme; Primary overrides it with the accent
    public Color Color { get { return Primary ? Theme.Accent : (custom.HasValue ? custom.Value : Theme.Field); } set { custom = value; } }
    public bool Cap;          // drawn as a keyboard key
    public bool Nav;          // sidebar item
    public int IconKind = -1; // sidebar icon
    public string Hint = "";  // hotkey shown in the sidebar
    bool active;
    readonly Tween hoverT, downT, activeT, barT;

    public bool Active
    {
        get { return active; }
        set
        {
            if (active == value) return;
            active = value;
            activeT.To(value ? 1 : 0, 320);
            barT.To(value ? 1 : 0, value ? 520 : 180);
            Invalidate();
        }
    }

    public RoundButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        SetStyle(ControlStyles.Selectable, false);
        Cursor = Cursors.Hand;
        hoverT = new Tween(this, 0);
        downT = new Tween(this, 0, Motion.OutBackSoft);
        activeT = new Tween(this, 0);
        barT = new Tween(this, 0, Motion.OutBack);
    }
    protected override void OnMouseEnter(EventArgs e) { hoverT.To(1, 170); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hoverT.To(0, 280); downT.To(0, 200); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { downT.To(1, 90); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { downT.To(0, 260); base.OnMouseUp(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float k = g.DpiX / 96f;
        double h = hoverT.Value, d = Motion.Clamp(downT.Value);
        Backdrop.Paint(g, this, false);
        if (Cap) { Theme.KeyCap(g, ClientRectangle, Text, Font, ForeColor); return; }
        if (Nav)
        {
            double a = Motion.Clamp(activeT.Value);
            // подсветка плавно «проявляется»; текст и значок чуть сдвигаются при наведении
            int alpha = (int)(120 * h * (1 - a) + 235 * a);
            if (alpha > 2) Theme.Fill(g, ClientRectangle, (int)(10 * k), Theme.A(alpha, Theme.Card));
            double bar = Math.Max(0, barT.Value);
            int bh = (int)Math.Min(Height - 8 * k, (Height / 2) * bar);
            if (bh >= 4) Theme.Fill(g, new Rectangle(0, (Height - bh) / 2, (int)(4 * k), bh), (int)(2 * k), Theme.Accent);
            int shift = (int)Math.Round(3 * k * h * (1 - a) - 1.5 * k * d);
            Color ink = Theme.Mix(Theme.Mix(Theme.Muted, Theme.Text, h * 0.9), Theme.Text, a);
            int ic = (int)(20 * k), tx = (int)(16 * k) + shift;
            if (IconKind >= 0)
            {
                Theme.Icon(g, IconKind, new Rectangle(tx, (Height - ic) / 2, ic, ic), Theme.Mix(Theme.Mix(Theme.Muted, Theme.Text, h * 0.7), Theme.Accent, a));
                tx += ic + (int)(12 * k);
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(tx, 0, Math.Max(10, Width - tx - (Hint.Length > 0 ? (int)(50 * k) : (int)(8 * k))), Height),
                ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (Hint.Length > 0)
                using (var f = new Font("Segoe UI", 8f))
                    Theme.KeyCap(g, new Rectangle(Width - (int)(46 * k), (Height - (int)(22 * k)) / 2, (int)(36 * k), (int)(22 * k)), Hint, f, Theme.Mix(Theme.Muted, Theme.Accent, a));
            return;
        }
        bool accent = Primary;
        Color baseC = Color;
        // цвет плавно светлеет при наведении и темнеет при нажатии
        Color c = !Enabled ? Theme.Field : Theme.Mix(Theme.Mix(baseC, ControlPaint.Light(baseC, 0.2f), h), ControlPaint.Dark(baseC, 0.05f), d);
        int radius = (int)(9 * k);
        // при нажатии кнопка чуть «проваливается»
        Rectangle rc = ClientRectangle;
        int inset = (int)Math.Round(1.5 * k * d);
        rc.Inflate(-inset, -inset);
        if (accent && Enabled) Theme.FillGradient(g, rc, radius, ControlPaint.Light(c, 0.12f), ControlPaint.Dark(c, 0.04f));
        else
        {
            Theme.Fill(g, rc, radius, c);
            if (Enabled) Theme.Outline(g, rc, radius, Theme.A((int)(70 + 120 * h), Theme.Mix(Theme.Line, Theme.Accent, h * 0.6)), 1f);
        }
        Color fore = !Enabled ? Theme.Muted : baseC.GetBrightness() > 0.5f ? Theme.Ink : Theme.Text;
        TextRenderer.DrawText(g, Text, Font, rc, fore,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }
}

// On/off switch.
class Toggle : CheckBox
{
    readonly Tween pos, hov;
    public Toggle()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        SetStyle(ControlStyles.Selectable, false);
        AutoSize = false;
        Cursor = Cursors.Hand;
        pos = new Tween(this, 0, Motion.OutBackSoft);
        hov = new Tween(this, 0);
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); pos.Jump(Checked ? 1 : 0); }
    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); pos.To(Checked ? 1 : 0, 340); }
    protected override void OnMouseEnter(EventArgs e) { hov.To(1, 160); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hov.To(0, 260); base.OnMouseLeave(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Backdrop.Paint(g, this, false);
        int h = Height - 2, w = Width - 1;
        double v = pos.Value, vc = Motion.Clamp(v);
        Theme.Fill(g, new Rectangle(0, 1, w, h), h / 2, Theme.Mix(Theme.Line, Theme.Accent, vc));
        float d = h - 7;
        float cx0 = 3 + d / 2f, cx1 = w - h + 2 + d / 2f;
        float cx = (float)(cx0 + (cx1 - cx0) * v);
        // ручка слегка растягивается в движении
        float kw = (float)(d * (1 + 0.22 * Math.Max(0, 4 * vc * (1 - vc))));
        double hv = hov.Value;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (hv > 0.02)
        {
            float hr = d / 2f + 3.5f * (float)hv;
            using (var b = new SolidBrush(Theme.A((int)(60 * hv), Theme.Mix(Theme.Text, Theme.Accent, vc))))
                g.FillEllipse(b, cx - hr, 4 + d / 2f - hr, hr * 2, hr * 2);
        }
        using (var b = new SolidBrush(Theme.Mix(Theme.Text, Theme.Ink, vc)))
            g.FillEllipse(b, cx - kw / 2f, 4, kw, d);
    }
}

// Horizontal slider with an accent fill.
class Slider : Control
{
    int min, max = 100, val;
    bool drag;
    readonly Tween hoverT, dragT;
    public event EventHandler ValueChanged;
    public event EventHandler Committed;   // mouse released

    public Slider()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        SetStyle(ControlStyles.Selectable, false);
        Cursor = Cursors.Hand;
        Height = 28;
        hoverT = new Tween(this, 0);
        dragT = new Tween(this, 0, Motion.OutBackSoft);
    }
    public int Minimum { get { return min; } set { min = value; Invalidate(); } }
    public int Maximum { get { return max; } set { max = value; Invalidate(); } }
    public int Value
    {
        get { return val; }
        set
        {
            int v = Math.Max(min, Math.Min(max, value));
            if (v == val) return;
            val = v; Invalidate();
            if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
        }
    }
    float Radius { get { return Height * 0.32f; } }
    float Pad { get { return Radius * 1.5f; } }   // запас под увеличенную ручку и свечение
    void SetFromX(int x)
    {
        float r = Pad;
        double t = (x - r) / Math.Max(1.0, Width - 2 * r);
        Value = min + (int)Math.Round(Math.Max(0, Math.Min(1, t)) * (max - min));
    }
    protected override void OnMouseEnter(EventArgs e) { hoverT.To(1, 160); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hoverT.To(0, 260); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { drag = true; dragT.To(1, 240); SetFromX(e.X); } base.OnMouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e) { if (drag) SetFromX(e.X); base.OnMouseMove(e); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (drag) { drag = false; dragT.To(0, 300); if (Committed != null) Committed(this, EventArgs.Empty); }
        base.OnMouseUp(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Backdrop.Paint(g, this, false);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = g.DpiX / 96f, r = Radius, pad = Pad;
        float th = 6 * k, cy = Height / 2f;
        float t = max > min ? (val - min) / (float)(max - min) : 0f;
        float x0 = pad, x1 = Width - pad, kx = x0 + (x1 - x0) * t;
        double hv = hoverT.Value, dv = dragT.Value;
        Theme.Fill(g, new Rectangle((int)x0, (int)(cy - th / 2), (int)(x1 - x0), (int)th), (int)(th / 2), Theme.Line);
        int fw = (int)Math.Max(th, kx - x0 + 1);
        Theme.Fill(g, new Rectangle((int)x0, (int)(cy - th / 2), fw, (int)th), (int)(th / 2), Theme.Accent);
        // мягкое свечение вокруг ручки при наведении и перетаскивании
        double glow = Math.Max(hv * 0.55, Motion.Clamp(dv));
        if (glow > 0.02)
        {
            float hr = r * (1.25f + 0.22f * (float)Motion.Clamp(dv));
            using (var b = new SolidBrush(Theme.A((int)(75 * glow), Theme.Accent))) g.FillEllipse(b, kx - hr, cy - hr, hr * 2, hr * 2);
        }
        float kr = r * (1f + 0.08f * (float)hv + 0.14f * (float)dv);
        using (var b = new SolidBrush(Theme.Text)) g.FillEllipse(b, kx - kr, cy - kr, kr * 2, kr * 2);
        using (var pen = new Pen(Theme.Accent, 2f * k)) g.DrawEllipse(pen, kx - kr + k, cy - kr + k, kr * 2 - 2 * k, kr * 2 - 2 * k);
    }
}

// Grid of wallpaper thumbnails. Tile 0 is "no wallpaper".
class WallpaperList : Control
{
    public class Item { public string Path, Name; public WallKind Kind; public Bitmap Thumb; }
    public readonly List<Item> Items = new List<Item>();
    public event EventHandler SelectedChanged;
    const int Cols = 4, VisibleRows = 2;
    int selected, scroll, hot = -1;
    readonly Tween scrollT;                       // плавная прокрутка (в строках)
    Tween[] hovT = new Tween[0], selT = new Tween[0];

    public WallpaperList()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        SetStyle(ControlStyles.Selectable, false);
        Cursor = Cursors.Hand;
        scrollT = new Tween(this, 0, Motion.OutQuart);
        // плитки едут под курсором — подсветку обновляем по ходу прокрутки
        scrollT.OnValue = v =>
        {
            if (!IsHandleCreated) return;
            Point p = PointToClient(Cursor.Position);
            if (!ClientRectangle.Contains(p)) return;
            int h = HitTest(p);
            if (h != hot) { hot = h; SyncHover(); }
        };
    }
    public int Selected { get { return selected; } set { selected = value; EnsureVisible(); SyncSel(); Invalidate(); } }
    int Rows { get { return (Items.Count + Cols) / Cols; } }
    int MaxScroll { get { return Math.Max(0, Rows - VisibleRows); } }
    double ScrollPos { get { return Math.Min(scrollT.Value, MaxScroll); } }
    int Gap { get { return Math.Max(4, Height / 15); } }
    int TileW { get { return (Width - Gap * (Cols - 1)) / Cols; } }
    int TileH { get { return (Height - Gap * (VisibleRows - 1)) / VisibleRows; } }

    void EnsureTweens()
    {
        int n = Items.Count + 1;
        if (hovT.Length == n) return;
        hovT = new Tween[n]; selT = new Tween[n];
        for (int i = 0; i < n; i++) { hovT[i] = new Tween(this, 0); selT[i] = new Tween(this, i == selected ? 1 : 0, Motion.OutBack); }
    }
    void SyncHover()
    {
        EnsureTweens();
        for (int i = 0; i < hovT.Length; i++) hovT[i].To(i == hot ? 1 : 0, i == hot ? 150 : 280);
    }
    void SyncSel()
    {
        EnsureTweens();
        for (int i = 0; i < selT.Length; i++) selT[i].To(i == selected ? 1 : 0, i == selected ? 480 : 200);
    }
    void SetScroll(int s)
    {
        s = Math.Max(0, Math.Min(MaxScroll, s));
        if (s == scroll) return;
        scroll = s; scrollT.To(s, 380);
    }
    void EnsureVisible()
    {
        int row = selected / Cols, s = scroll;
        if (row < s) s = row;
        if (row >= s + VisibleRows) s = row - VisibleRows + 1;
        SetScroll(s);
    }
    Rectangle TileRect(int i)
    {
        double rowPos = i / Cols - ScrollPos;
        int y = (int)Math.Round(rowPos * (TileH + Gap));
        if (y >= Height || y + TileH <= 0) return Rectangle.Empty;
        return new Rectangle((i % Cols) * (TileW + Gap), y, TileW, TileH);
    }
    int HitTest(Point p)
    {
        for (int i = 0; i <= Items.Count; i++) { Rectangle r = TileRect(i); if (!r.IsEmpty && r.Contains(p)) return i; }
        return -1;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = HitTest(e.Location);
        if (h != hot) { hot = h; SyncHover(); Invalidate(); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { hot = -1; SyncHover(); Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            int i = HitTest(e.Location);
            if (i >= 0 && i != selected)
            {
                selected = i; SyncSel(); Invalidate();
                if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty);
            }
        }
        base.OnMouseDown(e);
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        SetScroll(scroll + (e.Delta < 0 ? 1 : -1));
        base.OnMouseWheel(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float k = g.DpiX / 96f;
        Backdrop.Paint(g, this, false);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        EnsureTweens();
        using (var nameFont = new Font("Segoe UI", 8f))
        using (var badgeFont = new Font("Segoe UI", 7f, FontStyle.Bold))
        {
            for (int i = 0; i <= Items.Count; i++)
            {
                Rectangle r = TileRect(i);
                if (r.IsEmpty) continue;
                double hv = hovT[i].Value, sv = selT[i].Value, svc = Motion.Clamp(sv), act = Math.Max(hv, svc);
                int rad = (int)(9 * k);
                string name = i == 0 ? "Без обоев" : Items[i - 1].Name;
                using (var path = Theme.Round(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), rad))
                {
                    g.SetClip(path, CombineMode.Replace);
                    // при наведении картинка плавно «приближается»
                    Rectangle ir = r;
                    int z = (int)Math.Round(5 * k * hv);
                    ir.Inflate(z, z);
                    if (i == 0)
                    {
                        using (var br = new LinearGradientBrush(r, Color.FromArgb(40, 43, 58), Color.FromArgb(18, 19, 26), 55f)) g.FillRectangle(br, r);
                    }
                    else if (Items[i - 1].Thumb != null)
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        g.DrawImage(Items[i - 1].Thumb, ir);
                    }
                    else
                    {
                        using (var br = new LinearGradientBrush(r, Color.FromArgb(70, 54, 120), Color.FromArgb(26, 24, 52), 45f)) g.FillRectangle(br, r);
                        float s = r.Height * 0.34f, cx = r.X + r.Width / 2f, cy = r.Y + r.Height * 0.42f;
                        using (var b = new SolidBrush(Theme.A(210, Theme.Text)))
                            g.FillPolygon(b, new[] { new PointF(cx - s * 0.35f, cy - s * 0.5f), new PointF(cx - s * 0.35f, cy + s * 0.5f), new PointF(cx + s * 0.6f, cy) });
                    }
                    // невыбранные плитки чуть притушены, наведение и выбор «зажигают» их
                    int dim = (int)(70 * (1 - act));
                    if (dim > 2) using (var b = new SolidBrush(Color.FromArgb(dim, 8, 9, 13))) g.FillRectangle(b, r);
                    var strip = new Rectangle(r.X, r.Bottom - (int)(22 * k), r.Width, (int)(22 * k));
                    using (var br = new LinearGradientBrush(new Rectangle(strip.X, strip.Y - 1, strip.Width, strip.Height + 1), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(190, 6, 7, 11), 90f))
                        g.FillRectangle(br, strip);
                    TextRenderer.DrawText(g, name, nameFont, new Rectangle(strip.X + (int)(8 * k), strip.Y, strip.Width - (int)(12 * k), strip.Height), Color.White,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    g.ResetClip();
                }
                if (i > 0 && Items[i - 1].Kind != WallKind.Image)
                {
                    string tag = Items[i - 1].Kind == WallKind.Gif ? "GIF" : "ВИДЕО";
                    Size ts = TextRenderer.MeasureText(tag, badgeFont, new Size(200, 40), TextFormatFlags.NoPadding);
                    var br2 = new Rectangle(r.X + (int)(7 * k), r.Y + (int)(7 * k), ts.Width + (int)(10 * k), ts.Height + (int)(4 * k));
                    Theme.Fill(g, br2, br2.Height / 2, Theme.Accent);
                    TextRenderer.DrawText(g, tag, badgeFont, br2, Theme.Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
                // рамки перетекают друг в друга: обычная -> при наведении -> выбранная
                if (svc < 0.98)
                {
                    Theme.Outline(g, r, rad, Theme.A((int)(90 * (1 - svc)), Theme.Line), 1f);
                    int ha = (int)(200 * hv * (1 - svc));
                    if (ha > 3) Theme.Outline(g, r, rad, Theme.A(ha, Theme.Muted), 1.5f * k);
                }
                if (svc > 0.02)
                {
                    Theme.Outline(g, r, rad, Theme.A((int)(255 * svc), Theme.Accent), (float)(k + 1.5 * k * svc));
                    // галочка «выскакивает» с лёгким пружинящим эффектом
                    float ds = (float)(20 * k * Math.Min(1.15, Math.Max(0, sv)));
                    if (ds > 1f)
                    {
                        float dcx = r.Right - 16 * k, dcy = r.Y + 16 * k;
                        var dot = new RectangleF(dcx - ds / 2, dcy - ds / 2, ds, ds);
                        using (var b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, dot);
                        using (var pen = new Pen(Theme.Ink, 2f * k))
                            g.DrawLines(pen, new[] { new PointF(dot.X + dot.Width * 0.27f, dot.Y + dot.Height * 0.52f), new PointF(dot.X + dot.Width * 0.44f, dot.Y + dot.Height * 0.69f), new PointF(dot.X + dot.Width * 0.74f, dot.Y + dot.Height * 0.32f) });
                    }
                }
            }
        }
        if (MaxScroll > 0)
        {
            float trackH = Height, thumbH = Math.Max(20 * k, trackH * VisibleRows / Rows);
            float y = (float)((trackH - thumbH) * ScrollPos / MaxScroll);
            using (var b = new SolidBrush(Theme.A(150, Theme.Muted))) g.FillRectangle(b, Width - 4 * k, y, 3 * k, thumbH);
        }
    }
}

// Dark drop-down list: draws its own field and a chevron instead of the white system button.
class FlatCombo : ComboBox
{
    [StructLayout(LayoutKind.Sequential)]
    struct PAINTSTRUCT
    {
        public IntPtr hdc; public int fErase; public int left, top, right, bottom; public int fRestore, fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] reserved;
    }
    [DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT ps);
    [DllImport("user32.dll")] static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT ps);

    bool hover;
    readonly Tween litT, openT;
    public FlatCombo()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        Cursor = Cursors.Hand;
        litT = new Tween(this, 0);
        openT = new Tween(this, 0);
    }
    void Sync(bool open)
    {
        bool lit = Enabled && (hover || open || Focused);
        litT.To(lit ? 1 : 0, lit ? 160 : 280);
        openT.To(open ? 1 : 0, 280);
    }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Sync(DroppedDown); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Sync(DroppedDown); base.OnMouseLeave(e); }
    protected override void OnDropDown(EventArgs e) { base.OnDropDown(e); Sync(true); }
    protected override void OnDropDownClosed(EventArgs e) { base.OnDropDownClosed(e); Sync(false); }
    protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Sync(DroppedDown); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Sync(DroppedDown); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Sync(DroppedDown); Invalidate(); }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x14) { m.Result = (IntPtr)1; return; }   // WM_ERASEBKGND
        if (m.Msg == 0x0F)                                      // WM_PAINT: draw everything ourselves
        {
            bool ok = false;
            try
            {
                PAINTSTRUCT ps;
                IntPtr dc = BeginPaint(m.HWnd, out ps);
                try { using (var g = Graphics.FromHdc(dc)) Draw(g); ok = true; }
                finally { EndPaint(m.HWnd, ref ps); }
            }
            catch (Exception) { }   // if anything goes wrong, fall back to the standard drawing below
            if (ok) { m.Result = IntPtr.Zero; return; }
        }
        base.WndProc(ref m);
    }

    void Draw(Graphics screen)
    {
        int w = Math.Max(1, ClientSize.Width), h = Math.Max(1, ClientSize.Height);
        float k = screen.DpiX / 96f;
        int cs = Math.Min(h - (int)(10 * k), (int)(26 * k));
        var chip = new Rectangle(w - cs - (int)(6 * k), (h - cs) / 2, cs, cs);
        string text = SelectedIndex >= 0 && SelectedIndex < Items.Count ? Items[SelectedIndex].ToString() : "";
        double lit = Motion.Clamp(litT.Value), op = Motion.Clamp(openT.Value);
        using (var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                Backdrop.Paint(g, this, false);
                var box = new Rectangle(0, 0, w, h);
                int rad = (int)(9 * k);
                // поле, рамка и «чип» со стрелкой плавно переходят между состояниями
                Color fill = !Enabled ? Theme.A(140, Theme.Field) : Theme.Mix(Theme.Field, ControlPaint.Light(Theme.Field, 0.18f), lit * (1 - 0.35 * op));
                Theme.Fill(g, box, rad, fill);
                Theme.Outline(g, box, rad, Theme.A((int)(90 + 80 * lit + 85 * op), Theme.Mix(Theme.Line, Theme.Accent, lit)), 1f);

                Theme.Fill(g, chip, (int)(7 * k), Theme.A((int)(32 + 23 * lit + 25 * op), Theme.Accent));
                float cx = chip.X + chip.Width / 2f, cy = chip.Y + chip.Height / 2f, a = chip.Width * 0.20f;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(Theme.Mix(Theme.Muted, Theme.Accent, lit), 2f * k))
                {
                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                    // стрелка переворачивается вверх при открытии списка
                    float d = a * 0.5f, s = (float)(1 - 2 * op);
                    g.DrawLines(pen, new[] { new PointF(cx - a, cy - d * s), new PointF(cx, cy + d * s), new PointF(cx + a, cy - d * s) });
                }
            }
            screen.DrawImageUnscaled(bmp, 0, 0);
        }
        // the text goes straight onto the window surface: only there Windows can smooth it (ClearType)
        TextRenderer.DrawText(screen, text, Font, new Rectangle((int)(12 * k), 0, chip.X - (int)(18 * k), h), Enabled ? Theme.Text : Theme.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}

// Pill-shaped switch between a few sub-pages.
class Segmented : Control
{
    public string[] Items = new string[0];
    public event EventHandler Changed;   // the person clicked another item
    int selected, hot = -1;
    readonly Tween pill;                 // положение «таблетки» в долях ячеек
    Tween[] hov = new Tween[0];

    public Segmented()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        SetStyle(ControlStyles.Selectable, false);
        Cursor = Cursors.Hand;
        pill = new Tween(this, 0, Motion.OutBackSoft);
    }
    public int Selected { get { return selected; } set { selected = value; pill.To(value, 380); Invalidate(); } }
    void EnsureHov()
    {
        if (hov.Length == Items.Length) return;
        hov = new Tween[Items.Length];
        for (int i = 0; i < hov.Length; i++) hov[i] = new Tween(this, 0);
    }
    void SyncHover()
    {
        EnsureHov();
        for (int i = 0; i < hov.Length; i++) hov[i].To(i == hot ? 1 : 0, i == hot ? 140 : 260);
    }
    Rectangle Cell(int i) { int w = Width / Math.Max(1, Items.Length); return new Rectangle(i * w, 0, i == Items.Length - 1 ? Width - i * w : w, Height); }
    int HitTest(Point p) { for (int i = 0; i < Items.Length; i++) if (Cell(i).Contains(p)) return i; return -1; }
    protected override void OnMouseMove(MouseEventArgs e) { int h = HitTest(e.Location); if (h != hot) { hot = h; SyncHover(); Invalidate(); } base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { hot = -1; SyncHover(); Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        int i = HitTest(e.Location);
        if (e.Button == MouseButtons.Left && i >= 0 && i != selected) { Selected = i; if (Changed != null) Changed(this, EventArgs.Empty); }
        base.OnMouseDown(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float k = g.DpiX / 96f;
        Backdrop.Paint(g, this, false);
        EnsureHov();
        int rad = (int)(10 * k);
        Theme.Fill(g, ClientRectangle, rad, Theme.A(Backdrop.Active ? 205 : 255, Theme.Card));
        Theme.Outline(g, ClientRectangle, rad, Theme.A(80, Theme.Line), 1f);
        int n = Math.Max(1, Items.Length);
        float cw = Width / (float)n, pv = (float)pill.Value;
        // подсветка под курсором
        for (int i = 0; i < Items.Length; i++)
        {
            double near = Motion.Clamp(1 - Math.Abs(pill.Value - i));
            int a = (int)(70 * hov[i].Value * (1 - near));
            if (a > 2)
            {
                Rectangle c = Cell(i);
                Theme.Fill(g, new Rectangle(c.X + (int)(3 * k), c.Y + (int)(3 * k), c.Width - (int)(6 * k), c.Height - (int)(6 * k)), (int)(8 * k), Theme.A(a, Theme.Field));
            }
        }
        // «таблетка» плавно переезжает к выбранной вкладке и слегка растягивается в пути
        float stretch = (float)(Math.Min(1.0, Math.Abs(pill.Value - selected)) * 0.16 * cw);
        float px = 3 * k + pv * cw - stretch / 2f, pw = cw - 6 * k + stretch;
        px = Math.Max(3 * k, Math.Min(Width - 3 * k - pw, px));
        if (Items.Length > 0)
        {
            var pr = new Rectangle((int)Math.Round(px), (int)(3 * k), (int)Math.Round(pw), Height - (int)(6 * k));
            Theme.FillGradient(g, pr, (int)(8 * k), ControlPaint.Light(Theme.Accent, 0.10f), ControlPaint.Dark(Theme.Accent, 0.04f));
        }
        for (int i = 0; i < Items.Length; i++)
        {
            double near = Motion.Clamp(1 - Math.Abs(pill.Value - i));
            Color fore = Theme.Mix(Theme.Mix(Theme.Muted, Theme.Text, hov[i].Value), Theme.Ink, near);
            TextRenderer.DrawText(g, Items[i], Font, Cell(i), fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}

// Row of colour dots: ready themes and, at the end, "own colour".
class ThemePicker : Control
{
    public event Action<int> Picked;   // item clicked (the owner decides whether to accept it)
    public event Action<int> Hot;      // item under the mouse, -1 when none
    public Color Custom = Color.FromArgb(120, 160, 255);
    int selected, hot = -1;
    Tween[] hovT = new Tween[0], selT = new Tween[0];

    public ThemePicker()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        SetStyle(ControlStyles.Selectable, false);
        Cursor = Cursors.Hand;
    }
    public int Selected
    {
        get { return selected; }
        set
        {
            selected = value; EnsureTweens();
            for (int i = 0; i < selT.Length; i++) selT[i].To(i == selected ? 1 : 0, i == selected ? 480 : 220);
            Invalidate();
        }
    }
    int Count { get { return Theme.Presets.Length + 1; } }
    void EnsureTweens()
    {
        int n = Count;
        if (hovT.Length == n) return;
        hovT = new Tween[n]; selT = new Tween[n];
        for (int i = 0; i < n; i++) { hovT[i] = new Tween(this, 0); selT[i] = new Tween(this, i == selected ? 1 : 0, Motion.OutBack); }
    }
    void SyncHover()
    {
        EnsureTweens();
        for (int i = 0; i < hovT.Length; i++) hovT[i].To(i == hot ? 1 : 0, i == hot ? 160 : 280);
    }
    int CellW { get { return Math.Max(1, Width / Count); } }
    int HitTest(Point p) { int i = p.X / CellW; return p.X >= 0 && i < Count ? i : -1; }
    Rectangle Dot(int i, float k)
    {
        int d = Math.Min((int)(32 * k), CellW - (int)(10 * k)), cw = CellW;
        return new Rectangle(i * cw + (cw - d) / 2, (Height - d) / 2, d, d);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = HitTest(e.Location);
        if (h != hot) { hot = h; SyncHover(); Invalidate(); if (Hot != null) Hot(h); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { hot = -1; SyncHover(); Invalidate(); if (Hot != null) Hot(-1); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        int i = HitTest(e.Location);
        if (e.Button == MouseButtons.Left && i >= 0 && Picked != null) Picked(i);
        base.OnMouseDown(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float k = g.DpiX / 96f;
        Backdrop.Paint(g, this, false);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        EnsureTweens();
        int own = Theme.Presets.Length;
        for (int i = 0; i < Count; i++)
        {
            double hv = hovT[i].Value, sv = selT[i].Value, svc = Motion.Clamp(sv);
            Rectangle r = Dot(i, k);
            r.Inflate((int)Math.Round(2.5 * k * hv), (int)Math.Round(2.5 * k * hv));   // точка «подрастает» под курсором
            Color c = i < own ? Theme.Presets[i].Accent : Custom;
            bool rainbow = i == own && selected != own;
            if (rainbow)
            {
                using (var br = new LinearGradientBrush(r, Color.Red, Color.Magenta, 45f))
                {
                    br.InterpolationColors = new ColorBlend
                    {
                        Colors = new[] { Color.FromArgb(255, 107, 107), Color.FromArgb(255, 203, 77), Color.FromArgb(95, 214, 130), Color.FromArgb(77, 208, 225), Color.FromArgb(110, 140, 255), Color.FromArgb(210, 110, 240) },
                        Positions = new[] { 0f, 0.2f, 0.4f, 0.6f, 0.8f, 1f }
                    };
                    g.FillEllipse(br, r);
                }
                using (var pen = new Pen(Color.White, 2f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, a = r.Width * 0.2f;
                    g.DrawLine(pen, cx - a, cy, cx + a, cy); g.DrawLine(pen, cx, cy - a, cx, cy + a);
                }
            }
            else using (var b = new SolidBrush(c)) g.FillEllipse(b, r);

            if (svc > 0.02)
            {
                // кольцо «схлопывается» к точке, а галочка проявляется
                var ring = r; int grow = (int)Math.Round(k * (4 + 6 * (1 - sv)));
                ring.Inflate(grow, grow);
                using (var pen = new Pen(Theme.A((int)(255 * svc), Theme.Text), 2f * k)) g.DrawEllipse(pen, ring);
                Color tick = c.GetBrightness() > 0.55f ? Color.FromArgb(20, 22, 28) : Color.White;
                using (var pen = new Pen(Theme.A((int)(255 * svc), tick), 2.2f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawLines(pen, new[] { new PointF(r.X + r.Width * 0.29f, r.Y + r.Height * 0.53f), new PointF(r.X + r.Width * 0.44f, r.Y + r.Height * 0.68f), new PointF(r.X + r.Width * 0.72f, r.Y + r.Height * 0.34f) });
            }
            int ha = (int)(170 * hv * (1 - svc));
            if (ha > 3)
            {
                var ring = r; ring.Inflate((int)(3 * k), (int)(3 * k));
                using (var pen = new Pen(Theme.A(ha, Theme.Muted), 1.5f * k)) g.DrawEllipse(pen, ring);
            }
        }
    }
}

// Small sidebar-style icon used in lists.
class IconBox : Control
{
    public int Kind;
    public IconBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        SetStyle(ControlStyles.Selectable, false);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Backdrop.Paint(e.Graphics, this, false);
        Theme.Icon(e.Graphics, Kind, new Rectangle(0, 0, Width, Height), Theme.Accent);
    }
}

// The program icon: built-in one (embedded appicon.png) or a picture chosen by the person in Settings.
static class AppIcon
{
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    static readonly string CustomPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PCHelper", "icon.png");
    static Icon icon;
    public static Bitmap Image;   // 256 x 256, transparent corners
    public static bool IsCustom { get { return File.Exists(CustomPath); } }

    // any picture -> square 256 px bitmap (kept in proportion, centred)
    static Bitmap Fit(Image src)
    {
        var bmp = new Bitmap(256, 256, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.SmoothingMode = SmoothingMode.HighQuality;
            float s = Math.Min(256f / src.Width, 256f / src.Height);
            float w = src.Width * s, h = src.Height * s;
            g.DrawImage(src, (256 - w) / 2f, (256 - h) / 2f, w, h);
        }
        return bmp;
    }

    public static void Load()
    {
        Bitmap bmp = null;
        try
        {
            if (File.Exists(CustomPath))
                using (var ms = new MemoryStream(File.ReadAllBytes(CustomPath)))
                using (var src = new Bitmap(ms)) bmp = Fit(src);
        }
        catch (Exception) { bmp = null; }
        if (bmp == null)
        {
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Podruchny.appicon.png"))
                    if (s != null) using (var src = new Bitmap(s)) bmp = Fit(src);
            }
            catch (Exception) { bmp = null; }
        }
        if (bmp == null) return;
        if (Image != null) Image.Dispose();
        Image = bmp;
        try
        {
            using (var small = new Bitmap(48, 48, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(Image, 0, 0, 48, 48); }
                IntPtr h = small.GetHicon();
                try { var old = icon; icon = (Icon)Icon.FromHandle(h).Clone(); if (old != null) old.Dispose(); }
                finally { DestroyIcon(h); }
            }
        }
        catch (Exception) { }
    }

    // throws when the file is not a picture
    public static void SetCustom(string file)
    {
        using (var ms = new MemoryStream(File.ReadAllBytes(file)))
        using (var src = new Bitmap(ms))
        using (var fit = Fit(src))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CustomPath));
            fit.Save(CustomPath, System.Drawing.Imaging.ImageFormat.Png);
        }
        Load();
    }
    public static void Reset()
    {
        try { File.Delete(CustomPath); } catch (Exception) { }
        Load();
    }
    public static void Apply(Form f) { if (icon != null) f.Icon = icon; }
}

// Shows the current program icon.
class IconPreview : Control
{
    public IconPreview()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        SetStyle(ControlStyles.Selectable, false);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Backdrop.Paint(g, this, false);
        if (AppIcon.Image == null) return;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(AppIcon.Image, new Rectangle(0, 0, Width, Height));
    }
}

// Анимация во время распознавания музыки: пульсирующие кольца, круговой таймер и бегущий эквалайзер.
class SoundWave : Control
{
    const double RecordSeconds = 12.0;
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 33 };
    DateTime started;
    bool running;

    public SoundWave()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        SetStyle(ControlStyles.Selectable, false);
        Visible = false;
        timer.Tick += (s, e) => { if (Visible) Invalidate(); };
    }

    public void Begin() { started = DateTime.Now; running = true; Visible = true; timer.Start(); Invalidate(); }
    public void End() { running = false; timer.Stop(); Visible = false; }

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }

    static Color Mix(Color a, Color b, double t)
    {
        t = Math.Max(0, Math.Min(1, t));
        return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Backdrop.Paint(g, this, false);
        if (!running) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        double t = (DateTime.Now - started).TotalSeconds;
        bool recording = t < RecordSeconds;
        double fade = Math.Min(1.0, t / 0.6);                       // плавное появление
        float cx = Width / 2f, cy = (Height - 26) / 2f;
        double energy = recording ? 1.0 : 0.55;                     // после записи волны спокойнее

        // 1) расходящиеся кольца
        for (int k = 0; k < 3; k++)
        {
            double p = (t * 0.5 + k / 3.0) % 1.0;
            float r = (float)(30 + p * 78);
            int a = (int)((1 - p) * (1 - p) * 120 * fade * (recording ? 1 : 0.6));
            using (var pen = new Pen(Color.FromArgb(Math.Max(0, a), Theme.Accent), 2f))
                g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
        }

        // 2) эквалайзер из скруглённых полосок, сильнее у центра
        int n = 51; float gap = (Width - 30f) / (n - 1);
        using (var pen = new Pen(Theme.Accent, 5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            for (int i = 0; i < n; i++)
            {
                float x = 15 + i * gap;
                float dx = Math.Abs(x - cx);
                if (dx < 40) continue;                              // под центральным кругом
                double d = (x - cx) / (Width / 2.0);
                double env = Math.Exp(-d * d * 2.2);                // колокол: края ниже
                double wave = 0.55 * Math.Abs(Math.Sin(t * 3.1 + i * 0.47))
                            + 0.30 * Math.Abs(Math.Sin(t * 5.3 - i * 0.83))
                            + 0.15 * Math.Abs(Math.Sin(t * 8.1 + i * 1.9));
                if (!recording) wave = 0.5 + 0.5 * Math.Sin(t * 4.0 - Math.Abs(d) * 9.0);  // бегущая волна «поиска»
                double h = (6 + (Height - 80) * 0.5 * env * wave * energy) * fade;
                pen.Color = Color.FromArgb((int)(255 * (0.35 + 0.65 * env) * fade), Mix(Theme.AccentDark, Theme.Accent, env * wave + 0.15));
                g.DrawLine(pen, x, cy - (float)h, x, cy + (float)h);
            }
        }

        // 3) центральный диск с нотой и круговым таймером
        float R = 30;
        using (var glow = new SolidBrush(Color.FromArgb((int)(40 + 25 * Math.Sin(t * 4)), Theme.Accent)))
            g.FillEllipse(glow, cx - R - 8, cy - R - 8, (R + 8) * 2, (R + 8) * 2);
        using (var b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, cx - R, cy - R, R * 2, R * 2);
        using (var f = new Font("Segoe UI Symbol", 20f, FontStyle.Bold))
        using (var b = new SolidBrush(Theme.Ink))
        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            g.DrawString("\u266A", f, b, new RectangleF(cx - R, cy - R, R * 2, R * 2), sf);
        float ar = R + 8;
        using (var back = new Pen(Color.FromArgb(70, Theme.Muted), 3f))
            g.DrawEllipse(back, cx - ar, cy - ar, ar * 2, ar * 2);
        float sweep = recording ? (float)(360.0 * t / RecordSeconds) : 360f;
        using (var arc = new Pen(Theme.Accent, 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            if (recording) g.DrawArc(arc, cx - ar, cy - ar, ar * 2, ar * 2, -90f, sweep);
            else g.DrawArc(arc, cx - ar, cy - ar, ar * 2, ar * 2, (float)(t * 300 % 360), 90f);   // крутится при поиске
        }

        // 4) подпись
        string caption = recording
            ? "Слушаю… осталось " + Math.Max(1, (int)Math.Ceiling(RecordSeconds - t)) + " с"
            : "Ищу совпадение в каталоге" + new string('.', 1 + (int)(t * 2) % 3);
        using (var f = new Font("Segoe UI", 10f))
        using (var b = new SolidBrush(Theme.Muted))
        using (var sf = new StringFormat { Alignment = StringAlignment.Center })
            g.DrawString(caption, f, b, new RectangleF(0, Height - 24, Width, 22), sf);
    }
}

// Тёмное меню значка в трее: цвета берутся из текущей темы программы.
class DarkMenuColors : ProfessionalColorTable
{
    public DarkMenuColors() { UseSystemColors = false; }
    public override Color ToolStripDropDownBackground { get { return Theme.Card; } }
    public override Color ImageMarginGradientBegin { get { return Theme.Card; } }
    public override Color ImageMarginGradientMiddle { get { return Theme.Card; } }
    public override Color ImageMarginGradientEnd { get { return Theme.Card; } }
    public override Color MenuBorder { get { return Theme.Line; } }
    public override Color MenuItemBorder { get { return Theme.Accent; } }
    public override Color MenuItemSelected { get { return Theme.Field; } }
    public override Color MenuItemSelectedGradientBegin { get { return Theme.Field; } }
    public override Color MenuItemSelectedGradientEnd { get { return Theme.Field; } }
    public override Color SeparatorDark { get { return Theme.Line; } }
    public override Color SeparatorLight { get { return Theme.Line; } }
}
