using ExcalidrawZ.Domain.Preferences;

namespace ExcalidrawZ.App;

internal sealed class ScreenAnnotationSessionOptions
{
    public required ScreenAnnotationPreferences Preferences { get; init; }
    public Microsoft.UI.Xaml.ElementTheme Theme { get; init; }
    public ScreenAnnotationToolbarPlacement? Placement { get; init; }
    public Windows.Graphics.RectInt32? CaptureRegion { get; init; }
    public Func<Task<string?>>? ChooseFileAsync { get; init; }
    public required Func<ScreenAnnotationPreferences, Task<string?>> SaveAsync { get; init; }
    public required Func<CancellationToken, Task<DesktopCapture>> CaptureAsync { get; init; }
    public required Func<ScreenAnnotationPreferences, Task> PreferencesChangedAsync { get; init; }
    public required Func<ScreenAnnotationToolbarPlacement, Task> PlacementChangedAsync { get; init; }
}
