using System.Text.Json.Serialization;

namespace ExcalidrawZ.Domain.Presentation;

public sealed record PresentationPage(
    [property: JsonPropertyName("frameID")] string FrameId,
    bool IsHidden = false,
    string Transition = "none",
    double TransitionDuration = 0.3,
    string SpeakerNotes = "")
{
    public PresentationPage Normalize() => this with
    {
        Transition = PresentationTransitions.IsSupported(Transition) ? Transition : "none",
        TransitionDuration = double.IsFinite(TransitionDuration) ? Math.Clamp(TransitionDuration, 0.1, 3) : 0.3,
        SpeakerNotes = SpeakerNotes ?? "",
    };
}

public static class PresentationTransitions
{
    public static readonly IReadOnlyList<string> All = Array.AsReadOnly(new[] { "none", "fade", "slide", "zoom" });
    public static bool IsSupported(string? value) => value is "none" or "fade" or "slide" or "zoom";
}

public sealed record PresentationConfiguration
{
    public int Version { get; init; } = 1;
    public IReadOnlyList<PresentationPage> Pages { get; init; } = [];

    public PresentationConfiguration Reconcile(IEnumerable<string> frameIds)
    {
        string[] frames = frameIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray();
        HashSet<string> available = new(frames, StringComparer.Ordinal), included = new(StringComparer.Ordinal);
        List<PresentationPage> pages = [];
        foreach (var page in Pages)
            if (available.Contains(page.FrameId) && included.Add(page.FrameId)) pages.Add(page.Normalize());
        foreach (string id in frames)
            if (included.Add(id)) pages.Add(new(id));
        return new() { Pages = pages.ToArray() };
    }

    public PresentationConfiguration Move(string sourceId, string targetId)
    {
        var pages = Pages.ToList();
        int source = pages.FindIndex(page => page.FrameId == sourceId), target = pages.FindIndex(page => page.FrameId == targetId);
        if (source < 0 || target < 0 || source == target) return this;
        var page = pages[source];
        pages.RemoveAt(source);
        pages.Insert(target, page);
        return this with { Pages = pages.ToArray() };
    }
}

public sealed record PresentationNavigation(int FromIndex, int ToIndex, string Transition, double Duration, bool IsForward);

public sealed class PresentationPlayback
{
    public IReadOnlyList<PresentationPage> Pages { get; }
    public int SelectedIndex { get; private set; }
    public bool IsAtEnd { get; private set; }
    public PresentationBlankScreen BlankScreen { get; private set; }

    public PresentationPlayback(IEnumerable<PresentationPage> pages, string? initialFrameId = null)
    {
        Pages = pages.Where(page => !page.IsHidden).Select(page => page.Normalize()).ToArray();
        if (Pages.Count == 0) throw new ArgumentException("A presentation needs at least one visible page.", nameof(pages));
        int initial = Pages.ToList().FindIndex(page => page.FrameId == initialFrameId);
        SelectedIndex = Math.Max(0, initial);
    }

    public PresentationNavigation? Move(int direction)
    {
        int target = SelectedIndex + Math.Sign(direction);
        if (target < 0 || target >= Pages.Count || target == SelectedIndex) return null;
        // A transition belongs to the boundary used to enter a page, including in reverse.
        var boundary = Pages[direction > 0 ? target : SelectedIndex];
        var navigation = new PresentationNavigation(SelectedIndex, target, boundary.Transition, boundary.TransitionDuration, direction > 0);
        SelectedIndex = target;
        return navigation;
    }

    public PresentationPlaybackResult Execute(PresentationInputAction action)
    {
        switch (action.Command)
        {
            case PresentationCommand.Exit:
                return new(ShouldExit: true);
            case PresentationCommand.Next:
                if (BlankScreen != PresentationBlankScreen.None) { BlankScreen = PresentationBlankScreen.None; return default; }
                if (IsAtEnd) return new(ShouldExit: true);
                if (SelectedIndex == Pages.Count - 1) { IsAtEnd = true; return default; }
                return new(Move(1));
            case PresentationCommand.Previous:
                if (BlankScreen != PresentationBlankScreen.None) { BlankScreen = PresentationBlankScreen.None; return default; }
                if (IsAtEnd) { IsAtEnd = false; return default; }
                return new(Move(-1));
            case PresentationCommand.First:
                return new(GoToSlide(0));
            case PresentationCommand.Last:
                return new(GoToSlide(Pages.Count - 1));
            case PresentationCommand.GoToSlide:
                return new(GoToSlide(action.SlideIndex));
            case PresentationCommand.ToggleBlackScreen:
                BlankScreen = BlankScreen == PresentationBlankScreen.Black ? PresentationBlankScreen.None : PresentationBlankScreen.Black;
                return default;
            case PresentationCommand.ToggleWhiteScreen:
                BlankScreen = BlankScreen == PresentationBlankScreen.White ? PresentationBlankScreen.None : PresentationBlankScreen.White;
                return default;
            case PresentationCommand.Resume:
                BlankScreen = PresentationBlankScreen.None;
                return default;
            default:
                return default;
        }
    }

    private PresentationNavigation? GoToSlide(int index)
    {
        if (index < 0 || index >= Pages.Count) return null;
        IsAtEnd = false; BlankScreen = PresentationBlankScreen.None;
        if (index == SelectedIndex) return null;
        var navigation = new PresentationNavigation(SelectedIndex, index, "none", 0, index > SelectedIndex);
        SelectedIndex = index;
        return navigation;
    }
}
