// Claude Usage — icône de barre de menus (macOS) : utilisation Claude sur 5 h et sur la semaine,
// prévisions, historique, statistiques Claude Code, plusieurs comptes. Pas de fenêtre, pas d'icône dans le Dock.
import AppKit
import WebKit
import UserNotifications
import Carbon
import CryptoKit

// MARK: - Textes FR / EN

// Langue : français, anglais, ou traduction de l'anglais lue dans Resources/i18n/<langue>.json (espagnol, allemand, portugais).
let appLang: String = {
    let l = String((Locale.preferredLanguages.first ?? "en").prefix(2))
    return ["fr", "en", "es", "de", "pt"].contains(l) ? l : "en"
}()
let isFrench = appLang == "fr"
let translations: [String: String] = {
    guard ["es", "de", "pt"].contains(appLang), let dir = Bundle.main.resourcePath,
          let d = FileManager.default.contents(atPath: dir + "/i18n/\(appLang).json"),
          let j = try? JSONSerialization.jsonObject(with: d) as? [String: String] else { return [:] }
    return j
}()
func T(_ fr: String, _ en: String) -> String { isFrench ? fr : (translations[en] ?? en) }
let appLocale = Locale(identifier: ["fr": "fr_FR", "es": "es_ES", "de": "de_DE", "pt": "pt_PT"][appLang] ?? "en_US")

func duration(_ minutes: Double) -> String {
    let m = max(0, Int(minutes)), h = m / 60
    if h >= 48 { return "\(h / 24) " + T("jours", "days") }
    return h > 0 ? String(format: "%d h %02d", h, m % 60) : "\(m) min"
}

func hm(_ d: Date) -> String {
    let f = DateFormatter()
    f.locale = appLocale
    f.dateFormat = appLang == "en" ? "h:mm a" : "HH:mm"
    return f.string(from: d)
}
let appVersion = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.0.0"
let repo = "ybabais/claude-usage-bar"

// Lit l'utilisation via la session claude.ai (cookies du navigateur intégré, comme sur claude.ai/settings/usage).
let usageJS = #"""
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
let who = null;
try { const a = await fetch('/api/account', { credentials: 'include' }); if (a.ok) { const j = await a.json(); who = j.email_address || j.full_name || j.display_name || null; } } catch (e) {}
const o = await fetch('/api/organizations', { credentials: 'include' });
if (!o.ok) return JSON.stringify({ status: o.status });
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
  if (r.ok && body && (body.five_hour || body.seven_day)) return JSON.stringify({ status: 200, body: body, who: who, diag: diag });
  if (!first) first = { status: r.status, body: body };
}
return JSON.stringify({ status: first ? first.status : 404, body: first ? first.body : null, who: who, diag: diag });
"""#
let safariUA = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15"

// MARK: - Données

struct Period {
    let pct: Double?
    let reset: Date?
}

func parseDate(_ s: Any?) -> Date? {
    guard var str = s as? String else { return nil }
    if let r = str.range(of: #"\.\d+"#, options: .regularExpression) { str.removeSubrange(r) }
    let f = ISO8601DateFormatter()
    f.formatOptions = [.withInternetDateTime]
    return f.date(from: str)
}

func period(_ any: Any?) -> Period? {
    guard let d = any as? [String: Any], let u = d["utilization"] as? NSNumber else { return nil }
    return Period(pct: u.doubleValue, reset: parseDate(d["resets_at"]))
}

func claudeDir() -> String {
    if let c = ProcessInfo.processInfo.environment["CLAUDE_CONFIG_DIR"], !c.isEmpty { return c }
    return NSHomeDirectory() + "/.claude"
}

func readToken() -> String? {
    var raw = ""
    let p = Process()
    p.executableURL = URL(fileURLWithPath: "/usr/bin/security")
    p.arguments = ["find-generic-password", "-s", "Claude Code-credentials", "-w"]
    let out = Pipe()
    p.standardOutput = out
    p.standardError = Pipe()
    do {
        try p.run()
        let data = out.fileHandleForReading.readDataToEndOfFile()
        p.waitUntilExit()
        if p.terminationStatus == 0 { raw = String(data: data, encoding: .utf8) ?? "" }
    } catch {}
    if raw.isEmpty { raw = (try? String(contentsOfFile: claudeDir() + "/.credentials.json", encoding: .utf8)) ?? "" }
    guard let d = raw.trimmingCharacters(in: .whitespacesAndNewlines).data(using: .utf8),
          let j = try? JSONSerialization.jsonObject(with: d) as? [String: Any],
          let o = j["claudeAiOauth"] as? [String: Any],
          let t = o["accessToken"] as? String, !t.isEmpty else { return nil }
    return t
}

var sessionColor = NSColor(srgbRed: 0.851, green: 0.467, blue: 0.341, alpha: 1)   // #D97757
var weekColor = NSColor(srgbRed: 0.357, green: 0.553, blue: 0.937, alpha: 1)      // #5B8DEF
var currentTheme = "claude"

// Thèmes de couleurs : id, nom FR, nom EN, couleur session, couleur semaine
let themes: [(String, String, String, String, String)] = [
    ("claude", "Claude", "Claude", "D97757", "5B8DEF"),
    ("ocean", "Océan", "Ocean", "1D9E75", "378ADD"),
    ("forest", "Forêt", "Forest", "639922", "BA7517"),
    ("violet", "Violet", "Violet", "7F77DD", "D4537E"),
    ("mono", "Monochrome", "Monochrome", "B0B0B0", "707070"),
]

func hexColor(_ h: String) -> NSColor {
    let v = Int(h, radix: 16) ?? 0
    return NSColor(srgbRed: CGFloat((v >> 16) & 255) / 255, green: CGFloat((v >> 8) & 255) / 255, blue: CGFloat(v & 255) / 255, alpha: 1)
}

func applyTheme(_ id: String) {
    let th = themes.first { $0.0 == id } ?? themes[0]
    currentTheme = th.0
    sessionColor = hexColor(th.3)
    weekColor = hexColor(th.4)
}
let modelColor = NSColor(srgbRed: 0.612, green: 0.471, blue: 0.902, alpha: 1)
let fableColor = NSColor(srgbRed: 0.149, green: 0.651, blue: 0.604, alpha: 1)

func planName(_ plan: String) -> String {
    ["free": T("Gratuit", "Free"), "pro": "Pro", "max5": "Max 5x", "max20": "Max 20x", "ultra": "Ultra",
     "team": "Team", "enterprise": "Enterprise"][plan] ?? ""
}

/// Consommation Fable selon l'abonnement : titre, % de la limite Fable (ou nil) et lignes d'explication ; nil s'il n'y a rien à montrer.
/// Règles Anthropic : Max et Ultra incluent Fable jusqu'à 50 % de la limite hebdomadaire ; Pro et les sièges Team Standard
/// le paient avec les crédits d'usage ; l'offre gratuite n'y a pas accès.
func fableInfo(_ a: Account) -> (title: String, pct: Double?, lines: [String])? {
    let plan = a.plan, f = a.fable?.pct
    let title = "Fable" + (f != nil ? " · " + T("semaine", "week") : "") + (plan.isEmpty ? "" : "   (\(planName(plan)))")
    let weekLeft = a.p7?.pct.map { max(0, 100 - $0) }
    if ["max5", "max20", "ultra"].contains(plan) || f != nil {
        var room = f.map { 50 * max(0, 1 - $0 / 100) } ?? 50
        if let w = weekLeft { room = min(room, w) }
        let fmt = f != nil ? T("Encore ≈ %d %% de ta limite de la semaine pour Fable", "≈ %d%% of your weekly limit still available for Fable")
                           : T("Encore au plus %d %% de ta limite de la semaine pour Fable", "At most %d%% of your weekly limit still available for Fable")
        return (title, f, [T("Inclus jusqu'à 50 % de ta limite de la semaine", "Included up to 50% of your weekly limit"), String(format: fmt, Int(room.rounded()))])
    }
    switch plan {
    case "pro": return (title, nil, [T("Non inclus dans Pro : Fable est payé avec les crédits d'usage", "Not included in Pro: Fable is paid with usage credits")])
    case "team", "enterprise":
        return (title, nil, [T("Siège Premium : inclus jusqu'à 50 % de ta limite de la semaine", "Premium seat: included up to 50% of your weekly limit"),
                             T("Siège Standard : payé avec les crédits d'usage", "Standard seat: paid with usage credits")])
    case "free": return (title, nil, [T("Fable n'est pas disponible avec l'offre gratuite", "Fable isn't available on the free plan")])
    default: return nil
    }
}

func valueColor(_ p: Double) -> NSColor { p >= 90 ? .systemRed : p >= 70 ? .systemOrange : .labelColor }

func pctText(_ p: Period?) -> String { p?.pct.map { "\(Int($0.rounded())) %" } ?? "–" }

func resetText(_ d: Date?, long: Bool) -> String {
    guard let d = d else { return " " }
    let s = d.timeIntervalSinceNow
    if s <= 0 { return T("Réinitialisé", "Reset") }
    let h = Int(s) / 3600, m = (Int(s) % 3600) / 60
    if !long || h < 24 { return T("Réinitialisation dans ", "Resets in ") + (h > 0 ? "\(h) h " : "") + "\(m) min" }
    let f = DateFormatter()
    f.locale = appLocale
    f.dateFormat = isFrench ? "EEEE HH:mm" : "EEEE h:mm a"
    return T("Réinitialisation ", "Resets ") + f.string(from: d)
}

// MARK: - Historique et prévisions

struct Sample { let time: Date; let p5, p7: Double?; let r5, r7: Date? }

final class History {
    let path: String
    var samples: [Sample] = []

    init(accountId: String) {
        let dir = NSHomeDirectory() + "/Library/Application Support/ClaudeUsage"
        path = dir + "/history-\(accountId).csv"
        if let text = try? String(contentsOfFile: path, encoding: .utf8) {
            for line in text.split(separator: "\n") {
                let f = line.split(separator: ";", omittingEmptySubsequences: false).map(String.init)
                guard f.count >= 5, let t = Double(f[0]), t > 0 else { continue }
                func d(_ s: String) -> Date? { if let v = Double(s), v > 0 { return Date(timeIntervalSince1970: v) }; return nil }
                samples.append(Sample(time: Date(timeIntervalSince1970: t), p5: Double(f[1]), p7: Double(f[2]), r5: d(f[3]), r7: d(f[4])))
            }
        }
    }

    func add(_ p5: Period?, _ p7: Period?) {
        samples.append(Sample(time: Date(), p5: p5?.pct, p7: p7?.pct, r5: p5?.reset, r7: p7?.reset))
        let cutoff = Date().addingTimeInterval(-35 * 86400)
        samples.removeAll { $0.time < cutoff }
        func u(_ d: Date?) -> String { d.map { String(Int($0.timeIntervalSince1970)) } ?? "0" }
        func n(_ v: Double?) -> String { v.map { String(format: "%.2f", $0) } ?? "" }
        let text = samples.map { "\(Int($0.time.timeIntervalSince1970));\(n($0.p5));\(n($0.p7));\(u($0.r5));\(u($0.r7))" }.joined(separator: "\n")
        try? FileManager.default.createDirectory(atPath: (path as NSString).deletingLastPathComponent, withIntermediateDirectories: true)
        try? text.write(toFile: path, atomically: true, encoding: .utf8)
    }

    func delete() { try? FileManager.default.removeItem(atPath: path) }

    private func same(_ a: Date?, _ b: Date?) -> Bool {
        guard let a = a, let b = b else { return false }
        return abs(a.timeIntervalSince(b)) < 180
    }

    /// Vitesse de consommation récente dans la fenêtre en cours, projetée jusqu'à 100 %.
    func forecast(week: Bool, _ now: Period?) -> (text: String, warn: Bool)? {
        guard let now = now, let p = now.pct, let reset = now.reset else { return nil }
        if p >= 100 { return (T("Limite atteinte", "Limit reached"), true) }
        let lookback: TimeInterval = week ? 86400 : 5400
        let pts = samples.filter { s in
            (week ? same(s.r7, reset) : same(s.r5, reset)) && s.time > Date().addingTimeInterval(-lookback) && (week ? s.p7 : s.p5) != nil
        }
        guard pts.count >= 2, let first = pts.first, let p0 = week ? first.p7 : first.p5 else { return nil }
        let hours = Date().timeIntervalSince(first.time) / 3600
        if hours < 0.15 { return nil }
        let rate = (p - p0) / hours
        if rate <= 0.05 { return (T("Rythme calme : pas de risque d'atteindre la limite", "Quiet pace: no risk of hitting the limit"), false) }
        let eta = Date().addingTimeInterval((100 - p) / rate * 3600)
        if eta >= reset { return (T("À ce rythme, tu n'atteindras pas la limite", "At this pace you won't hit the limit"), false) }
        let f = DateFormatter()
        f.locale = appLocale
        f.dateFormat = (Calendar.current.isDateInToday(eta) ? "" : "EEE ") + (isFrench ? "HH:mm" : "h:mm a")
        return (T("À ce rythme, limite atteinte vers ", "At this pace, limit reached around ") + f.string(from: eta), true)
    }

    /// Points de % de la session consommés, par heure de la journée, sur 7 jours.
    func busyHours() -> [Double] {
        var h = [Double](repeating: 0, count: 24)
        let cutoff = Date().addingTimeInterval(-7 * 86400)
        guard samples.count > 1 else { return h }
        for i in 1..<samples.count {
            let a = samples[i - 1], b = samples[i]
            guard b.time >= cutoff, let pa = a.p5, let pb = b.p5, same(a.r5, b.r5), pb > pa else { continue }
            h[Calendar.current.component(.hour, from: b.time)] += pb - pa
        }
        return h
    }

    func since(days: Double) -> [Sample] {
        let cutoff = Date().addingTimeInterval(-days * 86400)
        return samples.filter { $0.time >= cutoff }
    }

    /// Les 7 jours avant aujourd'hui : utilisation hebdo maximale et jour le plus chargé.
    func lastWeek() -> (peak7: Double?, busiest: Date?)? {
        let end = Calendar.current.startOfDay(for: Date()), start = end.addingTimeInterval(-7 * 86400)
        let pts = samples.filter { $0.time >= start && $0.time < end }
        guard pts.count >= 2 else { return nil }
        var perDay: [Date: Double] = [:]
        for i in 1..<pts.count {
            let a = pts[i - 1], b = pts[i]
            guard let pa = a.p5, let pb = b.p5, same(a.r5, b.r5), pb > pa else { continue }
            perDay[Calendar.current.startOfDay(for: b.time), default: 0] += pb - pa
        }
        return (pts.compactMap { $0.p7 }.max(), perDay.max { $0.value < $1.value }?.key)
    }

    func weekCurve() -> [(Date, Double)] {
        let cutoff = Date().addingTimeInterval(-7 * 86400)
        return samples.compactMap { s in (s.time >= cutoff && s.p7 != nil) ? (s.time, s.p7!) : nil }
    }
}

// MARK: - Statistiques Claude Code (journaux locaux)

struct CodeStats {
    var tokens = 0
    var messages = 0
    var projects: [(String, Int)] = []

    static func fmt(_ n: Int) -> String {
        let f = NumberFormatter()
        f.locale = appLocale
        f.maximumFractionDigits = 1
        if n >= 1_000_000 { return (f.string(from: NSNumber(value: Double(n) / 1_000_000)) ?? "") + " M" }
        if n >= 1000 { f.maximumFractionDigits = 0; return (f.string(from: NSNumber(value: Double(n) / 1000)) ?? "") + " k" }
        return "\(n)"
    }

    var perDay: [Date: Int] = [:]
    var projects7d: [(String, Int)] = []
    var tokens7d = 0

    static func today() -> CodeStats? { collect(days: 1) }

    /// Tokens Claude Code des `days` derniers jours, par jour et par projet.
    static func collect(days: Int) -> CodeStats? {
        let dir = claudeDir() + "/projects"
        let fm = FileManager.default
        guard fm.fileExists(atPath: dir), let en = fm.enumerator(atPath: dir) else { return nil }
        var stats = CodeStats()
        var seen = Set<String>()
        var perToday: [String: Int] = [:], perWeek: [String: Int] = [:]
        let cal = Calendar.current
        let today = cal.startOfDay(for: Date())
        let start = today.addingTimeInterval(-Double(days - 1) * 86400)
        let weekStart = today.addingTimeInterval(-6 * 86400)
        let iso = ISO8601DateFormatter()
        iso.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        let iso2 = ISO8601DateFormatter()
        func rx(_ p: String) -> NSRegularExpression { try! NSRegularExpression(pattern: p) }
        let rTs = rx(#""timestamp"\s*:\s*"([^"]+)""#), rCwd = rx(#""cwd"\s*:\s*"((?:[^"\\]|\\.)*)""#)
        let rId = rx(#""message"\s*:\s*\{[^{}]*?"id"\s*:\s*"([^"]+)""#), rReq = rx(#""requestId"\s*:\s*"([^"]+)""#)
        let fields = ["input_tokens", "output_tokens", "cache_creation_input_tokens", "cache_read_input_tokens"].map { rx("\"\($0)\"\\s*:\\s*(\\d+)") }
        func first(_ r: NSRegularExpression, _ s: String) -> String? {
            guard let m = r.firstMatch(in: s, range: NSRange(s.startIndex..., in: s)), let g = Range(m.range(at: 1), in: s) else { return nil }
            return String(s[g])
        }
        while let rel = en.nextObject() as? String {
            guard rel.hasSuffix(".jsonl") else { continue }
            let path = dir + "/" + rel
            guard let attrs = try? fm.attributesOfItem(atPath: path), let mod = attrs[.modificationDate] as? Date, mod >= start,
                  let text = try? String(contentsOfFile: path, encoding: .utf8) else { continue }
            let fallback = ((rel as NSString).deletingLastPathComponent as NSString).lastPathComponent
            for line in text.split(separator: "\n") {
                let s = String(line)
                guard s.contains("\"usage\""), let ts = first(rTs, s), let date = iso.date(from: ts) ?? iso2.date(from: ts), date >= start else { continue }
                if let id = first(rId, s) {
                    if !seen.insert(id + "|" + (first(rReq, s) ?? "")).inserted { continue }
                }
                let total = fields.reduce(0) { $0 + (Int(first($1, s) ?? "") ?? 0) }
                if total == 0 { continue }
                var project = fallback
                if let cwd = first(rCwd, s) { project = (cwd.replacingOccurrences(of: "\\\\", with: "\\") as NSString).lastPathComponent }
                let day = cal.startOfDay(for: date)
                stats.perDay[day, default: 0] += total
                if day >= weekStart { stats.tokens7d += total; perWeek[project, default: 0] += total }
                if day == today {
                    stats.tokens += total
                    stats.messages += 1
                    perToday[project, default: 0] += total
                }
            }
        }
        stats.projects = Array(perToday.sorted { $0.value > $1.value }.prefix(3)).map { ($0.key, $0.value) }
        stats.projects7d = Array(perWeek.sorted { $0.value > $1.value }.prefix(5)).map { ($0.key, $0.value) }
        return stats
    }
}

// MARK: - Un compte claude.ai

final class Account {
    let id: String
    var name: String?
    let web: WKWebView
    var ready = false, pending = false, loading = false, needsLogin = false, autoLoginShown = false
    var loadingSince = Date.distantPast
    var p5: Period?, p7: Period?
    var extras: [(String, Double)] = []
    var plan = ""
    var fable: Period?
    var updated: Date?
    var status: String? = T("Chargement…", "Loading…")
    var lastDiag = T("(aucune réponse reçue pour l'instant)", "(no response received yet)")
    let history: History
    var notified: [String: Int] = [:]
    var lastReset5: Date?
    var lastP5: Double = 0

    init(id: String, name: String?, store: WKWebsiteDataStore) {
        self.id = id
        self.name = name
        let cfg = WKWebViewConfiguration()
        cfg.websiteDataStore = store
        web = WKWebView(frame: NSRect(x: 0, y: 0, width: 800, height: 600), configuration: cfg)
        web.customUserAgent = safariUA
        history = History(accountId: id)
    }
}

func dataStore(for id: String) -> WKWebsiteDataStore? {
    if id == "default" { return .default() }
    if #available(macOS 14.0, *) {
        var bytes = [UInt8](repeating: 0, count: 16)
        let src = Array(id.utf8)
        for i in 0..<16 { bytes[i] = i < src.count ? src[i] : 0 }
        let uuid = NSUUID(uuidBytes: bytes) as UUID
        return WKWebsiteDataStore(forIdentifier: uuid)
    }
    return nil
}

// MARK: - Vues du menu

final class BarView: NSView {
    private let title = NSTextField(labelWithString: "")
    private let value = NSTextField(labelWithString: "–")
    private let sub = NSTextField(labelWithString: " ")
    private let fore = NSTextField(labelWithString: "")
    private var fraction: CGFloat = 0
    private let tint: NSColor
    private let dot: Bool
    override var isFlipped: Bool { true }

    init(_ t: String, color: NSColor, small: Bool = false) {
        tint = color
        dot = !small
        super.init(frame: NSRect(x: 0, y: 0, width: 300, height: small ? 34 : 58))
        title.stringValue = t
        title.font = small ? .systemFont(ofSize: 12) : .systemFont(ofSize: 13, weight: .semibold)
        value.font = .monospacedDigitSystemFont(ofSize: small ? 12 : 13, weight: small ? .regular : .semibold)
        value.alignment = .right
        sub.font = .systemFont(ofSize: 11)
        sub.textColor = .secondaryLabelColor
        fore.font = .systemFont(ofSize: 11)
        let x: CGFloat = small ? 14 : 28
        title.frame = NSRect(x: x, y: 5, width: 200 - x, height: 17)
        value.frame = NSRect(x: 200, y: 5, width: 86, height: 17)
        sub.frame = NSRect(x: 14, y: 36, width: 272, height: 15)
        fore.frame = NSRect(x: 14, y: 52, width: 272, height: 15)
        for v in [title, value] { addSubview(v) }
        if !small { addSubview(sub); addSubview(fore) }
    }
    required init?(coder: NSCoder) { fatalError() }

    var small: Bool { !dot }

    func update(_ p: Period?, long: Bool, forecast: (text: String, warn: Bool)?) {
        if let p = p, let v = p.pct {
            value.stringValue = "\(Int(v.rounded())) %"
            value.textColor = valueColor(v)
            fraction = CGFloat(max(0, min(100, v)) / 100)
            sub.stringValue = resetText(p.reset, long: long)
        } else {
            value.stringValue = "–"
            fraction = 0
            sub.stringValue = T("Pas de donnée", "No data")
        }
        fore.stringValue = forecast?.text ?? ""
        fore.textColor = (forecast?.warn ?? false) ? .systemOrange : .secondaryLabelColor
        if !small { setFrameSize(NSSize(width: 300, height: forecast == nil ? 58 : 72)) }
        needsDisplay = true
    }

    func setTitle(_ t: String) { title.stringValue = t }

    override func draw(_ dirtyRect: NSRect) {
        if dot {
            tint.setFill()
            NSBezierPath(ovalIn: NSRect(x: 14, y: 9, width: 9, height: 9)).fill()
        }
        let track = NSRect(x: 14, y: small ? 25 : 26, width: bounds.width - 28, height: small ? 4 : 6)
        NSColor.tertiaryLabelColor.withAlphaComponent(0.3).setFill()
        NSBezierPath(roundedRect: track, xRadius: track.height / 2, yRadius: track.height / 2).fill()
        if fraction > 0 {
            var f = track
            f.size.width = max(track.height, track.width * fraction)
            tint.setFill()
            NSBezierPath(roundedRect: f, xRadius: track.height / 2, yRadius: track.height / 2).fill()
        }
    }
}

final class HistoryView: NSView {
    var curve: [(Date, Double)] = []
    var hours: [Double] = Array(repeating: 0, count: 24)
    override var isFlipped: Bool { true }

    init() { super.init(frame: NSRect(x: 0, y: 0, width: 300, height: 130)) }
    required init?(coder: NSCoder) { fatalError() }

    var hasData: Bool { curve.count >= 2 || hours.contains { $0 > 0 } }

    override func draw(_ dirtyRect: NSRect) {
        let attrs: [NSAttributedString.Key: Any] = [.font: NSFont.systemFont(ofSize: 11), .foregroundColor: NSColor.secondaryLabelColor]
        var y: CGFloat = 4
        let w = bounds.width - 28
        if curve.count >= 2 {
            (T("Semaine — 7 derniers jours", "Week — last 7 days") as NSString).draw(at: NSPoint(x: 14, y: y), withAttributes: attrs)
            y += 18
            let r = NSRect(x: 14, y: y, width: w, height: 34)
            let start = Date().addingTimeInterval(-7 * 86400)
            let pts = curve.map { NSPoint(x: r.minX + CGFloat($0.0.timeIntervalSince(start) / (7 * 86400)) * r.width,
                                          y: r.maxY - CGFloat(min(100, $0.1) / 100) * r.height) }
            let area = NSBezierPath()
            area.move(to: NSPoint(x: pts[0].x, y: r.maxY))
            pts.forEach { area.line(to: $0) }
            area.line(to: NSPoint(x: pts[pts.count - 1].x, y: r.maxY))
            area.close()
            weekColor.withAlphaComponent(0.2).setFill()
            area.fill()
            let line = NSBezierPath()
            line.move(to: pts[0])
            pts.dropFirst().forEach { line.line(to: $0) }
            line.lineWidth = 1.5
            weekColor.setStroke()
            line.stroke()
            y += 42
        }
        if let mx = hours.max(), mx > 0 {
            let peak = hours.firstIndex(of: mx) ?? 0
            (T("Heures les plus chargées (pic vers \(peak) h)", "Busiest hours (peak around \(peak)h)") as NSString).draw(at: NSPoint(x: 14, y: y), withAttributes: attrs)
            y += 18
            let r = NSRect(x: 14, y: y, width: w, height: 28)
            let bw = r.width / 24
            for i in 0..<24 {
                let h = max(1.5, CGFloat(hours[i] / mx) * r.height)
                (hours[i] > 0 ? sessionColor : NSColor.tertiaryLabelColor.withAlphaComponent(0.3)).setFill()
                NSRect(x: r.minX + CGFloat(i) * bw + 1, y: r.maxY - h, width: bw - 2, height: h).fill()
            }
            for hr in [0, 6, 12, 18] {
                ("\(hr)h" as NSString).draw(at: NSPoint(x: r.minX + CGFloat(hr) * bw, y: r.maxY + 1), withAttributes: attrs)
            }
        }
    }

    func fit() {
        var h: CGFloat = 6
        if curve.count >= 2 { h += 60 }
        if hours.contains(where: { $0 > 0 }) { h += 64 }
        setFrameSize(NSSize(width: 300, height: h))
        needsDisplay = true
    }
}

// MARK: - Raccourci clavier global (⌃⌥⌘C)

var hotKeyRef: EventHotKeyRef?
var hotKeyRef2: EventHotKeyRef?
var hotKeyHandlerInstalled = false

func setHotKey(_ on: Bool) {
    if !hotKeyHandlerInstalled {
        var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
        InstallEventHandler(GetApplicationEventTarget(), { _, event, _ in
            var hk = EventHotKeyID()
            GetEventParameter(event, EventParamName(kEventParamDirectObject), EventParamType(typeEventHotKeyID), nil,
                              MemoryLayout<EventHotKeyID>.size, nil, &hk)
            let which = hk.id
            DispatchQueue.main.async {
                if which == 2 { (NSApp.delegate as? App)?.openMenu() } else { (NSApp.delegate as? App)?.newChat() }
            }
            return noErr
        }, 1, &spec, nil, nil)
        hotKeyHandlerInstalled = true
    }
    if let r = hotKeyRef { UnregisterEventHotKey(r); hotKeyRef = nil }
    if let r = hotKeyRef2 { UnregisterEventHotKey(r); hotKeyRef2 = nil }
    if on {
        // ⌃⌥⌘C : nouvelle conversation ; ⌃⌥⌘U : ouvrir le menu
        RegisterEventHotKey(UInt32(kVK_ANSI_C), UInt32(cmdKey | optionKey | controlKey), EventHotKeyID(signature: OSType(0x43555342), id: 1),
                            GetApplicationEventTarget(), 0, &hotKeyRef)
        RegisterEventHotKey(UInt32(kVK_ANSI_U), UInt32(cmdKey | optionKey | controlKey), EventHotKeyID(signature: OSType(0x43555342), id: 2),
                            GetApplicationEventTarget(), 0, &hotKeyRef2)
    }
}

// MARK: - Dessins communs (statistiques, widget, accueil, image à partager)

let gInk = NSColor(white: 0.94, alpha: 1), gMute = NSColor(white: 0.63, alpha: 1)
let gLine = NSColor(white: 0.25, alpha: 1), gTrack = NSColor(white: 0.27, alpha: 1)
let gBg = NSColor(srgbRed: 0.125, green: 0.125, blue: 0.13, alpha: 1)

/// Texte dans une vue retournée (y = haut du texte). align : 0 gauche, 1 droite, 2 centré.
func gText(_ s: String, _ x: CGFloat, _ y: CGFloat, _ size: CGFloat, _ c: NSColor, bold: Bool = false, align: Int = 0) {
    let attrs: [NSAttributedString.Key: Any] = [.font: NSFont.systemFont(ofSize: size, weight: bold ? .semibold : .regular), .foregroundColor: c]
    let w = (s as NSString).size(withAttributes: attrs).width
    (s as NSString).draw(at: NSPoint(x: align == 1 ? x - w : align == 2 ? x - w / 2 : x, y: y), withAttributes: attrs)
}

func gRound(_ r: NSRect, _ rad: CGFloat, _ c: NSColor) {
    c.setFill()
    NSBezierPath(roundedRect: r, xRadius: min(rad, r.height / 2), yRadius: min(rad, r.height / 2)).fill()
}

func gLevel(_ x: CGFloat, _ y: CGFloat, _ w: CGFloat, _ h: CGFloat, _ frac: Double, _ c: NSColor) {
    gRound(NSRect(x: x, y: y, width: w, height: h), h / 2, gTrack)
    if frac > 0 { gRound(NSRect(x: x, y: y, width: max(h, w * CGFloat(min(1, frac))), height: h), h / 2, c) }
}

func gLineChart(_ r: NSRect, _ pts: [(Date, Double)], _ t0: Date, _ t1: Date, _ c: NSColor, _ title: String) {
    gText(title, r.minX, r.minY - 22, 12, gMute)
    for q in [0.0, 0.5, 1.0] {
        let y = r.maxY - r.height * CGFloat(q)
        gLine.setStroke()
        let l = NSBezierPath(); l.move(to: NSPoint(x: r.minX, y: y)); l.line(to: NSPoint(x: r.maxX, y: y)); l.lineWidth = 1; l.stroke()
        gText("\(Int(q * 100))%", r.maxX + 4, y - 7, 9, gMute)
    }
    let span = max(1, t1.timeIntervalSince(t0))
    let xy = pts.map { NSPoint(x: r.minX + CGFloat($0.0.timeIntervalSince(t0) / span) * r.width, y: r.maxY - CGFloat(min(100, $0.1) / 100) * r.height) }
    guard xy.count >= 2 else { gText(T("Pas encore assez de données", "Not enough data yet"), r.midX, r.midY - 8, 12, gMute, align: 2); return }
    let area = NSBezierPath()
    area.move(to: NSPoint(x: xy[0].x, y: r.maxY))
    xy.forEach { area.line(to: $0) }
    area.line(to: NSPoint(x: xy[xy.count - 1].x, y: r.maxY))
    area.close()
    c.withAlphaComponent(0.2).setFill(); area.fill()
    let line = NSBezierPath()
    line.move(to: xy[0]); xy.dropFirst().forEach { line.line(to: $0) }
    line.lineWidth = 2; line.lineJoinStyle = .round
    c.setStroke(); line.stroke()
}

func gBars(_ r: NSRect, _ values: [Double], _ c: NSColor, _ labels: [Int: String], _ title: String) {
    gText(title, r.minX, r.minY - 22, 12, gMute)
    let mx = values.max() ?? 0
    let bw = r.width / CGFloat(max(1, values.count))
    for (i, v) in values.enumerated() {
        let bh = mx > 0 ? max(2, r.height * CGFloat(v / mx)) : 2
        gRound(NSRect(x: r.minX + CGFloat(i) * bw + 1.5, y: r.maxY - bh, width: bw - 3, height: bh), 2, v > 0 ? c : gTrack)
    }
    for (i, s) in labels { gText(s, r.minX + CGFloat(i) * bw + bw / 2, r.maxY + 4, 10, gMute, align: 2) }
    if mx <= 0 { gText(T("Pas encore assez de données", "Not enough data yet"), r.midX, r.midY - 8, 12, gMute, align: 2) }
}

/// L'icône d'un style sur une tuile sombre (aperçus de l'accueil).
func iconTile(_ app: App, _ style: String, _ size: CGFloat) -> NSImage {
    NSImage(size: NSSize(width: size, height: size), flipped: false) { r in
        gRound(r, size * 0.22, NSColor(srgbRed: 0.118, green: 0.118, blue: 0.13, alpha: 1))
        NSAppearance(named: .darkAqua)!.performAsCurrentDrawingAppearance {
            app.icon(style, session: 42, week: 18, badge: nil, phase: 0, size: size * 0.8).draw(in: r.insetBy(dx: size * 0.1, dy: size * 0.1))
        }
        return true
    }
}

/// Image « mon utilisation » à partager (800 × 420).
func shareCard(_ app: App) -> NSImage {
    let a = app.active!
    return NSImage(size: NSSize(width: 800, height: 420), flipped: true) { r in
        NSGradient(starting: NSColor(srgbRed: 0.12, green: 0.12, blue: 0.13, alpha: 1), ending: NSColor(srgbRed: 0.18, green: 0.15, blue: 0.14, alpha: 1))?.draw(in: r, angle: 30)
        NSAppearance(named: .darkAqua)!.performAsCurrentDrawingAppearance {
            app.icon("rings", session: a.p5?.pct, week: a.p7?.pct, badge: nil, phase: 0, size: 220).draw(in: NSRect(x: 48, y: 96, width: 220, height: 220))
        }
        gText(T("Mon utilisation de Claude", "My Claude usage"), 310, 54, 32, gInk, bold: true)
        let d = DateFormatter(); d.locale = appLocale; d.dateStyle = .medium
        gText(d.string(from: Date()) + " · " + hm(Date()), 310, 100, 16, gMute)
        var y: CGFloat = 154
        for (label, p, c) in [(T("Session (5 h)", "Session (5 h)"), a.p5, sessionColor), (T("Semaine", "Week"), a.p7, weekColor)] {
            gText(label, 310, y, 19, gInk)
            gText(pctText(p), 750, y - 4, 24, c, bold: true, align: 1)
            gLevel(310, y + 32, 440, 10, (p?.pct ?? 0) / 100, c)
            y += 72
        }
        if let c = app.code, c.tokens > 0 {
            gText(T("Claude Code aujourd'hui : ", "Claude Code today: ") + CodeStats.fmt(c.tokens) + " tokens", 310, y + 2, 16, gMute)
        }
        gText("Claude Usage Bar · github.com/ybabais/claude-usage-bar", 400, 384, 13, gMute, align: 2)
        return true
    }
}

// MARK: - Fenêtre de statistiques

final class StatsView: NSView {
    weak var app: App?
    var buttons: [NSButton] = []
    override var isFlipped: Bool { true }

    init(app: App) {
        self.app = app
        super.init(frame: NSRect(x: 0, y: 0, width: 780, height: 770))
        for (title, sel) in [(T("Exporter en CSV…", "Export to CSV…"), #selector(export)), (T("Copier mon usage (image)", "Copy my usage (image)"), #selector(copyImage))] {
            let b = NSButton(title: title, target: self, action: sel)
            b.bezelStyle = .rounded
            addSubview(b)
            buttons.append(b)
        }
    }
    required init?(coder: NSCoder) { fatalError() }

    override func layout() {
        super.layout()
        var x: CGFloat = 24
        for b in buttons {
            b.sizeToFit()
            b.frame.origin = NSPoint(x: x, y: bounds.height - b.frame.height - 14)
            x += b.frame.width + 10
        }
    }

    @objc func copyImage() { app?.copyUsage() }

    @objc func export() {
        guard let app = app, let a = app.active else { return }
        let panel = NSSavePanel()
        panel.nameFieldStringValue = "claude-usage.csv"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        let iso = ISO8601DateFormatter()
        func n(_ v: Double?) -> String { v.map { String(format: "%.1f", $0) } ?? "" }
        func d(_ v: Date?) -> String { v.map { iso.string(from: $0) } ?? "" }
        var out = "time,session_pct,week_pct,session_resets_at,week_resets_at\n"
        for s in a.history.samples { out += "\(d(s.time)),\(n(s.p5)),\(n(s.p7)),\(d(s.r5)),\(d(s.r7))\n" }
        if let c = app.code, !c.perDay.isEmpty {
            let f = DateFormatter(); f.dateFormat = "yyyy-MM-dd"
            out += "\ndate,claude_code_tokens\n"
            for (k, v) in c.perDay.sorted(by: { $0.key < $1.key }) { out += "\(f.string(from: k)),\(v)\n" }
        }
        try? out.write(to: url, atomically: true, encoding: .utf8)
    }

    override func draw(_ dirtyRect: NSRect) {
        gBg.setFill(); bounds.fill()
        guard let app = app, let a = app.active else { return }
        let x: CGFloat = 28, w = bounds.width - 80, half = (w - 24) / 2
        gText(T("Statistiques", "Statistics") + (app.accounts.count > 1 ? "  ·  " + app.displayName(a) : ""), x, 18, 22, gInk, bold: true)
        var y: CGFloat = 62
        for (i, row) in [(T("Session (5 h)", "Session (5 h)"), a.p5, sessionColor), (T("Semaine", "Week"), a.p7, weekColor)].enumerated() {
            let bx = x + CGFloat(i) * (half + 24)
            gText(row.0, bx, y, 14, gInk, bold: true)
            gText(pctText(row.1), bx + half, y - 3, 18, row.2, bold: true, align: 1)
            gLevel(bx, y + 24, half, 8, (row.1?.pct ?? 0) / 100, row.2)
            gText(resetText(row.1?.reset, long: i == 1), bx, y + 38, 11, gMute)
        }
        let now = Date()
        y = 160
        gLineChart(NSRect(x: x, y: y, width: w, height: 90), a.history.since(days: 30).compactMap { s in s.p7.map { (s.time, $0) } },
                   now.addingTimeInterval(-30 * 86400), now, weekColor, T("Semaine — 30 derniers jours", "Week — last 30 days"))
        y += 135
        gLineChart(NSRect(x: x, y: y, width: w, height: 90), a.history.since(days: 7).compactMap { s in s.p5.map { (s.time, $0) } },
                   now.addingTimeInterval(-7 * 86400), now, sessionColor, T("Session (5 h) — 7 derniers jours", "Session (5 h) — last 7 days"))
        y += 135
        gBars(NSRect(x: x, y: y, width: half, height: 70), a.history.busyHours(), sessionColor, [0: "0h", 6: "6h", 12: "12h", 18: "18h"],
              T("Heures les plus chargées", "Busiest hours"))
        let codeTitle = T("Claude Code — tokens par jour (14 j)", "Claude Code — tokens per day (14 d)")
        let cx = x + half + 24
        if let c = app.code {
            let today = Calendar.current.startOfDay(for: now)
            let days = (0..<14).map { today.addingTimeInterval(Double($0 - 13) * 86400) }
            let f = DateFormatter(); f.dateFormat = "dd/MM"
            var labels: [Int: String] = [:]
            for q in stride(from: 1, to: 14, by: 4) { labels[q] = f.string(from: days[q]) }
            gBars(NSRect(x: cx, y: y, width: half, height: 70), days.map { Double(c.perDay[$0] ?? 0) }, weekColor, labels, codeTitle)
        } else {
            gText(codeTitle, cx, y - 22, 12, gMute)
            gText(T("Claude Code n'est pas utilisé sur ce Mac", "Claude Code isn't used on this Mac"), cx + half / 2, y + 30, 12, gMute, align: 2)
        }
        y += 116
        if let c = app.code, let top = c.projects7d.first {
            gText(T("Projets Claude Code les plus actifs (7 jours)", "Most active Claude Code projects (7 days)"), x, y, 12, gMute)
            for (k, pr) in c.projects7d.enumerated() {
                let yy = y + 22 + CGFloat(k) * 22
                gText(pr.0, x, yy, 12, gInk)
                gLevel(x + 200, yy + 6, w - 290, 7, Double(pr.1) / Double(top.1), weekColor)
                gText(CodeStats.fmt(pr.1), x + w, yy, 12, gMute, align: 1)
            }
        }
    }
}

// MARK: - Mini-widget flottant

final class WidgetView: NSView {
    weak var app: App?
    override var isFlipped: Bool { true }
    override var mouseDownCanMoveWindow: Bool { true }

    init(app: App) {
        self.app = app
        super.init(frame: NSRect(x: 0, y: 0, width: 286, height: 64))
    }
    required init?(coder: NSCoder) { fatalError() }

    override func menu(for event: NSEvent) -> NSMenu? {
        let m = NSMenu()
        let s = NSMenuItem(title: T("Statistiques…", "Statistics…"), action: #selector(App.showStats), keyEquivalent: ""); s.target = app
        let h = NSMenuItem(title: T("Masquer le widget", "Hide widget"), action: #selector(App.toggleWidgetItem), keyEquivalent: ""); h.target = app
        m.addItem(s); m.addItem(h)
        return m
    }

    override func draw(_ dirtyRect: NSRect) {
        gRound(bounds, 12, NSColor(srgbRed: 0.11, green: 0.11, blue: 0.118, alpha: 0.94))
        guard let a = app?.active else { return }
        for (i, row) in [("5 h", a.p5, sessionColor), (T("Sem.", "Wk"), a.p7, weekColor)].enumerated() {
            let y = CGFloat(14 + i * 26)
            gText(row.0, 12, y - 2, 11, gMute)
            gLevel(50, y + 4, 112, 7, (row.1?.pct ?? 0) / 100, row.2)
            gText(row.1?.pct.map { "\(Int($0.rounded()))%" } ?? "–", 214, y - 4, 13, gInk, bold: true, align: 1)
            if let r = row.1?.reset { gText(duration(r.timeIntervalSinceNow / 60), bounds.width - 10, y - 2, 10, gMute, align: 1) }
        }
    }
}

// MARK: - Écran d'accueil

final class OnboardingWindow: NSWindow {
    weak var app: App?
    var pages: [NSView] = []
    var page = 0
    let back = NSButton(title: T("Retour", "Back"), target: nil, action: nil)
    let next = NSButton(title: "", target: nil, action: nil)
    let dots = NSTextField(labelWithString: "")
    var styleIds: [String] = []

    init(app: App) {
        self.app = app
        super.init(contentRect: NSRect(x: 0, y: 0, width: 580, height: 470), styleMask: [.titled, .closable], backing: .buffered, defer: false)
        title = T("Bienvenue dans Claude Usage", "Welcome to Claude Usage")
        isReleasedWhenClosed = false
        let root = NSView(frame: NSRect(x: 0, y: 0, width: 580, height: 470))
        contentView = root

        let p1 = makePage(T("Bienvenue dans Claude Usage", "Welcome to Claude Usage"),
                      T("Ton utilisation de Claude d'un coup d'œil : la session de 5 heures et la limite de la semaine, avec des prévisions, des statistiques et des alertes utiles.",
                        "Your Claude usage at a glance: the 5-hour session and the weekly limit, with forecasts, statistics and helpful alerts."))
        let hero = NSImageView(image: iconTile(app, "rings", 150))
        hero.frame = NSRect(x: 215, y: 150, width: 150, height: 150)
        p1.addSubview(hero)
        let legend = NSTextField(labelWithAttributedString: {
            let s = NSMutableAttributedString()
            s.append(NSAttributedString(string: "● ", attributes: [.foregroundColor: sessionColor]))
            s.append(NSAttributedString(string: T("Session de 5 h", "5-hour session") + "        ", attributes: [.foregroundColor: NSColor.secondaryLabelColor]))
            s.append(NSAttributedString(string: "● ", attributes: [.foregroundColor: weekColor]))
            s.append(NSAttributedString(string: T("Semaine", "Week"), attributes: [.foregroundColor: NSColor.secondaryLabelColor]))
            return s
        }())
        legend.sizeToFit()
        legend.frame.origin = NSPoint(x: (580 - legend.frame.width) / 2, y: 118)
        p1.addSubview(legend)

        let p2 = makePage(T("Choisis ton style", "Pick your style"), T("Tu pourras le changer à tout moment dans Options → Style de l'icône.", "You can change it anytime in Options → Icon style."))
        let styles = [("rings", T("Anneaux", "Rings")), ("pie", T("Camembert", "Pie")), ("bars", T("Deux barres", "Two bars")),
                      ("water", T("Niveau d'eau", "Water level")), ("classic", T("Compteur", "Speedometer"))]
        for (i, st) in styles.enumerated() {
            let x = CGFloat(28 + i * 108)
            let img = NSImageView(image: iconTile(app, st.0, 72))
            img.frame = NSRect(x: x + 14, y: 230, width: 72, height: 72)
            p2.addSubview(img)
            let rb = NSButton(radioButtonWithTitle: st.1, target: self, action: #selector(pickStyle(_:)))
            rb.tag = i
            rb.state = app.iconStyle == st.0 ? .on : .off
            rb.frame = NSRect(x: x, y: 196, width: 104, height: 24)
            p2.addSubview(rb)
        }
        styleIds = styles.map { $0.0 }

        let p3 = makePage(T("Dernières options", "Final options"), T("Tout se règle aussi plus tard dans le menu Options.", "Everything can also be changed later in the Options menu."))
        let checks: [(String, Bool, Selector)] = [
            (T("Notifications (80 % et 95 %, fin de session)", "Notifications (80% and 95%, session reset)"), app.flag("notifications", true), #selector(checkNotif(_:))),
            (T("Alerte « quota bientôt perdu »", "“Quota about to expire” alert"), app.flag("lowAlert", true), #selector(checkLow(_:))),
            (T("Mini-widget sur le bureau", "Desktop mini widget"), app.widgetPanel != nil, #selector(checkWidget(_:))),
            (T("Ouvrir au démarrage du Mac", "Open at login"), app.loginItemOn, #selector(checkLogin(_:))),
        ]
        for (i, c) in checks.enumerated() {
            let b = NSButton(checkboxWithTitle: c.0, target: self, action: c.2)
            b.state = c.1 ? .on : .off
            b.frame = NSRect(x: 28, y: 300 - CGFloat(i) * 34, width: 520, height: 24)
            p3.addSubview(b)
        }

        pages = [p1, p2, p3]
        pages.forEach { root.addSubview($0) }
        dots.frame = NSRect(x: 24, y: 22, width: 120, height: 20)
        dots.textColor = .secondaryLabelColor
        back.frame = NSRect(x: 356, y: 16, width: 96, height: 32)
        next.frame = NSRect(x: 456, y: 16, width: 110, height: 32)
        for b in [back, next] { b.bezelStyle = .rounded; b.target = self }
        back.action = #selector(goBack)
        next.action = #selector(goNext)
        next.keyEquivalent = "\r"
        [dots, back, next].forEach { root.addSubview($0) }
        show()
    }
    required init?(coder: NSCoder) { fatalError() }

    func makePage(_ title: String, _ body: String) -> NSView {
        let v = NSView(frame: NSRect(x: 0, y: 60, width: 580, height: 410))
        let t = NSTextField(labelWithString: title)
        t.font = .systemFont(ofSize: 20, weight: .semibold)
        t.frame = NSRect(x: 24, y: 360, width: 532, height: 28)
        let b = NSTextField(wrappingLabelWithString: body)
        b.textColor = .secondaryLabelColor
        b.frame = NSRect(x: 26, y: 300, width: 528, height: 50)
        v.addSubview(t); v.addSubview(b)
        return v
    }

    func show() {
        for (i, p) in pages.enumerated() { p.isHidden = i != page }
        dots.stringValue = (0..<pages.count).map { $0 == page ? "●" : "○" }.joined(separator: "  ")
        back.isEnabled = page > 0
        next.title = page == pages.count - 1 ? T("C'est parti", "Let's go") : T("Suivant", "Next")
    }

    @objc func goBack() { page = max(0, page - 1); show() }
    @objc func goNext() { if page == pages.count - 1 { close() } else { page += 1; show() } }
    @objc func pickStyle(_ s: NSButton) { app?.setStyleId(styleIds[s.tag]) }
    @objc func checkNotif(_ s: NSButton) { app?.defaults.set(s.state == .on, forKey: "notifications") }
    @objc func checkLow(_ s: NSButton) { app?.defaults.set(s.state == .on, forKey: "lowAlert") }
    @objc func checkWidget(_ s: NSButton) { app?.setWidget(s.state == .on) }
    @objc func checkLogin(_ s: NSButton) { if (s.state == .on) != app?.loginItemOn { app?.toggleLogin() } }
}

// MARK: - App

final class App: NSObject, NSApplicationDelegate, NSMenuDelegate, WKNavigationDelegate, NSWindowDelegate {
    let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
    let menu = NSMenu()
    let defaults = UserDefaults.standard
    var accounts: [Account] = []
    var active: Account!
    var code: CodeStats?
    var latestVersion: String?, latestURL: String?
    var statusIndicator = "", statusText: String?
    var timers: [Timer] = []
    var loginWindow: NSWindow?, loginView: WKWebView?, loginAccount: Account?, loginPoll: Timer?

    let agentPath = NSHomeDirectory() + "/Library/LaunchAgents/com.claudeusage.menubar.plist"

    // Éléments du menu
    let five = BarView(T("Session (5 h)", "Session (5 h)"), color: sessionColor)
    let week = BarView(T("Semaine", "Week"), color: weekColor)
    let historyView = HistoryView()

    func applicationDidFinishLaunching(_ n: Notification) {
        setupEditMenu()
        applyTheme(defaults.string(forKey: "theme") ?? "claude")
        loadAccounts()
        menu.delegate = self
        menu.autoenablesItems = false
        item.menu = menu
        setButton()

        if !defaults.bool(forKey: "didSetupLoginItem") {
            defaults.set(true, forKey: "didSetupLoginItem")
            if !FileManager.default.fileExists(atPath: agentPath) { toggleLogin() }
        }
        UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound]) { _, _ in }
        setHotKey(flag("hotkey", true))

        for a in accounts { startWeb(a) }
        refreshAll()
        refreshCode()
        checkStatus()
        checkUpdate()
        timers.append(Timer.scheduledTimer(withTimeInterval: 300, repeats: true) { [weak self] _ in
            self?.refreshAll(); self?.refreshCode(); self?.checkStatus()
        })
        timers.append(Timer.scheduledTimer(withTimeInterval: 60, repeats: true) { [weak self] _ in self?.render() })
        updateAnimation()
        if flag("widget", false) { setWidget(true) }
        if !flag("onboarded", false) { DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { self.showOnboarding() } }
        timers.append(Timer.scheduledTimer(withTimeInterval: 3600, repeats: true) { [weak self] _ in self?.checkUpdate() })
    }

    func flag(_ k: String, _ def: Bool) -> Bool { defaults.object(forKey: k) == nil ? def : defaults.bool(forKey: k) }

    // MARK: Comptes

    func loadAccounts() {
        let list = defaults.array(forKey: "accounts") as? [[String]] ?? []
        for e in list where !e.isEmpty {
            if let store = dataStore(for: e[0]) { accounts.append(Account(id: e[0], name: e.count > 1 && !e[1].isEmpty ? e[1] : nil, store: store)) }
        }
        if accounts.isEmpty { accounts.append(Account(id: "default", name: nil, store: .default())) }
        let a = defaults.string(forKey: "activeAccount")
        active = accounts.first { $0.id == a } ?? accounts[0]
    }

    func saveAccounts() {
        defaults.set(accounts.map { [$0.id, $0.name ?? ""] }, forKey: "accounts")
        defaults.set(active.id, forKey: "activeAccount")
    }

    func displayName(_ a: Account) -> String {
        if let n = a.name, !n.isEmpty { return n }
        return T("Compte ", "Account ") + "\((accounts.firstIndex { $0 === a } ?? 0) + 1)"
    }

    @objc func addAccount() {
        let id = String(UUID().uuidString.replacingOccurrences(of: "-", with: "").prefix(8)).lowercased()
        guard let store = dataStore(for: id) else { return }
        let a = Account(id: id, name: nil, store: store)
        a.autoLoginShown = true
        accounts.append(a)
        active = a
        saveAccounts()
        startWeb(a)
        openLogin(for: a)
        render()
    }

    @objc func removeActive() {
        guard accounts.count > 1 else { return }
        let a = active!
        accounts.removeAll { $0 === a }
        active = accounts[0]
        a.history.delete()
        if #available(macOS 14.0, *), let uuid = (dataStore(for: a.id)?.identifier) {
            WKWebsiteDataStore.remove(forIdentifier: uuid) { _ in }
        }
        saveAccounts()
        render()
    }

    @objc func selectAccount(_ sender: NSMenuItem) {
        guard let a = sender.representedObject as? Account else { return }
        active = a
        saveAccounts()
        render()
    }

    func startWeb(_ a: Account) {
        a.web.navigationDelegate = self
        a.web.load(URLRequest(url: URL(string: "https://claude.ai/settings/usage")!))
    }

    func account(for web: WKWebView) -> Account? { accounts.first { $0.web === web } }

    // MARK: Lecture

    @objc func refreshAll() { accounts.forEach { refresh($0) } }

    func refresh(_ a: Account) {
        if a.loading && Date().timeIntervalSince(a.loadingSince) < 40 { return }
        a.loading = true
        a.loadingSince = Date()
        a.status = T("Actualisation…", "Refreshing…")
        let single = accounts.count == 1
        DispatchQueue.global(qos: .utility).async {
            // Le jeton Claude Code n'identifie pas le compte : on ne l'utilise qu'avec un seul compte.
            guard single, let token = readToken() else { DispatchQueue.main.async { self.fetchWeb(a) }; return }
            var req = URLRequest(url: URL(string: "https://api.anthropic.com/api/oauth/usage")!)
            req.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
            req.setValue("oauth-2025-04-20", forHTTPHeaderField: "anthropic-beta")
            req.timeoutInterval = 15
            URLSession.shared.dataTask(with: req) { data, resp, _ in
                let code = (resp as? HTTPURLResponse)?.statusCode ?? 0
                let json = data.flatMap { try? JSONSerialization.jsonObject(with: $0) as? [String: Any] }
                DispatchQueue.main.async {
                    if code != 200 || json == nil || (period(json?["five_hour"]) == nil && period(json?["seven_day"]) == nil) { self.fetchWeb(a); return }
                    a.loading = false
                    a.lastDiag = data.flatMap { String(data: $0, encoding: .utf8) } ?? ""
                    self.handle(a, code: code, json: json, who: nil)
                }
            }.resume()
        }
    }

    func fetchWeb(_ a: Account) {
        guard a.ready else { a.pending = true; return }
        a.pending = false
        a.web.callAsyncJavaScript(usageJS, arguments: [:], in: nil, in: .page) { [weak self] result in
            guard let self = self else { return }
            a.loading = false
            guard case .success(let value) = result, let s = value as? String,
                  let d = s.data(using: .utf8),
                  let obj = try? JSONSerialization.jsonObject(with: d) as? [String: Any] else {
                a.status = T("Lecture impossible, nouvel essai dans 5 min", "Couldn't read usage, retrying in 5 min")
                self.render(); return
            }
            a.lastDiag = s
            let status = (obj["status"] as? NSNumber)?.intValue ?? 0
            self.handle(a, code: status, json: obj["body"] as? [String: Any], who: obj["who"] as? String)
        }
    }

    func handle(_ a: Account, code: Int, json: [String: Any]?, who: String?) {
        switch code {
        case 200:
            guard let j = json else { a.status = T("Réponse illisible", "Unreadable response"); break }
            a.p5 = period(j["five_hour"])
            a.p7 = period(j["seven_day"])
            a.extras = []
            for (k, label) in [("seven_day_opus", "Opus"), ("seven_day_sonnet", "Sonnet"), ("seven_day_haiku", "Haiku")] {
                if let v = period(j[k])?.pct { a.extras.append((label + T(" · semaine", " · week"), v)) }
            }
            if let pl = j["_plan"] as? String, !pl.isEmpty { a.plan = pl }
            a.fable = j.keys.sorted().filter { $0.hasPrefix("seven_day_") && ($0.contains("fable") || $0.contains("mythos")) }
                .compactMap { period(j[$0]) }.first { $0.pct != nil }
            if let x = j["extra_usage"] as? [String: Any], (x["is_enabled"] as? Bool) == true, let v = period(x)?.pct {
                a.extras.append((T("Usage supplémentaire", "Extra usage"), v))
            }
            if let w = who, !w.isEmpty, a.name != w { a.name = w; saveAccounts() }
            a.updated = Date()
            a.needsLogin = false
            a.status = nil
            if a.p5 == nil && a.p7 == nil {
                a.status = T("Aucune limite pour ce compte (offre gratuite ?)", "No limits for this account (free plan?)")
            } else {
                a.history.add(a.p5, a.p7)
                notify(a)
            }
        case 401, 403:
            a.needsLogin = true
            a.status = T("Non connecté à ton compte Claude", "Not signed in to your Claude account")
            if !a.autoLoginShown { a.autoLoginShown = true; openLogin(for: a) }
        case 429: a.status = T("Trop de requêtes, nouvel essai dans 5 min", "Too many requests, retrying in 5 min")
        case 0: a.status = T("Pas de connexion Internet", "No internet connection")
        default: a.status = T("Erreur ", "Error ") + "\(code)"
        }
        render()
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        guard let a = account(for: webView) else { return }
        a.ready = true
        if a.pending { fetchWeb(a) }
    }

    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: Error) {
        guard let a = account(for: webView), a.pending else { return }
        a.pending = false; a.loading = false
        a.status = T("Pas de connexion Internet", "No internet connection")
        render()
    }

    // MARK: Notifications

    func toast(_ title: String, _ body: String, force: Bool = false) {
        guard force || (flag("notifications", true) && Date().timeIntervalSince1970 >= defaults.double(forKey: "dndUntil")) else { return }
        let c = UNMutableNotificationContent()
        c.title = title
        c.body = body
        UNUserNotificationCenter.current().add(UNNotificationRequest(identifier: UUID().uuidString, content: c, trigger: nil))
    }

    func notify(_ a: Account) {
        let prefix = accounts.count > 1 ? displayName(a) + " — " : ""
        if let p = a.p5, let r = p.reset {
            if let last = a.lastReset5, abs(r.timeIntervalSince(last)) > 1800, a.lastP5 >= 5 {
                toast(prefix + T("Session réinitialisée", "Session reset"),
                      T("Ta limite de 5 h est de nouveau disponible : tu peux reprendre.", "Your 5-hour limit is available again: you can get back to it."))
            }
            a.lastReset5 = r
            a.lastP5 = p.pct ?? 0
        }
        threshold(a, "5", a.p5, prefix + T("Session (5 h)", "Session (5 h)"))
        threshold(a, "7", a.p7, prefix + T("Semaine", "Week"))
        // Quota bientôt perdu : peu utilisé alors que la réinitialisation approche.
        if flag("lowAlert", true) {
            lowAlert(a, "l5", a.p5, 30, prefix, T("Il te reste %@ de ta session de 5 h, qui se réinitialise dans %@ : profites-en !",
                                                  "You still have %@ of your 5-hour session, which resets in %@ — make the most of it!"))
            lowAlert(a, "l7", a.p7, 24 * 60, prefix, T("Il te reste %@ de ta limite de la semaine, qui se réinitialise dans %@ : profites-en !",
                                                       "You still have %@ of your weekly limit, which resets in %@ — make the most of it!"))
        }
        weeklySummary(a)
    }

    func lowAlert(_ a: Account, _ key: String, _ p: Period?, _ window: Double, _ prefix: String, _ msg: String) {
        guard let p = p, let v = p.pct, let r = p.reset else { return }
        let left = r.timeIntervalSinceNow / 60
        let k = key + "|" + String(Int(r.timeIntervalSince1970 / 3600))
        guard left > 0, left <= window, v <= 50, a.notified[k] == nil else { return }
        a.notified[k] = 1
        toast(prefix + T("Quota bientôt perdu", "Quota about to expire"), String(format: msg, "\(Int((100 - v).rounded())) %", duration(left)))
    }

    func weeklySummary(_ a: Account) {
        let now = Date()
        let f = DateFormatter(); f.dateFormat = "yyyy-MM-dd"
        let key = f.string(from: now)
        let cal = Calendar.current
        guard flag("weeklySummary", true), cal.component(.weekday, from: now) == 2, cal.component(.hour, from: now) >= 9,
              defaults.string(forKey: "lastSummary") != key, let s = a.history.lastWeek() else { return }
        defaults.set(key, forKey: "lastSummary")
        var parts: [String] = []
        if let p = s.peak7 { parts.append(String(format: T("utilisation max de la semaine %d %%", "weekly usage peaked at %d%%"), Int(p.rounded()))) }
        if let b = s.busiest {
            let d = DateFormatter(); d.locale = appLocale; d.dateFormat = "EEEE"
            parts.append(String(format: T("jour le plus chargé : %@", "busiest day: %@"), d.string(from: b)))
        }
        if let c = code, c.tokens7d > 0 { parts.append(String(format: T("%@ tokens Claude Code", "%@ Claude Code tokens"), CodeStats.fmt(c.tokens7d))) }
        let text = parts.joined(separator: ", ") + "."
        toast(T("Ta semaine avec Claude", "Your week with Claude"), text.prefix(1).uppercased() + text.dropFirst())
    }

    var thresholds: [Int] { (defaults.array(forKey: "thresholds") as? [Int]) ?? [80, 95] }

    func threshold(_ a: Account, _ key: String, _ p: Period?, _ label: String) {
        guard let p = p, let v = p.pct else { return }
        let level = thresholds.filter { v >= Double($0) }.max() ?? 0
        let k = key + "|" + (p.reset.map { String(Int($0.timeIntervalSince1970 / 3600)) } ?? "")
        if level > (a.notified[k] ?? 0) {
            a.notified[k] = level
            toast("\(label) : \(Int(v.rounded())) %", T("Réinitialisation : ", "Resets: ") + resetText(p.reset, long: true).lowercased())
        }
    }

    // MARK: Statut, mises à jour, Claude Code

    func checkStatus() {
        func tryURL(_ urls: [String]) {
            guard let first = urls.first, let url = URL(string: first) else { return }
            URLSession.shared.dataTask(with: url) { data, _, _ in
                guard let d = data, let j = try? JSONSerialization.jsonObject(with: d) as? [String: Any],
                      let st = j["status"] as? [String: Any], let ind = st["indicator"] as? String else {
                    tryURL(Array(urls.dropFirst())); return
                }
                DispatchQueue.main.async {
                    self.statusIndicator = ind
                    self.statusText = ind == "none" ? T("Tous les services Claude fonctionnent", "All Claude services operational")
                                                   : T("Incident en cours : ", "Ongoing incident: ") + (st["description"] as? String ?? "")
                    self.render()
                }
            }.resume()
        }
        tryURL(["https://status.claude.com/api/v2/status.json", "https://status.anthropic.com/api/v2/status.json"])
    }

    var checking = false

    func message(_ text: String) {
        let al = NSAlert()
        al.messageText = "Claude Usage"
        al.informativeText = text
        NSApp.activate(ignoringOtherApps: true)
        al.runModal()
    }

    /// Bouton « Rechercher les mises à jour » : installe tout de suite si une version plus récente existe.
    @objc func checkUpdateNow() { checkUpdate(manual: true) }

    func checkUpdate(manual: Bool = false) {
        if manual { if checking || updating { return }; checking = true }
        var req = URLRequest(url: URL(string: "https://api.github.com/repos/\(repo)/releases/latest")!)
        req.setValue("ClaudeUsageBar/\(appVersion)", forHTTPHeaderField: "User-Agent")
        URLSession.shared.dataTask(with: req) { data, _, _ in
            guard let d = data, let j = try? JSONSerialization.jsonObject(with: d) as? [String: Any],
                  let tag = (j["tag_name"] as? String)?.trimmingCharacters(in: CharacterSet(charactersIn: "v")) else {
                if manual {
                    DispatchQueue.main.async {
                        self.checking = false
                        self.message(T("Impossible de vérifier les mises à jour. Vérifie ta connexion Internet et réessaie.",
                                       "Couldn't check for updates. Check your internet connection and try again."))
                    }
                }
                return
            }
            func parts(_ s: String) -> [Int] { s.split(separator: ".").map { Int($0) ?? 0 } + [0, 0, 0] }
            let a = parts(tag), b = parts(appVersion)
            let newer = (a[0], a[1], a[2]) > (b[0], b[1], b[2]) && (manual || b.prefix(3).reduce(0, +) > 0)
            var dmg: String?, sums: String?
            for asset in (j["assets"] as? [[String: Any]]) ?? [] {
                if asset["name"] as? String == "ClaudeUsage-macOS.dmg" { dmg = asset["browser_download_url"] as? String }
                if asset["name"] as? String == "SHA256SUMS.txt" { sums = asset["browser_download_url"] as? String }
            }
            DispatchQueue.main.async {
                self.checking = false
                guard newer else {
                    if manual { self.message(String(format: T("Tu as déjà la dernière version (%@).", "You already have the latest version (%@)."), appVersion)) }
                    return
                }
                let first = self.latestVersion != tag
                self.latestVersion = tag
                self.latestURL = j["html_url"] as? String
                if manual || self.flag("autoUpdate", true), let d = dmg, let s = sums, !self.updating {
                    if manual {
                        self.toast(T("Mise à jour vers ", "Updating to ") + tag,
                                   T("Téléchargement en cours, Claude Usage redémarre ensuite.", "Downloading, then Claude Usage restarts."), force: true)
                    }
                    self.installUpdate(tag: tag, dmg: d, sums: s, manual: manual)
                } else if manual {
                    self.openReleasePage()
                } else if first {
                    self.toast(T("Mise à jour disponible", "Update available"), "Claude Usage \(tag)" + T(" est disponible.", " is available."))
                }
                self.render()
            }
        }.resume()
    }

    var updating = false

    /// Mise à jour automatique : télécharge le .dmg, vérifie son empreinte SHA-256 publiée avec la release,
    /// remplace l'app (un petit script attend qu'elle se ferme), puis la relance.
    func installUpdate(tag: String, dmg: String, sums: String, manual: Bool = false) {
        let bundle = Bundle.main.bundlePath
        guard FileManager.default.isWritableFile(atPath: (bundle as NSString).deletingLastPathComponent),
              let dmgURL = URL(string: dmg), let sumsURL = URL(string: sums) else {
            if manual { openReleasePage() }
            return
        }
        updating = true
        func fail() {
            DispatchQueue.main.async {
                self.updating = false
                if manual {
                    self.message(String(format: T("La mise à jour %@ n'a pas pu être installée (téléchargement ou vérification échoués). La page de téléchargement va s'ouvrir.",
                                                  "Update %@ couldn't be installed (download or verification failed). The download page will open."), tag))
                    self.openReleasePage()
                    return
                }
                self.toast(T("Mise à jour disponible", "Update available"), "Claude Usage \(tag)" + T(" est disponible.", " is available."))
            }
        }
        URLSession.shared.dataTask(with: sumsURL) { sdata, _, _ in
            guard let sd = sdata, let text = String(data: sd, encoding: .utf8),
                  let line = text.split(separator: "\n").first(where: { $0.hasSuffix("ClaudeUsage-macOS.dmg") }),
                  let expected = line.split(separator: " ").first.map({ String($0).lowercased() }) else { fail(); return }
            URLSession.shared.dataTask(with: dmgURL) { data, _, _ in
                guard let d = data else { fail(); return }
                let actual = SHA256.hash(data: d).map { String(format: "%02x", $0) }.joined()
                guard actual == expected else { fail(); return }
                let path = NSTemporaryDirectory() + "ClaudeUsage-\(tag).dmg"
                guard (try? d.write(to: URL(fileURLWithPath: path))) != nil else { fail(); return }
                let script = """
                set -e
                MNT=$(mktemp -d)
                hdiutil attach -nobrowse -readonly -mountpoint "$MNT" "$1" >/dev/null
                rm -rf "$2.new"
                ditto "$MNT/Claude Usage.app" "$2.new"
                hdiutil detach "$MNT" >/dev/null || true
                xattr -dr com.apple.quarantine "$2.new" 2>/dev/null || true
                while kill -0 "$3" 2>/dev/null; do sleep 0.3; done
                rm -rf "$2"
                mv "$2.new" "$2"
                open "$2"
                """
                DispatchQueue.main.async {
                    self.toast(T("Mise à jour vers ", "Updating to ") + tag, T("Claude Usage redémarre dans quelques secondes.", "Claude Usage will restart in a few seconds."))
                    let p = Process()
                    p.executableURL = URL(fileURLWithPath: "/bin/sh")
                    p.arguments = ["-c", script, "updater", path, bundle, String(ProcessInfo.processInfo.processIdentifier)]
                    do { try p.run() } catch { fail(); return }
                    DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { NSApp.terminate(nil) }
                }
            }.resume()
        }.resume()
    }

    func refreshCode() {
        DispatchQueue.global(qos: .utility).async {
            let s = CodeStats.collect(days: 30)
            DispatchQueue.main.async { self.code = s; self.render() }
        }
    }

    // MARK: Barre de menus

    // Icône dessinée sur une grille de 32 × 32 (repère retourné : y vers le bas), selon le style choisi.
    func icon(_ style: String, session p5: Double?, week p7: Double?, badge: NSColor?, phase: CGFloat, size: CGFloat = 20) -> NSImage {
        let img = NSImage(size: NSSize(width: size, height: size), flipped: true) { rect in
            guard let ctx = NSGraphicsContext.current?.cgContext else { return false }
            ctx.scaleBy(x: rect.width / 32, y: rect.height / 32)
            let fg = NSColor.labelColor
            let tr = NSColor.labelColor.withAlphaComponent(0.3)
            func f(_ p: Double?) -> CGFloat { CGFloat(max(0, min(1, (p ?? 0) / 100))) }
            let f5 = f(p5), f7 = f(p7)
            let c5: NSColor = (p5 ?? 0) >= 90 ? .systemRed : (p5 ?? 0) >= 70 ? .systemOrange : sessionColor
            // Arc en degrés, 0° = droite, sens horaire (comme en SVG).
            func arc(_ c: NSColor, _ w: CGFloat, _ r: CGFloat, _ start: CGFloat, _ sweep: CGFloat, round: Bool, cx: CGFloat = 16, cy: CGFloat = 16) {
                guard sweep > 0 else { return }
                let path = NSBezierPath()
                let n = max(8, Int(sweep / 6))
                for i in 0...n {
                    let a = (start + sweep * CGFloat(i) / CGFloat(n)) * .pi / 180
                    let pt = NSPoint(x: cx + r * cos(a), y: cy + r * sin(a))
                    if i == 0 { path.move(to: pt) } else { path.line(to: pt) }
                }
                path.lineWidth = w
                path.lineCapStyle = round ? .round : .butt
                path.lineJoinStyle = .round
                c.setStroke()
                path.stroke()
            }
            func rrect(_ c: NSColor, _ x: CGFloat, _ y: CGFloat, _ w: CGFloat, _ h: CGFloat, _ r: CGFloat) {
                c.setFill()
                NSBezierPath(roundedRect: NSRect(x: x, y: y, width: w, height: h), xRadius: min(r, w / 2, h / 2), yRadius: min(r, w / 2, h / 2)).fill()
            }
            switch style {
            case "pie":
                arc(tr, 3.5, 14, 0, 360, round: false)
                if p7 != nil { arc(weekColor, 3.5, 14, -90, 360 * max(0.04, f7), round: true) }
                tr.setFill(); NSBezierPath(ovalIn: NSRect(x: 6.5, y: 6.5, width: 19, height: 19)).fill()
                if p5 != nil && f5 > 0 {
                    let path = NSBezierPath()
                    path.move(to: NSPoint(x: 16, y: 16))
                    let n = max(4, Int(360 * f5 / 6))
                    for i in 0...n {
                        let a = (-90 + 360 * f5 * CGFloat(i) / CGFloat(n)) * .pi / 180
                        path.line(to: NSPoint(x: 16 + 9.5 * cos(a), y: 16 + 9.5 * sin(a)))
                    }
                    path.close()
                    c5.setFill(); path.fill()
                }
            case "bars":
                rrect(tr, 2, 2, 12, 28, 3); rrect(tr, 18, 2, 12, 28, 3)
                if p5 != nil { let h = max(2, 28 * f5); rrect(c5, 2, 30 - h, 12, h, 3) }
                if p7 != nil { let h = max(2, 28 * f7); rrect(weekColor, 18, 30 - h, 12, h, 3) }
            case "water":
                tr.setFill(); NSBezierPath(ovalIn: NSRect(x: 4, y: 4, width: 24, height: 24)).fill()
                if p5 != nil {
                    let level = 3 + 26 * (1 - f5)
                    let wave = NSBezierPath()
                    for x in 0...32 {
                        let y = level + 1.4 * sin(CGFloat(x) / 32 * 2 * .pi * 1.5 + phase)
                        if x == 0 { wave.move(to: NSPoint(x: 0, y: y)) } else { wave.line(to: NSPoint(x: CGFloat(x), y: y)) }
                    }
                    wave.line(to: NSPoint(x: 32, y: 32)); wave.line(to: NSPoint(x: 0, y: 32)); wave.close()
                    NSGraphicsContext.saveGraphicsState()
                    NSBezierPath(ovalIn: NSRect(x: 4, y: 4, width: 24, height: 24)).addClip()
                    c5.setFill(); wave.fill()
                    NSGraphicsContext.restoreGraphicsState()
                }
                arc(tr, 2.6, 14.6, 0, 360, round: false)
                if p7 != nil { arc(weekColor, 2.6, 14.6, -90, 360 * max(0.04, f7), round: true) }
            case "classic":
                let green = NSColor(srgbRed: 0.275, green: 0.745, blue: 0.431, alpha: 1)
                arc(green, 4, 13, 135, 270 * 0.7, round: false)
                arc(.systemOrange, 4, 13, 135 + 270 * 0.7, 270 * 0.2, round: false)
                arc(.systemRed, 4, 13, 135 + 270 * 0.9, 270 * 0.1, round: false)
                for i in 0...10 {
                    let a = (135 + 27 * CGFloat(i)) * .pi / 180
                    let tick = NSBezierPath()
                    tick.move(to: NSPoint(x: 16 + 8.6 * cos(a), y: 16 + 8.6 * sin(a)))
                    tick.line(to: NSPoint(x: 16 + 10.4 * cos(a), y: 16 + 10.4 * sin(a)))
                    tick.lineWidth = i % 5 == 0 ? 1.6 : 1
                    tr.setStroke(); tick.stroke()
                }
                let a = (135 + 270 * f5) * .pi / 180
                let needle = NSBezierPath()
                needle.move(to: NSPoint(x: 16, y: 16))
                needle.line(to: NSPoint(x: 16 + 11.5 * cos(a), y: 16 + 11.5 * sin(a)))
                needle.lineWidth = 2.6; needle.lineCapStyle = .round
                fg.setStroke(); needle.stroke()
                fg.setFill(); NSBezierPath(ovalIn: NSRect(x: 13.2, y: 13.2, width: 5.6, height: 5.6)).fill()
                rrect(tr, 5, 27.5, 22, 3.2, 1.6)
                if p7 != nil { rrect(weekColor, 5, 27.5, max(3, 22 * f7), 3.2, 1.6) }
            default: // rings
                arc(tr, 4.5, 13, 0, 360, round: false)
                if p7 != nil { arc(weekColor, 4.5, 13, -90, 360 * max(0.04, f7), round: true) }
                arc(tr, 4.5, 6.4, 0, 360, round: false)
                if p5 != nil { arc(sessionColor, 4.5, 6.4, -90, 360 * max(0.04, f5), round: true) }
            }
            if let b = badge { b.setFill(); NSBezierPath(ovalIn: NSRect(x: 22, y: 0, width: 10, height: 10)).fill() }
            return true
        }
        img.isTemplate = false
        return img
    }

    var iconStyle: String { defaults.string(forKey: "iconStyle") ?? "rings" }
    var wavePhase: CGFloat = 0
    var animTimer: Timer?

    func updateAnimation() {
        if iconStyle == "water" {
            if animTimer == nil {
                animTimer = Timer.scheduledTimer(withTimeInterval: 0.12, repeats: true) { [weak self] _ in
                    guard let self = self else { return }
                    self.wavePhase += 0.35
                    self.setButton()
                }
            }
        } else {
            animTimer?.invalidate(); animTimer = nil
        }
    }

    @objc func chooseStyle(_ sender: NSMenuItem) {
        guard let id = sender.representedObject as? String else { return }
        defaults.set(id, forKey: "iconStyle")
        updateAnimation()
        setButton()
    }

    func setButton() {
        guard let b = item.button else { return }
        let a = active!
        let badge: NSColor? = (statusIndicator != "" && statusIndicator != "none") ? .systemOrange : (latestVersion != nil ? weekColor : nil)
        b.image = icon(iconStyle, session: a.p5?.pct, week: a.p7?.pct, badge: badge, phase: wavePhase)
        b.imagePosition = .imageLeading
        var attrs: [NSAttributedString.Key: Any] = [.font: NSFont.monospacedDigitSystemFont(ofSize: 13, weight: .regular)]
        if max(a.p5?.pct ?? 0, a.p7?.pct ?? 0) >= 90 { attrs[.foregroundColor] = NSColor.systemRed }
        let text: String
        if a.p5 == nil && a.p7 == nil && a.status != nil && !a.loading { text = "Claude ⚠︎" }
        else {
            let s5 = a.p5?.pct.map { "\(Int($0.rounded()))%" } ?? "–"
            let s7 = a.p7?.pct.map { "\(Int($0.rounded()))%" } ?? "–"
            switch defaults.string(forKey: "textFormat") ?? "pct" {
            case "none": text = ""
            case "named": text = "5h \(s5) · " + T("7j", "7d") + " \(s7)"
            case "countdown": text = a.p5?.reset.map { "\(s5) · " + duration($0.timeIntervalSinceNow / 60) } ?? "\(s5) · \(s7)"
            case "remaining": text = a.p5?.pct.map { String(format: T("%d%% restant", "%d%% left"), Int((100 - $0).rounded())) } ?? s5
            default: text = "\(s5) · \(s7)"
            }
        }
        widgetPanel?.contentView?.needsDisplay = true
        statsWindow?.contentView?.needsDisplay = true
        b.attributedTitle = NSAttributedString(string: text.isEmpty ? "" : " " + text, attributes: attrs)
        b.toolTip = "Claude — 5 h : \(pctText(a.p5))" + T(", semaine : ", ", week: ") + pctText(a.p7)
    }

    func render() {
        setButton()
        if menuOpen { rebuildMenu() }
    }

    var menuOpen = false
    func menuWillOpen(_ menu: NSMenu) { menuOpen = true; rebuildMenu() }
    func menuDidClose(_ menu: NSMenu) { menuOpen = false }

    func info(_ title: String, color: NSColor = .secondaryLabelColor, size: CGFloat = 12) -> NSMenuItem {
        let it = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        it.attributedTitle = NSAttributedString(string: title, attributes: [.font: NSFont.systemFont(ofSize: size), .foregroundColor: color])
        it.isEnabled = false
        return it
    }

    func action(_ title: String, _ sel: Selector, _ key: String = "", mods: NSEvent.ModifierFlags = .command) -> NSMenuItem {
        let it = NSMenuItem(title: title, action: sel, keyEquivalent: key)
        it.keyEquivalentModifierMask = mods
        it.target = self
        return it
    }

    func rebuildMenu() {
        let a = active!
        menu.removeAllItems()

        // En-tête
        let head = NSMenuItem(title: "", action: nil, keyEquivalent: "")
        let title = NSMutableAttributedString(string: T("Utilisation Claude", "Claude usage"), attributes: [.font: NSFont.systemFont(ofSize: 13, weight: .bold)])
        if accounts.count > 1 {
            title.append(NSAttributedString(string: "   " + displayName(a), attributes: [.font: NSFont.systemFont(ofSize: 11), .foregroundColor: NSColor.secondaryLabelColor]))
        }
        head.attributedTitle = title
        head.isEnabled = false
        menu.addItem(head)
        if let st = statusText {
            let ok = statusIndicator == "none"
            let it = action((ok ? "● " : "▲ ") + st, #selector(openStatus))
            it.attributedTitle = NSAttributedString(string: (ok ? "● " : "▲ ") + st, attributes: [.font: NSFont.systemFont(ofSize: 11), .foregroundColor: ok ? NSColor.systemGreen : NSColor.systemOrange])
            menu.addItem(it)
        }
        if let v = latestVersion {
            let it = action(T("⬆ Version \(v) disponible — installer…", "⬆ Version \(v) available — install…"), #selector(openUpdate))
            it.attributedTitle = NSAttributedString(string: it.title, attributes: [.font: NSFont.systemFont(ofSize: 12, weight: .semibold), .foregroundColor: weekColor])
            menu.addItem(it)
        }
        menu.addItem(.separator())

        five.update(a.p5, long: false, forecast: a.history.forecast(week: false, a.p5))
        week.update(a.p7, long: true, forecast: a.history.forecast(week: true, a.p7))
        let v5 = NSMenuItem(); v5.view = five; menu.addItem(v5)
        let v7 = NSMenuItem(); v7.view = week; menu.addItem(v7)
        for (label, v) in a.extras {
            let bar = BarView(label, color: modelColor, small: true)
            bar.update(Period(pct: v, reset: nil), long: true, forecast: nil)
            let it = NSMenuItem(); it.view = bar; menu.addItem(it)
        }
        if let fi = fableInfo(a) {
            if fi.pct != nil, let p = a.fable {
                let bar = BarView(fi.title, color: fableColor, small: true)
                bar.update(p, long: true, forecast: nil)
                let it = NSMenuItem(); it.view = bar; menu.addItem(it)
            } else {
                menu.addItem(info("●  " + fi.title, color: .labelColor, size: 12))
            }
            fi.lines.forEach { menu.addItem(info("      " + $0, size: 11)) }
        }

        // Autres comptes
        if accounts.count > 1 {
            menu.addItem(.separator())
            menu.addItem(info(T("Autres comptes", "Other accounts"), size: 11))
            for o in accounts where o !== a {
                let it = action("\(displayName(o))    \(pctText(o.p5)) · \(pctText(o.p7))", #selector(selectAccount(_:)))
                it.representedObject = o
                menu.addItem(it)
            }
        }

        // Historique
        historyView.curve = a.history.weekCurve()
        historyView.hours = a.history.busyHours()
        if historyView.hasData {
            menu.addItem(.separator())
            historyView.fit()
            let it = NSMenuItem(); it.view = historyView; menu.addItem(it)
        }

        // Claude Code
        if let c = code, c.messages > 0 {
            menu.addItem(.separator())
            let it = NSMenuItem(title: "", action: nil, keyEquivalent: "")
            it.attributedTitle = NSAttributedString(string: T("Claude Code aujourd'hui", "Claude Code today") + " — " + CodeStats.fmt(c.tokens) + " tokens",
                                                    attributes: [.font: NSFont.systemFont(ofSize: 13, weight: .semibold)])
            it.isEnabled = false
            menu.addItem(it)
            for (name, n) in c.projects { menu.addItem(info("    \(name) — \(CodeStats.fmt(n))", size: 11)) }
        }

        menu.addItem(.separator())
        let f = DateFormatter(); f.locale = appLocale; f.dateFormat = isFrench ? "HH:mm" : "h:mm a"
        let status = a.status ?? a.updated.map { T("Mis à jour à ", "Updated at ") + f.string(from: $0) } ?? ""
        menu.addItem(info(status, color: a.needsLogin ? .systemRed : .secondaryLabelColor, size: 11))
        if a.needsLogin { menu.addItem(action(T("Se connecter à Claude…", "Sign in to Claude…"), #selector(openLoginActive))) }
        menu.addItem(action(T("Statistiques…", "Statistics…"), #selector(showStats)))
        menu.addItem(action(T("Copier mon usage (image)", "Copy my usage (image)"), #selector(copyUsage)))
        menu.addItem(action(T("Nouvelle conversation", "New chat"), #selector(newChat), flag("hotkey", true) ? "c" : "", mods: [.control, .option, .command]))
        menu.addItem(action(T("Actualiser", "Refresh"), #selector(refreshEverything), "r"))
        menu.addItem(action(T("Rechercher les mises à jour…", "Check for updates…") + "   v" + appVersion, #selector(checkUpdateNow)))
        menu.addItem(action(T("Ouvrir les réglages d'utilisation…", "Open usage settings…"), #selector(openUsage)))
        menu.addItem(action(T("Copier le diagnostic", "Copy diagnostics"), #selector(copyDiag)))
        menu.addItem(.separator())

        // Comptes
        let accItem = NSMenuItem(title: T("Comptes", "Accounts"), action: nil, keyEquivalent: "")
        let accMenu = NSMenu()
        for o in accounts {
            let it = action(displayName(o), #selector(selectAccount(_:)))
            it.representedObject = o
            it.state = o === a ? .on : .off
            accMenu.addItem(it)
        }
        accMenu.addItem(.separator())
        let add = action(T("Ajouter un compte…", "Add an account…"), #selector(addAccount))
        if #available(macOS 14.0, *) {} else { add.isEnabled = false; add.toolTip = T("Nécessite macOS 14", "Requires macOS 14") }
        accMenu.addItem(add)
        accMenu.addItem(action(T("Se déconnecter de ", "Sign out of ") + displayName(a), #selector(logoutActive)))
        if accounts.count > 1 { accMenu.addItem(action(T("Retirer ", "Remove ") + displayName(a), #selector(removeActive))) }
        accItem.submenu = accMenu
        menu.addItem(accItem)

        // Options
        let optItem = NSMenuItem(title: T("Options", "Options"), action: nil, keyEquivalent: "")
        let opt = NSMenu()
        let login = action(T("Ouvrir au démarrage du Mac", "Open at login"), #selector(toggleLogin))
        login.state = FileManager.default.fileExists(atPath: agentPath) ? .on : .off
        let notif = notificationsMenu()
        let hk = action(T("Raccourcis ⌃⌥⌘C (conversation) et ⌃⌥⌘U (menu)", "Shortcuts ⌃⌥⌘C (chat) and ⌃⌥⌘U (menu)"), #selector(toggleHotKey))
        hk.state = flag("hotkey", true) ? .on : .off
        let au = action(T("Mises à jour automatiques", "Automatic updates"), #selector(toggleAutoUpdate))
        au.state = flag("autoUpdate", true) ? .on : .off
        let styleItem = NSMenuItem(title: T("Style de l'icône", "Icon style"), action: nil, keyEquivalent: "")
        let styleMenu = NSMenu()
        for (id, fr, en) in [("rings", "Anneaux", "Rings"), ("pie", "Camembert", "Pie"), ("bars", "Deux barres", "Two bars"),
                             ("water", "Niveau d'eau (animé)", "Water level (animated)"), ("classic", "Compteur de vitesse", "Speedometer")] {
            let it = action(T(fr, en), #selector(chooseStyle(_:)))
            it.representedObject = id
            it.state = iconStyle == id ? .on : .off
            it.image = icon(id, session: 42, week: 18, badge: nil, phase: 0)
            styleMenu.addItem(it)
        }
        styleItem.submenu = styleMenu
        opt.addItem(styleItem)
        opt.addItem(radioMenu(T("Couleurs", "Colors"), themes.map { ($0.0, T($0.1, $0.2)) }, currentTheme, #selector(chooseTheme(_:))))
        opt.addItem(radioMenu(T("Texte à côté de l'icône", "Text next to the icon"),
                              [("pct", "42% · 18%"), ("named", T("5h 42% · 7j 18%", "5h 42% · 7d 18%")), ("countdown", T("42% · temps restant", "42% · time left")),
                               ("remaining", T("58% restant", "58% left")), ("none", T("Icône seule", "Icon only"))],
                              defaults.string(forKey: "textFormat") ?? "pct", #selector(chooseTextFormat(_:))))
        opt.addItem(notif)
        let w = action(T("Mini-widget sur le bureau", "Desktop mini widget"), #selector(toggleWidgetItem))
        w.state = widgetPanel != nil ? .on : .off
        opt.addItem(w)
        opt.addItem(action(T("Revoir l'accueil…", "Show welcome again…"), #selector(showOnboarding)))
        opt.addItem(.separator())
        [login, hk, au].forEach { opt.addItem($0) }
        optItem.submenu = opt
        menu.addItem(optItem)
        menu.addItem(.separator())
        menu.addItem(NSMenuItem(title: T("Quitter Claude Usage", "Quit Claude Usage"), action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q"))
    }

    // MARK: Actions

    @objc func refreshEverything() { refreshAll(); refreshCode(); checkStatus() }
    @objc func newChat() { NSWorkspace.shared.open(URL(string: "https://claude.ai/new")!) }
    @objc func openUsage() { NSWorkspace.shared.open(URL(string: "https://claude.ai/settings/usage")!) }
    @objc func openStatus() { NSWorkspace.shared.open(URL(string: "https://status.claude.com")!) }
    // Le bouton « ⬆ Version disponible » installe directement (téléchargement vérifié).
    @objc func openUpdate() { checkUpdate(manual: true) }
    func openReleasePage() { NSWorkspace.shared.open(URL(string: latestURL ?? "https://github.com/\(repo)/releases/latest")!) }
    @objc func toggleAutoUpdate() { defaults.set(!flag("autoUpdate", true), forKey: "autoUpdate") }
    @objc func toggleNotifications() { defaults.set(!flag("notifications", true), forKey: "notifications") }

    func radioMenu(_ title: String, _ options: [(String, String)], _ current: String, _ sel: Selector) -> NSMenuItem {
        let top = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        let sub = NSMenu()
        for (id, label) in options {
            let it = action(label, sel)
            it.representedObject = id
            it.state = id == current ? .on : .off
            sub.addItem(it)
        }
        top.submenu = sub
        return top
    }

    func notificationsMenu() -> NSMenuItem {
        let top = NSMenuItem(title: T("Notifications", "Notifications"), action: nil, keyEquivalent: "")
        let sub = NSMenu()
        let on = action(T("Activer les notifications", "Enable notifications"), #selector(toggleNotifications))
        on.state = flag("notifications", true) ? .on : .off
        sub.addItem(on)
        sub.addItem(.separator())
        for v in [50, 75, 80, 90, 95] {
            let it = action(String(format: T("Alerte à %d %%", "Alert at %d%%"), v), #selector(toggleThreshold(_:)))
            it.representedObject = v
            it.state = thresholds.contains(v) ? .on : .off
            sub.addItem(it)
        }
        sub.addItem(.separator())
        let low = action(T("Quota bientôt perdu", "Quota about to expire"), #selector(toggleLowAlert))
        low.state = flag("lowAlert", true) ? .on : .off
        sub.addItem(low)
        let sum = action(T("Résumé du lundi", "Monday summary"), #selector(toggleSummary))
        sum.state = flag("weeklySummary", true) ? .on : .off
        sub.addItem(sum)
        sub.addItem(.separator())
        let until = defaults.double(forKey: "dndUntil")
        if Date().timeIntervalSince1970 < until {
            sub.addItem(action(String(format: T("Ne pas déranger jusqu'à %@ — réactiver", "Do not disturb until %@ — turn off"), hm(Date(timeIntervalSince1970: until))), #selector(dndOff)))
        } else {
            sub.addItem(action(T("Ne pas déranger pendant 1 h", "Do not disturb for 1 hour"), #selector(dndHour)))
            sub.addItem(action(T("Ne pas déranger jusqu'à demain", "Do not disturb until tomorrow"), #selector(dndTomorrow)))
        }
        top.submenu = sub
        return top
    }

    @objc func toggleThreshold(_ s: NSMenuItem) {
        guard let v = s.representedObject as? Int else { return }
        var t = thresholds
        if let i = t.firstIndex(of: v) { t.remove(at: i) } else { t.append(v) }
        defaults.set(t.sorted(), forKey: "thresholds")
    }
    @objc func toggleLowAlert() { defaults.set(!flag("lowAlert", true), forKey: "lowAlert") }
    @objc func toggleSummary() { defaults.set(!flag("weeklySummary", true), forKey: "weeklySummary") }
    @objc func dndOff() { defaults.set(0, forKey: "dndUntil") }
    @objc func dndHour() { defaults.set(Date().timeIntervalSince1970 + 3600, forKey: "dndUntil") }
    @objc func dndTomorrow() {
        let t = Calendar.current.date(byAdding: .day, value: 1, to: Calendar.current.startOfDay(for: Date()))!.addingTimeInterval(8 * 3600)
        defaults.set(t.timeIntervalSince1970, forKey: "dndUntil")
    }
    @objc func chooseTheme(_ s: NSMenuItem) {
        guard let id = s.representedObject as? String else { return }
        defaults.set(id, forKey: "theme")
        applyTheme(id)
        render()
    }
    @objc func chooseTextFormat(_ s: NSMenuItem) {
        guard let id = s.representedObject as? String else { return }
        defaults.set(id, forKey: "textFormat")
        setButton()
    }

    // MARK: Fenêtres : statistiques, mini-widget, accueil, image à partager

    var statsWindow: NSWindow?
    var widgetPanel: NSPanel?
    var onboardingWindow: OnboardingWindow?

    @objc func openMenu() { item.button?.performClick(nil) }

    @objc func showStats() {
        if let w = statsWindow { w.makeKeyAndOrderFront(nil); NSApp.activate(ignoringOtherApps: true); return }
        let w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 780, height: 770), styleMask: [.titled, .closable, .resizable, .miniaturizable],
                         backing: .buffered, defer: false)
        w.title = T("Statistiques — Claude Usage", "Statistics — Claude Usage")
        w.appearance = NSAppearance(named: .darkAqua)
        w.isReleasedWhenClosed = false
        w.minSize = NSSize(width: 640, height: 600)
        w.contentView = StatsView(app: self)
        w.center()
        statsWindow = w
        NotificationCenter.default.addObserver(forName: NSWindow.willCloseNotification, object: w, queue: .main) { [weak self] _ in self?.statsWindow = nil }
        NSApp.activate(ignoringOtherApps: true)
        w.makeKeyAndOrderFront(nil)
    }

    @objc func toggleWidgetItem() { setWidget(widgetPanel == nil) }

    func setWidget(_ on: Bool) {
        defaults.set(on, forKey: "widget")
        if on, widgetPanel == nil {
            let p = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 286, height: 64), styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
            p.isFloatingPanel = true
            p.level = .floating
            p.collectionBehavior = [.canJoinAllSpaces, .stationary, .fullScreenAuxiliary]
            p.isMovableByWindowBackground = true
            p.backgroundColor = .clear
            p.isOpaque = false
            p.hasShadow = true
            p.contentView = WidgetView(app: self)
            p.setFrameAutosaveName("ClaudeUsageWidget")
            if !p.setFrameUsingName("ClaudeUsageWidget"), let s = NSScreen.main?.visibleFrame {
                p.setFrameOrigin(NSPoint(x: s.maxX - 310, y: s.maxY - 88))
            }
            p.orderFrontRegardless()
            widgetPanel = p
        } else if !on, let p = widgetPanel {
            p.close()
            widgetPanel = nil
        }
    }

    @objc func showOnboarding() {
        if let w = onboardingWindow { w.makeKeyAndOrderFront(nil); NSApp.activate(ignoringOtherApps: true); return }
        let w = OnboardingWindow(app: self)
        onboardingWindow = w
        NotificationCenter.default.addObserver(forName: NSWindow.willCloseNotification, object: w, queue: .main) { [weak self] _ in
            self?.onboardingWindow = nil
            self?.defaults.set(true, forKey: "onboarded")
        }
        NSApp.activate(ignoringOtherApps: true)
        w.center()
        w.makeKeyAndOrderFront(nil)
    }

    @objc func copyUsage() {
        let img = shareCard(self)
        NSPasteboard.general.clearContents()
        NSPasteboard.general.writeObjects([img])
        toast(T("Image copiée", "Image copied"), T("Colle-la où tu veux (⌘V).", "Paste it anywhere (⌘V)."))
    }

    func setStyleId(_ id: String) {
        defaults.set(id, forKey: "iconStyle")
        updateAnimation()
        setButton()
    }

    var loginItemOn: Bool { FileManager.default.fileExists(atPath: agentPath) }
    @objc func toggleHotKey() { let on = !flag("hotkey", true); defaults.set(on, forKey: "hotkey"); setHotKey(on) }

    @objc func copyDiag() {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString("Claude Usage \(appVersion)\n\(active.lastDiag)", forType: .string)
    }

    @objc func toggleLogin() {
        let fm = FileManager.default
        if fm.fileExists(atPath: agentPath) {
            try? fm.removeItem(atPath: agentPath)
        } else {
            let plist: [String: Any] = ["Label": "com.claudeusage.menubar", "ProgramArguments": ["/usr/bin/open", "-a", Bundle.main.bundlePath], "RunAtLoad": true]
            try? fm.createDirectory(atPath: (agentPath as NSString).deletingLastPathComponent, withIntermediateDirectories: true)
            if let d = try? PropertyListSerialization.data(fromPropertyList: plist, format: .xml, options: 0) {
                try? d.write(to: URL(fileURLWithPath: agentPath))
            }
        }
    }

    // MARK: Connexion

    @objc func openLoginActive() { openLogin(for: active) }

    func openLogin(for a: Account) {
        loginWindow?.close()
        let cfg = WKWebViewConfiguration()
        cfg.websiteDataStore = a.web.configuration.websiteDataStore
        let v = WKWebView(frame: NSRect(x: 0, y: 0, width: 460, height: 680), configuration: cfg)
        v.customUserAgent = safariUA
        v.load(URLRequest(url: URL(string: "https://claude.ai/login")!))
        let w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 460, height: 680), styleMask: [.titled, .closable, .resizable], backing: .buffered, defer: false)
        w.title = T("Connexion à Claude", "Sign in to Claude") + (accounts.count > 1 ? " — " + displayName(a) : "")
        w.contentView = v
        w.isReleasedWhenClosed = false
        w.delegate = self
        w.center()
        loginView = v; loginWindow = w; loginAccount = a
        NSApp.activate(ignoringOtherApps: true)
        w.makeKeyAndOrderFront(nil)
        loginPoll?.invalidate()
        loginPoll = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in self?.checkLogin() }
    }

    func checkLogin() {
        guard let v = loginView, let a = loginAccount, let host = v.url?.host, host.hasSuffix("claude.ai") else { return }
        v.callAsyncJavaScript("const r = await fetch('/api/organizations', { credentials: 'include' }); return r.status;",
                              arguments: [:], in: nil, in: .page) { [weak self] result in
            guard let self = self, case .success(let value) = result, (value as? NSNumber)?.intValue == 200 else { return }
            self.loginWindow?.close()
            a.ready = false
            a.pending = true
            a.loading = false
            a.web.reload()
            self.refresh(a)
        }
    }

    func windowWillClose(_ notification: Notification) {
        guard (notification.object as? NSWindow) === loginWindow else { return }
        loginPoll?.invalidate(); loginPoll = nil
        loginView = nil; loginWindow = nil; loginAccount = nil
    }

    @objc func logoutActive() {
        let a = active!
        let store = a.web.configuration.websiteDataStore
        store.fetchDataRecords(ofTypes: WKWebsiteDataStore.allWebsiteDataTypes()) { records in
            let claude = records.filter { $0.displayName.contains("claude") }
            store.removeData(ofTypes: WKWebsiteDataStore.allWebsiteDataTypes(), for: claude) {
                a.p5 = nil; a.p7 = nil; a.extras = []
                a.needsLogin = true
                a.status = T("Déconnecté", "Signed out")
                a.ready = false
                a.web.reload()
                self.render()
            }
        }
    }

    // Sans menu Édition, ⌘V / ⌘C ne marchent pas dans la fenêtre de connexion.
    func setupEditMenu() {
        let main = NSMenu()
        let appItem = NSMenuItem(); appItem.submenu = NSMenu(); main.addItem(appItem)
        let editItem = NSMenuItem(); main.addItem(editItem)
        let edit = NSMenu(title: T("Édition", "Edit"))
        edit.addItem(withTitle: T("Annuler", "Undo"), action: Selector(("undo:")), keyEquivalent: "z")
        edit.addItem(withTitle: T("Couper", "Cut"), action: #selector(NSText.cut(_:)), keyEquivalent: "x")
        edit.addItem(withTitle: T("Copier", "Copy"), action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        edit.addItem(withTitle: T("Coller", "Paste"), action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        edit.addItem(withTitle: T("Tout sélectionner", "Select All"), action: #selector(NSText.selectAll(_:)), keyEquivalent: "a")
        edit.addItem(withTitle: T("Fermer", "Close"), action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        editItem.submenu = edit
        NSApp.mainMenu = main
    }
}

let app = NSApplication.shared
let delegate = App()
app.delegate = delegate
app.setActivationPolicy(.accessory)
app.run()
