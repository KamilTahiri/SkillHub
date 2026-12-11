using System.Text.Json;
using System.Text.Json.Nodes;
using SkillSync.Daemon.Core.Engine;
using SkillSync.Daemon.Core.Models;
using SkillSync.Daemon.Mcp;
using SkillSync.Daemon.Watchers;
using Xunit;

namespace SkillSync.Tests;

/// <summary>1.9.2: imports take scope, projects and tags in one call, projects imply Project-only, and the rules taught to AI clients.</summary>
public sealed class ImportPlacementTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "skillhub-importplace-" + Guid.NewGuid().ToString("N"));
    private readonly string _projects = Path.Combine(Path.GetTempPath(), "skillhub-importplace-projects-" + Guid.NewGuid().ToString("N"));

    public ImportPlacementTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".gemini", "skills"));
        Directory.CreateDirectory(Path.Combine(_root, ".claude", "skills"));
        Directory.CreateDirectory(_projects);
    }

    public void Dispose()
    {
        foreach (var path in new[] { _root, _projects })
            try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private const string Markdown = """
        ---
        name: roblox-hud
        description: Use when building a Roblox HUD.
        ---

        # Roblox HUD

        Build HUDs with ScreenGui.
        """;

    private async Task<(SyncEngine Engine, McpJsonRpcHandler Rpc)> SetupAsync()
    {
        var engine = new SyncEngine(new ProviderDiscoveryService(_root));
        await engine.CreateSkillAsync(new CanonicalSkillModel
        {
            Name = "roblox-ui", Title = "Roblox UI", Description = "Use for Roblox UI.", InstructionsMarkdown = "Body.", Tags = ["roblox"]
        }, "test");
        var rpc = new McpJsonRpcHandler(engine, null, engine.Discovery);
        await rpc.ProcessMessageAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""");
        return (engine, rpc);
    }

    private static async Task<JsonNode> Call(McpJsonRpcHandler rpc, string tool, object arguments, bool expectError = false)
    {
        var request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 7, method = "tools/call", @params = new { name = tool, arguments } });
        var response = JsonNode.Parse((await rpc.ProcessMessageAsync(request))!)!;
        var text = response["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? response.ToJsonString();
        Assert.True(expectError == (response["result"]?["isError"]?.GetValue<bool>() ?? response["error"] is not null), text);
        return expectError ? JsonValue.Create(text)! : JsonNode.Parse(text)!;
    }

    private static async Task<(string PlanId, string Revision)> Prepare(McpJsonRpcHandler rpc)
    {
        var plan = await Call(rpc, "prepare_skill_import", new { raw_markdown = Markdown, file_name = "SKILL.md" });
        return (plan["plan_id"]!.GetValue<string>(), plan["revision"]!.GetValue<string>());
    }

    private static string[] Strings(JsonNode? node) => node!.AsArray().Select(item => item!.GetValue<string>()).OrderBy(x => x, StringComparer.Ordinal).ToArray();

    private string GlobalCopy(string slug) => Path.Combine(_root, ".gemini", "skills", slug, "SKILL.md");

    [Fact]
    public async Task ProjectsWithoutScopeImportProjectOnlyAttachedAndTaggedInOneCall()
    {
        var (engine, rpc) = await SetupAsync();
        await using var _ = engine;
        var game = Path.Combine(_projects, "obby");
        Directory.CreateDirectory(game);
        await Call(rpc, "create_project", new { path = game, name = "Obby Game" });

        var (planId, revision) = await Prepare(rpc);
        var result = await Call(rpc, "apply_skill_import", new
        {
            plan_id = planId, revision, providers = new[] { "claude", "gemini" }, projects = new[] { "obby game" }, tags = new[] { "roblox", "UI" }
        });

        Assert.Equal("project", result["scope"]!.GetValue<string>());
        Assert.Equal("projects", result["scope_source"]!.GetValue<string>());
        Assert.Equal("Obby Game", result["attached_projects"]![0]!["name"]!.GetValue<string>());
        Assert.Equal(["roblox", "ui"], Strings(result["applied_tags"]));
        Assert.Equal(["ui"], Strings(result["new_tags"]));
        Assert.NotNull(result["global_budget"]!["state"]);
        Assert.False(result["global_budget"]!["near_or_over_threshold"]!.GetValue<bool>());
        Assert.Null(result["untagged"]);

        var saved = engine.GetSkill("roblox-hud")!;
        Assert.Equal(CanonicalSkillModel.ScopeProject, saved.Scope);
        Assert.True(File.Exists(Path.Combine(game, ".claude", "skills", "roblox-hud", "SKILL.md")));
        // Project-only from the first write: the tools' global folders never receive it.
        Assert.False(File.Exists(GlobalCopy("roblox-hud")));
        // The tags are SkillHub metadata, not upstream content: the update inbox still sees an unmodified import.
        Assert.Equal(SkillImporterService.ContentFingerprint(saved), saved.Passthrough["import_content_hash"]?.ToString());
    }

    [Fact]
    public async Task CallsWithoutPlacementStayGlobalAsBefore()
    {
        var (engine, rpc) = await SetupAsync();
        await using var _ = engine;
        var (planId, revision) = await Prepare(rpc);
        var result = await Call(rpc, "apply_skill_import", new { plan_id = planId, revision, providers = new[] { "gemini" } });

        Assert.Equal("roblox-hud", result["name"]!.GetValue<string>());
        Assert.Equal("global", result["scope"]!.GetValue<string>());
        Assert.Equal("default", result["scope_source"]!.GetValue<string>());
        Assert.Empty(result["attached_projects"]!.AsArray());
        Assert.Contains("Global", result["placement_note"]!.GetValue<string>());
        Assert.Equal(["roblox-hud"], Strings(result["untagged"]));
        Assert.Contains("ask the user only before inventing", result["tag_hint"]!.GetValue<string>());
        Assert.Equal(CanonicalSkillModel.ScopeGlobal, engine.GetSkill("roblox-hud")!.Scope);
        Assert.True(File.Exists(GlobalCopy("roblox-hud")));

        // The positional request used by the desktop UI and REST API keeps compiling and means "no placement".
        var legacy = new SkillImportApplyRequest("rev", null, []);
        Assert.Null(legacy.Scope);
        Assert.Null(legacy.Tags);
    }

    [Fact]
    public async Task ProjectsMatchByIdOrPathAndExplicitScopeWins()
    {
        var (engine, rpc) = await SetupAsync();
        await using var _ = engine;
        var registered = Path.Combine(_projects, "registered");
        var fresh = Path.Combine(_projects, "fresh");
        Directory.CreateDirectory(registered);
        Directory.CreateDirectory(fresh);
        var created = await Call(rpc, "create_project", new { path = registered });
        var id = created["project"]!["id"]!.GetValue<string>();

        var (planId, revision) = await Prepare(rpc);
        var result = await Call(rpc, "apply_skill_import", new { plan_id = planId, revision, scope = "global", projects = new[] { id, fresh } });

        Assert.Equal("global", result["scope"]!.GetValue<string>());
        Assert.Equal("argument", result["scope_source"]!.GetValue<string>());
        Assert.Equal(2, result["attached_projects"]!.AsArray().Count);
        // Global but synced to no tool (no providers chosen): the projects still need their own copies.
        Assert.Contains("own copies", result["placement_note"]!.GetValue<string>());
        // An unregistered folder given by path is registered on attach, like set_project_skills.
        var listed = (await Call(rpc, "list_projects", new { }))["projects"]!.AsArray().Select(project => project!["path"]!.GetValue<string>());
        Assert.Contains(listed, path => string.Equals(path, fresh, StringComparison.OrdinalIgnoreCase));
        Assert.True(File.Exists(Path.Combine(fresh, ".claude", "skills", "roblox-hud", "SKILL.md")));
    }

    [Fact]
    public async Task InvalidPlacementFailsBeforeAnythingIsImported()
    {
        var (engine, rpc) = await SetupAsync();
        await using var _ = engine;
        var game = Path.Combine(_projects, "game");
        Directory.CreateDirectory(game);
        var (planId, revision) = await Prepare(rpc);

        var unknown = await Call(rpc, "apply_skill_import", new { plan_id = planId, revision, projects = new[] { "no-such-project" } }, expectError: true);
        Assert.Contains("list_projects", unknown.GetValue<string>());
        var off = await Call(rpc, "apply_skill_import", new { plan_id = planId, revision, scope = "off", projects = new[] { game } }, expectError: true);
        Assert.Contains("off", off.GetValue<string>());
        var relative = await Call(rpc, "apply_skill_import", new { plan_id = planId, revision, projects = new[] { "C:game" } }, expectError: true);
        Assert.Contains("list_projects", relative.GetValue<string>());
        var offFirst = await Call(rpc, "apply_skill_import", new { plan_id = planId, revision, scope = "off", projects = new[] { "no-such-project" } }, expectError: true);
        Assert.Contains("'off'", offFirst.GetValue<string>());
        await Call(rpc, "apply_skill_import", new { plan_id = planId, revision, tags = new[] { "skillhub" } }, expectError: true);
        await Call(rpc, "apply_skill_import", new { plan_id = planId, revision, scope = "everywhere" }, expectError: true);
        Assert.Null(engine.GetSkill("roblox-hud"));

        // The community import checks placement before it downloads anything.
        var community = await Call(rpc, "import_community_skill", new { source = "acme/skills/roblox-hud", projects = new[] { "no-such-project" } }, expectError: true);
        Assert.Contains("list_projects", community.GetValue<string>());

        // The reviewed plan is still usable after a rejected placement.
        var ok = await Call(rpc, "apply_skill_import", new { plan_id = planId, revision, scope = "project" });
        Assert.Equal("project", ok["scope"]!.GetValue<string>());
        Assert.Contains("set_project_skills", ok["placement_note"]!.GetValue<string>());
    }

    [Fact]
    public void ImportSchemasTeachOneCallPlacementWithoutAsking()
    {
        var tools = McpToolDefinitions.GetToolsJsonArray();
        JsonNode Tool(string name) => tools.Single(tool => tool!["name"]!.GetValue<string>() == name)!;
        foreach (var name in new[] { "apply_skill_import", "import_community_skill" })
        {
            var tool = Tool(name);
            var properties = tool["inputSchema"]!["properties"]!;
            Assert.Equal(["global", "off", "project"], Strings(properties["scope"]!["enum"]));
            Assert.Equal("array", properties["projects"]!["type"]!.GetValue<string>());
            Assert.Equal("array", properties["tags"]!["type"]!.GetValue<string>());
            Assert.Contains("list_projects", properties["projects"]!["description"]!.GetValue<string>());
            Assert.DoesNotContain("offer the user", tool["description"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("offer in one short sentence", tool["description"]!.GetValue<string>());
        }
        var community = Tool("import_community_skill")["description"]!.GetValue<string>();
        Assert.Contains("without asking", community);
        Assert.Contains("list_tags", community);
        Assert.Contains("Ask the user first only when", community);
        Assert.Contains("ask the user only before inventing a new tag", Tool("list_tags")["description"]!.GetValue<string>());
    }

    [Fact]
    public async Task InstructionsAndBootstrapReplaceOfferToTagWithAutonomousPlacement()
    {
        await using var engine = new SyncEngine(new ProviderDiscoveryService(_root));
        var rpc = new McpJsonRpcHandler(engine, null, engine.Discovery);
        var init = JsonNode.Parse((await rpc.ProcessMessageAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}"""))!)!;
        var instructions = init["result"]!["instructions"]!.GetValue<string>();
        Assert.Contains("take scope, projects and tags", instructions);
        Assert.Contains("Do this without asking", instructions);
        Assert.Contains("Ask the user first only when", instructions);
        Assert.Contains("before importing as Global", instructions);
        Assert.DoesNotContain("after importing untagged skills, offer", instructions);
        Assert.DoesNotContain("After importing a domain-specific pack", instructions);

        var bootstrap = BootstrapManager.CreateBootstrapSkillModel(continuousLearning: false);
        var text = bootstrap.InstructionsMarkdown;
        Assert.Equal("1.11.0", bootstrap.Version);
        Assert.Contains("11. **IMPORTS: PLACE THEM IN ONE CALL", text);
        Assert.Contains("`list_projects`", text);
        Assert.Contains("Do not ask first", text);
        Assert.Contains("**Ask the user first only when:**", text);
        Assert.Contains("imported as **Global**", text);
        Assert.Contains("`near_or_over_threshold`", text);
        Assert.DoesNotContain("Tag only after a yes", text);
        Assert.DoesNotContain("offer in one short sentence to tag", text);
        Assert.DoesNotContain("**After importing a domain-specific pack**", text);
    }
}
