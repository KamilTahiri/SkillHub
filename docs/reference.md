# SkillHub reference

The [README](../README.md) is the 30-second version. This page lists what SkillHub does in detail, where it writes, and the MCP tools assistants use.

## First launch: Inspect-only

On a PC without a SkillHub library (no `~/.skillhub/.sync-ledger.json`, no skills in `~/.skillhub/skills`, no project records), the desktop app starts **Inspect-only** and records that in `~/.skillhub/sync-mode.json`:

- It reads every skill in the Claude, Codex and Gemini/Antigravity folders and shows them in the Library, read-only (status *Found in … · read-only*).
- It shows the always-loaded token budget of those skills, skills with the same name but different text in two tools, and skills Codex lists twice (in both `~/.agents/skills` and its old `~/.codex/skills`).
- *What will sync do?* lists the exact effect of **Enable sync**: how many skills are adopted into `~/.skillhub/skills`, how many missing copies are written to which tools, and which tools receive the `00-skillhub-bootstrap` skill. Existing files are never overwritten; differing copies wait for review.
- Until you enable sync, the engine queue, project syncing, imports and MCP connections refuse writes. The REST API answers `409` with `code: "read_only"`, and the six writing MCP tools return an error that points to the app. The eight read-only MCP tools keep working.

Only SkillHub's own state is written in this mode: `sync-mode.json`, UI preferences, caches and the WebView profile. A PC that already has a library stays `active`, and so does the `SkillHub.exe install` command.

## Supported tools and paths

| Tool | Global skills | MCP registration | Project folder |
|---|---|---|---|
| Claude Code, Claude Desktop (Code tab) | `~/.claude/skills`, `~/.claude/commands` | `~/.claude.json`, `claude_desktop_config.json` | `.claude/skills` |
| ChatGPT / OpenAI Codex | `~/.agents/skills` | `~/.codex/config.toml` | `.agents/skills` |
| Gemini CLI | `~/.gemini/skills` | `~/.gemini/settings.json` | `.gemini/skills` |
| Antigravity CLI & IDE | `~/.gemini/config/skills`, `~/.gemini/antigravity/skills` | `~/.gemini/config/mcp_config.json` | `.agents/skills` |
| Cursor | Reads `~/.claude/skills` and `~/.agents/skills` | `~/.cursor/mcp.json` | Reads the Claude / Codex project folders |
| GitHub Copilot | Reads `~/.claude/skills` | Manual: command `SkillHub.exe`, argument `mcp-stdio` | Reads `.claude/skills` |

- **Codex** lists both `~/.agents/skills` and `~/.codex/skills` without merging them, so SkillHub writes only `~/.agents/skills`.
- **Claude Desktop (Microsoft Store)** keeps its data in `%LOCALAPPDATA%\Claude-Data\`. It rewrites its config while running, so *Restart Claude to apply* in Settings › Connections closes Claude, writes and checks the entry, and starts it again. The chat *Skills* screen comes from your claude.ai account: Claude deletes anything else in its local cache, so SkillHub offers upload-ready ZIPs and lists Anthropic's built-in skills read-only.
- **Retired in 2.0**: the Cursor `.mdc`, Copilot, Windsurf, Cline and Roo Code adapters. On upgrade, untouched copies SkillHub had written there move to `~/.skillhub/trash/retired-providers-*`; copies you edited stay and are listed in `~/.skillhub/retired-copies.json` and by the `audit` tool.

## Library

- **My Skills, Active & Synced, Built-in & Templates, System**, with tags, filters, instruction search and a Ctrl+K command palette. Built-ins from OpenAI, Anthropic and Google found on disk are listed read-only and can be copied into your library.
- **Scope**: Global (every chat of every tool), Project-only (only in projects that choose it) or Off. Bulk actions change a whole pack, a tag or a selection.
- **Context budget**: the Library header shows the tokens of skill descriptions every chat receives, by pack, with a warning before tools start dropping descriptions.
- **History**: 30 revisions per skill with diff and restore. **Update inbox** for imported skills whose upstream changed.
- **Library audit and trigger tester**: Skill Doctor on every skill, trigger collisions, missing companion skills and over-long descriptions; *Test triggers* ranks which skills a prompt would load.
- **Skill packs**: export one skill, a selection or a backup as `.skillpack.zip`; import reviews name conflicts and scripts first.
- **Diagnostics**: watched folders, *Verify & Sync All Folders*, conflict backups with compare and restore, and an activity log.

## Projects and umbrellas

- A project gets its own skill set in its `.claude/skills`, `.agents/skills` and `.gemini/skills`. *Keep local* (default in Git repositories) lists the generated folders in `.git/info/exclude`.
- **Highest scope wins.** A Global skill chosen for a project is *Served from Global*: no second copy is written. A skill chosen by both an umbrella and a project inside it is written once, by the umbrella.
- **Umbrella folders** (such as `Games\`) write into every direct subfolder and each child repository's exclude block, never into the umbrella itself, skip hidden and tooling folders, and pick up new subfolders automatically.
- Edits made inside a project are never overwritten. From chat: `inspect_projects` and `configure_project` (with `tags` and `sources` to add whole packs).

## Explore

- Searches the skills.sh directory, curated repositories and any `owner/repo` or link you paste, including `npx skills add owner/repo --skill name`.
- Every row says `1 file (SKILL.md)` or `Bundle · N files`. The preview shows every file and flags scripts; a skill with scripts asks once before import.
- Stays off GitHub's anonymous REST limit: Git `ls-refs` for refs, codeload tarballs for repositories, raw.githubusercontent.com for single files, and on-disk caches (skills.sh answers for 6 hours). Optional sign-in with a token (encrypted with Windows DPAPI, sent only to api.github.com) or `gh auth token`.

## MCP tools

Connected assistants get 14 tools, about 3k tokens of definitions. Every skill is also an MCP prompt and resource.

| Read-only (clients may auto-approve) | Writing |
|---|---|
| `list_skills`, `get_skill`, `list_tags`, `inspect_projects`, `find_community_skills`, `preview_community_skill`, `audit`, `test_skill_trigger` | `save_skill` (updates need `expected_hash`), `delete_skill`, `set_skill_delivery`, `manage_tags`, `configure_project`, `import_skill` |

`import_skill` returns the resolved `revision` with `needs_confirmation` when a skill ships scripts; calling it again with that `revision` imports exactly that commit. The seeded `00-skillhub-bootstrap` skill teaches assistants to use these tools instead of copying files between tools.

## Privacy and local access

- Skills and sync state stay in your user profile. Explore contacts GitHub and skills.sh only when you browse, search or import.
- AI clients use `SkillHub.exe mcp-stdio`, which talks to the current user's named pipe. HTTP MCP is off unless `SKILLHUB_HTTP_MCP_TOKEN` (32+ characters) is set; it is loopback-only and requires a bearer token.
- The local REST API accepts only loopback requests with the desktop session token.
- Every config file SkillHub edits is backed up first. Deleted skills go to `~/.skillhub/trash/`.
- Uninstalling keeps your skills, backups and WebView data. Disconnect clients and turn off login startup in Settings first if you want those removed too.
