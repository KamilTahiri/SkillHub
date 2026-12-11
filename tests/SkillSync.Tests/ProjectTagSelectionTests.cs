using System.Text.Json;
using System.Text.Json.Nodes;
using SkillSync.Daemon.Core.Engine;
using SkillSync.Daemon.Core.Models;
using SkillSync.Daemon.Mcp;
using SkillSync.Daemon.Watchers;
using Xunit;

namespace SkillSync.Tests;

/// <summary>1.9.0: attach and detach project skills by tags and sources over MCP, and the tag hygiene rules taught to AI clients.</summary>
public sealed class ProjectTagSelectionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "skillhub-tagsel-" + Guid.NewGuid().ToString("N"));
    private readonly string _projects = Path.Combine(Path.GetTempPath(), "skillhub-tagsel-projects-" + Guid.NewGuid().ToString("N"));

    public ProjectTagSelectionTests()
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

    private static CanonicalSkillModel Skill(string name, string[] tags, string? importSource = null)
    {
        var model = new CanonicalSkillModel
        {
            Name = name, Title = CanonicalSkillModel.HumanizeSlug(name), Description = "Use for " + name + ".", InstructionsMarkdown = "Body.", Tags = [.. tags]
        };
        if (importSource is not null)
        {
            model.Passthrough["import_source"] = importSource;
            model.Passthrough["import_path"] = "skills/" + name + "/SKILL.md";
        }
        return model;
    }

    private async Task<SyncEngine> LibraryAsync()
    {
        var engine = new SyncEngine(new ProviderDiscoveryService(_root));
        await engine.CreateSkillAsync(Skill("blender-core", ["blender", "3d"], "acme/blender"), "test");
        await engine.CreateSkillAsync(Skill("blender-sculpt", ["blender"], "acme/blender"), "test");
        await engine.CreateSkillAsync(Skill("mesh-tools", ["3d"], "other/meshes"), "test");
        await engine.CreateSkillAsync(Skill("roblox-ui", ["roblox"], "acme/roblox"), "test");
        await engine.CreateSkillAsync(Skill("chat-handoff", []), "test");
        await engine.CreateSkillAsync(Skill("game-feel", ["gamedev"]), "test");
        return engine;
    }

    private static async Task<McpJsonRpcHandler> Initialized(SyncEngine engine)
    {
        var rpc = new McpJsonRpcHandler(engine, null, engine.Discovery);
        await rpc.ProcessMessageAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""");
        return rpc;
    }

    private static async Task<JsonNode> Call(McpJsonRpcHandler rpc, string tool, object arguments, bool expectError = false)
    {
        var request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 7, method = "tools/call", @params = new { name = tool, arguments } });
        var response = JsonNode.Parse((await rpc.ProcessMessageAsync(request))!)!;
        var text = response["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? response.ToJsonString();
        Assert.True(expectError == (response["result"]?["isError"]?.GetValue<bool>() ?? response["error"] is not null), text);
        return expectError ? JsonValue.Create(text)! : JsonNode.Parse(text)!;
    }

    private static string[] Strings(JsonNode? node) => node!.AsArray().Select(item => item!.GetValue<string>()).OrderBy(x => x, StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task SetProjectSkillsAttachesAndDetachesWholeTagsAndSources()
    {
        await using var engine = await LibraryAsync();
        await TestSkillScopes.AllProjectOnlyAsync(engine);
        var rpc = await Initialized(engine);
        var project = Path.Combine(_projects, "game");
        Directory.CreateDirectory(project);

        // One call, two tags: every skill carrying either tag.
        var first = await Call(rpc, "set_project_skills", new { path = project, tags = new[] { "blender", "roblox" } });
        Assert.Equal(["blender-core", "blender-sculpt", "roblox-ui"], Strings(first["project"]!["skills"]));
        Assert.Equal(2, first["matched"]!["tag:blender"]!.GetValue<int>());
        Assert.Equal(1, first["matched"]!["tag:roblox"]!.GetValue<int>());
        Assert.Equal(["blender-core", "blender-sculpt", "roblox-ui"], Strings(first["added"]));
        Assert.Empty(first["removed"]!.AsArray());
        Assert.True(File.Exists(Path.Combine(project, ".claude", "skills", "blender-sculpt", "SKILL.md")));

        // Detach by tag: only that tag's skills leave, files included.
        var removed = await Call(rpc, "set_project_skills", new { path = project, tags = new[] { "blender" }, mode = "remove" });
        Assert.Equal(["roblox-ui"], Strings(removed["project"]!["skills"]));
        Assert.Equal(["blender-core", "blender-sculpt"], Strings(removed["removed"]));
        Assert.False(File.Exists(Path.Combine(project, ".claude", "skills", "blender-sculpt", "SKILL.md")));

        // Sources work the same way; untagged skills in the project are reported passively.
        var personal = await Call(rpc, "set_project_skills", new { path = project, sources = new[] { "personal" } });
        Assert.Equal(["chat-handoff", "game-feel", "roblox-ui"], Strings(personal["project"]!["skills"]));
        Assert.Equal(["chat-handoff"], Strings(personal["untagged_in_project"]));

        // Tags plus sources keep only skills matching both.
        var narrow = await Call(rpc, "set_project_skills", new { path = project, tags = new[] { "3d" }, sources = new[] { "acme/blender" }, mode = "replace" });
        Assert.Equal(["blender-core"], Strings(narrow["project"]!["skills"]));
        Assert.Equal(["blender-core"], Strings(narrow["selected"]));
        Assert.Null(narrow["untagged_in_project"]);

        // The legacy single tag/source arguments still select a pack.
        var legacy = await Call(rpc, "set_project_skills", new { path = project, tag = "3d" });
        Assert.Equal(["blender-core", "mesh-tools"], Strings(legacy["project"]!["skills"]));

        // A typo never silently does nothing.
        var error = await Call(rpc, "set_project_skills", new { path = project, tags = new[] { "blendr" } }, expectError: true);
        Assert.Contains("list_tags", error.GetValue<string>());
    }

    [Fact]
    public async Task ScopeAndCreateProjectAcceptTagAndSourceLists()
    {
        await using var engine = await LibraryAsync();
        var rpc = await Initialized(engine);

        var scope = await Call(rpc, "set_skill_scope", new { scope = "project", sources = new[] { "acme/blender", "acme/roblox" } });
        Assert.Equal(["blender-core", "blender-sculpt", "roblox-ui"], Strings(scope["changed"]));

        var created = await Call(rpc, "create_project", new { path = Path.Combine(_projects, "art"), create_folder = true, tags = new[] { "3d", "gamedev" } });
        Assert.Equal(["blender-core", "game-feel", "mesh-tools"], Strings(created["project"]!["skills"]));
    }

    [Fact]
    public void ToolSchemasAndInstructionsTeachTagHygiene()
    {
        var tools = McpToolDefinitions.GetToolsJsonArray();
        JsonNode Tool(string name) => tools.Single(tool => tool!["name"]!.GetValue<string>() == name)!;
        foreach (var name in new[] { "set_project_skills", "set_skill_scope", "create_project" })
        {
            var properties = Tool(name)["inputSchema"]!["properties"]!;
            Assert.Equal("array", properties["tags"]!["type"]!.GetValue<string>());
            Assert.Equal("array", properties["sources"]!["type"]!.GetValue<string>());
        }
        Assert.Contains("mode: 'remove'", Tool("set_project_skills")["description"]!.GetValue<string>());

        var create = Tool("create_skill");
        Assert.Contains("1-3 short lowercase tags", create["description"]!.GetValue<string>());
        Assert.Contains("list_tags", create["inputSchema"]!["properties"]!["tags"]!["description"]!.GetValue<string>());
        var update = Tool("update_skill");
        Assert.Contains("minor edits", update["description"]!.GetValue<string>());
        Assert.Contains("Omit for minor edits", update["inputSchema"]!["properties"]!["tags"]!["description"]!.GetValue<string>());
        foreach (var name in new[] { "apply_skill_import", "import_community_skill" })
            Assert.Contains("manage_tags", Tool(name)["description"]!.GetValue<string>());
        Assert.Contains("never interrupt unrelated work", Tool("list_tags")["description"]!.GetValue<string>());
    }

    [Fact]
    public async Task InitializeInstructionsAndBootstrapCarryTheTaggingRules()
    {
        await using var engine = new SyncEngine(new ProviderDiscoveryService(_root));
        var rpc = new McpJsonRpcHandler(engine, null, engine.Discovery);
        var init = JsonNode.Parse((await rpc.ProcessMessageAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}"""))!)!;
        var instructions = init["result"]!["instructions"]!.GetValue<string>();
        Assert.Contains("Tag hygiene: reuse existing tags (list_tags)", instructions);
        Assert.Contains("never interrupting unrelated tasks", instructions);
        Assert.Contains("set_project_skills also takes tags or sources", instructions);

        var bootstrap = BootstrapManager.CreateBootstrapSkillModel(continuousLearning: false).InstructionsMarkdown;
        Assert.Contains("12. **TAG HYGIENE", bootstrap);
        Assert.Contains("Reuse existing tags first", bootstrap);
        Assert.Contains("always pass 1–3 short, lowercase tags", bootstrap);
        Assert.Contains("leave `tags` out for minor edits", bootstrap);
        Assert.Contains("`untagged`", bootstrap);
        Assert.Contains("Never interrupt an unrelated coding task", bootstrap);
        Assert.Contains("mode: \"remove\"", bootstrap);
        Assert.DoesNotContain("CONTINUOUS SKILL LEARNING", bootstrap);
    }

    [Fact]
    public void ImportResultsFlagUntaggedSkills()
    {
        Assert.Null(McpJsonRpcHandler.UntaggedImportHint([Skill("tagged", ["blender"])]));
        var hint = McpJsonRpcHandler.UntaggedImportHint([Skill("tagged", ["blender"]), Skill("bare", [])]);
        Assert.NotNull(hint);
        Assert.Equal(["bare"], hint.Value.Skills);
        Assert.Contains("manage_tags", hint.Value.Hint);
        Assert.Contains("list_tags", hint.Value.Hint);
    }
}
