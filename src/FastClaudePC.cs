// FastClaudePC - stdio MCP server that lets Claude see the screen, click and type.
// Used by Fast Claude. Build: see build.ps1, or
// csc /target:exe /codepage:65001 /out:FastClaudePC.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll FastClaudePC.cs
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

static class PC
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint f, int dx, int dy, int data, UIntPtr extra);
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern short VkKeyScan(char ch);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CURSORINFO ci);
    [DllImport("user32.dll")] static extern bool DrawIcon(IntPtr hdc, int x, int y, IntPtr icon);

    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public POINT pt; }

    static JavaScriptSerializer js;
    static StreamWriter outw;
    static Rectangle screen;
    static double sx = 1, sy = 1;
    static bool notified = false;
    const int MaxW = 1280;

    static void Main()
    {
        try { SetProcessDPIAware(); } catch { }
        js = new JavaScriptSerializer();
        js.MaxJsonLength = int.MaxValue;
        outw = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
        outw.AutoFlush = true;
        outw.NewLine = "\n";
        StreamReader inr = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        RefreshScreen();

        string line;
        while ((line = inr.ReadLine()) != null)
        {
            line = line.Trim();
            if (line.Length == 0) continue;
            Dictionary<string, object> msg;
            try { msg = js.Deserialize<Dictionary<string, object>>(line); } catch { continue; }
            object id;
            bool hasId = msg.TryGetValue("id", out id) && id != null;
            object mo;
            string method = msg.TryGetValue("method", out mo) ? mo as string : null;
            if (method == null) continue;
            object po;
            Dictionary<string, object> prm = msg.TryGetValue("params", out po) ? po as Dictionary<string, object> : null;

            try
            {
                object result;
                if (method == "initialize")
                {
                    object pv;
                    string ver = prm != null && prm.TryGetValue("protocolVersion", out pv) && pv != null ? pv.ToString() : "2025-06-18";
                    result = D("protocolVersion", ver,
                               "capabilities", D("tools", D()),
                               "serverInfo", D("name", "pc", "version", "1.0"));
                }
                else if (method == "tools/list") result = D("tools", ToolList());
                else if (method == "tools/call") result = CallTool(prm);
                else if (method == "ping") result = D();
                else
                {
                    if (hasId) Send(D("jsonrpc", "2.0", "id", id, "error", D("code", -32601, "message", "Method not found")));
                    continue;
                }
                if (hasId) Send(D("jsonrpc", "2.0", "id", id, "result", result));
            }
            catch (Exception ex)
            {
                if (hasId) Send(D("jsonrpc", "2.0", "id", id, "error", D("code", -32603, "message", ex.Message)));
            }
        }
    }

    static void Send(object o) { outw.WriteLine(js.Serialize(o)); }

    static Dictionary<string, object> D(params object[] kv)
    {
        Dictionary<string, object> d = new Dictionary<string, object>();
        for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
        return d;
    }

    // ---------------- ferramentas ----------------
    static object Num(string desc) { return D("type", "integer", "description", desc); }
    static object Txt(string desc) { return D("type", "string", "description", desc); }

    static object Tool(string name, string desc, Dictionary<string, object> props, string[] req)
    {
        return D("name", name, "description", desc,
                 "inputSchema", D("type", "object", "properties", props, "required", req));
    }

    static List<object> ToolList()
    {
        List<object> t = new List<object>();
        t.Add(Tool("screenshot",
            "Takes a screenshot of the user's screen (the Fast Claude window is not in it). The other tools use this image's pixel coordinates.",
            D(), new string[0]));
        t.Add(Tool("click",
            "Clicks a point on the screen. Only use it when the user asked for an action on the computer. Returns a fresh screenshot.",
            D("x", Num("x in pixels of the last screenshot"), "y", Num("y in pixels of the last screenshot"),
              "button", D("type", "string", "enum", new string[] { "left", "right", "middle" }, "description", "button (default left)"),
              "double", D("type", "boolean", "description", "double click")),
            new string[] { "x", "y" }));
        t.Add(Tool("type",
            "Types text into the focused field (click the field first). Never use it for passwords or card details. Returns a fresh screenshot.",
            D("text", Txt("text to type; \\n becomes Enter")), new string[] { "text" }));
        t.Add(Tool("key",
            "Presses a key or shortcut, for example: enter, esc, tab, ctrl+c, ctrl+v, alt+tab, win, win+r, ctrl+shift+t, f5, up, pagedown. Returns a fresh screenshot.",
            D("keys", Txt("key or shortcut joined with +"), "repeat", Num("how many times (default 1)")), new string[] { "keys" }));
        t.Add(Tool("scroll",
            "Scrolls over a point. Returns a fresh screenshot.",
            D("x", Num("x"), "y", Num("y"),
              "direction", D("type", "string", "enum", new string[] { "up", "down", "left", "right" }),
              "amount", Num("how many steps (default 3)")),
            new string[] { "x", "y", "direction" }));
        t.Add(Tool("drag",
            "Drags with the left button from one point to another. Returns a fresh screenshot.",
            D("x", Num("start x"), "y", Num("start y"), "to_x", Num("end x"), "to_y", Num("end y")),
            new string[] { "x", "y", "to_x", "to_y" }));
        t.Add(Tool("move",
            "Moves the mouse without clicking (for hover menus). Returns a fresh screenshot.",
            D("x", Num("x"), "y", Num("y")), new string[] { "x", "y" }));
        t.Add(Tool("wait",
            "Waits a few seconds (something loading) and returns a fresh screenshot.",
            D("seconds", D("type", "number", "description", "seconds, up to 10")), new string[] { "seconds" }));
        return t;
    }

    static int shotNo = 0;
    static string DataDir()
    {
        string d = Environment.GetEnvironmentVariable("FAST_CLAUDE_DATA");
        return string.IsNullOrEmpty(d) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FastClaude") : d;
    }
    static void Log(string s)
    {
        try
        {
            string f = Path.Combine(DataDir(), "log.txt");
            File.AppendAllText(f, DateTime.Now.ToString("HH:mm:ss.fff") + "  [pc] " + s + "\r\n");
        }
        catch { }
    }

    static Dictionary<string, object> CallTool(Dictionary<string, object> prm)
    {
        string name = prm != null && prm.ContainsKey("name") ? prm["name"].ToString() : "";
        Dictionary<string, object> a = prm != null && prm.ContainsKey("arguments") ? prm["arguments"] as Dictionary<string, object> : null;
        if (a == null) a = new Dictionary<string, object>();
        Log(name + " " + js.Serialize(a));

        try
        {
            string done;
            switch (name)
            {
                case "screenshot":
                    return Result(false, null, true);
                case "click":
                    {
                        BeforeAction();
                        Point p = Map(I(a, "x"), I(a, "y"));
                        string btn = S(a, "button", "left");
                        bool dbl = B(a, "double");
                        Click(p, btn, dbl);
                        done = (dbl ? "Clique duplo" : "Clique") + (btn != "left" ? " (" + btn + ")" : "") + " em " + I(a, "x") + "," + I(a, "y") + ".";
                        break;
                    }
                case "type":
                    {
                        BeforeAction();
                        string text = S(a, "text", "");
                        TypeText(text);
                        done = "Digitado: " + (text.Length > 80 ? text.Substring(0, 80) + "…" : text);
                        break;
                    }
                case "key":
                    {
                        BeforeAction();
                        string keys = S(a, "keys", "");
                        int rep = Math.Max(1, Math.Min(50, a.ContainsKey("repeat") ? I(a, "repeat") : 1));
                        for (int i = 0; i < rep; i++) { PressCombo(keys); Thread.Sleep(40); }
                        done = "Tecla: " + keys + (rep > 1 ? " x" + rep : "");
                        break;
                    }
                case "scroll":
                    {
                        BeforeAction();
                        Point p = Map(I(a, "x"), I(a, "y"));
                        string dir = S(a, "direction", "down");
                        int amt = Math.Max(1, Math.Min(30, a.ContainsKey("amount") ? I(a, "amount") : 3));
                        SetCursorPos(p.X, p.Y); Thread.Sleep(30);
                        if (dir == "up" || dir == "down") mouse_event(0x0800, 0, 0, (dir == "up" ? 120 : -120) * amt, UIntPtr.Zero);
                        else mouse_event(0x01000, 0, 0, (dir == "right" ? 120 : -120) * amt, UIntPtr.Zero);
                        done = "Rolou " + dir + " " + amt + "x.";
                        break;
                    }
                case "drag":
                    {
                        BeforeAction();
                        Point p1 = Map(I(a, "x"), I(a, "y"));
                        Point p2 = Map(I(a, "to_x"), I(a, "to_y"));
                        SetCursorPos(p1.X, p1.Y); Thread.Sleep(40);
                        mouse_event(0x2, 0, 0, 0, UIntPtr.Zero); Thread.Sleep(60);
                        for (int i = 1; i <= 20; i++)
                        {
                            SetCursorPos(p1.X + (p2.X - p1.X) * i / 20, p1.Y + (p2.Y - p1.Y) * i / 20);
                            Thread.Sleep(12);
                        }
                        Thread.Sleep(60);
                        mouse_event(0x4, 0, 0, 0, UIntPtr.Zero);
                        done = "Arrastou.";
                        break;
                    }
                case "move":
                    {
                        Point p = Map(I(a, "x"), I(a, "y"));
                        SetCursorPos(p.X, p.Y);
                        done = "Mouse movido.";
                        break;
                    }
                case "wait":
                    {
                        double s = 1;
                        if (a.ContainsKey("seconds")) double.TryParse(a["seconds"].ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out s);
                        Thread.Sleep((int)(Math.Max(0.1, Math.Min(10, s)) * 1000));
                        done = "Esperou.";
                        break;
                    }
                default:
                    return Result(true, "Ferramenta desconhecida: " + name, false);
            }
            Thread.Sleep(450); // deixa a tela reagir
            Log("ok: " + done + " | foco agora: " + ForegroundName());
            return Result(false, done, true);
        }
        catch (Exception ex)
        {
            return Result(true, "Erro: " + ex.Message, false);
        }
    }

    static Dictionary<string, object> Result(bool isError, string text, bool withShot)
    {
        List<object> content = new List<object>();
        if (withShot)
        {
            string data = Shot();
            content.Add(D("type", "text", "text", (text != null ? text + " " : "") + "Captura " + ImgW + "x" + ImgH + ":"));
            content.Add(D("type", "image", "data", data, "mimeType", "image/jpeg"));
        }
        else content.Add(D("type", "text", "text", text ?? ""));
        return D("content", content, "isError", isError);
    }

    // ---------------- tela ----------------
    static int ImgW, ImgH;

    static void RefreshScreen()
    {
        screen = Screen.PrimaryScreen.Bounds;
        ImgW = Math.Min(MaxW, screen.Width);
        ImgH = (int)Math.Round(screen.Height * (double)ImgW / screen.Width);
        sx = (double)screen.Width / ImgW;
        sy = (double)screen.Height / ImgH;
    }

    static string Shot()
    {
        RefreshScreen();
        using (Bitmap full = new Bitmap(screen.Width, screen.Height, PixelFormat.Format24bppRgb))
        {
            using (Graphics g = Graphics.FromImage(full))
            {
                g.CopyFromScreen(screen.Left, screen.Top, 0, 0, screen.Size);
                try
                {
                    CURSORINFO ci = new CURSORINFO();
                    ci.cbSize = Marshal.SizeOf(typeof(CURSORINFO));
                    if (GetCursorInfo(ref ci) && ci.flags == 1)
                    {
                        IntPtr hdc = g.GetHdc();
                        DrawIcon(hdc, ci.pt.x - screen.Left, ci.pt.y - screen.Top, ci.hCursor);
                        g.ReleaseHdc(hdc);
                    }
                }
                catch { }
            }
            using (Bitmap small = new Bitmap(ImgW, ImgH, PixelFormat.Format24bppRgb))
            {
                using (Graphics g2 = Graphics.FromImage(small))
                {
                    g2.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g2.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g2.DrawImage(full, 0, 0, ImgW, ImgH);
                }
                using (MemoryStream ms = new MemoryStream())
                {
                    ImageCodecInfo jpg = null;
                    foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders()) if (c.MimeType == "image/jpeg") jpg = c;
                    EncoderParameters ep = new EncoderParameters(1);
                    ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 82L);
                    small.Save(ms, jpg, ep);
                    byte[] bytes = ms.ToArray();
                    // guarda as ultimas capturas para conferir o que o Claude viu
                    try
                    {
                        string dir = Path.Combine(DataDir(), "tmp\\screenshots");
                        Directory.CreateDirectory(dir);
                        File.WriteAllBytes(Path.Combine(dir, "shot_" + (shotNo++ % 10) + ".jpg"), bytes);
                    }
                    catch { }
                    return Convert.ToBase64String(bytes);
                }
            }
        }
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
    static string ForegroundName()
    {
        try
        {
            uint p;
            GetWindowThreadProcessId(GetForegroundWindow(), out p);
            return System.Diagnostics.Process.GetProcessById((int)p).ProcessName;
        }
        catch { return "?"; }
    }

    static Point Map(int x, int y)
    {
        x = Math.Max(0, Math.Min(ImgW - 1, x));
        y = Math.Max(0, Math.Min(ImgH - 1, y));
        return new Point(screen.Left + (int)Math.Round(x * sx), screen.Top + (int)Math.Round(y * sy));
    }

    // tells Fast Claude to turn into the pill and give focus back to the previous app
    static void BeforeAction()
    {
        if (notified) return;
        notified = true;
        string h = Environment.GetEnvironmentVariable("FAST_CLAUDE_HWND");
        long v;
        if (h != null && long.TryParse(h, out v) && v != 0)
        {
            IntPtr r;
            SendMessageTimeout(new IntPtr(v), 0x8007, IntPtr.Zero, IntPtr.Zero, 2, 1500, out r);
            Thread.Sleep(180);
        }
    }

    // ---------------- mouse ----------------
    static void Click(Point p, string btn, bool dbl)
    {
        uint down = 0x2, up = 0x4;
        if (btn == "right") { down = 0x8; up = 0x10; }
        else if (btn == "middle") { down = 0x20; up = 0x40; }
        SetCursorPos(p.X, p.Y);
        Thread.Sleep(40);
        for (int i = 0; i < (dbl ? 2 : 1); i++)
        {
            mouse_event(down, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(30);
            mouse_event(up, 0, 0, 0, UIntPtr.Zero);
            if (dbl) Thread.Sleep(60);
        }
    }

    // ---------------- teclado ----------------
    static readonly Dictionary<string, int> Names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        {"ctrl",0x11},{"control",0x11},{"alt",0x12},{"shift",0x10},{"win",0x5B},{"windows",0x5B},{"super",0x5B},{"cmd",0x5B},{"meta",0x5B},
        {"enter",0x0D},{"return",0x0D},{"esc",0x1B},{"escape",0x1B},{"tab",0x09},{"space",0x20},{"backspace",0x08},
        {"delete",0x2E},{"del",0x2E},{"insert",0x2D},{"home",0x24},{"end",0x23},{"pageup",0x21},{"pagedown",0x22},
        {"up",0x26},{"down",0x28},{"left",0x25},{"right",0x27},{"printscreen",0x2C},{"capslock",0x14},{"menu",0x5D},{"apps",0x5D},
        {"volumeup",0xAF},{"volumedown",0xAE},{"mute",0xAD},{"playpause",0xB3},{"plus",0xBB},{"minus",0xBD}
    };
    static readonly HashSet<int> Extended = new HashSet<int> { 0x2D, 0x2E, 0x24, 0x23, 0x21, 0x22, 0x25, 0x26, 0x27, 0x28, 0x5B, 0x5D };

    static void KeyEvent(int vk, bool up)
    {
        INPUT[] inp = new INPUT[1];
        inp[0].type = 1;
        inp[0].u.ki.wVk = (ushort)vk;
        inp[0].u.ki.dwFlags = (uint)((up ? 2 : 0) | (Extended.Contains(vk) ? 1 : 0));
        SendInput(1, inp, Marshal.SizeOf(typeof(INPUT)));
    }

    static void UnicodeChar(char ch)
    {
        INPUT[] inp = new INPUT[2];
        inp[0].type = 1; inp[0].u.ki.wScan = ch; inp[0].u.ki.dwFlags = 4;
        inp[1].type = 1; inp[1].u.ki.wScan = ch; inp[1].u.ki.dwFlags = 4 | 2;
        SendInput(2, inp, Marshal.SizeOf(typeof(INPUT)));
    }

    static void TypeText(string text)
    {
        foreach (char ch in text)
        {
            if (ch == '\r') continue;
            if (ch == '\n') { KeyEvent(0x0D, false); KeyEvent(0x0D, true); }
            else if (ch == '\t') { KeyEvent(0x09, false); KeyEvent(0x09, true); }
            else UnicodeChar(ch);
            Thread.Sleep(6);
        }
    }

    static void PressCombo(string combo)
    {
        List<int> keys = new List<int>();
        bool needShift = false;
        foreach (string raw in combo.Split('+'))
        {
            string k = raw.Trim();
            if (k.Length == 0) continue;
            int vk;
            if (Names.TryGetValue(k, out vk)) { keys.Add(vk); continue; }
            if ((k[0] == 'f' || k[0] == 'F') && k.Length > 1)
            {
                int n;
                if (int.TryParse(k.Substring(1), out n) && n >= 1 && n <= 24) { keys.Add(0x70 + n - 1); continue; }
            }
            if (k.Length == 1)
            {
                short s = VkKeyScan(k[0]);
                if (s == -1) throw new Exception("tecla desconhecida: " + k);
                keys.Add(s & 0xFF);
                if ((s & 0x100) != 0 && char.IsLetter(k[0]) == false) needShift = true;
                continue;
            }
            throw new Exception("tecla desconhecida: " + k);
        }
        if (needShift && !keys.Contains(0x10)) keys.Insert(0, 0x10);
        foreach (int vk in keys) { KeyEvent(vk, false); Thread.Sleep(15); }
        for (int i = keys.Count - 1; i >= 0; i--) { KeyEvent(keys[i], true); Thread.Sleep(10); }
    }

    // ---------------- args ----------------
    static int I(Dictionary<string, object> a, string k)
    {
        object v;
        if (!a.TryGetValue(k, out v) || v == null) throw new Exception("falta o parâmetro " + k);
        return (int)Math.Round(Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture));
    }
    static string S(Dictionary<string, object> a, string k, string def)
    {
        object v;
        return a.TryGetValue(k, out v) && v != null ? v.ToString() : def;
    }
    static bool B(Dictionary<string, object> a, string k)
    {
        object v;
        return a.TryGetValue(k, out v) && v is bool && (bool)v;
    }
}
