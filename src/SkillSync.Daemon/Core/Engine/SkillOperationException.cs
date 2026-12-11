namespace SkillSync.Daemon.Core.Engine;

public class SkillConflictException(string message) : InvalidOperationException(message);
