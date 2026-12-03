namespace ExcalidrawZ.Domain.Documents;

/// <summary>macOS unlock-session policy: app activity extends a ten-minute session.</summary>
public sealed class UnlockedContentSession(TimeProvider? clock = null)
{
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private long lastActivity;
    private bool active;
    public string? RecoveryKey { get; private set; }
    public static TimeSpan IdleTimeout => TimeSpan.FromMinutes(10);
    public void NoteActivity() { lastActivity = time.GetTimestamp(); active = true; }
    public void ActivateRecoveryKey(string key) { RecoveryKey = key; NoteActivity(); }
    public void End() { active = false; RecoveryKey = null; }
    public bool ShouldRelock(bool hasUnlockedContent)
    {
        if (!hasUnlockedContent) { End(); return false; }
        if (!active) { NoteActivity(); return false; }
        return time.GetElapsedTime(lastActivity) >= IdleTimeout;
    }
}
