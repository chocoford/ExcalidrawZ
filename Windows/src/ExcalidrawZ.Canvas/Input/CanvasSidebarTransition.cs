namespace ExcalidrawZ.Canvas.Input;

public sealed record CanvasSidebarTransition(double From, double To, TimeSpan Duration)
{
    public double GetInset(TimeSpan elapsed)
    {
        if (Duration <= TimeSpan.Zero || elapsed >= Duration) return To;
        double progress = Math.Clamp(elapsed.TotalMilliseconds / Duration.TotalMilliseconds, 0, 1);
        double eased = 1 - Math.Pow(1 - progress, 3);
        return From + (To - From) * eased;
    }

    public bool IsComplete(TimeSpan elapsed) => elapsed >= Duration;
}
