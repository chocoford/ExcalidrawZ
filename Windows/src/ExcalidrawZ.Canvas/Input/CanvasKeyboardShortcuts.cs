namespace ExcalidrawZ.Canvas.Input;

public static class CanvasKeyboardShortcuts
{
    private static readonly string[] OrderedTools =
    [
        "selection",
        "rectangle",
        "diamond",
        "ellipse",
        "arrow",
        "line",
        "freedraw",
        "text",
        "image",
        "eraser",
        "laser",
        "lasso",
        "hand",
        "frame",
        "embeddable",
        "magicframe",
    ];

    private static readonly Dictionary<string, string> FixedToolKeys =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["e"] = "eraser",
            ["v"] = "selection",
            ["r"] = "rectangle",
            ["d"] = "diamond",
            ["o"] = "ellipse",
            ["a"] = "arrow",
            ["l"] = "line",
            ["p"] = "freedraw",
            ["t"] = "text",
            ["k"] = "laser",
            ["f"] = "frame",
            ["h"] = "hand",
        };

    public static bool TryGetTool(string key, out string? tool)
        => TryGetTool(key, OrderedTools, out tool);

    public static IReadOnlyList<string> GetScreenAnnotationTools(IReadOnlyList<string> orderedTools)
    {
        ArgumentNullException.ThrowIfNull(orderedTools);
        // Match ScreenAnnotationController on macOS, retaining the user's tool order.
        return orderedTools.Where(tool => OrderedTools.Contains(tool) &&
            tool is not ("image" or "frame" or "embeddable" or "magicframe")).Distinct(StringComparer.Ordinal).ToArray();
    }

    public static bool TryGetTool(string key, IReadOnlyList<string> orderedTools, out string? tool)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (key.Length == 1 && char.IsAsciiDigit(key[0]))
        {
            int number = key[0] - '0';
            int index = number == 0 ? 9 : number - 1;
            tool = index < orderedTools.Count ? orderedTools[index] : null;
            if (tool == "lasso") tool = null;
            return tool is not null;
        }

        return FixedToolKeys.TryGetValue(key, out tool);
    }

    public static bool IsToolLockKey(string key) => key == "q";

    // Space must stay in the DOM so keydown/keyup are delivered in order.
    public static bool IsForwardedAction(string key) => key == "escape";

    public static bool IsSupported(string key)
    {
        return TryGetTool(key, out _) || IsToolLockKey(key) || IsForwardedAction(key);
    }
}
