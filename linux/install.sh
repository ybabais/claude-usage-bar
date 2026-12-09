#!/bin/bash
# Installe « Claude Usage » pour l'utilisateur courant (sans droits root).
# Debian/Ubuntu : préfère le paquet .deb des Releases, qui installe aussi les dépendances.
set -e
DIR="$(cd "$(dirname "$0")" && pwd)"
APPDIR="$HOME/.local/share/claude-usage-bar/app"
BIN="$HOME/.local/bin/claude-usage-bar"

PY=""
for p in /usr/bin/python3 /usr/bin/python3.*[0-9]; do [ -x "$p" ] && "$p" -c 'import gi' 2>/dev/null && PY="$p" && break; done
if [ -z "$PY" ] || ! "$PY" -c 'import gi; gi.require_version("Gtk","3.0"); from gi.repository import Gtk' 2>/dev/null \
   || ! "$PY" -c 'import gi
try:
    gi.require_version("AyatanaAppIndicator3","0.1")
except ValueError:
    gi.require_version("AppIndicator3","0.1")
try:
    gi.require_version("WebKit2","4.1")
except ValueError:
    gi.require_version("WebKit2","4.0")' 2>/dev/null; then
  echo "→ Il manque des dépendances. Sur Debian/Ubuntu :"
  echo "  sudo apt install python3-gi python3-gi-cairo gir1.2-gtk-3.0 gir1.2-ayatanaappindicator3-0.1 gir1.2-webkit2-4.1 gir1.2-notify-0.7"
  echo "  Sur Fedora : sudo dnf install python3-gobject gtk3 libayatana-appindicator-gtk3 webkit2gtk4.1 libnotify"
  echo "  Sur Arch : sudo pacman -S python-gobject gtk3 libayatana-appindicator webkit2gtk-4.1 libnotify"
  echo "  GNOME : installe aussi l'extension « AppIndicator and KStatusNotifierItem Support »."
  exit 1
fi

mkdir -p "$APPDIR" "$(dirname "$BIN")" "$HOME/.local/share/applications" "$HOME/.local/share/icons/hicolor/256x256/apps"
cp "$DIR/claude_usage.py" "$APPDIR/claude_usage.py"
mkdir -p "$APPDIR/i18n" && cp "$DIR/../i18n/"*.json "$APPDIR/i18n/" 2>/dev/null || true
cp "$DIR/claude-usage-bar.png" "$HOME/.local/share/icons/hicolor/256x256/apps/claude-usage-bar.png"
sed "s#@APP@#$APPDIR/claude_usage.py#" "$DIR/launcher.sh" > "$BIN"
chmod +x "$BIN"
sed "s#^Exec=.*#Exec=$BIN#" "$DIR/claude-usage-bar.desktop" > "$HOME/.local/share/applications/claude-usage-bar.desktop"
pkill -f claude_usage.py 2>/dev/null || true
nohup "$BIN" >/dev/null 2>&1 &
echo "✓ Claude Usage est dans la barre du haut. Il se lancera aussi à l'ouverture de session."
