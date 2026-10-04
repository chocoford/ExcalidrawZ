using System.Text.Json;

namespace ExcalidrawZ.Domain.Documents;

public enum FileCheckpointSource
{
    User,
    AiPre,
    AiPost,
    McpPre,
    McpPost,
    RestorePost,
}

public sealed record FileHistoryCheckpoint(
    Guid Id, Guid ContentId, DateTimeOffset UpdatedAt, string Filename,
    FileCheckpointSource Source, string? Description, long ByteCount, int ElementCount, string ContentHash)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayTitle => !string.IsNullOrWhiteSpace(Description) ? Description.Trim() : Source switch
    {
        FileCheckpointSource.AiPost => "AI checkpoint",
        FileCheckpointSource.McpPost => "MCP checkpoint",
        FileCheckpointSource.RestorePost => "Restore checkpoint",
        _ => "Regular checkpoint",
    };

    public static bool HasDrawingChanged(ExcalidrawDocument before, ExcalidrawDocument after) =>
        !SameProperty(before.Root, after.Root, "elements") || !SameProperty(before.Root, after.Root, "files") ||
        !SameProperty(AppState(before.Root), AppState(after.Root), "viewBackgroundColor");

    private static JsonElement AppState(JsonElement root) => root.TryGetProperty("appState", out var state) ? state : default;

    private static bool SameProperty(JsonElement left, JsonElement right, string name)
    {
        bool hasLeft = left.ValueKind == JsonValueKind.Object && left.TryGetProperty(name, out _);
        bool hasRight = right.ValueKind == JsonValueKind.Object && right.TryGetProperty(name, out _);
        return hasLeft == hasRight && (!hasLeft || JsonElement.DeepEquals(left.GetProperty(name), right.GetProperty(name)));
    }
}

public sealed class FileHistoryWindow
{
    public static TimeSpan Interval { get; } = TimeSpan.FromMinutes(10);
    private Guid? checkpointId;
    private DateTimeOffset? startedAt;

    public Guid? CheckpointToUpdate(DateTimeOffset now) => startedAt is { } start && now - start < Interval ? checkpointId : null;

    public void Commit(FileHistoryCheckpoint checkpoint)
    {
        if (checkpointId != checkpoint.Id) startedAt = checkpoint.UpdatedAt;
        checkpointId = checkpoint.Id;
    }

    public void Reset() { checkpointId = null; startedAt = null; }
}
