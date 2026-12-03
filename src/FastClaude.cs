// Fast Claude - a light, compact window that answers instantly through the Claude Code CLI.
// Commands/files (PowerShell etc.), screen control (FastClaudePC.exe, MCP), pasted images,
// screenshot cropper, /desktop, and Watch mode (screen + Windows Live Captions).
// Build: see build.ps1 (only needs the .NET Framework 4 compiler that ships with Windows).
// Unofficial project, not affiliated with Anthropic.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Fast Claude")]
[assembly: System.Reflection.AssemblyProduct("Fast Claude")]
[assembly: System.Reflection.AssemblyDescription("Quick Claude window for Windows (unofficial)")]
[assembly: System.Reflection.AssemblyVersion("1.0.1")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.1")]

static class Program
{
    [STAThread]
    static void Main()
    {
        bool created;
        Mutex mutex = new Mutex(true, "FastClaude_SingleInstance", out created);
        EventWaitHandle showEvt = new EventWaitHandle(false, EventResetMode.AutoReset, "FastClaude_Show");
        EventWaitHandle settingsEvt = new EventWaitHandle(false, EventResetMode.AutoReset, "FastClaude_Settings");
        string[] argv = Environment.GetCommandLineArgs();
        bool wantSettings = Array.IndexOf(argv, "--settings") > 0;
        bool startup = Array.IndexOf(argv, "--startup") > 0; // from autostart/watchdog: never pops the window
        if (!created) { if (!startup) (wantSettings ? settingsEvt : showEvt).Set(); return; }
        Paths.Init();
        Cfg.Load();
        L.Init(Cfg.Get("lang", "auto"));
        Log.W("iniciado v" + Application.ProductVersion + (startup ? " (startup)" : ""));
        Application.ApplicationExit += delegate { Log.W("encerrado"); };
        Microsoft.Win32.SystemEvents.SessionEnding += delegate (object s, Microsoft.Win32.SessionEndingEventArgs e) { Log.W("sessao terminando: " + e.Reason); };
        if (startup && Cfg.Get("autostart", "1") == "1") Autostart.Set(true); // keeps the watchdog task pointing at this exe
        try { Native.SetProcessDPIAware(); } catch { }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += delegate (object s, ThreadExceptionEventArgs e) { Log.W("ERRO UI: " + e.Exception); };
        AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e) { Log.W("ERRO: " + e.ExceptionObject); };
        bool firstRun = !Cfg.Has("hotkey");
        Application.Run(new QuickForm(showEvt, settingsEvt, wantSettings || firstRun, firstRun));
        GC.KeepAlive(mutex);
    }
}

// ============================================================ paths, config, language
static class Paths
{
    public static string App, Work, Sessions, Transcripts, Config, Home;

    public static void Init()
    {
        Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        // portable mode: a "portable" file next to the exe keeps all data beside it
        string exeDir = Path.GetDirectoryName(Application.ExecutablePath);
        App = File.Exists(Path.Combine(exeDir, "portable"))
            ? exeDir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FastClaude");
        Work = Path.Combine(App, "tmp");
        Sessions = Path.Combine(App, "sessions");
        Transcripts = Path.Combine(App, "transcripts");
        Config = Path.Combine(App, "config.txt");
        try { Directory.CreateDirectory(Work); Directory.CreateDirectory(Sessions); } catch { }
    }

    // the resource next to the exe wins (zip/portable), then the data folder
    public static string Res(string name)
    {
        string a = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), name);
        return File.Exists(a) ? a : Path.Combine(App, name);
    }
}

static class Cfg
{
    static readonly Dictionary<string, string> v = new Dictionary<string, string>();

    public static void Load()
    {
        v.Clear();
        try
        {
            if (!File.Exists(Paths.Config)) return;
            foreach (string line in File.ReadAllLines(Paths.Config, Encoding.UTF8))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0 || line.TrimStart().StartsWith("#")) continue;
                v[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
        }
        catch { }
    }

    public static bool Has(string k) { return v.ContainsKey(k); }
    public static string Get(string k, string def) { string s; return v.TryGetValue(k, out s) ? s : def; }
    public static void Set(string k, string val) { v[k] = val; }

    public static void Save()
    {
        try
        {
            List<string> lines = new List<string>();
            lines.Add("# Fast Claude settings (also editable from the tray icon > Settings)");
            foreach (KeyValuePair<string, string> kv in v) lines.Add(kv.Key + "=" + kv.Value);
            File.WriteAllLines(Paths.Config, lines.ToArray(), new UTF8Encoding(false));
        }
        catch (Exception ex) { Log.W("config: " + ex.Message); }
    }
}

// two languages: Portuguese (Brazil) and English; "auto" follows Windows
static class L
{
    public static bool Pt;
    public static string Code { get { return Pt ? "pt" : "en"; } }

    public static void Init(string lang)
    {
        if (lang == "pt") Pt = true;
        else if (lang == "en") Pt = false;
        else Pt = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt";
    }

    public static string T(string pt, string en) { return Pt ? pt : en; }
}

// ============================================================ global shortcut
class Hotkey
{
    public const uint ALT = 1, CTRL = 2, SHIFT = 4, WIN = 8;
    public uint Mods;
    public Keys Key;
    public bool Copilot; // Copilot key (Win+Shift+F23), caught by a keyboard hook because Windows reserves it

    public static Hotkey Default { get { Hotkey h = new Hotkey(); h.Mods = CTRL | ALT; h.Key = Keys.Space; return h; } }

    public static Hotkey Parse(string s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        Hotkey h = new Hotkey();
        if (s.Trim().Equals("copilot", StringComparison.OrdinalIgnoreCase)) { h.Copilot = true; return h; }
        foreach (string raw in s.Split('+'))
        {
            string p = raw.Trim().ToLowerInvariant();
            if (p.Length == 0) continue;
            if (p == "ctrl" || p == "control") h.Mods |= CTRL;
            else if (p == "alt") h.Mods |= ALT;
            else if (p == "shift") h.Mods |= SHIFT;
            else if (p == "win" || p == "windows") h.Mods |= WIN;
            else
            {
                Keys k;
                if (p.Length == 1 && char.IsDigit(p[0])) p = "D" + p;
                if (!Enum.TryParse<Keys>(p, true, out k)) return null;
                h.Key = k;
            }
        }
        return h.Key == Keys.None ? null : h;
    }

    public static string KeyName(Keys k)
    {
        if (k >= Keys.D0 && k <= Keys.D9) return ((int)(k - Keys.D0)).ToString();
        switch (k)
        {
            case Keys.Oemcomma: return ",";
            case Keys.OemPeriod: return ".";
            case Keys.OemMinus: return "-";
            case Keys.Oemplus: return "=";
            case Keys.Next: return "PageDown";
            case Keys.Prior: return "PageUp";
            case Keys.Return: return "Enter";
        }
        return k.ToString();
    }

    public override string ToString()
    {
        if (Copilot) return "Copilot";
        StringBuilder sb = new StringBuilder();
        if ((Mods & CTRL) != 0) sb.Append("Ctrl+");
        if ((Mods & ALT) != 0) sb.Append("Alt+");
        if ((Mods & SHIFT) != 0) sb.Append("Shift+");
        if ((Mods & WIN) != 0) sb.Append("Win+");
        sb.Append(Key.ToString()); // config form (parseable)
        return sb.ToString();
    }

    public string Display
    {
        get
        {
            if (Copilot) return L.T("tecla Copilot", "Copilot key");
            string s = ToString();
            return s.Substring(0, s.LastIndexOf('+') + 1) + KeyName(Key);
        }
    }
}

// low-level keyboard hook used only for the Copilot key (Windows doesn't let apps register Win+Shift+F23)
static class CopilotHook
{
    delegate IntPtr Proc(int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, Proc fn, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);

    static IntPtr hook = IntPtr.Zero;
    static Proc proc;
    static Action onPress;

    public static bool Install(Action pressed)
    {
        Uninstall();
        onPress = pressed;
        proc = Callback;
        hook = SetWindowsHookEx(13, proc, GetModuleHandle(null), 0);
        return hook != IntPtr.Zero;
    }

    public static void Uninstall()
    {
        if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
    }

    static IntPtr Callback(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0 && Marshal.ReadInt32(l) == 0x86) // VK_F23
        {
            if ((int)w == 0x100 || (int)w == 0x104)
            {
                // a dummy key keeps Windows from opening Start when the Win key is released
                Native.keybd_event(0xE8, 0, 0, UIntPtr.Zero);
                Native.keybd_event(0xE8, 0, 2, UIntPtr.Zero);
                if (onPress != null) onPress();
            }
            return (IntPtr)1;
        }
        return CallNextHookEx(hook, code, w, l);
    }
}

// finds the Claude Code CLI (native installer, PATH, or npm)
static class Cli
{
    public static string Exe;     // file to start
    public static string Prefix;  // arguments before ours (npm: path to cli.js)

    public static bool Find()
    {
        Exe = null; Prefix = "";
        string custom = Cfg.Get("claude_path", "");
        if (custom.Length > 0 && File.Exists(custom)) { Exe = custom; return true; }
        string local = Path.Combine(Paths.Home, ".local\\bin\\claude.exe");
        if (File.Exists(local)) { Exe = local; return true; }
        string path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string d in path.Split(';'))
        {
            try
            {
                string f = Path.Combine(d.Trim().Trim('"'), "claude.exe");
                if (d.Trim().Length > 0 && File.Exists(f)) { Exe = f; return true; }
            }
            catch { }
        }
        string js = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm\\node_modules\\@anthropic-ai\\claude-code\\cli.js");
        if (File.Exists(js))
        {
            foreach (string d in path.Split(';'))
            {
                try
                {
                    string n = Path.Combine(d.Trim().Trim('"'), "node.exe");
                    if (d.Trim().Length > 0 && File.Exists(n)) { Exe = n; Prefix = "\"" + js + "\" "; return true; }
                }
                catch { }
            }
        }
        return false;
    }

    public static string Missing
    {
        get
        {
            return L.T("Não encontrei o Claude Code. Instale com:\n  irm https://claude.ai/install.ps1 | iex\nDepois rode \"claude\" uma vez no terminal para entrar na sua conta.",
                       "Claude Code was not found. Install it with:\n  irm https://claude.ai/install.ps1 | iex\nThen run \"claude\" once in a terminal to sign in.");
        }
    }
}

static class Log
{
    static readonly object gate = new object();
    public static void W(string s)
    {
        try
        {
            lock (gate)
            {
                if (Paths.App == null) return;
                string f = Path.Combine(Paths.App, "log.txt");
                if (File.Exists(f) && new FileInfo(f).Length > 512 * 1024) File.Delete(f);
                File.AppendAllText(f, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s + "\r\n");
            }
        }
        catch { }
    }
}

static class Native
{
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ReleaseCapture();
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
    [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr h, uint aff);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int idx);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int idx, int v);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);
    [StructLayout(LayoutKind.Sequential)] public struct MARGINS { public int l, r, t, b; }

    public static void Round(IntPtr h, int pref)
    {
        try { DwmSetWindowAttribute(h, 33, ref pref, 4); } catch { }
    }

    public static string FgProcName()
    {
        try
        {
            uint pid;
            GetWindowThreadProcessId(GetForegroundWindow(), out pid);
            return Process.GetProcessById((int)pid).ProcessName.ToLowerInvariant();
        }
        catch { return ""; }
    }
}

static class Theme
{
    public static readonly Color Bg = Color.FromArgb(250, 249, 245);
    public static readonly Color Line = Color.FromArgb(229, 226, 216);
    public static readonly Color Ink = Color.FromArgb(31, 30, 29);
    public static readonly Color Soft = Color.FromArgb(96, 94, 88);
    public static readonly Color Muted = Color.FromArgb(135, 133, 125);
    public static readonly Color Accent = Color.FromArgb(217, 119, 87);
    public static readonly Color AccentBg = Color.FromArgb(249, 234, 226);
    public static readonly Color Hover = Color.FromArgb(240, 237, 229);
    public static readonly Color Press = Color.FromArgb(231, 227, 216);
    public static readonly Color Err = Color.FromArgb(181, 64, 52);
    public static float Scale = 1f;

    static string fam, famSemi;
    public static int S(float px) { return (int)Math.Round(px * Scale); }

    static bool Has(string n)
    {
        foreach (FontFamily ff in FontFamily.Families) if (string.Equals(ff.Name, n, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static Font F(float size)
    {
        if (fam == null) fam = Has("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
        return new Font(fam, size);
    }

    public static Font FSemi(float size)
    {
        if (famSemi == null)
            famSemi = Has("Segoe UI Variable Text Semibold") ? "Segoe UI Variable Text Semibold" : (Has("Segoe UI Semibold") ? "Segoe UI Semibold" : "");
        return famSemi.Length > 0 ? new Font(famSemi, size) : new Font(F(size), FontStyle.Bold);
    }

    public static GraphicsPath RoundRect(RectangleF r, float rad)
    {
        GraphicsPath p = new GraphicsPath();
        float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
        if (d <= 0.5f) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

// ============================================================ imagens
static class Img
{
    public static Bitmap Capture(Rectangle b)
    {
        Bitmap bmp = new Bitmap(b.Width, b.Height, PixelFormat.Format24bppRgb);
        using (Graphics g = Graphics.FromImage(bmp)) g.CopyFromScreen(b.Left, b.Top, 0, 0, b.Size, CopyPixelOperation.SourceCopy);
        return bmp;
    }

    // sempre devolve um bitmap novo (o chamador libera os dois)
    public static Bitmap Fit(Image src, int maxW, int maxH)
    {
        double k = Math.Min(1.0, Math.Min((double)maxW / src.Width, (double)maxH / src.Height));
        int w = Math.Max(1, (int)Math.Round(src.Width * k)), h = Math.Max(1, (int)Math.Round(src.Height * k));
        Bitmap b = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (Graphics g = Graphics.FromImage(b))
        {
            g.Clear(Color.White);
            g.InterpolationMode = k < 1 ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (ImageAttributes ia = new ImageAttributes())
            {
                ia.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(src, new Rectangle(0, 0, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
            }
        }
        return b;
    }

    static ImageCodecInfo jpegCodec;
    public static byte[] Jpeg(Image img, long q)
    {
        if (jpegCodec == null)
            foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders()) if (c.MimeType == "image/jpeg") jpegCodec = c;
        using (EncoderParameters ep = new EncoderParameters(1))
        using (MemoryStream ms = new MemoryStream())
        {
            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, q);
            img.Save(ms, jpegCodec, ep);
            return ms.ToArray();
        }
    }

    public static byte[] Png(Image img)
    {
        using (MemoryStream ms = new MemoryStream()) { img.Save(ms, ImageFormat.Png); return ms.ToArray(); }
    }

    public static Bitmap Thumb(Image src, int w, int h)
    {
        Bitmap b = new Bitmap(w, h);
        using (Graphics g = Graphics.FromImage(b))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            double k = Math.Max((double)w / src.Width, (double)h / src.Height);
            float dw = (float)(src.Width * k), dh = (float)(src.Height * k);
            g.DrawImage(src, (w - dw) / 2, (h - dh) / 2, dw, dh);
        }
        return b;
    }

    public static byte[] Signature(Bitmap src)
    {
        using (Bitmap s = new Bitmap(96, 54, PixelFormat.Format24bppRgb))
        {
            using (Graphics g = Graphics.FromImage(s)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(src, 0, 0, 96, 54); }
            byte[] r = new byte[96 * 54];
            for (int y = 0; y < 54; y++)
                for (int x = 0; x < 96; x++)
                {
                    Color c = s.GetPixel(x, y);
                    r[y * 96 + x] = (byte)((c.R * 3 + c.G * 6 + c.B) / 10);
                }
            return r;
        }
    }

    // fracao (0..1) dos blocos da tela que mudaram de verdade: pega troca de slide/texto mesmo numa parte pequena
    public static double Diff(byte[] a, byte[] b)
    {
        int n = 0;
        for (int i = 0; i < a.Length; i++) if (Math.Abs(a[i] - b[i]) > 16) n++;
        return (double)n / a.Length;
    }

    // tela principal na mesma escala das ferramentas do ClaudePC (largura max. 1280)
    public static byte[] ScreenJpeg(int maxW, long q)
    {
        Rectangle b = Screen.PrimaryScreen.Bounds;
        using (Bitmap bmp = Capture(b))
        using (Bitmap sc = Fit(bmp, maxW, 100000))
            return Jpeg(sc, q);
    }

    // tira o "asterisco" branco do logo do Claude e pinta na cor de destaque, fundo transparente
    public static Bitmap MakeSpark(string logoPath, Color tint)
    {
        try
        {
            if (!File.Exists(logoPath)) return null;
            using (Bitmap src = new Bitmap(logoPath))
            {
                int n = src.Width, m = src.Height;
                float[,] al = new float[n, m];
                int minX = n, minY = m, maxX = -1, maxY = -1;
                for (int y = 0; y < m; y++)
                    for (int x = 0; x < n; x++)
                    {
                        Color c = src.GetPixel(x, y);
                        float a = 0;
                        if (c.A > 128) a = Math.Max(0f, Math.Min(1f, (c.G - 150f) / 80f));
                        al[x, y] = a;
                        if (a > 0.1f) { minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y); }
                    }
                if (maxX < 0) return null;
                int cx = (minX + maxX) / 2, cy = (minY + maxY) / 2;
                int half = Math.Max(maxX - minX, maxY - minY) / 2 + 2;
                int side = half * 2 + 1;
                Bitmap o = new Bitmap(side, side, PixelFormat.Format32bppArgb);
                for (int y = 0; y < side; y++)
                    for (int x = 0; x < side; x++)
                    {
                        int sx = cx - half + x, sy = cy - half + y;
                        float a = (sx >= 0 && sy >= 0 && sx < n && sy < m) ? al[sx, sy] : 0;
                        o.SetPixel(x, y, Color.FromArgb((int)(a * 255), tint));
                    }
                return o;
            }
        }
        catch (Exception ex) { Log.W("spark: " + ex.Message); return null; }
    }
}

class Attach
{
    public byte[] Data;
    public string Media;
    public Bitmap Thumb;
}

// ============================================================ janela principal
class QuickForm : Form
{
    const int WM_HOTKEY = 0x0312, HOTKEY_ID = 0xC1A0, WM_ACTING = 0x8007;
    const uint MOD_NOREPEAT = 0x4000;

    static readonly string[] ModelNames = { "Haiku", "Sonnet", "Opus", "Fable" };
    static readonly string[] ModelIds = { "haiku", "sonnet", "opus", "fable" };
    static string[] EffortNames
    {
        get { return L.Pt ? new string[] { "Baixo", "Médio", "Alto", "Muito alto", "Máximo" } : new string[] { "Low", "Medium", "High", "Extra high", "Max" }; }
    }
    static readonly string[] EffortIds = { "low", "medium", "high", "xhigh", "max" };

    const string BuiltinTools = "PowerShell,Read,Write,Edit,Glob,Grep,WebFetch,WebSearch";
    const string PcTools = "mcp__pc__screenshot,mcp__pc__click,mcp__pc__type,mcp__pc__key,mcp__pc__scroll,mcp__pc__drag,mcp__pc__move,mcp__pc__wait";
    const int MaxImages = 6;

    readonly string appDir, workDir, sessDir, transDir, notesDir, mcpPath, pcExe, logoPath, home;
    readonly EventWaitHandle showEvt, settingsEvt;
    Hotkey hotkey;
    bool hotkeyOk, settingsOpen;
    string HotkeyName { get { return hotkey != null ? hotkey.Display : "?"; } }

    // controles
    Spinner spin;
    TextBox txtIn;
    Picker chipModel, chipEffort;
    Chip chipTela, chipMenu, chipShot, chipWatch, chipStop, chipCopy, chipNew;
    ContextMenuStrip recentMenu;
    AttachStrip strip;
    CmdList cmdList;
    Panel divider, outWrap, footer;
    RichTextBox txtOut;
    Label lblStatus;
    PillForm pill, recPill;
    NotifyIcon tray;
    System.Windows.Forms.Timer anim, watchTimer;

    int W, H0, FOOT, MAXH;
    int targetH, baseTop, baseLeft, slide;
    double opacityTarget = 1;
    bool hideWhenFaded, allowShow, noActivate, expanded, busy, acting, loading, cropping;
    public static bool MenuOpen;
    IntPtr prevFg = IntPtr.Zero;

    // conversa
    Process proc;
    int runId = 0;
    string sessionId = null;
    List<Turn> turns = new List<Turn>();
    Turn cur;
    bool hasTextInRun, lastWasTool;
    Stopwatch watch = new Stopwatch();
    readonly List<Attach> pending = new List<Attach>();
    readonly Watcher watcher = new Watcher();
    string lastWatchState = null;

    class Turn { public string q = ""; public string a = ""; }

    public QuickForm(EventWaitHandle evt, EventWaitHandle setEvt, bool openSettings, bool welcome)
    {
        showEvt = evt;
        settingsEvt = setEvt;
        home = Paths.Home;
        appDir = Paths.App;
        workDir = Paths.Work;
        sessDir = Paths.Sessions;
        transDir = Paths.Transcripts;
        string notes = Cfg.Get("notes_dir", "");
        notesDir = notes.Length > 0 ? Environment.ExpandEnvironmentVariables(notes)
                 : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), L.T("Fast Claude\\Notas", "Fast Claude\\Notes"));
        mcpPath = Path.Combine(workDir, "mcp.json");
        pcExe = Paths.Res("FastClaudePC.exe");
        logoPath = Paths.Res("logo.png");
        Cli.Find();

        using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Theme.Scale = g.DpiX / 96f;
        Spinner.Spark = Img.MakeSpark(logoPath, Theme.Accent);

        BuildUi();
        LoadConfig();
        pill = new PillForm();
        recPill = new PillForm();

        Thread t = new Thread(delegate ()
        {
            while (true)
            {
                showEvt.WaitOne();
                try { BeginInvoke((MethodInvoker)delegate { Summon(true); }); } catch { }
            }
        });
        t.IsBackground = true;
        t.Start();
        Thread t2 = new Thread(delegate ()
        {
            while (true)
            {
                settingsEvt.WaitOne();
                try { BeginInvoke((MethodInvoker)delegate { OpenSettings(false); }); } catch { }
            }
        });
        t2.IsBackground = true;
        t2.Start();

        // Windows may silently drop a keyboard hook (after sleep or a slow moment): renew it regularly
        System.Windows.Forms.Timer renew = new System.Windows.Forms.Timer();
        renew.Interval = 5 * 60 * 1000;
        renew.Tick += delegate { if (hotkey != null && hotkey.Copilot && !settingsOpen) ApplyHotkey(); };
        renew.Start();
        Microsoft.Win32.SystemEvents.PowerModeChanged += delegate (object s, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            if (e.Mode != Microsoft.Win32.PowerModes.Resume) return;
            Log.W("voltou da suspensao");
            try { BeginInvoke((MethodInvoker)delegate { if (!settingsOpen) ApplyHotkey(); }); } catch { }
        };

        if (openSettings)
        {
            System.Windows.Forms.Timer st = new System.Windows.Forms.Timer();
            st.Interval = 400;
            st.Tick += delegate { st.Stop(); st.Dispose(); OpenSettings(welcome); };
            st.Start();
        }
    }

    // ------------------------------------------------------------ shortcut and settings
    void ApplyHotkey()
    {
        if (!IsHandleCreated) return;
        Native.UnregisterHotKey(Handle, HOTKEY_ID);
        CopilotHook.Uninstall();
        hotkey = Hotkey.Parse(Cfg.Get("hotkey", "")) ?? Hotkey.Default;
        if (hotkey.Copilot)
            hotkeyOk = CopilotHook.Install(delegate { try { BeginInvoke((MethodInvoker)OnHotkey); } catch { } });
        else
            hotkeyOk = Native.RegisterHotKey(Handle, HOTKEY_ID, hotkey.Mods | MOD_NOREPEAT, (uint)hotkey.Key);
        Log.W("atalho " + hotkey + " ok=" + hotkeyOk);
        if (tray != null)
        {
            string tip = "Fast Claude (" + HotkeyName + ")";
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            if (!hotkeyOk)
                tray.ShowBalloonTip(6000, "Fast Claude",
                    L.T("O atalho " + HotkeyName + " já está em uso por outro programa. Escolha outro em Configurações (ícone na bandeja).",
                        "The shortcut " + HotkeyName + " is already used by another program. Pick another one in Settings (tray icon)."), ToolTipIcon.Warning);
        }
    }

    void OnHotkey()
    {
        Log.W("atalho pressionado");
        if (cropping || settingsOpen) return;
        if (acting) { Stop(); Summon(false); }
        else if (Visible && !hideWhenFaded && Native.GetForegroundWindow() == Handle) FadeOut();
        else Summon(true);
    }

    void OpenSettings(bool welcome)
    {
        if (settingsOpen) return;
        settingsOpen = true;
        HideNow();
        // free the current shortcut so it can be pressed (and captured) in the dialog
        Native.UnregisterHotKey(Handle, HOTKEY_ID);
        CopilotHook.Uninstall();
        string oldLang = Cfg.Get("lang", "auto");
        bool saved = false;
        using (SettingsForm f = new SettingsForm(welcome))
        {
            saved = f.ShowDialog() == DialogResult.OK;
        }
        settingsOpen = false;
        if (welcome && !Cfg.Has("hotkey")) { Cfg.Set("hotkey", Hotkey.Default.ToString()); Cfg.Save(); }
        ApplyHotkey();
        if (saved && Cfg.Get("lang", "auto") != oldLang)
        {
            tray.ShowBalloonTip(4000, "Fast Claude", L.T("O idioma muda quando o Fast Claude reiniciar.", "The language changes when Fast Claude restarts."), ToolTipIcon.Info);
        }
        else if (saved || welcome)
        {
            tray.ShowBalloonTip(5000, "Fast Claude",
                L.T("Pronto! Aperte " + HotkeyName + " em qualquer lugar para perguntar.", "Ready! Press " + HotkeyName + " anywhere to ask."), ToolTipIcon.Info);
        }
    }

    int S(float px) { return Theme.S(px); }
    int StripH { get { return pending.Count > 0 ? S(54) : 0; } }
    int CmdH { get { return cmdList.Items.Count > 0 ? cmdList.Items.Count * S(30) + S(8) : 0; } }
    int TopH { get { return H0 + StripH + CmdH; } }

    // ------------------------------------------------------------ UI
    void BuildUi()
    {
        Text = "Fast Claude";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        BackColor = Theme.Bg;
        ForeColor = Theme.Ink;
        Font = Theme.F(10f);
        DoubleBuffered = true;
        Icon = MakeIcon();
        AllowDrop = true;
        DragEnter += OnDragEnter;
        DragDrop += OnDragDrop;

        W = S(680); H0 = S(56); FOOT = S(38); MAXH = S(540);
        ClientSize = new Size(W, H0);
        Location = new Point(-32000, -32000); // fora da tela ate a primeira vez que for chamada
        targetH = H0;

        spin = new Spinner();
        spin.BackColor = Theme.Bg;
        spin.Size = new Size(S(22), S(22));

        txtIn = new TextBox();
        txtIn.BorderStyle = BorderStyle.None;
        txtIn.BackColor = Theme.Bg;
        txtIn.ForeColor = Theme.Ink;
        txtIn.Font = Theme.F(12.5f);
        txtIn.AllowDrop = true;
        txtIn.DragEnter += OnDragEnter;
        txtIn.DragDrop += OnDragDrop;
        txtIn.KeyDown += InputKeyDown;
        txtIn.TextChanged += delegate { UpdateCmdList(); };
        txtIn.PreviewKeyDown += delegate (object s, PreviewKeyDownEventArgs e) { if (e.KeyCode == Keys.Tab && cmdList.Items.Count > 0) e.IsInputKey = true; };
        txtIn.HandleCreated += delegate { Native.SendMessage(txtIn.Handle, 0x1501, (IntPtr)1, L.T("Pergunte ou peça algo…", "Ask or request anything…")); };

        chipModel = new Picker(ModelNames);
        chipModel.Tip = L.T("Modelo", "Model");
        chipEffort = new Picker(EffortNames);
        chipEffort.Format = delegate (string s) { return L.T("Esforço ", "Effort ") + s.ToLower(); };
        chipEffort.Tip = L.T("Esforço de raciocínio", "Reasoning effort");
        chipShot = new Chip("");
        chipShot.Glyph = DrawCropGlyph;
        chipShot.Tip = L.T("Recortar um pedaço da tela", "Crop part of the screen");
        chipShot.Click += delegate { StartCrop(); };
        chipWatch = new Chip("");
        chipWatch.Glyph = DrawEyeGlyph;
        chipWatch.Tip = L.T("Acompanhar a tela em tempo real", "Watch the screen in real time");
        chipWatch.Click += delegate { ToggleWatch(); txtIn.Focus(); };
        chipTela = new Chip(L.T("Tela", "Screen"));
        chipTela.Tip = L.T("Mandar a tela junto com a pergunta", "Send the screen with the question");
        chipTela.Click += delegate { chipTela.Active = !chipTela.Active; SaveConfig(); };
        chipMenu = new Chip(L.T("Recentes", "Recent"));
        chipMenu.Caret = true;
        chipMenu.Tip = L.T("Conversas salvas", "Saved conversations");
        chipMenu.Click += delegate { ShowRecent(); };

        chipModel.SelectedIndexChanged += delegate { SaveConfig(); };
        chipEffort.SelectedIndexChanged += delegate { SaveConfig(); };

        strip = new AttachStrip();
        strip.Items = pending;
        strip.BackColor = Theme.Bg;
        strip.OnRemove = delegate (int i)
        {
            if (i < 0 || i >= pending.Count) return;
            if (pending[i].Thumb != null) pending[i].Thumb.Dispose();
            pending.RemoveAt(i);
            RefreshStrip();
            txtIn.Focus();
        };

        cmdList = new CmdList();
        cmdList.BackColor = Theme.Bg;
        cmdList.OnPick = PickCmd;

        divider = new Panel();
        divider.BackColor = Theme.Line;

        txtOut = new RichTextBox();
        txtOut.Dock = DockStyle.Fill;
        txtOut.ReadOnly = true;
        txtOut.BorderStyle = BorderStyle.None;
        txtOut.BackColor = Theme.Bg;
        txtOut.ForeColor = Theme.Ink;
        txtOut.Font = Theme.F(10.5f);
        txtOut.ScrollBars = RichTextBoxScrollBars.Vertical;
        txtOut.DetectUrls = true;
        txtOut.Cursor = Cursors.IBeam;
        txtOut.LinkClicked += delegate (object s, LinkClickedEventArgs e) { try { Process.Start(e.LinkText); } catch { } };

        outWrap = new Panel();
        outWrap.BackColor = Theme.Bg;
        outWrap.Padding = new Padding(S(22), S(14), S(14), S(6));
        outWrap.Controls.Add(txtOut);

        footer = new Panel();
        footer.BackColor = Theme.Bg;
        lblStatus = new Label();
        lblStatus.AutoEllipsis = true;
        lblStatus.ForeColor = Theme.Muted;
        lblStatus.Font = Theme.F(9f);
        lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        lblStatus.BackColor = Theme.Bg;
        chipStop = new Chip(L.T("Parar", "Stop"));
        chipStop.Fg = Theme.Accent;
        chipStop.Visible = false;
        chipStop.Click += delegate { Stop(); };
        chipCopy = new Chip(L.T("Copiar", "Copy"));
        chipCopy.Click += delegate { CopyLast(); };
        chipNew = new Chip(L.T("Nova", "New"));
        chipNew.Tip = L.T("Nova conversa (Ctrl+N)", "New conversation (Ctrl+N)");
        chipNew.Click += delegate { NewConversation(); txtIn.Focus(); };
        footer.Controls.Add(lblStatus);
        footer.Controls.Add(chipStop);
        footer.Controls.Add(chipCopy);
        footer.Controls.Add(chipNew);
        footer.Paint += delegate (object s, PaintEventArgs e)
        {
            using (Pen p = new Pen(Theme.Line)) e.Graphics.DrawLine(p, 0, 0, footer.Width, 0);
        };

        foreach (Chip c in new Chip[] { chipModel, chipEffort, chipShot, chipWatch, chipTela, chipMenu, chipStop, chipCopy, chipNew })
        {
            c.Height = S(28);
            c.FitWidth();
        }

        Controls.Add(spin);
        Controls.Add(txtIn);
        Controls.Add(chipModel);
        Controls.Add(chipEffort);
        Controls.Add(chipShot);
        Controls.Add(chipWatch);
        Controls.Add(chipTela);
        Controls.Add(chipMenu);
        Controls.Add(strip);
        Controls.Add(cmdList);
        Controls.Add(divider);
        Controls.Add(outWrap);
        Controls.Add(footer);

        anim = new System.Windows.Forms.Timer();
        anim.Interval = 15;
        anim.Tick += AnimTick;

        watchTimer = new System.Windows.Forms.Timer();
        watchTimer.Interval = 1200;
        watchTimer.Tick += delegate { UpdateWatchPill(); };

        recentMenu = Picker.MakeMenu();

        tray = new NotifyIcon();
        tray.Icon = Icon;
        tray.Text = "Fast Claude";
        tray.Visible = true;
        ContextMenu menu = new ContextMenu();
        menu.MenuItems.Add(L.T("Abrir", "Open"), delegate { Summon(true); });
        menu.MenuItems.Add(L.T("Configurações…", "Settings…"), delegate { OpenSettings(false); });
        menu.MenuItems.Add("-");
        menu.MenuItems.Add(L.T("Pasta das conversas", "Conversations folder"), delegate { try { Process.Start(sessDir); } catch { } });
        menu.MenuItems.Add(L.T("Pasta dos registros de acompanhamento", "Watch logs folder"), delegate { try { Directory.CreateDirectory(transDir); Process.Start(transDir); } catch { } });
        menu.MenuItems.Add(L.T("Pasta das notas", "Notes folder"), delegate { try { Directory.CreateDirectory(notesDir); Process.Start(notesDir); } catch { } });
        menu.MenuItems.Add("-");
        menu.MenuItems.Add(L.T("Sair", "Quit"), delegate
        {
            if (Autostart.IsOn())
            {
                DialogResult r = MessageBox.Show(
                    L.T("O Fast Claude volta sozinho em até 10 minutos (ele se reabre se fechar). Para desligar de vez, desmarque \"Iniciar com o Windows\" em Configurações.\n\nFechar mesmo assim?",
                        "Fast Claude comes back by itself within 10 minutes (it reopens if closed). To turn it off for good, uncheck \"Start with Windows\" in Settings.\n\nQuit anyway?"),
                    "Fast Claude", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes) return;
            }
            Log.W("sair pelo menu");
            tray.Visible = false; watcher.Stop(); KillProc(); Application.Exit();
        });
        tray.ContextMenu = menu;
        tray.DoubleClick += delegate { Summon(true); };

        Resize += delegate { DoLayout(); };
        MouseDown += DragWindow;
        DoLayout();
    }

    static void DrawCropGlyph(Graphics g, RectangleF r, Color c)
    {
        using (Pen p = new Pen(c, Math.Max(1.4f, Theme.Scale * 1.5f)))
        {
            p.StartCap = p.EndCap = LineCap.Round;
            p.LineJoin = LineJoin.Round;
            float x = r.X, y = r.Y, w = r.Width, h = r.Height;
            g.DrawLines(p, new PointF[] { new PointF(x + w * 0.27f, y), new PointF(x + w * 0.27f, y + h * 0.73f), new PointF(x + w, y + h * 0.73f) });
            g.DrawLines(p, new PointF[] { new PointF(x, y + h * 0.27f), new PointF(x + w * 0.73f, y + h * 0.27f), new PointF(x + w * 0.73f, y + h) });
        }
    }

    static void DrawEyeGlyph(Graphics g, RectangleF r, Color c)
    {
        using (Pen p = new Pen(c, Math.Max(1.4f, Theme.Scale * 1.5f)))
        using (GraphicsPath gp = new GraphicsPath())
        {
            p.LineJoin = LineJoin.Round;
            float cy = r.Y + r.Height / 2, x0 = r.X, x1 = r.Right;
            gp.AddBezier(x0, cy, r.X + r.Width * 0.3f, r.Y + r.Height * 0.08f, r.X + r.Width * 0.7f, r.Y + r.Height * 0.08f, x1, cy);
            gp.AddBezier(x1, cy, r.X + r.Width * 0.7f, r.Bottom - r.Height * 0.08f, r.X + r.Width * 0.3f, r.Bottom - r.Height * 0.08f, x0, cy);
            g.DrawPath(p, gp);
            float rr = r.Width * 0.16f;
            g.DrawEllipse(p, r.X + r.Width / 2 - rr, cy - rr, rr * 2, rr * 2);
        }
    }

    void DoLayout()
    {
        int w = ClientSize.Width, h = ClientSize.Height;
        spin.Location = new Point(S(19), (H0 - spin.Height) / 2);

        int x = w - S(12);
        foreach (Control c in new Control[] { chipMenu, chipTela, chipWatch, chipShot, chipEffort, chipModel })
        {
            x -= c.Width;
            c.Location = new Point(x, (H0 - c.Height) / 2);
            x -= S(2);
        }
        int left = S(52);
        txtIn.SetBounds(left, (H0 - txtIn.Height) / 2 + S(1), Math.Max(S(60), x - S(10) - left), txtIn.Height);

        int sh = StripH;
        strip.Visible = sh > 0;
        strip.SetBounds(0, H0 - S(4), w, sh);
        int ch = CmdH;
        cmdList.Visible = ch > 0;
        cmdList.SetBounds(0, H0 - S(4) + sh, w, ch);

        int top = TopH;
        bool body = h > top + S(6);
        divider.Visible = outWrap.Visible = footer.Visible = body;
        divider.SetBounds(S(16), top, w - S(32), 1);
        footer.SetBounds(0, h - FOOT, w, FOOT);
        outWrap.SetBounds(0, top + 1, w, Math.Max(0, h - FOOT - top - 1));

        int fx = w - S(12);
        foreach (Chip c in new Chip[] { chipNew, chipCopy, chipStop })
        {
            if (!c.Visible) continue;
            fx -= c.Width;
            c.Location = new Point(fx, (FOOT - c.Height) / 2);
            fx -= S(2);
        }
        lblStatus.SetBounds(S(22), 0, Math.Max(10, fx - S(28)), FOOT);
    }

    Icon MakeIcon()
    {
        Bitmap bmp = new Bitmap(32, 32);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            bool ok = false;
            try
            {
                if (File.Exists(logoPath)) using (Bitmap src = new Bitmap(logoPath)) { g.DrawImage(src, 0, 0, 32, 32); ok = true; }
            }
            catch { }
            if (!ok)
            {
                using (SolidBrush b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, 0, 0, 32, 32);
                Spinner.DrawMark(g, 16, 16, 10.5f, 0, Color.White, 2.6f);
            }
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    void DragWindow(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        Native.ReleaseCapture();
        Native.SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
        baseTop = Top;
        baseLeft = Left;
    }

    // ------------------------------------------------------------ janela nativa
    protected override bool ShowWithoutActivation { get { return noActivate; } }

    protected override CreateParams CreateParams
    {
        get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; } // toolwindow
    }

    protected override void SetVisibleCore(bool value)
    {
        if (!allowShow) { value = false; if (!IsHandleCreated) CreateHandle(); }
        base.SetVisibleCore(value);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyHotkey();
        // a moldura do DWM so e aplicada depois que a janela aparece (FadeDone): aplicada numa janela
        // escondida, o Windows 11 deixava um retangulo branco "fantasma" no canto da tela
        ApplyAffinity();
    }

    void ApplyChrome()
    {
        try
        {
            Native.Round(Handle, 2);
            int policy = 2; Native.DwmSetWindowAttribute(Handle, 2, ref policy, 4);
            Native.MARGINS m = new Native.MARGINS(); m.l = m.r = m.t = m.b = 1;
            Native.DwmExtendFrameIntoClientArea(Handle, ref m);
            int border = Theme.Line.R | (Theme.Line.G << 8) | (Theme.Line.B << 16);
            Native.DwmSetWindowAttribute(Handle, 34, ref border, 4);
        }
        catch { }
        ApplyAffinity();
    }

    // a janelinha fica fora das capturas enquanto o Claude trabalha ou acompanha a tela
    void ApplyAffinity()
    {
        try { Native.SetWindowDisplayAffinity(Handle, (busy || watcher.On) ? 0x11u : 0u); } catch { }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; FadeOut(); return; }
        Log.W("fechando: " + e.CloseReason);
        Native.UnregisterHotKey(Handle, HOTKEY_ID);
        CopilotHook.Uninstall();
        if (tray != null) tray.Visible = false;
        watcher.Stop();
        KillProc();
        base.OnFormClosing(e);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        Log.W("Deactivate busy=" + busy + " acting=" + acting + " menu=" + MenuOpen);
        if (!busy && !acting && !MenuOpen && !cropping && Visible && !hideWhenFaded) FadeOut();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID)
        {
            OnHotkey();
            return;
        }
        if (m.Msg == WM_ACTING)
        {
            EnterActing();
            m.Result = (IntPtr)1;
            return;
        }
        base.WndProc(ref m);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { FadeOut(); return true; }
        if (keyData == (Keys.Control | Keys.N)) { NewConversation(); txtIn.Focus(); return true; }
        if ((keyData == (Keys.Control | Keys.V) || keyData == (Keys.Shift | Keys.Insert)) && txtIn.Focused && TryPasteImage()) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ------------------------------------------------------------ mostrar / esconder / animar
    // fresh = true: tecla apertada -> conversa nova (a anterior fica salva)
    void Summon(bool fresh)
    {
        if (cropping || settingsOpen) return;
        IntPtr fg = Native.GetForegroundWindow();
        if (fg != Handle && (pill == null || fg != pill.Handle)) prevFg = fg;

        bool wasHidden = !Visible || hideWhenFaded;
        Log.W("Summon fresh=" + fresh + " hidden=" + wasHidden + " busy=" + busy);
        if (fresh && wasHidden && !busy) NewConversation();

        if (wasHidden)
        {
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            baseTop = wa.Top + (int)(wa.Height * 0.2);
            Left = baseLeft = wa.Left + (wa.Width - Width) / 2;
            slide = S(10);
            Top = baseTop + slide;
            FadeIn(true);
        }
        Activate();
        bool ok = Native.SetForegroundWindow(Handle);
        txtIn.Focus();
        txtIn.SelectionStart = txtIn.TextLength;
        Log.W("Summon done setFg=" + ok + " fgIsMe=" + (Native.GetForegroundWindow() == Handle));
    }

    void FadeIn(bool activate)
    {
        hideWhenFaded = false;
        Region = RoundRegion();
        if (!Visible) Opacity = 0.04; // 0 absoluto faz o Windows tirar o foco da janela
        allowShow = true;
        noActivate = !activate;
        if (!Visible) Show();
        noActivate = false;
        opacityTarget = 1;
        StartAnim();
    }

    void FadeOut()
    {
        if (!Visible || hideWhenFaded) return;
        Region = RoundRegion();
        opacityTarget = 0;
        hideWhenFaded = true;
        StartAnim();
    }

    void HideNow()
    {
        anim.Stop();
        hideWhenFaded = false;
        Hide();
        Location = new Point(-32000, -32000);
    }

    Region RoundRegion()
    {
        using (GraphicsPath p = Theme.RoundRect(new RectangleF(0, 0, Width, Math.Max(Height, targetH)), S(8)))
            return new Region(p);
    }

    void StartAnim() { if (!anim.Enabled) anim.Start(); }

    void AnimTick(object sender, EventArgs e)
    {
        bool active = false;

        if (Math.Abs(Opacity - opacityTarget) > 0.001)
        {
            double step = opacityTarget > Opacity ? 0.16 : 0.2;
            double o = Opacity + (opacityTarget > Opacity ? step : -step);
            if ((opacityTarget > Opacity && o >= opacityTarget) || (opacityTarget < Opacity && o <= opacityTarget)) o = opacityTarget;
            Opacity = o;
            active = true;
            if (Math.Abs(o - opacityTarget) < 0.001) FadeDone();
        }

        if (slide != 0)
        {
            slide = (int)(slide * 0.55);
            Top = baseTop + slide;
            active = true;
        }

        if (Height != targetH)
        {
            int d = targetH - Height;
            int st = (int)Math.Round(d * 0.32);
            if (st == 0) st = Math.Sign(d);
            Height += st;
            active = true;
        }

        if (!active) anim.Stop();
    }

    void FadeDone()
    {
        if (opacityTarget <= 0 && hideWhenFaded)
        {
            hideWhenFaded = false;
            Hide();
            Location = new Point(-32000, -32000);
        }
        else if (opacityTarget >= 1)
        {
            Region = null;
            AllowTransparency = false; // volta cantos arredondados e sombra do Windows
            ApplyChrome();
        }
    }

    void UpdateTargetHeight()
    {
        if (!expanded) targetH = TopH;
        else
        {
            int content = S(22);
            if (txtOut.TextLength > 0)
            {
                Point a = txtOut.GetPositionFromCharIndex(0);
                Point b = txtOut.GetPositionFromCharIndex(txtOut.TextLength - 1);
                content = b.Y - a.Y + txtOut.Font.Height + S(6);
            }
            targetH = Math.Min(MAXH, TopH + 1 + outWrap.Padding.Vertical + content + FOOT);
        }
        StartAnim();
    }

    // ------------------------------------------------------------ modo "usando o computador"
    void EnterActing()
    {
        if (acting) return;
        acting = true;
        pill.ShowMsg(L.T("Usando o computador · ", "Using the computer · ") + HotkeyName + L.T(" para parar", " to stop"));
        HideNow();
        if (prevFg != IntPtr.Zero && Native.IsWindow(prevFg)) Native.SetForegroundWindow(prevFg);
    }

    void ExitActing()
    {
        if (!acting) return;
        acting = false;
        pill.HidePill();
        slide = S(6);
        Left = baseLeft;
        Top = baseTop + slide;
        FadeIn(false); // mostra a resposta sem roubar o foco
        UpdateTargetHeight();
    }

    // ------------------------------------------------------------ imagens: colar, arrastar, recortar
    bool TryPasteImage()
    {
        try
        {
            if (Clipboard.ContainsImage())
            {
                using (Image img = Clipboard.GetImage()) if (img != null) { AddImage(img); return true; }
            }
            if (Clipboard.ContainsFileDropList())
            {
                int n = 0;
                foreach (string f in Clipboard.GetFileDropList()) if (AddImageFile(f)) n++;
                if (n > 0) return true;
            }
        }
        catch (Exception ex) { Log.W("colar: " + ex.Message); }
        return false;
    }

    static bool IsImageFile(string f)
    {
        string e = Path.GetExtension(f).ToLowerInvariant();
        return e == ".png" || e == ".jpg" || e == ".jpeg" || e == ".bmp" || e == ".gif" || e == ".webp" || e == ".tif" || e == ".tiff";
    }

    bool AddImageFile(string f)
    {
        if (!IsImageFile(f) || !File.Exists(f)) return false;
        try { using (Image img = Image.FromFile(f)) AddImage(img); return true; }
        catch { return false; }
    }

    void OnDragEnter(object sender, DragEventArgs e)
    {
        e.Effect = (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Bitmap)) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    void OnDragDrop(object sender, DragEventArgs e)
    {
        try
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
                foreach (string f in (string[])e.Data.GetData(DataFormats.FileDrop)) AddImageFile(f);
            else if (e.Data.GetDataPresent(DataFormats.Bitmap))
                using (Image img = (Image)e.Data.GetData(DataFormats.Bitmap)) AddImage(img);
        }
        catch (Exception ex) { Log.W("arrastar: " + ex.Message); }
        txtIn.Focus();
    }

    void AddImage(Image img)
    {
        if (pending.Count >= MaxImages) { Note(L.T("No máximo " + MaxImages + " imagens por pergunta.", "At most " + MaxImages + " images per question.")); return; }
        using (Bitmap sc = Img.Fit(img, 1568, 1568))
        {
            Attach a = new Attach();
            a.Data = Img.Png(sc);
            a.Media = "image/png";
            if (a.Data.Length > 1200000) { a.Data = Img.Jpeg(sc, 88); a.Media = "image/jpeg"; }
            a.Thumb = Img.Thumb(sc, S(64), S(42));
            pending.Add(a);
        }
        RefreshStrip();
    }

    void RefreshStrip()
    {
        strip.Invalidate();
        DoLayout();
        UpdateTargetHeight();
    }

    void StartCrop()
    {
        if (cropping) return;
        cropping = true;
        HideNow();
        System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
        t.Interval = 160; // deixa a janelinha sumir da tela antes da captura
        t.Tick += delegate
        {
            t.Stop(); t.Dispose();
            Bitmap result = null;
            try
            {
                Rectangle b = Screen.FromPoint(Cursor.Position).Bounds;
                using (Bitmap shot = Img.Capture(b))
                using (CropForm f = new CropForm(shot, b))
                {
                    f.ShowDialog();
                    result = f.Result;
                }
            }
            catch (Exception ex) { Log.W("recorte: " + ex.Message); }
            cropping = false;
            if (result != null) { AddImage(result); result.Dispose(); }
            Summon(false);
        };
        t.Start();
    }

    // ------------------------------------------------------------ comandos com / (sugestoes sem tirar o foco do campo)
    // { command (in the current language), description, internal id }
    static string[][] Cmds
    {
        get
        {
            return new string[][] {
                new string[] { "/desktop", L.T("levar a conversa para o Claude Desktop", "move the conversation to Claude Desktop"), "desktop" },
                new string[] { L.T("/acompanhar", "/watch"), L.T("ligar ou desligar o acompanhamento da tela", "turn screen watching on or off"), "watch" },
                new string[] { L.T("/notas", "/notes"), L.T("gerar notas do que foi acompanhado", "write notes from what was watched"), "notes" },
                new string[] { L.T("/nova", "/new"), L.T("conversa nova", "new conversation"), "new" },
                new string[] { L.T("/config", "/settings"), L.T("atalho, idioma e inicialização", "shortcut, language and startup"), "settings" },
                new string[] { L.T("/ajuda", "/help"), L.T("atalhos e comandos", "shortcuts and commands"), "help" } };
        }
    }

    // accepts the command in either language
    static string CmdId(string word)
    {
        switch (word)
        {
            case "/desktop": return "desktop";
            case "/acompanhar": case "/watch": return "watch";
            case "/notas": case "/notes": return "notes";
            case "/nova": case "/new": return "new";
            case "/config": case "/settings": case "/configuracoes": case "/configurações": return "settings";
            case "/ajuda": case "/help": case "/": return "help";
        }
        return null;
    }

    void UpdateCmdList()
    {
        string t = txtIn.Text;
        List<string[]> f = new List<string[]>();
        if (t.StartsWith("/") && t.IndexOf(' ') < 0)
            foreach (string[] c in Cmds) if (c[0].StartsWith(t.ToLowerInvariant())) f.Add(c);
        bool was = cmdList.Items.Count > 0;
        cmdList.Items = f;
        cmdList.Sel = 0;
        cmdList.Invalidate();
        if (was || f.Count > 0) { DoLayout(); UpdateTargetHeight(); }
    }

    void PickCmd(int i)
    {
        if (i < 0 || i >= cmdList.Items.Count) return;
        txtIn.Text = cmdList.Items[i][0];
        Ask();
    }

    void ShowHelp()
    {
        if (L.Pt)
            Note("Comandos\n" +
                 "/desktop  leva esta conversa para o Claude Desktop\n" +
                 "/acompanhar  liga ou desliga o acompanhamento da tela (ícone do olho)\n" +
                 "/notas  gera notas do que foi acompanhado e salva em " + notesDir + "\n" +
                 "/nova  conversa nova (Ctrl+N)\n" +
                 "/config  muda o atalho (" + HotkeyName + "), idioma e inicialização\n\n" +
                 "Ctrl+V ou arrastar cola imagens · ícone de recorte tira print · Tela manda a tela junto · Esc esconde");
        else
            Note("Commands\n" +
                 "/desktop  moves this conversation to Claude Desktop\n" +
                 "/watch  turns screen watching on or off (eye icon)\n" +
                 "/notes  writes notes from what was watched and saves them to " + notesDir + "\n" +
                 "/new  new conversation (Ctrl+N)\n" +
                 "/settings  change the shortcut (" + HotkeyName + "), language and startup\n\n" +
                 "Ctrl+V or drag to paste images · crop icon takes a screenshot · Screen sends your screen · Esc hides");
    }

    // mensagem local (nao vai para o Claude)
    void Note(string msg)
    {
        if (!expanded) { expanded = true; txtOut.Clear(); }
        AppendColored((txtOut.TextLength > 0 ? "\n\n" : "") + msg, Theme.Muted, false);
        UpdateTargetHeight();
    }

    // ------------------------------------------------------------ /desktop
    void ToDesktop(string extra)
    {
        StringBuilder sb = new StringBuilder();
        if (turns.Count > 0)
        {
            sb.Append(L.T("Continuando uma conversa que comecei no Fast Claude:\n\n", "Continuing a conversation I started in Fast Claude:\n\n"));
            foreach (Turn t in turns)
            {
                sb.Append(L.T("Eu: ", "Me: ")).Append(t.q.Trim()).Append("\n\n");
                if (t.a.Trim().Length > 0) sb.Append("Claude: ").Append(t.a.Trim()).Append("\n\n");
            }
        }
        if (extra.Length > 0) sb.Append(extra);
        string text = sb.ToString().Trim();
        if (text.Length == 0) { Note(L.T("Nada para levar ainda: converse primeiro ou escreva /desktop seguido do texto.", "Nothing to move yet: chat first or type /desktop followed by your text.")); return; }
        try { Clipboard.SetText(text); } catch { }

        bool running = false;
        foreach (Process p in Process.GetProcessesByName("claude"))
        {
            try { if (p.MainWindowHandle != IntPtr.Zero) running = true; } catch { }
        }
        if (busy) Stop();
        HideNow();
        try { Process.Start("claude://claude.ai/new?surface=chat&source=desktop_action"); }
        catch (Exception ex)
        {
            Log.W("desktop: " + ex.Message);
            tray.ShowBalloonTip(4000, "Fast Claude", L.T("Não consegui abrir o Claude Desktop. A conversa está copiada: cole com Ctrl+V.", "Couldn't open Claude Desktop. The conversation is on the clipboard: paste it with Ctrl+V."), ToolTipIcon.Info);
            return;
        }
        Thread th = new Thread(delegate ()
        {
            bool pasted = false;
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 20000)
            {
                Thread.Sleep(150);
                if (Native.FgProcName() != "claude") continue;
                Thread.Sleep(running ? 1100 : 4000); // tempo da conversa nova carregar
                if (Native.FgProcName() == "claude")
                {
                    Native.keybd_event(0x11, 0, 0, UIntPtr.Zero);
                    Native.keybd_event(0x56, 0, 0, UIntPtr.Zero);
                    Native.keybd_event(0x56, 0, 2, UIntPtr.Zero);
                    Native.keybd_event(0x11, 0, 2, UIntPtr.Zero);
                    pasted = true;
                }
                break;
            }
            Log.W("desktop: colado=" + pasted);
            if (!pasted)
                try { BeginInvoke((MethodInvoker)delegate { tray.ShowBalloonTip(4000, "Fast Claude", L.T("A conversa está copiada: cole no Claude com Ctrl+V.", "The conversation is on the clipboard: paste it into Claude with Ctrl+V."), ToolTipIcon.Info); }); } catch { }
        });
        th.IsBackground = true;
        th.Start();
    }

    // ------------------------------------------------------------ modo acompanhar
    void ToggleWatch()
    {
        if (watcher.On)
        {
            bool had = watcher.HasText;
            watcher.Stop();
            watchTimer.Stop();
            recPill.HidePill();
            chipWatch.Active = false;
            lastWatchState = null;
            Note(L.T("Acompanhamento desligado.", "Watching turned off.") + (had ? L.T(" O registro ficou salvo; /notas gera as notas.", " The log was saved; /notes writes the notes.") : ""));
        }
        else
        {
            if (Cli.Exe == null && !Cli.Find()) { Note(Cli.Missing); return; }
            watcher.Start(transDir, workDir);
            chipWatch.Active = true;
            lastWatchState = null;
            UpdateWatchPill();
            watchTimer.Start();
        }
        ApplyAffinity();
    }

    void UpdateWatchPill()
    {
        if (!watcher.On) return;
        string st = watcher.State;
        if (st == lastWatchState) return;
        lastWatchState = st;
        string m;
        m = L.T("Acompanhando a tela", "Watching the screen") + (st == "ok" ? L.T(" (+ legendas)", " (+ captions)") : "") +
            " · " + HotkeyName + L.T(" para perguntar", " to ask");
        recPill.ShowRec(m);
    }

    string NotesPrompt(string extra)
    {
        string path = watcher.TranscriptPath;
        if (path == null || !File.Exists(path))
        {
            path = null;
            if (Directory.Exists(transDir))
            {
                FileInfo best = null;
                foreach (FileInfo f in new DirectoryInfo(transDir).GetFiles("*.txt"))
                    if (best == null || f.LastWriteTime > best.LastWriteTime) best = f;
                if (best != null) path = best.FullName;
            }
        }
        if (path == null) return null;
        try { Directory.CreateDirectory(notesDir); } catch { }
        string outFile = Path.Combine(notesDir, L.T("Notas ", "Notes ") + DateTime.Now.ToString("yyyy-MM-dd HH-mm") + ".md");
        if (L.Pt)
            return "Faça notas do que acompanhei (reunião, aula ou vídeo) a partir do registro em \"" + path + "\" (leia com Read). " +
                   "Linhas SCREEN descrevem o que passou na tela; linhas AUDIO são legendas automáticas e podem ter erros. " +
                   "Estruture em markdown: título, Resumo (3 a 5 linhas), Pontos principais, Decisões, Tarefas (com responsável e prazo quando citados) e Perguntas em aberto; omita seções vazias. " +
                   "Corrija o óbvio e não invente nada. " +
                   "Salve em \"" + outFile + "\" com a ferramenta Write e me responda com o resumo curto e o caminho do arquivo." +
                   (extra.Length > 0 ? "\n\nInstrução extra: " + extra : "");
        return "Write notes about what I watched (meeting, class or video) from the log at \"" + path + "\" (read it with Read). " +
               "SCREEN lines describe what was on screen; AUDIO lines are automatic captions and may contain errors. " +
               "Use markdown: title, Summary (3 to 5 lines), Key points, Decisions, Action items (with owner and due date when mentioned) and Open questions; leave out empty sections. " +
               "Fix the obvious and don't make anything up. " +
               "Save it to \"" + outFile + "\" with the Write tool and reply with the short summary and the file path." +
               (extra.Length > 0 ? "\n\nExtra instruction: " + extra : "");
    }

    // ------------------------------------------------------------ conversa
    void InputKeyDown(object sender, KeyEventArgs e)
    {
        int nc = cmdList.Items.Count;
        if (nc > 0 && (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up))
        {
            e.SuppressKeyPress = true;
            cmdList.Sel = (cmdList.Sel + (e.KeyCode == Keys.Down ? 1 : nc - 1)) % nc;
            cmdList.Invalidate();
        }
        else if (nc > 0 && (e.KeyCode == Keys.Tab || e.KeyCode == Keys.Enter))
        {
            e.SuppressKeyPress = true;
            if (e.KeyCode == Keys.Tab) { txtIn.Text = cmdList.Items[cmdList.Sel][0] + " "; txtIn.SelectionStart = txtIn.TextLength; }
            else PickCmd(cmdList.Sel);
        }
        else if (e.KeyCode == Keys.Enter)
        {
            Log.W("Enter no campo");
            e.SuppressKeyPress = true;
            Ask();
        }
        else if (e.Control && (e.KeyCode == Keys.Back || e.KeyCode == Keys.Delete))
        {
            e.SuppressKeyPress = true;
            DeleteWord(e.KeyCode == Keys.Back);
        }
        else if (e.Control && e.KeyCode == Keys.A)
        {
            e.SuppressKeyPress = true;
            txtIn.SelectAll();
        }
        else if (e.KeyCode == Keys.Back && txtIn.TextLength == 0 && pending.Count > 0)
        {
            e.SuppressKeyPress = true;
            strip.OnRemove(pending.Count - 1);
        }
    }

    void DeleteWord(bool back)
    {
        string t = txtIn.Text;
        int s = txtIn.SelectionStart, l = txtIn.SelectionLength;
        if (l > 0) { txtIn.Text = t.Remove(s, l); txtIn.SelectionStart = s; return; }
        if (back)
        {
            int i = s;
            while (i > 0 && char.IsWhiteSpace(t[i - 1])) i--;
            if (i > 0 && char.IsLetterOrDigit(t[i - 1])) { while (i > 0 && char.IsLetterOrDigit(t[i - 1])) i--; }
            else if (i > 0) { while (i > 0 && !char.IsLetterOrDigit(t[i - 1]) && !char.IsWhiteSpace(t[i - 1])) i--; }
            txtIn.Text = t.Remove(i, s - i); txtIn.SelectionStart = i;
        }
        else
        {
            int i = s;
            if (i < t.Length && char.IsLetterOrDigit(t[i])) { while (i < t.Length && char.IsLetterOrDigit(t[i])) i++; }
            else if (i < t.Length && !char.IsWhiteSpace(t[i])) { while (i < t.Length && !char.IsLetterOrDigit(t[i]) && !char.IsWhiteSpace(t[i])) i++; }
            while (i < t.Length && char.IsWhiteSpace(t[i])) i++;
            txtIn.Text = t.Remove(s, i - s); txtIn.SelectionStart = s;
        }
    }

    void NewConversation()
    {
        if (busy) Stop();
        runId++;
        sessionId = null;
        turns = new List<Turn>();
        cur = null;
        txtOut.Clear();
        txtIn.Clear();
        foreach (Attach a in pending) if (a.Thumb != null) a.Thumb.Dispose();
        pending.Clear();
        strip.Invalidate();
        expanded = false;
        lblStatus.Text = "";
        DoLayout();
        UpdateTargetHeight();
    }

    string BuildSystemPrompt(bool hasPc)
    {
        string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        StringBuilder sb = new StringBuilder();
        sb.Append("You are inside Fast Claude, a small quick-answer window on the user's Windows PC. ");
        sb.Append(L.Pt ? "Reply in Brazilian Portuguese unless the user writes in another language. "
                       : "Reply in the language the user writes in. ");
        sb.Append("Be short and direct unless asked for detail. Plain text: no tables and no heavy markdown (at most hyphen lists). ");
        sb.Append("You can act on the user's real computer. Way 1, commands and files: PowerShell, Read, Write, Edit, Glob, Grep, WebSearch and WebFetch. They are fast and invisible; prefer them whenever they work ");
        sb.Append("(open programs, sites and folders with Start-Process, handle files, read system info and settings, search the web). ");
        if (hasPc)
        {
            sb.Append("Way 2, screen control through the pc server: screenshot, click, type, key, scroll, drag, move and wait. It is slower: use it only to see something that is only on screen or to operate an app that has no command. ");
            sb.Append("Coordinates are pixels of the screenshot (screenshots attached by Fast Claude use the same scale). Every action returns a fresh screenshot; check it before moving on. ");
        }
        sb.Append("Only act on the computer when the user asks. Before anything irreversible or sensitive (deleting files, uninstalling, changing system settings, sending a message or email, publishing, buying, paying) stop and ask for confirmation. ");
        sb.Append("Never type passwords, verification codes or card details. The Fast Claude window does not appear in screenshots. When you finish a task, say in one sentence what you did. ");
        sb.Append("User folder: " + home + ". Desktop: " + desk + ". Documents: " + docs + ". Downloads: " + Path.Combine(home, "Downloads") + ". ");
        sb.Append("Now: " + DateTime.Now.ToString("dddd, yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + ".");
        return sb.ToString();
    }

    void Ask()
    {
        string q = txtIn.Text.Trim();
        Log.W("Ask: '" + q + "' imgs=" + pending.Count);
        if (q.Length == 0 && pending.Count == 0) return;
        string display = q, prompt = q;

        if (q.StartsWith("/"))
        {
            string word = q.Split(' ')[0].ToLowerInvariant();
            string rest = q.Substring(word.Length).Trim();
            string cmd = CmdId(word);
            if (cmd == "desktop") { txtIn.Clear(); ToDesktop(rest); return; }
            if (cmd == "watch") { txtIn.Clear(); ToggleWatch(); return; }
            if (cmd == "new") { NewConversation(); return; }
            if (cmd == "help") { txtIn.Clear(); ShowHelp(); return; }
            if (cmd == "settings") { txtIn.Clear(); OpenSettings(false); return; }
            if (cmd == "notes")
            {
                string np = NotesPrompt(rest);
                if (np == null) { txtIn.Clear(); Note(L.T("Ainda não há registro. Ligue o acompanhamento (ícone do olho) durante a reunião, aula ou vídeo.", "Nothing recorded yet. Turn on watching (eye icon) during the meeting, class or video.")); return; }
                prompt = np;
            }
        }

        if (Cli.Exe == null && !Cli.Find())
        {
            txtIn.Clear();
            Note(Cli.Missing);
            return;
        }

        if (busy) Stop();
        int myRun = ++runId;
        txtIn.Clear();

        List<Attach> imgs = new List<Attach>(pending);
        pending.Clear();
        foreach (Attach a0 in imgs) if (a0.Thumb != null) { a0.Thumb.Dispose(); a0.Thumb = null; }
        RefreshStrip();
        bool tela = chipTela.Active, watching = watcher.On;
        if (prompt.Length == 0) prompt = L.T("Comente a imagem brevemente.", "Briefly comment on the image.");

        if (!expanded) { expanded = true; txtOut.Clear(); }
        string tag = imgs.Count == 0 ? "" : "  · " + imgs.Count + (imgs.Count == 1 ? L.T(" imagem", " image") : L.T(" imagens", " images"));
        string shown = display.Length > 0 ? display : L.T("Imagem", "Image");
        AppendUser(shown + tag);
        cur = new Turn(); cur.q = shown + tag;
        turns.Add(cur);

        string model = ModelIds[Math.Max(0, chipModel.SelectedIndex)];
        string effort = EffortIds[Math.Max(0, chipEffort.SelectedIndex)];
        bool hasPc = File.Exists(pcExe);
        if (hasPc) WriteMcpConfig();

        List<string> a = new List<string>();
        a.Add("-p");
        a.Add("--input-format"); a.Add("stream-json");
        a.Add("--output-format"); a.Add("stream-json");
        a.Add("--verbose");
        a.Add("--include-partial-messages");
        a.Add("--model"); a.Add(model);
        a.Add("--effort"); a.Add(effort);
        a.Add("--strict-mcp-config");
        if (hasPc) { a.Add("--mcp-config"); a.Add(mcpPath); }
        a.Add("--disable-slash-commands");
        a.Add("--setting-sources"); a.Add("user");
        a.Add("--tools"); a.Add(BuiltinTools);
        a.Add("--allowedTools"); a.Add(hasPc ? BuiltinTools + "," + PcTools : BuiltinTools);
        a.Add("--add-dir"); a.Add(home);
        a.Add("--append-system-prompt"); a.Add(BuildSystemPrompt(hasPc));
        if (sessionId != null) { a.Add("--resume"); a.Add(sessionId); }

        StringBuilder args = new StringBuilder(Cli.Prefix);
        foreach (string s in a) { if (args.Length > Cli.Prefix.Length) args.Append(' '); args.Append(Quote(s)); }

        ProcessStartInfo psi = new ProcessStartInfo(Cli.Exe, args.ToString());
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.UTF8;
        psi.WorkingDirectory = workDir;

        hasTextInRun = false;
        lastWasTool = false;
        starHold = "";
        SetBusy(true);
        watch.Reset(); watch.Start();
        lblStatus.Text = watching ? L.T("Vendo o que passou na tela…", "Looking at what was on screen…") : tela ? L.T("Olhando a tela…", "Looking at the screen…")
                       : imgs.Count > 0 ? L.T("Vendo a imagem…", "Looking at the image…") : L.T("Pensando…", "Thinking…");
        UpdateTargetHeight();

        Process p;
        try { p = Process.Start(psi); }
        catch (Exception ex)
        {
            Log.W("Falha ao iniciar claude: " + ex);
            AppendColored(L.T("Não consegui iniciar o Claude Code: ", "Couldn't start Claude Code: ") + ex.Message + "\n", Theme.Err, false);
            SetBusy(false);
            return;
        }
        proc = p;

        // capturas e montagem da mensagem rodam em paralelo com a inicializacao do CLI
        Thread tw = new Thread(delegate ()
        {
            string json;
            try { json = BuildMessage(prompt, imgs, tela, watching); }
            catch (Exception ex) { Log.W("mensagem: " + ex); json = BuildMessage(prompt, new List<Attach>(), false, false); }
            try
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(json + "\n");
                p.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                p.StandardInput.BaseStream.Flush();
                p.StandardInput.Close();
            }
            catch { }
        });
        tw.IsBackground = true; tw.Start();

        StringBuilder err = new StringBuilder();
        Thread te = new Thread(delegate () { try { err.Append(p.StandardError.ReadToEnd()); } catch { } });
        te.IsBackground = true; te.Start();
        Thread to = new Thread(delegate () { ReadOutput(p, myRun, err, te); });
        to.IsBackground = true; to.Start();
    }

    static Dictionary<string, object> TextBlock(string t)
    {
        Dictionary<string, object> d = new Dictionary<string, object>();
        d["type"] = "text"; d["text"] = t;
        return d;
    }

    static Dictionary<string, object> ImageBlock(string media, byte[] data)
    {
        Dictionary<string, object> src = new Dictionary<string, object>();
        src["type"] = "base64"; src["media_type"] = media; src["data"] = Convert.ToBase64String(data);
        Dictionary<string, object> d = new Dictionary<string, object>();
        d["type"] = "image"; d["source"] = src;
        return d;
    }

    string BuildMessage(string prompt, List<Attach> imgs, bool tela, bool watching)
    {
        List<object> content = new List<object>();
        StringBuilder pre = new StringBuilder();
        foreach (Attach a in imgs) content.Add(ImageBlock(a.Media, a.Data));
        if (imgs.Count > 0) pre.Append(imgs.Count == 1 ? "(I attached an image.)\n" : "(I attached " + imgs.Count + " images.)\n");

        if (watching)
        {
            foreach (Watcher.Frame f in watcher.GetFrames(6))
            {
                content.Add(TextBlock("Screen at " + f.At.ToString("HH:mm:ss")));
                content.Add(ImageBlock("image/jpeg", f.Jpeg));
            }
            Thread.Sleep(40);
            content.Add(TextBlock("Screen now (" + DateTime.Now.ToString("HH:mm:ss") + ")"));
            content.Add(ImageBlock("image/jpeg", Img.ScreenJpeg(1280, 80)));
            string tl = watcher.GetTimeline(12000);
            string tr = watcher.GetTranscript(6000);
            pre.Append("[Watch mode on since " + watcher.Started.ToString("HH:mm") + ": Fast Claude is following what plays on the user's screen ");
            pre.Append("(video, class, meeting, presentation). Above are the latest screenshots in order; the last one is the screen right now. ");
            pre.Append("Analyze the content being played (what appears, who speaks, text, slides, data), not the interface. ");
            pre.Append("Below is the timeline of what came before, summarized automatically.]\n<timeline>\n");
            pre.Append(tl.Length > 0 ? tl : "(no summary yet: watching started moments ago)").Append("\n</timeline>\n");
            if (tr.Length > 0) pre.Append("<automatic_captions may_have_errors=\"yes\">\n" + tr + "\n</automatic_captions>\n");
            if (watcher.TranscriptPath != null && File.Exists(watcher.TranscriptPath)) pre.Append("Full log: \"" + watcher.TranscriptPath + "\".\n");
            pre.Append("\n");
        }
        else if (tela)
        {
            Thread.Sleep(40);
            content.Add(ImageBlock("image/jpeg", Img.ScreenJpeg(1280, 80)));
            pre.Append("(I attached a screenshot of my screen right now.)\n\n");
        }

        content.Add(TextBlock(pre.ToString() + prompt));
        Dictionary<string, object> msg = new Dictionary<string, object>();
        msg["role"] = "user"; msg["content"] = content;
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["type"] = "user"; root["message"] = msg;
        JavaScriptSerializer js = new JavaScriptSerializer();
        js.MaxJsonLength = int.MaxValue;
        return js.Serialize(root);
    }

    void WriteMcpConfig()
    {
        Dictionary<string, object> env = new Dictionary<string, object>();
        env["FAST_CLAUDE_HWND"] = Handle.ToInt64().ToString();
        env["FAST_CLAUDE_DATA"] = appDir;
        Dictionary<string, object> server = new Dictionary<string, object>();
        server["type"] = "stdio";
        server["command"] = pcExe;
        server["args"] = new string[0];
        server["env"] = env;
        Dictionary<string, object> servers = new Dictionary<string, object>();
        servers["pc"] = server;
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["mcpServers"] = servers;
        File.WriteAllText(mcpPath, new JavaScriptSerializer().Serialize(root), new UTF8Encoding(false));
    }

    static string ToolStatus(string name)
    {
        string n = name.StartsWith("mcp__pc__") ? name.Substring(9) : name;
        switch (n)
        {
            case "screenshot": return L.T("Olhando a tela…", "Looking at the screen…");
            case "click": return L.T("Clicando…", "Clicking…");
            case "type": return L.T("Digitando…", "Typing…");
            case "key": return L.T("Apertando teclas…", "Pressing keys…");
            case "scroll": return L.T("Rolando…", "Scrolling…");
            case "drag": return L.T("Arrastando…", "Dragging…");
            case "move": return L.T("Movendo o mouse…", "Moving the mouse…");
            case "wait": return L.T("Esperando…", "Waiting…");
            case "PowerShell": case "Bash": return L.T("Rodando comando…", "Running a command…");
            case "Read": return L.T("Lendo arquivo…", "Reading a file…");
            case "Write": case "Edit": return L.T("Escrevendo arquivo…", "Writing a file…");
            case "Glob": case "Grep": return L.T("Procurando…", "Searching…");
            case "WebSearch": return L.T("Pesquisando na web…", "Searching the web…");
            case "WebFetch": return L.T("Abrindo página…", "Opening a page…");
        }
        return L.T("Trabalhando…", "Working…");
    }

    void ReadOutput(Process p, int myRun, StringBuilder err, Thread te)
    {
        JavaScriptSerializer js = new JavaScriptSerializer();
        js.MaxJsonLength = int.MaxValue;
        bool gotResult = false;
        try
        {
            string line;
            while ((line = p.StandardOutput.ReadLine()) != null)
            {
                if (line.Length == 0 || line[0] != '{') continue;
                Dictionary<string, object> o;
                try { o = js.Deserialize<Dictionary<string, object>>(line); } catch { continue; }
                string type = Str(o, "type");

                if (type == "stream_event")
                {
                    Dictionary<string, object> ev = Obj(o, "event");
                    if (ev == null) continue;
                    string et = Str(ev, "type");
                    if (et == "content_block_delta")
                    {
                        Dictionary<string, object> d = Obj(ev, "delta");
                        if (d != null && Str(d, "type") == "text_delta")
                        {
                            string t = Str(d, "text");
                            Ui(myRun, delegate { AppendAnswer(t); });
                        }
                    }
                    else if (et == "content_block_start")
                    {
                        Dictionary<string, object> cb = Obj(ev, "content_block");
                        string ct = cb == null ? "" : Str(cb, "type");
                        if (ct == "tool_use")
                        {
                            string tn = Str(cb, "name");
                            string st = ToolStatus(tn);
                            Log.W("ferramenta: " + tn);
                            Ui(myRun, delegate
                            {
                                lastWasTool = true;
                                lblStatus.Text = st;
                                if (acting) pill.ShowMsg(st.TrimEnd('…') + " · " + HotkeyName + L.T(" para parar", " to stop"));
                            });
                        }
                        else if (ct == "text")
                        {
                            Ui(myRun, delegate
                            {
                                if (lastWasTool && hasTextInRun) AppendAnswer("\n");
                                lastWasTool = false;
                                lblStatus.Text = L.T("Escrevendo…", "Writing…");
                            });
                        }
                    }
                }
                else if (type == "system" && Str(o, "subtype") == "init")
                {
                    string sid = Str(o, "session_id");
                    Ui(myRun, delegate { if (sid.Length > 0) sessionId = sid; });
                }
                else if (type == "result")
                {
                    gotResult = true;
                    string sid = Str(o, "session_id");
                    bool isErr = o.ContainsKey("is_error") && o["is_error"] is bool && (bool)o["is_error"];
                    string res = Str(o, "result");
                    Ui(myRun, delegate
                    {
                        if (sid.Length > 0) sessionId = sid;
                        if (isErr) AppendColored((hasTextInRun ? "\n" : "") + (res.Length > 0 ? res : L.T("Deu erro.", "Something went wrong.")), Theme.Err, false);
                        else if (!hasTextInRun && res.Length > 0) AppendAnswer(res);
                        watch.Stop();
                        lblStatus.Text = (watch.ElapsedMilliseconds / 1000.0).ToString("0.0") + " s · " +
                                         ModelNames[chipModel.SelectedIndex] + L.T(" · esforço ", " · effort ") + EffortNames[chipEffort.SelectedIndex].ToLower();
                        Finish();
                    });
                }
            }
        }
        catch { }

        try { p.WaitForExit(5000); } catch { }
        try { te.Join(2000); } catch { }
        if (!gotResult)
        {
            string e = err.ToString().Trim();
            Ui(myRun, delegate
            {
                AppendColored((hasTextInRun ? "\n" : "") + (e.Length > 0 ? e : L.T("O Claude Code terminou sem resposta (sem internet ou sem login? rode \"claude\" no terminal).", "Claude Code ended without an answer (no internet or not signed in? run \"claude\" in a terminal).")), Theme.Err, false);
                lblStatus.Text = L.T("Falhou", "Failed");
                Finish();
            });
        }
    }

    void Finish()
    {
        if (starHold.Length > 0) { string h = starHold.Replace("**", ""); starHold = ""; if (h.Length > 0) { AppendColored(h, Theme.Ink, false); if (cur != null) cur.a += h; } }
        SetBusy(false);
        SaveSession();
        if (acting) ExitActing();
        UpdateTargetHeight();
    }

    void SetBusy(bool b)
    {
        busy = b;
        ApplyAffinity();
        spin.Busy = b;
        chipStop.Visible = b;
        DoLayout();
    }

    void Stop()
    {
        runId++;
        KillProc();
        if (busy)
        {
            SetBusy(false);
            lblStatus.Text = L.T("Parado", "Stopped");
            SaveSession();
        }
        if (acting) { acting = false; pill.HidePill(); }
    }

    void Ui(int myRun, MethodInvoker a)
    {
        try { BeginInvoke((MethodInvoker)delegate { if (myRun == runId) a(); }); } catch { }
    }

    void AppendUser(string q)
    {
        if (txtOut.TextLength > 0) AppendColored("\n\n", Theme.Ink, false);
        txtOut.SelectionStart = txtOut.TextLength;
        txtOut.SelectionLength = 0;
        txtOut.SelectionColor = Theme.Soft;
        txtOut.SelectionFont = Theme.FSemi(10f);
        txtOut.AppendText(q + "\n");
        txtOut.ScrollToCaret();
    }

    string starHold = "";

    // tira o negrito de markdown (**) mesmo quando chega quebrado entre pedaços
    void AppendAnswer(string t)
    {
        t = starHold + t;
        starHold = "";
        int k = t.Length;
        while (k > 0 && t[k - 1] == '*') k--;
        if (k < t.Length) { starHold = t.Substring(k); t = t.Substring(0, k); } // segura todos os * do fim
        t = t.Replace("**", "");
        if (t.Length == 0) return;
        if (!hasTextInRun && t.Trim().Length == 0) return;
        hasTextInRun = true;
        if (cur != null) cur.a += t;
        AppendColored(t, Theme.Ink, false);
        UpdateTargetHeight();
    }

    void AppendColored(string t, Color c, bool bold)
    {
        txtOut.SelectionStart = txtOut.TextLength;
        txtOut.SelectionLength = 0;
        txtOut.SelectionColor = c;
        txtOut.SelectionFont = bold ? Theme.FSemi(10.5f) : txtOut.Font;
        txtOut.AppendText(t);
        txtOut.SelectionStart = txtOut.TextLength;
        txtOut.ScrollToCaret();
    }

    void CopyLast()
    {
        string ans = cur != null ? cur.a.Trim() : "";
        if (ans.Length > 0) { Clipboard.SetText(ans); lblStatus.Text = L.T("Copiado", "Copied"); }
    }

    void KillProc()
    {
        Process p = proc;
        proc = null;
        if (p == null) return;
        try
        {
            if (!p.HasExited)
            {
                ProcessStartInfo k = new ProcessStartInfo("taskkill", "/T /F /PID " + p.Id);
                k.CreateNoWindow = true; k.UseShellExecute = false;
                Process.Start(k).WaitForExit(3000);
            }
        }
        catch { try { p.Kill(); } catch { } }
    }

    // ------------------------------------------------------------ sessoes salvas
    void SaveSession()
    {
        if (sessionId == null || turns.Count == 0) return;
        try
        {
            List<object> list = new List<object>();
            foreach (Turn t in turns) { Dictionary<string, object> d = new Dictionary<string, object>(); d["q"] = t.q; d["a"] = t.a; list.Add(d); }
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["id"] = sessionId;
            root["title"] = turns[0].q.Length > 60 ? turns[0].q.Substring(0, 60) + "…" : turns[0].q;
            root["updated"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            root["model"] = ModelIds[chipModel.SelectedIndex];
            root["turns"] = list;
            File.WriteAllText(Path.Combine(sessDir, sessionId + ".json"), new JavaScriptSerializer().Serialize(root), new UTF8Encoding(false));
        }
        catch { }
    }

    void ShowRecent()
    {
        recentMenu.Items.Clear();
        List<FileInfo> files = new List<FileInfo>(new DirectoryInfo(sessDir).GetFiles("*.json"));
        files.Sort(delegate (FileInfo x, FileInfo y) { return y.LastWriteTime.CompareTo(x.LastWriteTime); });
        JavaScriptSerializer js = new JavaScriptSerializer();
        js.MaxJsonLength = int.MaxValue;
        int n = 0;
        foreach (FileInfo f in files)
        {
            if (n++ >= 15) break;
            string title = f.Name, when = "";
            try
            {
                Dictionary<string, object> o = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f.FullName, Encoding.UTF8));
                title = Str(o, "title");
                when = Str(o, "updated");
            }
            catch { continue; }
            string path = f.FullName;
            ToolStripMenuItem it = new ToolStripMenuItem(title);
            it.ShortcutKeyDisplayString = when.Length >= 16 ? when.Substring(8, 2) + "/" + when.Substring(5, 2) + " " + when.Substring(11) : when;
            it.Click += delegate { OpenSession(path); };
            recentMenu.Items.Add(it);
        }
        if (recentMenu.Items.Count == 0)
        {
            ToolStripMenuItem none = new ToolStripMenuItem(L.T("Nenhuma conversa salva ainda", "No saved conversations yet"));
            none.Enabled = false;
            recentMenu.Items.Add(none);
        }
        recentMenu.Items.Add(new ToolStripSeparator());
        ToolStripMenuItem folder = new ToolStripMenuItem(L.T("Abrir pasta das conversas", "Open conversations folder"));
        folder.Click += delegate { try { Process.Start(sessDir); } catch { } };
        recentMenu.Items.Add(folder);
        Picker.ShowMenu(recentMenu, chipMenu);
    }

    void OpenSession(string path)
    {
        try
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = int.MaxValue;
            Dictionary<string, object> o = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
            if (busy) Stop();
            runId++;
            turns = new List<Turn>();
            txtOut.Clear();
            expanded = true;
            sessionId = Str(o, "id");
            object tl;
            if (o.TryGetValue("turns", out tl) && tl is System.Collections.ArrayList)
            {
                foreach (object x in (System.Collections.ArrayList)tl)
                {
                    Dictionary<string, object> d = x as Dictionary<string, object>;
                    if (d == null) continue;
                    Turn t = new Turn(); t.q = Str(d, "q"); t.a = Str(d, "a");
                    turns.Add(t);
                    AppendUser(t.q);
                    AppendColored(t.a, Theme.Ink, false);
                }
            }
            cur = turns.Count > 0 ? turns[turns.Count - 1] : null;
            lblStatus.Text = L.T("Conversa de ", "Conversation from ") + Str(o, "updated") + L.T(" · Enter continua", " · Enter continues");
            UpdateTargetHeight();
            txtIn.Focus();
        }
        catch (Exception ex) { lblStatus.Text = L.T("Não consegui abrir: ", "Couldn't open: ") + ex.Message; }
    }

    // ------------------------------------------------------------ config
    void LoadConfig()
    {
        loading = true;
        try
        {
            chipModel.SelectedIndex = 1;
            chipEffort.SelectedIndex = 0;
            int i = Array.IndexOf(ModelIds, Cfg.Get("model", "sonnet")); if (i >= 0) chipModel.SelectedIndex = i;
            i = Array.IndexOf(EffortIds, Cfg.Get("effort", "low")); if (i >= 0) chipEffort.SelectedIndex = i;
            chipTela.Active = Cfg.Get("screen", Cfg.Get("tela", "0")) == "1";
        }
        catch { }
        finally { loading = false; }
        foreach (Chip c in new Chip[] { chipModel, chipEffort }) c.FitWidth();
        DoLayout();
    }

    void SaveConfig()
    {
        if (loading) return;
        Cfg.Set("model", ModelIds[Math.Max(0, chipModel.SelectedIndex)]);
        Cfg.Set("effort", EffortIds[Math.Max(0, chipEffort.SelectedIndex)]);
        Cfg.Set("screen", chipTela.Active ? "1" : "0");
        Cfg.Save();
        DoLayout();
    }

    // ------------------------------------------------------------ util
    static string Str(Dictionary<string, object> o, string k)
    {
        object v;
        return o != null && o.TryGetValue(k, out v) && v != null ? v.ToString() : "";
    }

    static Dictionary<string, object> Obj(Dictionary<string, object> o, string k)
    {
        object v;
        return o != null && o.TryGetValue(k, out v) ? v as Dictionary<string, object> : null;
    }

    static string Quote(string s)
    {
        if (s.Length > 0 && s.IndexOfAny(new char[] { ' ', '\t', '"', '\n' }) < 0) return s;
        StringBuilder sb = new StringBuilder("\"");
        int bs = 0;
        foreach (char ch in s)
        {
            if (ch == '\\') { bs++; continue; }
            if (ch == '"') { sb.Append('\\', bs * 2 + 1); sb.Append('"'); bs = 0; continue; }
            sb.Append('\\', bs); bs = 0; sb.Append(ch);
        }
        sb.Append('\\', bs * 2);
        sb.Append('"');
        return sb.ToString();
    }
}

// ============================================================ acompanhar: tela + legendas ao vivo
class Watcher
{
    public class Frame { public DateTime At; public byte[] Jpeg; }

    public volatile bool On;
    public DateTime Started;
    public string TranscriptPath;
    public volatile string State = "";

    readonly object gate = new object();
    readonly List<Frame> frames = new List<Frame>();
    readonly StringBuilder text = new StringBuilder();
    readonly Queue<string> recentQ = new Queue<string>();
    readonly HashSet<string> recentSet = new HashSet<string>();
    string partial = "";
    DateTime partialSince = DateTime.Now;
    volatile int gen;
    volatile bool startedLC;

    // linha do tempo: o Haiku descreve em segundo plano o que passou na tela
    readonly StringBuilder timeline = new StringBuilder();
    string lastDesc = "";
    DateTime lastSummarized = DateTime.MinValue;
    string workDir;
    Process sumProc;

    public void Start(string dir, string workDir)
    {
        this.workDir = workDir;
        lock (gate)
        {
            frames.Clear(); text.Length = 0; partial = "";
            recentQ.Clear(); recentSet.Clear();
            timeline.Length = 0; lastDesc = "";
        }
        Started = DateTime.Now;
        lastSummarized = Started;
        try { Directory.CreateDirectory(dir); } catch { }
        TranscriptPath = Path.Combine(dir, L.T("Acompanhamento ", "Watch ") + Started.ToString("yyyy-MM-dd HH-mm-ss") + ".txt");
        State = "";
        On = true;
        int my = ++gen;
        Thread tf = new Thread(delegate () { FrameLoop(my); });
        tf.IsBackground = true; tf.Priority = ThreadPriority.BelowNormal; tf.Start();
        Thread tc = new Thread(delegate () { CaptionLoop(my); });
        tc.IsBackground = true; tc.SetApartmentState(ApartmentState.MTA); tc.Start();
        Thread ts = new Thread(delegate () { SummaryLoop(my); });
        ts.IsBackground = true; ts.Priority = ThreadPriority.BelowNormal; ts.Start();
        Log.W("acompanhar: ligado");
    }

    public string GetTimeline(int max)
    {
        lock (gate)
        {
            string all = timeline.ToString();
            return all.Length > max ? "…" + all.Substring(all.Length - max) : all;
        }
    }

    void SummaryLoop(int my)
    {
        Thread.Sleep(15000);
        while (my == gen)
        {
            try
            {
                List<Frame> fresh = new List<Frame>();
                lock (gate) foreach (Frame f in frames) if (f.At > lastSummarized) fresh.Add(f);
                double since = (DateTime.Now - lastSummarized).TotalSeconds;
                // so resume quando a tela mudou: 2+ quadros novos, ou 1 depois de 90 s
                if (fresh.Count >= 2 || (fresh.Count == 1 && since >= 90))
                {
                    List<Frame> pick = new List<Frame>();
                    int n = Math.Min(6, fresh.Count);
                    for (int i = 0; i < n; i++) pick.Add(fresh[(int)Math.Round(i * (fresh.Count - 1) / Math.Max(1.0, n - 1))]);
                    string desc = Describe(pick, my);
                    if (my != gen) break;
                    lastSummarized = fresh[fresh.Count - 1].At;
                    if (desc != null && desc.Trim().Length > 0)
                    {
                        desc = Regex.Replace(desc.Trim(), @"\s+", " ");
                        string line = "[" + pick[0].At.ToString("HH:mm:ss") + "–" + pick[pick.Count - 1].At.ToString("HH:mm:ss") + "] " + desc;
                        lock (gate) { timeline.Append(line).Append('\n'); lastDesc = desc; }
                        try { File.AppendAllText(TranscriptPath, "SCREEN " + line + "\r\n", new UTF8Encoding(false)); } catch { }
                    }
                }
            }
            catch (Exception ex) { Log.W("acompanhar resumo: " + ex.Message); }
            for (int i = 0; i < 20 && my == gen; i++) Thread.Sleep(2000);
        }
    }

    string Describe(List<Frame> pick, int my)
    {
        List<object> content = new List<object>();
        foreach (Frame f in pick)
        {
            Dictionary<string, object> t = new Dictionary<string, object>(); t["type"] = "text"; t["text"] = "Screen at " + f.At.ToString("HH:mm:ss");
            content.Add(t);
            Dictionary<string, object> src = new Dictionary<string, object>(); src["type"] = "base64"; src["media_type"] = "image/jpeg"; src["data"] = Convert.ToBase64String(f.Jpeg);
            Dictionary<string, object> im = new Dictionary<string, object>(); im["type"] = "image"; im["source"] = src;
            content.Add(im);
        }
        string prev;
        lock (gate) prev = lastDesc;
        Dictionary<string, object> q = new Dictionary<string, object>(); q["type"] = "text";
        q["text"] = (prev.Length > 0 ? "Previous part: " + prev + "\n\n" : "") +
            "Describe in up to 3 factual sentences what is being played or happening in these screenshots (in order): the content itself " +
            "(video scene, who speaks or appears, slide, important visible text or data, what changed). Ignore bars, menus and the interface. No preamble.";
        content.Add(q);
        Dictionary<string, object> msg = new Dictionary<string, object>(); msg["role"] = "user"; msg["content"] = content;
        Dictionary<string, object> root = new Dictionary<string, object>(); root["type"] = "user"; root["message"] = msg;
        JavaScriptSerializer js = new JavaScriptSerializer(); js.MaxJsonLength = int.MaxValue;
        string json = js.Serialize(root);

        string args = Cli.Prefix + "-p --model haiku --effort low --tools \"\" --strict-mcp-config --disable-slash-commands --setting-sources user " +
                      "--no-session-persistence --input-format stream-json --output-format stream-json --verbose " +
                      "--system-prompt \"You describe screenshots in " + L.T("Brazilian Portuguese", "English") + ", briefly and factually.\"";
        ProcessStartInfo psi = new ProcessStartInfo(Cli.Exe, args);
        psi.UseShellExecute = false; psi.CreateNoWindow = true;
        psi.RedirectStandardInput = true; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.WorkingDirectory = workDir;
        Process p = Process.Start(psi);
        sumProc = p;
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        byte[] bytes = new UTF8Encoding(false).GetBytes(json + "\n");
        p.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
        p.StandardInput.Close();
        p.StandardError.ReadToEndAsync();
        string outp = p.StandardOutput.ReadToEnd();
        p.WaitForExit(5000);
        sumProc = null;
        if (my != gen) return null;
        foreach (string ln in outp.Split('\n'))
        {
            if (ln.IndexOf("\"type\":\"result\"", StringComparison.Ordinal) < 0) continue;
            try
            {
                Dictionary<string, object> o = js.Deserialize<Dictionary<string, object>>(ln.Trim());
                object r;
                if (o.TryGetValue("is_error", out r) && r is bool && (bool)r) { Log.W("acompanhar resumo erro: " + ln); return null; }
                return o.TryGetValue("result", out r) && r != null ? r.ToString() : null;
            }
            catch { }
        }
        Log.W("acompanhar resumo: sem resultado");
        return null;
    }

    public void Stop()
    {
        if (!On) return;
        On = false;
        gen++;
        lock (gate) { if (partial.Length > 0) Commit(partial); partial = ""; }
        Process sp = sumProc;
        if (sp != null) { try { if (!sp.HasExited) sp.Kill(); } catch { } }
        if (startedLC)
        {
            foreach (Process p in Process.GetProcessesByName("LiveCaptions")) { try { p.Kill(); } catch { } }
            startedLC = false;
        }
        Log.W("acompanhar: desligado");
    }

    public bool HasText { get { lock (gate) return text.Length > 0 || timeline.Length > 0; } }

    public List<Frame> GetFrames(int n)
    {
        lock (gate)
        {
            int s = Math.Max(0, frames.Count - n);
            return frames.GetRange(s, frames.Count - s);
        }
    }

    public string GetTranscript(int max)
    {
        lock (gate)
        {
            string all = text.ToString();
            if (partial.Length > 0) all += "[now] " + partial + "\n";
            return all.Length > max ? "…" + all.Substring(all.Length - max) : all;
        }
    }

    void FrameLoop(int my)
    {
        byte[] lastSig = null;
        DateTime lastKeep = DateTime.MinValue;
        while (my == gen)
        {
            try
            {
                using (Bitmap bmp = Img.Capture(Screen.PrimaryScreen.Bounds))
                {
                    byte[] sig = Img.Signature(bmp);
                    double since = (DateTime.Now - lastKeep).TotalSeconds;
                    double d = lastSig == null ? 999 : Img.Diff(sig, lastSig);
                    // troca de cena guarda na hora; mudanca pequena (video rodando) a cada 4 s; parado, a cada 30 s
                    if (lastSig == null || (d > 0.004 && since >= 1.5) || since >= 30)
                    {
                        byte[] j;
                        using (Bitmap sm = Img.Fit(bmp, 1152, 1152)) j = Img.Jpeg(sm, 74);
                        Frame f = new Frame(); f.At = DateTime.Now; f.Jpeg = j;
                        lock (gate) { frames.Add(f); if (frames.Count > 40) frames.RemoveAt(0); }
                        lastSig = sig; lastKeep = DateTime.Now;
                    }
                }
            }
            catch (Exception ex) { Log.W("acompanhar tela: " + ex.Message); }
            Thread.Sleep(1500);
        }
    }

    // legendas sao opcionais: so usa se o usuario ja abriu as Legendas ao Vivo
    void CaptionLoop(int my)
    {
        System.Windows.Automation.AutomationElement txt = null;
        DateTime launched = DateTime.MinValue;
        IntPtr hwnd = IntPtr.Zero;
        int errs = 0;
        while (my == gen)
        {
            try
            {
                if (txt == null)
                {
                    Process[] ps = Process.GetProcessesByName("LiveCaptions");
                    if (ps.Length == 0) { State = "tela"; Thread.Sleep(3000); continue; }
                    IntPtr h = ps[0].MainWindowHandle;
                    if (h == IntPtr.Zero) h = hwnd;
                    if (h == IntPtr.Zero) { Thread.Sleep(800); continue; }
                    hwnd = h;
                    System.Windows.Automation.AutomationElement win = System.Windows.Automation.AutomationElement.FromHandle(h);
                    txt = FindCaptions(win);
                    if (txt == null) { State = "tela"; Thread.Sleep(3000); continue; }
                    State = "ok";
                    if (startedLC)
                    {
                        // tira a barra das legendas da frente: minimiza e esconde da barra de tarefas
                        Native.ShowWindow(h, 6);
                        Native.SetWindowLong(h, -20, Native.GetWindowLong(h, -20) | 0x80);
                    }
                    Log.W("acompanhar: legendas conectadas");
                }
                Ingest(txt.Current.Name);
                errs = 0;
            }
            catch (Exception ex)
            {
                txt = null;
                if (errs++ < 3) Log.W("acompanhar legendas: " + ex.Message);
                Thread.Sleep(1000);
            }
            Thread.Sleep(800);
        }
    }

    static System.Windows.Automation.AutomationElement FindCaptions(System.Windows.Automation.AutomationElement win)
    {
        try
        {
            return win.FindFirst(System.Windows.Automation.TreeScope.Descendants,
                new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.AutomationIdProperty, "CaptionsTextBlock"));
        }
        catch { }
        try { return Walk(System.Windows.Automation.TreeWalker.RawViewWalker, win, 0); }
        catch { return null; }
    }

    static System.Windows.Automation.AutomationElement Walk(System.Windows.Automation.TreeWalker w, System.Windows.Automation.AutomationElement e, int depth)
    {
        if (depth > 14) return null;
        System.Windows.Automation.AutomationElement c = w.GetFirstChild(e);
        while (c != null)
        {
            if (c.Current.AutomationId == "CaptionsTextBlock") return c;
            System.Windows.Automation.AutomationElement r = Walk(w, c, depth + 1);
            if (r != null) return r;
            c = w.GetNextSibling(c);
        }
        return null;
    }

    void Ingest(string s)
    {
        if (s == null) return;
        string t = Regex.Replace(s, @"\s+", " ").Trim();
        if (t.Length == 0) return;
        string[] parts = Regex.Split(t, @"(?<=[\.!\?…])\s+");
        lock (gate)
        {
            for (int i = 0; i < parts.Length - 1; i++) Commit(parts[i].Trim());
            string last = parts[parts.Length - 1].Trim();
            if (recentSet.Contains(last)) last = "";
            if (last != partial) { partial = last; partialSince = DateTime.Now; }
            else if (partial.Length > 0 && (DateTime.Now - partialSince).TotalSeconds > 3 && ".!?…".IndexOf(partial[partial.Length - 1]) >= 0)
            {
                Commit(partial);
                partial = "";
            }
        }
    }

    // chamado com gate travado
    void Commit(string c)
    {
        if (c.Length < 2 || recentSet.Contains(c)) return;
        recentSet.Add(c);
        recentQ.Enqueue(c);
        if (recentQ.Count > 400) recentSet.Remove(recentQ.Dequeue());
        string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + c;
        text.Append(line).Append('\n');
        if (text.Length > 400000) text.Remove(0, text.Length - 300000);
        try { File.AppendAllText(TranscriptPath, "AUDIO " + line + "\r\n", new UTF8Encoding(false)); } catch { }
    }
}

// ============================================================ miniaturas das imagens anexadas
class AttachStrip : Control
{
    public List<Attach> Items;
    public Action<int> OnRemove;
    int hover = -1;

    public AttachStrip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        TabStop = false;
    }

    Rectangle R(int i)
    {
        int tw = Theme.S(64), th = Theme.S(42);
        return new Rectangle(Theme.S(52) + i * (tw + Theme.S(8)), Theme.S(4), tw, th);
    }

    int Hit(Point p)
    {
        if (Items == null) return -1;
        for (int i = 0; i < Items.Count; i++) if (R(i).Contains(p)) return i;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = Hit(e.Location);
        if (h != hover) { hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        int h = Hit(e.Location);
        if (h >= 0 && OnRemove != null) { hover = -1; OnRemove(h); }
        base.OnMouseClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);
        if (Items == null) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        for (int i = 0; i < Items.Count; i++)
        {
            Rectangle r = R(i);
            using (GraphicsPath p = Theme.RoundRect(r, Theme.S(6)))
            {
                if (Items[i].Thumb != null)
                {
                    g.SetClip(p);
                    g.DrawImage(Items[i].Thumb, r);
                    g.ResetClip();
                }
                using (Pen pen = new Pen(Theme.Line)) g.DrawPath(pen, p);
            }
            if (i == hover)
            {
                float cr = Theme.S(8), cx = r.Right - Theme.S(9), cy = r.Top + Theme.S(9);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(215, Theme.Ink))) g.FillEllipse(b, cx - cr, cy - cr, cr * 2, cr * 2);
                float k = Theme.S(3);
                using (Pen pw = new Pen(Color.White, Math.Max(1.3f, Theme.Scale * 1.4f)))
                {
                    pw.StartCap = pw.EndCap = LineCap.Round;
                    g.DrawLine(pw, cx - k, cy - k, cx + k, cy + k);
                    g.DrawLine(pw, cx - k, cy + k, cx + k, cy - k);
                }
            }
        }
    }
}

// ============================================================ sugestoes de comandos (/)
class CmdList : Control
{
    public List<string[]> Items = new List<string[]>();
    public int Sel;
    public Action<int> OnPick;
    readonly Font fCmd = Theme.FSemi(9.5f), fDesc = Theme.F(9.5f);

    public CmdList()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        Cursor = Cursors.Hand;
    }

    Rectangle Row(int i) { return new Rectangle(Theme.S(40), Theme.S(2) + i * Theme.S(30), Width - Theme.S(52), Theme.S(28)); }

    int Hit(Point p) { for (int i = 0; i < Items.Count; i++) if (Row(i).Contains(p)) return i; return -1; }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = Hit(e.Location);
        if (h >= 0 && h != Sel) { Sel = h; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        int h = Hit(e.Location);
        if (h >= 0 && OnPick != null) OnPick(h);
        base.OnMouseClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        for (int i = 0; i < Items.Count; i++)
        {
            Rectangle r = Row(i);
            Color bg = BackColor;
            if (i == Sel)
            {
                bg = Theme.Hover;
                using (GraphicsPath p = Theme.RoundRect(r, Theme.S(6)))
                using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, p);
            }
            int cw = TextRenderer.MeasureText(Items[i][0], fCmd, new Size(999, 99), TextFormatFlags.NoPadding).Width;
            Rectangle rc = new Rectangle(r.X + Theme.S(12), r.Y, cw + 2, r.Height);
            TextRenderer.DrawText(g, Items[i][0], fCmd, rc, i == Sel ? Theme.Accent : Theme.Ink, bg, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
            Rectangle rd = new Rectangle(rc.Right + Theme.S(10), r.Y, r.Right - rc.Right - Theme.S(16), r.Height);
            TextRenderer.DrawText(g, Items[i][1], fDesc, rd, Theme.Muted, bg, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }
}

// ============================================================ recortador de tela
class CropForm : Form
{
    readonly Bitmap shot, dim;
    Point start;
    Rectangle sel = Rectangle.Empty;
    bool drag;
    public Bitmap Result;

    public CropForm(Bitmap shot, Rectangle bounds)
    {
        this.shot = shot;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = bounds;
        TopMost = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        KeyPreview = true;
        Cursor = Cursors.Cross;
        BackColor = Color.Black;
        Font = Theme.F(10f);
        dim = new Bitmap(shot.Width, shot.Height, PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(dim))
        {
            g.DrawImageUnscaled(shot, 0, 0);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(115, 20, 18, 16))) g.FillRectangle(b, 0, 0, dim.Width, dim.Height);
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Activate();
        Native.SetForegroundWindow(Handle);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) Close();
        base.OnKeyDown(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right) { Close(); return; }
        start = e.Location;
        drag = true;
        sel = new Rectangle(start, Size.Empty);
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!drag) return;
        sel = Rectangle.FromLTRB(Math.Min(start.X, e.X), Math.Min(start.Y, e.Y), Math.Max(start.X, e.X), Math.Max(start.Y, e.Y));
        sel.Intersect(new Rectangle(0, 0, shot.Width, shot.Height));
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (!drag) return;
        drag = false;
        Rectangle r = sel;
        if (r.Width < 6 || r.Height < 6) r = new Rectangle(0, 0, shot.Width, shot.Height); // clique simples = tela toda
        Result = shot.Clone(r, PixelFormat.Format24bppRgb);
        Close();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.DrawImageUnscaled(dim, 0, 0);
        if (sel.Width > 0 && sel.Height > 0)
        {
            g.DrawImage(shot, sel, sel, GraphicsUnit.Pixel);
            using (Pen p = new Pen(Theme.Accent, Math.Max(1.5f, Theme.Scale * 1.5f))) g.DrawRectangle(p, sel);
            string sz = sel.Width + " × " + sel.Height;
            TextRenderer.DrawText(g, sz, Font, new Point(sel.Left, Math.Max(0, sel.Top - Theme.S(22))), Color.White);
        }
        else
        {
            string hint = L.T("Arraste para recortar · clique para a tela toda · Esc cancela", "Drag to crop · click for the full screen · Esc cancels");
            Size ts = TextRenderer.MeasureText(hint, Font);
            Rectangle pr = new Rectangle((Width - ts.Width) / 2 - Theme.S(16), Theme.S(24), ts.Width + Theme.S(32), Theme.S(36));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Theme.RoundRect(pr, pr.Height / 2f))
            using (SolidBrush b = new SolidBrush(Theme.Bg)) g.FillPath(b, p);
            TextRenderer.DrawText(g, hint, Font, pr, Theme.Soft, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        dim.Dispose();
        base.OnFormClosed(e);
    }
}

// ============================================================ icone animado (logo do Claude girando)
class Spinner : Control
{
    public static Bitmap Spark;
    readonly System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
    float angle, phase, pulse;
    bool busy;

    public Spinner()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        t.Interval = 16;
        t.Tick += delegate
        {
            phase += 0.055f;
            angle += 1.8f + 5.2f * (float)Math.Pow(Math.Abs(Math.Sin(phase)), 2);
            if (angle >= 360) angle -= 360;
            pulse = (float)(0.5 + 0.5 * Math.Sin(phase * 2));
            Invalidate();
        };
    }

    public bool Busy
    {
        get { return busy; }
        set { busy = value; t.Enabled = value; if (!value) { angle = 0; pulse = 0; } Invalidate(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float r = Math.Min(Width, Height) / 2f - 0.5f;
        float scale = busy ? 0.86f + 0.14f * pulse : 1f;
        if (Spark != null)
        {
            GraphicsState st = g.Save();
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TranslateTransform(Width / 2f, Height / 2f);
            g.RotateTransform(angle);
            float rr = r * scale;
            g.DrawImage(Spark, -rr, -rr, rr * 2, rr * 2);
            g.Restore(st);
        }
        else DrawMark(g, Width / 2f, Height / 2f, (r - 1) * scale, angle, Theme.Accent, Math.Max(1.7f, r * 0.2f));
    }

    public static void DrawMark(Graphics g, float cx, float cy, float r, float angle, Color c, float width)
    {
        GraphicsState st = g.Save();
        g.TranslateTransform(cx, cy);
        g.RotateTransform(angle);
        using (Pen p = new Pen(c, width))
        {
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4;
                float len = (i % 2 == 0) ? r : r * 0.68f;
                float inner = r * 0.16f;
                g.DrawLine(p, (float)(Math.Cos(a) * inner), (float)(Math.Sin(a) * inner),
                              (float)(Math.Cos(a) * len), (float)(Math.Sin(a) * len));
            }
        }
        g.Restore(st);
    }
}

// ============================================================ botao "pilula" discreto
class Chip : Control
{
    public bool Caret;
    public Color Fg = Theme.Soft;
    public string Tip;
    public Action<Graphics, RectangleF, Color> Glyph;
    bool active, hover, press;
    ToolTip tt;

    public Chip(string text)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Text = text;
        Font = Theme.F(9.5f);
        BackColor = Theme.Bg;
        Cursor = Cursors.Hand;
        TabStop = false;
    }

    public bool Active { get { return active; } set { active = value; Invalidate(); } }

    public virtual string Display { get { return Text; } }

    public void FitWidth()
    {
        if (Glyph != null) { Width = Height; return; }
        Size sz = TextRenderer.MeasureText(Display, Font, new Size(999, 99), TextFormatFlags.NoPadding);
        Width = sz.Width + Theme.S(Caret ? 30 : 20);
        if (Parent != null) Parent.PerformLayout();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        hover = true; Invalidate(); base.OnMouseEnter(e);
        if (Tip != null) { if (tt == null) tt = new ToolTip(); tt.SetToolTip(this, Tip); }
    }
    protected override void OnMouseLeave(EventArgs e) { hover = false; press = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { press = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { press = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color bg = Color.Empty;
        if (active) bg = Theme.AccentBg;
        if (hover) bg = active ? Color.FromArgb(245, 222, 211) : Theme.Hover;
        if (press) bg = active ? Color.FromArgb(240, 210, 196) : Theme.Press;
        if (bg != Color.Empty)
            using (GraphicsPath p = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), Height / 2f))
            using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, p);

        Color fg = active ? Theme.Accent : (hover ? Theme.Ink : Fg);
        if (Glyph != null)
        {
            float s = Theme.S(15);
            Glyph(g, new RectangleF((Width - s) / 2f, (Height - s) / 2f, s, s), fg);
            return;
        }
        Rectangle tr = new Rectangle(Theme.S(10), 0, Width - Theme.S(Caret ? 24 : 20), Height);
        TextRenderer.DrawText(g, Display, Font, tr, fg, bg == Color.Empty ? BackColor : bg,
            TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        if (Caret)
        {
            float cx = Width - Theme.S(14), cy = Height / 2f + Theme.S(1);
            float s = Theme.S(3);
            using (Pen p = new Pen(fg, Math.Max(1.2f, Theme.Scale * 1.3f)))
            {
                p.StartCap = p.EndCap = LineCap.Round;
                g.DrawLines(p, new PointF[] { new PointF(cx - s, cy - s / 2), new PointF(cx, cy + s / 2), new PointF(cx + s, cy - s / 2) });
            }
        }
    }
}

// ============================================================ seletor (chip + menu claro)
class Picker : Chip
{
    readonly string[] items;
    readonly ContextMenuStrip menu;
    int selected = -1;
    public Func<string, string> Format;
    public event EventHandler SelectedIndexChanged;

    public Picker(string[] items) : base("")
    {
        this.items = items;
        Caret = true;
        menu = MakeMenu();
        for (int i = 0; i < items.Length; i++)
        {
            int idx = i;
            ToolStripMenuItem it = new ToolStripMenuItem(items[i]);
            it.Click += delegate { SelectedIndex = idx; };
            menu.Items.Add(it);
        }
        Click += delegate { ShowMenu(menu, this); };
        SelectedIndex = 0;
    }

    public override string Display
    {
        get { string s = selected >= 0 ? items[selected] : ""; return Format != null ? Format(s) : s; }
    }

    public int SelectedIndex
    {
        get { return selected; }
        set
        {
            if (value < 0 || value >= items.Length) return;
            bool changed = value != selected;
            selected = value;
            Text = Display;
            for (int i = 0; i < menu.Items.Count; i++) ((ToolStripMenuItem)menu.Items[i]).Checked = i == value;
            FitWidth();
            Invalidate();
            if (changed && SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
        }
    }

    public static ContextMenuStrip MakeMenu()
    {
        ContextMenuStrip m = new ContextMenuStrip();
        m.ShowImageMargin = false;
        m.ShowCheckMargin = true;
        m.BackColor = Color.White;
        m.ForeColor = Theme.Ink;
        m.Font = Theme.F(9.5f);
        m.Padding = new Padding(Theme.S(2), Theme.S(4), Theme.S(2), Theme.S(4));
        m.Renderer = new LightRenderer();
        m.Opened += delegate { QuickForm.MenuOpen = true; Native.Round(m.Handle, 3); };
        m.Closed += delegate { QuickForm.MenuOpen = false; };
        return m;
    }

    public static void ShowMenu(ContextMenuStrip m, Control under)
    {
        m.Show(under, new Point(0, under.Height + Theme.S(4)));
    }
}

class LightRenderer : ToolStripProfessionalRenderer
{
    public LightRenderer() : base(new LightColors()) { RoundedEdges = false; }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        Rectangle r = new Rectangle(Theme.S(4), 1, e.Item.Width - Theme.S(8), e.Item.Height - 2);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (GraphicsPath p = Theme.RoundRect(r, Theme.S(5)))
        using (SolidBrush b = new SolidBrush(Theme.Hover)) e.Graphics.FillPath(b, p);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        Rectangle r = e.ImageRectangle;
        float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, s = Theme.S(4);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (Pen p = new Pen(Theme.Accent, Math.Max(1.5f, Theme.Scale * 1.6f)))
        {
            p.StartCap = p.EndCap = LineCap.Round;
            e.Graphics.DrawLines(p, new PointF[] { new PointF(cx - s, cy), new PointF(cx - s / 3, cy + s * 0.7f), new PointF(cx + s, cy - s * 0.7f) });
        }
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? (e.TextFormat.HasFlag(TextFormatFlags.Right) ? Theme.Muted : Theme.Ink) : Theme.Muted;
        base.OnRenderItemText(e);
    }
}

class LightColors : ProfessionalColorTable
{
    public LightColors() { UseSystemColors = false; }
    public override Color ToolStripDropDownBackground { get { return Color.White; } }
    public override Color MenuBorder { get { return Theme.Line; } }
    public override Color MenuItemBorder { get { return Color.Transparent; } }
    public override Color MenuItemSelected { get { return Theme.Hover; } }
    public override Color SeparatorDark { get { return Theme.Line; } }
    public override Color SeparatorLight { get { return Color.White; } }
    public override Color CheckBackground { get { return Color.Transparent; } }
    public override Color CheckSelectedBackground { get { return Color.Transparent; } }
    public override Color CheckPressedBackground { get { return Color.Transparent; } }
    public override Color ImageMarginGradientBegin { get { return Color.White; } }
    public override Color ImageMarginGradientMiddle { get { return Color.White; } }
    public override Color ImageMarginGradientEnd { get { return Color.White; } }
}

// ============================================================ pilulas (nao bloqueiam cliques, nao aparecem em capturas)
class PillForm : Form
{
    readonly Spinner sp;
    string msg = "";
    bool rec;

    public PillForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Bg;
        Font = Theme.F(9.5f);
        DoubleBuffered = true;
        Opacity = 0.97;
        Height = Theme.S(38);
        sp = new Spinner();
        sp.BackColor = Theme.Bg;
        sp.Size = new Size(Theme.S(18), Theme.S(18));
        Controls.Add(sp);
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= 0x20 | 0x80000 | 0x08000000 | 0x80; // transparente p/ clique, layered, noactivate, toolwindow
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { Native.SetWindowDisplayAffinity(Handle, 0x11); } catch { }
    }

    // "usando o computador": topo, centralizada, com o logo girando
    public void ShowMsg(string m)
    {
        rec = false;
        msg = m;
        int w = TextRenderer.MeasureText(m, Font).Width + Theme.S(62);
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        SetBounds(wa.Left + (wa.Width - w) / 2, wa.Top + Theme.S(12), w, Theme.S(38));
        Place();
        sp.Visible = true;
        sp.Busy = true;
        if (!Visible) Show();
        Invalidate();
    }

    // "acompanhando": canto inferior direito, discreta, com um ponto
    public void ShowRec(string m)
    {
        rec = true;
        msg = m;
        int w = TextRenderer.MeasureText(m, Font).Width + Theme.S(50);
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        SetBounds(wa.Right - w - Theme.S(14), wa.Bottom - Theme.S(34) - Theme.S(14), w, Theme.S(34));
        Place();
        sp.Busy = false;
        sp.Visible = false;
        if (!Visible) Show();
        Invalidate();
    }

    void Place()
    {
        sp.Location = new Point(Theme.S(14), (Height - sp.Height) / 2);
        using (GraphicsPath p = Theme.RoundRect(new RectangleF(0, 0, Width, Height), Height / 2f)) Region = new Region(p);
    }

    public void HidePill()
    {
        sp.Busy = false;
        Hide();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (GraphicsPath p = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), (Height - 1) / 2f))
        using (Pen pen = new Pen(Theme.Line)) g.DrawPath(pen, p);
        int tx = Theme.S(40);
        if (rec)
        {
            float d = Theme.S(8);
            using (SolidBrush b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, Theme.S(16), (Height - d) / 2f, d, d);
            tx = Theme.S(32);
        }
        Rectangle tr = new Rectangle(tx, 0, Width - tx - Theme.S(10), Height);
        TextRenderer.DrawText(g, msg, Font, tr, Theme.Soft, Theme.Bg, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
    }
}

// ============================================================ settings (shortcut, language, startup)
class SettingsForm : Form
{
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

    readonly Label box, boxHint, err;
    readonly CheckBox chkStart;
    readonly ComboBox cmbLang;
    Hotkey pick;
    bool capturing;

    public SettingsForm(bool welcome)
    {
        Text = L.T("Fast Claude · Configurações", "Fast Claude · Settings");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = true;
        KeyPreview = true;
        BackColor = Theme.Bg;
        ForeColor = Theme.Ink;
        Font = Theme.F(10f);
        AutoScaleMode = AutoScaleMode.None;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        int pad = Theme.S(24), w = Theme.S(460), y = pad;
        pick = Hotkey.Parse(Cfg.Get("hotkey", "")) ?? Hotkey.Default;

        if (welcome)
        {
            Label h = MkLabel(L.T("Bem-vindo ao Fast Claude", "Welcome to Fast Claude"), Theme.FSemi(14f), Theme.Ink, pad, y, w - 2 * pad);
            y += h.Height + Theme.S(6);
            Label sub = MkLabel(L.T("Escolha o atalho que abre a janelinha de qualquer lugar. Dá para mudar depois pelo ícone na bandeja ou com /config.",
                                    "Pick the shortcut that opens the quick window from anywhere. You can change it later from the tray icon or with /settings."),
                                Theme.F(10f), Theme.Soft, pad, y, w - 2 * pad);
            y += sub.Height + Theme.S(18);
        }

        Label l1 = MkLabel(L.T("Atalho para abrir", "Shortcut to open"), Theme.FSemi(10f), Theme.Ink, pad, y, w - 2 * pad);
        y += l1.Height + Theme.S(6);

        box = new Label();
        box.AutoSize = false;
        box.TextAlign = ContentAlignment.MiddleCenter;
        box.Font = Theme.FSemi(12f);
        box.BackColor = Color.White;
        box.ForeColor = Theme.Ink;
        box.Cursor = Cursors.Hand;
        box.SetBounds(pad, y, w - 2 * pad, Theme.S(44));
        box.Paint += delegate (object s, PaintEventArgs e)
        {
            using (Pen p = new Pen(capturing ? Theme.Accent : Theme.Line, capturing ? 2 : 1))
                e.Graphics.DrawRectangle(p, 0, 0, box.Width - 1, box.Height - 1);
        };
        box.Click += delegate { StartCapture(); };
        Controls.Add(box);
        y += box.Height + Theme.S(6);

        boxHint = MkLabel("", Theme.F(9f), Theme.Muted, pad, y, w - 2 * pad);
        y += Theme.S(20);

        Button bCop = MkButton(L.T("Usar a tecla Copilot", "Use the Copilot key"), false);
        bCop.SetBounds(pad, y, Theme.S(190), Theme.S(32));
        bCop.Click += delegate { capturing = false; pick = Hotkey.Parse("copilot"); Refresh2(); };
        Button bDef = MkButton(L.T("Padrão (Ctrl+Alt+Space)", "Default (Ctrl+Alt+Space)"), false);
        bDef.SetBounds(pad + Theme.S(198), y, Theme.S(200), Theme.S(32));
        bDef.Click += delegate { capturing = false; pick = Hotkey.Default; Refresh2(); };
        y += Theme.S(32) + Theme.S(8);

        err = MkLabel("", Theme.F(9f), Theme.Err, pad, y, w - 2 * pad);
        y += Theme.S(24);

        Label l2 = MkLabel(L.T("Idioma", "Language"), Theme.FSemi(10f), Theme.Ink, pad, y + Theme.S(4), Theme.S(120));
        cmbLang = new ComboBox();
        cmbLang.DropDownStyle = ComboBoxStyle.DropDownList;
        cmbLang.Items.AddRange(new object[] { L.T("Automático (Windows)", "Automatic (Windows)"), "Português (Brasil)", "English" });
        string lang = Cfg.Get("lang", "auto");
        cmbLang.SelectedIndex = lang == "pt" ? 1 : lang == "en" ? 2 : 0;
        cmbLang.SetBounds(pad + Theme.S(130), y, w - 2 * pad - Theme.S(130), Theme.S(28));
        Controls.Add(cmbLang);
        y += Theme.S(40);

        chkStart = new CheckBox();
        chkStart.Text = L.T("Iniciar com o Windows", "Start with Windows");
        chkStart.AutoSize = true;
        chkStart.Location = new Point(pad, y);
        chkStart.Checked = Autostart.IsOn();
        Controls.Add(chkStart);
        y += Theme.S(34);

        bool found = Cli.Exe != null || Cli.Find();
        Label cli = MkLabel(found ? L.T("Claude Code encontrado: ", "Claude Code found: ") + Cli.Exe : Cli.Missing,
                            Theme.F(9f), found ? Theme.Muted : Theme.Err, pad, y, w - 2 * pad);
        y += cli.Height + Theme.S(18);

        Button ok = MkButton(L.T("Salvar", "Save"), true);
        ok.SetBounds(w - pad - Theme.S(110), y, Theme.S(110), Theme.S(34));
        ok.Click += delegate { Save(); };
        Button cancel = MkButton(L.T("Cancelar", "Cancel"), false);
        cancel.SetBounds(w - pad - Theme.S(228), y, Theme.S(110), Theme.S(34));
        cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
        AcceptButton = null;
        CancelButton = null;
        y += Theme.S(34) + pad;

        ClientSize = new Size(w, y);
        Refresh2();
    }

    Label MkLabel(string t, Font f, Color c, int x, int y, int w)
    {
        Label l = new Label();
        l.Text = t; l.Font = f; l.ForeColor = c; l.BackColor = Theme.Bg;
        l.AutoSize = false;
        Size sz = TextRenderer.MeasureText(t.Length > 0 ? t : "X", f, new Size(w, 9999), TextFormatFlags.WordBreak);
        l.SetBounds(x, y, w, sz.Height + 2);
        Controls.Add(l);
        return l;
    }

    Button MkButton(string t, bool primary)
    {
        Button b = new Button();
        b.Text = t;
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderColor = primary ? Theme.Accent : Theme.Line;
        b.BackColor = primary ? Theme.Accent : Color.White;
        b.ForeColor = primary ? Color.White : Theme.Ink;
        b.Font = Theme.F(9.5f);
        b.Cursor = Cursors.Hand;
        b.TabStop = false;
        Controls.Add(b);
        return b;
    }

    void StartCapture()
    {
        capturing = true;
        err.Text = "";
        Refresh2();
    }

    void Refresh2()
    {
        box.Text = capturing ? L.T("Pressione as teclas…", "Press the keys…") : pick.Display;
        box.ForeColor = capturing ? Theme.Accent : Theme.Ink;
        boxHint.Text = capturing ? L.T("Use Ctrl, Alt, Shift ou Win com outra tecla · Esc cancela", "Use Ctrl, Alt, Shift or Win with another key · Esc cancels")
                                 : L.T("Clique na caixa para gravar um atalho novo", "Click the box to record a new shortcut");
        box.Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!capturing)
        {
            if (keyData == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        Keys k = keyData & Keys.KeyCode;
        if (k == Keys.Escape && (keyData & Keys.Modifiers) == 0) { capturing = false; Refresh2(); return true; }
        if (k == Keys.ControlKey || k == Keys.ShiftKey || k == Keys.Menu || k == Keys.LWin || k == Keys.RWin) return true;
        uint mods = 0;
        if ((keyData & Keys.Control) != 0) mods |= Hotkey.CTRL;
        if ((keyData & Keys.Alt) != 0) mods |= Hotkey.ALT;
        if ((keyData & Keys.Shift) != 0) mods |= Hotkey.SHIFT;
        if ((GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0) mods |= Hotkey.WIN;
        if (k == Keys.F23 && (mods & Hotkey.WIN) != 0) { pick = Hotkey.Parse("copilot"); capturing = false; Refresh2(); return true; }
        bool fkey = k >= Keys.F1 && k <= Keys.F24;
        if (mods == 0 && !fkey)
        {
            err.Text = L.T("Combine com Ctrl, Alt, Shift ou Win (teclas F1–F24 podem ir sozinhas).", "Combine it with Ctrl, Alt, Shift or Win (F1–F24 keys can be used alone).");
            return true;
        }
        Hotkey h = new Hotkey();
        h.Mods = mods; h.Key = k;
        pick = h;
        capturing = false;
        err.Text = "";
        Refresh2();
        return true;
    }

    void Save()
    {
        if (!pick.Copilot)
        {
            // check the combination is free before keeping it
            bool free = Native.RegisterHotKey(Handle, 0xBEEF, pick.Mods | 0x4000, (uint)pick.Key);
            if (free) Native.UnregisterHotKey(Handle, 0xBEEF);
            else
            {
                err.Text = L.T(pick.Display + " já está em uso pelo Windows ou por outro programa. Escolha outro.",
                               pick.Display + " is already used by Windows or another program. Pick another one.");
                return;
            }
        }
        Cfg.Set("hotkey", pick.ToString());
        Cfg.Set("lang", cmbLang.SelectedIndex == 1 ? "pt" : cmbLang.SelectedIndex == 2 ? "en" : "auto");
        Cfg.Set("autostart", chkStart.Checked ? "1" : "0");
        Cfg.Save();
        Autostart.Set(chkStart.Checked);
        DialogResult = DialogResult.OK;
        Close();
    }
}

// starts with Windows (Run key) and a scheduled task that reopens Fast Claude within 10 minutes if it was closed
// or killed (e.g. when Windows restarts the shell after updates). "--startup" never pops the window.
static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Task = "FastClaude";

    static string Cmd { get { return "\"" + Application.ExecutablePath + "\" --startup"; } }

    public static bool IsOn()
    {
        try
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue("FastClaude") != null;
        }
        catch { return false; }
    }

    public static void Set(bool on)
    {
        try
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue("FastClaude", Cmd);
                else if (k.GetValue("FastClaude") != null) k.DeleteValue("FastClaude");
            }
        }
        catch (Exception ex) { Log.W("autostart run: " + ex.Message); }
        // the task is created in the background so it never slows down startup
        Thread t = new Thread(delegate ()
        {
            if (on)
            {
                // XML so the task also runs on battery and has no time limit (schtasks defaults: AC only, 72 h)
                string xml = Path.Combine(Path.GetTempPath(), "fastclaude-task.xml");
                try
                {
                    File.WriteAllText(xml, TaskXml(), Encoding.Unicode);
                    SchTasks("/Create /F /TN " + Task + " /XML \"" + xml + "\"");
                }
                finally { try { File.Delete(xml); } catch { } }
            }
            else SchTasks("/Delete /F /TN " + Task);
        });
        t.IsBackground = true;
        t.Start();
    }

    static string X(string s) { return System.Security.SecurityElement.Escape(s); }

    public static string TaskXml()
    {
        string start = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
            "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
            "  <RegistrationInfo><Description>Keeps Fast Claude running (reopens it if it was closed).</Description></RegistrationInfo>\r\n" +
            "  <Triggers><TimeTrigger><Repetition><Interval>PT10M</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition>" +
            "<StartBoundary>" + start + "</StartBoundary><Enabled>true</Enabled></TimeTrigger></Triggers>\r\n" +
            "  <Principals><Principal id=\"Author\"><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>\r\n" +
            "  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>" +
            "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
            "<AllowHardTerminate>true</AllowHardTerminate><StartWhenAvailable>true</StartWhenAvailable>" +
            "<RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable><IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>" +
            "<AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>true</Hidden><RunOnlyIfIdle>false</RunOnlyIfIdle>" +
            "<WakeToRun>false</WakeToRun><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>7</Priority></Settings>\r\n" +
            "  <Actions Context=\"Author\"><Exec><Command>" + X(Application.ExecutablePath) + "</Command><Arguments>--startup</Arguments></Exec></Actions>\r\n" +
            "</Task>\r\n";
    }

    static void SchTasks(string args)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", args);
            psi.CreateNoWindow = true; psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            Process p = Process.Start(psi);
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit(15000);
            if (p.ExitCode != 0 && args.StartsWith("/Create")) Log.W("autostart task: " + err.Trim());
        }
        catch (Exception ex) { Log.W("autostart task: " + ex.Message); }
    }
}
