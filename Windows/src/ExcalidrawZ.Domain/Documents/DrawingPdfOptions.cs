namespace ExcalidrawZ.Domain.Documents;

public enum DrawingPdfPaper { A4, A3, Letter, Legal, Drawing }
public enum DrawingPdfOrientation { Portrait, Landscape }
public enum DrawingPdfPagination { Fit, Tile }

public sealed record DrawingPdfOptions(
    DrawingPdfPaper Paper = DrawingPdfPaper.A4,
    DrawingPdfOrientation Orientation = DrawingPdfOrientation.Portrait,
    DrawingPdfPagination Pagination = DrawingPdfPagination.Fit,
    double MarginInches = 0.5,
    double ScalePercent = 100)
{
    public static DrawingPdfOptions OriginalDrawing { get; } = new(Paper: DrawingPdfPaper.Drawing, MarginInches: 0);

    public (double Width, double Height) PaperSizeInches => Paper switch
    {
        DrawingPdfPaper.A4 => Orient(210 / 25.4, 297 / 25.4),
        DrawingPdfPaper.A3 => Orient(297 / 25.4, 420 / 25.4),
        DrawingPdfPaper.Letter => Orient(8.5, 11),
        DrawingPdfPaper.Legal => Orient(8.5, 14),
        _ => throw new InvalidOperationException("Drawing-sized pages depend on the drawing's dimensions."),
    };

    private (double Width, double Height) Orient(double width, double height)
        => Orientation == DrawingPdfOrientation.Landscape ? (height, width) : (width, height);
}
