﻿// Claude Usage pour Windows : icône dans la zone de notification qui montre l'utilisation Claude
// (session de 5 h et semaine), avec prévisions, historique, statistiques Claude Code et plusieurs comptes.
// Écrit en C# 5 pour être compilé par le csc.exe fourni avec Windows (.NET Framework 4.x).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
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
    // ---------------------------------------------------------------- Textes FR / EN

    static class L
    {
        public static readonly bool Fr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "fr";
        public static readonly CultureInfo Culture = Fr ? new CultureInfo("fr-FR") : new CultureInfo("en-US");
        public static string T(string fr, string en) { return Fr ? fr : en; }
    }

    class Period { public double? Pct; public DateTime? Reset; }

    static class Native
    {
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr handle);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    }

    static class Theme
    {
        public static readonly Color Session = Color.FromArgb(217, 119, 87);
        public static readonly Color Week = Color.FromArgb(91, 141, 239);
        public static readonly Color Model = Color.FromArgb(156, 120, 230);
        public static readonly Color Hot = Color.FromArgb(255, 90, 80);
        public static readonly Color Warn = Color.FromArgb(245, 166, 35);
        public static readonly Color Ok = Color.FromArgb(70, 190, 110);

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
        public static Color ValueColor(double p, Color normal) { return p >= 90 ? Hot : p >= 70 ? Warn : normal; }
    }

    static class Settings
    {
        const string Key = @"Software\ClaudeUsage";
        public static string Get(string name)
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(Key)) return k == null ? null : k.GetValue(name) as string; }
            catch { return null; }
        }
        public static void Set(string name, string value)
        {
            try { using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue(name, value); } catch { }
        }
        public static bool Flag(string name, bool def)
        {
            string v = Get(name);
            return v == null ? def : v == "1";
        }
        public static void SetFlag(string name, bool on) { Set(name, on ? "1" : "0"); }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool created;
            using (var mutex = new System.Threading.Mutex(true, "ClaudeUsageTray", out created))
            {
                if (!created) return;
                try { Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); }
                catch { try { Native.SetProcessDPIAware(); } catch { } }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                Application.Run(new TrayApp());
            }
        }
    }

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
            get { var cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; }
        }
    }

    // Fenêtre invisible qui reçoit le raccourci clavier global.
    class HotKeyWindow : NativeWindow, IDisposable
    {
        public event Action Pressed;
        bool registered;
        public HotKeyWindow() { CreateHandle(new CreateParams()); }
        public bool Register()
        {
            // Ctrl + Alt + Maj + C
            registered = Native.RegisterHotKey(Handle, 1, 0x0002 | 0x0001 | 0x0004 | 0x4000, (uint)Keys.C);
            return registered;
        }
        public void Unregister() { if (registered) Native.UnregisterHotKey(Handle, 1); registered = false; }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 && Pressed != null) Pressed();
            base.WndProc(ref m);
        }
        public void Dispose() { Unregister(); DestroyHandle(); }
    }

    // ---------------------------------------------------------------- Historique et prévisions

    class Sample { public DateTime Time; public double? P5, P7; public DateTime? R5, R7; }

    class History
    {
        readonly string path;
        public readonly List<Sample> Samples = new List<Sample>();

        public History(string accountId)
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeUsage");
            path = Path.Combine(dir, "history-" + accountId + ".csv");
            try
            {
                if (File.Exists(path))
                    foreach (var line in File.ReadAllLines(path))
                    {
                        var s = Parse(line);
                        if (s != null) Samples.Add(s);
                    }
            }
            catch { }
        }

        static double? D(string s)
        {
            double v;
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? (double?)v : null;
        }
        static DateTime? Unix(string s)
        {
            long v;
            if (!long.TryParse(s, out v) || v <= 0) return null;
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(v).ToLocalTime();
        }
        static string U(DateTime? d)
        {
            if (!d.HasValue) return "0";
            return ((long)(d.Value.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds).ToString(CultureInfo.InvariantCulture);
        }
        static string N(double? v) { return v.HasValue ? v.Value.ToString("0.##", CultureInfo.InvariantCulture) : ""; }

        static Sample Parse(string line)
        {
            var f = line.Split(';');
            if (f.Length < 5) return null;
            var t = Unix(f[0]);
            if (!t.HasValue) return null;
            return new Sample { Time = t.Value, P5 = D(f[1]), P7 = D(f[2]), R5 = Unix(f[3]), R7 = Unix(f[4]) };
        }

        public void Add(Period p5, Period p7)
        {
            var s = new Sample
            {
                Time = DateTime.Now,
                P5 = p5 == null ? null : p5.Pct,
                P7 = p7 == null ? null : p7.Pct,
                R5 = p5 == null ? null : p5.Reset,
                R7 = p7 == null ? null : p7.Reset
            };
            Samples.Add(s);
            DateTime cutoff = DateTime.Now.AddDays(-8);
            Samples.RemoveAll(x => x.Time < cutoff);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllLines(path, Samples.Select(x => U(x.Time) + ";" + N(x.P5) + ";" + N(x.P7) + ";" + U(x.R5) + ";" + U(x.R7)).ToArray());
            }
            catch { }
        }

        public void Delete() { try { File.Delete(path); } catch { } }

        static bool SameWindow(DateTime? a, DateTime? b)
        {
            return a.HasValue && b.HasValue && Math.Abs((a.Value - b.Value).TotalMinutes) < 3;
        }

        // Prévision : vitesse de consommation récente dans la fenêtre en cours, projetée jusqu'à 100 %.
        public string Forecast(bool week, Period now)
        {
            if (now == null || !now.Pct.HasValue || !now.Reset.HasValue) return null;
            double p = now.Pct.Value;
            if (p >= 100) return L.T("Limite atteinte", "Limit reached");
            TimeSpan lookback = week ? TimeSpan.FromHours(24) : TimeSpan.FromMinutes(90);
            var pts = Samples.Where(s => (week ? SameWindow(s.R7, now.Reset) : SameWindow(s.R5, now.Reset))
                                         && s.Time > DateTime.Now - lookback && (week ? s.P7.HasValue : s.P5.HasValue)).ToList();
            if (pts.Count < 2) return null;
            var first = pts[0];
            double p0 = week ? first.P7.Value : first.P5.Value;
            double hours = (DateTime.Now - first.Time).TotalHours;
            if (hours < 0.15) return null;
            double rate = (p - p0) / hours;   // points de % par heure
            if (rate <= 0.05) return L.T("Rythme calme : pas de risque d'atteindre la limite", "Quiet pace: no risk of hitting the limit");
            DateTime eta = DateTime.Now.AddHours((100 - p) / rate);
            if (eta >= now.Reset.Value) return L.T("À ce rythme, tu n'atteindras pas la limite", "At this pace you won't hit the limit");
            string when = (eta.Date == DateTime.Today ? "" : eta.ToString("ddd ", L.Culture)) + eta.ToString("HH:mm", L.Culture);
            return L.T("À ce rythme, limite atteinte vers ", "At this pace, limit reached around ") + when;
        }

        // Points de % de la session consommés, par heure de la journée, sur 7 jours.
        public double[] BusyHours()
        {
            var h = new double[24];
            DateTime cutoff = DateTime.Now.AddDays(-7);
            for (int i = 1; i < Samples.Count; i++)
            {
                var a = Samples[i - 1]; var b = Samples[i];
                if (b.Time < cutoff || !a.P5.HasValue || !b.P5.HasValue || !SameWindow(a.R5, b.R5)) continue;
                double d = b.P5.Value - a.P5.Value;
                if (d > 0) h[b.Time.Hour] += d;
            }
            return h;
        }

        // Utilisation hebdomadaire sur 7 jours (pour la courbe).
        public List<KeyValuePair<DateTime, double>> WeekCurve()
        {
            DateTime cutoff = DateTime.Now.AddDays(-7);
            return Samples.Where(s => s.Time >= cutoff && s.P7.HasValue)
                          .Select(s => new KeyValuePair<DateTime, double>(s.Time, s.P7.Value)).ToList();
        }
    }

    // ---------------------------------------------------------------- Statistiques Claude Code (journaux locaux)

    class CodeStats
    {
        public long Tokens;
        public int Messages;
        public List<KeyValuePair<string, long>> Projects = new List<KeyValuePair<string, long>>();

        static readonly Regex RxTs = new Regex("\"timestamp\"\\s*:\\s*\"([^\"]+)\"");
        static readonly Regex RxCwd = new Regex("\"cwd\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
        static readonly Regex RxMsgId = new Regex("\"message\"\\s*:\\s*\\{[^{}]*?\"id\"\\s*:\\s*\"([^\"]+)\"");
        static readonly Regex RxReq = new Regex("\"requestId\"\\s*:\\s*\"([^\"]+)\"");
        static readonly string[] Fields = { "input_tokens", "output_tokens", "cache_creation_input_tokens", "cache_read_input_tokens" };

        public static string ProjectsDir()
        {
            string cfg = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            string root = !string.IsNullOrEmpty(cfg) ? cfg : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            return Path.Combine(root, "projects");
        }

        public static CodeStats Today()
        {
            string dir = ProjectsDir();
            if (!Directory.Exists(dir)) return null;
            var stats = new CodeStats();
            var seen = new HashSet<string>();
            var perProject = new Dictionary<string, long>();
            DateTime today = DateTime.Today;
            foreach (var file in Directory.EnumerateFiles(dir, "*.jsonl", SearchOption.AllDirectories))
            {
                try
                {
                    if (File.GetLastWriteTime(file) < today) continue;
                    string fallback = Path.GetFileName(Path.GetDirectoryName(file));
                    using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var sr = new StreamReader(fs))
                    {
                        string line;
                        while ((line = sr.ReadLine()) != null)
                        {
                            if (line.IndexOf("\"usage\"", StringComparison.Ordinal) < 0) continue;
                            var ts = RxTs.Match(line);
                            DateTimeOffset dto;
                            if (!ts.Success || !DateTimeOffset.TryParse(ts.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out dto)) continue;
                            if (dto.LocalDateTime.Date != today) continue;
                            var mid = RxMsgId.Match(line); var req = RxReq.Match(line);
                            if (mid.Success)
                            {
                                string key = mid.Groups[1].Value + "|" + (req.Success ? req.Groups[1].Value : "");
                                if (!seen.Add(key)) continue;
                            }
                            long total = 0;
                            foreach (var f in Fields)
                            {
                                var m = Regex.Match(line, "\"" + f + "\"\\s*:\\s*(\\d+)");
                                if (m.Success) total += long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                            }
                            if (total == 0) continue;
                            var cwd = RxCwd.Match(line);
                            string project = cwd.Success ? Path.GetFileName(Regex.Unescape(cwd.Groups[1].Value).TrimEnd('\\', '/')) : fallback;
                            if (string.IsNullOrEmpty(project)) project = fallback;
                            stats.Tokens += total;
                            stats.Messages++;
                            long cur;
                            perProject.TryGetValue(project, out cur);
                            perProject[project] = cur + total;
                        }
                    }
                }
                catch { }
            }
            stats.Projects = perProject.OrderByDescending(kv => kv.Value).Take(3).ToList();
            return stats;
        }

        public static string Fmt(long n)
        {
            if (n >= 1000000) return (n / 1000000.0).ToString("0.0", L.Culture) + " M";
            if (n >= 1000) return (n / 1000.0).ToString("0", L.Culture) + " k";
            return n.ToString(L.Culture);
        }
    }

    // ---------------------------------------------------------------- Un compte claude.ai

    class Account
    {
        public string Id, Name;
        public CoreWebView2Environment Env;
        public readonly WebView2 Web = new WebView2();
        public bool Ready, Pending, Loading, NeedsLogin, AutoLoginShown, OpenLoginWhenReady;
        public DateTime LoadingSince;
        public Period P5, P7;
        public readonly List<KeyValuePair<string, double>> Extras = new List<KeyValuePair<string, double>>();
        public DateTime? Updated;
        public string Status = L.T("Chargement…", "Loading…");
        public string LastDiag = L.T("(aucune réponse reçue pour l'instant)", "(no response received yet)");
        public History History;
        public readonly Dictionary<string, int> Notified = new Dictionary<string, int>();
        public DateTime? LastReset5;
        public double LastP5;

        public string Folder
        {
            get
            {
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeUsage");
                return Id == "default" ? Path.Combine(root, "WebView2") : Path.Combine(root, "WebView2-" + Id);
            }
        }
    }

    // ---------------------------------------------------------------- Application

    class TrayApp : ApplicationContext
    {
        public static readonly string AppVersion = BuildInfo.Version;
        const string Repo = "ybabais/claude-usage-bar";

        public const string UsageJS = @"(async () => {
  const send = (o) => chrome.webview.postMessage(JSON.stringify(o));
  const norm = (b) => {
    if (!b || b.five_hour || b.seven_day || !Array.isArray(b.limits)) return b;
    const out = Object.assign({}, b);
    for (const l of b.limits) {
      if (!l || typeof l !== 'object') continue;
      const txt = JSON.stringify([Object.keys(l), Object.values(l).filter(v => typeof v === 'string' && !/\d{4}-\d\d-\d\dT/.test(v))]).toLowerCase();
      const model = (txt.match(/opus|sonnet|haiku/) || [null])[0];
      const kind = /5h|five|hour|session/.test(txt) ? 'five_hour' : /7d|seven|week/.test(txt) ? (model ? 'seven_day_' + model : 'seven_day') : null;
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
    let who = null;
    try { const a = await fetch('/api/account', { credentials: 'include' }); if (a.ok) { const j = await a.json(); who = j.email_address || j.full_name || j.display_name || null; } } catch (e) { }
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
      if (r.ok && body && (body.five_hour || body.seven_day)) { send({ kind: 'usage', status: 200, body: body, who: who, diag: diag }); return; }
      if (!first) first = { status: r.status, body: body };
    }
    send({ kind: 'usage', status: first ? first.status : 404, body: first ? first.body : null, who: who, diag: diag });
  } catch (e) { send({ kind: 'usage', status: 0, diag: { error: String(e) } }); }
})();";

        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip ctx = new ContextMenuStrip();
        readonly Flyout flyout;
        readonly HiddenHost host = new HiddenHost();
        readonly HotKeyWindow hotkey = new HotKeyWindow();
        readonly Timer refreshTimer = new Timer(), tickTimer = new Timer(), promoteTimer = new Timer(), slowTimer = new Timer();
        int promoteTries;
        IntPtr iconHandle = IntPtr.Zero;
        LoginForm login;

        public readonly List<Account> Accounts = new List<Account>();
        public Account Active;
        public CodeStats Code;
        public string LatestVersion, LatestUrl;
        public string StatusIndicator = "", StatusText;

        ToolStripMenuItem statusItem, connectItem, updateItem, accountsMenu, styleMenu, startupItem, pinItem, notifItem, hotkeyItem, autoUpdateItem;
        string iconStyle;
        float wavePhase;
        readonly Timer animTimer = new Timer();

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public TrayApp()
        {
            iconStyle = Settings.Get("IconStyle") ?? "bars";
            animTimer.Interval = 120;
            animTimer.Tick += (s, e) => { wavePhase += 0.35f; UpdateIcon(); };
            if (iconStyle == "water") animTimer.Start();
            LoadAccounts();
            BuildMenu();
            tray.ContextMenuStrip = ctx;
            tray.Text = "Claude Usage";
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ToggleFlyout(); };
            flyout = new Flyout(this);
            UpdateIcon();
            tray.Visible = true;
            SystemEvents.UserPreferenceChanged += (s, e) => UpdateIcon();

            host.Show();
            foreach (var a in Accounts) InitWeb(a);

            hotkey.Pressed += NewChat;
            if (Settings.Flag("HotKey", true)) hotkey.Register();

            promoteTimer.Interval = 3000;
            promoteTimer.Tick += (s, e) => { promoteTries++; if (AutoPromote() || promoteTries >= 20) promoteTimer.Stop(); };
            promoteTimer.Start();

            refreshTimer.Interval = 5 * 60 * 1000;
            refreshTimer.Tick += (s, e) => { RefreshAll(); RefreshCode(); CheckStatus(); };
            refreshTimer.Start();
            tickTimer.Interval = 60 * 1000;
            tickTimer.Tick += (s, e) => UpdateUI();
            tickTimer.Start();
            slowTimer.Interval = 6 * 60 * 60 * 1000;
            slowTimer.Tick += (s, e) => CheckUpdate();
            slowTimer.Start();

            RefreshAll();
            RefreshCode();
            CheckStatus();
            CheckUpdate();
        }

        // ---- Comptes ----

        void LoadAccounts()
        {
            string raw = Settings.Get("Accounts");
            if (!string.IsNullOrEmpty(raw))
                foreach (var part in raw.Split(';'))
                {
                    var f = part.Split('|');
                    if (f.Length >= 1 && f[0].Length > 0)
                        Accounts.Add(NewAccount(f[0], f.Length > 1 ? f[1] : null));
                }
            if (Accounts.Count == 0) Accounts.Add(NewAccount("default", null));
            string active = Settings.Get("ActiveAccount");
            Active = Accounts.FirstOrDefault(a => a.Id == active) ?? Accounts[0];
        }

        Account NewAccount(string id, string name)
        {
            var a = new Account { Id = id, Name = string.IsNullOrEmpty(name) ? null : name };
            a.History = new History(id);
            return a;
        }

        void SaveAccounts()
        {
            Settings.Set("Accounts", string.Join(";", Accounts.Select(a => a.Id + "|" + (a.Name ?? "").Replace("|", " ").Replace(";", " ")).ToArray()));
            Settings.Set("ActiveAccount", Active.Id);
        }

        public string DisplayName(Account a)
        {
            if (!string.IsNullOrEmpty(a.Name)) return a.Name;
            return L.T("Compte ", "Account ") + (Accounts.IndexOf(a) + 1);
        }

        void AddAccount()
        {
            var a = NewAccount(Guid.NewGuid().ToString("N").Substring(0, 8), null);
            Accounts.Add(a);
            Active = a;
            SaveAccounts();
            a.AutoLoginShown = true;
            a.OpenLoginWhenReady = true;
            InitWeb(a);
            UpdateUI();
        }

        void RemoveAccount(Account a)
        {
            if (Accounts.Count <= 1) return;
            Accounts.Remove(a);
            if (Active == a) Active = Accounts[0];
            SaveAccounts();
            try { host.Controls.Remove(a.Web); a.Web.Dispose(); } catch { }
            a.History.Delete();
            string folder = a.Folder;
            Task.Run(() => { System.Threading.Thread.Sleep(3000); try { Directory.Delete(folder, true); } catch { } });
            UpdateUI();
        }

        public void SelectAccount(Account a)
        {
            Active = a;
            SaveAccounts();
            UpdateUI();
        }

        async void InitWeb(Account a)
        {
            try
            {
                a.Env = await CoreWebView2Environment.CreateAsync(null, a.Folder);
                a.Web.Size = new Size(800, 600);
                host.Controls.Add(a.Web);
                await a.Web.EnsureCoreWebView2Async(a.Env);
                a.Web.CoreWebView2.WebMessageReceived += (s, e) => OnMessage(a, e);
                a.Web.CoreWebView2.NavigationCompleted += (s, e) => { a.Ready = true; if (a.Pending) FetchWeb(a); };
                a.Web.CoreWebView2.Navigate("https://claude.ai/settings/usage");
                if (a.OpenLoginWhenReady) { a.OpenLoginWhenReady = false; OpenLogin(a); }
            }
            catch (Exception ex)
            {
                a.Loading = false;
                a.Status = L.T("Composant Edge WebView2 manquant : ", "Edge WebView2 component missing: ") + ex.Message;
                UpdateUI();
            }
        }

        // ---- Lecture de l'utilisation ----

        public void RefreshAll() { foreach (var a in Accounts) Refresh(a); }

        public void Refresh(Account a)
        {
            if (a.Loading && (DateTime.Now - a.LoadingSince).TotalSeconds < 40) return;
            a.Loading = true;
            a.LoadingSince = DateTime.Now;
            a.Status = L.T("Actualisation…", "Refreshing…");
            UpdateUI();
            // Le jeton Claude Code n'identifie pas le compte : on ne l'utilise qu'avec un seul compte.
            string token = Accounts.Count == 1 ? ReadClaudeCodeToken() : null;
            if (token != null) FetchOAuth(a, token); else FetchWeb(a);
        }

        static string ReadClaudeCodeToken()
        {
            try
            {
                string path = Path.Combine(Path.GetDirectoryName(CodeStats.ProjectsDir()), ".credentials.json");
                if (!File.Exists(path)) return null;
                var j = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
                var o = j["claudeAiOauth"] as Dictionary<string, object>;
                return o == null ? null : o["accessToken"] as string;
            }
            catch { return null; }
        }

        static HttpClient Http()
        {
            var c = new HttpClient();
            c.Timeout = TimeSpan.FromSeconds(15);
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ClaudeUsageBar/" + AppVersion);
            return c;
        }

        async void FetchOAuth(Account a, string token)
        {
            int code = 0;
            string body = null;
            try
            {
                using (var c = Http())
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/api/oauth/usage");
                    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                    req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
                    var resp = await c.SendAsync(req);
                    code = (int)resp.StatusCode;
                    body = await resp.Content.ReadAsStringAsync();
                }
            }
            catch { code = -1; }
            Dictionary<string, object> j = null;
            try { if (body != null) j = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body); } catch { }
            if (code != 200 || j == null || (ParsePeriod(j, "five_hour") == null && ParsePeriod(j, "seven_day") == null)) { FetchWeb(a); return; }
            a.Loading = false;
            a.LastDiag = body;
            Handle(a, code, j, null);
        }

        void FetchWeb(Account a)
        {
            if (!a.Ready || a.Web.CoreWebView2 == null) { a.Pending = true; return; }
            a.Pending = false;
            a.Web.CoreWebView2.ExecuteScriptAsync(UsageJS);
        }

        void OnMessage(Account a, CoreWebView2WebMessageReceivedEventArgs e)
        {
            Dictionary<string, object> obj;
            try { obj = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(e.TryGetWebMessageAsString()); }
            catch { return; }
            a.Loading = false;
            a.LastDiag = e.TryGetWebMessageAsString();
            int status = obj.ContainsKey("status") && obj["status"] != null ? Convert.ToInt32(obj["status"]) : 0;
            string who = obj.ContainsKey("who") ? obj["who"] as string : null;
            Handle(a, status, obj.ContainsKey("body") ? obj["body"] as Dictionary<string, object> : null, who);
        }

        static Period ParsePeriod(Dictionary<string, object> j, string key)
        {
            object raw;
            if (j == null || !j.TryGetValue(key, out raw)) return null;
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

        void Handle(Account a, int code, Dictionary<string, object> j, string who)
        {
            if (code == 200 && j != null)
            {
                a.P5 = ParsePeriod(j, "five_hour");
                a.P7 = ParsePeriod(j, "seven_day");
                a.Extras.Clear();
                foreach (var kv in new[] { new[] { "seven_day_opus", "Opus" }, new[] { "seven_day_sonnet", "Sonnet" }, new[] { "seven_day_haiku", "Haiku" } })
                {
                    var p = ParsePeriod(j, kv[0]);
                    if (p != null && p.Pct.HasValue) a.Extras.Add(new KeyValuePair<string, double>(kv[1] + L.T(" · semaine", " · week"), p.Pct.Value));
                }
                object ex;
                if (j.TryGetValue("extra_usage", out ex) && ex is Dictionary<string, object>)
                {
                    var x = (Dictionary<string, object>)ex;
                    var p = ParsePeriod(j, "extra_usage");
                    if (x.ContainsKey("is_enabled") && x["is_enabled"] is bool && (bool)x["is_enabled"] && p != null && p.Pct.HasValue)
                        a.Extras.Add(new KeyValuePair<string, double>(L.T("Usage supplémentaire", "Extra usage"), p.Pct.Value));
                }
                if (!string.IsNullOrEmpty(who) && a.Name != who) { a.Name = who; SaveAccounts(); }
                a.Updated = DateTime.Now;
                a.NeedsLogin = false;
                a.Status = null;
                if (a.P5 == null && a.P7 == null)
                    a.Status = L.T("Aucune limite pour ce compte (offre gratuite ?)", "No limits for this account (free plan?)");
                else
                {
                    a.History.Add(a.P5, a.P7);
                    Notify(a);
                }
            }
            else if (code == 401 || code == 403) { NotConnected(a); return; }
            else if (code == 429) a.Status = L.T("Trop de requêtes, nouvel essai dans 5 min", "Too many requests, retrying in 5 min");
            else if (code == 0 || code == -1) a.Status = L.T("Pas de connexion Internet", "No internet connection");
            else a.Status = L.T("Erreur ", "Error ") + code;
            UpdateUI();
        }

        void NotConnected(Account a)
        {
            a.Loading = false;
            a.NeedsLogin = true;
            a.Status = L.T("Non connecté à ton compte Claude", "Not signed in to your Claude account");
            UpdateUI();
            if (!a.AutoLoginShown) { a.AutoLoginShown = true; OpenLogin(a); }
        }

        // ---- Notifications ----

        void Notify(Account a)
        {
            if (!Settings.Flag("Notifications", true)) return;
            string prefix = Accounts.Count > 1 ? DisplayName(a) + " — " : "";
            // Réinitialisation de la session : nouvelle fenêtre de 5 h alors que l'ancienne avait servi.
            if (a.P5 != null && a.P5.Reset.HasValue)
            {
                if (a.LastReset5.HasValue && Math.Abs((a.P5.Reset.Value - a.LastReset5.Value).TotalMinutes) > 30 && a.LastP5 >= 5)
                    Toast(prefix + L.T("Session réinitialisée", "Session reset"),
                          L.T("Ta limite de 5 h est de nouveau disponible : tu peux reprendre.", "Your 5-hour limit is available again: you can get back to it."));
                a.LastReset5 = a.P5.Reset;
                a.LastP5 = a.P5.Pct ?? 0;
            }
            Threshold(a, "5", a.P5, prefix + L.T("Session (5 h)", "Session (5 h)"));
            Threshold(a, "7", a.P7, prefix + L.T("Semaine", "Week"));
        }

        void Threshold(Account a, string key, Period p, string label)
        {
            if (p == null || !p.Pct.HasValue) return;
            int level = p.Pct.Value >= 95 ? 95 : p.Pct.Value >= 80 ? 80 : 0;
            string k = key + "|" + (p.Reset.HasValue ? p.Reset.Value.ToString("yyyyMMddHH") : "");
            int prev;
            a.Notified.TryGetValue(k, out prev);
            if (level > prev)
            {
                a.Notified[k] = level;
                Toast(label + " : " + Math.Round(p.Pct.Value) + " %", L.T("Réinitialisation : ", "Resets: ") + ResetText(p.Reset, true).ToLower(L.Culture));
            }
        }

        void Toast(string title, string text)
        {
            try { tray.ShowBalloonTip(6000, title, text, ToolTipIcon.None); } catch { }
        }

        // ---- Statut des services, mises à jour, Claude Code ----

        async void CheckStatus()
        {
            foreach (var url in new[] { "https://status.claude.com/api/v2/status.json", "https://status.anthropic.com/api/v2/status.json" })
            {
                try
                {
                    using (var c = Http())
                    {
                        string body = await c.GetStringAsync(url);
                        var j = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body);
                        var st = j["status"] as Dictionary<string, object>;
                        StatusIndicator = (st["indicator"] as string) ?? "";
                        StatusText = StatusIndicator == "none"
                            ? L.T("Tous les services Claude fonctionnent", "All Claude services operational")
                            : L.T("Incident en cours : ", "Ongoing incident: ") + (st["description"] as string);
                        UpdateUI();
                        return;
                    }
                }
                catch { }
            }
        }

        async void CheckUpdate()
        {
            try
            {
                using (var c = Http())
                {
                    string body = await c.GetStringAsync("https://api.github.com/repos/" + Repo + "/releases/latest");
                    var j = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body);
                    string tag = ((j["tag_name"] as string) ?? "").TrimStart('v');
                    Version latest, current;
                    if (Version.TryParse(tag, out latest) && Version.TryParse(AppVersion, out current) && current.Major + current.Minor + current.Build > 0 && latest > current)
                    {
                        bool first = LatestVersion != tag;
                        LatestVersion = tag;
                        LatestUrl = j["html_url"] as string;
                        string setupUrl = null, sumsUrl = null;
                        var assets = j.ContainsKey("assets") ? j["assets"] as System.Collections.IEnumerable : null;
                        if (assets != null)
                            foreach (var o in assets)
                            {
                                var asset = o as Dictionary<string, object>;
                                if (asset == null) continue;
                                string name = asset["name"] as string, url = asset["browser_download_url"] as string;
                                if (name == "ClaudeUsage-Setup.exe") setupUrl = url;
                                if (name == "SHA256SUMS.txt") sumsUrl = url;
                            }
                        if (Settings.Flag("AutoUpdate", true) && setupUrl != null && sumsUrl != null && !updating)
                            InstallUpdate(tag, setupUrl, sumsUrl);
                        else if (first)
                            Toast(L.T("Mise à jour disponible", "Update available"), "Claude Usage " + tag + L.T(" est disponible.", " is available."));
                        UpdateUI();
                    }
                }
            }
            catch { }
        }

        public void OpenUpdate() { Open(LatestUrl ?? "https://github.com/" + Repo + "/releases/latest"); }

        bool updating;

        // Mise à jour automatique : télécharge l'installateur, vérifie son empreinte SHA-256 publiée avec la release,
        // le lance en mode silencieux (il ferme l'app, la remplace et la relance), puis quitte.
        async void InstallUpdate(string tag, string setupUrl, string sumsUrl)
        {
            updating = true;
            try
            {
                byte[] setup;
                string sums;
                using (var c = Http())
                {
                    c.Timeout = TimeSpan.FromMinutes(5);
                    sums = await c.GetStringAsync(sumsUrl);
                    setup = await c.GetByteArrayAsync(setupUrl);
                }
                string expected = null;
                foreach (var line in sums.Split('\n'))
                {
                    var parts = line.Trim().Split(new[] { ' ', '*' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 2 && parts[1] == "ClaudeUsage-Setup.exe") expected = parts[0].ToLowerInvariant();
                }
                string actual;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                    actual = BitConverter.ToString(sha.ComputeHash(setup)).Replace("-", "").ToLowerInvariant();
                if (expected == null || expected != actual) throw new Exception("checksum");
                string path = Path.Combine(Path.GetTempPath(), "ClaudeUsage-Setup-" + tag + ".exe");
                File.WriteAllBytes(path, setup);
                Toast(L.T("Mise à jour vers ", "Updating to ") + tag, L.T("Claude Usage redémarre dans quelques secondes.", "Claude Usage will restart in a few seconds."));
                await Task.Delay(1500);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = true });
                Quit();
            }
            catch
            {
                updating = false;
                Toast(L.T("Mise à jour disponible", "Update available"), "Claude Usage " + tag + L.T(" est disponible.", " is available."));
            }
        }

        void RefreshCode()
        {
            var ctxSync = System.Threading.SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            Task.Run(() =>
            {
                CodeStats s = null;
                try { s = CodeStats.Today(); } catch { }
                ctxSync.Post(_ => { Code = s; UpdateUI(); }, null);
            });
        }

        // ---- Connexion ----

        public void OpenLogin(Account a)
        {
            if (a.Env == null) { a.OpenLoginWhenReady = true; return; }
            if (login != null && !login.IsDisposed) { login.Close(); }
            login = new LoginForm(this, a);
            login.Show();
            login.Activate();
        }

        public void OnLoggedIn(Account a)
        {
            a.Ready = false;
            a.Pending = true;
            a.Loading = true;
            a.LoadingSince = DateTime.Now;
            a.Status = L.T("Actualisation…", "Refreshing…");
            UpdateUI();
            if (a.Web.CoreWebView2 != null) a.Web.CoreWebView2.Reload();
        }

        void Logout(Account a)
        {
            if (a.Web.CoreWebView2 != null)
            {
                a.Web.CoreWebView2.CookieManager.DeleteAllCookies();
                a.Ready = false;
                a.Web.CoreWebView2.Reload();
            }
            a.P5 = null; a.P7 = null; a.Extras.Clear(); a.Updated = null;
            a.NeedsLogin = true;
            a.Status = L.T("Déconnecté", "Signed out");
            UpdateUI();
        }

        // ---- Menu (clic droit) ----

        ToolStripMenuItem Item(string text, Action act)
        {
            return new ToolStripMenuItem(text, null, (s, e) => act());
        }

        void BuildMenu()
        {
            statusItem = new ToolStripMenuItem("") { Enabled = false };
            connectItem = Item(L.T("Se connecter à Claude…", "Sign in to Claude…"), () => OpenLogin(Active));
            updateItem = Item("", OpenUpdate);
            accountsMenu = new ToolStripMenuItem(L.T("Comptes", "Accounts"));
            styleMenu = new ToolStripMenuItem(L.T("Style de l'icône", "Icon style"));
            foreach (var st in IconStyles.All)
            {
                string id = st[0];
                var it = Item(L.T(st[1], st[2]), () => SetStyle(id));
                it.Tag = id;
                styleMenu.DropDownItems.Add(it);
            }
            pinItem = Item(L.T("Toujours afficher dans la barre des tâches", "Always show on the taskbar"), () => SetPinned(!IsPinned()));
            startupItem = Item(L.T("Lancer au démarrage de Windows", "Start with Windows"), ToggleStartup);
            notifItem = Item(L.T("Notifications", "Notifications"), () => Settings.SetFlag("Notifications", !Settings.Flag("Notifications", true)));
            hotkeyItem = Item(L.T("Raccourci Ctrl+Alt+Maj+C → nouvelle conversation", "Ctrl+Alt+Shift+C shortcut → new chat"), () =>
            {
                bool on = !Settings.Flag("HotKey", true);
                Settings.SetFlag("HotKey", on);
                if (on) hotkey.Register(); else hotkey.Unregister();
            });
            autoUpdateItem = Item(L.T("Mises à jour automatiques", "Automatic updates"), () => Settings.SetFlag("AutoUpdate", !Settings.Flag("AutoUpdate", true)));
            var options = new ToolStripMenuItem(L.T("Options", "Options"));
            options.DropDownItems.AddRange(new ToolStripItem[] { styleMenu, pinItem, startupItem, notifItem, hotkeyItem, autoUpdateItem });

            ctx.Items.Add(statusItem);
            ctx.Items.Add(connectItem);
            ctx.Items.Add(updateItem);
            ctx.Items.Add(new ToolStripSeparator());
            ctx.Items.Add(Item(L.T("Nouvelle conversation", "New chat"), NewChat));
            ctx.Items.Add(Item(L.T("Actualiser", "Refresh"), () => { RefreshAll(); RefreshCode(); CheckStatus(); }));
            ctx.Items.Add(Item(L.T("Ouvrir les réglages d'utilisation", "Open usage settings"), OpenUsagePage));
            ctx.Items.Add(Item(L.T("Copier le diagnostic", "Copy diagnostics"), () =>
            {
                try { Clipboard.SetText("Claude Usage " + AppVersion + "\r\n" + Active.LastDiag); } catch { }
            }));
            ctx.Items.Add(new ToolStripSeparator());
            ctx.Items.Add(accountsMenu);
            ctx.Items.Add(options);
            ctx.Items.Add(new ToolStripSeparator());
            ctx.Items.Add(Item(L.T("Quitter Claude Usage", "Quit Claude Usage"), Quit));
            ctx.Opening += (s, e) =>
            {
                foreach (ToolStripMenuItem it in styleMenu.DropDownItems) it.Checked = (string)it.Tag == iconStyle;
                startupItem.Checked = StartupEnabled();
                notifItem.Checked = Settings.Flag("Notifications", true);
                hotkeyItem.Checked = Settings.Flag("HotKey", true);
                autoUpdateItem.Checked = Settings.Flag("AutoUpdate", true);
                pinItem.Visible = TrayEntries().Count > 0;
                pinItem.Checked = IsPinned();
                BuildAccountsMenu();
            };
        }

        void BuildAccountsMenu()
        {
            accountsMenu.DropDownItems.Clear();
            foreach (var a in Accounts)
            {
                var acc = a;
                string pct = acc.P5 != null && acc.P5.Pct.HasValue ? "   " + Pct(acc.P5) + " · " + Pct(acc.P7) : "";
                var it = Item(DisplayName(acc) + pct, () => SelectAccount(acc));
                it.Checked = acc == Active;
                accountsMenu.DropDownItems.Add(it);
            }
            accountsMenu.DropDownItems.Add(new ToolStripSeparator());
            accountsMenu.DropDownItems.Add(Item(L.T("Ajouter un compte…", "Add an account…"), AddAccount));
            var logout = Item(L.T("Se déconnecter de ", "Sign out of ") + DisplayName(Active), () => Logout(Active));
            accountsMenu.DropDownItems.Add(logout);
            if (Accounts.Count > 1)
                accountsMenu.DropDownItems.Add(Item(L.T("Retirer ", "Remove ") + DisplayName(Active), () => RemoveAccount(Active)));
        }

        static void Open(string url)
        {
            try { System.Diagnostics.Process.Start(url); } catch { }
        }
        public void OpenUsagePage() { Open("https://claude.ai/settings/usage"); }
        public void NewChat() { Open("https://claude.ai/new"); }

        void ToggleFlyout()
        {
            if (flyout.Visible) { flyout.Hide(); return; }
            if ((DateTime.Now - flyout.ClosedAt).TotalMilliseconds < 300) return;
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
            if (t.TotalSeconds <= 0) return L.T("Réinitialisé", "Reset");
            int h = (int)t.TotalHours, m = t.Minutes;
            if (!longForm || h < 24) return L.T("Réinitialisation dans ", "Resets in ") + (h > 0 ? h + " h " : "") + m + " min";
            return L.T("Réinitialisation ", "Resets ") + d.Value.ToString(L.Fr ? "dddd HH:mm" : "dddd h:mm tt", L.Culture);
        }

        public void UpdateUI()
        {
            var a = Active;
            UpdateIcon();
            string tip = "Claude — 5 h : " + Pct(a.P5) + L.T(" · semaine : ", " · week: ") + Pct(a.P7);
            if (a.P5 == null && a.P7 == null && a.Status != null) tip = "Claude Usage — " + a.Status;
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            statusItem.Text = a.Status ?? (a.Updated.HasValue ? L.T("Mis à jour à ", "Updated at ") + a.Updated.Value.ToString("HH:mm") : "");
            connectItem.Visible = a.NeedsLogin;
            updateItem.Visible = LatestVersion != null;
            if (LatestVersion != null) updateItem.Text = L.T("⬆ Mettre à jour vers ", "⬆ Update to ") + LatestVersion + "…";
            if (flyout.Visible) flyout.Relayout();
        }

        void SetStyle(string id)
        {
            iconStyle = id;
            Settings.Set("IconStyle", id);
            if (id == "water") animTimer.Start(); else animTimer.Stop();
            UpdateIcon();
        }

        void UpdateIcon()
        {
            var a = Active;
            int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
            using (var bmp = new Bitmap(size, size))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    IconStyles.Draw(g, size, iconStyle, a.P5 == null ? null : a.P5.Pct, a.P7 == null ? null : a.P7.Pct, Theme.TaskbarDark, wavePhase);
                    if (LatestVersion != null || (StatusIndicator != "" && StatusIndicator != "none"))
                    {
                        // Petit point : orange si incident Claude, bleu si mise à jour disponible.
                        g.ResetTransform();
                        float d = Math.Max(4, size * 0.3f);
                        Color c = StatusIndicator != "" && StatusIndicator != "none" ? Theme.Warn : Theme.Week;
                        using (var b = new SolidBrush(c)) g.FillEllipse(b, size - d, 0, d, d);
                    }
                }
                IntPtr h = bmp.GetHicon();
                tray.Icon = Icon.FromHandle(h);
                if (iconHandle != IntPtr.Zero) Native.DestroyIcon(iconHandle);
                iconHandle = h;
            }
        }

        // ---- Icône toujours visible (Windows 11) ----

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

        bool AutoPromote()
        {
            if (Settings.Get("PinTray") == "0") return true;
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
            if (changed) { tray.Visible = false; tray.Visible = true; }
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
            Settings.SetFlag("PinTray", on);
            foreach (var path in TrayEntries())
                try { using (var k = Registry.CurrentUser.OpenSubKey(path, true)) if (k != null) k.SetValue("IsPromoted", on ? 1 : 0, RegistryValueKind.DWord); }
                catch { }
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
            hotkey.Dispose();
            if (iconHandle != IntPtr.Zero) Native.DestroyIcon(iconHandle);
            ExitThread();
        }
    }

    // ---------------------------------------------------------------- Styles de l'icône (dessinés sur une grille de 32 × 32)

    static class IconStyles
    {
        public static readonly string[][] All =
        {
            new[] { "rings", "Anneaux", "Rings" },
            new[] { "pie", "Camembert", "Pie" },
            new[] { "bars", "Deux barres", "Two bars" },
            new[] { "water", "Niveau d'eau (animé)", "Water level (animated)" },
            new[] { "classic", "Compteur de vitesse", "Speedometer" },
        };

        static readonly Color Green = Color.FromArgb(70, 190, 110);

        static Color Level(double p) { return p >= 90 ? Theme.Hot : p >= 70 ? Theme.Warn : Theme.Session; }

        static void Arc(Graphics g, Color c, float w, float cx, float cy, float r, float start, float sweep, bool round)
        {
            if (sweep <= 0) return;
            using (var pen = new Pen(c, w))
            {
                if (round) { pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; }
                g.DrawArc(pen, cx - r, cy - r, 2 * r, 2 * r, start, Math.Min(359.99f, sweep));
            }
        }

        static void Fill(Graphics g, Color c, GraphicsPath path) { using (var b = new SolidBrush(c)) g.FillPath(b, path); }

        static GraphicsPath RoundRect(float x, float y, float w, float h, float r)
        {
            var path = new GraphicsPath();
            r = Math.Min(r, Math.Min(w, h) / 2);
            if (r <= 0.01f) { path.AddRectangle(new RectangleF(x, y, w, h)); return path; }
            float d = 2 * r;
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        static float F(double? p) { return p.HasValue ? (float)Math.Max(0, Math.Min(1, p.Value / 100)) : 0f; }

        public static void Draw(Graphics g, int size, string style, double? p5, double? p7, bool dark, float phase)
        {
            g.ScaleTransform(size / 32f, size / 32f);
            Color fg = dark ? Color.White : Color.Black;
            Color tr = dark ? Color.FromArgb(77, 255, 255, 255) : Color.FromArgb(56, 0, 0, 0);
            float f5 = F(p5), f7 = F(p7);
            Color c5 = Level(p5 ?? 0);
            switch (style)
            {
                case "pie":
                    Arc(g, tr, 3.5f, 16, 16, 14, 0, 360, false);
                    if (p7.HasValue) Arc(g, Theme.Week, 3.5f, 16, 16, 14, -90, 360 * Math.Max(0.04f, f7), true);
                    using (var b = new SolidBrush(tr)) g.FillEllipse(b, 6.5f, 6.5f, 19, 19);
                    if (p5.HasValue && f5 > 0) using (var b = new SolidBrush(c5)) g.FillPie(b, 6.5f, 6.5f, 19, 19, -90, Math.Min(360f, 360 * f5));
                    break;
                case "bars":
                    using (var path = RoundRect(2, 2, 12, 28, 3)) Fill(g, tr, path);
                    using (var path = RoundRect(18, 2, 12, 28, 3)) Fill(g, tr, path);
                    if (p5.HasValue) { float h = Math.Max(2, 28 * f5); using (var path = RoundRect(2, 30 - h, 12, h, 3)) Fill(g, c5, path); }
                    if (p7.HasValue) { float h = Math.Max(2, 28 * f7); using (var path = RoundRect(18, 30 - h, 12, h, 3)) Fill(g, Theme.Week, path); }
                    break;
                case "water":
                    using (var b = new SolidBrush(tr)) g.FillEllipse(b, 4, 4, 24, 24);
                    if (p5.HasValue)
                    {
                        float level = 3 + 26 * (1 - f5);
                        var pts = new List<PointF>();
                        for (int x = 0; x <= 32; x++)
                            pts.Add(new PointF(x, level + 1.4f * (float)Math.Sin(x / 32.0 * 2 * Math.PI * 1.5 + phase)));
                        pts.Add(new PointF(32, 32));
                        pts.Add(new PointF(0, 32));
                        using (var clip = new GraphicsPath())
                        using (var wave = new GraphicsPath())
                        {
                            clip.AddEllipse(4, 4, 24, 24);
                            wave.AddPolygon(pts.ToArray());
                            var old = g.Clip;
                            g.SetClip(clip);
                            Fill(g, c5, wave);
                            g.Clip = old;
                        }
                    }
                    Arc(g, tr, 2.6f, 16, 16, 14.6f, 0, 360, false);
                    if (p7.HasValue) Arc(g, Theme.Week, 2.6f, 16, 16, 14.6f, -90, 360 * Math.Max(0.04f, f7), true);
                    break;
                case "classic":
                    Arc(g, Green, 4, 16, 16, 13, 135, 270 * 0.7f, false);
                    Arc(g, Theme.Warn, 4, 16, 16, 13, 135 + 270 * 0.7f, 270 * 0.2f, false);
                    Arc(g, Theme.Hot, 4, 16, 16, 13, 135 + 270 * 0.9f, 270 * 0.1f, false);
                    for (int i = 0; i <= 10; i++)
                    {
                        double a = (135 + 27 * i) * Math.PI / 180;
                        using (var pen = new Pen(tr, i % 5 == 0 ? 1.6f : 1f))
                            g.DrawLine(pen, 16 + 8.6f * (float)Math.Cos(a), 16 + 8.6f * (float)Math.Sin(a), 16 + 10.4f * (float)Math.Cos(a), 16 + 10.4f * (float)Math.Sin(a));
                    }
                    {
                        double a = (135 + 270 * f5) * Math.PI / 180;
                        using (var pen = new Pen(fg, 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawLine(pen, 16, 16, 16 + 11.5f * (float)Math.Cos(a), 16 + 11.5f * (float)Math.Sin(a));
                        using (var b = new SolidBrush(fg)) g.FillEllipse(b, 13.2f, 13.2f, 5.6f, 5.6f);
                    }
                    using (var path = RoundRect(5, 27.5f, 22, 3.2f, 1.6f)) Fill(g, tr, path);
                    if (p7.HasValue) using (var path = RoundRect(5, 27.5f, Math.Max(3, 22 * f7), 3.2f, 1.6f)) Fill(g, Theme.Week, path);
                    break;
                default: // rings
                    Arc(g, tr, 4.5f, 16, 16, 13, 0, 360, false);
                    if (p7.HasValue) Arc(g, Theme.Week, 4.5f, 16, 16, 13, -90, 360 * Math.Max(0.04f, f7), true);
                    Arc(g, tr, 4.5f, 16, 16, 6.4f, 0, 360, false);
                    if (p5.HasValue) Arc(g, Theme.Session, 4.5f, 16, 16, 6.4f, -90, 360 * Math.Max(0.04f, f5), true);
                    break;
            }
        }
    }

    // ---------------------------------------------------------------- Panneau façon Windows 11

    class Flyout : Form
    {
        readonly TrayApp app;
        float s = 1f;
        readonly List<KeyValuePair<Rectangle, Action>> links = new List<KeyValuePair<Rectangle, Action>>();
        int hover = -1;
        public DateTime ClosedAt = DateTime.MinValue;

        public Flyout(TrayApp a)
        {
            app = a;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            KeyPreview = true;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80;
                cp.ClassStyle |= 0x20000;
                return cp;
            }
        }

        int S(float v) { return (int)Math.Round(v * s); }

        public void ShowNearTray()
        {
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            Relayout();
            Show();
            Activate();
            try { int pref = 2; Native.DwmSetWindowAttribute(Handle, 33, ref pref, 4); } catch { }
        }

        public void Relayout()
        {
            int h;
            using (var bmp = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(bmp)) h = Layout(g, false, S(340));
            var screen = Screen.FromPoint(Cursor.Position);
            Rectangle wa = screen.WorkingArea, b = screen.Bounds;
            Size = new Size(S(340), Math.Min(h, wa.Height - S(24)));
            int x = wa.Right - Width - S(12), y = wa.Bottom - Height - S(12);
            if (wa.Top > b.Top) y = wa.Top + S(12);
            if (wa.Left > b.Left) x = wa.Left + S(12);
            Location = new Point(x, y);
            Invalidate();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            Hide();
            ClosedAt = DateTime.Now;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) Hide();
            if (e.KeyCode == Keys.F5) app.RefreshAll();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = links.FindIndex(l => l.Key.Contains(e.Location));
            if (h != hover) { hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int i = links.FindIndex(l => l.Key.Contains(e.Location));
            if (i >= 0) links[i].Value();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            Layout(e.Graphics, true, Width);
        }

        // Dessine (ou mesure si draw = false) tout le panneau et renvoie sa hauteur.
        int Layout(Graphics g, bool draw, int width)
        {
            bool dark = Theme.AppsDark;
            Color bg = dark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(249, 249, 249);
            Color ink = dark ? Color.FromArgb(240, 240, 240) : Color.FromArgb(26, 26, 26);
            Color mute = dark ? Color.FromArgb(160, 160, 160) : Color.FromArgb(100, 100, 100);
            Color line = dark ? Color.FromArgb(60, 60, 60) : Color.FromArgb(225, 225, 225);
            Color track = dark ? Color.FromArgb(62, 62, 62) : Color.FromArgb(222, 222, 222);
            Color hoverBg = dark ? Color.FromArgb(48, 48, 48) : Color.FromArgb(236, 236, 236);
            if (draw)
            {
                g.Clear(bg);
                using (var p = new Pen(line)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
                links.Clear();
            }
            var a = app.Active;
            int pad = S(16), y = S(14), w = width - 2 * pad;
            using (var title = new Font("Segoe UI Semibold", S(14), GraphicsUnit.Pixel))
            using (var body = new Font("Segoe UI Semibold", S(13), GraphicsUnit.Pixel))
            using (var text = new Font("Segoe UI", S(12.5f), GraphicsUnit.Pixel))
            using (var small = new Font("Segoe UI", S(11.5f), GraphicsUnit.Pixel))
            using (var inkB = new SolidBrush(ink))
            using (var muteB = new SolidBrush(mute))
            {
                // En-tête : titre + état des services Claude
                if (draw) g.DrawString(L.T("Utilisation Claude", "Claude usage"), title, inkB, pad, y);
                if (app.StatusText != null)
                {
                    Color dot = app.StatusIndicator == "none" ? Theme.Ok : app.StatusIndicator == "minor" ? Theme.Warn : Theme.Hot;
                    string st = app.StatusIndicator == "none" ? L.T("Services OK", "Services OK") : L.T("Incident", "Incident");
                    var sz = g.MeasureString(st, small);
                    float sx = pad + w - sz.Width;
                    if (draw)
                    {
                        using (var b = new SolidBrush(dot)) g.FillEllipse(b, sx - S(11), y + S(5), S(7), S(7));
                        g.DrawString(st, small, muteB, sx, y + S(1));
                    }
                    var r = new Rectangle((int)sx - S(14), y, (int)sz.Width + S(14), S(18));
                    Link(r, () => { Hide(); Process("https://status.claude.com"); }, draw);
                }
                y += S(24);
                if (app.Accounts.Count > 1)
                {
                    if (draw) g.DrawString(app.DisplayName(a), small, muteB, pad, y);
                    y += S(18);
                }

                // Bannière mise à jour
                if (app.LatestVersion != null)
                {
                    var r = new Rectangle(pad - S(6), y, w + S(12), S(28));
                    if (draw)
                    {
                        using (var b = new SolidBrush(Color.FromArgb(dark ? 50 : 30, Theme.Week)))
                        using (var path = RoundRect(r, S(6))) g.FillPath(b, path);
                        using (var b = new SolidBrush(Theme.Week))
                            g.DrawString(L.T("⬆ Version ", "⬆ Version ") + app.LatestVersion + L.T(" disponible — installer", " available — install"), text, b, r.X + S(8), r.Y + S(6));
                    }
                    Link(r, () => { Hide(); app.OpenUpdate(); }, draw);
                    y += S(34);
                }

                y = Row(g, draw, L.T("Session (5 h)", "Session (5 h)"), a.P5, false, a.History.Forecast(false, a.P5), Theme.Session, pad, y, w, body, small, inkB, muteB, track);
                y = Row(g, draw, L.T("Semaine", "Week"), a.P7, true, a.History.Forecast(true, a.P7), Theme.Week, pad, y, w, body, small, inkB, muteB, track);

                // Limites par modèle
                foreach (var x in a.Extras)
                {
                    if (draw)
                    {
                        g.DrawString(x.Key, text, inkB, pad, y);
                        string v = Math.Round(x.Value) + " %";
                        var sz = g.MeasureString(v, text);
                        using (var vb = new SolidBrush(Theme.ValueColor(x.Value, ink))) g.DrawString(v, text, vb, pad + w - sz.Width, y);
                        var bar = new Rectangle(pad, y + S(20), w, S(4));
                        FillRound(g, bar, track);
                        var f = bar; f.Width = Math.Max(S(4), (int)(bar.Width * Math.Min(100, x.Value) / 100));
                        FillRound(g, f, Theme.Model);
                    }
                    y += S(32);
                }

                // Autres comptes
                if (app.Accounts.Count > 1)
                {
                    Separator(g, draw, pad, w, ref y, line);
                    if (draw) g.DrawString(L.T("Autres comptes", "Other accounts"), small, muteB, pad, y);
                    y += S(20);
                    foreach (var other in app.Accounts)
                    {
                        if (other == a) continue;
                        var acc = other;
                        var r = new Rectangle(pad - S(6), y - S(2), w + S(12), S(24));
                        if (draw)
                        {
                            if (hover >= 0 && hover == links.Count)
                                using (var b = new SolidBrush(hoverBg)) using (var path = RoundRect(r, S(6))) g.FillPath(b, path);
                            g.DrawString(app.DisplayName(acc), text, inkB, pad, y);
                            string v = TrayApp.Pct(acc.P5) + "  ·  " + TrayApp.Pct(acc.P7);
                            var sz = g.MeasureString(v, text);
                            g.DrawString(v, text, muteB, pad + w - sz.Width, y);
                        }
                        Link(r, () => app.SelectAccount(acc), draw);
                        y += S(26);
                    }
                }

                // Historique : courbe de la semaine + heures les plus chargées
                var curve = a.History.WeekCurve();
                var hours = a.History.BusyHours();
                if (curve.Count >= 2 || hours.Any(v => v > 0))
                {
                    Separator(g, draw, pad, w, ref y, line);
                    if (curve.Count >= 2)
                    {
                        if (draw) g.DrawString(L.T("Semaine — 7 derniers jours", "Week — last 7 days"), small, muteB, pad, y);
                        y += S(18);
                        if (draw) Sparkline(g, new Rectangle(pad, y, w, S(34)), curve, track);
                        y += S(42);
                    }
                    if (hours.Any(v => v > 0))
                    {
                        int peak = Array.IndexOf(hours, hours.Max());
                        if (draw) g.DrawString(L.T("Heures les plus chargées (pic vers ", "Busiest hours (peak around ") + peak + " h)", small, muteB, pad, y);
                        y += S(18);
                        if (draw) Bars(g, new Rectangle(pad, y, w, S(28)), hours, track, small, muteB);
                        y += S(44);
                    }
                }

                // Claude Code aujourd'hui
                if (app.Code != null && app.Code.Messages > 0)
                {
                    Separator(g, draw, pad, w, ref y, line);
                    if (draw)
                    {
                        g.DrawString(L.T("Claude Code aujourd'hui", "Claude Code today"), body, inkB, pad, y);
                        string v = CodeStats.Fmt(app.Code.Tokens) + " tokens";
                        var sz = g.MeasureString(v, body);
                        g.DrawString(v, body, inkB, pad + w - sz.Width, y);
                    }
                    y += S(22);
                    foreach (var p in app.Code.Projects)
                    {
                        if (draw)
                        {
                            g.DrawString(p.Key, small, muteB, new RectangleF(pad, y, w - S(70), S(16)));
                            string v = CodeStats.Fmt(p.Value);
                            var sz = g.MeasureString(v, small);
                            g.DrawString(v, small, muteB, pad + w - sz.Width, y);
                        }
                        y += S(18);
                    }
                    y += S(4);
                }

                Separator(g, draw, pad, w, ref y, line);
                string status = a.Status ?? (a.Updated.HasValue ? L.T("Mis à jour à ", "Updated at ") + a.Updated.Value.ToString("HH:mm") : "");
                if (draw) using (var stB = new SolidBrush(a.NeedsLogin ? Theme.Hot : mute)) g.DrawString(status, small, stB, new RectangleF(pad, y, w, S(32)));
                y += S(g.MeasureString(status, small, w).Height > S(18) ? 34 : 22);

                if (a.NeedsLogin)
                {
                    var r = new Rectangle(pad - S(6), y, w + S(12), S(30));
                    Button(g, draw, r, L.T("Se connecter à Claude…", "Sign in to Claude…"), "", true, body, small, inkB, muteB, hoverBg, () => { Hide(); app.OpenLogin(a); });
                    y += S(34);
                }
                foreach (var b in new[] {
                    new { T = L.T("Nouvelle conversation", "New chat"), H = "Ctrl+Alt+" + L.T("Maj", "Shift") + "+C", A = (Action)(() => { Hide(); app.NewChat(); }) },
                    new { T = L.T("Actualiser", "Refresh"), H = "F5", A = (Action)(() => app.RefreshAll()) },
                    new { T = L.T("Ouvrir les réglages d'utilisation", "Open usage settings"), H = "↗", A = (Action)(() => { Hide(); app.OpenUsagePage(); }) } })
                {
                    var r = new Rectangle(pad - S(6), y, w + S(12), S(30));
                    Button(g, draw, r, b.T, b.H, false, body, small, inkB, muteB, hoverBg, b.A);
                    y += S(32);
                }
                y += S(8);
            }
            return y;
        }

        static void Process(string url) { try { System.Diagnostics.Process.Start(url); } catch { } }

        void Link(Rectangle r, Action act, bool draw)
        {
            if (draw) links.Add(new KeyValuePair<Rectangle, Action>(r, act));
        }

        void Separator(Graphics g, bool draw, int pad, int w, ref int y, Color line)
        {
            if (draw) using (var p = new Pen(line)) g.DrawLine(p, pad, y + S(6), pad + w, y + S(6));
            y += S(14);
        }

        int Row(Graphics g, bool draw, string label, Period p, bool longForm, string forecast, Color color, int pad, int y, int w,
                Font body, Font small, Brush inkB, Brush muteB, Color track)
        {
            if (draw)
            {
                using (var b = new SolidBrush(color)) g.FillEllipse(b, pad, y + S(5), S(9), S(9));
                g.DrawString(label, body, inkB, pad + S(15), y);
                string v = TrayApp.Pct(p);
                var sz = g.MeasureString(v, body);
                Color ink = ((SolidBrush)inkB).Color;
                Color vc = p != null && p.Pct.HasValue ? Theme.ValueColor(p.Pct.Value, ink) : ink;
                using (var vb = new SolidBrush(vc)) g.DrawString(v, body, vb, pad + w - sz.Width, y);
                var bar = new Rectangle(pad, y + S(26), w, S(6));
                FillRound(g, bar, track);
                if (p != null && p.Pct.HasValue)
                {
                    var f = bar;
                    f.Width = Math.Max(S(6), (int)(bar.Width * Math.Max(0, Math.Min(100, p.Pct.Value)) / 100));
                    FillRound(g, f, color);
                }
                g.DrawString(p == null ? L.T("Pas de donnée", "No data") : TrayApp.ResetText(p.Reset, longForm), small, muteB, pad, y + S(36));
                if (forecast != null)
                    using (var fb = new SolidBrush(forecast.StartsWith(L.T("À ce rythme, limite", "At this pace, limit")) ? Theme.Warn : ((SolidBrush)muteB).Color))
                        g.DrawString(forecast, small, fb, pad, y + S(52));
            }
            return y + S(forecast != null ? 76 : 60);
        }

        void Sparkline(Graphics g, Rectangle r, List<KeyValuePair<DateTime, double>> pts, Color track)
        {
            using (var p = new Pen(track)) g.DrawLine(p, r.Left, r.Bottom, r.Right, r.Bottom);
            DateTime start = DateTime.Now.AddDays(-7);
            double span = (DateTime.Now - start).TotalSeconds;
            var poly = pts.Select(kv => new PointF(
                r.Left + (float)((kv.Key - start).TotalSeconds / span) * r.Width,
                r.Bottom - (float)(Math.Min(100, kv.Value) / 100.0) * r.Height)).ToArray();
            if (poly.Length < 2) return;
            var area = new List<PointF>(poly);
            area.Add(new PointF(poly[poly.Length - 1].X, r.Bottom));
            area.Add(new PointF(poly[0].X, r.Bottom));
            using (var b = new SolidBrush(Color.FromArgb(50, Theme.Week))) g.FillPolygon(b, area.ToArray());
            using (var pen = new Pen(Theme.Week, Math.Max(1.5f, s * 1.5f))) g.DrawLines(pen, poly);
        }

        void Bars(Graphics g, Rectangle r, double[] hours, Color track, Font small, Brush muteB)
        {
            double max = Math.Max(0.01, hours.Max());
            float bw = r.Width / 24f;
            for (int i = 0; i < 24; i++)
            {
                float h = (float)(hours[i] / max) * r.Height;
                var rect = new RectangleF(r.Left + i * bw + 1, r.Bottom - Math.Max(1.5f, h), bw - 2, Math.Max(1.5f, h));
                using (var b = new SolidBrush(hours[i] > 0 ? Theme.Session : track)) g.FillRectangle(b, rect);
            }
            foreach (int hr in new[] { 0, 6, 12, 18 })
                g.DrawString(hr + "h", small, muteB, r.Left + hr * bw, r.Bottom + S(1));
        }

        void Button(Graphics g, bool draw, Rectangle r, string text, string hint, bool accent,
                    Font body, Font small, Brush inkB, Brush muteB, Color hoverBg, Action act)
        {
            if (draw)
            {
                bool hot = hover >= 0 && hover == links.Count;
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
            Link(r, act, draw);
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

    // ---------------------------------------------------------------- Fenêtre de connexion

    class LoginForm : Form
    {
        readonly TrayApp app;
        readonly Account account;
        readonly WebView2 view = new WebView2();
        readonly Timer poll = new Timer();
        const string LoginJS = @"(async () => {
  try { const r = await fetch('/api/organizations', { credentials: 'include' }); chrome.webview.postMessage(JSON.stringify({ kind: 'login', status: r.status })); }
  catch (e) { }
})();";

        public LoginForm(TrayApp a, Account acc)
        {
            app = a;
            account = acc;
            Text = L.T("Connexion à Claude", "Sign in to Claude") + (a.Accounts.Count > 1 ? " — " + a.DisplayName(acc) : "");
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
                await view.EnsureCoreWebView2Async(account.Env);
                view.CoreWebView2.WebMessageReceived += (s, e) =>
                {
                    try
                    {
                        var o = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(e.TryGetWebMessageAsString());
                        if (o.ContainsKey("status") && Convert.ToInt32(o["status"]) == 200)
                        {
                            poll.Stop();
                            app.OnLoggedIn(account);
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
                MessageBox.Show(L.T("Impossible d'ouvrir la connexion : ", "Couldn't open sign-in: ") + ex.Message, "Claude Usage");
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
