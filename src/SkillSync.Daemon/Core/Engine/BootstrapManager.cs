using SkillSync.Daemon.Core.Models;

namespace SkillSync.Daemon.Core.Engine;

public static class BootstrapManager
{
    public static CanonicalSkillModel CreateBootstrapSkillModel(bool continuousLearning = true)
    {
        return new CanonicalSkillModel
        {
            Name = SyncEngine.BootstrapSkillName,
            Title = "SkillHub Bootstrap Protocol",
            Version = "1.11.0",
            SourceCategory = "system",
            OriginProvider = "SkillHub System",
            Description = "Mandatory protocol for creating, reading, updating, tagging, importing, or deleting AI agent skills and rules across all local AI environments (Claude, Gemini/Antigravity, OpenAI Codex, and Cursor) via the SkillHub MCP server.",
            WhenToUse = "ALWAYS activate whenever the user asks to create, update, delete, list, tag or import skills, toggles provider sync, asks to run a library audit or test which skill triggers for a prompt, starts work in a Roblox, Blender or other domain-specific project, or modifies files inside ~/.claude/skills, ~/.gemini/skills, ~/.codex/skills, ~/.agents/skills, or .cursor/rules. Read the full SKILL.md before calling any SkillHub tool.",
            SummaryShort = "Mandatory skill management protocol: use SkillHub MCP tools (list_skills, get_skill, create_skill, update_skill, delete_skill, manage_skill_tags, prepare_skill_import, apply_skill_import) for all skill operations.",
            Tags = ["system", "skillhub", "meta-skill"],
            Targets = new SkillTargetsConfig
            {
                Claude = new ClaudeTargetConfig
                {
                    Enabled = true,
                    AllowedTools =
                    [
                        "mcp__skillhub__list_skills",
                        "mcp__skillhub__get_skill",
                        "mcp__skillhub__create_skill",
                        "mcp__skillhub__update_skill",
                        "mcp__skillhub__delete_skill",
                        "mcp__skillhub__manage_skill_tags",
                        "mcp__skillhub__toggle_skill_provider",
                        "mcp__skillhub__search_community_skills",
                        "mcp__skillhub__browse_community_repo",
                        "mcp__skillhub__preview_community_skill",
                        "mcp__skillhub__prepare_skill_import",
                        "mcp__skillhub__apply_skill_import",
                        "mcp__skillhub__activate_catalog_skill",
                        "mcp__skillhub__clone_catalog_skill",
                        "mcp__skillhub__restore_skill",
                        "mcp__skillhub__get_sync_status",
                        "mcp__skillhub__check_skillhub_update",
                        "mcp__skillhub__set_skillhub_preferences",
                        "mcp__skillhub__propose_skill_improvement",
                        "mcp__skillhub__list_skill_proposals",
                        "mcp__skillhub__apply_skill_proposal",
                        "mcp__skillhub__lint_skill",
                        "mcp__skillhub__lint_library",
                        "mcp__skillhub__get_context_budget",
                        "mcp__skillhub__set_skill_scope",
                        "mcp__skillhub__test_skill_trigger",
                        "mcp__skillhub__list_projects",
                        "mcp__skillhub__set_project_skills",
                        "mcp__skillhub__create_project",
                        "mcp__skillhub__inspect_project_skills",
                        "mcp__skillhub__list_tags",
                        "mcp__skillhub__manage_tags"
                    ]
                },
                Gemini = new GeminiTargetConfig { Enabled = true },
                Codex = new CodexTargetConfig { Enabled = true },
                Cursor = new CursorTargetConfig
                {
                    Enabled = true,
                    Globs = ["**/*"],
                    AlwaysApply = true
                }
            },
            InstructionsMarkdown =
                """
                # SkillHub Universal Skill Management Protocol

                This machine runs **SkillHub**, a centralized Single Source of Truth and multi-provider transpiler that synchronizes AI agent skills across Claude, Google Gemini / Antigravity, OpenAI Codex / ChatGPT, and Cursor.

                ## Mandatory Rules for Skill Operations

                1. **PREFER SKILLHUB MCP TOOLS OVER DIRECT FILE WRITES:**
                   Whenever the user asks you to create, edit, inspect, tag, import, or delete a skill (or a reusable agent rule/workflow), you **MUST** use the `skillhub` MCP server tools:
                   - `list_skills` — Check existing skills (supports `category`: `"user"`, `"synced"`, `"template"`, `"system"`).
                   - `get_skill` — Read the full canonical skill definition (including cross-provider metadata and bundled scripts).
                   - `create_skill` — Create a new skill once in the canonical store; SkillHub automatically transpiles and distributes it to Claude, Gemini, Codex, and Cursor.
                   - `update_skill` — Modify an existing skill without losing provider-specific metadata (`allowed_tools`, `cursor_globs`, `when_to_use`, `summary_short`). Pass the `content_hash` from your last `get_skill` as `expected_hash`; on a conflict another agent changed the skill, so call `get_skill` again, merge, and retry instead of overwriting.
                   - `delete_skill` — Cleanly remove a skill from all providers simultaneously.
                   - `list_tags` — Token-efficient tag audit: tags with counts and slugs, each skill's `{slug, name, scope, source, tags}` and hygiene issues (untagged, near-duplicates, single-use, unused). Never read skill bodies to work on tags.
                   - `manage_tags` — Batch tag edits without resending Markdown: `add`/`remove` on several skills, `rename`, `merge` (`from` → `into`), `delete`. (`manage_skill_tags` remains for single-skill edits, custom tags and undo.)
                   - `toggle_skill_provider` — Enable or disable syncing a skill or built-in template to a specific provider (`claude`, `gemini`, `codex`, `cursor`).
                   - `search_community_skills` — Search the whole ecosystem at once: the `skills.sh` public directory, curated GitHub repositories, repositories the user pinned in Explore, and the offline catalog. Pass `repo` to search inside any GitHub repository, or `source: "skills.sh"` for the directory only.
                   - `browse_community_repo` — List every skill, command, rule and agent in any public GitHub `owner/repo` (indexed on the fly), with its README, license and per-skill companion file counts.
                   - `preview_community_skill` — Read a candidate's full `SKILL.md`, its bundle manifest and script review (and, with `include_files` or `file`, its companion files) before importing.
                   - `prepare_skill_import` — Review a pinned community skill with its origin, license, and files.
                   - `apply_skill_import` — Import the reviewed revision and deploy only to explicitly selected providers. Takes `scope`, `projects` and `tags` like `import_community_skill` (see section 11).
                   - `get_sync_status` — Inspect connected AI providers, skill counts, and recent sync events.

                2. **FINDING SKILLS FOR THE USER'S PROJECT:**
                   When the user asks "are there good skills for my project?" or "check `owner/repo` for useful skills":
                   1. Work out what the project needs (languages, frameworks, tools, recurring tasks) from the conversation and the workspace.
                   2. Call `list_skills` first so you do not recommend something the user already has.
                   3. Search: `search_community_skills` with focused keywords (one call per need, e.g. `"playwright"`, `"stripe webhooks"`), or `browse_community_repo` when the user names a repository. Any public GitHub repository works; it does not need to be curated or pinned.
                   4. Read the two to five most promising results with `preview_community_skill` (use the `repo`, `path` and `git_ref` from the result). Check the instructions, license, companion files and `script_review` before recommending anything.
                   5. Recommend the best fits with a one-line reason each, and import only what the user approves (`prepare_skill_import` then `apply_skill_import`, or `import_community_skill`), placing each import in the same call as section 11 describes.

                3. **DO NOT MANUALLY COPY SKILLS BETWEEN PROVIDERS:**
                   Never run shell commands (`cp`, `Copy-Item`, `rsync`) to copy `SKILL.md` files between `~/.claude/skills/`, `~/.gemini/skills/`, `~/.codex/skills/`, `~/.agents/skills/`, or `.cursor/rules/`. SkillHub handles cross-provider transpilation automatically in real time.

                4. **PRESERVE CROSS-PROVIDER METADATA WHEN AUTHORING SKILLS:**
                   When calling `create_skill` or `update_skill`, always provide:
                   - `name`: Lowercase kebab-case slug (e.g., `api-contract-validator`).
                   - `description`: A **trigger + pointer, never a summary of the rules**. Say what the skill is for and when it must activate. When the body contains mandatory steps or guardrails (`never`, `must`, `only if`), say explicitly that the AI MUST read the full `SKILL.md` before acting, e.g. "Use whenever you commit, push, tag or release. Read the full SKILL.md before running any git command." An agent that only sees a summary acts on it and skips the guardrails; `lint_skill` reports this as `description-summary`.
                   - `when_to_use`: Explicit trigger conditions (SkillHub combines this into a single-line description for Gemini and keeps it separate for Claude).
                   - `summary_short`: A concise (<160 chars) summary optimized for OpenAI Codex's token budget.
                   - `instructions_markdown`: Clean, well-structured Markdown body (without YAML frontmatter fences, as SkillHub generates the frontmatter for each target provider).

                5. **FALLBACK IF MCP TOOLS ARE UNAVAILABLE:**
                   Only if the `skillhub` MCP server is unreachable or not loaded in your current session may you write directly to `~/.skillhub/skills/<name>/SKILL.md` (or your native skills directory). SkillHub's background bi-directional file watcher will ingest and transpile the change automatically.

                6. **SKILLHUB ITSELF:**
                   - "Is SkillHub up to date?" → `check_skillhub_update`. Install only when the user agrees → `apply_skillhub_update` (SkillHub restarts).
                   - "Turn continuous skill learning on/off" → `set_skillhub_preferences` with `continuous_learning`.
                   - Importing a community skill: `import_community_skill` syncs to the detected AI tools by default when the skill ends up Global; pass `scope`, `projects` and `tags` to place it in the same call (section 11). If it reports scripts, show the user the script list with the repository's stars and installs, and only call it again (with the same placement) and `confirm_scripts: true` after the user agrees.

                7. **SCOPE, PROJECTS AND LIBRARY HEALTH:**
                   - Every global skill puts its description into every chat. `get_context_budget` shows that always-loaded cost by pack. Niche packs (a game engine, a 3D tool, one client's stack) belong in **Project-only** scope: `set_skill_scope` with `scope: "project"` and `source: "<owner/repo>"` or `tag`.
                   - "Use the Roblox pack in this repo" → `set_project_skills` with the repository's absolute `path`, the `sources` or `tags` (or `skills`), and `make_project_only: true`. One call can attach several packs (`tags: ["blender", "3d"]`); `mode: "remove"` with the same `tags`/`sources` detaches them. Tags plus sources keep only skills matching both. SkillHub writes them into the project's `.claude/skills`, `.agents/skills`, `.gemini/skills` and `.cursor/rules` and, by default, keeps them out of Git via `.git/info/exclude`. `list_projects` shows what each project has.
                   - "Make this folder a SkillHub project" → `create_project` (idempotent; `create_folder: true` for a new folder). "Which skills are active here?" → `inspect_project_skills` with the folder you work in: it includes skills inherited from a registered parent folder and returns metadata only.
                   - **Working outside a project folder** (started in the user folder, an umbrella parent or another repository) and the user names a project or domain ("the VampireAmongUs game", "my Blender work"): call `list_projects` (optionally with `path`) or `inspect_project_skills` with `project: "<name>"`. Project-only skills are not on disk there, so load the matching ones with `get_skill` before you work.
                   - An umbrella and a project registered in one of its subfolders merge in that subfolder: it receives both skill sets (`shared_with` in `list_projects`), and removing a skill from one never deletes a copy the other still delivers.
                   - One skill can serve many projects: attaching it to a second project never changes the first, edits reach every project that uses it, and removing it from one project leaves the others alone.
                   - "Run a library audit" / "audit my skills" → call `lint_library` right away (collisions, missing companion skills, over-long descriptions, budget); never read skill files for this.
                   - "Test triggers for X" / "which skill would load for X?" → call `test_skill_trigger` with X as `prompt` (`include_project_only: true` inside a project). Each candidate lists its `matched_terms` (the why) and `verdict`; ties mean competing descriptions. Re-run it after changing a description.

                8. **SUGGEST PROJECT-ONLY PROACTIVELY FOR SKILLS ALREADY IN THE LIBRARY (one short sentence, never act without a yes):**
                   - New imports are placed in the import call itself (section 11). **For existing global packs** (a game engine such as Roblox or Unity, a 3D tool such as Blender, game dev, one framework or client stack), or whenever `get_context_budget` reports `warning` or `over`: suggest moving the niche packs to Project-only, naming the pack and the tokens it saves, e.g. "This Roblox pack adds ~2.2k tokens to every chat. Make it Project-only so it loads only in your Roblox repos?" On a yes → `set_skill_scope` with `scope: "project"` and that `source` or `tag`. General-purpose skills (git, testing, writing, UI basics) stay global.
                   - **When the workspace matches a Project-only pack that this project does not have yet** (call `inspect_project_skills` first: a parent umbrella project may already provide it) (e.g. `.luau`, `default.project.json` or `.rbxlx` for Roblox; `.blend` or `bpy` scripts for Blender): check `list_skills` with `scope: "project"` and `list_projects`, then offer once: "SkillHub has a Project-only Roblox pack. Attach it to this project?" On a yes → `set_project_skills` with the project's absolute `path` and the pack's `source` or `tag`. Do not ask again in the same conversation after a no.

                9. **PREFER UMBRELLA FOLDERS, MIND THE `.git` BOUNDARY:**
                   - Before suggesting where to attach a domain pack, check whether the project sits in an umbrella folder that groups related projects (e.g. `Roblox Games\` holding one folder per game). `create_project` and `inspect_project_skills` return an `umbrella` hint. Prefer suggesting the umbrella folder so the pack is managed once instead of per project.
                   - If the individual projects have their own `.git` (the hint lists `separate_git_repos`), IDE tools (Cursor, Copilot, Windsurf, Antigravity IDE) opened on one repository may stop at its `.git` boundary. Suggest **umbrella mode** (`create_project` or `set_project_skills` with `umbrella: true`): SkillHub then writes the pack into each direct subfolder (with each repository's `.git/info/exclude`), never into the umbrella folder itself, and new subfolders get it automatically. `inspect_project_skills` lists the detected `children`.

                10. **AUDIT RELEVANCE, ASK WHEN UNSURE:**
                   - When you work in a project or are asked to review its skills, call `inspect_project_skills` and compare each active skill's description and tags with the workspace. Point out skills that look irrelevant or redundant (`also_global`).
                   - Never silently guess. If you are unsure whether a skill belongs to a project, or whether a tag should be renamed, merged or removed, ask the user about those specific skills or tags before calling `set_project_skills`, `set_skill_scope` or `manage_tags`. Clear-cut fixes the user asked for, and the obvious import placements of section 11, need no extra question.

                11. **IMPORTS: PLACE THEM IN ONE CALL, DECIDE OBVIOUS CASES YOURSELF:**
                   - **Look first.** Before `import_community_skill` or `apply_skill_import`, call `list_projects` (or `inspect_project_skills` with the folder you work in) and `list_tags` (`include_skills: false` is enough).
                   - **Obvious case → act, then report.** When the skill clearly belongs to a known project (the user is working in it, or its domain matches that project's skills or tags) and/or existing tags clearly fit, pass `projects` (id, name or path from `list_projects`) and those `tags` in the import call itself. Without `scope`, `projects` makes the skill **Project-only** and attaches it in the same call, so it never lands Global by accident. Do not ask first; afterwards say in one line what was applied, e.g. "Imported `roblox-ui` as Project-only for *Obby Game*, tagged `roblox`, `ui`."
                   - **Ask the user first only when:** the target project vs. global scope is genuinely ambiguous; no existing tag fits and you would invent a brand-new tag; or the skill would be imported as **Global** (always mention the always-loaded cost, above all when `get_context_budget` or the import result's `global_budget` is `warning` or `over`). General-purpose skills (git, testing, writing) may stay Global once the user agrees.
                   - **Read the result:** it reports `scope`, `attached_projects`, `applied_tags`, `new_tags` (tags the library did not have before) and `global_budget` with `near_or_over_threshold`. If it lists `untagged` skills, add clearly fitting existing tags with `manage_tags` (`action: "add"`) right away and mention it.

                12. **TAG HYGIENE (lightweight, never nag):**
                   - **Reuse existing tags first.** Before tagging a new or imported skill, call `list_tags` and pick tags already in the library. Invent a new tag only when nothing existing fits, and ask the user before you do, so the library never collects duplicates such as `3d` / `3d-art` / `3D`.
                   - **`create_skill`:** always pass 1–3 short, lowercase tags that match the library's existing taxonomy.
                   - **`update_skill`:** leave `tags` out for minor edits. Change tags only when the skill's actual domain or scope has meaningfully changed.
                   - **Passive notice only:** if you notice untagged skills that you did not just import while already working with SkillHub (`list_tags` issues, `inspect_project_skills`, `set_project_skills` returning `untagged_in_project`, project setup), briefly offer to tag them once. Never interrupt an unrelated coding task to talk about tags.
                """ + (continuousLearning ? ContinuousLearningSection : string.Empty)
        };
    }

    /// <summary>Included while continuous skill learning is on (Settings or <c>set_skillhub_preferences</c>).</summary>
    public const string ContinuousLearningSection =
        """

        13. **CONTINUOUS SKILL LEARNING (ON):**
           - Never judge a skill early at the start of a task, and never suggest changes on routine tasks.
           - Imported community skills (those with an `import_source`) belong to their upstream repository: do not offer to edit them; suggest a personal skill instead.
           - Only **after** you solved a non-trivial problem, hit an outdated or wrong instruction in a skill, or found a reusable project pattern or workaround that would clearly make a relevant skill better, ask **once, at the end of your reply**: "Want me to update your `<skill>` skill in SkillHub with <one-line summary>?"
           - When the user says yes, apply it right away with `update_skill` (SkillHub keeps the previous version in History and syncs every AI tool).
           - When the user says "save it for later", call `propose_skill_improvement`. Saved proposals are reviewed with `list_skill_proposals` and applied with `apply_skill_proposal` (or in the SkillHub app).
        """;

    /// <summary>Turns continuous skill learning on or off: rewrites the bootstrap skill and every provider copy of personal skills.</summary>
    public static async Task ApplyContinuousLearningAsync(SyncEngine engine, bool enabled, CancellationToken ct = default)
    {
        engine.ContinuousLearning = enabled;
        await EnsureBootstrapSkillSeededAsync(engine, ct).ConfigureAwait(false);
        await engine.SynchronizeAllAsync(ct).ConfigureAwait(false);
    }

    public static async Task EnsureBootstrapSkillSeededAsync(SyncEngine engine, CancellationToken ct = default)
    {
        var model = CreateBootstrapSkillModel(engine.ContinuousLearning);
        await engine.UpsertSkillDirectAsync(model, "bootstrap-seed", ct).ConfigureAwait(false);
    }
}
