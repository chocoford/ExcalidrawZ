namespace ExcalidrawZ.Canvas.Input;

public static class CanvasMenuCommands
{
    public static bool IsSupported(string? command) => command is
        "undo" or "redo" or "select-all" or "delete-selection" or "zoom-in" or "zoom-out" or "zoom-reset" or "zoom-fit";

    public static bool IsWindowCommand(string? command) => command is "new-file" or "open-file" or "save-file" or "close-file" or "print-file";
}
