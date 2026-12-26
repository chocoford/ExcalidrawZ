namespace ExcalidrawZ.App;

internal static class AppFeatureAvailability
{
    // Creation and management share the same availability as protected-file access.
    internal static bool ContentEncryption => true;
}
