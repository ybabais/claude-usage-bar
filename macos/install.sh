#!/bin/bash
# Compile et installe « Claude Usage » (icône de barre de menus uniquement).
DIR="$(cd "$(dirname "$0")" && pwd)"
APP="$HOME/Applications/Claude Usage.app"
AGENT="$HOME/Library/LaunchAgents/com.claudeusage.menubar.plist"

if ! xcrun --find swiftc >/dev/null 2>&1; then
  echo "→ Il faut les outils de développement d'Apple. Une fenêtre va s'ouvrir : clique sur « Installer »,"
  echo "  puis relance cette même commande une fois l'installation terminée."
  xcode-select --install 2>/dev/null
  exit 1
fi

echo "→ Compilation…"
pkill -x ClaudeUsage 2>/dev/null
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$DIR/Info.plist" "$APP/Contents/Info.plist"
cp "$DIR/../assets/AppIcon.icns" "$APP/Contents/Resources/AppIcon.icns" 2>/dev/null
cp -R "$DIR/../i18n" "$APP/Contents/Resources/i18n" 2>/dev/null
if ! xcrun swiftc -O "$DIR/main.swift" -o "$APP/Contents/MacOS/ClaudeUsage" -framework AppKit -framework WebKit -framework UserNotifications -framework Carbon; then
  echo "✗ La compilation a échoué (voir ci-dessus)."; exit 1
fi
codesign --force --sign - "$APP" >/dev/null 2>&1

echo "→ Lancement au démarrage du Mac activé"
mkdir -p "$HOME/Library/LaunchAgents"
cat > "$AGENT" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>Label</key><string>com.claudeusage.menubar</string>
  <key>ProgramArguments</key><array><string>/usr/bin/open</string><string>-a</string><string>$APP</string></array>
  <key>RunAtLoad</key><true/>
</dict></plist>
EOF

open "$APP"
echo "✓ Claude Usage est dans ta barre de menus (en haut à droite)."
echo "  Pour la placer à côté de la batterie : maintiens ⌘ et fais-la glisser."

echo "  Si tu n'es pas encore connecté, une fenêtre « Connexion à Claude » s'ouvre :"
echo "  connecte-toi avec ton e-mail, elle se fermera toute seule."
