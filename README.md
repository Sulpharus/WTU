# WTU – Windows Toolbox Ultimate

A portable manager for every Windows tool you need. WTU puts itself in a folder of its own, finds tools by
meaning ("find what fills my disk"), installs them from their official sources and removes them cleanly.

- **One folder:** `Tools\` (portable tools), `Addons\` (your own tools), `Downloads\` (cache) and `Data\` (settings, installed list, catalog cache, search model, logs).
- **Behaves like a real app:** WTU and every portable tool get a Start Menu shortcut, so they show up in Windows search. They're also listed in Settings › Apps with a working Uninstall button, and `wtu` works from Win+R. All of this is per-user, with no admin rights. *Stick mode* skips all of it for USB use.
- **Portable / Non-portable tags:** portable tools run from WTU's folder. Non-portable tools use their official installer, run silently. WTU reads the Settings › Apps entry the installer creates, so it can uninstall the tool later.
- **Few admin prompts:**
  - WTU itself never runs elevated.
  - Per-user installs are preferred.
  - Machine-wide installs wait in Activity and run together behind **one** UAC prompt. The elevated helper re-checks the job file's hash and every installer's hash before running anything.
- **Non-admin mode:** hides every tool and feature that needs admin rights. It switches on automatically for accounts that can't elevate.
- **Smart search:** all-MiniLM-L6-v2 (quantized ONNX, ~23 MB, downloaded on request) runs locally. It's combined with keyword, typo and synonym matching, and falls back to keyword search alone without the model.
- **Verified downloads:** SHA-256 from the manifest or from GitHub's release asset digest.
- **Library:** 90 tools in 12 categories and 45 subcategories, with the top two picks in each. Your addons are pinned on top.
- **Updates:** WTU updates itself from its GitHub releases. The `WTU.exe` asset is digest-verified, then swapped in on restart. It also checks installed tools and addons every 4 hours. Both can be switched off in Settings.

## Build

```powershell
.\publish.ps1            # → dist\WTU.exe (self-contained single file)
```

Debug switches:

| Switch | What it does |
|---|---|
| `--selftest --root <tmp> [--model <dir>] [--offline] [--expect-can-elevate true]` | Runs the self-test against a throw-away root |
| `--snapshot <dir> [--theme dark] [--query "…"]` | Renders every view to PNG |
| `--splash-frames <dir>` | Renders the intro animation frame by frame |
| `--render-icon <dir>` | Regenerates `app.ico` from `Ui/Logo.cs` |
| `--nosplash` | Skips the intro animation |
| `--check-catalog <report.txt> [--ids a,b]` | Resolves every catalog/addon source. The exit code is the number of failures. Honours `GITHUB_TOKEN`. |

## Releasing
Publish with `.\publish.ps1`, then create a GitHub release tagged `vX.Y.Z` that has `dist\WTU.exe` as an asset named exactly `WTU.exe`. Bump `<Version>` in `WTU.csproj` first. Installed copies pick the release up automatically.

## Adding tools

### Catalog
Put a JSON file somewhere WTU can fetch it, e.g. `index.json` in a `wtu-catalog` repo. Add its raw URL under Settings › Catalog sources. The format is the same as [`src/WTU/Catalog/seed.json`](src/WTU/Catalog/seed.json):

```json
{ "schema": 1, "tools": [ {
  "id": "wiztree", "name": "WizTree", "publisher": "Antibody Software",
  "description": "Very fast disk space analyzer…", "category": "Disk & Storage", "subcategory": "Disk space",
  "tags": ["disk usage"], "keywords": ["find big files"],
  "source":  { "type": "github|url|winget", "repo": "owner/repo", "assetPattern": "regex",
               "machineAssetPattern": "regex", "url": "…", "machineUrl": "…", "version": "…", "wingetId": "…" },
  "install": { "kind": "zip|portable-exe|exe-installer|msi|winget|addon",
               "scopes": ["user", "machine"], "silentArgs": { "user": "…", "machine": "…" },
               "launch": "Tool.exe", "runAsAdmin": false, "stopArgs": "--exit" },
  "sha256": "optional for url sources",
  "detect":  { "displayNameRegex": "^Name in Settings › Apps", "path": "%ProgramFiles%\\Tool\\tool.exe" }
} ] }
```

How the badges are derived:
- **Portable:** the install kind is `zip`, `portable-exe` or `addon`.
- **Needs admin:** the tool has no `user` scope, or it sets `runAsAdmin`.

### Your own addons
Any GitHub repo with a `wtu-addon.json` in its root (same fields, most of them optional) can be added under **Addons**. WTU installs the latest release asset that matches `source.assetPattern`, or the source zip when no pattern is given. Updates copy over the addon's folder, so data it keeps next to its exe survives. A running addon is asked to quit first (with `install.stopArgs` if set, otherwise by closing its window) and started again afterwards.

A fresh WTU comes with the Sulpharus apps as addons: [Drawers](https://github.com/Sulpharus/Drawers), [UltiMacro](https://github.com/Sulpharus/UltiMacro), [WebDownloader](https://github.com/Sulpharus/WebDownloader) [Partition Editor](https://github.com/Sulpharus/PartitionEditor) and [App Mover](https://github.com/Sulpharus/AppMover). Remove any of them under **Addons**.

`--selftest --root <tmp> --addons owner/repo,…` installs, updates (while running) and uninstalls each addon for real.

## Licence

[PolyForm Noncommercial 1.0.0](LICENSE): free to use, share and modify for personal, educational and other noncommercial purposes. Commercial use is not covered; ask for permission first.
