using System.Text.Json;
using System.Text.Json.Nodes;
using SkillSync.Daemon.Core.Engine;
using SkillSync.Daemon.Core.Models;
using SkillSync.Daemon.Watchers;

namespace SkillSync.Daemon.Mcp;

public sealed partial class McpJsonRpcHandler
{
    private static readonly JsonSerializerOptions IndentedJson = new()
    {
        WriteIndented = true,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver()
    };

    private static readonly JsonSerializerOptions CompactJson = new()
    {
        WriteIndented = false,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver()
    };

    private readonly SyncEngine _syncEngine;
    private readonly SkillImporterService _importer;
    private readonly ProviderDiscoveryService _discovery;

    public McpJsonRpcHandler(
        SyncEngine syncEngine,
        SkillImporterService? importer = null,
        ProviderDiscoveryService? discovery = null,
        WorkspaceService? workspaces = null)
    {
        _syncEngine = syncEngine;
        _importer = importer ?? new SkillImporterService(syncEngine);
        _discovery = discovery ?? syncEngine.Discovery;
        _proposals = new SkillProposalService(syncEngine);
        _workspaceService = workspaces;
    }

    private WorkspaceService? _workspaceService;

    /// <summary>Project workspaces; the host passes its shared instance, tests get their own.</summary>
    private WorkspaceService Workspaces => _workspaceService ??= new WorkspaceService(_syncEngine, _discovery);

    private readonly SkillProposalService _proposals;

    /// <summary>Self-update and saved preferences, provided by the desktop host.</summary>
    public McpDesktopFeatures? Desktop { get; set; }

    /// <summary>
    /// Processes a single JSON-RPC 2.0 request or notification line.
    /// Returns null for JSON-RPC notifications (messages without an "id" property).
    /// </summary>
    public Task<string?> ProcessMessageAsync(string rawJsonMessage, CancellationToken ct = default) =>
        ProcessMessageAsync(rawJsonMessage, null, ct);

    internal async Task<string?> ProcessMessageAsync(string rawJsonMessage, McpSession? session, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawJsonMessage))
        {
            return null;
        }

        JsonNode? rootNode;
        try
        {
            rootNode = JsonNode.Parse(rawJsonMessage);
            if (rootNode is JsonObject obj) _ = obj.Count;
        }
        catch (JsonException)
        {
            return SerializeError(null, -32700, "Invalid JSON.");
        }
        catch (ArgumentException)
        {
            return SerializeError(null, -32600, "JSON-RPC request keys must be unique.");
        }

        if (rootNode is not JsonObject requestObj)
        {
            return SerializeError(null, -32600, "Invalid Request: expected JSON object.");
        }

        var hasId = requestObj.TryGetPropertyValue("id", out var idNode);
        if (requestObj["jsonrpc"] is not JsonValue version || !version.TryGetValue<string>(out var protocol) || protocol != "2.0" ||
            requestObj["method"] is not JsonValue methodValue || !methodValue.TryGetValue<string>(out var method) ||
            string.IsNullOrWhiteSpace(method) || hasId && (idNode is null ||
            idNode.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Number)))
        {
            return SerializeError(null, -32600, "Invalid JSON-RPC 2.0 request.");
        }

        var paramsObj = requestObj["params"] as JsonObject;
        if (requestObj.TryGetPropertyValue("params", out _) && paramsObj is null)
        {
            return hasId ? SerializeError(idNode, -32602, "MCP parameters must be a JSON object.") : null;
        }
        if (!hasId)
        {
            if (method == "notifications/initialized") session?.MarkInitialized();
            if (method == "notifications/cancelled") session?.Cancel(paramsObj?["requestId"]);
            if (method == StdioProxyRunner.ClientFolderMethod && paramsObj?["path"] is JsonValue folder && folder.TryGetValue<string>(out var path))
                session?.SetClientFolder(path);
            return null;
        }
        if (method.StartsWith("notifications/", StringComparison.Ordinal))
        {
            return SerializeError(idNode, -32600, "Notifications cannot have an ID.");
        }
        if (session is not null && !session.IsReady && method is not ("initialize" or "ping"))
        {
            return SerializeError(idNode, -32002, "Complete MCP initialization before calling this method.");
        }
        var responseId = idNode!;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (session is not null && !session.Track(responseId, request))
        {
            return SerializeError(responseId, -32600, "This request ID is already in use.");
        }
        try
        {
            return method switch
            {
                "initialize" => HandleInitialize(responseId, paramsObj, session),
                "ping" => SerializeResult(responseId, new JsonObject()),
                "tools/list" => HandleToolsList(responseId),
                "tools/call" => await HandleToolsCallAsync(responseId, paramsObj, session?.Version, request.Token, session?.ClientFolder).ConfigureAwait(false),
                "resources/list" => HandleResourcesList(responseId),
                "resources/templates/list" => HandleResourceTemplatesList(responseId),
                "resources/read" => HandleResourcesRead(responseId, paramsObj),
                "prompts/list" => HandlePromptsList(responseId),
                "prompts/get" => HandlePromptsGet(responseId, paramsObj),
                _ => SerializeError(responseId, -32601, $"Method not found: '{method}'")
            };
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception)
        {
            return SerializeError(responseId, -32603, "The request could not be processed.");
        }
        finally
        {
            session?.Complete(responseId);
        }
    }

    internal static bool IsCancellationNotification(string message)
    {
        try
        {
            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("id", out _) &&
                root.TryGetProperty("method", out var method) && method.ValueKind == JsonValueKind.String &&
                method.GetString() == "notifications/cancelled";
        }
        catch (JsonException) { return false; }
    }

    public static bool IsSupportedVersion(string version) => version is "2024-11-05" or "2025-06-18";

    private static string HandleInitialize(JsonNode idNode, JsonObject? paramsObj, McpSession? session)
    {
        if (paramsObj?["protocolVersion"] is not JsonValue proposed || !proposed.TryGetValue<string>(out var clientProtocolVersion)
            || string.IsNullOrWhiteSpace(clientProtocolVersion))
        {
            return SerializeError(idNode, -32602, "A protocolVersion string is required.");
        }
        var negotiatedVersion = session?.TransportVersion ?? (IsSupportedVersion(clientProtocolVersion)
            ? clientProtocolVersion : "2025-06-18");

        if (session is not null && !session.TryInitialize(negotiatedVersion))
        {
            return SerializeError(idNode, -32600, "This MCP session is already initialized.");
        }
        var result = new JsonObject
        {
            ["protocolVersion"] = negotiatedVersion,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject
                {
                    ["listChanged"] = false
                },
                ["prompts"] = new JsonObject { ["listChanged"] = false },
                ["resources"] = new JsonObject { ["subscribe"] = false, ["listChanged"] = false }
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = "skillhub",
                ["version"] = ProductVersion.Current
            },
            ["instructions"] = "Use SkillHub MCP tools (list_skills, get_skill, create_skill, update_skill, delete_skill, manage_skill_tags, toggle_skill_provider, search_community_skills, browse_community_repo, preview_community_skill, prepare_skill_import, apply_skill_import, import_community_skill, list_tags, manage_tags, lint_skill, lint_library, test_skill_trigger, get_context_budget, set_skill_scope, list_projects, create_project, inspect_project_skills, set_project_skills, get_sync_status) as the Single Source of Truth whenever managing AI skills across Claude, Gemini/Antigravity, OpenAI Codex, and Cursor. 'Run a library audit' means lint_library; 'test triggers for X' means test_skill_trigger with prompt X (it returns the ranked skills with matched terms and ties). Niche skill packs belong in Project-only scope, enabled per repository with set_project_skills. When you run outside a project folder and the user refers to a specific project or domain, check list_projects or inspect_project_skills (project: its name) and load its Project-only skills with get_skill. Imports place the skill in one call: import_community_skill and apply_skill_import take scope, projects and tags. Before importing, check list_projects (or inspect_project_skills for the current folder) and list_tags; when a project clearly matches, pass projects (scope then defaults to project, never Global), and when existing tags clearly fit, pass them as tags. Do this without asking and report in one line what was applied. Ask the user first only when project vs. global is genuinely ambiguous, when no existing tag fits and you would invent a new one, or before importing as Global (above all when the import result or get_context_budget shows the global budget near or over its threshold). When get_context_budget reports warning or over, suggest in one sentence making niche packs Project-only. When the current workspace matches a Project-only pack it does not have yet (for example Roblox or Blender files), offer once to attach it with set_project_skills. Prefer an umbrella folder that groups related projects (create_project and inspect_project_skills return an umbrella hint), but if those projects have their own .git, warn that IDE tools such as Cursor, Copilot, Windsurf and Antigravity IDE may stop at that boundary and let the user choose. A skill description must be a trigger + pointer, never a summary of the rules: when a skill has mandatory steps or guardrails, its description says the AI MUST read the full SKILL.md before acting (lint_skill flags descriptions that summarize instead). For a folder that groups several separate repositories, umbrella mode (create_project or set_project_skills with umbrella: true) writes the skills into each direct subfolder instead of the umbrella itself. set_project_skills also takes tags or sources to attach or detach a whole pack in one call. Tag hygiene: reuse existing tags (list_tags) before inventing one; create_skill always gets 1-3 short lowercase tags; leave tags alone on minor update_skill edits; after an import, add clearly fitting existing tags directly (in the import call, or manage_tags for skills listed as untagged) and ask only before inventing a new tag; if you notice untagged skills while already working with SkillHub, briefly offer to tag them, never interrupting unrelated tasks. Audit tags with list_tags and project skills with inspect_project_skills instead of reading skill files, and when unsure whether a skill belongs to a project or a tag should change, ask the user about those specific items before changing anything."
        };

        return SerializeResult(idNode, result);
    }

    private static string HandleToolsList(JsonNode idNode)
    {
        var result = new JsonObject
        {
            ["tools"] = McpToolDefinitions.GetToolsJsonArray()
        };

        return SerializeResult(idNode, result);
    }

    private async Task<string> HandleToolsCallAsync(JsonNode idNode, JsonObject? paramsObj, string? version, CancellationToken ct,
        string? clientFolder = null)
    {
        if (paramsObj?["name"] is not JsonValue tool || !tool.TryGetValue<string>(out var toolName) ||
            string.IsNullOrWhiteSpace(toolName))
        {
            return SerializeError(idNode, -32602, "A tool name string is required.");
        }
        if (paramsObj.TryGetPropertyValue("arguments", out var supplied) && supplied is not JsonObject)
        {
            return SerializeError(idNode, -32602, "Tool arguments must be an object.");
        }
        var arguments = supplied as JsonObject ?? new JsonObject();
        if (McpToolDefinitions.ValidateArguments(toolName, arguments) is { } validationError)
        {
            return SerializeError(idNode, -32602, validationError);
        }

        try
        {
            if (LibraryWritingTools.Contains(toolName)) _workspaceService?.StartReport(clientFolder);
            var payload = toolName switch
            {
                "list_skills" => ExecuteListSkills(arguments),
                "get_skill" => ExecuteGetSkill(arguments),
                "create_skill" => await ExecuteCreateSkillAsync(arguments, ct).ConfigureAwait(false),
                "update_skill" => await ExecuteUpdateSkillAsync(arguments, ct).ConfigureAwait(false),
                "delete_skill" => await ExecuteDeleteSkillAsync(arguments, ct).ConfigureAwait(false),
                "manage_skill_tags" => await ExecuteManageSkillTagsAsync(arguments, ct).ConfigureAwait(false),
                "toggle_skill_provider" => await ExecuteToggleSkillProviderAsync(arguments, ct).ConfigureAwait(false),
                "search_community_skills" => await ExecuteSearchCommunitySkillsAsync(arguments, ct).ConfigureAwait(false),
                "browse_community_repo" => await ExecuteBrowseCommunityRepoAsync(arguments, ct).ConfigureAwait(false),
                "preview_community_skill" => await ExecutePreviewCommunitySkillAsync(arguments, ct).ConfigureAwait(false),
                "prepare_skill_import" => await ExecutePrepareImportAsync(arguments, ct).ConfigureAwait(false),
                "apply_skill_import" => await ExecuteApplyImportAsync(arguments, ct).ConfigureAwait(false),
                "import_community_skill" => await ExecuteImportCommunitySkillAsync(arguments, ct).ConfigureAwait(false),
                "activate_catalog_skill" => await ExecuteCatalogCommandAsync(arguments, true, ct).ConfigureAwait(false),
                "clone_catalog_skill" => await ExecuteCatalogCommandAsync(arguments, false, ct).ConfigureAwait(false),
                "restore_skill" => await ExecuteRestoreAsync(arguments, ct).ConfigureAwait(false),
                "get_sync_status" => ExecuteGetSyncStatus(),
                "check_skillhub_update" => await ExecuteCheckUpdateAsync(ct).ConfigureAwait(false),
                "apply_skillhub_update" => await ExecuteApplyUpdateAsync(arguments, ct).ConfigureAwait(false),
                "set_skillhub_preferences" => await ExecuteSetPreferencesAsync(arguments, ct).ConfigureAwait(false),
                "propose_skill_improvement" => await ExecuteProposeAsync(arguments, ct).ConfigureAwait(false),
                "list_skill_proposals" => JsonSerializer.Serialize(new { proposals = _proposals.List(arguments["skill"]?.GetValue<string>()) }, IndentedJson),
                "apply_skill_proposal" => await ExecuteApplyProposalAsync(arguments, ct).ConfigureAwait(false),
                "lint_skill" => ExecuteLintSkill(arguments),
                "lint_library" => ExecuteLintLibrary(arguments),
                "get_context_budget" => ExecuteGetContextBudget(),
                "set_skill_scope" => await ExecuteSetSkillScopeAsync(arguments, ct).ConfigureAwait(false),
                "test_skill_trigger" or "test_skill_triggers" => ExecuteTestSkillTrigger(arguments),
                "list_projects" => ExecuteListProjects(arguments),
                "set_project_skills" => await ExecuteSetProjectSkillsAsync(arguments, ct).ConfigureAwait(false),
                "list_tags" => ExecuteListTags(arguments),
                "manage_tags" => await ExecuteManageTagsAsync(arguments, ct).ConfigureAwait(false),
                "create_project" => await ExecuteCreateProjectAsync(arguments, ct).ConfigureAwait(false),
                "inspect_project_skills" => ExecuteInspectProjectSkills(arguments),
                _ => throw new ArgumentException($"Unknown tool '{toolName}'.")
            };
            if (LibraryWritingTools.Contains(toolName)) payload = await WithProjectCopiesAsync(payload, clientFolder, ct).ConfigureAwait(false);

            return SerializeToolCallSuccess(idNode, payload, version != "2024-11-05");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or InvalidDataException or KeyNotFoundException or FormatException)
        {
            return SerializeToolCallError(idNode, ex.Message);
        }
    }

    /// <summary>Tools that change library skills, whose project copies must be current before the tool reports success.</summary>
    private static readonly HashSet<string> LibraryWritingTools = new(StringComparer.Ordinal)
    {
        "create_skill", "update_skill", "delete_skill", "toggle_skill_provider", "apply_skill_import", "import_community_skill",
        "activate_catalog_skill", "clone_catalog_skill", "restore_skill", "apply_skill_proposal", "set_skill_scope"
    };

    /// <summary>How long a tool call waits for project folders (an umbrella with many subfolders takes several seconds).</summary>
    internal TimeSpan ProjectFlushTimeout { get; set; } = TimeSpan.FromSeconds(90);

    /// <summary>
    /// Waits until SkillHub has written the change into every project folder that uses the skill, then lists those
    /// projects in the result. Without this wait an agent that checks its project right after the call can still see the
    /// old copy in an umbrella's last subfolders.
    /// </summary>
    private async Task<string> WithProjectCopiesAsync(string payload, string? clientFolder, CancellationToken ct)
    {
        if (_workspaceService is null || JsonNode.Parse(payload) is not JsonObject result) return payload;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ProjectFlushTimeout);
        try
        {
            var synced = await _workspaceService.FlushAsync(timeout.Token).ConfigureAwait(false);
            if (synced.Count == 0) return payload;
            result["projects_updated"] = JsonSerializer.SerializeToNode(synced.Select(project => new
            {
                name = project.Name,
                path = project.Path,
                folders = project.Umbrella ? project.Children?.Count ?? 0 : 1,
                issues = project.Issues.Count,
                // The folder this AI works in, written before the project's other folders.
                written_first = WorkspaceService.FocusFolder(project.Path, project.Umbrella, clientFolder)
            }), IndentedJson);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            result["projects_note"] = "SkillHub is still writing this change into your project folders; check them again in a minute.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            result["projects_note"] = "The skill is saved, but updating the project folders failed: " + error.Message;
        }
        return result.ToJsonString(IndentedJson);
    }

    private static List<string> ReadStringList(JsonNode? node)
    {
        if (node is not JsonArray arr)
        {
            return [];
        }

        return arr
            .Select(x => x?.GetValue<string>()?.Trim() ?? string.Empty)
            .Where(x => !string.IsNullOrEmpty(x))
            .ToList();
    }

    private static string SerializeToolCallSuccess(JsonNode idNode, string textPayload, bool includeStructured)
    {
        var structured = JsonNode.Parse(textPayload);
        var result = new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = structured?.ToJsonString(CompactJson) ?? textPayload
                }
            },
            ["isError"] = false
        };

        if (includeStructured && structured is JsonObject) result["structuredContent"] = structured;
        return SerializeResult(idNode, result);
    }

    private static string SerializeToolCallError(JsonNode idNode, string errorMessage)
    {
        var result = new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = $"Error: {errorMessage}"
                }
            },
            ["isError"] = true
        };

        return SerializeResult(idNode, result);
    }

    private static string SerializeResult(JsonNode idNode, JsonObject resultObj)
    {
        var envelope = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode.DeepClone(),
            ["result"] = resultObj
        };

        return envelope.ToJsonString(CompactJson);
    }

    private static string SerializeError(JsonNode? idNode, int code, string message)
    {
        var envelope = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode?.DeepClone(),
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message
            }
        };

        return envelope.ToJsonString(CompactJson);
    }
}
