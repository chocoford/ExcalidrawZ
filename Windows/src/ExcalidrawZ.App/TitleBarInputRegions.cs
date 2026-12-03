using ExcalidrawZ.Canvas.Input;
using Microsoft.UI.Input;
using Windows.Graphics;

namespace ExcalidrawZ.App;

internal static class TitleBarInputRegions
{
    internal static void Apply(InputNonClientPointerSource input, RectInt32 titleBar, IEnumerable<RectInt32> controls)
    {
        TitleBarDragRegions regions = TitleBarDragRegions.Create(Convert(titleBar), controls.Select(Convert));
        // Own both regions instead of depending on WinUI's implicit caption after page/layout changes.
        input.SetRegionRects(NonClientRegionKind.Passthrough, regions.Passthrough.Select(Convert).ToArray());
        input.SetRegionRects(NonClientRegionKind.Caption, regions.Caption.Select(Convert).ToArray());
    }

    private static TitleBarRegion Convert(RectInt32 rect) => new(rect.X, rect.Y, rect.Width, rect.Height);
    private static RectInt32 Convert(TitleBarRegion rect) => new(rect.X, rect.Y, rect.Width, rect.Height);
}
