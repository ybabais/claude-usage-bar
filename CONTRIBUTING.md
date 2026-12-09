# Contributing

Issues and pull requests are welcome on [ybabais/claude-usage-bar](https://github.com/ybabais/claude-usage-bar). Every pull request is built on macOS, Windows and Linux by GitHub Actions. The maintainer ([@ybabais](https://github.com/ybabais)) reviews and merges every contribution.

## Maintainer workflow

Development happens in a private repository (`claude-usage-bar-dev`); finished work is published here.

1. Work on `main` in the private repository. To test a build there: **Actions → Build and release → Run workflow** (leave the version empty).
2. To ship a version, bump the number in [`VERSION`](VERSION) (e.g. `1.2.0` → `1.2.1`).
3. **Actions → Publish to the public repository → Run workflow.** It pushes `main` here; this repository then builds the installers and publishes the GitHub Release.
4. Installed apps pick the release up within a few hours, verify its SHA‑256 checksum and update themselves.

If a pull request was merged here in the meantime, pull it into the private repository first (`git pull https://github.com/ybabais/claude-usage-bar.git main`) — the publish workflow refuses to overwrite it.

**One-time setup:** create a fine‑grained token (GitHub → Settings → Developer settings → Fine‑grained tokens) with access to *only* `ybabais/claude-usage-bar` and the permissions **Contents: Read and write** and **Workflows: Read and write**, then add it to the private repository as the Actions secret `PUBLIC_REPO_TOKEN`.
