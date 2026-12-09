## Download

| | File | |
| --- | --- | --- |
| 🍎 **macOS 12+** (Apple silicon and Intel) | `ClaudeUsage-macOS.dmg` | Open it, drag **Claude Usage** into **Applications**, then open it from Applications |
| 🪟 **Windows 10 / 11** | `ClaudeUsage-Setup.exe` | Run it and click through the installer |

On first launch, a small window opens on claude.ai: sign in and it closes by itself.

### First launch warnings

The app is free and not signed with a paid Apple / Microsoft certificate, so the system warns you once:

- **macOS**: if it says the app “can't be opened” or “could not be verified”, go to **System Settings → Privacy & Security**, scroll down and click **Open Anyway**. (Or in Terminal: `xattr -dr com.apple.quarantine "/Applications/Claude Usage.app"`.)
- **Windows**: if SmartScreen shows “Windows protected your PC”, click **More info → Run anyway**.

The full source code is in this repository, and these files are built from it by GitHub Actions.

---

**FR —** Mac : ouvre le `.dmg`, glisse **Claude Usage** dans **Applications**. Windows : lance `ClaudeUsage-Setup.exe`. Linux : `sudo apt install ./claude-usage-bar_all.deb`. Au premier lancement, connecte-toi à claude.ai dans la petite fenêtre. Si le système bloque l'app : Mac → *Réglages Système → Confidentialité et sécurité → Ouvrir quand même* ; Windows → *Informations complémentaires → Exécuter quand même*.
