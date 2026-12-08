# Code signing policy

Claude Usage Bar publishes its installers from this public repository only.

## What gets signed

- `ClaudeUsage-Setup.exe` and the `ClaudeUsage.exe` it installs (Windows), attached to [GitHub Releases](https://github.com/ybabais/claude-usage-bar/releases).

Planned: free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org) (application pending). Until then, Windows releases are unsigned and SmartScreen shows a warning on first run.

## How binaries are built

- Every release binary is built by GitHub Actions ([`.github/workflows/build.yml`](.github/workflows/build.yml)) from the tagged commit of this repository. Nothing is built or uploaded by hand.
- Third‑party components shipped in the installer: Microsoft WebView2 SDK (`Microsoft.Web.WebView2.*.dll`, `WebView2Loader.dll`), downloaded from nuget.org at build time. They are Microsoft‑signed and not re‑signed by this project.

## Team roles

| Role | Who |
| --- | --- |
| Authors (may open pull requests) | Anyone |
| Committers and reviewers | [@ybabais](https://github.com/ybabais) |
| Approvers (approve each signing request) | [@ybabais](https://github.com/ybabais) |

All team members use multi‑factor authentication on GitHub and SignPath.

## Privacy

The app talks only to `claude.ai` (and, if Claude Code is signed in, `api.anthropic.com`) to read the user's own usage. It sends no data to the project or any third party, and has no telemetry.
