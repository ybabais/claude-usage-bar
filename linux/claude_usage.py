#!/usr/bin/env python3
"""Claude Usage pour Linux : indicateur dans la barre du haut (AppIndicator) qui montre l'utilisation
Claude (session de 5 h et semaine), avec prévisions, historique, statistiques Claude Code et plusieurs comptes.

Dépendances (Debian/Ubuntu) : python3-gi python3-gi-cairo gir1.2-gtk-3.0
gir1.2-ayatanaappindicator3-0.1 gir1.2-webkit2-4.1 (ou 4.0) ; gir1.2-notify-0.7 conseillé.
"""
import datetime as dt
import glob
import json
import locale
import math
import os
import re
import subprocess
import time
import sys
import threading
import urllib.request
import uuid
import webbrowser

import gi

gi.require_version("Gtk", "3.0")
gi.require_version("Gdk", "3.0")
from gi.repository import Gdk, GLib, Gtk  # noqa: E402

try:
    gi.require_version("AyatanaAppIndicator3", "0.1")
    from gi.repository import AyatanaAppIndicator3 as AppIndicator  # noqa: E402
except (ValueError, ImportError):
    gi.require_version("AppIndicator3", "0.1")
    from gi.repository import AppIndicator3 as AppIndicator  # noqa: E402

try:
    gi.require_version("WebKit2", "4.1")
except ValueError:
    gi.require_version("WebKit2", "4.0")
from gi.repository import WebKit2  # noqa: E402

try:
    gi.require_version("Notify", "0.7")
    from gi.repository import Notify  # noqa: E402
    Notify.init("Claude Usage")
except (ValueError, ImportError):
    Notify = None

import cairo  # noqa: E402

VERSION = "0.0.0"  # remplacé à la compilation du paquet
REPO = "ybabais/claude-usage-bar"

# ------------------------------------------------------------------ Langues (fr, en + fichiers i18n/es, de, pt)

_lang = (os.environ.get("LANGUAGE") or os.environ.get("LC_ALL") or os.environ.get("LC_MESSAGES")
         or os.environ.get("LANG") or (locale.getlocale()[0] or "en"))
LANG = _lang.lower()[:2]
if LANG not in ("fr", "en", "es", "de", "pt"):
    LANG = "en"
FR = LANG == "fr"
_TR = {}
if LANG in ("es", "de", "pt"):
    _here = os.path.dirname(os.path.abspath(__file__))
    for _d in (os.path.join(_here, "i18n"), os.path.join(_here, "..", "i18n")):   # installé, puis depuis le dépôt
        try:
            with open(os.path.join(_d, LANG + ".json"), encoding="utf-8") as _f:
                _TR = json.load(_f)
            break
        except (OSError, ValueError):
            continue


def T(fr, en):
    """Texte dans la langue du système : français, anglais, ou traduction de l'anglais (i18n/<langue>.json)."""
    return fr if FR else _TR.get(en, en)


def hhmm(d):
    return d.strftime("%I:%M %p").lstrip("0") if LANG == "en" else d.strftime("%H:%M")


DAYS = {
    "fr": ["lundi", "mardi", "mercredi", "jeudi", "vendredi", "samedi", "dimanche"],
    "en": ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"],
    "es": ["lunes", "martes", "miércoles", "jueves", "viernes", "sábado", "domingo"],
    "de": ["Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag", "Sonntag"],
    "pt": ["segunda", "terça", "quarta", "quinta", "sexta", "sábado", "domingo"],
}
DAYS_FR, DAYS_EN = DAYS["fr"], DAYS[LANG]


def day_name(d):
    return DAYS[LANG][d.weekday()]


def duration(minutes):
    minutes = max(0, int(minutes))
    h, m = divmod(minutes, 60)
    if h >= 48:
        return "%d %s" % (h // 24, T("jours", "days"))
    return ("%d h %02d" % (h, m)) if h else "%d min" % m

# ------------------------------------------------------------------ Chemins

HOME = os.path.expanduser("~")
DATA = os.path.join(os.environ.get("XDG_DATA_HOME", os.path.join(HOME, ".local", "share")), "claude-usage-bar")
CONF = os.path.join(os.environ.get("XDG_CONFIG_HOME", os.path.join(HOME, ".config")), "claude-usage-bar")
CACHE = os.path.join(os.environ.get("XDG_CACHE_HOME", os.path.join(HOME, ".cache")), "claude-usage-bar")
AUTOSTART = os.path.join(os.environ.get("XDG_CONFIG_HOME", os.path.join(HOME, ".config")), "autostart", "claude-usage-bar.desktop")
for d in (DATA, CONF, CACHE):
    os.makedirs(d, exist_ok=True)


def claude_dir():
    return os.environ.get("CLAUDE_CONFIG_DIR") or os.path.join(HOME, ".claude")


class Config:
    path = os.path.join(CONF, "config.json")

    def __init__(self):
        try:
            with open(self.path) as f:
                self.data = json.load(f)
        except (OSError, ValueError):
            self.data = {}

    def get(self, k, default=None):
        return self.data.get(k, default)

    def set(self, k, v):
        self.data[k] = v
        try:
            with open(self.path, "w") as f:
                json.dump(self.data, f, indent=1)
        except OSError:
            pass


# ------------------------------------------------------------------ Données

USAGE_JS = r"""
(async () => {
  const send = (o) => window.webkit.messageHandlers.cu.postMessage(JSON.stringify(o));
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
    try { const a = await fetch('/api/account', { credentials: 'include' }); if (a.ok) { const j = await a.json(); who = j.email_address || j.full_name || j.display_name || null; } } catch (e) {}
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
      try { body = norm(await r.json()); if (body && typeof body === 'object') body._plan = planOf(org); } catch (e) {}
      diag.tried.push({ status: r.status, body: body });
      if (r.ok && body && (body.five_hour || body.seven_day)) { send({ kind: 'usage', status: 200, body: body, who: who, diag: diag }); return; }
      if (!first) first = { status: r.status, body: body };
    }
    send({ kind: 'usage', status: first ? first.status : 404, body: first ? first.body : null, who: who, diag: diag });
  } catch (e) { send({ kind: 'usage', status: 0, diag: { error: String(e) } }); }
})();
"""

LOGIN_JS = r"""
(async () => {
  try { const r = await fetch('/api/organizations', { credentials: 'include' }); window.webkit.messageHandlers.cu.postMessage(JSON.stringify({ kind: 'login', status: r.status })); }
  catch (e) {}
})();
"""


def parse_date(s):
    if not isinstance(s, str):
        return None
    s = re.sub(r"\.\d+", "", s).replace("Z", "+00:00")
    try:
        return dt.datetime.fromisoformat(s).astimezone().replace(tzinfo=None)
    except ValueError:
        return None


class Period:
    def __init__(self, pct, reset):
        self.pct, self.reset = pct, reset


def period(obj):
    if not isinstance(obj, dict) or obj.get("utilization") is None:
        return None
    try:
        return Period(float(obj["utilization"]), parse_date(obj.get("resets_at")))
    except (TypeError, ValueError):
        return None


def plan_name(plan):
    return {"free": T("Gratuit", "Free"), "pro": "Pro", "max5": "Max 5x", "max20": "Max 20x", "ultra": "Ultra",
            "team": "Team", "enterprise": "Enterprise"}.get(plan, "")


def fable_info(a):
    """Consommation Fable selon l'abonnement : (titre, % de la limite Fable ou None, lignes d'explication), ou None.
    Règles Anthropic : Max et Ultra incluent Fable jusqu'à 50 % de la limite hebdomadaire ; Pro et les sièges Team
    Standard le paient avec les crédits d'usage ; l'offre gratuite n'y a pas accès."""
    plan = a.plan or ""
    f = a.fable.pct if a.fable and a.fable.pct is not None else None
    title = "Fable" + (" · " + T("semaine", "week") if f is not None else "") + ("   (%s)" % plan_name(plan) if plan else "")
    week_left = max(0.0, 100 - a.p7.pct) if a.p7 and a.p7.pct is not None else None
    if plan in ("max5", "max20", "ultra") or f is not None:
        room = 50.0 if f is None else 50 * max(0.0, 1 - f / 100)
        if week_left is not None:
            room = min(room, week_left)
        lines = [T("Inclus jusqu'à 50 % de ta limite de la semaine", "Included up to 50% of your weekly limit"),
                 (T("Encore ≈ %d %% de ta limite de la semaine pour Fable", "≈ %d%% of your weekly limit still available for Fable") if f is not None else
                  T("Encore au plus %d %% de ta limite de la semaine pour Fable", "At most %d%% of your weekly limit still available for Fable")) % round(room)]
        return title, f, lines
    if plan == "pro":
        return title, None, [T("Non inclus dans Pro : Fable est payé avec les crédits d'usage", "Not included in Pro: Fable is paid with usage credits")]
    if plan in ("team", "enterprise"):
        return title, None, [T("Siège Premium : inclus jusqu'à 50 % de ta limite de la semaine", "Premium seat: included up to 50% of your weekly limit"),
                             T("Siège Standard : payé avec les crédits d'usage", "Standard seat: paid with usage credits")]
    if plan == "free":
        return title, None, [T("Fable n'est pas disponible avec l'offre gratuite", "Fable isn't available on the free plan")]
    return None


def pct_text(p):
    return "–" if p is None or p.pct is None else "%d %%" % round(p.pct)


def reset_text(d, long):
    if d is None:
        return ""
    s = (d - dt.datetime.now()).total_seconds()
    if s <= 0:
        return T("Réinitialisé", "Reset")
    h, m = int(s // 3600), int((s % 3600) // 60)
    if not long or h < 24:
        return T("Réinitialisation dans ", "Resets in ") + ("%d h " % h if h else "") + "%d min" % m
    day = day_name(d)
    return T("Réinitialisation ", "Resets ") + day + " " + hhmm(d)


def bar(p, n=12):
    if p is None or p.pct is None:
        return "▱" * n
    k = int(round(max(0, min(100, p.pct)) / 100 * n))
    return "▰" * k + "▱" * (n - k)


SPARK = "▁▂▃▄▅▆▇█"


def spark(values):
    mx = max(values) if values else 0
    if mx <= 0:
        return ""
    return "".join(SPARK[min(7, int(v / mx * 7.999))] if v > 0 else "▁" for v in values)


# ------------------------------------------------------------------ Historique et prévisions

class History:
    def __init__(self, account_id):
        self.path = os.path.join(DATA, "history-%s.csv" % account_id)
        self.samples = []
        try:
            with open(self.path) as f:
                for line in f:
                    p = line.strip().split(";")
                    if len(p) < 5 or not p[0]:
                        continue

                    def d(x):
                        return dt.datetime.fromtimestamp(float(x)) if x and float(x) > 0 else None

                    def n(x):
                        return float(x) if x else None
                    self.samples.append((d(p[0]), n(p[1]), n(p[2]), d(p[3]), d(p[4])))
        except (OSError, ValueError):
            pass

    def add(self, p5, p7):
        now = dt.datetime.now()
        self.samples.append((now, p5 and p5.pct, p7 and p7.pct, p5 and p5.reset, p7 and p7.reset))
        cutoff = now - dt.timedelta(days=35)
        self.samples = [s for s in self.samples if s[0] >= cutoff]

        def u(x):
            return str(int(x.timestamp())) if x else "0"

        def n(x):
            return "%.2f" % x if x is not None else ""
        try:
            with open(self.path, "w") as f:
                for s in self.samples:
                    f.write("%s;%s;%s;%s;%s\n" % (u(s[0]), n(s[1]), n(s[2]), u(s[3]), u(s[4])))
        except OSError:
            pass

    def delete(self):
        try:
            os.remove(self.path)
        except OSError:
            pass

    @staticmethod
    def _same(a, b):
        return a is not None and b is not None and abs((a - b).total_seconds()) < 180

    def forecast(self, week, now_p):
        if now_p is None or now_p.pct is None or now_p.reset is None:
            return None
        p = now_p.pct
        if p >= 100:
            return T("Limite atteinte", "Limit reached")
        now = dt.datetime.now()
        look = dt.timedelta(hours=24 if week else 1.5)
        pi, ri = (2, 4) if week else (1, 3)
        pts = [s for s in self.samples if self._same(s[ri], now_p.reset) and s[0] > now - look and s[pi] is not None]
        if len(pts) < 2:
            return None
        hours = (now - pts[0][0]).total_seconds() / 3600
        if hours < 0.15:
            return None
        rate = (p - pts[0][pi]) / hours
        if rate <= 0.05:
            return T("Rythme calme : pas de risque d'atteindre la limite", "Quiet pace: no risk of hitting the limit")
        eta = now + dt.timedelta(hours=(100 - p) / rate)
        if eta >= now_p.reset:
            return T("À ce rythme, tu n'atteindras pas la limite", "At this pace you won't hit the limit")
        when = ("" if eta.date() == now.date() else day_name(eta) + " ") + hhmm(eta)
        return T("⚠ À ce rythme, limite atteinte vers ", "⚠ At this pace, limit reached around ") + when

    def busy_hours(self):
        h = [0.0] * 24
        cutoff = dt.datetime.now() - dt.timedelta(days=7)
        for a, b in zip(self.samples, self.samples[1:]):
            if b[0] < cutoff or a[1] is None or b[1] is None or not self._same(a[3], b[3]):
                continue
            if b[1] > a[1]:
                h[b[0].hour] += b[1] - a[1]
        return h

    def since(self, days):
        cutoff = dt.datetime.now() - dt.timedelta(days=days)
        return [s for s in self.samples if s[0] >= cutoff]

    def last_week_summary(self):
        """Résumé des 7 jours précédant aujourd'hui : utilisation hebdo max et jour le plus chargé."""
        today = dt.datetime.combine(dt.date.today(), dt.time())
        start = today - dt.timedelta(days=7)
        pts = [s for s in self.samples if start <= s[0] < today]
        if len(pts) < 2:
            return None
        peak7 = max((s[2] for s in pts if s[2] is not None), default=None)
        per_day = {}
        for a, b in zip(pts, pts[1:]):
            if a[1] is not None and b[1] is not None and self._same(a[3], b[3]) and b[1] > a[1]:
                per_day[b[0].date()] = per_day.get(b[0].date(), 0) + b[1] - a[1]
        busiest = max(per_day, key=per_day.get) if per_day else None
        return {"peak7": peak7, "busiest": busiest}

    def week_days(self):
        """Utilisation hebdomadaire maximale de chacun des 7 derniers jours."""
        today = dt.date.today()
        out = []
        for i in range(6, -1, -1):
            day = today - dt.timedelta(days=i)
            vals = [s[2] for s in self.samples if s[0].date() == day and s[2] is not None]
            out.append(max(vals) if vals else 0)
        return out


# ------------------------------------------------------------------ Statistiques Claude Code

RX_TS = re.compile(r'"timestamp"\s*:\s*"([^"]+)"')
RX_CWD = re.compile(r'"cwd"\s*:\s*"((?:[^"\\]|\\.)*)"')
RX_ID = re.compile(r'"message"\s*:\s*\{[^{}]*?"id"\s*:\s*"([^"]+)"')
RX_REQ = re.compile(r'"requestId"\s*:\s*"([^"]+)"')
RX_FIELDS = [re.compile(r'"%s"\s*:\s*(\d+)' % f) for f in
             ("input_tokens", "output_tokens", "cache_creation_input_tokens", "cache_read_input_tokens")]


def code_stats(days=30):
    """Tokens Claude Code des `days` derniers jours, lus dans ~/.claude/projects : par jour et par projet."""
    root = os.path.join(claude_dir(), "projects")
    if not os.path.isdir(root):
        return None
    today = dt.date.today()
    first = today - dt.timedelta(days=days - 1)
    start = dt.datetime.combine(first, dt.time()).timestamp()
    seen, per_day, proj_today, proj_7d = set(), {}, {}, {}
    msgs_today = 0
    week_start = today - dt.timedelta(days=6)
    for path in glob.glob(os.path.join(root, "**", "*.jsonl"), recursive=True):
        try:
            if os.path.getmtime(path) < start:
                continue
            fallback = os.path.basename(os.path.dirname(path))
            with open(path, encoding="utf-8", errors="replace") as f:
                for line in f:
                    if '"usage"' not in line:
                        continue
                    m = RX_TS.search(line)
                    d = parse_date(m.group(1)) if m else None
                    if d is None or d.date() < first:
                        continue
                    mid = RX_ID.search(line)
                    if mid:
                        req = RX_REQ.search(line)
                        key = mid.group(1) + "|" + (req.group(1) if req else "")
                        if key in seen:
                            continue
                        seen.add(key)
                    tk = sum(int(r.search(line).group(1)) for r in RX_FIELDS if r.search(line))
                    if not tk:
                        continue
                    c = RX_CWD.search(line)
                    proj = (os.path.basename(c.group(1).replace("\\\\", "\\").rstrip("/\\")) if c else fallback) or fallback
                    day = d.date()
                    per_day[day] = per_day.get(day, 0) + tk
                    if day >= week_start:
                        proj_7d[proj] = proj_7d.get(proj, 0) + tk
                    if day == today:
                        msgs_today += 1
                        proj_today[proj] = proj_today.get(proj, 0) + tk
        except OSError:
            continue
    top = lambda d, n: sorted(d.items(), key=lambda kv: -kv[1])[:n]  # noqa: E731
    return {"tokens": per_day.get(today, 0), "messages": msgs_today, "projects": top(proj_today, 3),
            "projects_7d": top(proj_7d, 5), "per_day": per_day,
            "tokens_7d": sum(v for k, v in per_day.items() if k >= week_start)}


def code_stats_today():
    return code_stats(1)


def extract_from_deb(data, member):
    """Lit un fichier dans un paquet .deb (archive ar contenant data.tar.*)."""
    import io
    import tarfile
    if data[:8] != b"!<arch>\n":
        return None
    pos = 8
    while pos + 60 <= len(data):
        name = data[pos:pos + 16].decode().strip().rstrip("/")
        size = int(data[pos + 48:pos + 58].decode().strip())
        body = data[pos + 60:pos + 60 + size]
        pos += 60 + size + (size % 2)
        if name.startswith("data.tar"):
            with tarfile.open(fileobj=io.BytesIO(body), mode="r:*") as tf:
                for cand in ("./" + member, member):
                    try:
                        return tf.extractfile(cand).read()
                    except (KeyError, AttributeError):
                        continue
    return None


def fmt_tokens(n):
    if n >= 1_000_000:
        return ("%.1f M" % (n / 1e6)).replace(".", "," if FR else ".")
    if n >= 1000:
        return "%d k" % round(n / 1000)
    return str(n)


# ------------------------------------------------------------------ Réseau

def http_json(url, headers=None, timeout=15):
    req = urllib.request.Request(url, headers=dict({"User-Agent": "ClaudeUsageBar/" + VERSION}, **(headers or {})))
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return r.status, json.loads(r.read().decode("utf-8"))


def read_token():
    try:
        with open(os.path.join(claude_dir(), ".credentials.json")) as f:
            return json.load(f)["claudeAiOauth"]["accessToken"]
    except (OSError, ValueError, KeyError, TypeError):
        return None


def in_thread(fn, done):
    def run():
        try:
            res = fn()
        except Exception:  # noqa: BLE001
            res = None
        GLib.idle_add(done, res)
    threading.Thread(target=run, daemon=True).start()


# ------------------------------------------------------------------ Styles de l'icône (grille de 32 × 32)

ORANGE, BLUE = (0.851, 0.467, 0.341), (0.357, 0.553, 0.937)
GREEN, AMBER, RED = (0.275, 0.745, 0.431), (0.961, 0.651, 0.137), (1.0, 0.353, 0.314)


def _hex(h):
    return tuple(int(h[i:i + 2], 16) / 255 for i in (0, 2, 4))


# Thèmes de couleurs : (id, nom FR, nom EN, couleur session, couleur semaine)
THEMES = (("claude", "Claude", "Claude", "D97757", "5B8DEF"),
          ("ocean", "Océan", "Ocean", "1D9E75", "378ADD"),
          ("forest", "Forêt", "Forest", "639922", "BA7517"),
          ("violet", "Violet", "Violet", "7F77DD", "D4537E"),
          ("mono", "Monochrome", "Monochrome", "B0B0B0", "707070"))
THEME = "claude"


def apply_theme(tid):
    global ORANGE, BLUE, THEME
    th = next((x for x in THEMES if x[0] == tid), THEMES[0])
    THEME, ORANGE, BLUE = th[0], _hex(th[3]), _hex(th[4])


def _level(p):
    return RED if (p or 0) >= 90 else AMBER if (p or 0) >= 70 else ORANGE


def draw_icon(path, style, p5, p7, badge, phase, size=64, tile=False):
    s = cairo.ImageSurface(cairo.FORMAT_ARGB32, size, size)
    c = cairo.Context(s)
    c.scale(size / 32, size / 32)
    if tile:  # fond sombre arrondi, pour afficher l'icône sur une fenêtre claire
        round_rect(c, 0, 0, 32, 32, 7)
        c.set_source_rgb(0.12, 0.12, 0.13)
        c.fill()
        c.translate(3, 3)
        c.scale(26 / 32, 26 / 32)
    paint_icon(c, style, p5, p7, badge, phase)
    s.write_to_png(path)


def paint_icon(c, style, p5, p7, badge, phase):
    """Dessine l'icône sur une grille de 32 × 32 dans le contexte cairo donné."""
    fg, tr = (1, 1, 1, 1), (1, 1, 1, 0.32)
    f5 = max(0, min(1, (p5 or 0) / 100))
    f7 = max(0, min(1, (p7 or 0) / 100))
    rad = math.radians

    def arc(rgb, w, r, start, sweep, rnd, alpha=1.0):
        if sweep <= 0:
            return
        c.set_line_width(w)
        c.set_line_cap(cairo.LINE_CAP_ROUND if rnd else cairo.LINE_CAP_BUTT)
        c.set_source_rgba(*(rgb[:3] + (alpha,)) if len(rgb) == 3 else rgb)
        c.new_path()
        c.arc(16, 16, r, rad(start), rad(start + min(359.99, sweep)))
        c.stroke()

    def rrect(rgba, x, y, w, h, r):
        r = min(r, w / 2, h / 2)
        c.new_path()
        c.arc(x + w - r, y + r, r, rad(-90), 0)
        c.arc(x + w - r, y + h - r, r, 0, rad(90))
        c.arc(x + r, y + h - r, r, rad(90), rad(180))
        c.arc(x + r, y + r, r, rad(180), rad(270))
        c.close_path()
        c.set_source_rgba(*(rgba + (1,)) if len(rgba) == 3 else rgba)
        c.fill()

    if style == "pie":
        arc(tr, 3.5, 14, 0, 360, False)
        if p7 is not None:
            arc(BLUE, 3.5, 14, -90, 360 * max(0.04, f7), True)
        c.set_source_rgba(*tr)
        c.arc(16, 16, 9.5, 0, 2 * math.pi)
        c.fill()
        if p5 is not None and f5 > 0:
            c.set_source_rgb(*_level(p5))
            c.move_to(16, 16)
            c.arc(16, 16, 9.5, rad(-90), rad(-90 + 360 * f5))
            c.close_path()
            c.fill()
    elif style == "bars":
        rrect(tr, 2, 2, 12, 28, 3)
        rrect(tr, 18, 2, 12, 28, 3)
        if p5 is not None:
            h = max(2, 28 * f5)
            rrect(_level(p5), 2, 30 - h, 12, h, 3)
        if p7 is not None:
            h = max(2, 28 * f7)
            rrect(BLUE, 18, 30 - h, 12, h, 3)
    elif style == "water":
        c.set_source_rgba(*tr)
        c.arc(16, 16, 12, 0, 2 * math.pi)
        c.fill()
        if p5 is not None:
            level = 3 + 26 * (1 - f5)
            c.save()
            c.arc(16, 16, 12, 0, 2 * math.pi)
            c.clip()
            c.move_to(0, level + 1.4 * math.sin(phase))
            for x in range(1, 33):
                c.line_to(x, level + 1.4 * math.sin(x / 32 * 2 * math.pi * 1.5 + phase))
            c.line_to(32, 32)
            c.line_to(0, 32)
            c.close_path()
            c.set_source_rgb(*_level(p5))
            c.fill()
            c.restore()
        arc(tr, 2.6, 14.6, 0, 360, False)
        if p7 is not None:
            arc(BLUE, 2.6, 14.6, -90, 360 * max(0.04, f7), True)
    elif style == "classic":
        arc(GREEN, 4, 13, 135, 270 * 0.7, False)
        arc(AMBER, 4, 13, 135 + 270 * 0.7, 270 * 0.2, False)
        arc(RED, 4, 13, 135 + 270 * 0.9, 270 * 0.1, False)
        c.set_source_rgba(*tr)
        for i in range(11):
            a = rad(135 + 27 * i)
            c.set_line_width(1.6 if i % 5 == 0 else 1)
            c.move_to(16 + 8.6 * math.cos(a), 16 + 8.6 * math.sin(a))
            c.line_to(16 + 10.4 * math.cos(a), 16 + 10.4 * math.sin(a))
            c.stroke()
        a = rad(135 + 270 * f5)
        c.set_source_rgba(*fg)
        c.set_line_width(2.6)
        c.set_line_cap(cairo.LINE_CAP_ROUND)
        c.move_to(16, 16)
        c.line_to(16 + 11.5 * math.cos(a), 16 + 11.5 * math.sin(a))
        c.stroke()
        c.arc(16, 16, 2.8, 0, 2 * math.pi)
        c.fill()
        rrect(tr, 5, 27.5, 22, 3.2, 1.6)
        if p7 is not None:
            rrect(BLUE, 5, 27.5, max(3, 22 * f7), 3.2, 1.6)
    else:  # rings
        arc(tr, 4.5, 13, 0, 360, False)
        if p7 is not None:
            arc(BLUE, 4.5, 13, -90, 360 * max(0.04, f7), True)
        arc(tr, 4.5, 6.4, 0, 360, False)
        if p5 is not None:
            arc(ORANGE, 4.5, 6.4, -90, 360 * max(0.04, f5), True)
    if badge:
        c.set_source_rgb(*(AMBER if badge == "orange" else BLUE))
        c.arc(27, 5, 4.5, 0, 2 * math.pi)
        c.fill()


# ------------------------------------------------------------------ Compte claude.ai

class Account:
    def __init__(self, app, aid, name):
        self.app, self.id, self.name = app, aid, name
        base = os.path.join(DATA, "accounts", aid)
        dm = WebKit2.WebsiteDataManager(base_data_directory=os.path.join(base, "data"),
                                        base_cache_directory=os.path.join(base, "cache"))
        try:
            cm = dm.get_cookie_manager()
            cm.set_persistent_storage(os.path.join(base, "cookies.sqlite"), WebKit2.CookiePersistentStorage.SQLITE)
        except Exception:  # noqa: BLE001
            pass
        self.context = WebKit2.WebContext.new_with_website_data_manager(dm)
        self.web = self.new_view(self.on_message)
        self.window = Gtk.OffscreenWindow()
        self.window.add(self.web)
        self.window.show_all()
        self.ready = self.pending = self.loading = self.needs_login = self.auto_login_shown = False
        self.loading_since = dt.datetime.min
        self.p5 = self.p7 = None
        self.extras = []
        self.plan, self.fable = "", None
        self.updated = None
        self.status = T("Chargement…", "Loading…")
        self.last_diag = ""
        self.history = History(aid)
        self.notified = {}
        self.last_reset5 = None
        self.last_p5 = 0
        self.web.connect("load-changed", self.on_load)
        self.web.load_uri("https://claude.ai/settings/usage")

    def new_view(self, handler):
        ucm = WebKit2.UserContentManager()
        ucm.register_script_message_handler("cu")
        ucm.connect("script-message-received::cu", lambda m, r: handler(r))
        view = WebKit2.WebView(web_context=self.context, user_content_manager=ucm)
        view.get_settings().set_user_agent(
            "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15")
        return view

    @staticmethod
    def message_text(res):
        v = res.get_js_value() if hasattr(res, "get_js_value") else res
        return v.to_string()

    def on_load(self, web, event):
        if event == WebKit2.LoadEvent.FINISHED:
            self.ready = True
            if self.pending:
                self.fetch_web()

    def run_js(self, view, js):
        if hasattr(view, "evaluate_javascript"):
            view.evaluate_javascript(js, -1, None, None, None, None, None)
        else:
            view.run_javascript(js, None, None, None)

    def fetch_web(self):
        if not self.ready:
            self.pending = True
            return
        self.pending = False
        self.run_js(self.web, USAGE_JS)

    def on_message(self, res):
        try:
            s = self.message_text(res)
            obj = json.loads(s)
        except Exception:  # noqa: BLE001
            return
        self.loading = False
        self.last_diag = s
        self.app.handle(self, int(obj.get("status") or 0), obj.get("body"), obj.get("who"))

    def display(self, index):
        return self.name or T("Compte %d", "Account %d") % (index + 1)


# ------------------------------------------------------------------ Application

class App:
    def __init__(self):
        self.cfg = Config()
        apply_theme(self.cfg.get("theme", "claude"))
        self.stats_win = self.widget = self.onboarding = None
        self.accounts = []
        for e in self.cfg.get("accounts", []) or []:
            self.accounts.append(Account(self, e[0], e[1] if len(e) > 1 and e[1] else None))
        if not self.accounts:
            self.accounts.append(Account(self, "default", None))
        aid = self.cfg.get("active")
        self.active = next((a for a in self.accounts if a.id == aid), self.accounts[0])
        self.code = None
        self.latest = self.latest_url = None
        self.status_ind, self.status_text = "", None
        self.login_win = None

        self.ind = AppIndicator.Indicator.new("claude-usage-bar", "", AppIndicator.IndicatorCategory.APPLICATION_STATUS)
        self.ind.set_status(AppIndicator.IndicatorStatus.ACTIVE)
        self.ind.set_title("Claude Usage")
        self.menu = Gtk.Menu()
        self.ind.set_menu(self.menu)

        if self.cfg.get("autostart_setup") is None:
            self.cfg.set("autostart_setup", True)
            if not os.path.exists(AUTOSTART):
                self.toggle_autostart()

        self.refresh_all()
        self.refresh_code()
        self.check_status()
        self.check_update()
        self.render()
        self.update_animation()
        if self.cfg.get("widget", False):
            self.toggle_widget(True)
        if not self.cfg.get("onboarded", False):
            GLib.timeout_add_seconds(2, lambda: (self.show_onboarding(), False)[1])
        GLib.timeout_add_seconds(300, self.every5)
        GLib.timeout_add_seconds(60, self.every1)
        GLib.timeout_add_seconds(3600, self.every_hour)

    def every5(self):
        self.refresh_all()
        self.refresh_code()
        self.check_status()
        return True

    def every1(self):
        self.render()
        return True

    def every_hour(self):
        self.check_update()
        return True

    def save_accounts(self):
        self.cfg.set("accounts", [[a.id, a.name or ""] for a in self.accounts])
        self.cfg.set("active", self.active.id)

    def display(self, a):
        return a.display(self.accounts.index(a))

    # ---- lecture ----

    def refresh_all(self, *_):
        for a in self.accounts:
            self.refresh(a)

    def refresh(self, a):
        if a.loading and (dt.datetime.now() - a.loading_since).total_seconds() < 40:
            return
        a.loading = True
        a.loading_since = dt.datetime.now()
        a.status = T("Actualisation…", "Refreshing…")
        token = read_token() if len(self.accounts) == 1 else None
        if not token:
            a.fetch_web()
            return

        def fetch():
            return http_json("https://api.anthropic.com/api/oauth/usage",
                             {"Authorization": "Bearer " + token, "anthropic-beta": "oauth-2025-04-20"})

        def done(res):
            if not res or res[0] != 200 or not (period(res[1].get("five_hour")) or period(res[1].get("seven_day"))):
                a.fetch_web()
                return False
            a.loading = False
            a.last_diag = json.dumps(res[1])
            self.handle(a, 200, res[1], None)
            return False
        in_thread(fetch, done)

    def handle(self, a, code, body, who):
        if code == 200 and isinstance(body, dict):
            a.p5, a.p7 = period(body.get("five_hour")), period(body.get("seven_day"))
            a.extras = []
            for k, label in (("seven_day_opus", "Opus"), ("seven_day_sonnet", "Sonnet"), ("seven_day_haiku", "Haiku")):
                p = period(body.get(k))
                if p:
                    a.extras.append((label + T(" · semaine", " · week"), p.pct))
            a.plan = body.get("_plan") or a.plan
            a.fable = next((period(v) for k, v in body.items()
                            if isinstance(k, str) and k.startswith("seven_day_") and re.search("fable|mythos", k) and period(v)), None)
            x = body.get("extra_usage")
            if isinstance(x, dict) and x.get("is_enabled") and period(x):
                a.extras.append((T("Usage supplémentaire", "Extra usage"), period(x).pct))
            if who and a.name != who:
                a.name = who
                self.save_accounts()
            a.updated = dt.datetime.now()
            a.needs_login = False
            a.status = None
            if a.p5 is None and a.p7 is None:
                a.status = T("Aucune limite pour ce compte (offre gratuite ?)", "No limits for this account (free plan?)")
            else:
                a.history.add(a.p5, a.p7)
                self.notify_usage(a)
        elif code in (401, 403):
            a.needs_login = True
            a.status = T("Non connecté à ton compte Claude", "Not signed in to your Claude account")
            if not a.auto_login_shown:
                a.auto_login_shown = True
                self.open_login(a)
        elif code == 429:
            a.status = T("Trop de requêtes, nouvel essai dans 5 min", "Too many requests, retrying in 5 min")
        elif code == 0:
            a.status = T("Pas de connexion Internet", "No internet connection")
        else:
            a.status = T("Erreur ", "Error ") + str(code)
        self.render()

    # ---- notifications ----

    def toast(self, title, body, force=False):
        if not force and (not self.cfg.get("notifications", True) or time.time() < self.cfg.get("dnd_until", 0)):
            return
        try:
            if Notify:
                Notify.Notification.new(title, body, "claude-usage-bar").show()
            else:
                subprocess.Popen(["notify-send", "-a", "Claude Usage", title, body])
        except Exception:  # noqa: BLE001
            pass

    def notify_usage(self, a):
        prefix = self.display(a) + " — " if len(self.accounts) > 1 else ""
        if a.p5 and a.p5.reset:
            if a.last_reset5 and abs((a.p5.reset - a.last_reset5).total_seconds()) > 1800 and a.last_p5 >= 5:
                self.toast(prefix + T("Session réinitialisée", "Session reset"),
                           T("Ta limite de 5 h est de nouveau disponible : tu peux reprendre.",
                             "Your 5-hour limit is available again: you can get back to it."))
            a.last_reset5, a.last_p5 = a.p5.reset, a.p5.pct or 0
        thresholds = sorted(self.cfg.get("thresholds", [80, 95]))
        for key, p, label in (("5", a.p5, T("Session (5 h)", "Session (5 h)")), ("7", a.p7, T("Semaine", "Week"))):
            if p is None or p.pct is None:
                continue
            level = max([x for x in thresholds if p.pct >= x], default=0)
            k = key + "|" + (p.reset.strftime("%Y%m%d%H") if p.reset else "")
            if level > a.notified.get(k, 0):
                a.notified[k] = level
                self.toast("%s%s : %d %%" % (prefix, label, round(p.pct)), T("Réinitialisation : ", "Resets: ") + reset_text(p.reset, True).lower())
        # Quota bientôt perdu : peu utilisé alors que la réinitialisation approche.
        if self.cfg.get("low_alert", True):
            now = dt.datetime.now()
            for key, p, window, msg in (
                    ("l5", a.p5, 30, T("Il te reste %s de ta session de 5 h, qui se réinitialise dans %s : profites-en !",
                                       "You still have %s of your 5-hour session, which resets in %s — make the most of it!")),
                    ("l7", a.p7, 24 * 60, T("Il te reste %s de ta limite de la semaine, qui se réinitialise dans %s : profites-en !",
                                            "You still have %s of your weekly limit, which resets in %s — make the most of it!"))):
                if p is None or p.pct is None or p.reset is None:
                    continue
                left = (p.reset - now).total_seconds() / 60
                k = key + "|" + p.reset.strftime("%Y%m%d%H")
                if 0 < left <= window and p.pct <= 50 and not a.notified.get(k):
                    a.notified[k] = 1
                    self.toast(prefix + T("Quota bientôt perdu", "Quota about to expire"), msg % ("%d %%" % round(100 - p.pct), duration(left)))
        self.weekly_summary(a)

    def weekly_summary(self, a):
        now = dt.datetime.now()
        key = now.date().isoformat()
        if not self.cfg.get("weekly_summary", True) or now.weekday() != 0 or now.hour < 9 or self.cfg.get("last_summary") == key:
            return
        s = a.history.last_week_summary()
        if not s:
            return
        self.cfg.set("last_summary", key)
        parts = []
        if s["peak7"] is not None:
            parts.append(T("utilisation max de la semaine %d %%", "weekly usage peaked at %d%%") % round(s["peak7"]))
        if s["busiest"]:
            parts.append(T("jour le plus chargé : %s", "busiest day: %s") % day_name(s["busiest"]))
        if self.code and self.code.get("tokens_7d"):
            parts.append(T("%s tokens Claude Code", "%s Claude Code tokens") % fmt_tokens(self.code["tokens_7d"]))
        self.toast(T("Ta semaine avec Claude", "Your week with Claude"), (", ".join(parts) + ".").capitalize())

    # ---- statut, mises à jour, Claude Code ----

    def check_status(self):
        def fetch():
            for url in ("https://status.claude.com/api/v2/status.json", "https://status.anthropic.com/api/v2/status.json"):
                try:
                    return http_json(url)[1]["status"]
                except Exception:  # noqa: BLE001
                    continue
            return None

        def done(st):
            if st:
                self.status_ind = st.get("indicator", "")
                self.status_text = (T("Tous les services Claude fonctionnent", "All Claude services operational") if self.status_ind == "none"
                                    else T("Incident en cours : ", "Ongoing incident: ") + st.get("description", ""))
                self.render()
            return False
        in_thread(fetch, done)

    def check_update(self, manual=False):
        """Vérifie la dernière version publiée. manual=True (bouton « Rechercher les mises à jour ») :
        installe tout de suite si une version plus récente existe, sinon le dit dans une fenêtre."""
        def ver(s):
            return tuple(int(x) for x in (re.findall(r"\d+", s) + ["0", "0", "0"])[:3])

        def fetch():
            return http_json("https://api.github.com/repos/%s/releases/latest" % REPO)[1]

        def done(j):
            self.checking = False
            if manual and not j:
                self.message(T("Impossible de vérifier les mises à jour. Vérifie ta connexion Internet et réessaie.",
                               "Couldn't check for updates. Check your internet connection and try again."))
                return False
            if j and (manual or sum(ver(VERSION)) > 0):
                tag = j.get("tag_name", "").lstrip("v")
                if manual and ver(tag) <= ver(VERSION):
                    self.message(T("Tu as déjà la dernière version (%s).", "You already have the latest version (%s).") % VERSION)
                    return False
                if ver(tag) > ver(VERSION):
                    first = self.latest != tag
                    self.latest, self.latest_url = tag, j.get("html_url")
                    assets = {a.get("name"): a.get("browser_download_url") for a in j.get("assets", [])}
                    self.update_assets = (assets.get("claude-usage-bar_all.deb"), assets.get("SHA256SUMS.txt"))
                    if manual and self.pending_deb:
                        self.install_deb()
                    elif (manual or self.cfg.get("auto_update", True)) and all(self.update_assets) and not self.updating:
                        if manual:
                            self.toast(T("Mise à jour vers ", "Updating to ") + tag,
                                       T("Téléchargement en cours, Claude Usage redémarre ensuite.", "Downloading, then Claude Usage restarts."), force=True)
                        self.install_update(tag, manual)
                    elif manual:
                        webbrowser.open(self.latest_url or "https://github.com/%s/releases/latest" % REPO)
                    elif first:
                        self.toast(T("Mise à jour disponible", "Update available"), "Claude Usage %s %s" % (tag, T("est disponible.", "is available.")))
                    self.render()
            return False
        if manual:
            if self.checking:
                return
            self.checking = True
        in_thread(fetch, done)

    checking = False
    updating = False

    def message(self, text):
        d = Gtk.MessageDialog(message_type=Gtk.MessageType.INFO, buttons=Gtk.ButtonsType.OK, text="Claude Usage")
        d.format_secondary_text(text)
        d.set_position(Gtk.WindowPosition.CENTER)
        d.set_keep_above(True)
        d.run()
        d.destroy()
    update_assets = (None, None)

    def install_update(self, tag, manual=False):
        """Télécharge le .deb, vérifie son empreinte SHA-256, puis :
        - installation dans le dossier de l'utilisateur : remplace le script et redémarre, sans rien demander ;
        - paquet .deb du système : demande le mot de passe (pkexec) pour l'installer, puis redémarre."""
        deb_url, sums_url = self.update_assets
        if not deb_url or not sums_url:
            webbrowser.open(self.latest_url or "https://github.com/%s/releases/latest" % REPO)
            return
        self.updating = True
        system = os.path.abspath(__file__).startswith("/usr/")

        def fetch():
            import hashlib
            req = lambda u: urllib.request.urlopen(urllib.request.Request(u, headers={"User-Agent": "ClaudeUsageBar"}), timeout=120).read()
            sums = req(sums_url).decode()
            expected = next((l.split()[0].lower() for l in sums.splitlines() if l.strip().endswith("claude-usage-bar_all.deb")), None)
            data = req(deb_url)
            if not expected or hashlib.sha256(data).hexdigest() != expected:
                return None
            if system:
                path = os.path.join(CACHE, "claude-usage-bar_%s_all.deb" % tag)
                with open(path, "wb") as f:
                    f.write(data)
                return ("deb", path)
            return ("script", extract_from_deb(data, "usr/lib/claude-usage-bar/claude_usage.py"))

        def done(res):
            self.updating = False
            if not res or res[1] is None:
                if manual:
                    self.message(T("La mise à jour %s n'a pas pu être installée (téléchargement ou vérification échoués). La page de téléchargement va s'ouvrir.",
                                   "Update %s couldn't be installed (download or verification failed). The download page will open.") % tag)
                    webbrowser.open(self.latest_url or "https://github.com/%s/releases/latest" % REPO)
                else:
                    self.toast(T("Mise à jour disponible", "Update available"), "Claude Usage %s %s" % (tag, T("est disponible.", "is available.")))
                return False
            if res[0] == "script":
                try:
                    with open(os.path.abspath(__file__), "wb") as f:
                        f.write(res[1])
                except OSError:
                    return False
                self.toast(T("Claude Usage mis à jour", "Claude Usage updated"), T("Version ", "Version ") + tag)
                os.execv(sys.executable, [sys.executable, os.path.abspath(__file__)])
            else:
                self.pending_deb = res[1]
                if manual:
                    self.install_deb()
                    return False
                self.toast(T("Mise à jour %s prête", "Update %s ready") % tag,
                           T("Clique sur « Installer la mise à jour » dans le menu.", "Click “Install update” in the menu."))
                self.render()
            return False
        in_thread(fetch, done)

    pending_deb = None

    def install_deb(self):
        if not self.pending_deb:
            return
        cmd = ["pkexec", "apt-get", "install", "-y", self.pending_deb]

        def run():
            return subprocess.call(cmd) == 0

        def done(ok):
            if ok:
                subprocess.Popen(["sh", "-c", "sleep 1; claude-usage-bar"], start_new_session=True)
                Gtk.main_quit()
            return False
        in_thread(run, done)

    def refresh_code(self):
        def done(s):
            self.code = s
            self.render()
            return False
        in_thread(lambda: code_stats(30), done)

    # ---- connexion ----

    def open_login(self, a):
        if self.login_win:
            self.login_win.destroy()
        win = Gtk.Window(title=T("Connexion à Claude", "Sign in to Claude") + (" — " + self.display(a) if len(self.accounts) > 1 else ""))
        win.set_default_size(480, 720)
        win.set_position(Gtk.WindowPosition.CENTER)
        state = {"done": False}

        def on_msg(res):
            try:
                obj = json.loads(Account.message_text(res))
            except Exception:  # noqa: BLE001
                return
            if obj.get("kind") == "login" and obj.get("status") == 200 and not state["done"]:
                state["done"] = True
                win.destroy()
                a.ready, a.pending, a.loading = False, True, False
                a.web.reload()
                self.refresh(a)

        view = a.new_view(on_msg)
        win.add(view)
        view.load_uri("https://claude.ai/login")

        def poll():
            if state["done"]:
                return False
            uri = view.get_uri() or ""
            if "claude.ai" in uri:
                a.run_js(view, LOGIN_JS)
            return True
        GLib.timeout_add_seconds(2, poll)

        def closed(*_):
            state["done"] = True
            self.login_win = None
        win.connect("destroy", closed)
        win.show_all()
        self.login_win = win

    def logout(self, a):
        try:
            a.context.get_website_data_manager().clear(WebKit2.WebsiteDataTypes.ALL, 0, None, None, None)
        except Exception:  # noqa: BLE001
            pass
        a.p5 = a.p7 = None
        a.extras = []
        a.needs_login = True
        a.status = T("Déconnecté", "Signed out")
        a.ready = False
        a.web.reload()
        self.render()

    def add_account(self):
        a = Account(self, uuid.uuid4().hex[:8], None)
        a.auto_login_shown = True
        self.accounts.append(a)
        self.active = a
        self.save_accounts()
        self.open_login(a)
        self.render()

    def remove_active(self):
        if len(self.accounts) <= 1:
            return
        a = self.active
        self.accounts.remove(a)
        self.active = self.accounts[0]
        a.history.delete()
        a.window.destroy()
        subprocess.Popen(["rm", "-rf", os.path.join(DATA, "accounts", a.id)])
        self.save_accounts()
        self.render()

    def select(self, a):
        self.active = a
        self.save_accounts()
        self.render()

    # ---- autostart ----

    def toggle_autostart(self, *_):
        if os.path.exists(AUTOSTART):
            os.remove(AUTOSTART)
            return
        os.makedirs(os.path.dirname(AUTOSTART), exist_ok=True)
        exe = sys.argv[0] if os.path.isabs(sys.argv[0]) else os.path.abspath(sys.argv[0])
        cmd = "claude-usage-bar" if exe.startswith("/usr/") else "%s %s" % (sys.executable, exe)
        with open(AUTOSTART, "w") as f:
            f.write("[Desktop Entry]\nType=Application\nName=Claude Usage\nExec=%s\nIcon=claude-usage-bar\nX-GNOME-Autostart-enabled=true\n" % cmd)

    # ---- affichage ----

    STYLES = (("rings", "Anneaux", "Rings"), ("pie", "Camembert", "Pie"), ("bars", "Deux barres", "Two bars"),
              ("water", "Niveau d'eau (animé)", "Water level (animated)"), ("classic", "Compteur de vitesse", "Speedometer"))
    FRAMES = 18  # images de la vague animée (cycle complet)

    def icon(self, a, frame=0):
        style = self.cfg.get("icon_style", "rings")
        badge = "orange" if self.status_ind not in ("", "none") else ("blue" if self.latest else "")
        v5 = None if not a.p5 or a.p5.pct is None else int(round(a.p5.pct))
        v7 = None if not a.p7 or a.p7.pct is None else int(round(a.p7.pct))
        frame = frame if style == "water" else 0
        path = os.path.join(CACHE, "icon-%s-%s-%s-%s-%s-%d.png" % (THEME, style, v5, v7, badge, frame))
        if not os.path.exists(path):
            draw_icon(path, style, v5, v7, badge, 2 * math.pi * frame / self.FRAMES)
        return path

    def update_icon(self, frame=0):
        a = self.active
        try:
            self.ind.set_icon_full(self.icon(a, frame), "Claude Usage")
        except Exception:  # noqa: BLE001
            self.ind.set_icon(self.icon(a, frame))

    anim_frame = 0
    anim_source = None

    def update_animation(self):
        if self.cfg.get("icon_style", "rings") == "water":
            if self.anim_source is None:
                def tick():
                    self.anim_frame = (self.anim_frame + 1) % self.FRAMES
                    self.update_icon(self.anim_frame)
                    return True
                self.anim_source = GLib.timeout_add(150, tick)
        elif self.anim_source is not None:
            GLib.source_remove(self.anim_source)
            self.anim_source = None

    def set_style(self, sid):
        self.cfg.set("icon_style", sid)
        self.update_animation()
        self.render()

    def item(self, label, cb=None, sensitive=True, check=None):
        if check is not None:
            it = Gtk.CheckMenuItem(label=label)
            it.set_active(check)
        else:
            it = Gtk.MenuItem(label=label)
        if cb:
            it.connect("activate", lambda *_: cb())
        it.set_sensitive(sensitive and cb is not None)
        self.menu.append(it)
        return it

    def sep(self, menu=None):
        (menu or self.menu).append(Gtk.SeparatorMenuItem())

    def render(self):
        a = self.active
        self.update_icon(self.anim_frame)
        self.ind.set_label(self.label_text(a), "100% · 100%")
        if self.widget:
            self.widget.queue_draw()
        if self.stats_win:
            self.stats_win.queue_draw()

        for child in self.menu.get_children():
            self.menu.remove(child)
        head = T("Utilisation Claude", "Claude usage") + ("   ·   " + self.display(a) if len(self.accounts) > 1 else "")
        self.item(head)
        if self.status_text:
            self.item(("● " if self.status_ind == "none" else "▲ ") + self.status_text, lambda: webbrowser.open("https://status.claude.com"))
        if self.pending_deb:
            self.item(T("⬆ Installer la mise à jour %s…", "⬆ Install update %s…") % self.latest, self.install_deb)
        elif self.latest:
            self.item(T("⬆ Version %s disponible — installer…", "⬆ Version %s available — install…") % self.latest,
                      lambda: self.install_update(self.latest) if all(self.update_assets) else
                      webbrowser.open(self.latest_url or "https://github.com/%s/releases/latest" % REPO))
        self.sep()
        for label, p, long, week in ((T("Session (5 h)", "Session (5 h)"), a.p5, False, False), (T("Semaine", "Week"), a.p7, True, True)):
            self.item("%s   %s   %s" % (label, bar(p), pct_text(p)))
            self.item("      " + (reset_text(p.reset, long) if p else T("Pas de donnée", "No data")))
            f = a.history.forecast(week, p)
            if f:
                self.item("      " + f)
        for label, v in a.extras:
            self.item("%s   %s   %d %%" % (label, bar(Period(v, None), 8), round(v)))
        fi = fable_info(a)
        if fi:
            title, f, lines = fi
            self.item("%s   %s   %d %%" % (title, bar(Period(f, None), 8), round(f)) if f is not None else title)
            if f is not None and a.fable.reset:
                lines = [reset_text(a.fable.reset, True)] + lines
            for ln in lines:
                self.item("      " + ln)

        if len(self.accounts) > 1:
            self.sep()
            self.item(T("Autres comptes", "Other accounts"))
            for o in self.accounts:
                if o is not a:
                    self.item("%s    %s · %s" % (self.display(o), pct_text(o.p5), pct_text(o.p7)), lambda o=o: self.select(o))

        days, hours = a.history.week_days(), a.history.busy_hours()
        if any(days) or any(hours):
            self.sep()
            if any(days):
                self.item(T("Semaine (7 jours)   ", "Week (7 days)   ") + spark(days))
            if any(hours):
                peak = hours.index(max(hours))
                self.item(T("Heures chargées   ", "Busy hours   ") + spark(hours) + T("   pic %d h", "   peak %dh") % peak)

        if self.code and self.code["messages"]:
            self.sep()
            self.item(T("Claude Code aujourd'hui — ", "Claude Code today — ") + fmt_tokens(self.code["tokens"]) + " tokens")
            for name, n in self.code["projects"]:
                self.item("      %s — %s" % (name, fmt_tokens(n)))

        self.sep()
        st = a.status or (T("Mis à jour à ", "Updated at ") + hhmm(a.updated) if a.updated else "")
        self.item(st)
        if a.needs_login:
            self.item(T("Se connecter à Claude…", "Sign in to Claude…"), lambda: self.open_login(a))
        self.item(T("Statistiques…", "Statistics…"), self.show_stats)
        self.item(T("Copier mon usage (image)", "Copy my usage (image)"), self.copy_usage)
        self.item(T("Nouvelle conversation", "New chat"), lambda: webbrowser.open("https://claude.ai/new"))
        self.item(T("Actualiser", "Refresh"), lambda: (self.refresh_all(), self.refresh_code(), self.check_status()))
        self.item(T("Rechercher les mises à jour…", "Check for updates…") + "   v" + VERSION, lambda: self.check_update(manual=True))
        self.item(T("Ouvrir les réglages d'utilisation", "Open usage settings"), lambda: webbrowser.open("https://claude.ai/settings/usage"))
        self.item(T("Copier le diagnostic", "Copy diagnostics"), self.copy_diag)
        self.sep()

        acc = Gtk.MenuItem(label=T("Comptes", "Accounts"))
        sub = Gtk.Menu()
        for o in self.accounts:
            it = Gtk.CheckMenuItem(label=self.display(o))
            it.set_active(o is a)
            it.connect("activate", lambda _w, o=o: self.select(o))
            sub.append(it)
        self.sep(sub)
        for label, cb in ((T("Ajouter un compte…", "Add an account…"), self.add_account),
                          (T("Se déconnecter de ", "Sign out of ") + self.display(a), lambda: self.logout(a))):
            it = Gtk.MenuItem(label=label)
            it.connect("activate", lambda _w, cb=cb: cb())
            sub.append(it)
        if len(self.accounts) > 1:
            it = Gtk.MenuItem(label=T("Retirer ", "Remove ") + self.display(a))
            it.connect("activate", lambda *_: self.remove_active())
            sub.append(it)
        acc.set_submenu(sub)
        self.menu.append(acc)

        opt = Gtk.MenuItem(label=T("Options", "Options"))
        osub = Gtk.Menu()
        sty = Gtk.MenuItem(label=T("Style de l'icône", "Icon style"))
        ssub = Gtk.Menu()
        cur = self.cfg.get("icon_style", "rings")
        for sid, fr, en in self.STYLES:
            it = Gtk.CheckMenuItem(label=T(fr, en))
            it.set_draw_as_radio(True)
            it.set_active(sid == cur)
            it.connect("activate", lambda w, sid=sid: w.get_active() and sid != self.cfg.get("icon_style", "rings") and self.set_style(sid))
            ssub.append(it)
        sty.set_submenu(ssub)
        osub.append(sty)
        osub.append(self.radio_menu(T("Couleurs", "Colors"), [(x[0], T(x[1], x[2])) for x in THEMES],
                                    self.cfg.get("theme", "claude"), self.set_theme))
        osub.append(self.radio_menu(T("Texte à côté de l'icône", "Text next to the icon"), self.TEXT_FORMATS(),
                                    self.cfg.get("text_format", "pct"), lambda v: (self.cfg.set("text_format", v), self.render())))
        osub.append(self.notifications_menu())
        w = Gtk.CheckMenuItem(label=T("Mini-widget sur le bureau", "Desktop mini widget"))
        w.set_active(bool(self.widget))
        w.connect("toggled", lambda it: self.toggle_widget(it.get_active()))
        osub.append(w)
        welcome = Gtk.MenuItem(label=T("Revoir l'accueil…", "Show welcome again…"))
        welcome.connect("activate", lambda *_: self.show_onboarding())
        osub.append(welcome)
        osub.append(Gtk.SeparatorMenuItem())
        for label, state, cb in ((T("Lancer au démarrage", "Start at login"), os.path.exists(AUTOSTART), self.toggle_autostart),
                                 (T("Mises à jour automatiques", "Automatic updates"), self.cfg.get("auto_update", True),
                                  lambda: self.cfg.set("auto_update", not self.cfg.get("auto_update", True)))):
            it = Gtk.CheckMenuItem(label=label)
            it.set_active(state)
            it.connect("toggled", lambda _w, cb=cb: cb())
            osub.append(it)
        opt.set_submenu(osub)
        self.menu.append(opt)
        self.sep()
        self.item(T("Quitter Claude Usage", "Quit Claude Usage"), Gtk.main_quit)
        self.menu.show_all()

    @staticmethod
    def TEXT_FORMATS():
        return [("pct", "42% · 18%"), ("named", T("5h 42% · 7j 18%", "5h 42% · 7d 18%")),
                ("countdown", T("42% · temps restant", "42% · time left")), ("remaining", T("58% restant", "58% left")),
                ("none", T("Icône seule", "Icon only"))]

    def label_text(self, a):
        if not (a.p5 or a.p7):
            return "Claude ⚠" if a.status and not a.loading else ""
        s5 = "%d%%" % round(a.p5.pct) if a.p5 and a.p5.pct is not None else "–"
        s7 = "%d%%" % round(a.p7.pct) if a.p7 and a.p7.pct is not None else "–"
        fmt = self.cfg.get("text_format", "pct")
        if fmt == "none":
            return ""
        if fmt == "named":
            return "5h %s · %s %s" % (s5, T("7j", "7d"), s7)
        if fmt == "countdown" and a.p5 and a.p5.reset:
            return "%s · %s" % (s5, duration((a.p5.reset - dt.datetime.now()).total_seconds() / 60))
        if fmt == "remaining" and a.p5 and a.p5.pct is not None:
            return T("%d%% restant", "%d%% left") % round(100 - a.p5.pct)
        return "%s · %s" % (s5, s7)

    def radio_menu(self, title, options, current, cb):
        top = Gtk.MenuItem(label=title)
        sub = Gtk.Menu()
        for oid, label in options:
            it = Gtk.CheckMenuItem(label=label)
            it.set_draw_as_radio(True)
            it.set_active(oid == current)
            it.connect("activate", lambda w, oid=oid: w.get_active() and oid != current and cb(oid))
            sub.append(it)
        top.set_submenu(sub)
        return top

    def notifications_menu(self):
        top = Gtk.MenuItem(label=T("Notifications", "Notifications"))
        sub = Gtk.Menu()

        def check(label, state, cb):
            it = Gtk.CheckMenuItem(label=label)
            it.set_active(state)
            it.connect("toggled", lambda w: cb(w.get_active()))
            sub.append(it)
        check(T("Activer les notifications", "Enable notifications"), self.cfg.get("notifications", True),
              lambda v: self.cfg.set("notifications", v))
        sub.append(Gtk.SeparatorMenuItem())
        th = self.cfg.get("thresholds", [80, 95])
        for v in (50, 75, 80, 90, 95):
            check(T("Alerte à %d %%", "Alert at %d%%") % v, v in th,
                  lambda on, v=v: self.cfg.set("thresholds", (sorted(set(self.cfg.get("thresholds", [80, 95])) | {v}) if on
                                               else [x for x in self.cfg.get("thresholds", [80, 95]) if x != v])))
        sub.append(Gtk.SeparatorMenuItem())
        check(T("Quota bientôt perdu", "Quota about to expire"), self.cfg.get("low_alert", True), lambda v: self.cfg.set("low_alert", v))
        check(T("Résumé du lundi", "Monday summary"), self.cfg.get("weekly_summary", True), lambda v: self.cfg.set("weekly_summary", v))
        sub.append(Gtk.SeparatorMenuItem())
        until = self.cfg.get("dnd_until", 0)
        if time.time() < until:
            it = Gtk.MenuItem(label=T("Ne pas déranger jusqu'à %s — réactiver", "Do not disturb until %s — turn off")
                              % hhmm(dt.datetime.fromtimestamp(until)))
            it.connect("activate", lambda *_: (self.cfg.set("dnd_until", 0), self.render()))
            sub.append(it)
        else:
            tomorrow = dt.datetime.combine(dt.date.today() + dt.timedelta(days=1), dt.time(8)).timestamp()
            for label, ts in ((T("Ne pas déranger pendant 1 h", "Do not disturb for 1 hour"), time.time() + 3600),
                              (T("Ne pas déranger jusqu'à demain", "Do not disturb until tomorrow"), tomorrow)):
                it = Gtk.MenuItem(label=label)
                it.connect("activate", lambda _w, ts=ts: (self.cfg.set("dnd_until", ts), self.render()))
                sub.append(it)
        top.set_submenu(sub)
        return top

    def set_theme(self, tid):
        self.cfg.set("theme", tid)
        apply_theme(tid)
        self.render()

    # ---- fenêtres ----

    def show_stats(self):
        if self.stats_win:
            self.stats_win.present()
            return
        self.stats_win = StatsWindow(self)
        self.stats_win.connect("destroy", lambda *_: setattr(self, "stats_win", None))
        self.stats_win.show_all()

    def toggle_widget(self, on):
        self.cfg.set("widget", on)
        if on and not self.widget:
            self.widget = MiniWidget(self)
            self.widget.show_all()
        elif not on and self.widget:
            self.widget.destroy()
            self.widget = None

    def show_onboarding(self):
        if self.onboarding:
            self.onboarding.present()
            return
        self.onboarding = Onboarding(self)
        self.onboarding.connect("destroy", lambda *_: setattr(self, "onboarding", None))
        self.onboarding.show_all()

    def copy_usage(self):
        from gi.repository import Gdk
        surface = share_card(self)
        path = os.path.join(CACHE, "my-claude-usage.png")
        surface.write_to_png(path)
        pix = Gdk.pixbuf_get_from_surface(surface, 0, 0, surface.get_width(), surface.get_height())
        cb = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
        cb.set_image(pix)
        cb.store()
        self.toast(T("Image copiée", "Image copied"), T("Colle-la où tu veux (Ctrl+V).", "Paste it anywhere (Ctrl+V)."))

    def copy_diag(self):
        from gi.repository import Gdk
        cb = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
        cb.set_text("Claude Usage %s\n%s" % (VERSION, self.active.last_diag), -1)
        cb.store()


# ------------------------------------------------------------------ Dessins communs (cairo)

INK, MUTE, LINE, TRACK, BG = (0.94, 0.94, 0.94), (0.63, 0.63, 0.63), (0.24, 0.24, 0.24), (0.25, 0.25, 0.25), (0.125, 0.125, 0.125)


def text(c, s, x, y, size=13, rgb=INK, bold=False, align="left"):
    c.select_font_face("Sans", cairo.FONT_SLANT_NORMAL, cairo.FONT_WEIGHT_BOLD if bold else cairo.FONT_WEIGHT_NORMAL)
    c.set_font_size(size)
    w = c.text_extents(s).x_advance
    c.set_source_rgb(*rgb)
    c.move_to(x - (w if align == "right" else w / 2 if align == "center" else 0), y)
    c.show_text(s)
    return w


def round_rect(c, x, y, w, h, r):
    r = min(r, w / 2, h / 2)
    c.new_path()
    c.arc(x + w - r, y + r, r, -math.pi / 2, 0)
    c.arc(x + w - r, y + h - r, r, 0, math.pi / 2)
    c.arc(x + r, y + h - r, r, math.pi / 2, math.pi)
    c.arc(x + r, y + r, r, math.pi, 1.5 * math.pi)
    c.close_path()


def level_bar(c, x, y, w, h, frac, rgb):
    round_rect(c, x, y, w, h, h / 2)
    c.set_source_rgb(*TRACK)
    c.fill()
    if frac > 0:
        round_rect(c, x, y, max(h, w * min(1, frac)), h, h / 2)
        c.set_source_rgb(*rgb)
        c.fill()


def line_chart(c, x, y, w, h, pts, t0, t1, rgb, title):
    text(c, title, x, y - 8, 12, MUTE)
    c.set_source_rgb(*LINE)
    c.set_line_width(1)
    for q in (0, 0.5, 1):
        c.move_to(x, y + h - h * q)
        c.line_to(x + w, y + h - h * q)
        c.stroke()
        text(c, "%d%%" % (q * 100), x + w + 4, y + h - h * q + 4, 9, MUTE)
    span = (t1 - t0).total_seconds() or 1
    xy = [(x + w * (s - t0).total_seconds() / span, y + h - h * min(100, v) / 100) for s, v in pts]
    if len(xy) >= 2:
        c.move_to(xy[0][0], y + h)
        for px, py in xy:
            c.line_to(px, py)
        c.line_to(xy[-1][0], y + h)
        c.close_path()
        c.set_source_rgba(*rgb, 0.2)
        c.fill()
        c.move_to(*xy[0])
        for px, py in xy[1:]:
            c.line_to(px, py)
        c.set_source_rgb(*rgb)
        c.set_line_width(2)
        c.stroke()
    else:
        text(c, T("Pas encore assez de données", "Not enough data yet"), x + w / 2, y + h / 2, 12, MUTE, align="center")


def bar_chart(c, x, y, w, h, values, rgb, labels, title):
    text(c, title, x, y - 8, 12, MUTE)
    mx = max(values) if values and max(values) > 0 else 0
    n = len(values)
    bw = w / max(1, n)
    for i, v in enumerate(values):
        bh = max(2, h * v / mx) if mx else 2
        round_rect(c, x + i * bw + 1.5, y + h - bh, bw - 3, bh, 2)
        c.set_source_rgb(*(rgb if v > 0 else TRACK))
        c.fill()
    for i, lab in labels:
        text(c, lab, x + i * bw + bw / 2, y + h + 14, 10, MUTE, align="center")
    if not mx:
        text(c, T("Pas encore assez de données", "Not enough data yet"), x + w / 2, y + h / 2, 12, MUTE, align="center")


def share_card(app):
    """Image « mon utilisation » à partager (800 × 420)."""
    a = app.active
    W, H = 800, 420
    s = cairo.ImageSurface(cairo.FORMAT_ARGB32, W, H)
    c = cairo.Context(s)
    g = cairo.LinearGradient(0, 0, W, H)
    g.add_color_stop_rgb(0, 0.12, 0.12, 0.13)
    g.add_color_stop_rgb(1, 0.18, 0.15, 0.14)
    c.set_source(g)
    c.paint()
    c.save()
    c.translate(48, 96)
    c.scale(220 / 32, 220 / 32)
    paint_icon(c, "rings", a.p5 and a.p5.pct, a.p7 and a.p7.pct, "", 0)
    c.restore()
    text(c, T("Mon utilisation de Claude", "My Claude usage"), 310, 92, 30, INK, True)
    text(c, dt.datetime.now().strftime("%d/%m/%Y") + " · " + hhmm(dt.datetime.now()), 310, 122, 15, MUTE)
    y = 180
    for label, p, rgb in ((T("Session (5 h)", "Session (5 h)"), a.p5, ORANGE), (T("Semaine", "Week"), a.p7, BLUE)):
        text(c, label, 310, y, 18, INK)
        text(c, pct_text(p), 750, y, 22, rgb, True, "right")
        level_bar(c, 310, y + 12, 440, 10, (p.pct or 0) / 100 if p else 0, rgb)
        y += 70
    if app.code and app.code.get("tokens"):
        text(c, T("Claude Code aujourd'hui : ", "Claude Code today: ") + fmt_tokens(app.code["tokens"]) + " tokens", 310, y + 4, 16, MUTE)
    text(c, "Claude Usage Bar · github.com/" + REPO, W / 2, H - 22, 13, MUTE, align="center")
    return s


# ------------------------------------------------------------------ Fenêtre de statistiques

class StatsWindow(Gtk.Window):
    def __init__(self, app):
        super().__init__(title=T("Statistiques — Claude Usage", "Statistics — Claude Usage"))
        self.app = app
        self.set_default_size(780, 760)
        self.set_icon_name("claude-usage-bar")
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        self.area = Gtk.DrawingArea()
        self.area.connect("draw", self.on_draw)
        box.pack_start(self.area, True, True, 0)
        bar = Gtk.Box(spacing=8, margin=12)
        for label, cb in ((T("Exporter en CSV…", "Export to CSV…"), self.export),
                          (T("Copier mon usage (image)", "Copy my usage (image)"), app.copy_usage)):
            b = Gtk.Button(label=label)
            b.connect("clicked", lambda *_, cb=cb: cb())
            bar.pack_start(b, False, False, 0)
        close = Gtk.Button(label=T("Fermer", "Close"))
        close.connect("clicked", lambda *_: self.destroy())
        bar.pack_end(close, False, False, 0)
        box.pack_start(bar, False, False, 0)
        self.add(box)

    def queue_draw(self):
        self.area.queue_draw()

    def on_draw(self, _w, c):
        app, a = self.app, self.app.active
        W = self.area.get_allocated_width()
        c.set_source_rgb(*BG)
        c.paint()
        x, w = 28, W - 80
        text(c, T("Statistiques", "Statistics") + ("  ·  " + app.display(a) if len(app.accounts) > 1 else ""), x, 40, 22, INK, True)
        y = 74
        half = (w - 24) / 2
        for i, (label, p, rgb) in enumerate(((T("Session (5 h)", "Session (5 h)"), a.p5, ORANGE), (T("Semaine", "Week"), a.p7, BLUE))):
            bx = x + i * (half + 24)
            text(c, label, bx, y, 14, INK, True)
            text(c, pct_text(p), bx + half, y, 18, rgb, True, "right")
            level_bar(c, bx, y + 10, half, 8, (p.pct or 0) / 100 if p and p.pct is not None else 0, rgb)
            text(c, reset_text(p.reset, i == 1) if p else "", bx, y + 36, 11, MUTE)
        now = dt.datetime.now()
        y = 160
        line_chart(c, x, y, w, 90, [(s[0], s[2]) for s in a.history.since(30) if s[2] is not None],
                   now - dt.timedelta(days=30), now, BLUE, T("Semaine — 30 derniers jours", "Week — last 30 days"))
        y += 135
        line_chart(c, x, y, w, 90, [(s[0], s[1]) for s in a.history.since(7) if s[1] is not None],
                   now - dt.timedelta(days=7), now, ORANGE, T("Session (5 h) — 7 derniers jours", "Session (5 h) — last 7 days"))
        y += 135
        hours = a.history.busy_hours()
        bar_chart(c, x, y, half, 70, hours, ORANGE, [(h, "%dh" % h) for h in (0, 6, 12, 18)],
                  T("Heures les plus chargées", "Busiest hours"))
        days = [dt.date.today() - dt.timedelta(days=i) for i in range(13, -1, -1)]
        per_day = (app.code or {}).get("per_day", {})
        if app.code is None:
            text(c, T("Claude Code — tokens par jour (14 j)", "Claude Code — tokens per day (14 d)"), x + half + 24, y - 8, 12, MUTE)
            text(c, T("Claude Code n'est pas utilisé sur cet ordinateur", "Claude Code isn't used on this computer"),
                 x + half + 24 + half / 2, y + 40, 12, MUTE, align="center")
        else:
            bar_chart(c, x + half + 24, y, half, 70, [per_day.get(d, 0) for d in days], BLUE,
                      [(i, d.strftime("%d/%m")) for i, d in enumerate(days) if i % 4 == 1],
                      T("Claude Code — tokens par jour (14 j)", "Claude Code — tokens per day (14 d)"))
        y += 116
        projects = (app.code or {}).get("projects_7d", [])
        if projects:
            text(c, T("Projets Claude Code les plus actifs (7 jours)", "Most active Claude Code projects (7 days)"), x, y, 12, MUTE)
            mx = projects[0][1]
            for i, (name, n) in enumerate(projects):
                yy = y + 16 + i * 22
                text(c, name, x, yy + 10, 12, INK)
                level_bar(c, x + 200, yy + 3, w - 290, 7, n / mx, BLUE)
                text(c, fmt_tokens(n), x + w, yy + 10, 12, MUTE, align="right")
        return False

    def export(self):
        dlg = Gtk.FileChooserDialog(title=T("Exporter en CSV", "Export to CSV"), parent=self, action=Gtk.FileChooserAction.SAVE)
        dlg.add_buttons(Gtk.STOCK_CANCEL, Gtk.ResponseType.CANCEL, Gtk.STOCK_SAVE, Gtk.ResponseType.OK)
        dlg.set_current_name("claude-usage.csv")
        dlg.set_do_overwrite_confirmation(True)
        if dlg.run() == Gtk.ResponseType.OK:
            write_csv(dlg.get_filename(), self.app)
        dlg.destroy()


def write_csv(path, app):
    a = app.active
    with open(path, "w", encoding="utf-8") as f:
        f.write("time,session_pct,week_pct,session_resets_at,week_resets_at\n")
        for s in a.history.samples:
            f.write("%s,%s,%s,%s,%s\n" % (s[0].isoformat(timespec="seconds"), "" if s[1] is None else "%.1f" % s[1],
                                          "" if s[2] is None else "%.1f" % s[2], s[3].isoformat(timespec="seconds") if s[3] else "",
                                          s[4].isoformat(timespec="seconds") if s[4] else ""))
        per_day = (app.code or {}).get("per_day", {})
        if per_day:
            f.write("\ndate,claude_code_tokens\n")
            for d in sorted(per_day):
                f.write("%s,%d\n" % (d.isoformat(), per_day[d]))


# ------------------------------------------------------------------ Mini-widget flottant

class MiniWidget(Gtk.Window):
    W, H = 286, 64

    def __init__(self, app):
        super().__init__(title="Claude Usage")
        self.app = app
        self.set_decorated(False)
        self.set_keep_above(True)
        self.set_skip_taskbar_hint(True)
        self.set_skip_pager_hint(True)
        self.stick()
        self.set_type_hint(Gdk.WindowTypeHint.UTILITY)
        self.set_default_size(self.W, self.H)
        self.set_app_paintable(True)
        visual = self.get_screen().get_rgba_visual()
        if visual:
            self.set_visual(visual)
        pos = app.cfg.get("widget_pos")
        if pos:
            self.move(*pos)
        else:
            geo = Gdk.Display.get_default().get_primary_monitor().get_workarea() if Gdk.Display.get_default().get_primary_monitor() else None
            if geo:
                self.move(geo.x + geo.width - self.W - 24, geo.y + 24)
        self.connect("draw", self.on_draw)
        self.add_events(Gdk.EventMask.BUTTON_PRESS_MASK)
        self.connect("button-press-event", self.on_press)
        self.connect("configure-event", lambda w, e: app.cfg.set("widget_pos", [e.x, e.y]) or False)

    def on_press(self, _w, e):
        if e.button == 1:
            self.begin_move_drag(e.button, int(e.x_root), int(e.y_root), e.time)
        elif e.button == 3:
            m = Gtk.Menu()
            for label, cb in ((T("Statistiques…", "Statistics…"), self.app.show_stats),
                              (T("Masquer le widget", "Hide widget"), lambda: self.app.toggle_widget(False))):
                it = Gtk.MenuItem(label=label)
                it.connect("activate", lambda *_, cb=cb: cb())
                m.append(it)
            m.show_all()
            m.popup_at_pointer(e)
        return True

    def on_draw(self, _w, c):
        a = self.app.active
        c.set_operator(cairo.OPERATOR_SOURCE)
        c.set_source_rgba(0, 0, 0, 0)
        c.paint()
        c.set_operator(cairo.OPERATOR_OVER)
        round_rect(c, 0, 0, self.W, self.H, 12)
        c.set_source_rgba(0.11, 0.11, 0.12, 0.92)
        c.fill()
        for i, (label, p, rgb, long) in enumerate(((T("5 h", "5 h"), a.p5, ORANGE, False), (T("Sem.", "Wk"), a.p7, BLUE, True))):
            y = 22 + i * 26
            text(c, label, 12, y + 4, 11, MUTE)
            level_bar(c, 50, y - 4, 112, 7, (p.pct or 0) / 100 if p and p.pct is not None else 0, rgb)
            text(c, pct_text(p), 214, y + 4, 13, INK, True, "right")
            if p and p.reset:
                text(c, duration((p.reset - dt.datetime.now()).total_seconds() / 60), self.W - 10, y + 4, 10, MUTE, align="right")
        return False


# ------------------------------------------------------------------ Écran d'accueil

class Onboarding(Gtk.Window):
    def __init__(self, app):
        super().__init__(title=T("Bienvenue dans Claude Usage", "Welcome to Claude Usage"))
        self.app = app
        self.set_default_size(560, 440)
        self.set_position(Gtk.WindowPosition.CENTER)
        self.set_icon_name("claude-usage-bar")
        self.stack = Gtk.Stack(transition_type=Gtk.StackTransitionType.CROSSFADE)
        self.pages = ["welcome", "style", "options"]
        self.stack.add_named(self.page_welcome(), "welcome")
        self.stack.add_named(self.page_style(), "style")
        self.stack.add_named(self.page_options(), "options")
        nav = Gtk.Box(spacing=8, margin=16)
        self.dots = Gtk.Label()
        nav.pack_start(self.dots, False, False, 0)
        self.next = Gtk.Button()
        self.next.get_style_context().add_class("suggested-action")
        self.next.connect("clicked", self.on_next)
        self.back = Gtk.Button(label=T("Retour", "Back"))
        self.back.connect("clicked", lambda *_: self.go(-1))
        nav.pack_end(self.next, False, False, 0)
        nav.pack_end(self.back, False, False, 0)
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        box.pack_start(self.stack, True, True, 0)
        box.pack_start(nav, False, False, 0)
        self.add(box)
        self.connect("destroy", lambda *_: app.cfg.set("onboarded", True))
        self.update_nav()

    def heading(self, title, body):
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=10, margin=28)
        h = Gtk.Label(xalign=0)
        h.set_markup("<span size='x-large' weight='bold'>%s</span>" % GLib.markup_escape_text(title))
        b = Gtk.Label(label=body, xalign=0, wrap=True, width_chars=62, max_width_chars=62)
        box.pack_start(h, False, False, 0)
        box.pack_start(b, False, False, 0)
        return box

    def page_welcome(self):
        box = self.heading(T("Bienvenue dans Claude Usage", "Welcome to Claude Usage"),
                           T("Ton utilisation de Claude d'un coup d'œil : la session de 5 heures et la limite de la semaine, "
                             "avec des prévisions, des statistiques et des alertes utiles.",
                             "Your Claude usage at a glance: the 5-hour session and the weekly limit, "
                             "with forecasts, statistics and helpful alerts."))
        path = os.path.join(CACHE, "onboarding-rings.png")
        draw_icon(path, "rings", 42, 18, "", 0, size=160, tile=True)
        box.pack_start(Gtk.Image.new_from_file(path), True, True, 0)
        legend = Gtk.Label(xalign=0.5)
        legend.set_markup(T("<span foreground='#%s'>●</span> Session de 5 h     <span foreground='#%s'>●</span> Semaine",
                            "<span foreground='#%s'>●</span> 5-hour session     <span foreground='#%s'>●</span> Week")
                          % ("%02X%02X%02X" % tuple(int(v * 255) for v in ORANGE), "%02X%02X%02X" % tuple(int(v * 255) for v in BLUE)))
        box.pack_start(legend, False, False, 0)
        return box

    def page_style(self):
        box = self.heading(T("Choisis ton style", "Pick your style"),
                           T("Tu pourras le changer à tout moment dans Options → Style de l'icône.",
                             "You can change it anytime in Options → Icon style."))
        grid = Gtk.FlowBox(selection_mode=Gtk.SelectionMode.NONE, max_children_per_line=5, column_spacing=8, row_spacing=8)
        group = None
        cur = self.app.cfg.get("icon_style", "rings")
        for sid, fr, en in App.STYLES:
            path = os.path.join(CACHE, "onboarding-%s-%s.png" % (THEME, sid))
            draw_icon(path, sid, 42, 18, "", 0, size=72, tile=True)
            v = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=6)
            v.pack_start(Gtk.Image.new_from_file(path), False, False, 0)
            rb = Gtk.RadioButton.new_with_label_from_widget(group, T(fr, en))
            group = group or rb
            rb.set_active(sid == cur)
            rb.connect("toggled", lambda w, sid=sid: w.get_active() and self.app.set_style(sid))
            v.pack_start(rb, False, False, 0)
            grid.add(v)
        box.pack_start(grid, False, False, 12)
        return box

    def page_options(self):
        box = self.heading(T("Dernières options", "Final options"),
                           T("Tout se règle aussi plus tard dans le menu Options.", "Everything can also be changed later in the Options menu."))
        for label, state, cb in (
                (T("Notifications (80 % et 95 %, fin de session)", "Notifications (80% and 95%, session reset)"),
                 self.app.cfg.get("notifications", True), lambda v: self.app.cfg.set("notifications", v)),
                (T("Alerte « quota bientôt perdu »", "“Quota about to expire” alert"),
                 self.app.cfg.get("low_alert", True), lambda v: self.app.cfg.set("low_alert", v)),
                (T("Mini-widget sur le bureau", "Desktop mini widget"), bool(self.app.widget), self.app.toggle_widget),
                (T("Lancer au démarrage", "Start at login"), os.path.exists(AUTOSTART),
                 lambda v: v != os.path.exists(AUTOSTART) and self.app.toggle_autostart())):
            cb_w = Gtk.CheckButton(label=label)
            cb_w.set_active(state)
            cb_w.connect("toggled", lambda w, cb=cb: cb(w.get_active()))
            box.pack_start(cb_w, False, False, 0)
        return box

    def go(self, d):
        i = self.pages.index(self.stack.get_visible_child_name()) + d
        self.stack.set_visible_child_name(self.pages[max(0, min(len(self.pages) - 1, i))])
        self.update_nav()

    def on_next(self, *_):
        if self.stack.get_visible_child_name() == self.pages[-1]:
            self.destroy()
        else:
            self.go(1)

    def update_nav(self):
        i = self.pages.index(self.stack.get_visible_child_name() or "welcome")
        self.dots.set_text("  ".join("●" if j == i else "○" for j in range(len(self.pages))))
        self.back.set_sensitive(i > 0)
        self.next.set_label(T("C'est parti", "Let's go") if i == len(self.pages) - 1 else T("Suivant", "Next"))


def main():
    App()
    Gtk.main()


if __name__ == "__main__":
    main()
