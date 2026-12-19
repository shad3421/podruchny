using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// ---------- Изменение голоса микрофона в реальном времени ----------
// Микрофон -> смена высоты тона -> 5-полосный эквалайзер -> эффект -> выбранное устройство вывода.
// Работает через стандартный winmm (без сторонних библиотек). Чтобы голос слышали в Discord и играх,
// выведите его на виртуальный кабель (например VB-Cable: выход «CABLE Input»), а в Discord выберите «CABLE Output».

static class WinMM
{
    public const uint WAVE_MAPPER = 0xFFFFFFFF;
    public const uint CALLBACK_EVENT = 0x00050000;
    public const int WHDR_DONE = 1, WHDR_INQUEUE = 0x10;

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    public struct WAVEFORMATEX
    {
        public ushort wFormatTag, nChannels;
        public uint nSamplesPerSec, nAvgBytesPerSec;
        public ushort nBlockAlign, wBitsPerSample, cbSize;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength, dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags, dwLoops;
        public IntPtr lpNext, reserved;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WAVEINCAPS
    {
        public ushort wMid, wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
        public uint dwFormats;
        public ushort wChannels, wReserved1;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WAVEOUTCAPS
    {
        public ushort wMid, wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
        public uint dwFormats;
        public ushort wChannels, wReserved1;
        public uint dwSupport;
    }

    [DllImport("winmm.dll")] public static extern uint waveInGetNumDevs();
    [DllImport("winmm.dll", EntryPoint = "waveInGetDevCapsW", CharSet = CharSet.Unicode)] public static extern int waveInGetDevCaps(UIntPtr id, ref WAVEINCAPS caps, uint size);
    [DllImport("winmm.dll")] public static extern int waveInOpen(out IntPtr h, UIntPtr dev, ref WAVEFORMATEX fmt, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] public static extern int waveInClose(IntPtr h);
    [DllImport("winmm.dll")] public static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] public static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] public static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] public static extern int waveInStart(IntPtr h);
    [DllImport("winmm.dll")] public static extern int waveInReset(IntPtr h);

    [DllImport("winmm.dll")] public static extern uint waveOutGetNumDevs();
    [DllImport("winmm.dll", EntryPoint = "waveOutGetDevCapsW", CharSet = CharSet.Unicode)] public static extern int waveOutGetDevCaps(UIntPtr id, ref WAVEOUTCAPS caps, uint size);
    [DllImport("winmm.dll")] public static extern int waveOutOpen(out IntPtr h, UIntPtr dev, ref WAVEFORMATEX fmt, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] public static extern int waveOutClose(IntPtr h);
    [DllImport("winmm.dll")] public static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] public static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] public static extern int waveOutWrite(IntPtr h, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] public static extern int waveOutReset(IntPtr h);

    public static WAVEFORMATEX Format(int rate)
    {
        var f = new WAVEFORMATEX();
        f.wFormatTag = 1; f.nChannels = 1; f.nSamplesPerSec = (uint)rate; f.wBitsPerSample = 16;
        f.nBlockAlign = 2; f.nAvgBytesPerSec = (uint)(rate * 2); f.cbSize = 0;
        return f;
    }
    public static UIntPtr Dev(int id) { return id < 0 ? new UIntPtr(WAVE_MAPPER) : new UIntPtr((uint)id); }
    public static int HdrSize { get { return Marshal.SizeOf(typeof(WAVEHDR)); } }
    static readonly int flagsOff = (int)Marshal.OffsetOf(typeof(WAVEHDR), "dwFlags");
    static readonly int recOff = (int)Marshal.OffsetOf(typeof(WAVEHDR), "dwBytesRecorded");
    public static int Flags(IntPtr hdr) { return Marshal.ReadInt32(hdr, flagsOff); }
    public static int Recorded(IntPtr hdr) { return Marshal.ReadInt32(hdr, recOff); }
}

// ---------- обработка звука ----------

class Biquad
{
    float b0 = 1, b1, b2, a1, a2, z1, z2;
    public bool Bypass = true;
    void Set(double nb0, double nb1, double nb2, double na0, double na1, double na2)
    {
        b0 = (float)(nb0 / na0); b1 = (float)(nb1 / na0); b2 = (float)(nb2 / na0);
        a1 = (float)(na1 / na0); a2 = (float)(na2 / na0);
    }
    public void Peaking(double fs, double f0, double dB, double q)
    {
        Bypass = Math.Abs(dB) < 0.05;
        if (Bypass) return;
        double A = Math.Pow(10, dB / 40), w = 2 * Math.PI * f0 / fs, c = Math.Cos(w), al = Math.Sin(w) / (2 * q);
        Set(1 + al * A, -2 * c, 1 - al * A, 1 + al / A, -2 * c, 1 - al / A);
    }
    public void LowShelf(double fs, double f0, double dB)
    {
        Bypass = Math.Abs(dB) < 0.05;
        if (Bypass) return;
        double A = Math.Pow(10, dB / 40), w = 2 * Math.PI * f0 / fs, c = Math.Cos(w), s2 = 2 * Math.Sqrt(A) * Math.Sin(w) * 0.70710678;
        Set(A * ((A + 1) - (A - 1) * c + s2), 2 * A * ((A - 1) - (A + 1) * c), A * ((A + 1) - (A - 1) * c - s2),
            (A + 1) + (A - 1) * c + s2, -2 * ((A - 1) + (A + 1) * c), (A + 1) + (A - 1) * c - s2);
    }
    public void HighShelf(double fs, double f0, double dB)
    {
        Bypass = Math.Abs(dB) < 0.05;
        if (Bypass) return;
        double A = Math.Pow(10, dB / 40), w = 2 * Math.PI * f0 / fs, c = Math.Cos(w), s2 = 2 * Math.Sqrt(A) * Math.Sin(w) * 0.70710678;
        Set(A * ((A + 1) + (A - 1) * c + s2), -2 * A * ((A - 1) + (A + 1) * c), A * ((A + 1) + (A - 1) * c - s2),
            (A + 1) - (A - 1) * c + s2, 2 * ((A - 1) - (A + 1) * c), (A + 1) - (A - 1) * c - s2);
    }
    public void LowPass(double fs, double f0)
    {
        Bypass = false;
        double w = 2 * Math.PI * f0 / fs, c = Math.Cos(w), al = Math.Sin(w) / (2 * 0.707);
        Set((1 - c) / 2, 1 - c, (1 - c) / 2, 1 + al, -2 * c, 1 - al);
    }
    public void HighPass(double fs, double f0)
    {
        Bypass = false;
        double w = 2 * Math.PI * f0 / fs, c = Math.Cos(w), al = Math.Sin(w) / (2 * 0.707);
        Set((1 + c) / 2, -(1 + c), (1 + c) / 2, 1 + al, -2 * c, 1 - al);
    }
    public float Process(float x)
    {
        if (Bypass) return x;
        float y = b0 * x + z1;
        z1 = b1 * x - a1 * y + z2;
        z2 = b2 * x - a2 * y;
        return y;
    }
}

// Смена высоты тона двумя «плавающими» точками чтения с перекрёстным затуханием (малая задержка, ~20 мс).
class PitchShifter
{
    const int Size = 8192, Mask = Size - 1;
    readonly float[] buf = new float[Size];
    readonly double win;
    int w;
    double phase;
    public PitchShifter(double windowSamples) { win = windowSamples; }
    public float Process(float x, double ratio)
    {
        buf[w] = x;
        phase += (1.0 - ratio) / win;
        phase -= Math.Floor(phase);
        double p2 = phase + 0.5; if (p2 >= 1) p2 -= 1;
        float y = Tap(phase) * Gain(phase) + Tap(p2) * Gain(p2);
        w = (w + 1) & Mask;
        return y;
    }
    float Tap(double ph)
    {
        double r = w - (ph * win + 1);
        int i0 = (int)Math.Floor(r);
        float f = (float)(r - i0);
        float a = buf[i0 & Mask], b = buf[(i0 + 1) & Mask];
        return a + (b - a) * f;
    }
    static float Gain(double ph) { return (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * ph)); }
}

// Небольшая реверберация (4 гребёнчатых и 2 всепропускающих фильтра) — эффект «Пещера».
class Reverb
{
    static readonly int[] CombLen = { 1116, 1188, 1277, 1356 };
    static readonly int[] AllLen = { 556, 441 };
    readonly float[][] comb = new float[4][], all = new float[2][];
    readonly int[] ci = new int[4], ai = new int[2];
    readonly float[] cf = new float[4];
    public Reverb()
    {
        for (int i = 0; i < 4; i++) comb[i] = new float[CombLen[i]];
        for (int i = 0; i < 2; i++) all[i] = new float[AllLen[i]];
    }
    public float Process(float x)
    {
        float input = x * 0.06f, sum = 0;
        for (int i = 0; i < 4; i++)
        {
            float o = comb[i][ci[i]];
            cf[i] = o * 0.75f + cf[i] * 0.25f;
            comb[i][ci[i]] = input + cf[i] * 0.88f;
            if (++ci[i] >= comb[i].Length) ci[i] = 0;
            sum += o;
        }
        for (int i = 0; i < 2; i++)
        {
            float bo = all[i][ai[i]];
            float o = -sum + bo;
            all[i][ai[i]] = sum + bo * 0.5f;
            if (++ai[i] >= all[i].Length) ai[i] = 0;
            sum = o;
        }
        return x * 0.75f + sum * 1.1f;
    }
}

// ---------- студийная обработка микрофона ----------
// Цепочка как у студийного микрофона: срез низов (гул, «бубнёж»), шумоподавление (адаптивный гейт + динамический
// фильтр шипения), коррекция тембра, деэссер (убирает «с»), компрессор и лимитер.
class StudioParams
{
    public bool On;
    public float Noise, Comp, Clarity;   // 0..1
}

class StudioChain
{
    const int Rate = VoiceEngine.Rate, Look = 220;   // 220 отсчётов ≈ 5 мс «взгляда вперёд», чтобы гейт не срезал начало слов
    readonly Biquad hp1 = new Biquad(), hp2 = new Biquad(), hiss = new Biquad();
    readonly Biquad mud = new Biquad(), pres = new Biquad(), air = new Biquad(), sibHp = new Biquad();
    readonly float[] delay = new float[512];
    int dw, hold, lpCount;
    float env, floorLevel = 0.01f, gain = 1f, floorGain = 1f, mult = 3f, noise;
    float grDb, sibEnv, thrDb, ratio, makeup, aA, aR;
    bool compOn;

    public void Configure(float n, float c, float cl)
    {
        noise = n;
        hp1.HighPass(Rate, 85); hp2.HighPass(Rate, 85);
        sibHp.HighPass(Rate, 5500);
        mud.Peaking(Rate, 250, -1.5 - 2.0 * cl, 0.8);
        pres.Peaking(Rate, 3200, 4.0 * cl, 0.8);
        air.HighShelf(Rate, 10000, 3.0 * cl);
        floorGain = (float)Math.Pow(10, -(6 + 24 * n) / 20.0);
        mult = 1.6f + 2.4f * n;
        compOn = c > 0.02f;
        thrDb = -12f - 14f * c;
        ratio = 1.5f + 3.5f * c;
        makeup = -thrDb * (1f - 1f / ratio) * 0.5f;
        aA = (float)Math.Exp(-1.0 / (0.006 * Rate));
        aR = (float)Math.Exp(-1.0 / (0.12 * Rate));
    }

    // до смены голоса: срез низов + шумоподавление
    public float Pre(float x)
    {
        x = hp2.Process(hp1.Process(x));
        float ax = x < 0 ? -x : x;
        env = ax > env ? env + (ax - env) * 0.2f : env * 0.9995f;
        // уровень шума: быстро падает в паузах, медленно растёт (речь за шум не принимается)
        floorLevel = env < floorLevel ? floorLevel + (env - floorLevel) * 0.01f : floorLevel * 1.000008f;
        if (floorLevel > 0.05f) floorLevel = 0.05f;
        if (floorLevel < 0.0004f) floorLevel = 0.0004f;

        delay[dw] = x;
        float d = delay[(dw - Look) & 511];
        dw = (dw + 1) & 511;
        if (noise < 0.02f) return d;

        float thr = Math.Max(floorLevel * mult, 0.0025f);
        bool open = env > thr;
        if (open) hold = 4410; else if (hold > 0) hold--;   // удержание ~100 мс, чтобы не «глотать» хвосты слов
        float target = (open || hold > 0) ? 1f : floorGain;
        gain += (target - gain) * (target > gain ? 0.02f : 0.0004f);
        float y = d * gain;

        // шипение: чем тише, тем сильнее срезаются верха
        if (++lpCount >= 64)
        {
            lpCount = 0;
            float t = (gain - floorGain) / Math.Max(0.001f, 1f - floorGain);
            if (t > 0.98f) hiss.Bypass = true;
            else hiss.LowPass(Rate, 2800 + 11000 * Math.Max(0f, t));
        }
        return hiss.Process(y);
    }

    // после смены голоса и эквалайзера: тембр, деэссер, компрессор
    public float Post(float y)
    {
        y = air.Process(pres.Process(mud.Process(y)));

        float sib = sibHp.Process(y);
        float a = sib < 0 ? -sib : sib;
        sibEnv = a > sibEnv ? sibEnv + (a - sibEnv) * 0.3f : sibEnv * 0.998f;
        if (sibEnv > 0.03f) y -= sib * Math.Min(0.75f, (sibEnv - 0.03f) / sibEnv);

        if (compOn)
        {
            float ay = y < 0 ? -y : y;
            if (ay < 1e-5f) ay = 1e-5f;
            float over = 20f * (float)Math.Log10(ay) - thrDb, target;
            const float knee = 6f;
            if (over <= -knee / 2) target = 0;
            else if (over >= knee / 2) target = -over * (1f - 1f / ratio);
            else { float t = over + knee / 2; target = -(1f - 1f / ratio) * t * t / (2 * knee); }
            grDb = target + (grDb - target) * (target < grDb ? aA : aR);
            y *= (float)Math.Pow(10, (grDb + makeup) / 20.0);
        }
        return y;
    }
}

class VoiceParams
{
    public float Pitch;                       // полутоны, -12..+12
    public float[] Eq = new float[5];         // дБ на полосу
    public int Effect;                        // VoicePresets.Fx*
}

static class VoicePresets
{
    public const int FxNone = 0, FxRobot = 1, FxRadio = 2, FxCave = 3;
    public static readonly string[] EqLabels = { "100 Гц", "300 Гц", "1 кГц", "3 кГц", "8 кГц" };
    public static readonly string[] Names = { "Обычный", "Высокий", "Тонкий", "Низкий", "Бас", "Робот", "Радио", "Пещера" };
    public static readonly int[] Pitch = { 0, 4, 8, -4, -8, -1, 0, -2 };
    public static readonly int[] Effect = { FxNone, FxNone, FxNone, FxNone, FxNone, FxRobot, FxRadio, FxCave };
    public static readonly int[][] Eq =
    {
        new[] {  0,  0, 0,  0,  0 },   // Обычный
        new[] { -3, -1, 0,  2,  3 },   // Высокий
        new[] { -6, -2, 1,  3,  4 },   // Тонкий
        new[] {  4,  2, 0, -1, -2 },   // Низкий
        new[] {  8,  4, 0, -3, -5 },   // Бас
        new[] {  0,  0, 2,  3,  0 },   // Робот
        new[] { -8, -2, 3,  4, -6 },   // Радио
        new[] {  3,  2, 0, -1, -2 }    // Пещера
    };
}

// ---------- вывод звука ----------

class WaveOutPort
{
    const int Count = 5;
    readonly IntPtr[] hdr = new IntPtr[Count], buf = new IntPtr[Count];
    readonly int bytes;
    IntPtr h;
    int next;
    public bool IsOpen { get { return h != IntPtr.Zero; } }

    public WaveOutPort(int bufBytes) { bytes = bufBytes; }

    public int Open(int dev, int rate)
    {
        var fmt = WinMM.Format(rate);
        int r = WinMM.waveOutOpen(out h, WinMM.Dev(dev), ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
        if (r != 0) { h = IntPtr.Zero; return r; }
        for (int i = 0; i < Count; i++)
        {
            buf[i] = Marshal.AllocHGlobal(bytes);
            hdr[i] = Marshal.AllocHGlobal(WinMM.HdrSize);
            var hd = new WinMM.WAVEHDR { lpData = buf[i], dwBufferLength = (uint)bytes };
            Marshal.StructureToPtr(hd, hdr[i], false);
            WinMM.waveOutPrepareHeader(h, hdr[i], (uint)WinMM.HdrSize);
        }
        return 0;
    }
    public void Write(short[] data, int n)
    {
        if (h == IntPtr.Zero) return;
        for (int k = 0; k < Count; k++)
        {
            int i = (next + k) % Count;
            if ((WinMM.Flags(hdr[i]) & WinMM.WHDR_INQUEUE) != 0) continue;
            int len = Math.Min(n * 2, bytes);
            Marshal.Copy(data, 0, buf[i], len / 2);
            var hd = (WinMM.WAVEHDR)Marshal.PtrToStructure(hdr[i], typeof(WinMM.WAVEHDR));
            hd.dwBufferLength = (uint)len;
            Marshal.StructureToPtr(hd, hdr[i], false);
            WinMM.waveOutWrite(h, hdr[i], (uint)WinMM.HdrSize);
            next = (i + 1) % Count;
            return;
        }
        // все буферы заняты — блок пропускаем, чтобы задержка не росла
    }
    public void Close()
    {
        if (h == IntPtr.Zero) return;
        WinMM.waveOutReset(h);
        for (int i = 0; i < Count; i++)
        {
            if (hdr[i] == IntPtr.Zero) continue;
            WinMM.waveOutUnprepareHeader(h, hdr[i], (uint)WinMM.HdrSize);
            Marshal.FreeHGlobal(hdr[i]); Marshal.FreeHGlobal(buf[i]);
            hdr[i] = IntPtr.Zero; buf[i] = IntPtr.Zero;
        }
        WinMM.waveOutClose(h);
        h = IntPtr.Zero;
    }
}

class VoiceEngine
{
    public const int Rate = 44100, Block = 1024, InBuffers = 4;
    static readonly double[] EqFreq = { 100, 300, 1000, 3000, 8000 };

    public volatile float Level;       // пик входного сигнала 0..1
    public volatile bool Faulted;
    public bool Running { get; private set; }

    volatile VoiceParams cur = new VoiceParams();
    VoiceParams applied;
    volatile StudioParams curStudio = new StudioParams();
    StudioParams appliedStudio;
    readonly StudioChain studio = new StudioChain();
    Thread thread;
    volatile bool stop;
    AutoResetEvent evt;
    IntPtr hIn;
    readonly IntPtr[] inHdr = new IntPtr[InBuffers], inBuf = new IntPtr[InBuffers];
    WaveOutPort main, monitor;

    // DSP
    readonly PitchShifter pitch = new PitchShifter(Rate * 0.032);
    readonly Biquad[] eq = { new Biquad(), new Biquad(), new Biquad(), new Biquad(), new Biquad() };
    readonly Biquad fxHp = new Biquad(), fxLp = new Biquad();
    readonly Reverb reverb = new Reverb();
    double ringPhase;
    float ratio = 1f;

    public static List<string> InputDevices()
    {
        var l = new List<string>();
        try
        {
            uint n = WinMM.waveInGetNumDevs();
            for (uint i = 0; i < n; i++)
            {
                var c = new WinMM.WAVEINCAPS();
                WinMM.waveInGetDevCaps(new UIntPtr(i), ref c, (uint)Marshal.SizeOf(typeof(WinMM.WAVEINCAPS)));
                l.Add(c.szPname ?? ("Микрофон " + (i + 1)));
            }
        }
        catch { }
        return l;
    }
    public static List<string> OutputDevices()
    {
        var l = new List<string>();
        try
        {
            uint n = WinMM.waveOutGetNumDevs();
            for (uint i = 0; i < n; i++)
            {
                var c = new WinMM.WAVEOUTCAPS();
                WinMM.waveOutGetDevCaps(new UIntPtr(i), ref c, (uint)Marshal.SizeOf(typeof(WinMM.WAVEOUTCAPS)));
                l.Add(c.szPname ?? ("Выход " + (i + 1)));
            }
        }
        catch { }
        return l;
    }

    public void SetParams(float pitchSemitones, int[] eqDb, int effect)
    {
        var p = new VoiceParams { Pitch = pitchSemitones, Effect = effect };
        for (int i = 0; i < 5; i++) p.Eq[i] = eqDb[i];
        cur = p;
    }

    public void SetStudio(bool on, int noise, int comp, int clarity)
    {
        curStudio = new StudioParams { On = on, Noise = noise / 100f, Comp = comp / 100f, Clarity = clarity / 100f };
    }

    // inDev/outDev: -1 = устройство по умолчанию; monDev: -2 = не слушать себя, -1 = по умолчанию
    // Возвращает null при успехе или текст ошибки.
    public string Start(int inDev, int outDev, int monDev)
    {
        if (Running) return null;
        Faulted = false; stop = false; Level = 0;
        evt = new AutoResetEvent(false);
        var fmt = WinMM.Format(Rate);
        int r = WinMM.waveInOpen(out hIn, WinMM.Dev(inDev), ref fmt, evt.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, WinMM.CALLBACK_EVENT);
        if (r != 0) { hIn = IntPtr.Zero; Cleanup(); return "Не удалось открыть микрофон (код " + r + "). Возможно, его занимает другая программа или доступ запрещён в настройках конфиденциальности Windows."; }
        main = new WaveOutPort(Block * 2);
        r = main.Open(outDev, Rate);
        if (r != 0) { Cleanup(); return "Не удалось открыть устройство вывода (код " + r + ")."; }
        if (monDev > -2 && !(outDev < 0 && monDev < 0))
        {
            monitor = new WaveOutPort(Block * 2);
            if (monitor.Open(monDev, Rate) != 0) monitor = null;
        }
        for (int i = 0; i < InBuffers; i++)
        {
            inBuf[i] = Marshal.AllocHGlobal(Block * 2);
            inHdr[i] = Marshal.AllocHGlobal(WinMM.HdrSize);
            var hd = new WinMM.WAVEHDR { lpData = inBuf[i], dwBufferLength = (uint)(Block * 2) };
            Marshal.StructureToPtr(hd, inHdr[i], false);
            WinMM.waveInPrepareHeader(hIn, inHdr[i], (uint)WinMM.HdrSize);
            WinMM.waveInAddBuffer(hIn, inHdr[i], (uint)WinMM.HdrSize);
        }
        // небольшой запас тишины на выходе, чтобы звук не «рвался» при скачках нагрузки
        var silence = new short[Block];
        for (int i = 0; i < 2; i++) { main.Write(silence, Block); if (monitor != null) monitor.Write(silence, Block); }
        WinMM.waveInStart(hIn);
        Running = true;
        thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "VoiceEngine" };
        thread.Start();
        return null;
    }

    public void Stop()
    {
        if (!Running && hIn == IntPtr.Zero && main == null) return;
        stop = true;
        if (evt != null) try { evt.Set(); } catch { }
        if (thread != null && thread != Thread.CurrentThread) thread.Join(1500);
        thread = null;
        Cleanup();
        Running = false; Level = 0;
    }

    void Cleanup()
    {
        if (hIn != IntPtr.Zero)
        {
            WinMM.waveInReset(hIn);
            for (int i = 0; i < InBuffers; i++)
            {
                if (inHdr[i] == IntPtr.Zero) continue;
                WinMM.waveInUnprepareHeader(hIn, inHdr[i], (uint)WinMM.HdrSize);
                Marshal.FreeHGlobal(inHdr[i]); Marshal.FreeHGlobal(inBuf[i]);
                inHdr[i] = IntPtr.Zero; inBuf[i] = IntPtr.Zero;
            }
            WinMM.waveInClose(hIn);
            hIn = IntPtr.Zero;
        }
        if (main != null) { main.Close(); main = null; }
        if (monitor != null) { monitor.Close(); monitor = null; }
        if (evt != null) { evt.Close(); evt = null; }
    }

    void Run()
    {
        var pcm = new short[Block];
        var outPcm = new short[Block];
        int next = 0;
        try
        {
            while (!stop)
            {
                evt.WaitOne(60);
                while (!stop && (WinMM.Flags(inHdr[next]) & WinMM.WHDR_DONE) != 0)
                {
                    int n = Math.Min(Block, WinMM.Recorded(inHdr[next]) / 2);
                    if (n > 0)
                    {
                        Marshal.Copy(inBuf[next], pcm, 0, n);
                        ProcessBlock(pcm, outPcm, n);
                        main.Write(outPcm, n);
                        if (monitor != null) monitor.Write(outPcm, n);
                    }
                    WinMM.waveInAddBuffer(hIn, inHdr[next], (uint)WinMM.HdrSize);
                    next = (next + 1) % InBuffers;
                }
            }
        }
        catch { Faulted = true; }
    }

    void Apply(VoiceParams p)
    {
        ratio = (float)Math.Pow(2, p.Pitch / 12.0);
        eq[0].LowShelf(Rate, EqFreq[0], p.Eq[0]);
        eq[1].Peaking(Rate, EqFreq[1], p.Eq[1], 0.9);
        eq[2].Peaking(Rate, EqFreq[2], p.Eq[2], 0.9);
        eq[3].Peaking(Rate, EqFreq[3], p.Eq[3], 0.9);
        eq[4].HighShelf(Rate, EqFreq[4], p.Eq[4]);
        if (p.Effect == VoicePresets.FxRadio) { fxHp.HighPass(Rate, 450); fxLp.LowPass(Rate, 3200); }
        else { fxHp.Bypass = true; fxLp.Bypass = true; }
        applied = p;
    }

    void ProcessBlock(short[] src, short[] dst, int n)
    {
        VoiceParams p = cur;
        if (p != applied) Apply(p);
        StudioParams sp = curStudio;
        if (sp != appliedStudio) { studio.Configure(sp.Noise, sp.Comp, sp.Clarity); appliedStudio = sp; }
        bool st = sp.On;
        bool shift = Math.Abs(p.Pitch) > 0.05f;
        int fx = p.Effect;
        float peak = 0;
        for (int i = 0; i < n; i++)
        {
            float x = src[i] / 32768f;
            float ax = x < 0 ? -x : x;
            if (ax > peak) peak = ax;
            if (st) x = studio.Pre(x);
            float y = shift ? pitch.Process(x, ratio) : x;
            for (int b = 0; b < 5; b++) y = eq[b].Process(y);
            if (fx == VoicePresets.FxRobot)
            {
                ringPhase += 2 * Math.PI * 48.0 / Rate;
                if (ringPhase > 2 * Math.PI) ringPhase -= 2 * Math.PI;
                y = y * 0.25f + y * (float)Math.Sin(ringPhase) * 0.9f;
            }
            else if (fx == VoicePresets.FxRadio)
            {
                y = fxLp.Process(fxHp.Process(y)) * 1.6f;
                if (y > 0.5f) y = 0.5f + (y - 0.5f) * 0.35f; else if (y < -0.5f) y = -0.5f + (y + 0.5f) * 0.35f;
            }
            else if (fx == VoicePresets.FxCave)
            {
                y = reverb.Process(y);
            }
            if (st) y = studio.Post(y);
            // мягкий ограничитель, чтобы не было щелчков при перегрузке
            if (y > 0.8f) y = 0.8f + 0.2f * (float)Math.Tanh((y - 0.8f) / 0.2f);
            else if (y < -0.8f) y = -0.8f + 0.2f * (float)Math.Tanh((y + 0.8f) / 0.2f);
            dst[i] = (short)(y * 32767f);
        }
        Level = peak;
    }
}

// ---------- элементы интерфейса ----------

// Пять вертикальных полос эквалайзера: тяните ручку мышью, колесо — на 1 дБ, двойной клик — сброс в 0.
class EqPanel : Control
{
    public const int Range = 12;
    readonly int[] gain = new int[5];
    int drag = -1, hover = -1;
    public event EventHandler Changed;
    public event EventHandler Committed;

    public EqPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        SetStyle(ControlStyles.Selectable, false);
        Cursor = Cursors.Hand;
    }
    public int[] Gains { get { return (int[])gain.Clone(); } }
    public void SetGains(int[] g)
    {
        for (int i = 0; i < 5; i++) gain[i] = Math.Max(-Range, Math.Min(Range, g[i]));
        Invalidate();
    }
    void Set(int i, int v)
    {
        v = Math.Max(-Range, Math.Min(Range, v));
        if (gain[i] == v) return;
        gain[i] = v; Invalidate();
        if (Changed != null) Changed(this, EventArgs.Empty);
    }
    float K { get { return Theme.K; } }
    float Top0 { get { return 16 * K; } }
    float Bottom0 { get { return Height - 26 * K; } }
    int BandAt(int x) { return Math.Max(0, Math.Min(4, x * 5 / Math.Max(1, Width))); }
    float YOf(int g) { return Top0 + (Range - g) / (2f * Range) * (Bottom0 - Top0); }
    int GainAt(int y)
    {
        double t = (y - Top0) / Math.Max(1.0, Bottom0 - Top0);
        return (int)Math.Round(Range - Math.Max(0, Math.Min(1, t)) * 2 * Range);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) { drag = BandAt(e.X); Set(drag, GainAt(e.Y)); }
        base.OnMouseDown(e);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = BandAt(e.X);
        if (h != hover) { hover = h; Invalidate(); }
        if (drag >= 0) Set(drag, GainAt(e.Y));
        base.OnMouseMove(e);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (drag >= 0) { drag = -1; Invalidate(); if (Committed != null) Committed(this, EventArgs.Empty); }
        base.OnMouseUp(e);
    }
    protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        Set(BandAt(e.X), 0);
        if (Committed != null) Committed(this, EventArgs.Empty);
        base.OnMouseDoubleClick(e);
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        int b = hover >= 0 ? hover : BandAt(e.X);
        Set(b, gain[b] + (e.Delta > 0 ? 1 : -1));
        if (Committed != null) Committed(this, EventArgs.Empty);
        base.OnMouseWheel(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Backdrop.Paint(g, this, false);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = K, colW = Width / 5f, y0 = YOf(0), gw = 6 * k;
        using (var pen = new Pen(Theme.A(120, Theme.Line), 1f * k)) { pen.DashStyle = DashStyle.Dash; g.DrawLine(pen, 0, y0, Width, y0); }
        using (var f = new Font("Segoe UI", 8.5f))
        using (var fv = new Font("Segoe UI", 8f, FontStyle.Bold))
        {
            for (int i = 0; i < 5; i++)
            {
                float cx = colW * i + colW / 2f, yh = YOf(gain[i]);
                bool act = drag == i || hover == i;
                Theme.Fill(g, new Rectangle((int)(cx - gw / 2), (int)Top0, (int)gw, (int)(Bottom0 - Top0)), (int)(gw / 2), Theme.Line);
                float ya = Math.Min(y0, yh), hh = Math.Max(gw, Math.Abs(yh - y0));
                Theme.Fill(g, new Rectangle((int)(cx - gw / 2), (int)ya, (int)gw, (int)hh), (int)(gw / 2), Theme.Accent);
                float r = (act ? 9.5f : 8f) * k;
                if (act) using (var b = new SolidBrush(Theme.A(70, Theme.Accent))) g.FillEllipse(b, cx - r * 1.5f, yh - r * 1.5f, r * 3, r * 3);
                using (var b = new SolidBrush(Theme.Text)) g.FillEllipse(b, cx - r, yh - r, r * 2, r * 2);
                using (var pen = new Pen(Theme.Accent, 2f * k)) g.DrawEllipse(pen, cx - r + k, yh - r + k, r * 2 - 2 * k, r * 2 - 2 * k);
                string v = gain[i] > 0 ? "+" + gain[i] : gain[i].ToString();
                TextRenderer.DrawText(g, v, fv, new Rectangle((int)(cx + 14 * k), (int)(yh - 9 * k), (int)(40 * k), (int)(18 * k)), act ? Theme.Text : Theme.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, VoicePresets.EqLabels[i], f, new Rectangle((int)(colW * i), (int)(Height - 22 * k), (int)colW, (int)(20 * k)), Theme.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }
    }
}

// Индикатор уровня микрофона.
class LevelMeter : Control
{
    float value;
    public bool Active;
    public LevelMeter()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        SetStyle(ControlStyles.Selectable, false);
    }
    // peak 0..1 -> шкала в децибелах от -60 до 0
    public void SetPeak(float peak)
    {
        double db = peak > 0.00001f ? 20 * Math.Log10(peak) : -90;
        float t = (float)Math.Max(0, Math.Min(1, (db + 60) / 60));
        value = Math.Max(t, value - 0.06f);   // быстрый подъём, плавный спад
        Invalidate();
    }
    public void Clear() { value = 0; Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Backdrop.Paint(g, this, false);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        Theme.Fill(g, r, Height / 2, Theme.Field);
        int w = (int)((Width - 1) * value);
        if (w > Height / 2) Theme.Fill(g, new Rectangle(0, 0, w, Height - 1), Height / 2, Theme.Accent);
        if (!Active)
            using (var f = new Font("Segoe UI", 8.5f))
                TextRenderer.DrawText(g, "Уровень микрофона", f, r, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}
