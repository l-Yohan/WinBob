using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace WinBobLite
{
    class MainForm : Form
    {
        public static readonly string APP_VERSION = LoadAppVersion();
        public const string RELEASES_URL = "https://github.com/l-Yohan/WinBob/releases";

        static string LoadAppVersion()
        {
            try
            {
                string p = Path.Combine(ConfigStore.AppDir, "version.txt");
                if (File.Exists(p)) return File.ReadAllText(p).Trim();
            }
            catch { }
            return "2.1.0";
        }

        const int HOTKEY_SELECTION = 9001;
        const int HOTKEY_SNIP = 9002;
        const int HOTKEY_TOGGLE = 9003;

        private readonly uint _wakeMsg;
        private WebView2 _webView;
        private NotifyIcon _tray;
        private bool _isPinned = false;
        private bool _isQuitting = false;
        private bool _webReady = false;
        private bool _isHotkeyBusy = false;
        private long _lastHotkeyAt = 0;
        private long _lastShownAt = 0;
        private int _activeTranslateReqId = 0;
        private Dictionary<string, object> _hotkeyStatus = new Dictionary<string, object>();

        private readonly System.Windows.Forms.Timer _revealTimer = new System.Windows.Forms.Timer();
        private readonly System.Windows.Forms.Timer _outsideTimer = new System.Windows.Forms.Timer();
        private bool _prevMouseDown = false;

        static readonly Dictionary<string, Size> SIZE_MAP = new Dictionary<string, Size>
        {
            { "compact", new Size(400, 560) },
            { "standard", new Size(454, 620) },
            { "wide", new Size(624, 648) }
        };

        public MainForm(uint wakeMsg)
        {
            _wakeMsg = wakeMsg;
            var cfg = ConfigStore.LoadConfig();
            var gen = JsonUtil.GetDict(cfg, "general");
            _isPinned = JsonUtil.GetBool(gen, "alwaysOnTop", false);
            Size dims = GetConfiguredSize(gen);

            Text = "WinBob";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Size = dims;
            MinimumSize = new Size(376, 420);
            TopMost = true;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(240, 245, 255);
            Opacity = 0;

            string iconPng = Path.Combine(ConfigStore.AppDir, "assets", "icon.png");
            if (File.Exists(iconPng))
            {
                try { using (var b = new Bitmap(iconPng)) Icon = Icon.FromHandle(b.GetHicon()); } catch { }
            }

            _webView = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Transparent };
            Controls.Add(_webView);

            _revealTimer.Interval = 24;
            _revealTimer.Tick += (s, e) =>
            {
                _revealTimer.Stop();
                if (!IsDisposed && Visible) Opacity = 1;
            };

            _outsideTimer.Interval = 45;
            _outsideTimer.Tick += OutsideTimer_Tick;

            SizeChanged += (s, e) => NativeServices.ApplyRoundedWindow(this, 16);
            Deactivate += (s, e) =>
            {
                if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - _lastShownAt < 180) return;
                if (!_isPinned && !_isQuitting && Visible) HidePopup();
            };
            FormClosing += (s, e) =>
            {
                if (!_isQuitting)
                {
                    e.Cancel = true;
                    HidePopup();
                }
            };

            CreateTray();
            Load += async (s, e) =>
            {
                NativeServices.ApplyRoundedWindow(this, 16);
                NativeServices.WarmupOcrAsync();
                RegisterGlobalHotkeys();
                await InitWebViewAsync();
            };
        }

        Size GetConfiguredSize(Dictionary<string, object> gen)
        {
            string sz = JsonUtil.GetStr(gen, "windowSize", "compact");
            return SIZE_MAP.ContainsKey(sz) ? SIZE_MAP[sz] : SIZE_MAP["compact"];
        }

        void OutsideTimer_Tick(object sender, EventArgs e)
        {
            if (_isPinned || _isQuitting || !Visible) { _outsideTimer.Stop(); return; }
            bool nowDown = NativeServices.IsPressed(NativeServices.VK_LBUTTON) || NativeServices.IsPressed(NativeServices.VK_RBUTTON);
            if (nowDown && !_prevMouseDown)
            {
                NativeServices.POINT pt;
                NativeServices.RECT r;
                if (NativeServices.GetCursorPos(out pt) && NativeServices.GetWindowRect(Handle, out r))
                {
                    bool inside = pt.X >= r.Left && pt.X <= r.Right && pt.Y >= r.Top && pt.Y <= r.Bottom;
                    if (!inside)
                    {
                        _outsideTimer.Stop();
                        HidePopup();
                        return;
                    }
                }
            }
            _prevMouseDown = nowDown;
        }

        void CreateTray()
        {
            _tray = new NotifyIcon
            {
                Text = "WinBob v" + APP_VERSION + " (Lite) — 极速液态玻璃翻译器",
                Visible = true
            };
            string trayPng = Path.Combine(ConfigStore.AppDir, "assets", "tray.png");
            if (!File.Exists(trayPng)) trayPng = Path.Combine(ConfigStore.AppDir, "assets", "icon.png");
            if (File.Exists(trayPng))
            {
                try { using (var b = new Bitmap(trayPng)) _tray.Icon = Icon.FromHandle(b.GetHicon()); } catch { }
            }
            if (_tray.Icon == null) _tray.Icon = SystemIcons.Application;

            _tray.MouseClick += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                if (Visible) HidePopup();
                else ShowPopup(false, true, true, null);
            };
            RebuildTrayMenu();
        }

        void RebuildTrayMenu()
        {
            var cfg = ConfigStore.LoadConfig();
            var sc = JsonUtil.GetDict(cfg, "shortcuts");
            string scFocus = JsonUtil.GetStr(sc, "focusInput", "Alt+A");
            string scSel = JsonUtil.GetStr(sc, "selectionTranslate", "Alt+1");
            string scOcr = JsonUtil.GetStr(sc, "ocrModal", "Alt+2");

            var menu = new ContextMenuStrip();
            menu.Items.Add("唤出 / 隐藏 WinBob (" + scFocus + ")", null, (s, e) => { if (Visible) HidePopup(); else ShowPopup(false, true, true, null); });
            menu.Items.Add("全局划词翻译 (" + scSel + ")", null, (s, e) => TriggerSelectionTranslate());
            menu.Items.Add("全局截图 OCR (" + scOcr + ")", null, (s, e) => TriggerSnipOcr());
            menu.Items.Add(new ToolStripSeparator());

            var pinItem = new ToolStripMenuItem("固定窗口（失焦不自动关闭）") { Checked = _isPinned };
            pinItem.Click += (s, e) =>
            {
                _isPinned = !_isPinned;
                ConfigStore.SaveConfig(new Dictionary<string, object> { { "general", new Dictionary<string, object> { { "alwaysOnTop", _isPinned } } } });
                SendQuickAction(new Dictionary<string, object> { { "type", "pin-sync" }, { "pinned", _isPinned } });
                if (_isPinned) _outsideTimer.Stop();
                else if (Visible) StartOutsideTimer();
                RebuildTrayMenu();
            };
            menu.Items.Add(pinItem);

            var autoItem = new ToolStripMenuItem("开机自动启动") { Checked = NativeServices.GetAutoStart() };
            autoItem.Click += (s, e) => { NativeServices.SetAutoStart(!autoItem.Checked); RebuildTrayMenu(); };
            menu.Items.Add(autoItem);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("版本 v" + APP_VERSION + " (Lite) · 检查更新 / 历史版本", null, (s, e) => OpenExternal(RELEASES_URL));
            menu.Items.Add("退出 WinBob", null, (s, e) => QuitApp());

            if (_tray.ContextMenuStrip != null) _tray.ContextMenuStrip.Dispose();
            _tray.ContextMenuStrip = menu;
        }

        void QuitApp()
        {
            _isQuitting = true;
            _outsideTimer.Stop();
            _revealTimer.Stop();
            UnregisterAllHotkeys();
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            Application.Exit();
        }

        void OpenExternal(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
            }
        }

        void UnregisterAllHotkeys()
        {
            if (!IsHandleCreated) return;
            NativeServices.UnregisterHotKey(Handle, HOTKEY_SELECTION);
            NativeServices.UnregisterHotKey(Handle, HOTKEY_SNIP);
            NativeServices.UnregisterHotKey(Handle, HOTKEY_TOGGLE);
        }

        void RegisterGlobalHotkeys()
        {
            UnregisterAllHotkeys();
            var cfg = ConfigStore.LoadConfig();
            var sc = JsonUtil.GetDict(cfg, "shortcuts");
            _hotkeyStatus = new Dictionary<string, object>();

            var items = new[] {
                Tuple.Create(HOTKEY_SELECTION, "selectionTranslate", JsonUtil.GetStr(sc, "selectionTranslate", "Alt+1")),
                Tuple.Create(HOTKEY_SNIP, "ocrModal", JsonUtil.GetStr(sc, "ocrModal", "Alt+2")),
                Tuple.Create(HOTKEY_TOGGLE, "focusInput", JsonUtil.GetStr(sc, "focusInput", "Alt+A"))
            };
            foreach (var it in items)
            {
                uint mod, vk;
                bool ok = NativeServices.ParseHotkey(it.Item3, out mod, out vk) && NativeServices.RegisterHotKey(Handle, it.Item1, mod, vk);
                _hotkeyStatus[it.Item2] = ok;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeServices.WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == HOTKEY_SELECTION) TriggerSelectionTranslate();
                else if (id == HOTKEY_SNIP) TriggerSnipOcr();
                else if (id == HOTKEY_TOGGLE)
                {
                    if (Visible && ContainsFocus) HidePopup();
                    else ShowPopup(true, true, true, null);
                }
                return;
            }
            if (m.Msg == _wakeMsg)
            {
                ShowPopup(false, true, true, null);
                return;
            }
            base.WndProc(ref m);
        }

        void StartOutsideTimer()
        {
            _prevMouseDown = NativeServices.IsPressed(NativeServices.VK_LBUTTON) || NativeServices.IsPressed(NativeServices.VK_RBUTTON);
            _outsideTimer.Start();
        }

        void ShowPopup(bool nearCursor, bool focusInput, bool clearFirst, string translateText)
        {
            if (InvokeRequired) { BeginInvoke((Action)(() => ShowPopup(nearCursor, focusInput, clearFirst, translateText))); return; }
            _revealTimer.Stop();
            _lastShownAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            bool alreadyVisible = Visible;

            if (nearCursor)
            {
                Point cur = Cursor.Position;
                Rectangle wa = Screen.FromPoint(cur).WorkingArea;
                int x = cur.X + 14;
                int y = cur.Y + 18;
                if (x + Width > wa.Right) x = Math.Max(wa.Left + 8, cur.X - Width - 14);
                if (y + Height > wa.Bottom) y = Math.Max(wa.Top + 8, wa.Bottom - Height - 10);
                Location = new Point(x, y);
            }
            else if (!alreadyVisible)
            {
                Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
                Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
            }

            if (!alreadyVisible)
            {
                Opacity = 0;
                Show();
                NativeServices.ApplyRoundedWindow(this, 16);
            }

            if (translateText != null)
                SendQuickAction(new Dictionary<string, object> { { "type", "translate-text" }, { "text", translateText } });
            else if (clearFirst)
                SendQuickAction(new Dictionary<string, object> { { "type", "clear-reset" } });

            if (focusInput)
                SendQuickAction(new Dictionary<string, object> { { "type", "focus-input" } });

            Activate();
            if (!alreadyVisible) _revealTimer.Start();
            else Opacity = 1;

            if (!_isPinned) StartOutsideTimer();
        }

        void HidePopup()
        {
            if (InvokeRequired) { BeginInvoke((Action)HidePopup); return; }
            _revealTimer.Stop();
            _outsideTimer.Stop();
            if (Visible)
            {
                Opacity = 0;
                Hide();
                SendQuickAction(new Dictionary<string, object> { { "type", "clear-reset" } });
            }
        }

        void TriggerSelectionTranslate()
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (_isHotkeyBusy || now - _lastHotkeyAt < 450) return;
            _isHotkeyBusy = true;
            _lastHotkeyAt = now;

            Task.Run(() =>
            {
                try
                {
                    string text = (NativeServices.GrabSelectionText() ?? "").Trim();
                    if (text.Length > 5000) text = text.Substring(0, 5000);
                    if (!string.IsNullOrEmpty(text))
                        ShowPopup(true, false, false, text);
                    else
                        ShowPopup(true, true, true, null);
                }
                catch
                {
                    ShowPopup(true, true, true, null);
                }
                finally
                {
                    _lastHotkeyAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    _isHotkeyBusy = false;
                }
            });
        }

        void TriggerSnipOcr()
        {
            if (_isHotkeyBusy) return;
            _isHotkeyBusy = true;
            try
            {
                bool wasVis = Visible;
                if (wasVis) { _outsideTimer.Stop(); Opacity = 0; Hide(); Thread.Sleep(25); }

                Rectangle bounds = SystemInformation.VirtualScreen;
                Bitmap screenBmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(screenBmp))
                {
                    g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
                }

                Bitmap cropped = null;
                using (screenBmp)
                using (var snip = new SnipForm(screenBmp, bounds))
                {
                    if (snip.ShowDialog() == DialogResult.OK) cropped = snip.CroppedResult;
                }

                if (cropped == null) return;

                var cfg = ConfigStore.LoadConfig();
                string mode = JsonUtil.GetStr(JsonUtil.GetDict(cfg, "general"), "ocrMode", "local");
                if (mode == "ai")
                {
                    string dataUrl;
                    using (cropped) dataUrl = NativeServices.BitmapToDataUrl(cropped);
                    ShowPopup(true, false, false, null);
                    SendQuickAction(new Dictionary<string, object> { { "type", "ocr-image" }, { "dataUrl", dataUrl } });
                    return;
                }

                Task.Run(() =>
                {
                    using (cropped)
                    {
                        var res = NativeServices.RecognizeBitmap(cropped);
                        string txt = JsonUtil.GetStr(res, "text").Trim();
                        if (JsonUtil.GetBool(res, "ok") && !string.IsNullOrEmpty(txt))
                        {
                            ShowPopup(true, false, false, txt);
                        }
                        else
                        {
                            ShowPopup(true, true, true, null);
                            SendQuickAction(new Dictionary<string, object> { { "type", "toast" }, { "message", JsonUtil.GetStr(res, "error", "未检测到文字") } });
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                ShowPopup(false, true, true, null);
                SendQuickAction(new Dictionary<string, object> { { "type", "toast" }, { "message", "截图失败: " + ex.Message } });
            }
            finally
            {
                _isHotkeyBusy = false;
            }
        }

        async Task InitWebViewAsync()
        {
            string userDataDir = Path.Combine(ConfigStore.DataDir, "userdata");
            Directory.CreateDirectory(userDataDir);
            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            await _webView.EnsureCoreWebView2Async(env);

            var core = _webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;

            string publicDir = Path.Combine(ConfigStore.AppDir, "public");
            core.SetVirtualHostNameToFolderMapping("app.winbob.local", publicDir, CoreWebView2HostResourceAccessKind.Allow);

            string bridgeScript = @"
(function(){
  const pending = new Map();
  let callSeq = 1;
  const transListeners = [];
  const actionListeners = [];

  window.chrome.webview.addEventListener('message', (ev) => {
    const msg = typeof ev.data === 'string' ? JSON.parse(ev.data) : ev.data;
    if (!msg) return;
    if (msg.kind === 'rpc-res') {
      const p = pending.get(msg.id);
      if (p) {
        pending.delete(msg.id);
        if (msg.ok) p.resolve(msg.result);
        else p.reject(new Error(msg.error || 'IPC Error'));
      }
    } else if (msg.kind === 'translate-event') {
      for (const fn of transListeners) fn(msg.payload);
    } else if (msg.kind === 'quick-action') {
      for (const fn of actionListeners) fn(msg.payload);
    }
  });

  function invoke(method, payload) {
    return new Promise((resolve, reject) => {
      const id = callSeq++;
      pending.set(id, { resolve, reject });
      window.chrome.webview.postMessage({ kind: 'rpc', id, method, payload: payload || {} });
    });
  }

  window.winbob = {
    isDesktop: true,
    isWebView2: true,
    bootstrap: () => invoke('bootstrap'),
    saveConfig: (patch) => invoke('saveConfig', patch),
    testPlugin: (payload) => invoke('testPlugin', payload),
    clearHistory: () => invoke('clearHistory'),
    runOcr: (payload) => invoke('runOcr', payload),
    startSnip: () => invoke('startSnip'),
    startTranslate: (payload) => invoke('startTranslate', payload),
    cancelTranslate: (reqId) => window.chrome.webview.postMessage({ kind: 'cancelTranslate', reqId }),
    onTranslateEvent: (cb) => { transListeners.push(cb); },
    onQuickAction: (cb) => { actionListeners.push(cb); },
    windowControl: (action, payload) => invoke('windowControl', { action, payload }),
    openExternal: (url) => invoke('openExternal', { url })
  };

  document.addEventListener('mousedown', (e) => {
    if (e.button !== 0) return;
    const bar = e.target && e.target.closest && e.target.closest('.win-titlebar');
    if (!bar) return;
    if (e.target.closest('button, input, textarea, .titlebar-actions')) return;
    window.chrome.webview.postMessage({ kind: 'drag' });
  });
})();";
            await core.AddScriptToExecuteOnDocumentCreatedAsync(bridgeScript);
            core.WebMessageReceived += Core_WebMessageReceived;
            core.NavigationCompleted += (s, e) =>
            {
                if (!_webReady)
                {
                    _webReady = true;
                    ShowPopup(false, true, true, null);
                }
            };
            core.Navigate("https://app.winbob.local/index.html");
        }

        void PostWebMessage(object obj)
        {
            if (_webView == null || _webView.CoreWebView2 == null || IsDisposed) return;
            string json = JsonUtil.Serialize(obj);
            if (InvokeRequired) BeginInvoke((Action)(() => { try { if (!IsDisposed && _webView.CoreWebView2 != null) _webView.CoreWebView2.PostWebMessageAsJson(json); } catch { } }));
            else { try { _webView.CoreWebView2.PostWebMessageAsJson(json); } catch { } }
        }

        void SendQuickAction(Dictionary<string, object> payload)
        {
            PostWebMessage(new Dictionary<string, object> { { "kind", "quick-action" }, { "payload", payload } });
        }

        void EmitTranslateEvent(int reqId, string type, object data)
        {
            if (reqId != _activeTranslateReqId) return;
            PostWebMessage(new Dictionary<string, object>
            {
                { "kind", "translate-event" },
                { "payload", new Dictionary<string, object> { { "reqId", reqId }, { "type", type }, { "data", data } } }
            });
        }

        void Core_WebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            var msg = JsonUtil.DeserializeDict(e.WebMessageAsJson);
            string kind = JsonUtil.GetStr(msg, "kind");
            if (kind == "drag")
            {
                NativeServices.ReleaseCapture();
                NativeServices.SendMessage(Handle, NativeServices.WM_NCLBUTTONDOWN, NativeServices.HTCAPTION, 0);
                return;
            }
            if (kind == "cancelTranslate")
            {
                int cid = JsonUtil.GetInt(msg, "reqId");
                if (cid == _activeTranslateReqId) Interlocked.Increment(ref _activeTranslateReqId);
                return;
            }
            if (kind != "rpc") return;

            int id = JsonUtil.GetInt(msg, "id");
            string method = JsonUtil.GetStr(msg, "method");
            var payload = JsonUtil.GetDict(msg, "payload");

            Task.Run(() =>
            {
                try
                {
                    object result = HandleRpc(method, payload);
                    PostWebMessage(new Dictionary<string, object> { { "kind", "rpc-res" }, { "id", id }, { "ok", true }, { "result", result } });
                }
                catch (Exception ex)
                {
                    PostWebMessage(new Dictionary<string, object> { { "kind", "rpc-res" }, { "id", id }, { "ok", false }, { "error", ex.Message } });
                }
            });
        }

        object HandleRpc(string method, Dictionary<string, object> payload)
        {
            switch (method)
            {
                case "bootstrap":
                {
                    var cfg = ConfigStore.LoadConfig();
                    var order = JsonUtil.GetStrList(JsonUtil.GetDict(cfg, "general"), "pluginOrder");
                    return new Dictionary<string, object>
                    {
                        { "isDesktop", true },
                        { "version", APP_VERSION + " (Lite)" },
                        { "releasesUrl", RELEASES_URL },
                        { "plugins", Translators.GetPluginsMetadata(order) },
                        { "config", cfg },
                        { "history", ConfigStore.LoadHistory() },
                        { "defaultShortcuts", ConfigStore.DefaultShortcuts() },
                        { "customPluginDir", "Lite 精简版已内置全部 12 个主流引擎（如需 JS 外部插件请下载 Full 全量版）" },
                        { "pinned", _isPinned },
                        { "hotkeyStatus", _hotkeyStatus }
                    };
                }
                case "saveConfig":
                {
                    var saved = ConfigStore.SaveConfig(payload);
                    if (payload.ContainsKey("shortcuts"))
                    {
                        Invoke((Action)(() => { RegisterGlobalHotkeys(); RebuildTrayMenu(); }));
                    }
                    var gen = JsonUtil.GetDict(payload, "general");
                    if (gen.ContainsKey("windowSize"))
                    {
                        Size sz = GetConfiguredSize(gen);
                        Invoke((Action)(() => { Size = sz; NativeServices.ApplyRoundedWindow(this, 16); }));
                    }
                    if (gen.ContainsKey("alwaysOnTop"))
                    {
                        _isPinned = JsonUtil.GetBool(gen, "alwaysOnTop");
                        Invoke((Action)RebuildTrayMenu);
                    }
                    return new Dictionary<string, object> { { "ok", true }, { "config", saved }, { "hotkeyStatus", _hotkeyStatus } };
                }
                case "clearHistory":
                    return new Dictionary<string, object> { { "ok", true }, { "history", ConfigStore.ClearHistory() } };

                case "startSnip":
                    BeginInvoke((Action)TriggerSnipOcr);
                    return new Dictionary<string, object> { { "ok", true } };

                case "openExternal":
                    OpenExternal(JsonUtil.GetStr(payload, "url"));
                    return new Dictionary<string, object> { { "ok", true } };

                case "windowControl":
                {
                    string action = JsonUtil.GetStr(payload, "action");
                    if (action == "hide") HidePopup();
                    else if (action == "pin")
                    {
                        _isPinned = !_isPinned;
                        ConfigStore.SaveConfig(new Dictionary<string, object> { { "general", new Dictionary<string, object> { { "alwaysOnTop", _isPinned } } } });
                        Invoke((Action)(() =>
                        {
                            if (_isPinned) _outsideTimer.Stop();
                            else if (Visible) StartOutsideTimer();
                            RebuildTrayMenu();
                        }));
                        return new Dictionary<string, object> { { "ok", true }, { "pinned", _isPinned } };
                    }
                    else if (action == "quit") Invoke((Action)QuitApp);
                    return new Dictionary<string, object> { { "ok", true } };
                }

                case "testPlugin":
                {
                    string pid = JsonUtil.GetStr(payload, "pluginId");
                    var cfg = ConfigStore.LoadConfig();
                    var pCfg = payload.ContainsKey("pluginConfig") ? JsonUtil.GetDict(payload, "pluginConfig") : JsonUtil.GetDict(JsonUtil.GetDict(cfg, "plugins"), pid);
                    string proxyUrl = payload.ContainsKey("proxyUrl") ? JsonUtil.GetStr(payload, "proxyUrl") : JsonUtil.GetStr(JsonUtil.GetDict(cfg, "general"), "proxyUrl");
                    try
                    {
                        string sample = pid == "dict_free" ? "serendipity" : "Hello, world!";
                        var r = Translators.Translate(pid, sample, "en", "zh", "standard", pCfg, proxyUrl);
                        return new Dictionary<string, object> { { "ok", true }, { "preview", JsonUtil.GetStr(r, "text", "连接成功") }, { "latencyMs", JsonUtil.GetInt(r, "latencyMs") } };
                    }
                    catch (Exception ex)
                    {
                        return new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } };
                    }
                }

                case "runOcr":
                {
                    var cfg = ConfigStore.LoadConfig();
                    var gen = JsonUtil.GetDict(cfg, "general");
                    string mode = JsonUtil.GetStr(payload, "mode", JsonUtil.GetStr(gen, "ocrMode", "local"));
                    string imgB64 = JsonUtil.GetStr(payload, "imageBase64");
                    bool fromClip = JsonUtil.GetBool(payload, "fromClipboard");
                    string proxyUrl = JsonUtil.GetStr(gen, "proxyUrl");

                    if (mode == "ai")
                    {
                        if (string.IsNullOrEmpty(imgB64) && fromClip)
                        {
                            using (var bmp = NativeServices.StaGetClipboardImage())
                            {
                                if (bmp == null) return new Dictionary<string, object> { { "ok", false }, { "error", "剪贴板里没有图片" } };
                                imgB64 = NativeServices.BitmapToDataUrl(bmp);
                            }
                        }
                        if (string.IsNullOrEmpty(imgB64)) return new Dictionary<string, object> { { "ok", false }, { "error", "请粘贴或上传一张图片" } };
                        var aiCfg = JsonUtil.GetDict(JsonUtil.GetDict(cfg, "plugins"), "ai_llm");
                        return Translators.RunAiVisionOcr(imgB64, aiCfg, proxyUrl);
                    }
                    else
                    {
                        Bitmap bmp = fromClip ? NativeServices.StaGetClipboardImage() : NativeServices.DataUrlToBitmap(imgB64);
                        if (bmp == null) return new Dictionary<string, object> { { "ok", false }, { "error", fromClip ? "剪贴板里当前没有图片，请先截图" : "未获取到有效图片" } };
                        using (bmp) return NativeServices.RecognizeBitmap(bmp);
                    }
                }

                case "startTranslate":
                {
                    int reqId = JsonUtil.GetInt(payload, "reqId");
                    if (reqId <= 0) reqId = Interlocked.Increment(ref _activeTranslateReqId);
                    else _activeTranslateReqId = reqId;

                    string text = JsonUtil.GetStr(payload, "text").Trim();
                    string from = JsonUtil.GetStr(payload, "from", "auto");
                    string to = JsonUtil.GetStr(payload, "to", "zh");
                    string tone = JsonUtil.GetStr(payload, "tone", "standard");

                    if (string.IsNullOrEmpty(text)) { EmitTranslateEvent(reqId, "done", new Dictionary<string, object> { { "count", 0 } }); return new Dictionary<string, object> { { "reqId", reqId } }; }

                    var cfg = ConfigStore.LoadConfig();
                    var gen = JsonUtil.GetDict(cfg, "general");
                    string proxyUrl = JsonUtil.GetStr(gen, "proxyUrl");
                    var order = JsonUtil.GetStrList(gen, "pluginOrder");
                    string sortMode = JsonUtil.GetStr(gen, "resultSortMode", "custom");
                    var pluginsCfg = JsonUtil.GetDict(cfg, "plugins");

                    var active = new List<Dictionary<string, object>>();
                    foreach (var meta in Translators.GetPluginsMetadata(order))
                    {
                        string pid = JsonUtil.GetStr(meta, "id");
                        if (!JsonUtil.GetBool(JsonUtil.GetDict(pluginsCfg, pid), "enabled")) continue;
                        if (pid == "dict_free" && !Translators.IsSingleEnglishWord(text)) continue;
                        active.Add(meta);
                    }

                    var startList = new List<object>();
                    foreach (var p in active)
                    {
                        startList.Add(new Dictionary<string, object> {
                            { "id", p["id"] }, { "name", p["name"] }, { "badge", p["badge"] }, { "iconText", p["iconText"] }, { "iconClass", p["iconClass"] }
                        });
                    }
                    EmitTranslateEvent(reqId, "start", new Dictionary<string, object> { { "plugins", startList } });
                    if (active.Count == 0) { EmitTranslateEvent(reqId, "done", new Dictionary<string, object> { { "count", 0 } }); return new Dictionary<string, object> { { "reqId", reqId } }; }

                    var resultsById = new ConcurrentDictionary<string, string>();
                    string fastestGood = "";
                    object fastLock = new object();

                    var tasks = new List<Task>();
                    foreach (var p in active)
                    {
                        string pid = JsonUtil.GetStr(p, "id");
                        var pCfg = JsonUtil.GetDict(pluginsCfg, pid);
                        tasks.Add(Task.Run(() =>
                        {
                            try
                            {
                                var r = Translators.Translate(pid, text, from, to, tone, pCfg, proxyUrl,
                                    (delta, acc) => EmitTranslateEvent(reqId, "chunk", new Dictionary<string, object> { { "pluginId", pid }, { "delta", delta }, { "accumulated", acc } }),
                                    () => reqId != _activeTranslateReqId);
                                if (JsonUtil.GetBool(r, "skipped"))
                                {
                                    EmitTranslateEvent(reqId, "skip", new Dictionary<string, object> { { "pluginId", pid } });
                                    return;
                                }
                                string outTxt = JsonUtil.GetStr(r, "text");
                                if (!string.IsNullOrEmpty(outTxt))
                                {
                                    resultsById[pid] = outTxt;
                                    lock (fastLock) { if (string.IsNullOrEmpty(fastestGood)) fastestGood = outTxt; }
                                }
                                r["pluginId"] = pid;
                                EmitTranslateEvent(reqId, "result", r);
                            }
                            catch (Exception ex)
                            {
                                EmitTranslateEvent(reqId, "plugin_error", new Dictionary<string, object> { { "pluginId", pid }, { "error", ex.Message } });
                            }
                        }));
                    }

                    Task.WhenAll(tasks).ContinueWith(_ =>
                    {
                        if (reqId != _activeTranslateReqId) return;
                        string best = fastestGood;
                        if (sortMode != "speed")
                        {
                            foreach (var p in active)
                            {
                                string pid = JsonUtil.GetStr(p, "id");
                                if (resultsById.ContainsKey(pid)) { best = resultsById[pid]; break; }
                            }
                        }
                        var hist = !string.IsNullOrEmpty(best) ? ConfigStore.AddHistory(text, best, from, to) : null;
                        EmitTranslateEvent(reqId, "done", new Dictionary<string, object> { { "count", active.Count }, { "history", hist } });
                    });

                    return new Dictionary<string, object> { { "reqId", reqId } };
                }

                default:
                    throw new Exception("未知方法: " + method);
            }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            NativeServices.SetProcessDPIAware();

            // Built-in CLI self-test mode (no GUI needed)
            if (args.Length > 0 && args[0] == "--self-test")
            {
                RunSelfTest();
                return;
            }

            // Friendly check for Edge WebView2 Runtime
            try
            {
                string ver = CoreWebView2Environment.GetAvailableBrowserVersionString();
                if (string.IsNullOrEmpty(ver)) throw new Exception("missing");
            }
            catch
            {
                var res = MessageBox.Show(
                    "检测到当前系统未安装 Microsoft Edge WebView2 运行时。\n\n"
                    + "你可以点击「确定」前往微软官网安装（仅需几秒），\n"
                    + "或者回到 GitHub Releases 下载独立全量版（WinBob-full.zip）。",
                    "WinBob Lite — 需要 WebView2 运行时",
                    MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Information);
                if (res == DialogResult.OK)
                {
                    try { Process.Start(new ProcessStartInfo("https://developer.microsoft.com/zh-cn/microsoft-edge/webview2/") { UseShellExecute = true }); } catch { }
                }
                return;
            }

            uint wakeMsg = NativeServices.RegisterWindowMessage("WinBob_Lite_Wake_Message");
            bool createdNew;
            using (var mutex = new Mutex(true, "Local\\WinBob_Lite_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    NativeServices.PostMessage((IntPtr)0xFFFF, wakeMsg, IntPtr.Zero, IntPtr.Zero);
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(wakeMsg));
            }
        }

        static void RunSelfTest()
        {
            try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }
            Console.WriteLine("WebView2 Runtime: " + CoreWebView2Environment.GetAvailableBrowserVersionString());
            var d = Translators.Translate("dict_free", "serendipity", "en", "zh", "standard", new Dictionary<string, object>(), "");
            Console.WriteLine("dict_free (" + d["latencyMs"] + "ms): " + d["text"]);
            var b = Translators.Translate("bing_free", "Hello world", "en", "zh", "standard", new Dictionary<string, object>(), "");
            Console.WriteLine("bing_free (" + b["latencyMs"] + "ms): " + b["text"]);
            var g = Translators.Translate("google_free", "Hello world", "en", "zh", "standard", new Dictionary<string, object>(), "");
            Console.WriteLine("google_free (" + g["latencyMs"] + "ms): " + g["text"]);

            using (var bmp = new Bitmap(520, 110))
            using (var gr = Graphics.FromImage(bmp))
            using (var font = new Font("Microsoft YaHei UI", 20))
            {
                gr.Clear(Color.White);
                gr.DrawString("WinBob Lite 极速测试", font, Brushes.Black, 15, 30);
                var ocr1 = NativeServices.RecognizeBitmap(bmp);
                var ocr2 = NativeServices.RecognizeBitmap(bmp);
                Console.WriteLine("OCR warm (" + ocr2["latencyMs"] + "ms): " + ocr2["text"]);
            }
        }
    }
}
