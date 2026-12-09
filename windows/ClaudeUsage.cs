// Claude Usage pour Windows : icône dans la zone de notification (en bas à droite)
// qui montre l'utilisation Claude sur 5 h et sur la semaine. Pas de fenêtre, pas d'entrée dans la barre des tâches.
// Écrit en C# 5 pour être compilé par le csc.exe fourni avec Windows (.NET Framework 4.x).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly: System.Reflection.AssemblyTitle("Claude Usage")]
[assembly: System.Reflection.AssemblyProduct("Claude Usage")]
[assembly: System.Reflection.AssemblyDescription("Claude usage limits in the system tray")]
[assembly: System.Reflection.AssemblyCompany("Mathis Quideau")]
[assembly: System.Reflection.AssemblyCopyright("Copyright (c) 2026 Mathis Quideau - MIT License")]

namespace ClaudeUsage
{
    class Period { public double? Pct; public DateTime? Reset; }

    static class Native
    {
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr handle);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    }

    static class Theme
    {
        public static readonly Color Session = Color.FromArgb(217, 119, 87);   // orange Claude
        public static readonly Color Week = Color.FromArgb(91, 141, 239);      // bleu
        public static readonly Color Hot = Color.FromArgb(255, 90, 80);
        public static readonly Color Warn = Color.FromArgb(245, 166, 35);

        static bool Light(string name)
        {
            try
            {
                object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", name, 1);
                return !(v is int) || (int)v != 0;
            }
            catch { return true; }
        }
        public static bool AppsDark { get { return !Light("AppsUseLightTheme"); } }
        public static bool TaskbarDark { get { return !Light("SystemUsesLightTheme"); } }

        public static Color ValueColor(double p, Color normal)
        {
            return p >= 90 ? Hot : p >= 70 ? Warn : normal;
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool created;
            using (var mutex = new System.Threading.Mutex(true, "ClaudeUsageTray", out created))
            {
                if (!created) return;   // déjà lancée
                try { Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); }
                catch { try { Native.SetProcessDPIAware(); } catch { } }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                Application.Run(new TrayApp());
            }
        }
    }

    // Fenêtre invisible qui héberge le navigateur intégré servant à lire l'utilisation.
    class HiddenHost : Form
    {
        public HiddenHost()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-4000, -4000);
            Size = new Size(800, 600);
            Opacity = 0;
        }
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; }   // WS_EX_TOOLWINDOW : pas dans Alt+Tab
        }
    }

    class TrayApp : ApplicationContext
    {
        // Essaie chaque organisation (celle avec le chat d'abord) et garde la première qui renvoie des limites.
        public const string UsageJS = @"(async () => {
  const send = (o) => chrome.webview.postMessage(JSON.stringify(o));
  const norm = (b) => {
    if (!b || b.five_hour || b.seven_day || !Array.isArray(b.limits)) return b;
    const out = Object.assign({}, b);
    for (const l of b.limits) {
      if (!l || typeof l !== 'object') continue;
      const txt = JSON.stringify([Object.keys(l), Object.values(l).filter(v => typeof v === 'string' && !/\d{4}-\d\d-\d\dT/.test(v))]).toLowerCase();
      const model = /opus|sonnet|haiku|cowork|oauth/.test(txt);
      const kind = /5h|five|hour|session/.test(txt) ? 'five_hour' : (/7d|seven|week/.test(txt) && !model) ? 'seven_day' : null;
      if (!kind || out[kind]) continue;
      let u = l.utilization ?? l.percent ?? l.percentage ?? l.used_percent ?? l.usage;
      if (typeof u === 'string') u = parseFloat(u);
      if (typeof u !== 'number' || isNaN(u)) continue;
      if (u <= 1 && !Number.isInteger(u)) u = u * 100;
      let r = l.resets_at ?? l.reset_at ?? l.resetsAt ?? l.ends_at ?? null;
      if (typeof r === 'number') r = new Date(r < 1e12 ? r * 1000 : r).toISOString();
      out[kind] = { utilization: u, resets_at: r };
    }
    return out;
  };
  try {
    const o = await fetch('/api/organizations', { credentials: 'include' });
    if (!o.ok) { send({ kind: 'usage', status: o.status }); return; }
    const orgs = (await o.json()) || [];
    const isChat = (x) => (x.capabilities || []).includes('chat');
    const ordered = orgs.filter(isChat).concat(orgs.filter(x => !isChat(x)));
    const diag = { orgs: orgs.map(x => ({ capabilities: x.capabilities || [] })), tried: [] };
    let first = null;
    for (const org of ordered) {
      const r = await fetch('/api/organizations/' + org.uuid + '/usage', { credentials: 'include' });
      let body = null;
      try { body = norm(await r.json()); } catch (e) { }
      diag.tried.push({ status: r.status, body: body });
      if (r.ok && body && (body.five_hour || body.seven_day)) { send({ kind: 'usage', status: 200, body: body, diag: diag }); return; }
      if (!first) first = { status: r.status, body: body };
    }
    send({ kind: 'usage', status: first ? first.status : 404, body: first ? first.body : null, diag: diag });
  } catch (e) { send({ kind: 'usage', status: 0, diag: { error: String(e) } }); }
})();";

        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip ctx = new ContextMenuStrip();
        readonly Flyout flyout;
        readonly HiddenHost host = new HiddenHost();
        readonly WebView2 web = new WebView2();
        public CoreWebView2Environment Env;
        LoginForm login;
        bool webReady, pending, loading, autoLoginShown, openLoginWhenReady;
        DateTime loadingSince;
        IntPtr iconHandle = IntPtr.Zero;
        readonly Timer refreshTimer = new Timer();
        readonly Timer tickTimer = new Timer();

        public Period P5, P7;
        public readonly List<KeyValuePair<string, double>> Extras = new List<KeyValuePair<string, double>>();
        public DateTime? Updated;
        public string LastDiag = "(aucune réponse reçue pour l'instant)";
        public string Status = "Chargement…";
        public bool NeedsLogin;
        public DateTime FlyoutClosedAt = DateTime.MinValue;

        ToolStripMenuItem statusItem, connectItem, numberItem, startupItem, pinItem;
        readonly Timer promoteTimer = new Timer();
        int promoteTries;
        bool numberMode;

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string SettingsKey = @"Software\ClaudeUsage";

        public TrayApp()
        {
            numberMode = ReadSetting("NumberIcon") == "1";
            BuildMenu();
            tray.ContextMenuStrip = ctx;
            tray.Text = "Claude Usage";
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ToggleFlyout(); };
            flyout = new Flyout(this);
            UpdateIcon();
            tray.Visible = true;
            SystemEvents.UserPreferenceChanged += (s, e) => UpdateIcon();

            // Windows 11 range les nouvelles icônes derrière la flèche ^ : on demande qu'elle reste visible.
            promoteTimer.Interval = 3000;
            promoteTimer.Tick += (s, e) => { promoteTries++; if (AutoPromote() || promoteTries >= 20) promoteTimer.Stop(); };
            promoteTimer.Start();

            web.Dock = DockStyle.Fill;
            host.Controls.Add(web);
            host.Show();
            InitWeb();

            refreshTimer.Interval = 5 * 60 * 1000;
            refreshTimer.Tick += (s, e) => Refresh();
            refreshTimer.Start();
            tickTimer.Interval = 60 * 1000;
            tickTimer.Tick += (s, e) => UpdateUI();
            tickTimer.Start();

            Refresh();
        }

        async void InitWeb()
        {
            try
            {
                string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeUsage", "WebView2");
                Env = await CoreWebView2Environment.CreateAsync(null, folder);
                await web.EnsureCoreWebView2Async(Env);
                web.CoreWebView2.WebMessageReceived += OnMessage;
                web.CoreWebView2.NavigationCompleted += (s, e) => { webReady = true; if (pending) FetchWeb(); };
                web.CoreWebView2.Navigate("https://claude.ai/settings/usage");
                if (openLoginWhenReady) { openLoginWhenReady = false; OpenLogin(); }
            }
            catch (Exception ex)
            {
                loading = false;
                SetStatus("Composant Edge WebView2 manquant : " + ex.Message);
            }
        }

        // ---- Lecture de l'utilisation ----

        public void Refresh()
        {
            if (loading && (DateTime.Now - loadingSince).TotalSeconds < 40) return;
            loading = true;
            loadingSince = DateTime.Now;
            SetStatus("Actualisation…");
            string token = ReadClaudeCodeToken();
            if (token != null) FetchOAuth(token); else FetchWeb();
        }

        static string ReadClaudeCodeToken()
        {
            try
            {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", ".credentials.json");
                if (!File.Exists(path)) return null;
                var j = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
                var o = j["claudeAiOauth"] as Dictionary<string, object>;
                return o == null ? null : o["accessToken"] as string;
            }
            catch { return null; }
        }

        async void FetchOAuth(string token)
        {
            int code = 0;
            string body = null;
            try
            {
                using (var c = new HttpClient())
                {
                    c.Timeout = TimeSpan.FromSeconds(15);
                    var req = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/api/oauth/usage");
                    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                    req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
                    var resp = await c.SendAsync(req);
                    code = (int)resp.StatusCode;
                    body = await resp.Content.ReadAsStringAsync();
                }
            }
            catch { code = -1; }
            if (code != 200) { FetchWeb(); return; }   // jeton absent ou expiré : on passe par claude.ai
            loading = false;
            Dictionary<string, object> j = null;
            try { j = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body); } catch { }
            Handle(code, j);
        }

        void FetchWeb()
        {
            if (!webReady || web.CoreWebView2 == null) { pending = true; return; }
            pending = false;
            web.CoreWebView2.ExecuteScriptAsync(UsageJS);
        }

        void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            Dictionary<string, object> obj;
            try { obj = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(e.TryGetWebMessageAsString()); }
            catch { return; }
            loading = false;
            LastDiag = e.TryGetWebMessageAsString();
            int status = obj.ContainsKey("status") && obj["status"] != null ? Convert.ToInt32(obj["status"]) : 0;
            Handle(status, obj.ContainsKey("body") ? obj["body"] as Dictionary<string, object> : null);
        }

        static Period ParsePeriod(Dictionary<string, object> j, string key)
        {
            object raw;
            if (!j.TryGetValue(key, out raw)) return null;
            var d = raw as Dictionary<string, object>;
            if (d == null || !d.ContainsKey("utilization") || d["utilization"] == null) return null;
            var p = new Period { Pct = Convert.ToDouble(d["utilization"], CultureInfo.InvariantCulture) };
            object r;
            DateTimeOffset dto;
            if (d.TryGetValue("resets_at", out r) && r is string &&
                DateTimeOffset.TryParse((string)r, CultureInfo.InvariantCulture, DateTimeStyles.None, out dto))
                p.Reset = dto.LocalDateTime;
            return p;
        }

        void Handle(int code, Dictionary<string, object> j)
        {
            if (code == 200 && j != null)
            {
                P5 = ParsePeriod(j, "five_hour");
                P7 = ParsePeriod(j, "seven_day");
                Extras.Clear();
                AddExtra(j, "seven_day_opus", "Opus · semaine");
                AddExtra(j, "seven_day_sonnet", "Sonnet · semaine");
                object ex;
                if (j.TryGetValue("extra_usage", out ex) && ex is Dictionary<string, object>)
                {
                    var x = (Dictionary<string, object>)ex;
                    if (x.ContainsKey("is_enabled") && x["is_enabled"] is bool && (bool)x["is_enabled"]) AddExtra(j, "extra_usage", "Usage supplémentaire");
                }
                Updated = DateTime.Now;
                NeedsLogin = false;
                Status = null;
                if (P5 == null && P7 == null)
                    Status = "Aucune limite pour ce compte (offre gratuite ?)";
            }
            else if (code == 401 || code == 403) { NotConnected(); return; }
            else if (code == 429) Status = "Trop de requêtes, nouvel essai dans 5 min";
            else if (code == 0 || code == -1) Status = "Pas de connexion Internet";
            else Status = "Erreur " + code;
            UpdateUI();
        }

        void AddExtra(Dictionary<string, object> j, string key, string label)
        {
            var p = ParsePeriod(j, key);
            if (p != null && p.Pct.HasValue) Extras.Add(new KeyValuePair<string, double>(label, p.Pct.Value));
        }

        void NotConnected()
        {
            loading = false;
            NeedsLogin = true;
            Status = "Non connecté à ton compte Claude";
            UpdateUI();
            if (!autoLoginShown) { autoLoginShown = true; OpenLogin(); }   // 1re fois : on ouvre directement la connexion
        }

        void SetStatus(string s) { Status = s; UpdateUI(); }

        // ---- Connexion à claude.ai ----

        public void OpenLogin()
        {
            if (Env == null) { openLoginWhenReady = true; return; }
            if (login != null && !login.IsDisposed) { login.Activate(); return; }
            login = new LoginForm(this);
            login.Show();
            login.Activate();
        }

        public void OnLoggedIn()
        {
            webReady = false;
            pending = true;
            loading = true;
            loadingSince = DateTime.Now;
            SetStatus("Actualisation…");
            if (web.CoreWebView2 != null) web.CoreWebView2.Reload();
        }

        void Logout()
        {
            if (web.CoreWebView2 != null)
            {
                web.CoreWebView2.CookieManager.DeleteAllCookies();
                webReady = false;
                web.CoreWebView2.Reload();
            }
            P5 = null; P7 = null; Extras.Clear(); Updated = null;
            NeedsLogin = true;
            SetStatus("Déconnecté");
        }

        // ---- Interface ----

        void BuildMenu()
        {
            statusItem = new ToolStripMenuItem("Chargement…") { Enabled = false };
            connectItem = new ToolStripMenuItem("Se connecter à Claude…", null, (s, e) => OpenLogin()) { Visible = false };
            numberItem = new ToolStripMenuItem("Afficher le pourcentage dans l'icône", null, (s, e) =>
            {
                numberMode = !numberMode;
                WriteSetting("NumberIcon", numberMode ? "1" : "0");
                UpdateIcon();
            });
            startupItem = new ToolStripMenuItem("Lancer au démarrage de Windows", null, (s, e) => ToggleStartup());
            ctx.Items.Add(statusItem);
            ctx.Items.Add(connectItem);
            ctx.Items.Add(new ToolStripMenuItem("Actualiser", null, (s, e) => Refresh()));
            ctx.Items.Add(new ToolStripMenuItem("Ouvrir les réglages d'utilisation", null, (s, e) => OpenUsagePage()));
            ctx.Items.Add(new ToolStripMenuItem("Copier le diagnostic", null, (s, e) =>
            {
                try { Clipboard.SetText("Claude Usage " + Application.ProductVersion + "\r\n" + LastDiag); } catch { }
            }));
            ctx.Items.Add(new ToolStripSeparator());
            ctx.Items.Add(numberItem);
            pinItem = new ToolStripMenuItem("Toujours afficher dans la barre des tâches", null, (s, e) => SetPinned(!IsPinned()));
            ctx.Items.Add(pinItem);
            ctx.Items.Add(startupItem);
            ctx.Items.Add(new ToolStripMenuItem("Se déconnecter de claude.ai", null, (s, e) => Logout()));
            ctx.Items.Add(new ToolStripSeparator());
            ctx.Items.Add(new ToolStripMenuItem("Quitter Claude Usage", null, (s, e) => Quit()));
            ctx.Opening += (s, e) =>
            {
                numberItem.Checked = numberMode;
                startupItem.Checked = StartupEnabled();
                var entries = TrayEntries();
                pinItem.Visible = entries.Count > 0;   // Windows 11 seulement
                pinItem.Checked = IsPinned();
            };
        }

        public void OpenUsagePage()
        {
            try { System.Diagnostics.Process.Start("https://claude.ai/settings/usage"); } catch { }
        }

        void ToggleFlyout()
        {
            if (flyout.Visible) { flyout.Hide(); return; }
            if ((DateTime.Now - FlyoutClosedAt).TotalMilliseconds < 300) return;   // le clic qui vient de la fermer
            flyout.ShowNearTray();
        }

        public static string Pct(Period p)
        {
            return p != null && p.Pct.HasValue ? Math.Round(p.Pct.Value).ToString(CultureInfo.InvariantCulture) + " %" : "–";
        }

        public static string ResetText(DateTime? d, bool longForm)
        {
            if (!d.HasValue) return "";
            TimeSpan t = d.Value - DateTime.Now;
            if (t.TotalSeconds <= 0) return "Réinitialisé";
            int h = (int)t.TotalHours, m = t.Minutes;
            if (!longForm || h < 24) return "Réinitialisation dans " + (h > 0 ? h + " h " : "") + m + " min";
            return "Réinitialisation " + d.Value.ToString("dddd HH:mm", new CultureInfo("fr-FR"));
        }

        void UpdateUI()
        {
            UpdateIcon();
            string tip = "Claude — 5 h : " + Pct(P5) + " · semaine : " + Pct(P7);
            if (P5 == null && P7 == null && Status != null) tip = "Claude Usage — " + Status;
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            statusItem.Text = Status ?? (Updated.HasValue ? "Mis à jour à " + Updated.Value.ToString("HH:mm") : "");
            connectItem.Visible = NeedsLogin;
            if (flyout.Visible) flyout.Relayout();
        }

        void UpdateIcon()
        {
            int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
            using (var bmp = new Bitmap(size, size))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);
                    bool dark = Theme.TaskbarDark;
                    Color track = dark ? Color.FromArgb(95, 255, 255, 255) : Color.FromArgb(75, 0, 0, 0);
                    if (numberMode && P5 != null && P5.Pct.HasValue)
                        DrawNumber(g, size, P5.Pct.Value, P7, dark, track);
                    else
                    {
                        float w = size * 0.14f;
                        Ring(g, size, size / 2f - w / 2f - 0.5f, w, P7, Theme.Week, track);
                        Ring(g, size, size * 0.2f, w, P5, Theme.Session, track);
                    }
                }
                IntPtr h = bmp.GetHicon();
                tray.Icon = Icon.FromHandle(h);
                if (iconHandle != IntPtr.Zero) Native.DestroyIcon(iconHandle);
                iconHandle = h;
            }
        }

        static void Ring(Graphics g, int size, float r, float w, Period p, Color c, Color track)
        {
            float cx = size / 2f;
            var rect = new RectangleF(cx - r, cx - r, 2 * r, 2 * r);
            using (var pen = new Pen(track, w)) g.DrawEllipse(pen, rect);
            if (p == null || !p.Pct.HasValue) return;
            float sweep = (float)(360 * Math.Max(0.04, Math.Min(1, p.Pct.Value / 100)));
            using (var pen = new Pen(c, w))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawArc(pen, rect, -90, sweep);
            }
        }

        // Mode chiffre : % de la session en grand, petite barre bleue de la semaine dessous.
        // Mode chiffre : % de la session qui remplit toute l'icône, fine barre bleue de la semaine dessous.
        static void DrawNumber(Graphics g, int size, double p5, Period p7, bool dark, Color track)
        {
            string text = Math.Round(Math.Min(100, Math.Max(0, p5))).ToString(CultureInfo.InvariantCulture);
            float bh = Math.Max(2f, (float)Math.Round(size * 0.16f));
            float gap = Math.Max(1f, size * 0.06f);
            var area = new RectangleF(0, 0, size, size - bh - gap);
            Color c = p5 >= 90 ? Theme.Hot : (dark ? Color.White : Color.Black);
            using (var path = new GraphicsPath())
            using (var fam = new FontFamily("Segoe UI"))
            {
                path.AddString(text, fam, (int)FontStyle.Bold, 100f, new PointF(0, 0), StringFormat.GenericTypographic);
                RectangleF b = path.GetBounds();
                if (b.Width > 0 && b.Height > 0)
                {
                    // Agrandit les chiffres pour qu'ils occupent toute la place disponible (sans la marge de la police).
                    float scale = Math.Min(area.Width / b.Width, area.Height / b.Height);
                    using (var m = new Matrix())
                    {
                        m.Translate(area.X + (area.Width - b.Width * scale) / 2f, area.Y + (area.Height - b.Height * scale) / 2f);
                        m.Scale(scale, scale);
                        m.Translate(-b.X, -b.Y);
                        path.Transform(m);
                    }
                    using (var br = new SolidBrush(c)) g.FillPath(br, path);
                }
            }
            float y = size - bh;
            using (var br = new SolidBrush(track)) g.FillRectangle(br, 0, y, size, bh);
            if (p7 != null && p7.Pct.HasValue)
                using (var br = new SolidBrush(Theme.Week))
                    g.FillRectangle(br, 0, y, (float)(size * Math.Max(0.08, Math.Min(1, p7.Pct.Value / 100))), bh);
        }

        // ---- Réglages ----

        static string ReadSetting(string name)
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(SettingsKey)) return k == null ? null : k.GetValue(name) as string; }
            catch { return null; }
        }

        static void WriteSetting(string name, string value)
        {
            try { using (var k = Registry.CurrentUser.CreateSubKey(SettingsKey)) k.SetValue(name, value); } catch { }
        }

        // ---- Icône toujours visible (Windows 11 : HKCU\Control Panel\NotifyIconSettings\<id>\IsPromoted) ----

        const string TrayKey = @"Control Panel\NotifyIconSettings";

        static List<string> TrayEntries()
        {
            var list = new List<string>();
            try
            {
                using (var root = Registry.CurrentUser.OpenSubKey(TrayKey))
                {
                    if (root == null) return list;
                    foreach (string name in root.GetSubKeyNames())
                        using (var k = root.OpenSubKey(name))
                        {
                            var path = k == null ? null : k.GetValue("ExecutablePath") as string;
                            if (path != null && path.EndsWith("\\ClaudeUsage.exe", StringComparison.OrdinalIgnoreCase))
                                list.Add(TrayKey + "\\" + name);
                        }
                }
            }
            catch { }
            return list;
        }

        // À chaque nouvelle entrée créée par Windows (1er lancement, mise à jour), on la rend visible,
        // sauf si l'utilisateur a choisi de la masquer (dans Windows ou dans notre menu).
        bool AutoPromote()
        {
            if (ReadSetting("PinTray") == "0") return true;
            var entries = TrayEntries();
            if (entries.Count == 0) return false;
            bool changed = false;
            foreach (var path in entries)
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(path, true))
                        if (k != null && k.GetValue("IsPromoted") == null)
                        {
                            k.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                            changed = true;
                        }
                }
                catch { }
            if (changed) RefreshTray();
            return true;
        }

        bool IsPinned()
        {
            foreach (var path in TrayEntries())
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(path))
                    {
                        object v = k == null ? null : k.GetValue("IsPromoted");
                        if (v is int && (int)v == 1) return true;
                    }
                }
                catch { }
            return false;
        }

        void SetPinned(bool on)
        {
            WriteSetting("PinTray", on ? "1" : "0");
            foreach (var path in TrayEntries())
                try { using (var k = Registry.CurrentUser.OpenSubKey(path, true)) if (k != null) k.SetValue("IsPromoted", on ? 1 : 0, RegistryValueKind.DWord); }
                catch { }
            RefreshTray();
        }

        void RefreshTray()
        {
            tray.Visible = false;
            tray.Visible = true;
        }

        static bool StartupEnabled()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("ClaudeUsage") != null; }
            catch { return false; }
        }

        static void ToggleStartup()
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (k.GetValue("ClaudeUsage") != null) k.DeleteValue("ClaudeUsage");
                    else k.SetValue("ClaudeUsage", "\"" + Application.ExecutablePath + "\"");
                }
            }
            catch { }
        }

        void Quit()
        {
            tray.Visible = false;
            tray.Dispose();
            if (iconHandle != IntPtr.Zero) Native.DestroyIcon(iconHandle);
            ExitThread();
        }
    }

    // Petit panneau façon Windows 11 qui s'ouvre au-dessus de l'icône.
    class Flyout : Form
    {
        readonly TrayApp app;
        float s = 1f;
        Rectangle refreshRect, usageRect, loginRect;
        int hover = -1;

        public Flyout(TrayApp a)
        {
            app = a;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            KeyPreview = true;
            Font = new Font("Segoe UI", 9f);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80;          // WS_EX_TOOLWINDOW
                cp.ClassStyle |= 0x20000;    // CS_DROPSHADOW
                return cp;
            }
        }

        int S(float v) { return (int)Math.Round(v * s); }

        int ContentHeight()
        {
            int h = 16 + 26 + 2 * 66 + 10;
            if (app.Extras.Count > 0) h += 6 + app.Extras.Count * 20;
            h += 12 + 38 + (app.NeedsLogin ? 34 : 0) + 34 + 34 + 10;
            return h;
        }

        public void ShowNearTray()
        {
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            Relayout();
            Show();
            Activate();
            try { int pref = 2; Native.DwmSetWindowAttribute(Handle, 33, ref pref, 4); } catch { }   // coins arrondis Windows 11
        }

        public void Relayout()
        {
            var screen = Screen.FromPoint(Cursor.Position);
            Rectangle wa = screen.WorkingArea, b = screen.Bounds;
            Size = new Size(S(320), S(ContentHeight()));
            int x = wa.Right - Width - S(12), y = wa.Bottom - Height - S(12);
            if (wa.Top > b.Top) y = wa.Top + S(12);         // barre des tâches en haut
            if (wa.Left > b.Left) x = wa.Left + S(12);      // barre des tâches à gauche
            Location = new Point(x, y);
            Invalidate();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            Hide();
            app.FlyoutClosedAt = DateTime.Now;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) Hide();
            if (e.KeyCode == Keys.F5) app.Refresh();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = refreshRect.Contains(e.Location) ? 0 : usageRect.Contains(e.Location) ? 1 : loginRect.Contains(e.Location) ? 2 : -1;
            if (h != hover) { hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (refreshRect.Contains(e.Location)) app.Refresh();
            else if (usageRect.Contains(e.Location)) { Hide(); app.OpenUsagePage(); }
            else if (loginRect.Contains(e.Location)) { Hide(); app.OpenLogin(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            bool dark = Theme.AppsDark;
            Color bg = dark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(249, 249, 249);
            Color ink = dark ? Color.FromArgb(240, 240, 240) : Color.FromArgb(26, 26, 26);
            Color mute = dark ? Color.FromArgb(160, 160, 160) : Color.FromArgb(100, 100, 100);
            Color line = dark ? Color.FromArgb(60, 60, 60) : Color.FromArgb(225, 225, 225);
            Color track = dark ? Color.FromArgb(62, 62, 62) : Color.FromArgb(222, 222, 222);
            Color hoverBg = dark ? Color.FromArgb(48, 48, 48) : Color.FromArgb(236, 236, 236);
            g.Clear(bg);
            using (var p = new Pen(line)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);

            using (var title = new Font("Segoe UI Semibold", S(14), GraphicsUnit.Pixel))
            using (var body = new Font("Segoe UI Semibold", S(13), GraphicsUnit.Pixel))
            using (var small = new Font("Segoe UI", S(12), GraphicsUnit.Pixel))
            using (var inkB = new SolidBrush(ink))
            using (var muteB = new SolidBrush(mute))
            {
                int pad = S(16), y = S(16), w = Width - 2 * pad;
                g.DrawString("Utilisation Claude", title, inkB, pad, y);
                y += S(26);
                y = Row(g, "Session (5 h)", app.P5, false, Theme.Session, pad, y, w, body, small, inkB, muteB, track);
                y = Row(g, "Semaine", app.P7, true, Theme.Week, pad, y, w, body, small, inkB, muteB, track);
                y += S(10);
                if (app.Extras.Count > 0)
                {
                    y += S(6);
                    foreach (var x in app.Extras)
                    {
                        g.DrawString(x.Key, small, muteB, pad, y);
                        string v = Math.Round(x.Value) + " %";
                        var sz = g.MeasureString(v, small);
                        g.DrawString(v, small, inkB, pad + w - sz.Width, y);
                        y += S(20);
                    }
                }
                using (var p = new Pen(line)) g.DrawLine(p, pad, y + S(6), pad + w, y + S(6));
                y += S(12);
                string status = app.Status ?? (app.Updated.HasValue ? "Mis à jour à " + app.Updated.Value.ToString("HH:mm") : "");
                using (var stB = new SolidBrush(app.NeedsLogin ? Theme.Hot : mute)) g.DrawString(status, small, stB, new RectangleF(pad, y, w, S(34)));
                y += S(38);

                loginRect = Rectangle.Empty;
                if (app.NeedsLogin)
                {
                    loginRect = new Rectangle(pad - S(6), y, w + S(12), S(30));
                    Button(g, loginRect, "Se connecter à Claude…", "", hover == 2, true, body, small, inkB, muteB, hoverBg);
                    y += S(34);
                }
                refreshRect = new Rectangle(pad - S(6), y, w + S(12), S(30));
                Button(g, refreshRect, "Actualiser", "F5", hover == 0, false, body, small, inkB, muteB, hoverBg);
                y += S(34);
                usageRect = new Rectangle(pad - S(6), y, w + S(12), S(30));
                Button(g, usageRect, "Ouvrir les réglages d'utilisation", "↗", hover == 1, false, body, small, inkB, muteB, hoverBg);
            }
        }

        int Row(Graphics g, string label, Period p, bool longForm, Color color, int pad, int y, int w,
                Font body, Font small, Brush inkB, Brush muteB, Color track)
        {
            using (var b = new SolidBrush(color)) g.FillEllipse(b, pad, y + S(5), S(9), S(9));
            g.DrawString(label, body, inkB, pad + S(15), y);
            string v = TrayApp.Pct(p);
            var sz = g.MeasureString(v, body);
            Color vc = p != null && p.Pct.HasValue ? Theme.ValueColor(p.Pct.Value, ((SolidBrush)inkB).Color) : ((SolidBrush)inkB).Color;
            using (var vb = new SolidBrush(vc)) g.DrawString(v, body, vb, pad + w - sz.Width, y);
            var bar = new Rectangle(pad, y + S(26), w, S(6));
            FillRound(g, bar, track);
            if (p != null && p.Pct.HasValue)
            {
                var f = bar;
                f.Width = Math.Max(S(6), (int)(bar.Width * Math.Max(0, Math.Min(100, p.Pct.Value)) / 100));
                FillRound(g, f, color);
            }
            g.DrawString(p == null ? "Pas de donnée" : TrayApp.ResetText(p.Reset, longForm), small, muteB, pad, y + S(36));
            return y + S(66);
        }

        void Button(Graphics g, Rectangle r, string text, string hint, bool hot, bool accent,
                    Font body, Font small, Brush inkB, Brush muteB, Color hoverBg)
        {
            if (hot || accent)
                using (var b = new SolidBrush(accent ? Theme.Session : hoverBg))
                using (var path = RoundRect(r, S(6))) g.FillPath(b, path);
            var tb = accent ? Brushes.White : inkB;
            float ty = r.Y + (r.Height - body.GetHeight(g)) / 2;
            g.DrawString(text, body, tb, r.X + S(8), ty);
            if (hint.Length > 0)
            {
                var sz = g.MeasureString(hint, small);
                g.DrawString(hint, small, muteB, r.Right - S(8) - sz.Width, r.Y + (r.Height - sz.Height) / 2);
            }
        }

        void FillRound(Graphics g, Rectangle r, Color c)
        {
            using (var b = new SolidBrush(c))
            using (var path = RoundRect(r, r.Height / 2)) g.FillPath(b, path);
        }

        static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    // Fenêtre de connexion à claude.ai ; elle se ferme seule une fois connecté.
    class LoginForm : Form
    {
        readonly TrayApp app;
        readonly WebView2 view = new WebView2();
        readonly Timer poll = new Timer();
        const string LoginJS = @"(async () => {
  try { const r = await fetch('/api/organizations', { credentials: 'include' }); chrome.webview.postMessage(JSON.stringify({ kind: 'login', status: r.status })); }
  catch (e) { }
})();";

        public LoginForm(TrayApp a)
        {
            app = a;
            Text = "Connexion à Claude";
            StartPosition = FormStartPosition.CenterScreen;
            float sc;
            using (var g = CreateGraphics()) sc = g.DpiX / 96f;
            ClientSize = new Size((int)(480 * sc), (int)(720 * sc));
            view.Dock = DockStyle.Fill;
            Controls.Add(view);
            Init();
        }

        async void Init()
        {
            try
            {
                await view.EnsureCoreWebView2Async(app.Env);
                view.CoreWebView2.WebMessageReceived += (s, e) =>
                {
                    try
                    {
                        var o = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(e.TryGetWebMessageAsString());
                        if (o.ContainsKey("status") && Convert.ToInt32(o["status"]) == 200)
                        {
                            poll.Stop();
                            app.OnLoggedIn();
                            Close();
                        }
                    }
                    catch { }
                };
                view.CoreWebView2.Navigate("https://claude.ai/login");
                poll.Interval = 2000;
                poll.Tick += (s, e) =>
                {
                    if (view.CoreWebView2 == null || view.Source == null) return;
                    if (!view.Source.Host.EndsWith("claude.ai")) return;
                    view.CoreWebView2.ExecuteScriptAsync(LoginJS);
                };
                poll.Start();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Impossible d'ouvrir la connexion : " + ex.Message, "Claude Usage");
                Close();
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            poll.Stop();
            poll.Dispose();
            view.Dispose();
            base.OnFormClosed(e);
        }
    }
}
