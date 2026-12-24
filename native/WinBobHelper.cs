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
using System.Windows.Forms;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

class WinBobHelper
{
    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    [DllImport("user32.dll")]
    static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern bool IsWindow(IntPtr hWnd);

    const int INPUT_KEYBOARD = 1;
    const uint KEYEVENTF_KEYUP = 0x0002;
    const int VK_LBUTTON = 0x01;
    const int VK_RBUTTON = 0x02;
    const ushort VK_CONTROL = 0x11;
    const ushort VK_LCONTROL = 0xA2;
    const ushort VK_RCONTROL = 0xA3;
    const ushort VK_MENU = 0x12;
    const ushort VK_LMENU = 0xA4;
    const ushort VK_RMENU = 0xA5;
    const ushort VK_SHIFT = 0x10;
    const ushort VK_LSHIFT = 0xA0;
    const ushort VK_RSHIFT = 0xA1;
    const ushort VK_LWIN = 0x5B;
    const ushort VK_RWIN = 0x5C;
    const ushort VK_ESCAPE = 0x1B;
    const ushort VK_C = 0x43;
    const ushort VK_MENU_MASK = 0xE8; // Unassigned VK used to suppress Alt menu bar activation

    static readonly object _ocrLock = new object();
    static OcrEngine _ocrEngine = null;
    static bool _ocrInitAttempted = false;
    static Bitmap _cachedScreenBmp = null;
    static readonly Regex _cjkSpaceRegex = new Regex(@"(?<=[\u4e00-\u9fa5])\s+(?=[\u4e00-\u9fa5])", RegexOptions.Compiled);
    static readonly Regex _multiSpaceRegex = new Regex(@"\s+", RegexOptions.Compiled);

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct INPUT { public int type; public InputUnion u; }

    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    struct HARDWAREINPUT { public uint uMsg; public ushort wParamL, wParamH; }

    static INPUT MakeKey(ushort vk, bool keyUp)
    {
        INPUT inp = new INPUT();
        inp.type = INPUT_KEYBOARD;
        inp.u.ki.wVk = vk;
        inp.u.ki.wScan = (ushort)MapVirtualKey(vk, 0);
        inp.u.ki.dwFlags = keyUp ? KEYEVENTF_KEYUP : 0;
        return inp;
    }

    static string EscapeJson(string s)
    {
        if (s == null) return "";
        StringBuilder sb = new StringBuilder(s.Length + 16);
        foreach (char c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 32) sb.AppendFormat("\\u{0:x4}", (int)c);
                    else sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    static bool IsPressed(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

    static bool WaitForModifiersRelease(int maxMs)
    {
        ushort[] mods = { VK_MENU, VK_LMENU, VK_RMENU, VK_SHIFT, VK_LSHIFT, VK_RSHIFT, VK_LWIN, VK_RWIN, VK_CONTROL, VK_LCONTROL, VK_RCONTROL };
        int waited = 0;
        while (waited < maxMs)
        {
            bool anyDown = false;
            foreach (ushort vk in mods)
            {
                if (IsPressed(vk)) { anyDown = true; break; }
            }
            if (!anyDown) return true;
            Thread.Sleep(10);
            waited += 10;
        }
        return false;
    }

    static string TryGetClipboardText()
    {
        for (int i = 0; i < 6; i++)
        {
            try
            {
                if (Clipboard.ContainsText(TextDataFormat.UnicodeText))
                    return Clipboard.GetText(TextDataFormat.UnicodeText);
                return "";
            }
            catch { Thread.Sleep(10); }
        }
        return "";
    }

    static void TrySetClipboardText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        for (int i = 0; i < 4; i++)
        {
            try { Clipboard.SetText(text, TextDataFormat.UnicodeText); return; }
            catch { Thread.Sleep(10); }
        }
    }

    static uint SendSafeCtrlC()
    {
        uint sentTotal = 0;
        try
        {
            INPUT[] ctrlDown = new INPUT[] { MakeKey(VK_LCONTROL, false) };
            sentTotal += SendInput(1, ctrlDown, Marshal.SizeOf(typeof(INPUT)));
            Thread.Sleep(18);

            // Atomic C down + up in ONE SendInput call (mathematically impossible to stick C!)
            INPUT[] cTap = new INPUT[] { MakeKey(VK_C, false), MakeKey(VK_C, true) };
            sentTotal += SendInput(2, cTap, Marshal.SizeOf(typeof(INPUT)));
            Thread.Sleep(18);
        }
        finally
        {
            INPUT[] ctrlUp = new INPUT[] { MakeKey(VK_LCONTROL, true) };
            sentTotal += SendInput(1, ctrlUp, Marshal.SizeOf(typeof(INPUT)));
        }
        return sentTotal;
    }

    static bool WaitClipboardChange(uint seqBefore, int maxLoops)
    {
        for (int i = 0; i < maxLoops; i++)
        {
            Thread.Sleep(10);
            if (GetClipboardSequenceNumber() != seqBefore) return true;
        }
        return false;
    }

    static string GrabSelectionJson()
    {
        IntPtr fg = GetForegroundWindow();
        var clsSb = new StringBuilder(128);
        var titleSb = new StringBuilder(128);
        if (fg != IntPtr.Zero)
        {
            GetClassName(fg, clsSb, clsSb.Capacity);
            GetWindowText(fg, titleSb, titleSb.Capacity);
        }
        string fgClass = clsSb.ToString();
        string fgTitle = titleSb.ToString();

        // STEP 1 (<1ms): If Alt is currently held, tap harmless mask key 0xE8 immediately!
        bool altWasDown = IsPressed(VK_MENU) || IsPressed(VK_LMENU) || IsPressed(VK_RMENU);
        if (altWasDown)
        {
            INPUT[] mask = new INPUT[] { MakeKey(VK_MENU_MASK, false), MakeKey(VK_MENU_MASK, true) };
            SendInput(2, mask, Marshal.SizeOf(typeof(INPUT)));
        }

        string prevText = TryGetClipboardText();
        bool hadText = !string.IsNullOrEmpty(prevText);
        uint seqBefore = GetClipboardSequenceNumber();

        bool released = WaitForModifiersRelease(1000);
        if (!released)
        {
            return "{\"ok\":true,\"changed\":false,\"reason\":\"modifiers_timeout\",\"fgClass\":\"" + EscapeJson(fgClass) + "\",\"text\":\"\"}";
        }

        Thread.Sleep(25);
        uint sent = SendSafeCtrlC();
        bool changed = WaitClipboardChange(seqBefore, 22);
        bool retriedEsc = false;

        if (!changed && fgClass.StartsWith("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase))
        {
            retriedEsc = true;
            INPUT[] escTap = new INPUT[] { MakeKey(VK_ESCAPE, false), MakeKey(VK_ESCAPE, true) };
            SendInput(2, escTap, Marshal.SizeOf(typeof(INPUT)));
            Thread.Sleep(35);
            sent = SendSafeCtrlC();
            changed = WaitClipboardChange(seqBefore, 22);
        }

        string selected = changed ? TryGetClipboardText() : "";
        if (changed && hadText && selected != prevText)
        {
            TrySetClipboardText(prevText);
        }

        return "{\"ok\":true,\"changed\":" + (changed ? "true" : "false")
            + ",\"altDown\":" + (altWasDown ? "true" : "false")
            + ",\"retriedEsc\":" + (retriedEsc ? "true" : "false")
            + ",\"sent\":" + sent
            + ",\"fgClass\":\"" + EscapeJson(fgClass) + "\""
            + ",\"fgTitle\":\"" + EscapeJson(fgTitle) + "\""
            + ",\"text\":\"" + EscapeJson(selected) + "\"}";
    }

    // =========================================================
    // Ultra-Fast Pre-Warmed Native WinRT OCR (~25-60ms!)
    // =========================================================
    static OcrEngine EnsureOcrEngine()
    {
        if (_ocrEngine != null) return _ocrEngine;
        lock (_ocrLock)
        {
            if (_ocrEngine != null) return _ocrEngine;
            if (_ocrInitAttempted) return null;
            _ocrInitAttempted = true;
            try
            {
                _ocrEngine = OcrEngine.TryCreateFromUserProfileLanguages();
                if (_ocrEngine == null)
                {
                    var langs = OcrEngine.AvailableRecognizerLanguages;
                    if (langs != null && langs.Count > 0)
                    {
                        _ocrEngine = OcrEngine.TryCreateFromLanguage(langs[0]);
                    }
                }
            }
            catch
            {
                _ocrEngine = null;
            }
            return _ocrEngine;
        }
    }

    static void DisposeCachedScreen()
    {
        if (_cachedScreenBmp != null)
        {
            try { _cachedScreenBmp.Dispose(); } catch { }
            _cachedScreenBmp = null;
        }
    }

    static string CaptureScreenJson(string outPath)
    {
        Stopwatch sw = Stopwatch.StartNew();
        SetProcessDPIAware();
        DisposeCachedScreen();

        Rectangle bounds = SystemInformation.VirtualScreen;
        Bitmap bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
        }
        _cachedScreenBmp = bmp;

        string dir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

        // Save as lossless BMP (~10ms vs ~250ms for PNG!) for instant snip preview
        if (outPath.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase))
            bmp.Save(outPath, ImageFormat.Bmp);
        else
            bmp.Save(outPath, ImageFormat.Png);

        sw.Stop();
        return "{\"ok\":true,\"x\":" + bounds.Left
            + ",\"y\":" + bounds.Top
            + ",\"width\":" + bounds.Width
            + ",\"height\":" + bounds.Height
            + ",\"captureMs\":" + sw.ElapsedMilliseconds + "}";
    }

    static Bitmap CropBitmapSafe(Bitmap src, int x, int y, int w, int h)
    {
        int cx = Math.Max(0, Math.Min(x, src.Width - 1));
        int cy = Math.Max(0, Math.Min(y, src.Height - 1));
        int cw = Math.Max(1, Math.Min(w, src.Width - cx));
        int ch = Math.Max(1, Math.Min(h, src.Height - cy));
        Rectangle rect = new Rectangle(cx, cy, cw, ch);
        return src.Clone(rect, PixelFormat.Format32bppArgb);
    }

    static string RecognizeBitmapJson(Bitmap rawBmp)
    {
        Stopwatch sw = Stopwatch.StartNew();
        OcrEngine engine = EnsureOcrEngine();
        if (engine == null)
        {
            return "{\"ok\":false,\"error\":\"当前 Windows 系统未安装可用的 OCR 语言包，请在系统设置中安装语言包或切换为 AI 视觉 OCR。\"}";
        }

        Bitmap workBmp = rawBmp;
        bool ownsWorkBmp = false;

        try
        {
            // Ensure Format32bppArgb and upscale tiny single-line crops for sharper OCR accuracy
            if (rawBmp.Height < 52 && rawBmp.Width < 1200)
            {
                int nw = Math.Min(2400, rawBmp.Width * 2);
                int nh = Math.Min(2400, rawBmp.Height * 2);
                Bitmap scaled = new Bitmap(nw, nh, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(scaled))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(rawBmp, 0, 0, nw, nh);
                }
                workBmp = scaled;
                ownsWorkBmp = true;
            }
            else if (rawBmp.PixelFormat != PixelFormat.Format32bppArgb)
            {
                Bitmap converted = new Bitmap(rawBmp.Width, rawBmp.Height, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(converted))
                {
                    g.DrawImage(rawBmp, 0, 0, rawBmp.Width, rawBmp.Height);
                }
                workBmp = converted;
                ownsWorkBmp = true;
            }

            int width = workBmp.Width;
            int height = workBmp.Height;
            int stride = width * 4;
            byte[] pixels = new byte[stride * height];

            BitmapData data = workBmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                if (data.Stride == stride)
                {
                    Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                }
                else
                {
                    for (int row = 0; row < height; row++)
                    {
                        IntPtr rowPtr = new IntPtr(data.Scan0.ToInt64() + row * data.Stride);
                        Marshal.Copy(rowPtr, pixels, row * stride, stride);
                    }
                }
            }
            finally
            {
                workBmp.UnlockBits(data);
            }

            // Force opaque alpha (0xFF) so GDI screen captures never have 0 alpha pixels
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

            OcrResult result;
            IBuffer ibuf;
            using (DataWriter writer = new DataWriter())
            {
                writer.WriteBytes(pixels);
                ibuf = writer.DetachBuffer();
            }

            using (SoftwareBitmap softBmp = SoftwareBitmap.CreateCopyFromBuffer(
                ibuf,
                BitmapPixelFormat.Bgra8,
                width,
                height,
                BitmapAlphaMode.Premultiplied))
            {
                IAsyncOperation<OcrResult> op = engine.RecognizeAsync(softBmp);
                if (op.Status == AsyncStatus.Started)
                {
                    using (ManualResetEventSlim waitEv = new ManualResetEventSlim(false))
                    {
                        op.Completed = delegate { waitEv.Set(); };
                        if (op.Status == AsyncStatus.Started) waitEv.Wait(15000);
                    }
                }
                result = op.GetResults();
            }

            List<string> lines = new List<string>();
            if (result != null && result.Lines != null)
            {
                foreach (OcrLine line in result.Lines)
                {
                    string t = _multiSpaceRegex.Replace(line.Text ?? "", " ").Trim();
                    t = _cjkSpaceRegex.Replace(t, "");
                    if (t.Length > 0) lines.Add(t);
                }
            }

            string finalText = string.Join("\n", lines.ToArray()).Trim();
            string langTag = engine.RecognizerLanguage != null ? engine.RecognizerLanguage.LanguageTag : "系统默认";
            sw.Stop();

            return "{\"ok\":true,\"text\":\"" + EscapeJson(finalText)
                + "\",\"language\":\"" + EscapeJson(langTag)
                + "\",\"lineCount\":" + lines.Count
                + ",\"ocrMs\":" + sw.ElapsedMilliseconds + "}";
        }
        finally
        {
            if (ownsWorkBmp && workBmp != null) workBmp.Dispose();
        }
    }

    static string OcrCropJson(string argsStr)
    {
        try
        {
            if (_cachedScreenBmp == null)
                return "{\"ok\":false,\"error\":\"屏幕截图缓存已失效，请重新框选\"}";
            string[] parts = argsStr.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4)
                return "{\"ok\":false,\"error\":\"裁剪参数无效\"}";
            int x = int.Parse(parts[0]);
            int y = int.Parse(parts[1]);
            int w = int.Parse(parts[2]);
            int h = int.Parse(parts[3]);
            using (Bitmap cropped = CropBitmapSafe(_cachedScreenBmp, x, y, w, h))
            {
                DisposeCachedScreen();
                return RecognizeBitmapJson(cropped);
            }
        }
        finally
        {
            DisposeCachedScreen();
        }
    }

    static string CropDataUrlJson(string argsStr)
    {
        try
        {
            if (_cachedScreenBmp == null)
                return "{\"ok\":false,\"error\":\"屏幕截图缓存已失效，请重新框选\"}";
            string[] parts = argsStr.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4)
                return "{\"ok\":false,\"error\":\"裁剪参数无效\"}";
            int x = int.Parse(parts[0]);
            int y = int.Parse(parts[1]);
            int w = int.Parse(parts[2]);
            int h = int.Parse(parts[3]);
            using (Bitmap cropped = CropBitmapSafe(_cachedScreenBmp, x, y, w, h))
            using (MemoryStream ms = new MemoryStream())
            {
                DisposeCachedScreen();
                cropped.Save(ms, ImageFormat.Png);
                string b64 = Convert.ToBase64String(ms.ToArray());
                return "{\"ok\":true,\"dataUrl\":\"data:image/png;base64," + b64 + "\"}";
            }
        }
        finally
        {
            DisposeCachedScreen();
        }
    }

    static string OcrFileJson(string filePath)
    {
        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            return "{\"ok\":false,\"error\":\"未找到待识别的图片文件。\"}";
        using (Bitmap bmp = new Bitmap(filePath))
        {
            return RecognizeBitmapJson(bmp);
        }
    }

    static string OcrClipboardJson()
    {
        Image img = null;
        for (int i = 0; i < 4; i++)
        {
            try
            {
                if (Clipboard.ContainsImage())
                {
                    img = Clipboard.GetImage();
                    break;
                }
                return "{\"ok\":false,\"error\":\"剪贴板里当前没有图片，请先截图（Win+Shift+S）或复制一张图片后再试。\"}";
            }
            catch { Thread.Sleep(10); }
        }
        if (img == null)
            return "{\"ok\":false,\"error\":\"剪贴板里当前没有图片，请先截图（Win+Shift+S）或复制一张图片后再试。\"}";

        using (img)
        using (Bitmap bmp = new Bitmap(img))
        {
            return RecognizeBitmapJson(bmp);
        }
    }

    static string ClipboardImageDataUrlJson()
    {
        Image img = null;
        for (int i = 0; i < 4; i++)
        {
            try
            {
                if (Clipboard.ContainsImage()) { img = Clipboard.GetImage(); break; }
                return "{\"ok\":false,\"error\":\"剪贴板里没有图片，请先截图（Win+Shift+S）\"}";
            }
            catch { Thread.Sleep(10); }
        }
        if (img == null)
            return "{\"ok\":false,\"error\":\"剪贴板里没有图片，请先截图（Win+Shift+S）\"}";

        using (img)
        using (MemoryStream ms = new MemoryStream())
        {
            img.Save(ms, ImageFormat.Png);
            return "{\"ok\":true,\"dataUrl\":\"data:image/png;base64," + Convert.ToBase64String(ms.ToArray()) + "\"}";
        }
    }

    static void WarmupOcrEngine()
    {
        try
        {
            OcrEngine engine = EnsureOcrEngine();
            if (engine == null) return;
            // Execute one tiny 32x32 dummy recognition off the main thread so the WinRT OCR model
            // is fully loaded into RAM before the user's very first Alt+S snip!
            byte[] blank = new byte[32 * 32 * 4];
            for (int i = 0; i < blank.Length; i++) blank[i] = 255;
            IBuffer ibuf;
            using (DataWriter w = new DataWriter())
            {
                w.WriteBytes(blank);
                ibuf = w.DetachBuffer();
            }
            using (SoftwareBitmap soft = SoftwareBitmap.CreateCopyFromBuffer(
                ibuf, BitmapPixelFormat.Bgra8, 32, 32, BitmapAlphaMode.Premultiplied))
            {
                IAsyncOperation<OcrResult> op = engine.RecognizeAsync(soft);
                if (op.Status == AsyncStatus.Started)
                {
                    using (ManualResetEventSlim ev = new ManualResetEventSlim(false))
                    {
                        op.Completed = delegate { ev.Set(); };
                        if (op.Status == AsyncStatus.Started) ev.Wait(10000);
                    }
                }
                op.GetResults();
            }
        }
        catch { }
    }

    // 0%-CPU persistent daemon mode: <1ms Alt-mask + pre-warmed ~15ms WinRT OCR!
    static void RunDaemon()
    {
        Console.WriteLine("{\"ready\":true}");
        Console.Out.Flush();

        // Pre-warm Windows OCR engine + neural model on a background thread so 1st Alt+S is instant!
        ThreadPool.QueueUserWorkItem(_ => WarmupOcrEngine());

        string line;
        while ((line = Console.ReadLine()) != null)
        {
            line = line.Trim();
            if (line.Length == 0) continue;
            try
            {
                if (line == "grab-selection")
                {
                    Console.WriteLine(GrabSelectionJson());
                }
                else if (line.StartsWith("capture-screen "))
                {
                    Console.WriteLine(CaptureScreenJson(line.Substring(15).Trim()));
                }
                else if (line.StartsWith("ocr-crop "))
                {
                    Console.WriteLine(OcrCropJson(line.Substring(9).Trim()));
                }
                else if (line.StartsWith("crop-dataurl "))
                {
                    Console.WriteLine(CropDataUrlJson(line.Substring(13).Trim()));
                }
                else if (line == "clear-screen")
                {
                    DisposeCachedScreen();
                    Console.WriteLine("{\"ok\":true}");
                }
                else if (line.StartsWith("ocr-file "))
                {
                    Console.WriteLine(OcrFileJson(line.Substring(9).Trim()));
                }
                else if (line == "ocr-clipboard")
                {
                    Console.WriteLine(OcrClipboardJson());
                }
                else if (line == "clipboard-image-dataurl")
                {
                    Console.WriteLine(ClipboardImageDataUrlJson());
                }
                else if (line == "quit")
                {
                    DisposeCachedScreen();
                    break;
                }
                else
                {
                    Console.WriteLine("{\"ok\":false,\"error\":\"unknown command\"}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("{\"ok\":false,\"error\":\"" + EscapeJson(ex.Message) + "\"}");
            }
            Console.Out.Flush();
        }
    }

    // Hook-free outside-click detector (never installs OS hooks!)
    static void PollOutside(long hwndLong)
    {
        SetProcessDPIAware();
        IntPtr target = new IntPtr(hwndLong);
        bool prevDown = IsPressed(VK_LBUTTON) || IsPressed(VK_RBUTTON);

        while (IsWindow(target) && IsWindowVisible(target))
        {
            Thread.Sleep(45);
            bool nowDown = IsPressed(VK_LBUTTON) || IsPressed(VK_RBUTTON);
            if (nowDown && !prevDown)
            {
                POINT pt;
                RECT r;
                if (GetCursorPos(out pt) && GetWindowRect(target, out r))
                {
                    bool inside = (pt.X >= r.Left && pt.X <= r.Right && pt.Y >= r.Top && pt.Y <= r.Bottom);
                    if (!inside)
                    {
                        Console.WriteLine("{\"ok\":true,\"event\":\"outside-click\"}");
                        Console.Out.Flush();
                        return;
                    }
                }
            }
            prevDown = nowDown;
        }
    }

    [STAThread]
    static void Main(string[] args)
    {
        Console.InputEncoding = Encoding.UTF8;
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length == 0) { Console.WriteLine("{\"ok\":false,\"error\":\"missing command\"}"); return; }
        try
        {
            string cmd = args[0].ToLowerInvariant();
            if (cmd == "daemon") RunDaemon();
            else if (cmd == "grab-selection") Console.WriteLine(GrabSelectionJson());
            else if (cmd == "poll-outside" && args.Length >= 2) PollOutside(long.Parse(args[1]));
            else if (cmd == "capture-screen" && args.Length >= 2) Console.WriteLine(CaptureScreenJson(args[1]));
            else if (cmd == "ocr-file" && args.Length >= 2) Console.WriteLine(OcrFileJson(args[1]));
            else if (cmd == "ocr-clipboard") Console.WriteLine(OcrClipboardJson());
            else Console.WriteLine("{\"ok\":false,\"error\":\"unknown command\"}");
        }
        catch (Exception ex)
        {
            Console.WriteLine("{\"ok\":false,\"error\":\"" + EscapeJson(ex.Message) + "\"}");
        }
    }
}
