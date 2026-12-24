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
using Microsoft.Win32;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace WinBobLite
{
    static class NativeServices
    {
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        public static extern uint GetClipboardSequenceNumber();

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        public static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        [DllImport("user32.dll")]
        public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern uint RegisterWindowMessage(string lpString);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

        [DllImport("user32.dll")]
        public static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public const int WM_HOTKEY = 0x0312;
        public const int WM_NCLBUTTONDOWN = 0x00A1;
        public const int HTCAPTION = 2;
        public const int VK_LBUTTON = 0x01;
        public const int VK_RBUTTON = 0x02;

        const uint MOD_ALT = 0x0001;
        const uint MOD_CONTROL = 0x0002;
        const uint MOD_SHIFT = 0x0004;
        const uint MOD_WIN = 0x0008;
        const uint MOD_NOREPEAT = 0x4000;

        const int INPUT_KEYBOARD = 1;
        const uint KEYEVENTF_KEYUP = 0x0002;
        const ushort VK_CONTROL = 0x11, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3;
        const ushort VK_MENU = 0x12, VK_LMENU = 0xA4, VK_RMENU = 0xA5;
        const ushort VK_SHIFT = 0x10, VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1;
        const ushort VK_LWIN = 0x5B, VK_RWIN = 0x5C;
        const ushort VK_ESCAPE = 0x1B, VK_C = 0x43, VK_MENU_MASK = 0xE8;

        static readonly object _ocrLock = new object();
        static OcrEngine _ocrEngine = null;
        static bool _ocrInitAttempted = false;
        static readonly Regex _cjkSpaceRegex = new Regex(@"(?<=[\u4e00-\u9fa5])\s+(?=[\u4e00-\u9fa5])", RegexOptions.Compiled);
        static readonly Regex _multiSpaceRegex = new Regex(@"\s+", RegexOptions.Compiled);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT { public int type; public InputUnion u; }

        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        public struct HARDWAREINPUT { public uint uMsg; public ushort wParamL, wParamH; }

        public static void ApplyRoundedWindow(Form form, int radiusPx)
        {
            if (form == null || form.IsDisposed || !form.IsHandleCreated) return;
            try
            {
                // Win11 DWM smooth rounded corners + drop shadow
                int pref = 2; // DWMWCP_ROUND
                int hr = DwmSetWindowAttribute(form.Handle, 33, ref pref, sizeof(int));
                if (hr == 0) return;
            }
            catch { }

            // Win10 fallback clean rounded region
            try
            {
                IntPtr rgn = CreateRoundRectRgn(0, 0, form.Width + 1, form.Height + 1, radiusPx * 2, radiusPx * 2);
                SetWindowRgn(form.Handle, rgn, true);
            }
            catch { }
        }

        public static bool ParseHotkey(string combo, out uint modifiers, out uint vk)
        {
            modifiers = MOD_NOREPEAT;
            vk = 0;
            if (string.IsNullOrWhiteSpace(combo)) return false;
            string[] parts = combo.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            string mainKey = "";
            foreach (var raw in parts)
            {
                string p = raw.Trim();
                string low = p.ToLowerInvariant();
                if (low == "ctrl" || low == "control" || low == "commandorcontrol") modifiers |= MOD_CONTROL;
                else if (low == "alt") modifiers |= MOD_ALT;
                else if (low == "shift") modifiers |= MOD_SHIFT;
                else if (low == "meta" || low == "super" || low == "win") modifiers |= MOD_WIN;
                else mainKey = p;
            }
            if (string.IsNullOrEmpty(mainKey)) return false;
            string u = mainKey.ToUpperInvariant();
            if (u.Length == 1 && u[0] >= 'A' && u[0] <= 'Z') { vk = u[0]; return true; }
            if (u.Length == 1 && u[0] >= '0' && u[0] <= '9') { vk = u[0]; return true; }
            if (u.StartsWith("F") && u.Length >= 2)
            {
                int fn;
                if (int.TryParse(u.Substring(1), out fn) && fn >= 1 && fn <= 12) { vk = (uint)(0x70 + fn - 1); return true; }
            }
            switch (u)
            {
                case "`": case "~": vk = 0xC0; return true;
                case "-": vk = 0xBD; return true;
                case "=": vk = 0xBB; return true;
                case "[": vk = 0xDB; return true;
                case "]": vk = 0xDD; return true;
                case "\\": vk = 0xDC; return true;
                case ";": vk = 0xBA; return true;
                case "'": vk = 0xDE; return true;
                case ",": vk = 0xBC; return true;
                case ".": vk = 0xBE; return true;
                case "/": vk = 0xBF; return true;
                case "SPACE": vk = 0x20; return true;
                case "TAB": vk = 0x09; return true;
                case "UP": vk = 0x26; return true;
                case "DOWN": vk = 0x28; return true;
                case "LEFT": vk = 0x25; return true;
                case "RIGHT": vk = 0x27; return true;
                default: return false;
            }
        }

        public static bool IsPressed(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        static INPUT MakeKey(ushort vk, bool keyUp)
        {
            INPUT inp = new INPUT();
            inp.type = INPUT_KEYBOARD;
            inp.u.ki.wVk = vk;
            inp.u.ki.wScan = (ushort)MapVirtualKey(vk, 0);
            inp.u.ki.dwFlags = keyUp ? KEYEVENTF_KEYUP : 0;
            return inp;
        }

        static bool WaitForModifiersRelease(int maxMs)
        {
            ushort[] mods = { VK_MENU, VK_LMENU, VK_RMENU, VK_SHIFT, VK_LSHIFT, VK_RSHIFT, VK_LWIN, VK_RWIN, VK_CONTROL, VK_LCONTROL, VK_RCONTROL };
            int waited = 0;
            while (waited < maxMs)
            {
                bool anyDown = false;
                foreach (ushort vk in mods) { if (IsPressed(vk)) { anyDown = true; break; } }
                if (!anyDown) return true;
                Thread.Sleep(10);
                waited += 10;
            }
            return false;
        }

        static string StaGetClipboardText()
        {
            string text = "";
            Exception err = null;
            Thread t = new Thread(() =>
            {
                for (int i = 0; i < 6; i++)
                {
                    try
                    {
                        if (Clipboard.ContainsText(TextDataFormat.UnicodeText))
                            text = Clipboard.GetText(TextDataFormat.UnicodeText);
                        return;
                    }
                    catch (Exception ex) { err = ex; Thread.Sleep(10); }
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(400);
            return text ?? "";
        }

        static void StaSetClipboardText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            Thread t = new Thread(() =>
            {
                for (int i = 0; i < 4; i++)
                {
                    try { Clipboard.SetText(text, TextDataFormat.UnicodeText); return; }
                    catch { Thread.Sleep(10); }
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(400);
        }

        public static Bitmap StaGetClipboardImage()
        {
            Bitmap bmp = null;
            Thread t = new Thread(() =>
            {
                for (int i = 0; i < 4; i++)
                {
                    try
                    {
                        if (Clipboard.ContainsImage())
                        {
                            using (Image img = Clipboard.GetImage())
                            {
                                if (img != null) bmp = new Bitmap(img);
                            }
                        }
                        return;
                    }
                    catch { Thread.Sleep(10); }
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(600);
            return bmp;
        }

        static void SendSafeCtrlC()
        {
            try
            {
                SendInput(1, new[] { MakeKey(VK_LCONTROL, false) }, Marshal.SizeOf(typeof(INPUT)));
                Thread.Sleep(18);
                SendInput(2, new[] { MakeKey(VK_C, false), MakeKey(VK_C, true) }, Marshal.SizeOf(typeof(INPUT)));
                Thread.Sleep(18);
            }
            finally
            {
                SendInput(1, new[] { MakeKey(VK_LCONTROL, true) }, Marshal.SizeOf(typeof(INPUT)));
            }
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

        public static string GrabSelectionText()
        {
            IntPtr fg = GetForegroundWindow();
            var clsSb = new StringBuilder(128);
            if (fg != IntPtr.Zero) GetClassName(fg, clsSb, clsSb.Capacity);
            string fgClass = clsSb.ToString();

            bool altWasDown = IsPressed(VK_MENU) || IsPressed(VK_LMENU) || IsPressed(VK_RMENU);
            if (altWasDown)
            {
                SendInput(2, new[] { MakeKey(VK_MENU_MASK, false), MakeKey(VK_MENU_MASK, true) }, Marshal.SizeOf(typeof(INPUT)));
            }

            string prevText = StaGetClipboardText();
            bool hadText = !string.IsNullOrEmpty(prevText);
            uint seqBefore = GetClipboardSequenceNumber();

            if (!WaitForModifiersRelease(1000)) return "";
            Thread.Sleep(25);

            SendSafeCtrlC();
            bool changed = WaitClipboardChange(seqBefore, 22);

            if (!changed && fgClass.StartsWith("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase))
            {
                SendInput(2, new[] { MakeKey(VK_ESCAPE, false), MakeKey(VK_ESCAPE, true) }, Marshal.SizeOf(typeof(INPUT)));
                Thread.Sleep(35);
                SendSafeCtrlC();
                changed = WaitClipboardChange(seqBefore, 22);
            }

            string selected = changed ? StaGetClipboardText() : "";
            if (changed && hadText && selected != prevText)
            {
                StaSetClipboardText(prevText);
            }
            return selected ?? "";
        }

        // =========================================================
        // Pre-Warmed Native WinRT OCR (~15-35ms!)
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
                        if (langs != null && langs.Count > 0) _ocrEngine = OcrEngine.TryCreateFromLanguage(langs[0]);
                    }
                }
                catch { _ocrEngine = null; }
                return _ocrEngine;
            }
        }

        public static void WarmupOcrAsync()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    OcrEngine engine = EnsureOcrEngine();
                    if (engine == null) return;
                    byte[] blank = new byte[32 * 32 * 4];
                    for (int i = 0; i < blank.Length; i++) blank[i] = 255;
                    IBuffer ibuf;
                    using (var w = new DataWriter()) { w.WriteBytes(blank); ibuf = w.DetachBuffer(); }
                    using (var soft = SoftwareBitmap.CreateCopyFromBuffer(ibuf, BitmapPixelFormat.Bgra8, 32, 32, BitmapAlphaMode.Premultiplied))
                    {
                        var op = engine.RecognizeAsync(soft);
                        if (op.Status == AsyncStatus.Started)
                        {
                            using (var ev = new ManualResetEventSlim(false))
                            {
                                op.Completed = delegate { ev.Set(); };
                                if (op.Status == AsyncStatus.Started) ev.Wait(10000);
                            }
                        }
                        op.GetResults();
                    }
                }
                catch { }
            });
        }

        public static Dictionary<string, object> RecognizeBitmap(Bitmap rawBmp)
        {
            var sw = Stopwatch.StartNew();
            OcrEngine engine = EnsureOcrEngine();
            if (engine == null)
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "error", "当前 Windows 系统未安装可用的 OCR 语言包，请在系统设置中安装语言包或切换为 AI 视觉 OCR。" }
                };
            }

            Bitmap workBmp = rawBmp;
            bool ownsWork = false;
            try
            {
                if (rawBmp.Height < 52 && rawBmp.Width < 1200)
                {
                    int nw = Math.Min(2400, rawBmp.Width * 2);
                    int nh = Math.Min(2400, rawBmp.Height * 2);
                    var scaled = new Bitmap(nw, nh, PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(scaled))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(rawBmp, 0, 0, nw, nh);
                    }
                    workBmp = scaled;
                    ownsWork = true;
                }
                else if (rawBmp.PixelFormat != PixelFormat.Format32bppArgb)
                {
                    var conv = new Bitmap(rawBmp.Width, rawBmp.Height, PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(conv)) g.DrawImage(rawBmp, 0, 0, rawBmp.Width, rawBmp.Height);
                    workBmp = conv;
                    ownsWork = true;
                }

                int width = workBmp.Width;
                int height = workBmp.Height;
                int stride = width * 4;
                byte[] pixels = new byte[stride * height];
                BitmapData data = workBmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    if (data.Stride == stride) Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                    else
                    {
                        for (int row = 0; row < height; row++)
                        {
                            Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + row * data.Stride), pixels, row * stride, stride);
                        }
                    }
                }
                finally { workBmp.UnlockBits(data); }

                for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

                IBuffer ibuf;
                using (var writer = new DataWriter()) { writer.WriteBytes(pixels); ibuf = writer.DetachBuffer(); }

                OcrResult result;
                using (var soft = SoftwareBitmap.CreateCopyFromBuffer(ibuf, BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied))
                {
                    var op = engine.RecognizeAsync(soft);
                    if (op.Status == AsyncStatus.Started)
                    {
                        using (var ev = new ManualResetEventSlim(false))
                        {
                            op.Completed = delegate { ev.Set(); };
                            if (op.Status == AsyncStatus.Started) ev.Wait(15000);
                        }
                    }
                    result = op.GetResults();
                }

                var lines = new List<string>();
                if (result != null && result.Lines != null)
                {
                    foreach (OcrLine line in result.Lines)
                    {
                        string t = _multiSpaceRegex.Replace(line.Text ?? "", " ").Trim();
                        t = _cjkSpaceRegex.Replace(t, "");
                        if (t.Length > 0) lines.Add(t);
                    }
                }

                sw.Stop();
                string langTag = engine.RecognizerLanguage != null ? engine.RecognizerLanguage.LanguageTag : "系统默认";
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "mode", "local" },
                    { "engine", "Windows 本地离线 OCR (" + langTag + ")" },
                    { "text", string.Join("\n", lines.ToArray()).Trim() },
                    { "latencyMs", (int)sw.ElapsedMilliseconds }
                };
            }
            finally
            {
                if (ownsWork && workBmp != null) workBmp.Dispose();
            }
        }

        public static string BitmapToDataUrl(Bitmap bmp)
        {
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
            }
        }

        public static Bitmap DataUrlToBitmap(string dataUrl)
        {
            if (string.IsNullOrWhiteSpace(dataUrl)) return null;
            string b64 = dataUrl;
            int idx = dataUrl.IndexOf("base64,", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0) b64 = dataUrl.Substring(idx + 7);
            byte[] bytes = Convert.FromBase64String(b64);
            using (var ms = new MemoryStream(bytes))
            using (var tmp = Image.FromStream(ms))
            {
                return new Bitmap(tmp);
            }
        }

        public static bool GetAutoStart()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    if (key == null) return false;
                    object val = key.GetValue("WinBob");
                    return val != null && !string.IsNullOrWhiteSpace(Convert.ToString(val));
                }
            }
            catch { return false; }
        }

        public static void SetAutoStart(bool enable)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return;
                    if (enable) key.SetValue("WinBob", "\"" + Application.ExecutablePath + "\"");
                    else key.DeleteValue("WinBob", false);
                }
            }
            catch { }
        }
    }

    // Zero-latency in-memory full-screen drag-to-select screenshot overlay!
    class SnipForm : Form
    {
        private readonly Bitmap _screenBmp;
        private Point _startPt;
        private Rectangle _selRect;
        private bool _dragging = false;
        public Bitmap CroppedResult { get; private set; }

        public SnipForm(Bitmap screenBmp, Rectangle virtualBounds)
        {
            _screenBmp = screenBmp;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = virtualBounds;
            TopMost = true;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            Cursor = Cursors.Cross;
            KeyPreview = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
            base.OnKeyDown(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; Close(); return; }
            if (e.Button != MouseButtons.Left) return;
            _dragging = true;
            _startPt = e.Location;
            _selRect = new Rectangle(e.X, e.Y, 0, 0);
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!_dragging) return;
            int x = Math.Min(_startPt.X, e.X);
            int y = Math.Min(_startPt.Y, e.Y);
            int w = Math.Abs(e.X - _startPt.X);
            int h = Math.Abs(e.Y - _startPt.Y);
            _selRect = new Rectangle(x, y, w, h);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            if (_selRect.Width < 8 || _selRect.Height < 8)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                return;
            }
            int cx = Math.Max(0, Math.Min(_selRect.X, _screenBmp.Width - 1));
            int cy = Math.Max(0, Math.Min(_selRect.Y, _screenBmp.Height - 1));
            int cw = Math.Max(1, Math.Min(_selRect.Width, _screenBmp.Width - cx));
            int ch = Math.Max(1, Math.Min(_selRect.Height, _screenBmp.Height - cy));
            CroppedResult = _screenBmp.Clone(new Rectangle(cx, cy, cw, ch), PixelFormat.Format32bppArgb);
            DialogResult = DialogResult.OK;
            Close();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.DrawImageUnscaled(_screenBmp, 0, 0);
            using (var dim = new SolidBrush(Color.FromArgb(105, 10, 15, 28)))
            {
                if (_dragging && _selRect.Width > 0 && _selRect.Height > 0)
                {
                    Region r = new Region(ClientRectangle);
                    r.Exclude(_selRect);
                    g.FillRegion(dim, r);
                    r.Dispose();
                    using (var pen = new Pen(Color.FromArgb(56, 189, 248), 2f))
                    {
                        g.DrawRectangle(pen, _selRect);
                    }
                }
                else
                {
                    g.FillRectangle(dim, ClientRectangle);
                }
            }

            string hint = (_dragging && _selRect.Width > 0)
                ? (_selRect.Width + " × " + _selRect.Height + " px · 松开立即识别翻译")
                : "拖动鼠标框选要 OCR 翻译的区域 · 按 Esc 或右键取消";

            using (var font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold))
            {
                SizeF sz = g.MeasureString(hint, font);
                float bx = (ClientSize.Width - sz.Width - 26) / 2f;
                float by = 18f;
                var pillRect = new RectangleF(bx, by, sz.Width + 26, sz.Height + 12);
                using (var bg = new SolidBrush(Color.FromArgb(215, 15, 23, 42)))
                using (var fg = new SolidBrush(Color.FromArgb(248, 250, 252)))
                {
                    g.FillRectangle(bg, pillRect);
                    g.DrawString(hint, font, fg, bx + 13, by + 6);
                }
            }
        }
    }
}
