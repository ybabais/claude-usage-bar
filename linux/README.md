# Linux

An indicator for the top bar / system tray (AppIndicator / StatusNotifierItem), written in Python with GTK and WebKitGTK.

## Install

**Debian, Ubuntu, Linux Mint, Pop!_OS…** — download `claude-usage-bar_all.deb` from [Releases](https://github.com/ybabais/claude-usage-bar/releases/latest), then:

```bash
sudo apt install ./claude-usage-bar_all.deb
```

**Other distributions** — install the dependencies, then run the installer from this folder:

| Distribution | Dependencies |
| --- | --- |
| Fedora | `sudo dnf install python3-gobject gtk3 libayatana-appindicator-gtk3 webkit2gtk4.1 libnotify` |
| Arch | `sudo pacman -S python-gobject gtk3 libayatana-appindicator webkit2gtk-4.1 libnotify` |

```bash
bash linux/install.sh
```

**GNOME** hides tray icons by default: install the *AppIndicator and KStatusNotifierItem Support* extension (preinstalled on Ubuntu). KDE, Xfce, Cinnamon, MATE and Budgie show it out of the box.

## Notes

- The indicator shows the rings and `42% · 18%` next to them; click it for the details menu.
- A global shortcut is not included on Linux (it depends on X11/Wayland and the desktop): bind `xdg-open https://claude.ai/new` to a key in your desktop's keyboard settings if you want one.
- Data lives in `~/.local/share/claude-usage-bar` and settings in `~/.config/claude-usage-bar`.
