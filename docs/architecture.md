# SkillHub architecture

SkillHub is a single .NET 8 Windows process: a WinForms window hosting WebView2, a tray icon, a loopback REST API, a named-pipe MCP server and a file watcher, all around one sync engine. There is no database: skills, the ledger, history, backups and project records are plain files under `~/.skillhub`.

```text
 AI tools (Claude, Codex, Gemini, Antigravity; Cursor and Copilot read their folders)
        │  read/write their own folders            │  MCP over stdio
        ▼                                            ▼
 MultiRootFileWatcher ──► SyncEngine ◄── SkillHub.exe mcp-stdio ──named pipe──► McpJsonRpcHandler
   (debounced saves,        │   ▲                                                 (14 tools, prompts,
    ignores *.skillsync-tmp)│   │ transpilers: Canonical · Claude · Gemini · Codex  resources)
                            ▼   │
             ~/.skillhub/skills/<name>/  ← single source of truth (SKILL.md + bundle files)
             ~/.skillhub/.sync-ledger.json, sync-mode.json, history/, conflicts/, trash/, workspaces/
                            ▲
 WinForms + WebView2 window ┘ REST API on 127.0.0.1 (desktop session token) · vanilla ES module UI
```

## Sync engine

- **One queue.** Every change to the library or a tool folder runs through one serialized command queue in `SyncEngine`, so two writers never race. While SkillHub is Inspect-only, that queue refuses writing commands (`ReadOnlyModeException`) and the watcher's sync passes only re-read the tool folders.
- **Ownership ledger.** SkillHub records the hash of every file it writes. It only overwrites or deletes copies that still match that hash; anything else is someone's edit and becomes a review with a diff and a safety backup.
- **Non-destructive transpilers.** One canonical skill becomes Claude frontmatter (with `allowed-tools`), Gemini's single-line description or Codex's short summary. An edit arriving from a tool that cannot express some field is merged onto the canonical skill, so that field survives.
- **Bundles.** Every safe text file in a skill folder (`reference.md`, `scripts/run.py`, `rules/*.md`) travels with the skill. Hidden paths, `node_modules`, virtual environments and binary files are excluded.

## Loop prevention

1. **Pre-registered hash.** Before a temp file is renamed into place, the engine registers its normalized SHA-256 (BOM stripped, CRLF → LF), so the watcher recognizes SkillHub's own write.
2. **Semantic hash.** Formatting-only differences never trigger a write.
3. **Debounce.** The watcher ignores `*.skillsync-tmp` files and coalesces editor saves over 150 ms per skill.

## Projects

`WorkspaceService` writes a project's skill set into its tool folders and keeps a per-project owned-hash ledger in `~/.skillhub/workspaces/<id>.json`. A sync pass compares each desired file with the disk, writes what changed and deletes owned copies that are no longer wanted (unless edited). Project copies can always be regenerated from the library, so they skip the flush-to-disk that canonical writes use, and each folder is checked for reparse points once per pass. A no-change pass over an umbrella with 4,000 copies takes about 2 seconds.

## Repository layout

```text
src/SkillSync.Daemon/   desktop host, REST API (Api/), MCP server (Mcp/), watcher, engine (Core/), UI (wwwroot/)
src/SkillHub.Core/      the engine as a portable net8.0 library
tests/SkillSync.Tests/  xUnit: transpilers, sync safety, loop prevention, HTTP and MCP contracts, Inspect-only mode
tests/SkillSync.Frontend/  headless Chromium harness for the UI
tests/live/             checks against the running app
installer/              Inno Setup script
```

## Build and test

Requirements: .NET 8 SDK; Node.js 22+ with Chrome or Edge for UI tests; Inno Setup 6.7.4 for the installer (set `SKILLHUB_ISCC` if it is not on `PATH`).

```powershell
dotnet test SkillSync.sln                              # engine, transpilers, sync safety, HTTP, MCP
node --test "tests/SkillSync.Frontend/*.test.mjs"      # headless Chromium UI harness
dotnet publish src/SkillSync.Daemon -c Release -o out  # run .\out\SkillHub.exe without installing
.\install.ps1                                          # build the installer, install for this user, verify, launch
```

`build-installer.ps1` produces `dist/SkillHub-Setup.exe` and its SHA-256 checksum. Pass `-SignCommand` (or set `SKILLHUB_SETUP_SIGN_COMMAND`) to sign setup and the uninstaller. The opt-in umbrella benchmark runs with `SKILLHUB_BENCH=1`.
