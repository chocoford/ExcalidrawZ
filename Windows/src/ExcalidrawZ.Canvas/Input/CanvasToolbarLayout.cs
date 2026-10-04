namespace ExcalidrawZ.Canvas.Input;

public static class CanvasToolbarLayout
{
    public static int GetPrimaryCount(double availableWidth, IReadOnlyList<double> toolWidths,
        double lockWidth, double groupChrome, double overflowWidth, double spacing, double moreToolsWidth = 0)
    {
        foreach (int count in new[] { toolWidths.Count, Math.Min(9, toolWidths.Count), Math.Min(6, toolWidths.Count) }.Distinct())
        {
            bool overflow = count < toolWidths.Count;
            double requiredWidth = lockWidth + groupChrome + toolWidths.Take(count).Sum() +
                (overflow ? overflowWidth + spacing * 2 : spacing) +
                (moreToolsWidth > 0 ? moreToolsWidth + spacing : 0);
            if (requiredWidth <= availableWidth) return count;
        }
        return 0;
    }
}
