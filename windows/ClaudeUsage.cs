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

    // Langue : français, anglais, ou traduction de l'anglais lue dans i18n\<langue>.json (espagnol, allemand, portugais).
    static class L
    {
        public static readonly string Lang = Detect();
        public static readonly bool Fr = Lang == "fr";
        public static readonly CultureInfo Culture = new CultureInfo(Lang == "fr" ? "fr-FR" : Lang == "es" ? "es-ES" : Lang == "de" ? "de-DE" : Lang == "pt" ? "pt-PT" : "en-US");
        static readonly Dictionary<string, string> tr = Load();

        static string Detect()
        {
            string l = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return new[] { "fr", "en", "es", "de", "pt" }.Contains(l) ? l : "en";
        }

        static Dictionary<string, string> Load()
        {
            if (Lang == "fr" || Lang == "en") return null;
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "i18n", Lang + ".json");
                return File.Exists(path) ? new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) : null;
            }
            catch { return null; }
        }

        public static string T(string fr, string en)
        {
            if (Fr) return fr;
            string v;
            return tr != null && tr.TryGetValue(en, out v) ? v : en;
        }

        public static string Duration(double minutes)
        {
            int m = (int)Math.Max(0, minutes), h = m / 60;
            if (h >= 48) return (h / 24) + " " + T("jours", "days");
            return h > 0 ? h + " h " + (m % 60).ToString("00") : m + " min";
        }

        public static string Hm(DateTime d) { return d.ToString(Lang == "en" ? "h:mm tt" : "HH:mm", Culture); }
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
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    }

    static class Theme
    {
        public static Color Session = Color.FromArgb(217, 119, 87);
        public static Color Week = Color.FromArgb(91, 141, 239);
        public static string Current = "claude";

        // Thèmes de couleurs : id, nom FR, nom EN, couleur session, couleur semaine
        public static readonly string[][] Themes =
        {
            new[] { "claude", "Claude", "Claude", "D97757", "5B8DEF" },
            new[] { "ocean", "Océan", "Ocean", "1D9E75", "378ADD" },
            new[] { "forest", "Forêt", "Forest", "639922", "BA7517" },
            new[] { "violet", "Violet", "Violet", "7F77DD", "D4537E" },
            new[] { "mono", "Monochrome", "Monochrome", "B0B0B0", "707070" },
        };

        public static void Apply(string id)
        {
            var th = Themes.FirstOrDefault(x => x[0] == id) ?? Themes[0];
            Current = th[0];
            Session = ColorTranslator.FromHtml("#" + th[3]);
            Week = ColorTranslator.FromHtml("#" + th[4]);
        }
        public static readonly Color Model = Color.FromArgb(156, 120, 230);
        public static readonly Color Fable = Color.FromArgb(38, 166, 154);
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
        public event Action<int> Pressed;
        readonly HashSet<int> ids = new HashSet<int>();
        public HotKeyWindow() { CreateHandle(new CreateParams()); }
        // Ctrl + Alt + Maj + touche
        public bool Register(int id, Keys key)
        {
            Unregister(id);
            bool ok = Native.RegisterHotKey(Handle, id, 0x0002 | 0x0001 | 0x0004 | 0x4000, (uint)key);
            if (ok) ids.Add(id);
            return ok;
        }
        public void Unregister(int id) { if (ids.Remove(id)) Native.UnregisterHotKey(Handle, id); }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 && Pressed != null) Pressed(m.WParam.ToInt32());
            base.WndProc(ref m);
        }
        public void Dispose() { foreach (var id in ids.ToList()) Unregister(id); DestroyHandle(); }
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
            DateTime cutoff = DateTime.Now.AddDays(-35);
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
        public List<Sample> Since(int days)
        {
            DateTime cutoff = DateTime.Now.AddDays(-days);
            return Samples.Where(s => s.Time >= cutoff).ToList();
        }

        // Les 7 jours avant aujourd'hui : utilisation hebdo maximale et jour le plus chargé.
        public bool LastWeek(out double peak7, out DateTime? busiest)
        {
            peak7 = -1; busiest = null;
            DateTime end = DateTime.Today, start = end.AddDays(-7);
            var pts = Samples.Where(s => s.Time >= start && s.Time < end).ToList();
            if (pts.Count < 2) return false;
            foreach (var s in pts) if (s.P7.HasValue && s.P7.Value > peak7) peak7 = s.P7.Value;
            var perDay = new Dictionary<DateTime, double>();
            for (int i = 1; i < pts.Count; i++)
            {
                var a = pts[i - 1]; var b = pts[i];
                if (!a.P5.HasValue || !b.P5.HasValue || !SameWindow(a.R5, b.R5) || b.P5.Value <= a.P5.Value) continue;
                double cur;
                perDay.TryGetValue(b.Time.Date, out cur);
                perDay[b.Time.Date] = cur + b.P5.Value - a.P5.Value;
            }
            if (perDay.Count > 0) busiest = perDay.OrderByDescending(kv => kv.Value).First().Key;
            return true;
        }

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
        public List<KeyValuePair<string, long>> Projects7d = new List<KeyValuePair<string, long>>();
        public readonly Dictionary<DateTime, long> PerDay = new Dictionary<DateTime, long>();
        public long Tokens7d;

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

        public static CodeStats Today() { return Collect(1); }

        // Tokens Claude Code des `days` derniers jours, par jour et par projet.
        public static CodeStats Collect(int days)
        {
            string dir = ProjectsDir();
            if (!Directory.Exists(dir)) return null;
            var stats = new CodeStats();
            var seen = new HashSet<string>();
            var perToday = new Dictionary<string, long>();
            var perWeek = new Dictionary<string, long>();
            DateTime today = DateTime.Today, first = today.AddDays(-(days - 1)), weekStart = today.AddDays(-6);
            foreach (var file in Directory.EnumerateFiles(dir, "*.jsonl", SearchOption.AllDirectories))
            {
                try
                {
                    if (File.GetLastWriteTime(file) < first) continue;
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
                            DateTime day = dto.LocalDateTime.Date;
                            if (day < first) continue;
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
                            long cur;
                            stats.PerDay.TryGetValue(day, out cur);
                            stats.PerDay[day] = cur + total;
                            if (day >= weekStart)
                            {
                                stats.Tokens7d += total;
                                perWeek.TryGetValue(project, out cur);
                                perWeek[project] = cur + total;
                            }
                            if (day == today)
                            {
                                stats.Tokens += total;
                                stats.Messages++;
                                perToday.TryGetValue(project, out cur);
                                perToday[project] = cur + total;
                            }
                        }
                    }
                }
                catch { }
            }
            stats.Projects = perToday.OrderByDescending(kv => kv.Value).Take(3).ToList();
            stats.Projects7d = perWeek.OrderByDescending(kv => kv.Value).Take(5).ToList();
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
        public Period P5, P7, Fable;
        public string Plan = "";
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
      const model = (txt.match(/opus|sonnet|haiku|fable|mythos/) || [null])[0];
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
    const planOf = (x) => { const t = ((x.capabilities || []).join(' ') + ' ' + (x.rate_limit_tier || '') + ' ' + (x.billing_type || '')).toLowerCase(); if (/ultra/.test(t)) return 'ultra'; if (/max_?20/.test(t)) return 'max20'; if (/max/.test(t)) return 'max5'; if (/enterprise/.test(t)) return 'enterprise'; if (/team|raven/.test(t)) return 'team'; if (/claude_pro|_pro\b/.test(t)) return 'pro'; return (x.capabilities || []).includes('chat') ? 'free' : ''; };
    const isChat = (x) => (x.capabilities || []).includes('chat');
    const ordered = orgs.filter(isChat).concat(orgs.filter(x => !isChat(x)));
    const diag = { orgs: orgs.map(x => ({ capabilities: x.capabilities || [], tier: x.rate_limit_tier || null, plan: planOf(x) })), tried: [] };
    let first = null;
    for (const org of ordered) {
      const r = await fetch('/api/organizations/' + org.uuid + '/usage', { credentials: 'include' });
      let body = null;
      try { body = norm(await r.json()); if (body && typeof body === 'object') body._plan = planOf(org); } catch (e) { }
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

        ToolStripMenuItem statusItem, connectItem, updateItem, accountsMenu, styleMenu, themeMenu, widgetItem, startupItem, pinItem, notifItem, hotkeyItem, autoUpdateItem;
        string iconStyle;
        float wavePhase;
        readonly Timer animTimer = new Timer();

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public TrayApp()
        {
            Theme.Apply(Settings.Get("Theme") ?? "claude");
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

            hotkey.Pressed += id => { if (id == 1) NewChat(); else ShowPanel(); };
            if (Settings.Flag("HotKey", true)) { hotkey.Register(1, Keys.C); hotkey.Register(2, Keys.U); }
            if (Settings.Flag("Widget", false)) ToggleWidget(true);
            if (!Settings.Flag("Onboarded", false))
            {
                var once = new Timer { Interval = 1500 };
                once.Tick += (s, e) => { once.Stop(); ShowOnboarding(); };
                once.Start();
            }

            promoteTimer.Interval = 3000;
            promoteTimer.Tick += (s, e) => { promoteTries++; if (AutoPromote() || promoteTries >= 20) promoteTimer.Stop(); };
            promoteTimer.Start();

            refreshTimer.Interval = 5 * 60 * 1000;
            refreshTimer.Tick += (s, e) => { RefreshAll(); RefreshCode(); CheckStatus(); };
            refreshTimer.Start();
            tickTimer.Interval = 60 * 1000;
            tickTimer.Tick += (s, e) => UpdateUI();
            tickTimer.Start();
            slowTimer.Interval = 60 * 60 * 1000;   // nouvelle version : vérification toutes les heures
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
                object plan;
                if (j.TryGetValue("_plan", out plan) && plan is string && (string)plan != "") a.Plan = (string)plan;
                a.Fable = null;
                foreach (var key in j.Keys)
                    if (key.StartsWith("seven_day_") && (key.Contains("fable") || key.Contains("mythos")))
                    {
                        var p = ParsePeriod(j, key);
                        if (p != null && p.Pct.HasValue) { a.Fable = p; break; }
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
            // Quota bientôt perdu : peu utilisé alors que la réinitialisation approche.
            if (Settings.Flag("LowAlert", true))
            {
                LowAlert(a, "l5", a.P5, 30, prefix, L.T("Il te reste {0} de ta session de 5 h, qui se réinitialise dans {1} : profites-en !",
                                                         "You still have {0} of your 5-hour session, which resets in {1} — make the most of it!"));
                LowAlert(a, "l7", a.P7, 24 * 60, prefix, L.T("Il te reste {0} de ta limite de la semaine, qui se réinitialise dans {1} : profites-en !",
                                                              "You still have {0} of your weekly limit, which resets in {1} — make the most of it!"));
            }
            WeeklySummary(a);
        }

        void LowAlert(Account a, string key, Period p, double window, string prefix, string msg)
        {
            if (p == null || !p.Pct.HasValue || !p.Reset.HasValue) return;
            double left = (p.Reset.Value - DateTime.Now).TotalMinutes;
            string k = key + "|" + p.Reset.Value.ToString("yyyyMMddHH");
            if (left <= 0 || left > window || p.Pct.Value > 50 || a.Notified.ContainsKey(k)) return;
            a.Notified[k] = 1;
            Toast(prefix + L.T("Quota bientôt perdu", "Quota about to expire"),
                  string.Format(msg, Math.Round(100 - p.Pct.Value) + " %", L.Duration(left)));
        }

        void WeeklySummary(Account a)
        {
            DateTime now = DateTime.Now;
            string key = now.ToString("yyyy-MM-dd");
            if (!Settings.Flag("WeeklySummary", true) || now.DayOfWeek != DayOfWeek.Monday || now.Hour < 9 || Settings.Get("LastSummary") == key) return;
            double peak; DateTime? busiest;
            if (!a.History.LastWeek(out peak, out busiest)) return;
            Settings.Set("LastSummary", key);
            var parts = new List<string>();
            if (peak >= 0) parts.Add(string.Format(L.T("utilisation max de la semaine {0} %", "weekly usage peaked at {0}%"), Math.Round(peak)));
            if (busiest.HasValue) parts.Add(string.Format(L.T("jour le plus chargé : {0}", "busiest day: {0}"), busiest.Value.ToString("dddd", L.Culture)));
            if (Code != null && Code.Tokens7d > 0) parts.Add(string.Format(L.T("{0} tokens Claude Code", "{0} Claude Code tokens"), CodeStats.Fmt(Code.Tokens7d)));
            string text = string.Join(", ", parts.ToArray()) + ".";
            Toast(L.T("Ta semaine avec Claude", "Your week with Claude"), char.ToUpper(text[0], L.Culture) + text.Substring(1));
        }

        void Threshold(Account a, string key, Period p, string label)
        {
            if (p == null || !p.Pct.HasValue) return;
            int level = 0;
            foreach (int th in Thresholds()) if (p.Pct.Value >= th && th > level) level = th;
            string k = key + "|" + (p.Reset.HasValue ? p.Reset.Value.ToString("yyyyMMddHH") : "");
            int prev;
            a.Notified.TryGetValue(k, out prev);
            if (level > prev)
            {
                a.Notified[k] = level;
                Toast(label + " : " + Math.Round(p.Pct.Value) + " %", L.T("Réinitialisation : ", "Resets: ") + ResetText(p.Reset, true).ToLower(L.Culture));
            }
        }

        public static List<int> Thresholds()
        {
            string raw = Settings.Get("Thresholds") ?? "80,95";
            var list = new List<int>();
            foreach (var s in raw.Split(','))
            {
                int v;
                if (int.TryParse(s, out v)) list.Add(v);
            }
            return list;
        }

        static void ToggleThreshold(int v)
        {
            var list = Thresholds();
            if (list.Contains(v)) list.Remove(v); else list.Add(v);
            list.Sort();
            Settings.Set("Thresholds", string.Join(",", list.Select(x => x.ToString()).ToArray()));
        }

        static DateTime DndUntil()
        {
            long ticks;
            return long.TryParse(Settings.Get("DndUntil") ?? "0", out ticks) ? new DateTime(ticks) : DateTime.MinValue;
        }

        void Toast(string title, string text, bool force = false)
        {
            if (!force && DateTime.Now < DndUntil()) return;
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

        bool checking;

        static void Message(string text) { MessageBox.Show(text, "Claude Usage", MessageBoxButtons.OK, MessageBoxIcon.Information); }

        // manual = true : bouton « Rechercher les mises à jour » ; installe tout de suite si une version plus récente existe.
        public async void CheckUpdate(bool manual = false)
        {
            if (manual && (checking || updating)) return;
            if (manual) checking = true;
            try
            {
                using (var c = Http())
                {
                    string body = await c.GetStringAsync("https://api.github.com/repos/" + Repo + "/releases/latest");
                    var j = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body);
                    string tag = ((j["tag_name"] as string) ?? "").TrimStart('v');
                    Version latest, current;
                    bool newer = Version.TryParse(tag, out latest) && Version.TryParse(AppVersion, out current) && latest > current
                                 && (manual || current.Major + current.Minor + current.Build > 0);
                    if (manual && !newer)
                    {
                        checking = false;
                        Message(string.Format(L.T("Tu as déjà la dernière version ({0}).", "You already have the latest version ({0})."), AppVersion));
                        return;
                    }
                    if (newer)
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
                        if ((manual || Settings.Flag("AutoUpdate", true)) && setupUrl != null && sumsUrl != null && !updating)
                        {
                            if (manual)
                                Toast(L.T("Mise à jour vers ", "Updating to ") + tag,
                                      L.T("Téléchargement en cours, Claude Usage redémarre ensuite.", "Downloading, then Claude Usage restarts."), true);
                            InstallUpdate(tag, setupUrl, sumsUrl, manual);
                        }
                        else if (manual)
                            OpenReleasePage();
                        else if (first)
                            Toast(L.T("Mise à jour disponible", "Update available"), "Claude Usage " + tag + L.T(" est disponible.", " is available."));
                        UpdateUI();
                    }
                }
            }
            catch
            {
                if (manual) Message(L.T("Impossible de vérifier les mises à jour. Vérifie ta connexion Internet et réessaie.",
                                        "Couldn't check for updates. Check your internet connection and try again."));
            }
            checking = false;
        }

        // Le bouton « ⬆ Mettre à jour » installe directement (téléchargement vérifié), sans attendre la vérification automatique.
        public void OpenUpdate() { CheckUpdate(true); }

        public static string PlanName(string plan)
        {
            switch (plan)
            {
                case "free": return L.T("Gratuit", "Free");
                case "pro": return "Pro";
                case "max5": return "Max 5x";
                case "max20": return "Max 20x";
                case "ultra": return "Ultra";
                case "team": return "Team";
                case "enterprise": return "Enterprise";
                default: return "";
            }
        }

        // Consommation Fable selon l'abonnement : titre, % de la limite Fable (ou null) et lignes d'explication ; null s'il n'y a rien à montrer.
        // Règles Anthropic : Max et Ultra incluent Fable jusqu'à 50 % de la limite hebdomadaire ; Pro et les sièges Team Standard
        // le paient avec les crédits d'usage ; l'offre gratuite n'y a pas accès.
        public static Tuple<string, double?, List<string>> FableInfo(Account a)
        {
            string plan = a.Plan ?? "";
            double? f = a.Fable != null ? a.Fable.Pct : null;
            string title = "Fable" + (f.HasValue ? " · " + L.T("semaine", "week") : "") + (plan != "" ? "   (" + PlanName(plan) + ")" : "");
            double? weekLeft = a.P7 != null && a.P7.Pct.HasValue ? (double?)Math.Max(0, 100 - a.P7.Pct.Value) : null;
            var lines = new List<string>();
            if (plan == "max5" || plan == "max20" || plan == "ultra" || f.HasValue)
            {
                double room = f.HasValue ? 50 * Math.Max(0, 1 - f.Value / 100) : 50;
                if (weekLeft.HasValue) room = Math.Min(room, weekLeft.Value);
                lines.Add(L.T("Inclus jusqu'à 50 % de ta limite de la semaine", "Included up to 50% of your weekly limit"));
                lines.Add(string.Format(f.HasValue ? L.T("Encore ≈ {0} % de ta limite de la semaine pour Fable", "≈ {0}% of your weekly limit still available for Fable")
                                                   : L.T("Encore au plus {0} % de ta limite de la semaine pour Fable", "At most {0}% of your weekly limit still available for Fable"),
                                        Math.Round(room)));
            }
            else if (plan == "pro")
                lines.Add(L.T("Non inclus dans Pro : Fable est payé avec les crédits d'usage", "Not included in Pro: Fable is paid with usage credits"));
            else if (plan == "team" || plan == "enterprise")
            {
                lines.Add(L.T("Siège Premium : inclus jusqu'à 50 % de ta limite de la semaine", "Premium seat: included up to 50% of your weekly limit"));
                lines.Add(L.T("Siège Standard : payé avec les crédits d'usage", "Standard seat: paid with usage credits"));
            }
            else if (plan == "free")
                lines.Add(L.T("Fable n'est pas disponible avec l'offre gratuite", "Fable isn't available on the free plan"));
            else return null;
            return Tuple.Create(title, f, lines);
        }

        void OpenReleasePage() { Open(LatestUrl ?? "https://github.com/" + Repo + "/releases/latest"); }

        bool updating;

        // Mise à jour automatique : télécharge l'installateur, vérifie son empreinte SHA-256 publiée avec la release,
        // le lance en mode silencieux (il ferme l'app, la remplace et la relance), puis quitte.
        async void InstallUpdate(string tag, string setupUrl, string sumsUrl, bool manual = false)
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
                if (manual)
                {
                    Message(string.Format(L.T("La mise à jour {0} n'a pas pu être installée (téléchargement ou vérification échoués). La page de téléchargement va s'ouvrir.",
                                              "Update {0} couldn't be installed (download or verification failed). The download page will open."), tag));
                    OpenReleasePage();
                }
                else
                    Toast(L.T("Mise à jour disponible", "Update available"), "Claude Usage " + tag + L.T(" est disponible.", " is available."));
            }
        }

        void RefreshCode()
        {
            var ctxSync = System.Threading.SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            Task.Run(() =>
            {
                CodeStats s = null;
                try { s = CodeStats.Collect(30); } catch { }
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
            notifItem = new ToolStripMenuItem(L.T("Notifications", "Notifications"));
            themeMenu = new ToolStripMenuItem(L.T("Couleurs", "Colors"));
            foreach (var th in Theme.Themes)
            {
                string id = th[0];
                var it = Item(L.T(th[1], th[2]), () => { Settings.Set("Theme", id); Theme.Apply(id); UpdateUI(); });
                it.Tag = id;
                themeMenu.DropDownItems.Add(it);
            }
            widgetItem = Item(L.T("Mini-widget sur le bureau", "Desktop mini widget"), () => ToggleWidget(widget == null));
            hotkeyItem = Item(L.T("Raccourcis Ctrl+Alt+Maj+C (conversation) et +U (panneau)", "Shortcuts Ctrl+Alt+Shift+C (chat) and +U (panel)"), () =>
            {
                bool on = !Settings.Flag("HotKey", true);
                Settings.SetFlag("HotKey", on);
                if (on) { hotkey.Register(1, Keys.C); hotkey.Register(2, Keys.U); } else { hotkey.Unregister(1); hotkey.Unregister(2); }
            });
            autoUpdateItem = Item(L.T("Mises à jour automatiques", "Automatic updates"), () => Settings.SetFlag("AutoUpdate", !Settings.Flag("AutoUpdate", true)));
            var options = new ToolStripMenuItem(L.T("Options", "Options"));
            options.DropDownItems.AddRange(new ToolStripItem[] { styleMenu, themeMenu, notifItem, widgetItem, new ToolStripSeparator(),
                pinItem, startupItem, hotkeyItem, autoUpdateItem, new ToolStripSeparator(),
                Item(L.T("Revoir l'accueil…", "Show welcome again…"), ShowOnboarding) });

            ctx.Items.Add(statusItem);
            ctx.Items.Add(connectItem);
            ctx.Items.Add(updateItem);
            ctx.Items.Add(new ToolStripSeparator());
            ctx.Items.Add(Item(L.T("Statistiques…", "Statistics…"), ShowStats));
            ctx.Items.Add(Item(L.T("Copier mon usage (image)", "Copy my usage (image)"), CopyUsage));
            ctx.Items.Add(Item(L.T("Nouvelle conversation", "New chat"), NewChat));
            ctx.Items.Add(Item(L.T("Actualiser", "Refresh"), () => { RefreshAll(); RefreshCode(); CheckStatus(); }));
            ctx.Items.Add(Item(L.T("Rechercher les mises à jour…", "Check for updates…") + "   v" + AppVersion, () => CheckUpdate(true)));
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
                BuildNotificationsMenu();
                foreach (ToolStripMenuItem it in themeMenu.DropDownItems) it.Checked = (string)it.Tag == Theme.Current;
                widgetItem.Checked = widget != null;
                hotkeyItem.Checked = Settings.Flag("HotKey", true);
                autoUpdateItem.Checked = Settings.Flag("AutoUpdate", true);
                pinItem.Visible = TrayEntries().Count > 0;
                pinItem.Checked = IsPinned();
                BuildAccountsMenu();
            };
        }

        void BuildNotificationsMenu()
        {
            var m = notifItem.DropDownItems;
            m.Clear();
            var on = Item(L.T("Activer les notifications", "Enable notifications"), () => Settings.SetFlag("Notifications", !Settings.Flag("Notifications", true)));
            on.Checked = Settings.Flag("Notifications", true);
            m.Add(on);
            m.Add(new ToolStripSeparator());
            var th = Thresholds();
            foreach (int v in new[] { 50, 75, 80, 90, 95 })
            {
                int val = v;
                var it = Item(string.Format(L.T("Alerte à {0} %", "Alert at {0}%"), val), () => ToggleThreshold(val));
                it.Checked = th.Contains(val);
                m.Add(it);
            }
            m.Add(new ToolStripSeparator());
            var low = Item(L.T("Quota bientôt perdu", "Quota about to expire"), () => Settings.SetFlag("LowAlert", !Settings.Flag("LowAlert", true)));
            low.Checked = Settings.Flag("LowAlert", true);
            m.Add(low);
            var sum = Item(L.T("Résumé du lundi", "Monday summary"), () => Settings.SetFlag("WeeklySummary", !Settings.Flag("WeeklySummary", true)));
            sum.Checked = Settings.Flag("WeeklySummary", true);
            m.Add(sum);
            m.Add(new ToolStripSeparator());
            DateTime until = DndUntil();
            if (DateTime.Now < until)
                m.Add(Item(string.Format(L.T("Ne pas déranger jusqu'à {0} — réactiver", "Do not disturb until {0} — turn off"), L.Hm(until)),
                           () => Settings.Set("DndUntil", "0")));
            else
            {
                m.Add(Item(L.T("Ne pas déranger pendant 1 h", "Do not disturb for 1 hour"), () => Settings.Set("DndUntil", DateTime.Now.AddHours(1).Ticks.ToString())));
                m.Add(Item(L.T("Ne pas déranger jusqu'à demain", "Do not disturb until tomorrow"), () => Settings.Set("DndUntil", DateTime.Today.AddDays(1).AddHours(8).Ticks.ToString())));
            }
        }

        // ---- Fenêtres : statistiques, mini-widget, accueil, image à partager ----

        StatsForm stats;
        WidgetForm widget;
        OnboardingForm onboarding;

        public void ShowStats()
        {
            if (stats != null && !stats.IsDisposed) { stats.Activate(); return; }
            stats = new StatsForm(this);
            stats.Show();
        }

        public void ToggleWidget(bool on)
        {
            Settings.SetFlag("Widget", on);
            if (on && widget == null) { widget = new WidgetForm(this); widget.Show(); }
            else if (!on && widget != null) { widget.Close(); widget = null; }
        }

        public void ShowOnboarding()
        {
            if (onboarding != null && !onboarding.IsDisposed) { onboarding.Activate(); return; }
            onboarding = new OnboardingForm(this);
            onboarding.Show();
            onboarding.Activate();
        }

        public void CopyUsage()
        {
            try
            {
                using (var bmp = ShareCard.Render(this)) Clipboard.SetImage(bmp);
                Toast(L.T("Image copiée", "Image copied"), L.T("Colle-la où tu veux (Ctrl+V).", "Paste it anywhere (Ctrl+V)."));
            }
            catch { }
        }

        public void ShowPanel()
        {
            if (!flyout.Visible) flyout.ShowNearTray();
        }

        public string IconStyle { get { return iconStyle; } }
        public void ApplyStyle(string id) { SetStyle(id); }
        public bool StartupOn { get { return StartupEnabled(); } }
        public void SetStartup(bool on) { if (on != StartupEnabled()) ToggleStartup(); }
        public bool WidgetOn { get { return widget != null; } }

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
            if (widget != null) widget.Invalidate();
            if (stats != null && !stats.IsDisposed) stats.Invalidate(true);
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
                    IconStyles.Draw(g, size, iconStyle, a.P5 == null ? null : a.P5.Pct, a.P7 == null ? null : a.P7.Pct, Theme.TaskbarDark, wavePhase, true);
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

        // tray = true : version pour la zone de notification (16 px logiques) : formes jusqu'au bord et traits plus épais.
        public static void Draw(Graphics g, int size, string style, double? p5, double? p7, bool dark, float phase, bool tray = false)
        {
            g.ScaleTransform(size / 32f, size / 32f);
            if (tray) g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            Color fg = dark ? Color.White : Color.Black;
            Color tr = dark ? Color.FromArgb(77, 255, 255, 255) : Color.FromArgb(56, 0, 0, 0);
            float f5 = F(p5), f7 = F(p7);
            Color c5 = Level(p5 ?? 0);
            switch (style)
            {
                case "pie":
                {
                    float rw = tray ? 4.4f : 3.5f, rr = tray ? 13.8f : 14, d0 = tray ? 5.4f : 6.5f, dd = 32 - 2 * d0;
                    Arc(g, tr, rw, 16, 16, rr, 0, 360, false);
                    if (p7.HasValue) Arc(g, Theme.Week, rw, 16, 16, rr, -90, 360 * Math.Max(0.04f, f7), true);
                    using (var b = new SolidBrush(tr)) g.FillEllipse(b, d0, d0, dd, dd);
                    if (p5.HasValue && f5 > 0) using (var b = new SolidBrush(c5)) g.FillPie(b, d0, d0, dd, dd, -90, Math.Min(360f, 360 * f5));
                    break;
                }
                case "bars":
                {
                    float m = tray ? 0.5f : 2, bw = tray ? 14 : 12, x2 = 32 - m - bw, hh = 32 - 2 * m, rad = tray ? 3.5f : 3;
                    using (var path = RoundRect(m, m, bw, hh, rad)) Fill(g, tr, path);
                    using (var path = RoundRect(x2, m, bw, hh, rad)) Fill(g, tr, path);
                    if (p5.HasValue) { float h = Math.Max(2, hh * f5); using (var path = RoundRect(m, 32 - m - h, bw, h, rad)) Fill(g, c5, path); }
                    if (p7.HasValue) { float h = Math.Max(2, hh * f7); using (var path = RoundRect(x2, 32 - m - h, bw, h, rad)) Fill(g, Theme.Week, path); }
                    break;
                }
                case "water":
                {
                    float wr = tray ? 14.4f : 14.6f, ww = tray ? 3.2f : 2.6f;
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
                    Arc(g, tr, ww, 16, 16, wr, 0, 360, false);
                    if (p7.HasValue) Arc(g, Theme.Week, ww, 16, 16, wr, -90, 360 * Math.Max(0.04f, f7), true);
                    break;
                }
                case "classic":
                {
                    float cw = tray ? 5 : 4, cr = tray ? 13.5f : 13;
                    Arc(g, Green, cw, 16, 16, cr, 135, 270 * 0.7f, false);
                    Arc(g, Theme.Warn, cw, 16, 16, cr, 135 + 270 * 0.7f, 270 * 0.2f, false);
                    Arc(g, Theme.Hot, cw, 16, 16, cr, 135 + 270 * 0.9f, 270 * 0.1f, false);
                    for (int i = 0; i <= 10; i++)
                    {
                        double a = (135 + 27 * i) * Math.PI / 180;
                        using (var pen = new Pen(tr, i % 5 == 0 ? 1.6f : 1f))
                            g.DrawLine(pen, 16 + 8.6f * (float)Math.Cos(a), 16 + 8.6f * (float)Math.Sin(a), 16 + 10.4f * (float)Math.Cos(a), 16 + 10.4f * (float)Math.Sin(a));
                    }
                    {
                        double a = (135 + 270 * f5) * Math.PI / 180;
                        using (var pen = new Pen(fg, tray ? 3.4f : 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawLine(pen, 16, 16, 16 + 11.5f * (float)Math.Cos(a), 16 + 11.5f * (float)Math.Sin(a));
                        float k = tray ? 7f : 5.6f;
                        using (var b = new SolidBrush(fg)) g.FillEllipse(b, 16 - k / 2, 16 - k / 2, k, k);
                    }
                    float by = tray ? 27.4f : 27.5f, bh = tray ? 4.2f : 3.2f, bx = tray ? 4 : 5, bl = 32 - 2 * bx;
                    using (var path = RoundRect(bx, by, bl, bh, bh / 2)) Fill(g, tr, path);
                    if (p7.HasValue) using (var path = RoundRect(bx, by, Math.Max(3, bl * f7), bh, bh / 2)) Fill(g, Theme.Week, path);
                    break;
                }
                default: // rings
                {
                    float rw = tray ? 5.6f : 4.5f, ro = tray ? 13.2f : 13, ri = tray ? 5.6f : 6.4f;
                    Arc(g, tr, rw, 16, 16, ro, 0, 360, false);
                    if (p7.HasValue) Arc(g, Theme.Week, rw, 16, 16, ro, -90, 360 * Math.Max(0.04f, f7), true);
                    Arc(g, tr, rw, 16, 16, ri, 0, 360, false);
                    if (p5.HasValue) Arc(g, Theme.Session, rw, 16, 16, ri, -90, 360 * Math.Max(0.04f, f5), true);
                    break;
                }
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

                // Fable selon l'abonnement
                var fi = TrayApp.FableInfo(a);
                if (fi != null)
                {
                    if (fi.Item2.HasValue)
                        y = Row(g, draw, fi.Item1, a.Fable, true, null, Theme.Fable, pad, y, w, body, small, inkB, muteB, track);
                    else
                    {
                        if (draw)
                        {
                            using (var b = new SolidBrush(Theme.Fable)) g.FillEllipse(b, pad, y + S(5), S(9), S(9));
                            g.DrawString(fi.Item1, body, inkB, pad + S(15), y);
                        }
                        y += S(26);
                    }
                    foreach (var ln in fi.Item3)
                    {
                        if (draw) g.DrawString(ln, small, muteB, pad, y);
                        y += S(17);
                    }
                    y += S(8);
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
                    new { T = L.T("Statistiques…", "Statistics…"), H = "", A = (Action)(() => { Hide(); app.ShowStats(); }) },
                    new { T = L.T("Nouvelle conversation", "New chat"), H = "Ctrl+Alt+" + L.T("Maj", "Shift") + "+C", A = (Action)(() => { Hide(); app.NewChat(); }) },
                    new { T = L.T("Actualiser", "Refresh"), H = "F5", A = (Action)(() => app.RefreshAll()) },
                    new { T = L.T("Rechercher les mises à jour", "Check for updates"), H = "v" + TrayApp.AppVersion, A = (Action)(() => { Hide(); app.CheckUpdate(true); }) },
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

    // ---------------------------------------------------------------- Dessins communs (statistiques, widget, image)

    static class Gfx
    {
        public static readonly Color Bg = Color.FromArgb(32, 32, 32), Ink = Color.FromArgb(240, 240, 240),
            Mute = Color.FromArgb(160, 160, 160), Line = Color.FromArgb(62, 62, 62), Track = Color.FromArgb(64, 64, 64);

        public static Font F(float px, bool bold) { return new Font(bold ? "Segoe UI Semibold" : "Segoe UI", px, GraphicsUnit.Pixel); }

        public static void Text(Graphics g, string s, float x, float y, float px, Color c, bool bold, int align)
        {
            using (var f = F(px, bold))
            using (var b = new SolidBrush(c))
            {
                float w = g.MeasureString(s, f).Width;
                g.DrawString(s, f, b, align == 1 ? x - w : align == 2 ? x - w / 2 : x, y);
            }
        }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Max(0.5f, Math.Min(rad * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Fill(Graphics g, RectangleF r, float rad, Color c)
        {
            using (var p = Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p);
        }

        public static void Level(Graphics g, float x, float y, float w, float h, double frac, Color c)
        {
            Fill(g, new RectangleF(x, y, w, h), h / 2, Track);
            if (frac > 0) Fill(g, new RectangleF(x, y, (float)Math.Max(h, w * Math.Min(1, frac)), h), h / 2, c);
        }

        public static void LineChart(Graphics g, float x, float y, float w, float h, List<KeyValuePair<DateTime, double>> pts,
                                     DateTime t0, DateTime t1, Color c, string title, float s)
        {
            Text(g, title, x, y - 22 * s, 12 * s, Mute, false, 0);
            using (var pen = new Pen(Line))
                foreach (var q in new[] { 0.0, 0.5, 1.0 })
                {
                    float yy = y + h - (float)(h * q);
                    g.DrawLine(pen, x, yy, x + w, yy);
                    Text(g, (q * 100) + "%", x + w + 4 * s, yy - 7 * s, 9 * s, Mute, false, 0);
                }
            double span = Math.Max(1, (t1 - t0).TotalSeconds);
            var xy = pts.Select(kv => new PointF(x + (float)((kv.Key - t0).TotalSeconds / span) * w, y + h - (float)(Math.Min(100, kv.Value) / 100) * h)).ToList();
            if (xy.Count < 2) { Text(g, L.T("Pas encore assez de données", "Not enough data yet"), x + w / 2, y + h / 2 - 8 * s, 12 * s, Mute, false, 2); return; }
            var area = new List<PointF>(xy) { new PointF(xy[xy.Count - 1].X, y + h), new PointF(xy[0].X, y + h) };
            using (var b = new SolidBrush(Color.FromArgb(50, c))) g.FillPolygon(b, area.ToArray());
            using (var pen = new Pen(c, 2 * s)) g.DrawLines(pen, xy.ToArray());
        }

        public static void Bars(Graphics g, float x, float y, float w, float h, double[] values, Color c, Dictionary<int, string> labels, string title, float s)
        {
            Text(g, title, x, y - 22 * s, 12 * s, Mute, false, 0);
            double mx = values.Length > 0 ? values.Max() : 0;
            float bw = w / Math.Max(1, values.Length);
            for (int i = 0; i < values.Length; i++)
            {
                float bh = mx > 0 ? Math.Max(2, (float)(h * values[i] / mx)) : 2;
                Fill(g, new RectangleF(x + i * bw + 1.5f * s, y + h - bh, bw - 3 * s, bh), 2 * s, values[i] > 0 ? c : Track);
            }
            foreach (var kv in labels) Text(g, kv.Value, x + kv.Key * bw + bw / 2, y + h + 4 * s, 10 * s, Mute, false, 2);
            if (mx <= 0) Text(g, L.T("Pas encore assez de données", "Not enough data yet"), x + w / 2, y + h / 2 - 8 * s, 12 * s, Mute, false, 2);
        }

        public static Bitmap IconTile(string style, int size)
        {
            var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                Fill(g, new RectangleF(0, 0, size, size), size * 0.22f, Color.FromArgb(30, 30, 33));
                g.TranslateTransform(size * 0.1f, size * 0.1f);
                var st = g.Save();
                IconStyles.Draw(g, (int)(size * 0.8f), style, 42, 18, true, 0);
                g.Restore(st);
            }
            return bmp;
        }
    }

    // Image « mon utilisation » à partager (800 × 420).
    static class ShareCard
    {
        public static Bitmap Render(TrayApp app)
        {
            var a = app.Active;
            var bmp = new Bitmap(800, 420);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (var b = new LinearGradientBrush(new Rectangle(0, 0, 800, 420), Color.FromArgb(31, 31, 33), Color.FromArgb(46, 38, 36), 30f)) g.FillRectangle(b, 0, 0, 800, 420);
                var st = g.Save();
                g.TranslateTransform(48, 96);
                IconStyles.Draw(g, 220, "rings", a.P5 == null ? null : a.P5.Pct, a.P7 == null ? null : a.P7.Pct, true, 0);
                g.Restore(st);
                Gfx.Text(g, L.T("Mon utilisation de Claude", "My Claude usage"), 310, 60, 32, Gfx.Ink, true, 0);
                Gfx.Text(g, DateTime.Now.ToString("d", L.Culture) + " · " + L.Hm(DateTime.Now), 310, 104, 16, Gfx.Mute, false, 0);
                float y = 158;
                foreach (var row in new[] { new { L = L.T("Session (5 h)", "Session (5 h)"), P = a.P5, C = Theme.Session }, new { L = L.T("Semaine", "Week"), P = a.P7, C = Theme.Week } })
                {
                    Gfx.Text(g, row.L, 310, y, 19, Gfx.Ink, false, 0);
                    Gfx.Text(g, TrayApp.Pct(row.P), 750, y - 3, 24, row.C, true, 1);
                    Gfx.Level(g, 310, y + 32, 440, 10, row.P != null && row.P.Pct.HasValue ? row.P.Pct.Value / 100 : 0, row.C);
                    y += 72;
                }
                if (app.Code != null && app.Code.Tokens > 0)
                    Gfx.Text(g, L.T("Claude Code aujourd'hui : ", "Claude Code today: ") + CodeStats.Fmt(app.Code.Tokens) + " tokens", 310, y + 2, 16, Gfx.Mute, false, 0);
                Gfx.Text(g, "Claude Usage Bar · github.com/ybabais/claude-usage-bar", 400, 386, 13, Gfx.Mute, false, 2);
            }
            return bmp;
        }
    }

    // ---------------------------------------------------------------- Fenêtre de statistiques

    class StatsForm : Form
    {
        readonly TrayApp app;
        readonly float s;
        readonly Panel canvas;

        public StatsForm(TrayApp a)
        {
            app = a;
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            Text = L.T("Statistiques — Claude Usage", "Statistics — Claude Usage");
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size((int)(780 * s), (int)(770 * s));
            MinimumSize = new Size((int)(640 * s), (int)(600 * s));
            BackColor = Gfx.Bg;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            canvas = new DoubleBufferedPanel { Dock = DockStyle.Fill, BackColor = Gfx.Bg };
            canvas.Paint += (o, e) => Draw(e.Graphics);
            canvas.Resize += (o, e) => canvas.Invalidate();
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = (int)(52 * s), Padding = new Padding((int)(12 * s)), BackColor = Color.FromArgb(43, 43, 43) };
            bar.Controls.Add(Btn(L.T("Exporter en CSV…", "Export to CSV…"), Export));
            bar.Controls.Add(Btn(L.T("Copier mon usage (image)", "Copy my usage (image)"), app.CopyUsage));
            bar.Controls.Add(Btn(L.T("Fermer", "Close"), Close));
            Controls.Add(canvas);
            Controls.Add(bar);
            try { int dark = 1; Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4); } catch { }
        }

        Button Btn(string text, Action act)
        {
            var b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, ForeColor = Gfx.Ink, BackColor = Color.FromArgb(58, 58, 58) };
            b.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 80);
            b.Click += (o, e) => act();
            return b;
        }

        public new void Invalidate(bool children) { canvas.Invalidate(); }

        void Draw(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var a = app.Active;
            float x = 28 * s, w = canvas.Width - 80 * s, half = (w - 24 * s) / 2;
            Gfx.Text(g, L.T("Statistiques", "Statistics") + (app.Accounts.Count > 1 ? "  ·  " + app.DisplayName(a) : ""), x, 18 * s, 22 * s, Gfx.Ink, true, 0);
            float y = 62 * s;
            int i = 0;
            foreach (var row in new[] { new { L = L.T("Session (5 h)", "Session (5 h)"), P = a.P5, C = Theme.Session }, new { L = L.T("Semaine", "Week"), P = a.P7, C = Theme.Week } })
            {
                float bx = x + i * (half + 24 * s);
                Gfx.Text(g, row.L, bx, y, 14 * s, Gfx.Ink, true, 0);
                Gfx.Text(g, TrayApp.Pct(row.P), bx + half, y - 3 * s, 18 * s, row.C, true, 1);
                Gfx.Level(g, bx, y + 24 * s, half, 8 * s, row.P != null && row.P.Pct.HasValue ? row.P.Pct.Value / 100 : 0, row.C);
                Gfx.Text(g, row.P == null ? "" : TrayApp.ResetText(row.P.Reset, i == 1), bx, y + 38 * s, 11 * s, Gfx.Mute, false, 0);
                i++;
            }
            DateTime now = DateTime.Now;
            y = 160 * s;
            Gfx.LineChart(g, x, y, w, 90 * s, a.History.Since(30).Where(p => p.P7.HasValue).Select(p => new KeyValuePair<DateTime, double>(p.Time, p.P7.Value)).ToList(),
                          now.AddDays(-30), now, Theme.Week, L.T("Semaine — 30 derniers jours", "Week — last 30 days"), s);
            y += 135 * s;
            Gfx.LineChart(g, x, y, w, 90 * s, a.History.Since(7).Where(p => p.P5.HasValue).Select(p => new KeyValuePair<DateTime, double>(p.Time, p.P5.Value)).ToList(),
                          now.AddDays(-7), now, Theme.Session, L.T("Session (5 h) — 7 derniers jours", "Session (5 h) — last 7 days"), s);
            y += 135 * s;
            Gfx.Bars(g, x, y, half, 70 * s, a.History.BusyHours(), Theme.Session,
                     new Dictionary<int, string> { { 0, "0h" }, { 6, "6h" }, { 12, "12h" }, { 18, "18h" } }, L.T("Heures les plus chargées", "Busiest hours"), s);
            string codeTitle = L.T("Claude Code — tokens par jour (14 j)", "Claude Code — tokens per day (14 d)");
            if (app.Code == null)
            {
                Gfx.Text(g, codeTitle, x + half + 24 * s, y - 22 * s, 12 * s, Gfx.Mute, false, 0);
                Gfx.Text(g, L.T("Claude Code n'est pas utilisé sur cet ordinateur", "Claude Code isn't used on this computer"), x + half + 24 * s + half / 2, y + 30 * s, 12 * s, Gfx.Mute, false, 2);
            }
            else
            {
                var days = Enumerable.Range(0, 14).Select(n => DateTime.Today.AddDays(n - 13)).ToList();
                var labels = new Dictionary<int, string>();
                for (int q = 1; q < 14; q += 4) labels[q] = days[q].ToString("dd/MM");
                Gfx.Bars(g, x + half + 24 * s, y, half, 70 * s, days.Select(d => { long v; return app.Code.PerDay.TryGetValue(d, out v) ? (double)v : 0; }).ToArray(),
                         Theme.Week, labels, codeTitle, s);
            }
            y += 116 * s;
            if (app.Code != null && app.Code.Projects7d.Count > 0)
            {
                Gfx.Text(g, L.T("Projets Claude Code les plus actifs (7 jours)", "Most active Claude Code projects (7 days)"), x, y, 12 * s, Gfx.Mute, false, 0);
                double mx = app.Code.Projects7d[0].Value;
                int k = 0;
                foreach (var pr in app.Code.Projects7d)
                {
                    float yy = y + 22 * s + k++ * 22 * s;
                    Gfx.Text(g, pr.Key, x, yy, 12 * s, Gfx.Ink, false, 0);
                    Gfx.Level(g, x + 200 * s, yy + 6 * s, w - 290 * s, 7 * s, pr.Value / mx, Theme.Week);
                    Gfx.Text(g, CodeStats.Fmt(pr.Value), x + w, yy, 12 * s, Gfx.Mute, false, 1);
                }
            }
        }

        void Export()
        {
            using (var dlg = new SaveFileDialog { Filter = "CSV|*.csv", FileName = "claude-usage.csv" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                var a = app.Active;
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("time,session_pct,week_pct,session_resets_at,week_resets_at");
                Func<double?, string> n = v => v.HasValue ? v.Value.ToString("0.0", CultureInfo.InvariantCulture) : "";
                Func<DateTime?, string> d = v => v.HasValue ? v.Value.ToString("s", CultureInfo.InvariantCulture) : "";
                foreach (var p in a.History.Samples) sb.AppendLine(d(p.Time) + "," + n(p.P5) + "," + n(p.P7) + "," + d(p.R5) + "," + d(p.R7));
                if (app.Code != null && app.Code.PerDay.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("date,claude_code_tokens");
                    foreach (var kv in app.Code.PerDay.OrderBy(k => k.Key)) sb.AppendLine(kv.Key.ToString("yyyy-MM-dd") + "," + kv.Value);
                }
                File.WriteAllText(dlg.FileName, sb.ToString());
            }
        }
    }

    class DoubleBufferedPanel : Panel
    {
        public DoubleBufferedPanel() { DoubleBuffered = true; ResizeRedraw = true; }
    }

    // ---------------------------------------------------------------- Mini-widget flottant

    class WidgetForm : Form
    {
        readonly TrayApp app;
        readonly float s;

        public WidgetForm(TrayApp a)
        {
            app = a;
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(28, 28, 30);
            Opacity = 0.94;
            Size = new Size((int)(286 * s), (int)(64 * s));
            int px, py;
            var wa = Screen.PrimaryScreen.WorkingArea;
            if (int.TryParse(Settings.Get("WidgetX") ?? "", out px) && int.TryParse(Settings.Get("WidgetY") ?? "", out py)
                && Screen.AllScreens.Any(sc => sc.WorkingArea.Contains(px + 10, py + 10)))
                Location = new Point(px, py);
            else
                Location = new Point(wa.Right - Width - (int)(24 * s), wa.Top + (int)(24 * s));
            var menu = new ContextMenuStrip();
            menu.Items.Add(L.T("Statistiques…", "Statistics…"), null, (o, e) => app.ShowStats());
            menu.Items.Add(L.T("Masquer le widget", "Hide widget"), null, (o, e) => app.ToggleWidget(false));
            ContextMenuStrip = menu;
            MouseDown += (o, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                Native.ReleaseCapture();
                Native.SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);   // déplacer la fenêtre comme par sa barre de titre
            };
            LocationChanged += (o, e) => { Settings.Set("WidgetX", Left.ToString()); Settings.Set("WidgetY", Top.ToString()); };
            using (var path = Gfx.Round(new RectangleF(0, 0, Width, Height), 12 * s)) Region = new Region(path);
        }

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x08000000; return cp; }   // fenêtre outil, sans prendre le focus
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var a = app.Active;
            int i = 0;
            foreach (var row in new[] { new { L = "5 h", P = a.P5, C = Theme.Session }, new { L = L.T("Sem.", "Wk"), P = a.P7, C = Theme.Week } })
            {
                float y = (14 + i * 26) * s;
                Gfx.Text(g, row.L, 12 * s, y - 1 * s, 11 * s, Gfx.Mute, false, 0);
                Gfx.Level(g, 50 * s, y + 4 * s, 112 * s, 7 * s, row.P != null && row.P.Pct.HasValue ? row.P.Pct.Value / 100 : 0, row.C);
                Gfx.Text(g, TrayApp.Pct(row.P), 214 * s, y - 3 * s, 13 * s, Gfx.Ink, true, 1);
                if (row.P != null && row.P.Reset.HasValue)
                    Gfx.Text(g, L.Duration((row.P.Reset.Value - DateTime.Now).TotalMinutes), Width - 10 * s, y - 1 * s, 10 * s, Gfx.Mute, false, 1);
                i++;
            }
        }
    }

    // ---------------------------------------------------------------- Écran d'accueil

    class OnboardingForm : Form
    {
        readonly TrayApp app;
        readonly float s;
        readonly Panel[] pages = new Panel[3];
        readonly Button back, next;
        readonly Label dots;
        int page;

        public OnboardingForm(TrayApp a)
        {
            app = a;
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            Text = L.T("Bienvenue dans Claude Usage", "Welcome to Claude Usage");
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size((int)(580 * s), (int)(470 * s));
            BackColor = Color.White;
            Font = new Font("Segoe UI", 10f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            pages[0] = Page(L.T("Bienvenue dans Claude Usage", "Welcome to Claude Usage"),
                L.T("Ton utilisation de Claude d'un coup d'œil : la session de 5 heures et la limite de la semaine, avec des prévisions, des statistiques et des alertes utiles.",
                    "Your Claude usage at a glance: the 5-hour session and the weekly limit, with forecasts, statistics and helpful alerts."));
            var hero = new PictureBox { Image = Gfx.IconTile("rings", (int)(150 * s)), SizeMode = PictureBoxSizeMode.AutoSize };
            hero.Location = new Point((ClientSize.Width - hero.Image.Width) / 2, (int)(150 * s));
            pages[0].Controls.Add(hero);
            var legend = new Label { AutoSize = true, Text = "●  " + L.T("Session de 5 h", "5-hour session") + "        ●  " + L.T("Semaine", "Week"), ForeColor = Color.FromArgb(90, 90, 90) };
            legend.Location = new Point((int)(200 * s), (int)(320 * s));
            pages[0].Controls.Add(legend);

            pages[1] = Page(L.T("Choisis ton style", "Pick your style"), L.T("Tu pourras le changer à tout moment dans Options → Style de l'icône.", "You can change it anytime in Options → Icon style."));
            int col = 0, rowY = (int)(130 * s);
            foreach (var st in IconStyles.All)
            {
                string id = st[0];
                int x = (int)((28 + col * 108) * s);
                var pic = new PictureBox { Image = Gfx.IconTile(id, (int)(72 * s)), SizeMode = PictureBoxSizeMode.AutoSize, Location = new Point(x + (int)(10 * s), rowY), Cursor = Cursors.Hand };
                var rb = new RadioButton { Text = L.T(st[1], st[2]), AutoSize = false, Size = new Size((int)(104 * s), (int)(44 * s)), Location = new Point(x, rowY + (int)(80 * s)), Checked = app.IconStyle == id };
                rb.CheckedChanged += (o, e) => { if (rb.Checked) app.ApplyStyle(id); };
                pic.Click += (o, e) => rb.Checked = true;
                pages[1].Controls.Add(pic);
                pages[1].Controls.Add(rb);
                col++;
            }

            pages[2] = Page(L.T("Dernières options", "Final options"), L.T("Tout se règle aussi plus tard dans le menu Options.", "Everything can also be changed later in the Options menu."));
            int cy = (int)(130 * s);
            Check(pages[2], ref cy, L.T("Notifications (80 % et 95 %, fin de session)", "Notifications (80% and 95%, session reset)"), Settings.Flag("Notifications", true), v => Settings.SetFlag("Notifications", v));
            Check(pages[2], ref cy, L.T("Alerte « quota bientôt perdu »", "“Quota about to expire” alert"), Settings.Flag("LowAlert", true), v => Settings.SetFlag("LowAlert", v));
            Check(pages[2], ref cy, L.T("Mini-widget sur le bureau", "Desktop mini widget"), app.WidgetOn, v => app.ToggleWidget(v));
            Check(pages[2], ref cy, L.T("Lancer au démarrage de Windows", "Start with Windows"), app.StartupOn, v => app.SetStartup(v));

            foreach (var p in pages) Controls.Add(p);
            dots = new Label { AutoSize = true, Location = new Point((int)(24 * s), ClientSize.Height - (int)(44 * s)), ForeColor = Color.FromArgb(90, 90, 90) };
            back = new Button { Text = L.T("Retour", "Back"), Size = new Size((int)(96 * s), (int)(32 * s)), Location = new Point(ClientSize.Width - (int)(224 * s), ClientSize.Height - (int)(48 * s)) };
            next = new Button { Size = new Size((int)(110 * s), (int)(32 * s)), Location = new Point(ClientSize.Width - (int)(124 * s), ClientSize.Height - (int)(48 * s)), BackColor = Color.FromArgb(0, 103, 192), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            next.FlatAppearance.BorderSize = 0;
            back.Click += (o, e) => Go(-1);
            next.Click += (o, e) => { if (page == pages.Length - 1) Close(); else Go(1); };
            Controls.Add(dots); Controls.Add(back); Controls.Add(next);
            dots.BringToFront(); back.BringToFront(); next.BringToFront();
            FormClosed += (o, e) => Settings.SetFlag("Onboarded", true);
            Go(0);
        }

        Panel Page(string title, string body)
        {
            var p = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
            p.Controls.Add(new Label { Text = title, Font = new Font("Segoe UI Semibold", 16f), AutoSize = true, Location = new Point((int)(24 * s), (int)(22 * s)) });
            p.Controls.Add(new Label { Text = body, AutoSize = false, Size = new Size(ClientSize.Width - (int)(48 * s), (int)(60 * s)), Location = new Point((int)(26 * s), (int)(64 * s)), ForeColor = Color.FromArgb(70, 70, 70) });
            return p;
        }

        void Check(Panel p, ref int y, string text, bool state, Action<bool> set)
        {
            var c = new CheckBox { Text = text, Checked = state, AutoSize = true, Location = new Point((int)(28 * s), y) };
            c.CheckedChanged += (o, e) => set(c.Checked);
            p.Controls.Add(c);
            y += (int)(34 * s);
        }

        void Go(int d)
        {
            page = Math.Max(0, Math.Min(pages.Length - 1, page + d));
            for (int i = 0; i < pages.Length; i++) pages[i].Visible = i == page;
            dots.Text = string.Join("  ", Enumerable.Range(0, pages.Length).Select(j => j == page ? "●" : "○").ToArray());
            back.Enabled = page > 0;
            next.Text = page == pages.Length - 1 ? L.T("C'est parti", "Let's go") : L.T("Suivant", "Next");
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
