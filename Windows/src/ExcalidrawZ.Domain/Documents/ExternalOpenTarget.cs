using ExcalidrawZ.Domain.Collaboration;

namespace ExcalidrawZ.Domain.Documents;

public enum ExternalOpenKind { Drawing, Library, Image, Collaboration }

/// <summary>File and invitation activation only; authentication callbacks have a separate owner.</summary>
public sealed record ExternalOpenTarget(ExternalOpenKind Kind, string Value)
{
    public static ExternalOpenTarget? Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 32768) return null;
        string path = value.Trim();
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri))
        {
            if (!uri.IsFile)
            {
                if (uri.UserInfo.Length > 0 || !uri.IsDefaultPort || !CollaborationRoomLink.TryParse(path, out _)) return null;
                return new(ExternalOpenKind.Collaboration, uri.AbsoluteUri);
            }
            path = uri.LocalPath;
        }
        try
        {
            string extension = Path.GetExtension(path).ToLowerInvariant();
            ExternalOpenKind? kind = extension switch
            {
                ".excalidraw" or ".json" => ExternalOpenKind.Drawing,
                ".excalidrawlib" => ExternalOpenKind.Library,
                ".png" or ".svg" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".ico" or ".avif" => ExternalOpenKind.Image,
                _ => null,
            };
            return kind is { } supported ? new(supported, Path.GetFullPath(path)) : null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }
}
