# Claude Usage Bar

**See your Claude plan usage at a glance — the 5‑hour session limit and the weekly limit — right in your macOS menu bar or Windows system tray.**

[🇫🇷 Lire en français](README.fr.md)

![Preview](docs/preview.svg)

- **Two rings, two limits**: the inner orange ring is your current 5‑hour session, the outer blue ring is your week.
- **Menu bar only** on macOS (no window, no Dock icon) and **tray only** on Windows.
- Click it for details: percentage, a level bar and the time left before each limit resets, plus per‑model weekly limits when your plan has them.
- Refreshes every 5 minutes, launches at login, follows light and dark mode.
- Tiny and dependency‑free: one Swift file on macOS, one C# file on Windows, both compiled on your own machine.

> **Unofficial project.** Not affiliated with or endorsed by Anthropic. It reads the same numbers as [claude.ai/settings/usage](https://claude.ai/settings/usage) through endpoints that are not publicly documented, so it may stop working if they change.

## Platforms

| Platform | Status | Where it shows |
| --- | --- | --- |
| macOS 12+ | ✅ | Menu bar, top right (⌘‑drag it next to the battery) |
| Windows 10 / 11 | ✅ | System tray, bottom right |
| Linux | 🗓️ Planned | See [linux/](linux/README.md) |

## Install

Download the latest installer from **[Releases](https://github.com/ybabais/claude-usage-bar/releases/latest)**:

- **macOS 12+** (Apple silicon and Intel): `ClaudeUsage-macOS.dmg` — open it and drag **Claude Usage** into **Applications**. Then hold **⌘** and drag the icon in the menu bar to place it next to the battery.
- **Windows 10 / 11**: `ClaudeUsage-Setup.exe` — run it and click through. If the icon is hidden behind the **^** arrow, drag it onto the taskbar. Right‑click → *Show percentage in icon* swaps the rings for a big number.

The app is not signed with a paid certificate, so the system warns you once. On macOS: **System Settings → Privacy & Security → Open Anyway**. On Windows: **More info → Run anyway**.

<details>
<summary>Build from source instead</summary>

**macOS** (needs Apple's command line tools):

```bash
git clone https://github.com/ybabais/claude-usage-bar.git
bash claude-usage-bar/macos/install.sh
```

**Windows**: download the repository (**Code → Download ZIP**), unzip it and double‑click `windows/Installer.cmd`. It compiles the app with the C# compiler that ships with Windows and installs it to `%LOCALAPPDATA%\ClaudeUsage`.

</details>

## Signing in

On first launch a small **“Connexion à Claude”** window opens on claude.ai: sign in as usual and it closes by itself. Your session is stored locally by the system web view (WebKit on macOS, Edge WebView2 on Windows), like in a browser; nothing is sent anywhere except claude.ai.

If [Claude Code](https://docs.claude.com/en/docs/claude-code/overview) is signed in on the machine, its token is used first and no sign‑in window is needed.

On macOS, prefer **email sign‑in**: Google blocks sign‑in from embedded web views.

## How it works

1. **Claude Code token** (if present): read from the macOS Keychain (`Claude Code-credentials`) or `~/.claude/.credentials.json`, then `GET https://api.anthropic.com/api/oauth/usage`.
2. **claude.ai session** otherwise: a hidden web view on claude.ai calls `GET /api/organizations`, then `GET /api/organizations/{id}/usage`.

Both return `five_hour` and `seven_day` objects with a `utilization` percentage and a `resets_at` time.

## Uninstall

- **macOS**: menu → *Quit*, then move **Claude Usage** from Applications to the Trash and delete `~/Library/LaunchAgents/com.claudeusage.menubar.plist`.
- **Windows**: *Settings → Apps → Installed apps → Claude Usage → Uninstall* (or, if you built it yourself, delete `%LOCALAPPDATA%\ClaudeUsage` and the `ClaudeUsage` value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`).

## Contributing

Issues and pull requests are welcome — especially the Linux version and an English translation of the interface (it is in French for now). Every push is compiled on macOS and Windows by GitHub Actions.

## License

[MIT](LICENSE)
