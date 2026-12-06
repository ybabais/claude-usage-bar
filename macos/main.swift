// Claude Usage — icône de barre de menus (macOS) affichant l'utilisation Claude
// sur 5 h et sur la semaine. Pas de fenêtre, pas d'icône dans le Dock.
import AppKit
import WebKit

// Lit l'utilisation via la session claude.ai (cookies du navigateur intégré, comme sur claude.ai/settings/usage).
let usageJS = #"""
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
const o = await fetch('/api/organizations', { credentials: 'include' });
if (!o.ok) return JSON.stringify({ status: o.status });
const orgs = (await o.json()) || [];
const isChat = (x) => (x.capabilities || []).includes('chat');
const ordered = orgs.filter(isChat).concat(orgs.filter(x => !isChat(x)));
const diag = { orgs: orgs.map(x => ({ capabilities: x.capabilities || [] })), tried: [] };
let first = null;
for (const org of ordered) {
  const r = await fetch('/api/organizations/' + org.uuid + '/usage', { credentials: 'include' });
  let body = null;
  try { body = norm(await r.json()); } catch (e) {}
  diag.tried.push({ status: r.status, body: body });
  if (r.ok && body && (body.five_hour || body.seven_day)) return JSON.stringify({ status: 200, body: body, diag: diag });
  if (!first) first = { status: r.status, body: body };
}
return JSON.stringify({ status: first ? first.status : 404, body: first ? first.body : null, diag: diag });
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
    if raw.isEmpty {
        raw = (try? String(contentsOfFile: NSHomeDirectory() + "/.claude/.credentials.json", encoding: .utf8)) ?? ""
    }
    guard let d = raw.trimmingCharacters(in: .whitespacesAndNewlines).data(using: .utf8),
          let j = try? JSONSerialization.jsonObject(with: d) as? [String: Any],
          let o = j["claudeAiOauth"] as? [String: Any],
          let t = o["accessToken"] as? String, !t.isEmpty else { return nil }
    return t
}

// Couleur propre à chaque limite : orange Claude pour la session, bleu pour la semaine.
let sessionColor = NSColor(srgbRed: 0.851, green: 0.467, blue: 0.341, alpha: 1)   // #D97757
let weekColor = NSColor(srgbRed: 0.357, green: 0.553, blue: 0.937, alpha: 1)      // #5B8DEF

func valueColor(_ p: Double) -> NSColor {
    p >= 90 ? .systemRed : p >= 70 ? .systemOrange : .labelColor
}

func resetText(_ d: Date?, long: Bool) -> String {
    guard let d = d else { return " " }
    let s = d.timeIntervalSinceNow
    if s <= 0 { return "Réinitialisé" }
    let h = Int(s) / 3600, m = (Int(s) % 3600) / 60
    if !long || h < 24 { return "Réinitialisation dans " + (h > 0 ? "\(h) h " : "") + "\(m) min" }
    let f = DateFormatter()
    f.locale = Locale(identifier: "fr_FR")
    f.dateFormat = "EEEE HH:mm"
    return "Réinitialisation " + f.string(from: d)
}

// MARK: - Ligne avec barre de niveau (dans le menu)

final class BarView: NSView {
    private let title = NSTextField(labelWithString: "")
    private let value = NSTextField(labelWithString: "–")
    private let sub = NSTextField(labelWithString: " ")
    private var fraction: CGFloat = 0
    private let tint: NSColor

    override var isFlipped: Bool { true }

    init(_ t: String, color: NSColor) {
        tint = color
        super.init(frame: NSRect(x: 0, y: 0, width: 280, height: 58))
        title.stringValue = t
        title.font = .systemFont(ofSize: 13, weight: .semibold)
        value.font = .monospacedDigitSystemFont(ofSize: 13, weight: .semibold)
        value.alignment = .right
        sub.font = .systemFont(ofSize: 11)
        sub.textColor = .secondaryLabelColor
        title.frame = NSRect(x: 28, y: 5, width: 156, height: 17)
        value.frame = NSRect(x: 184, y: 5, width: 82, height: 17)
        sub.frame = NSRect(x: 14, y: 36, width: 252, height: 15)
        for v in [title, value, sub] { addSubview(v) }
    }
    required init?(coder: NSCoder) { fatalError() }

    func update(_ p: Period?, long: Bool) {
        if let p = p, let v = p.pct {
            value.stringValue = "\(Int(v.rounded())) %"
            fraction = CGFloat(max(0, min(100, v)) / 100)
            value.textColor = valueColor(v)
            sub.stringValue = resetText(p.reset, long: long)
        } else {
            value.stringValue = "–"
            fraction = 0
            sub.stringValue = "Pas de donnée"
        }
        needsDisplay = true
    }

    override func draw(_ dirtyRect: NSRect) {
        // Pastille de couleur devant le titre (même couleur que dans le cercle).
        tint.setFill()
        NSBezierPath(ovalIn: NSRect(x: 14, y: 9, width: 9, height: 9)).fill()
        let track = NSRect(x: 14, y: 26, width: bounds.width - 28, height: 6)
        NSColor.tertiaryLabelColor.withAlphaComponent(0.3).setFill()
        NSBezierPath(roundedRect: track, xRadius: 3, yRadius: 3).fill()
        if fraction > 0 {
            var f = track
            f.size.width = max(6, track.width * fraction)
            tint.setFill()
            NSBezierPath(roundedRect: f, xRadius: 3, yRadius: 3).fill()
        }
    }
}

// MARK: - App

final class App: NSObject, NSApplicationDelegate, NSMenuDelegate, WKNavigationDelegate, NSWindowDelegate {
    var web: WKWebView!
    var webReady = false
    var pendingWeb = false
    var loginWindow: NSWindow?
    var loginView: WKWebView?
    var loginPoll: Timer?
    var autoLoginShown = false
    var lastDiag = "(aucune réponse reçue pour l'instant)"
    let logoutItem = NSMenuItem(title: "Se déconnecter de claude.ai", action: #selector(logout), keyEquivalent: "")

    let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
    let menu = NSMenu()
    let five = BarView("Session (5 h)", color: sessionColor)
    let week = BarView("Semaine", color: weekColor)
    let statusLine = NSMenuItem(title: "Chargement…", action: nil, keyEquivalent: "")
    let helpItem = NSMenuItem(title: "Se connecter à Claude…", action: #selector(openLogin), keyEquivalent: "")
    let loginItem = NSMenuItem(title: "Ouvrir au démarrage du Mac", action: #selector(toggleLogin), keyEquivalent: "")
    var extras: [(key: String, label: String, item: NSMenuItem)] = [
        ("seven_day_opus", "Opus · semaine", NSMenuItem()),
        ("seven_day_sonnet", "Sonnet · semaine", NSMenuItem()),
        ("extra_usage", "Usage supplémentaire", NSMenuItem()),
    ]
    var p5: Period?, p7: Period?
    var loading = false
    var timers: [Timer] = []

    let agentPath = NSHomeDirectory() + "/Library/LaunchAgents/com.claudeusage.menubar.plist"

    func applicationDidFinishLaunching(_ n: Notification) {
        setButton(text: "–", pct: nil)
        setupEditMenu()

        // Navigateur invisible, connecté à claude.ai, qui sert à lire l'utilisation.
        let cfg = WKWebViewConfiguration()
        cfg.websiteDataStore = .default()
        web = WKWebView(frame: NSRect(x: 0, y: 0, width: 800, height: 600), configuration: cfg)
        web.customUserAgent = safariUA
        web.navigationDelegate = self
        web.load(URLRequest(url: URL(string: "https://claude.ai/settings/usage")!))

        let v5 = NSMenuItem(); v5.view = five
        let v7 = NSMenuItem(); v7.view = week
        menu.addItem(v5)
        menu.addItem(v7)
        for e in extras { e.item.isEnabled = false; e.item.isHidden = true; menu.addItem(e.item) }
        menu.addItem(.separator())
        statusLine.isEnabled = false
        menu.addItem(statusLine)
        helpItem.target = self; helpItem.isHidden = true
        menu.addItem(helpItem)
        let r = NSMenuItem(title: "Actualiser", action: #selector(refresh), keyEquivalent: "r"); r.target = self
        menu.addItem(r)
        let o = NSMenuItem(title: "Ouvrir les réglages d'utilisation…", action: #selector(openUsage), keyEquivalent: ""); o.target = self
        menu.addItem(o)
        let d = NSMenuItem(title: "Copier le diagnostic", action: #selector(copyDiag), keyEquivalent: ""); d.target = self
        menu.addItem(d)
        menu.addItem(.separator())
        loginItem.target = self
        menu.addItem(loginItem)
        logoutItem.target = self
        menu.addItem(logoutItem)
        let q = NSMenuItem(title: "Quitter Claude Usage", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        menu.addItem(q)
        menu.delegate = self
        item.menu = menu

        // Premier lancement (installé depuis le .dmg) : lancement au démarrage activé par défaut.
        if !UserDefaults.standard.bool(forKey: "didSetupLoginItem") {
            UserDefaults.standard.set(true, forKey: "didSetupLoginItem")
            if !FileManager.default.fileExists(atPath: agentPath) { toggleLogin() }
        }

        refresh()
        timers.append(Timer.scheduledTimer(withTimeInterval: 300, repeats: true) { [weak self] _ in self?.refresh() })
        timers.append(Timer.scheduledTimer(withTimeInterval: 60, repeats: true) { [weak self] _ in self?.render() })
    }

    func menuWillOpen(_ menu: NSMenu) {
        loginItem.state = FileManager.default.fileExists(atPath: agentPath) ? .on : .off
        render()
    }

    // Double jauge : anneau extérieur = semaine (bleu), anneau intérieur = session 5 h (orange).
    // Le fond des anneaux est redessiné selon le thème clair/sombre de la barre de menus.
    func rings(session: Double?, week: Double?) -> NSImage {
        // 20 pt : la taille maximale qui tient proprement dans la barre de menus.
        let img = NSImage(size: NSSize(width: 20, height: 20), flipped: false) { rect in
            let c = NSPoint(x: rect.midX, y: rect.midY)
            let w: CGFloat = 2.8
            func ring(_ r: CGFloat, _ pct: Double?, _ color: NSColor) {
                let bg = NSBezierPath(); bg.appendArc(withCenter: c, radius: r, startAngle: 0, endAngle: 360)
                bg.lineWidth = w; NSColor.secondaryLabelColor.withAlphaComponent(0.35).setStroke(); bg.stroke()
                guard let p = pct else { return }
                let f = CGFloat(max(0.04, min(1, p / 100)))
                let fg = NSBezierPath(); fg.appendArc(withCenter: c, radius: r, startAngle: 90, endAngle: 90 - 360 * f, clockwise: true)
                fg.lineWidth = w; fg.lineCapStyle = .round; color.setStroke(); fg.stroke()
            }
            ring(8.4, week, weekColor)
            ring(4.0, session, sessionColor)
            return true
        }
        img.isTemplate = false
        return img
    }

    func setButton(text: String, pct: Double?, alert: Bool = false) {
        guard let b = item.button else { return }
        b.image = rings(session: pct, week: p7?.pct)
        b.imagePosition = .imageLeading
        var attrs: [NSAttributedString.Key: Any] = [.font: NSFont.monospacedDigitSystemFont(ofSize: 13, weight: .regular)]
        if alert { attrs[.foregroundColor] = NSColor.systemRed }
        b.attributedTitle = NSAttributedString(string: " " + text, attributes: attrs)
    }

    func render() {
        five.update(p5, long: false)
        week.update(p7, long: true)
        let a = p5?.pct.map { "\(Int($0.rounded()))%" } ?? "–"
        let b = p7?.pct.map { "\(Int($0.rounded()))%" } ?? "–"
        setButton(text: "\(a) · \(b)", pct: p5?.pct, alert: max(p5?.pct ?? 0, p7?.pct ?? 0) >= 90)
        item.button?.toolTip = "Claude — session 5 h : \(a), semaine : \(b)"
    }

    func show(error: String, needsSetup: Bool = false) {
        statusLine.title = error
        helpItem.isHidden = !needsSetup
        if p5 == nil && p7 == nil { setButton(text: "Claude ⚠︎", pct: nil) }
    }

    @objc func refresh() {
        if loading { return }
        loading = true
        statusLine.title = "Actualisation…"
        DispatchQueue.main.asyncAfter(deadline: .now() + 40) { [weak self] in
            if self?.loading == true { self?.loading = false; self?.pendingWeb = false; self?.show(error: "Pas de réponse, nouvel essai dans 5 min") }
        }
        DispatchQueue.global(qos: .utility).async {
            guard let token = readToken() else {
                DispatchQueue.main.async { self.fetchWeb() }   // pas de Claude Code : on passe par claude.ai
                return
            }
            var req = URLRequest(url: URL(string: "https://api.anthropic.com/api/oauth/usage")!)
            req.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
            req.setValue("oauth-2025-04-20", forHTTPHeaderField: "anthropic-beta")
            req.setValue("application/json", forHTTPHeaderField: "Accept")
            req.timeoutInterval = 15
            URLSession.shared.dataTask(with: req) { data, resp, _ in
                let code = (resp as? HTTPURLResponse)?.statusCode ?? 0
                let json = data.flatMap { try? JSONSerialization.jsonObject(with: $0) as? [String: Any] }
                DispatchQueue.main.async {
                    if code == 401 || code == 403 { self.fetchWeb(); return }   // jeton expiré : on tente claude.ai
                    self.loading = false; self.handle(code: code, json: json)
                }
            }.resume()
        }
    }

    // MARK: Session claude.ai

    func fetchWeb() {
        guard webReady else { pendingWeb = true; return }
        pendingWeb = false
        web.callAsyncJavaScript(usageJS, arguments: [:], in: nil, in: .page) { [weak self] result in
            guard let self = self else { return }
            self.loading = false
            guard case .success(let value) = result, let s = value as? String,
                  let d = s.data(using: .utf8),
                  let obj = try? JSONSerialization.jsonObject(with: d) as? [String: Any] else {
                self.show(error: "Lecture impossible, nouvel essai dans 5 min"); return
            }
            self.lastDiag = s
            let status = (obj["status"] as? NSNumber)?.intValue ?? 0
            if status == 401 || status == 403 {
                self.show(error: "Non connecté à ton compte Claude", needsSetup: true)
                if !self.autoLoginShown { self.autoLoginShown = true; self.openLogin() }   // 1re fois : on ouvre directement la connexion
            } else {
                self.handle(code: status, json: obj["body"] as? [String: Any])
            }
        }
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        if webView === web {
            webReady = true
            if pendingWeb { fetchWeb() }
        }
    }

    func webView(_ webView: WKWebView, didFail navigation: WKNavigation!, withError error: Error) {
        if webView === web, pendingWeb { pendingWeb = false; loading = false; show(error: "Pas de connexion Internet") }
    }

    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: Error) {
        if webView === web, pendingWeb { pendingWeb = false; loading = false; show(error: "Pas de connexion Internet") }
    }

    // Petite fenêtre de connexion à claude.ai ; elle se ferme seule une fois connecté.
    @objc func openLogin() {
        if let w = loginWindow { NSApp.activate(ignoringOtherApps: true); w.makeKeyAndOrderFront(nil); return }
        let cfg = WKWebViewConfiguration()
        cfg.websiteDataStore = .default()
        let v = WKWebView(frame: NSRect(x: 0, y: 0, width: 460, height: 680), configuration: cfg)
        v.customUserAgent = safariUA
        v.load(URLRequest(url: URL(string: "https://claude.ai/login")!))
        let w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 460, height: 680),
                         styleMask: [.titled, .closable, .resizable], backing: .buffered, defer: false)
        w.title = "Connexion à Claude"
        w.contentView = v
        w.isReleasedWhenClosed = false
        w.delegate = self
        w.center()
        loginView = v; loginWindow = w
        NSApp.activate(ignoringOtherApps: true)
        w.makeKeyAndOrderFront(nil)
        loginPoll?.invalidate()
        loginPoll = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in self?.checkLogin() }
    }

    func checkLogin() {
        guard let v = loginView, let host = v.url?.host, host.hasSuffix("claude.ai") else { return }
        v.callAsyncJavaScript("const r = await fetch('/api/organizations', { credentials: 'include' }); return r.status;",
                              arguments: [:], in: nil, in: .page) { [weak self] result in
            guard let self = self, case .success(let value) = result,
                  (value as? NSNumber)?.intValue == 200 else { return }
            self.loginWindow?.close()
            self.webReady = false
            self.web.reload()
            self.loading = false
            self.refresh()
        }
    }

    func windowWillClose(_ notification: Notification) {
        guard (notification.object as? NSWindow) === loginWindow else { return }
        loginPoll?.invalidate(); loginPoll = nil
        loginView = nil; loginWindow = nil
    }

    @objc func logout() {
        let store = WKWebsiteDataStore.default()
        store.fetchDataRecords(ofTypes: WKWebsiteDataStore.allWebsiteDataTypes()) { records in
            let claude = records.filter { $0.displayName.contains("claude") }
            store.removeData(ofTypes: WKWebsiteDataStore.allWebsiteDataTypes(), for: claude) {
                self.p5 = nil; self.p7 = nil
                self.render()
                self.webReady = false
                self.web.reload()
                self.show(error: "Déconnecté", needsSetup: true)
            }
        }
    }

    // Sans menu Édition, ⌘V / ⌘C ne marchent pas dans la fenêtre de connexion.
    func setupEditMenu() {
        let main = NSMenu()
        let appItem = NSMenuItem(); appItem.submenu = NSMenu(); main.addItem(appItem)
        let editItem = NSMenuItem(); main.addItem(editItem)
        let edit = NSMenu(title: "Édition")
        edit.addItem(withTitle: "Annuler", action: Selector(("undo:")), keyEquivalent: "z")
        edit.addItem(withTitle: "Couper", action: #selector(NSText.cut(_:)), keyEquivalent: "x")
        edit.addItem(withTitle: "Copier", action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        edit.addItem(withTitle: "Coller", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        edit.addItem(withTitle: "Tout sélectionner", action: #selector(NSText.selectAll(_:)), keyEquivalent: "a")
        edit.addItem(withTitle: "Fermer", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        editItem.submenu = edit
        NSApp.mainMenu = main
    }

    func handle(code: Int, json: [String: Any]?) {
        switch code {
        case 200:
            guard let j = json else { show(error: "Réponse illisible"); return }
            p5 = period(j["five_hour"])
            p7 = period(j["seven_day"])
            for e in extras {
                var pct: Double? = period(j[e.key])?.pct
                if e.key == "extra_usage", let x = j[e.key] as? [String: Any], (x["is_enabled"] as? Bool) != true { pct = nil }
                if let p = pct { e.item.title = "\(e.label) : \(Int(p.rounded())) %" }
                e.item.isHidden = pct == nil
            }
            helpItem.isHidden = true
            let f = DateFormatter(); f.locale = Locale(identifier: "fr_FR"); f.dateFormat = "HH:mm"
            statusLine.title = "Mis à jour à \(f.string(from: Date()))"
            if p5 == nil && p7 == nil { statusLine.title = "Aucune limite pour ce compte (offre gratuite ?)" }
            render()
        case 401, 403:
            show(error: "Non connecté à ton compte Claude", needsSetup: true)
        case 429:
            show(error: "Trop de requêtes, nouvel essai dans 5 min")
        case 0:
            show(error: "Pas de connexion Internet")
        default:
            show(error: "Erreur \(code)")
        }
    }

    @objc func copyDiag() {
        let v = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "?"
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString("Claude Usage \(v)\n\(lastDiag)", forType: .string)
    }

    @objc func openUsage() { NSWorkspace.shared.open(URL(string: "https://claude.ai/settings/usage")!) }

    @objc func toggleLogin() {
        let fm = FileManager.default
        if fm.fileExists(atPath: agentPath) {
            try? fm.removeItem(atPath: agentPath)
        } else {
            let plist: [String: Any] = [
                "Label": "com.claudeusage.menubar",
                "ProgramArguments": ["/usr/bin/open", "-a", Bundle.main.bundlePath],
                "RunAtLoad": true,
            ]
            try? fm.createDirectory(atPath: (agentPath as NSString).deletingLastPathComponent, withIntermediateDirectories: true)
            if let d = try? PropertyListSerialization.data(fromPropertyList: plist, format: .xml, options: 0) {
                try? d.write(to: URL(fileURLWithPath: agentPath))
            }
        }
        loginItem.state = fm.fileExists(atPath: agentPath) ? .on : .off
    }
}

let app = NSApplication.shared
let delegate = App()
app.delegate = delegate
app.setActivationPolicy(.accessory)
app.run()
