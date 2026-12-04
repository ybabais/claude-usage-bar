# Claude Usage Bar

**Ton utilisation de Claude d'un coup d'œil — la limite de session de 5 h et la limite hebdomadaire — dans la barre de menus du Mac ou la zone de notification de Windows.**

[🇬🇧 Read in English](README.md)

![Aperçu](docs/preview.svg)

- **Deux anneaux, deux limites** : l'anneau intérieur orange pour la session de 5 h, l'anneau extérieur bleu pour la semaine.
- **Uniquement dans la barre de menus** sur Mac (pas de fenêtre, pas d'icône dans le Dock) et **dans la zone de notification** sur Windows.
- Un clic affiche le détail : pourcentage, barre de niveau et temps restant avant chaque réinitialisation, plus les limites par modèle si ton abonnement en a.
- Mise à jour toutes les 5 minutes, lancement au démarrage, thème clair et sombre.
- Léger et sans dépendance : un seul fichier Swift sur Mac, un seul fichier C# sur Windows, compilés sur ta propre machine.

> **Projet non officiel.** Sans lien avec Anthropic. Il lit les mêmes chiffres que [claude.ai/settings/usage](https://claude.ai/settings/usage) via des adresses non documentées publiquement : il peut cesser de fonctionner si elles changent.

## Plateformes

| Plateforme | État | Emplacement |
| --- | --- | --- |
| macOS 12+ | ✅ | Barre de menus, en haut à droite (⌘ + glisser pour la mettre à côté de la batterie) |
| Windows 10 / 11 | ✅ | Zone de notification, en bas à droite |
| Linux | 🗓️ Prévu | Voir [linux/](linux/README.md) |

## Installation

### macOS

Il faut les outils en ligne de commande d'Apple (l'installateur propose de les installer s'ils manquent).

```bash
git clone https://github.com/ybabais/claude-usage-bar.git
bash claude-usage-bar/macos/install.sh
```

L'app est compilée dans `~/Applications/Claude Usage.app` et lancée au démarrage. Pour placer l'icône à côté de la batterie, maintiens **⌘** et fais-la glisser.

### Windows

1. Télécharge ce dépôt (**Code → Download ZIP**) et décompresse-le.
2. Double-clique sur `windows/Installer.cmd`. Si SmartScreen s'affiche : **Informations complémentaires → Exécuter quand même**.

L'installateur télécharge le SDK WebView2 de Microsoft depuis nuget.org, compile l'app avec le compilateur C# fourni avec Windows, l'installe dans `%LOCALAPPDATA%\ClaudeUsage` et la lance à l'ouverture de session. Si l'icône est cachée derrière la flèche **^**, fais-la glisser dans la barre des tâches. Clic droit → *Afficher le pourcentage dans l'icône* remplace les anneaux par un grand chiffre.

## Connexion

Au premier lancement, une petite fenêtre **« Connexion à Claude »** s'ouvre sur claude.ai : connecte-toi normalement, elle se ferme toute seule. La session est gardée sur ton ordinateur par le moteur web du système (WebKit sur Mac, Edge WebView2 sur Windows), comme dans un navigateur ; rien n'est envoyé ailleurs qu'à claude.ai.

Si [Claude Code](https://docs.claude.com/en/docs/claude-code/overview) est connecté sur la machine, son jeton est utilisé en priorité et aucune connexion n'est demandée.

Sur Mac, préfère la **connexion par e-mail** : Google bloque la connexion depuis les fenêtres web intégrées.

## Fonctionnement

1. **Jeton Claude Code** (s'il existe) : lu dans le Trousseau macOS (`Claude Code-credentials`) ou `~/.claude/.credentials.json`, puis `GET https://api.anthropic.com/api/oauth/usage`.
2. **Session claude.ai** sinon : une vue web invisible sur claude.ai appelle `GET /api/organizations`, puis `GET /api/organizations/{id}/usage`.

Les deux renvoient `five_hour` et `seven_day`, chacun avec un pourcentage `utilization` et une heure `resets_at`.

## Désinstallation

- **macOS** : menu → *Quitter*, puis supprime `~/Applications/Claude Usage.app` et `~/Library/LaunchAgents/com.claudeusage.menubar.plist`.
- **Windows** : clic droit → *Quitter*, puis supprime `%LOCALAPPDATA%\ClaudeUsage` et la valeur `ClaudeUsage` dans `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.

## Contribuer

Les issues et pull requests sont bienvenues — surtout pour la version Linux. Chaque push est compilé sur macOS et Windows par GitHub Actions.

## Licence

[MIT](LICENSE)
