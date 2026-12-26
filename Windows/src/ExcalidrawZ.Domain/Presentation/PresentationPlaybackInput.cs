using System.Globalization;

namespace ExcalidrawZ.Domain.Presentation;

public enum PresentationCommand
{
    None, Next, Previous, First, Last, GoToSlide, ToggleBlackScreen, ToggleWhiteScreen,
    Resume, Exit, ShowOverview, ShowMenu,
}

public readonly record struct PresentationInputAction(PresentationCommand Command, int SlideIndex = -1);
public readonly record struct PresentationPlaybackResult(PresentationNavigation? Navigation = null, bool ShouldExit = false);
public enum PresentationBlankScreen { None, Black, White }

public sealed class PresentationKeyboardInput
{
    public string PendingSlideNumber { get; private set; } = "";
    public void Clear() => PendingSlideNumber = "";

    public PresentationInputAction? HandleKey(string key, int pageCount, bool control = false, bool alt = false,
        bool shift = false, bool repeated = false)
    {
        string normalized = key.ToUpperInvariant();
        if (control || alt)
        {
            Clear();
            return control && !alt && !shift && normalized == "S"
                ? new(repeated ? PresentationCommand.None : PresentationCommand.ShowOverview) : null;
        }
        if (normalized == "APPLICATION" || (shift && normalized == "F10"))
        {
            Clear();
            return new(repeated ? PresentationCommand.None : PresentationCommand.ShowMenu);
        }
        if (!shift && normalized.Length == 1 && char.IsAsciiDigit(normalized[0]))
        {
            if (PendingSlideNumber.Length < 6) PendingSlideNumber += normalized;
            return new(PresentationCommand.None);
        }
        if (normalized == "ENTER" && PendingSlideNumber.Length > 0)
        {
            bool valid = int.TryParse(PendingSlideNumber, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                && number >= 1 && number <= pageCount;
            Clear();
            return new(valid ? PresentationCommand.GoToSlide : PresentationCommand.None, valid ? number - 1 : -1);
        }
        if (normalized == "BACK" && PendingSlideNumber.Length > 0)
        {
            PendingSlideNumber = PendingSlideNumber[..^1];
            return new(PresentationCommand.None);
        }
        PresentationCommand command = normalized switch
        {
            "N" or "ENTER" or "PAGEDOWN" or "RIGHT" or "DOWN" or "SPACE" => PresentationCommand.Next,
            "P" or "PAGEUP" or "LEFT" or "UP" or "BACK" => PresentationCommand.Previous,
            "HOME" => PresentationCommand.First,
            "END" => PresentationCommand.Last,
            "B" or "." => PresentationCommand.ToggleBlackScreen,
            "W" or "," => PresentationCommand.ToggleWhiteScreen,
            "ESCAPE" => PresentationCommand.Exit,
            "G" => PresentationCommand.ShowOverview,
            _ => PresentationCommand.None,
        };
        if (command == PresentationCommand.None) return null;
        Clear();
        if (repeated && command is PresentationCommand.ToggleBlackScreen or PresentationCommand.ToggleWhiteScreen or PresentationCommand.ShowOverview or PresentationCommand.Exit)
            command = PresentationCommand.None;
        return new(command);
    }
}

public sealed class PresentationWheelInput
{
    private int pendingDelta;
    private int lastDirection;
    private TimeSpan lastInput;

    public void Clear() { pendingDelta = 0; lastDirection = 0; }
    public int Push(int delta, TimeSpan now)
    {
        if (delta == 0) return 0;
        int direction = -Math.Sign(delta);
        bool sameScrollBurst = direction == lastDirection && now - lastInput < TimeSpan.FromMilliseconds(180);
        lastInput = now;
        if (sameScrollBurst)
        {
            pendingDelta = 0;
            return 0;
        }
        if (Math.Sign(pendingDelta) != Math.Sign(delta)) pendingDelta = 0;
        pendingDelta = (int)Math.Clamp((long)pendingDelta + delta, -120, 120);
        if (Math.Abs(pendingDelta) < 120) return 0;
        pendingDelta = 0; lastDirection = direction;
        return direction;
    }
}
