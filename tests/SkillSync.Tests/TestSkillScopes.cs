using SkillSync.Daemon.Core.Models;

namespace SkillSync.Tests;

internal static class TestSkillScopes
{
    /// <summary>Project-only: since 1.11 a Global skill is served from the global folders and never copied into a project.</summary>
    public static CanonicalSkillModel ProjectOnly(this CanonicalSkillModel model)
    {
        model.Scope = CanonicalSkillModel.ScopeProject;
        return model;
    }
    /// <summary>Makes every personal skill in the library Project-only, so projects receive their own copies.</summary>
    public static async Task AllProjectOnlyAsync(SkillSync.Daemon.Core.Engine.SyncEngine engine) =>
        await engine.SetScopeAsync(engine.ListSkills().Where(skill => skill.SourceCategory == "user" && !skill.IsCatalogOnly).Select(skill => skill.Name).ToArray(),
            CanonicalSkillModel.ScopeProject, "test");
}
