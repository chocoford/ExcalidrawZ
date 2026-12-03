namespace ExcalidrawZ.Domain.Documents;

public enum LibraryItemKind { Group, File }
public enum LibraryItemState { Active, Missing, Deleted }

public sealed record LibraryItem(Guid Id, Guid? ParentId, LibraryItemKind Kind, string Name,
    string RelativePath, string Path, string? Role, LibraryItemState State, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, long? Rank);

public sealed record LibraryItemMetadata(Guid ItemId, string Path, byte[] Content);
