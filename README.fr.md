# Claude Usage Bar

**Ton utilisation de Claude d'un coup d'œil — la limite de session de 5 h et la limite hebdomadaire — dans la barre de menus du Mac, la zone de notification de Windows ou la barre du haut sous Linux.**

[🇬🇧 Read in English](README.md)

![Aperçu](docs/preview.svg)

- **Deux anneaux, deux limites** : l'anneau intérieur orange pour la session de 5 h, l'anneau extérieur bleu pour la semaine.
- **Prévision** : « À ce rythme, limite atteinte vers 16 h 40 », calculée d'après ton utilisation récente.
- **Notifications intelligentes** : à 80 % et 95 %, et au moment où ta session de 5 h se réinitialise.
- **Historique** : ta semaine sur 7 jours et tes heures les plus chargées.
- **Claude Code aujourd'hui** : tokens utilisés aujourd'hui, par projet, lus en local dans les journaux de Claude Code.
- **Limites par modèle** (Opus, Sonnet) quand ton abonnement en a.
- **Plusieurs comptes** (perso et pro) côte à côte.
- **État de Claude** : un point t'indique quand Claude a un incident.
- **Mises à jour automatiques** depuis GitHub (empreinte vérifiée), **raccourci global** pour une nouvelle conversation (⌃⌥⌘C sur Mac, Ctrl+Alt+Maj+C sur Windows).
- Français et anglais, thème clair et sombre, lancement au démarrage. Pas de fenêtre, ni d'icône dans le Dock ou la barre des tâches.

> **Projet non officiel.** Sans lien avec Anthropic. Il lit les mêmes chiffres que [claude.ai/settings/usage](https://claude.ai/settings/usage) via des adresses non documentées publiquement : il peut cesser de fonctionner si elles changent.

## Plateformes

| Plateforme | État | Emplacement |
| --- | --- | --- |
| macOS 12+ | ✅ | Barre de menus, en haut à droite (⌘ + glisser pour la mettre à côté de la batterie) |
| Windows 10 / 11 | ✅ | Zone de notification, en bas à droite |
| Linux (GNOME, KDE, Xfce, Cinnamon…) | ✅ | Barre du haut / zone de notification (GNOME : extension *AppIndicator* requise) |

## Installation

Télécharge le dernier installateur dans **[Releases](https://github.com/ybabais/claude-usage-bar/releases/latest)** :

- **macOS 12+** (Apple silicon et Intel) : `ClaudeUsage-macOS.dmg` — ouvre-le et glisse **Claude Usage** dans **Applications**. Ensuite, maintiens **⌘** et fais glisser l'icône de la barre de menus à côté de la batterie.
- **Windows 10 / 11** : `ClaudeUsage-Setup.exe` — lance-le et suis l'installation. L'icône reste visible dans la barre des tâches. Clic droit → *Options → Afficher le pourcentage dans l'icône* remplace les anneaux par un grand chiffre.
- **Linux (Debian, Ubuntu, Mint…)** : `claude-usage-bar_all.deb` — `sudo apt install ./claude-usage-bar_all.deb`, puis lance *Claude Usage* depuis tes applications. Autres distributions : voir [linux/](linux/README.md).

L'app n'est pas signée avec un certificat payant : le système prévient une fois. Sur Mac : **Réglages Système → Confidentialité et sécurité → Ouvrir quand même**. Sur Windows : **Informations complémentaires → Exécuter quand même**.

<details>
<summary>Compiler soi-même</summary>

**macOS** (outils en ligne de commande d'Apple requis) :

```bash
git clone https://github.com/ybabais/claude-usage-bar.git
bash claude-usage-bar/macos/install.sh
```

**Windows** : télécharge le dépôt (**Code → Download ZIP**), décompresse-le et double-clique sur `windows/Installer.cmd`. Il compile l'app avec le compilateur C# fourni avec Windows et l'installe dans `%LOCALAPPDATA%\ClaudeUsage`.

</details>

## Connexion

Au premier lancement, une petite fenêtre **« Connexion à Claude »** s'ouvre sur claude.ai : connecte-toi normalement, elle se ferme toute seule. La session est gardée sur ton ordinateur par le moteur web du système (WebKit sur Mac, Edge WebView2 sur Windows), comme dans un navigateur ; rien n'est envoyé ailleurs qu'à claude.ai.

Si [Claude Code](https://docs.claude.com/en/docs/claude-code/overview) est connecté sur la machine, son jeton est utilisé en priorité et aucune connexion n'est demandée.

Sur Mac, préfère la **connexion par e-mail** : Google bloque la connexion depuis les fenêtres web intégrées.

## Fonctionnement

1. **Jeton Claude Code** (s'il existe) : lu dans le Trousseau macOS (`Claude Code-credentials`) ou `~/.claude/.credentials.json`, puis `GET https://api.anthropic.com/api/oauth/usage`.
2. **Session claude.ai** sinon : une vue web invisible sur claude.ai appelle `GET /api/organizations`, puis `GET /api/organizations/{id}/usage`.

Les deux renvoient `five_hour` et `seven_day`, chacun avec un pourcentage `utilization` et une heure `resets_at`.

## Désinstallation

- **macOS** : menu → *Quitter*, puis mets **Claude Usage** à la corbeille depuis Applications et supprime `~/Library/LaunchAgents/com.claudeusage.menubar.plist`.
- **Windows** : *Paramètres → Applications → Applications installées → Claude Usage → Désinstaller* (ou, si tu l'as compilée toi-même, supprime `%LOCALAPPDATA%\ClaudeUsage` et la valeur `ClaudeUsage` dans `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`).

## Contribuer

Les issues et pull requests sont bienvenues — nouvelles traductions, widgets, autres bureaux Linux. Chaque push est compilé sur macOS, Windows et Linux par GitHub Actions.

## Licence

[MIT](LICENSE)
