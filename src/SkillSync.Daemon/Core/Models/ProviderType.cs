using System.Text.Json.Serialization;

namespace SkillSync.Daemon.Core.Models;

/// <summary>Where a skill copy lives. Folders, detection and MCP files for each tool are in <c>ProviderRegistry</c>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProviderType
{
    Canonical = 0,
    Claude = 1,
    Gemini = 2,
    Codex = 3
}
