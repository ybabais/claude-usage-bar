# Linux (planned)

Not available yet. The plan, so anyone can pick it up:

- **Tray icon**: StatusNotifierItem / AppIndicator (GNOME needs the *AppIndicator* extension; KDE, Cinnamon, XFCE support it natively).
- **Language**: Python 3 with GTK + `AyatanaAppIndicator3`, or Rust with `ksni` — single file, no build step preferred.
- **Data**:
  1. Claude Code token from `~/.claude/.credentials.json` → `GET https://api.anthropic.com/api/oauth/usage` (header `anthropic-beta: oauth-2025-04-20`).
  2. Otherwise a claude.ai session through WebKitGTK (same JavaScript as the macOS/Windows versions: `/api/organizations` then `/api/organizations/{id}/usage`).
- **Same look**: inner orange ring = 5‑hour session (`#D97757`), outer blue ring = week (`#5B8DEF`); menu with level bars, reset times, refresh, open usage settings, start at login (`~/.config/autostart/`), quit.

Pull requests welcome.
