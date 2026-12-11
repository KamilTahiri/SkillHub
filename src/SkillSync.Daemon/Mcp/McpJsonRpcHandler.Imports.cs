using System.Text.Json.Nodes;
using SkillSync.Daemon.Core.Engine;
using SkillSync.Daemon.Core.Models;

namespace SkillSync.Daemon.Mcp;

/// <summary>
/// 1.9.2: where an imported skill lands, decided in the import call itself. <c>scope</c>, <c>projects</c> and <c>tags</c>
/// are validated before anything is downloaded or written, and passing projects without a scope makes the skill
/// Project-only, so a niche import never inflates the always-loaded global budget by default.
/// </summary>
public sealed partial class McpJsonRpcHandler
{
    /// <summary>A project an import attaches to: a registered workspace, or an existing folder registered on first use.</summary>
    internal sealed record ImportProject(string Path, string? Id, string Label);

    /// <summary>The placement arguments of an import call. Scope is null when neither scope nor projects were given (legacy: global).</summary>
    internal sealed record ImportPlacement(string? Scope, string ScopeSource, IReadOnlyList<ImportProject> Projects,
        IReadOnlyList<string> Tags, IReadOnlyList<string> NewTags)
    {
        public object Describe() => new
        {
            scope = Scope ?? CanonicalSkillModel.ScopeGlobal,
            projects = Projects.Select(project => project.Label).ToArray(),
            tags = Tags,
            new_tags = NewTags.Count > 0 ? NewTags : null
        };
    }

    /// <summary>Reads and validates scope, projects and tags. Throws before any import work when one of them is wrong.</summary>
    internal ImportPlacement ReadImportPlacement(JsonObject args)
    {
        var requestedScope = args["scope"]?.GetValue<string>() is { Length: > 0 } scopeText ? CanonicalSkillModel.NormalizeScope(scopeText) : null;
        var entries = ReadStringList(args["projects"]);
        if (requestedScope == CanonicalSkillModel.ScopeOff && entries.Count > 0)
            throw new ArgumentException("scope 'off' delivers the skill nowhere, so it cannot be attached to projects. Use scope 'project' (or omit scope).");
        var projects = ResolveImportProjects(entries);

        var tags = ReadStringList(args["tags"]).Select(SyncEngine.NormalizeTag).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var known = _syncEngine.ListTags().Select(tag => tag.Tag).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newTags = tags.Where(tag => !known.Contains(tag)).ToList();

        var (scope, source) = requestedScope is not null ? (requestedScope, "argument")
            : projects.Count > 0 ? (CanonicalSkillModel.ScopeProject, "projects")
            : ((string?)null, "default");
        return new ImportPlacement(scope, source, projects, tags, newTags);
    }

    /// <summary>
    /// Matches each entry to a project the way inspect_projects shows it: id, then name (case-insensitive, must be unique),
    /// then folder path. An absolute path to an existing folder that is not a project yet is accepted and registered on
    /// attach, like configure_project does.
    /// </summary>
    private List<ImportProject> ResolveImportProjects(IReadOnlyList<string> entries)
    {
        var result = new List<ImportProject>();
        if (entries.Count == 0) return result;
        var registered = Workspaces.List();
        foreach (var entry in entries)
        {
            var byId = registered.FirstOrDefault(project => string.Equals(project.Id, entry, StringComparison.OrdinalIgnoreCase));
            var byName = byId is null ? registered.Where(project => string.Equals(project.Name, entry, StringComparison.OrdinalIgnoreCase)).ToList() : [];
            if (byName.Count > 1)
                throw new ArgumentException($"Several projects are named '{entry}': " + string.Join(", ", byName.Select(project => project.Path)) +
                    ". Pass the project's id or path from inspect_projects instead.");
            var match = byId ?? byName.FirstOrDefault() ?? (Path.IsPathFullyQualified(entry) ? Workspaces.FindByPath(entry) : null);
            if (match is not null)
            {
                if (!result.Any(item => string.Equals(item.Path, match.Path, StringComparison.OrdinalIgnoreCase)))
                    result.Add(new ImportProject(match.Path, match.Id, match.Name));
                continue;
            }
            if (!Path.IsPathFullyQualified(entry))
                throw new ArgumentException($"No project matches '{entry}'. Use a project id, name or path from inspect_projects, or the full absolute path of the project folder.");
            var full = Workspaces.CheckProjectPath(entry);
            if (!result.Any(item => string.Equals(item.Path, full, StringComparison.OrdinalIgnoreCase)))
                result.Add(new ImportProject(full, null, Path.GetFileName(full)));
        }
        return result;
    }

    /// <summary>
    /// Finishes an import: applies scope and tags that the import itself could not carry (catalog copies), attaches the
    /// skills to the projects and reports where everything ended up, with the global budget after the import.
    /// </summary>
    internal async Task<Dictionary<string, object?>> CompleteImportPlacementAsync(IReadOnlyList<string> names, ImportPlacement placement,
        bool appliedAtImport, CancellationToken ct)
    {
        if (!appliedAtImport)
        {
            if (placement.Scope is not null)
                await _syncEngine.SetScopeAsync(names, placement.Scope, "mcp:import", ct).ConfigureAwait(false);
            if (placement.Tags.Count > 0)
                await _syncEngine.EditTagsAsync(names, placement.Tags, [], "mcp:import", ct).ConfigureAwait(false);
        }

        var attached = new List<object>();
        var errors = new List<object>();
        foreach (var project in placement.Projects)
        {
            try
            {
                var status = await Workspaces.SetSkillsByPathAsync(project.Path, names, "add", null, null, ct).ConfigureAwait(false);
                attached.Add(new { id = status.Id, name = status.Name, path = status.Path, files_written = status.FileCount, skills = status.Skills.Count });
            }
            catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                errors.Add(new { project = project.Label, path = project.Path, error = error.Message });
            }
        }

        var skills = names.Select(name => _syncEngine.GetSkill(name)).OfType<CanonicalSkillModel>().ToList();
        var scopes = skills.Select(skill => skill.Scope).Distinct().ToList();
        var scope = scopes.Count == 1 ? scopes[0] : string.Join("/", scopes);
        var budget = ContextBudget.Calculate(_syncEngine.ListLibraryWithContents());
        var nearOrOver = budget.State != "ok";

        string? note = null;
        if (scope == CanonicalSkillModel.ScopeGlobal && placement.ScopeSource == "default")
            note = "Imported as Global because no scope or projects were given: its description now loads into every chat." +
                (nearOrOver ? $" The always-loaded budget is '{budget.State}'. Ask the user whether to make it Project-only (set_skill_delivery scope project, then configure_project)." : string.Empty);
        else if (scope == CanonicalSkillModel.ScopeGlobal && nearOrOver)
            note = $"Imported as Global while the always-loaded budget is '{budget.State}'.";
        else if (scope == CanonicalSkillModel.ScopeGlobal && placement.Projects.Count > 0)
            note = skills.Any(WorkspaceService.ServedGlobally)
                ? "The skill is Global, so those projects get it from the global folders (no project copy is written). Use scope 'project' to load it only in those projects."
                : "The skill is Global but synced to no AI tool yet, so the projects got their own copies. Use scope 'project' to keep it out of other chats for good.";
        else if (scope == CanonicalSkillModel.ScopeProject && attached.Count == 0)
            note = "Project-only but not attached to any project yet: attach it with configure_project.";

        return new Dictionary<string, object?>
        {
            ["scope"] = scope,
            ["scope_source"] = placement.ScopeSource,
            ["attached_projects"] = attached,
            ["project_errors"] = errors.Count > 0 ? errors : null,
            ["applied_tags"] = skills.SelectMany(skill => skill.Tags).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            ["new_tags"] = placement.NewTags.Count > 0 ? placement.NewTags : null,
            ["global_budget"] = new
            {
                tokens = budget.Tokens, state = budget.State, safe_tokens = budget.SafeTokens, limit_tokens = budget.LimitTokens,
                near_or_over_threshold = nearOrOver
            },
            ["placement_note"] = note
        };
    }
}
