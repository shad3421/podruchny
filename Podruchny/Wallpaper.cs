using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

enum WallKind { None, Image, Gif, Video }

// Wallpapers added by the user are copied into %APPDATA%\PCHelper\wallpapers.
static class WallpaperLibrary
{
    static readonly string[] Pics = { ".jpg", ".jpeg", ".png", ".bmp" };
    static readonly string[] Vids = { ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mpg", ".mpeg" };
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PCHelper", "wallpapers");
    public const string Filter = "Все обои|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.mp4;*.m4v;*.mov;*.wmv;*.avi;*.mpg;*.mpeg"
        + "|Картинки|*.jpg;*.jpeg;*.png;*.bmp|Живые: GIF и видео|*.gif;*.mp4;*.m4v;*.mov;*.wmv;*.avi;*.mpg;*.mpeg";

    public static WallKind KindOf(string file)
    {
        string ext = Path.GetExtension(file).ToLowerInvariant();
        if (ext == ".gif") return WallKind.Gif;
        if (Array.IndexOf(Pics, ext) >= 0) return WallKind.Image;
        if (Array.IndexOf(Vids, ext) >= 0) return WallKind.Video;
        return WallKind.None;
    }

    public static List<string> List()
    {
        var list = new List<string>();
        if (!Directory.Exists(Dir)) return list;
        foreach (string f in Directory.GetFiles(Dir)) if (KindOf(f) != WallKind.None) list.Add(f);
        list.Sort((a, b) => File.GetCreationTimeUtc(a).CompareTo(File.GetCreationTimeUtc(b)));
        return list;
    }

    public static string Add(string src)
    {
        if (KindOf(src) == WallKind.None)
            throw new Exception("формат " + Path.GetExtension(src) + " не поддерживается");
        Directory.CreateDirectory(Dir);
        string ext = Path.GetExtension(src).ToLowerInvariant();
        string name = Path.GetFileNameWithoutExtension(src);
        foreach (char ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
        string dest = Path.Combine(Dir, name + ext);
        int n = 2;
        while (File.Exists(dest)) dest = Path.Combine(Dir, name + " (" + (n++) + ")" + ext);
        File.Copy(src, dest);
        return dest;
    }

    // Preview for the list. Videos have no preview (null).
    public static Bitmap Thumb(string file, WallKind kind, int w, int h)
    {
        if (kind != WallKind.Image && kind != WallKind.Gif) return null;
        using (var ms = new MemoryStream(File.ReadAllBytes(file)))
        using (var img = Image.FromStream(ms))
        {
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Theme.Back);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(img, WallpaperEngine.Cover(new Size(img.Width, img.Height), new Size(w, h)));
            }
            return bmp;
        }
    }
}

// Keeps the current wallpaper rendered at window size: Frame is what the interface paints behind itself.
class WallpaperEngine : IDisposable
{
    public event Action Changed;          // a new frame is ready
    public event Action<string> Failed;   // the wallpaper stopped working (message)
    public Bitmap Frame { get; private set; }
    public string Error { get; private set; }
    public bool HasWallpaper { get { return kind != WallKind.None && ready; } }

    Size size = Size.Empty;
    Bitmap baseFrame;                     // wallpaper without dimming
    WallKind kind;
    string path;
    bool ready, paused, animate = true;
    int dim = 35;
    Image gif; MemoryStream gifData; FrameDimension gifDim; int gifCount, gifIndex; int[] gifDelay;
    VideoSource video; DateTime videoStart;
    readonly Timer timer = new Timer();

    public WallpaperEngine() { timer.Tick += OnTick; }

    public int Dim
    {
        get { return dim; }
        set { value = Math.Max(0, Math.Min(90, value)); if (value == dim) return; dim = value; Bake(); Raise(); }
    }
    public bool Animate
    {
        get { return animate; }
        set { if (value == animate) return; animate = value; if (kind == WallKind.Gif || kind == WallKind.Video) Load(path); }
    }

    public static Rectangle Cover(Size src, Size dst)
    {
        double s = Math.Max((double)dst.Width / src.Width, (double)dst.Height / src.Height);
        int w = (int)Math.Ceiling(src.Width * s), h = (int)Math.Ceiling(src.Height * s);
        return new Rectangle((dst.Width - w) / 2, (dst.Height - h) / 2, w, h);
    }

    public void Resize(Size s)
    {
        if (s.Width <= 0 || s.Height <= 0 || (s == size && Frame != null)) return;
        size = s;
        if (Frame != null) Frame.Dispose();
        if (baseFrame != null) baseFrame.Dispose();
        Frame = new Bitmap(s.Width, s.Height, PixelFormat.Format32bppPArgb);
        baseFrame = new Bitmap(s.Width, s.Height, PixelFormat.Format32bppPArgb);
        Frame.SetResolution(96, 96); baseFrame.SetResolution(96, 96);
        Load(path);
    }

    // file == null or "" means no wallpaper. Returns false when the file could not be shown (see Error).
    public bool Load(string file)
    {
        Unload();
        path = file; Error = null;
        kind = string.IsNullOrEmpty(file) ? WallKind.None : WallpaperLibrary.KindOf(file);
        if (baseFrame == null) return true;   // Resize() will load it
        bool ok = true;
        try
        {
            if (kind == WallKind.Image) { using (var img = ReadImage(file)) DrawCover(img); ready = true; }
            else if (kind == WallKind.Gif) OpenGif(file);
            else if (kind == WallKind.Video)
            {
                video = VideoSource.Open(file, size);
                videoStart = DateTime.Now;
                StartTimer(40);
            }
        }
        catch (Exception ex)
        {
            Error = Unwrap(ex).Message; ok = false;
            Unload(); kind = WallKind.None; path = null;
        }
        if (kind == WallKind.None || (kind == WallKind.Video && !ready)) DrawDefault();
        Bake(); Raise();
        return ok;
    }

    // the colour theme changed: repaint the built-in background (a real wallpaper stays as it is)
    public void ThemeChanged()
    {
        if (baseFrame == null) return;
        if (kind == WallKind.None || (kind == WallKind.Video && !ready)) { DrawDefault(); Bake(); }
        Raise();
    }

    public void Pause()
    {
        if (paused) return;
        paused = true; timer.Stop();
        if (video != null) video.Pause();
    }
    public void Resume()
    {
        if (!paused) return;
        paused = false;
        bool moving = animate && (kind == WallKind.Video || (kind == WallKind.Gif && gifCount > 1));
        if (!moving) return;
        if (video != null) video.Play();
        timer.Start();
    }

    void Unload()
    {
        timer.Stop();
        ready = false;
        if (gif != null) { gif.Dispose(); gif = null; }
        if (gifData != null) { gifData.Dispose(); gifData = null; }
        if (video != null) { video.Dispose(); video = null; }
        gifCount = 0;
    }

    static Exception Unwrap(Exception ex)
    {
        while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
        return ex;
    }

    static Image ReadImage(string file) { return new Bitmap(new MemoryStream(File.ReadAllBytes(file))); }

    void DrawCover(Image img)
    {
        using (var g = Graphics.FromImage(baseFrame))
        using (var attr = new ImageAttributes())
        {
            attr.SetWrapMode(WrapMode.TileFlipXY);
            g.Clear(Theme.Back);
            g.InterpolationMode = animate && kind != WallKind.Image ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            Rectangle r = Cover(new Size(img.Width, img.Height), size);
            g.DrawImage(img, r, 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, attr);
        }
    }

    void DrawDefault()
    {
        using (var g = Graphics.FromImage(baseFrame)) Backdrop.DrawDefault(g, size);
    }

    void Bake()
    {
        if (Frame == null || baseFrame == null) return;
        using (var g = Graphics.FromImage(Frame))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(baseFrame, new Rectangle(0, 0, Frame.Width, Frame.Height), 0, 0, baseFrame.Width, baseFrame.Height, GraphicsUnit.Pixel);
            g.CompositingMode = CompositingMode.SourceOver;
            if (HasWallpaper && dim > 0)
                using (var b = new SolidBrush(Color.FromArgb(dim * 255 / 100, 5, 6, 10)))
                    g.FillRectangle(b, 0, 0, Frame.Width, Frame.Height);
        }
    }

    void Raise() { if (Changed != null) Changed(); }

    void StartTimer(int ms)
    {
        timer.Interval = Math.Max(10, ms);
        if (!paused) timer.Start();
    }

    // ----- animated GIF -----
    void OpenGif(string file)
    {
        gifData = new MemoryStream(File.ReadAllBytes(file));
        gif = Image.FromStream(gifData);
        gifDim = new FrameDimension(gif.FrameDimensionsList[0]);
        gifCount = Math.Max(1, gif.GetFrameCount(gifDim));
        gifDelay = new int[gifCount];
        for (int i = 0; i < gifCount; i++) gifDelay[i] = 100;
        try
        {
            byte[] d = gif.GetPropertyItem(0x5100).Value;   // frame delays, 1/100 s
            for (int i = 0; i < gifCount && i * 4 + 3 < d.Length; i++)
            {
                int ms = BitConverter.ToInt32(d, i * 4) * 10;
                if (ms <= 10) ms = 100;                      // browsers do the same for 0/1 delays
                gifDelay[i] = Math.Max(30, Math.Min(5000, ms));
            }
        }
        catch { }
        gifIndex = 0;
        gif.SelectActiveFrame(gifDim, 0);
        DrawCover(gif);
        ready = true;
        if (animate && gifCount > 1) StartTimer(gifDelay[0]);
    }

    void OnTick(object sender, EventArgs e)
    {
        if (paused) return;
        try
        {
            if (kind == WallKind.Gif && gif != null)
            {
                gifIndex = (gifIndex + 1) % gifCount;
                gif.SelectActiveFrame(gifDim, gifIndex);
                DrawCover(gif);
                timer.Interval = gifDelay[gifIndex];
                Bake(); Raise();
            }
            else if (kind == WallKind.Video && video != null)
            {
                if (video.Grab(baseFrame))
                {
                    ready = true; Bake(); Raise();
                    if (!animate) { timer.Stop(); video.Pause(); }
                }
                else if (video.Error != null) Fail(video.Error);
                else if (!ready && (DateTime.Now - videoStart).TotalSeconds > 12)
                    Fail("Видео не открылось за 12 секунд. Возможно, для этого файла нет кодека.");
            }
        }
        catch (Exception ex) { Fail(Unwrap(ex).Message); }
    }

    void Fail(string message)
    {
        Error = message;
        Unload(); kind = WallKind.None; path = null;
        DrawDefault(); Bake(); Raise();
        if (Failed != null) Failed(message);
    }

    public void Dispose()
    {
        Unload();
        timer.Dispose();
        if (Frame != null) Frame.Dispose();
        if (baseFrame != null) baseFrame.Dispose();
        Frame = null; baseFrame = null;
    }
}

// Reflection helpers: the WPF assemblies are loaded at run time, so the program builds and runs even where they are missing.
static class Rf
{
    const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    public static object Get(object o, string name) { return o.GetType().InvokeMember(name, BindingFlags.GetProperty | F, null, o, null); }
    public static void Set(object o, string name, object value) { o.GetType().InvokeMember(name, BindingFlags.SetProperty | F, null, o, new object[] { value }); }
    public static object Call(object o, string name, params object[] args) { return o.GetType().InvokeMember(name, BindingFlags.InvokeMethod | F, null, o, args); }
}

// Plays a video with the media player built into Windows (WPF MediaPlayer) and copies its frames into a bitmap.
class VideoSource : IDisposable
{
    static Assembly core, wbase;
    static Type tPlayer, tVisual, tRect, tInt32Rect, tTarget;
    static object pixelFormat;

    object player, target;
    Delegate failedHandler;
    readonly Size size;
    public string Error { get; private set; }

    VideoSource(Size s) { size = s; }

    static void Init()
    {
        if (core != null) return;
        string tail = ", Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        Assembly c = Assembly.Load("PresentationCore" + tail);
        wbase = Assembly.Load("WindowsBase" + tail);
        tPlayer = c.GetType("System.Windows.Media.MediaPlayer", true);
        tVisual = c.GetType("System.Windows.Media.DrawingVisual", true);
        tTarget = c.GetType("System.Windows.Media.Imaging.RenderTargetBitmap", true);
        tRect = wbase.GetType("System.Windows.Rect", true);
        tInt32Rect = wbase.GetType("System.Windows.Int32Rect", true);
        pixelFormat = c.GetType("System.Windows.Media.PixelFormats", true).GetProperty("Pbgra32").GetValue(null, null);
        core = c;
    }

    public static VideoSource Open(string file, Size size)
    {
        try { Init(); }
        catch (Exception) { throw new Exception("Для видео нужен WPF из .NET Framework 4 (он есть в Windows 7 и новее)."); }
        var v = new VideoSource(size);
        v.player = Activator.CreateInstance(tPlayer);
        try   // optional: early error message; some systems refuse this binding, then the 15 s timeout is used
        {
            EventInfo ev = tPlayer.GetEvent("MediaFailed");
            v.failedHandler = Delegate.CreateDelegate(ev.EventHandlerType, v, "OnFailed");
            ev.AddEventHandler(v.player, v.failedHandler);
        }
        catch { }
        Rf.Set(v.player, "IsMuted", true);
        Rf.Set(v.player, "Volume", 0.0);
        Rf.Call(v.player, "Open", new Uri(file));
        Rf.Call(v.player, "Play");
        return v;
    }

    public void OnFailed(object sender, EventArgs e)
    {
        string msg = "Не удалось открыть видео. Нужен Проигрыватель Windows Media и кодек для этого файла.";
        try
        {
            Exception ex = Rf.Get(e, "ErrorException") as Exception;
            if (ex != null && !string.IsNullOrEmpty(ex.Message)) msg += "\n" + ex.Message;
        }
        catch { }
        Error = msg;
    }

    public void Pause() { if (player != null) Rf.Call(player, "Pause"); }
    public void Play() { if (player != null) Rf.Call(player, "Play"); }

    // Draws the current video frame into 'dest' (window sized, "cover" scaling). False while there is no frame yet.
    public bool Grab(Bitmap dest)
    {
        if (player == null) return false;
        int vw = (int)Rf.Get(player, "NaturalVideoWidth"), vh = (int)Rf.Get(player, "NaturalVideoHeight");
        if (vw <= 0 || vh <= 0) return false;
        LoopIfFinished();

        Rectangle c = WallpaperEngine.Cover(new Size(vw, vh), size);
        object visual = Activator.CreateInstance(tVisual);
        object dc = Rf.Call(visual, "RenderOpen");
        object rect = Activator.CreateInstance(tRect, new object[] { (double)c.X, (double)c.Y, (double)c.Width, (double)c.Height });
        Rf.Call(dc, "DrawVideo", player, rect);
        Rf.Call(dc, "Close");
        if (target == null) target = Activator.CreateInstance(tTarget, new object[] { size.Width, size.Height, 96.0, 96.0, pixelFormat });
        Rf.Call(target, "Clear");
        Rf.Call(target, "Render", visual);

        BitmapData bd = dest.LockBits(new Rectangle(Point.Empty, dest.Size), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            object area = Activator.CreateInstance(tInt32Rect, new object[] { 0, 0, size.Width, size.Height });
            Rf.Call(target, "CopyPixels", area, bd.Scan0, bd.Stride * size.Height, bd.Stride);
        }
        finally { dest.UnlockBits(bd); }
        return true;
    }

    void LoopIfFinished()
    {
        object dur = Rf.Get(player, "NaturalDuration");
        if (!(bool)Rf.Get(dur, "HasTimeSpan")) return;
        TimeSpan total = (TimeSpan)Rf.Get(dur, "TimeSpan");
        TimeSpan pos = (TimeSpan)Rf.Get(player, "Position");
        if (total > TimeSpan.Zero && pos >= total - TimeSpan.FromMilliseconds(120))
        {
            Rf.Set(player, "Position", TimeSpan.Zero);
            Rf.Call(player, "Play");
        }
    }

    public void Dispose()
    {
        if (player == null) return;
        try { Rf.Call(player, "Close"); } catch { }
        player = null; target = null;
    }
}
