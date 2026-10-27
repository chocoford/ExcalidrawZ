using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ExcalidrawZ.Domain.Documents;

public sealed record DrawingPdfDocument(string Html, double WidthInches, double HeightInches)
{
    public const int MaximumPages = 100;
    public int PageColumns { get; init; } = 1;
    public int PageRows { get; init; } = 1;
    public int PageCount => PageColumns * PageRows;

    public static DrawingPdfDocument FromSvg(string svg) => FromSvg(svg, DrawingPdfOptions.OriginalDrawing);

    public static DrawingPdfDocument FromSvg(string svg, DrawingPdfOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(options.Paper) || !Enum.IsDefined(options.Orientation) || !Enum.IsDefined(options.Pagination) ||
            !double.IsFinite(options.MarginInches) || options.MarginInches < 0 ||
            !double.IsFinite(options.ScalePercent) || options.ScalePercent is < 10 or > 400)
            throw new ArgumentOutOfRangeException(nameof(options));
        using StringReader input = new(svg);
        using XmlReader reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        XElement root = XElement.Load(reader);
        if (root.Name.LocalName != "svg") throw new InvalidDataException("The PDF source is not an SVG image.");
        string[] viewBox = ((string?)root.Attribute("viewBox") ?? string.Empty).Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        if (viewBox.Length != 4 || !double.TryParse(viewBox[0], CultureInfo.InvariantCulture, out double originX) ||
            !double.TryParse(viewBox[1], CultureInfo.InvariantCulture, out double originY) ||
            !double.IsFinite(originX) || !double.IsFinite(originY) ||
            !double.TryParse(viewBox[2], CultureInfo.InvariantCulture, out double width) ||
            !double.TryParse(viewBox[3], CultureInfo.InvariantCulture, out double height) ||
            !double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            throw new InvalidDataException("The PDF source has invalid dimensions.");
        bool drawingSize = options.Paper == DrawingPdfPaper.Drawing;
        double originalScale = Math.Min(1, 19_200 / Math.Max(width, height));
        (double widthInches, double heightInches) = drawingSize
            ? (Math.Max(0.25, width * originalScale / 96), Math.Max(0.25, height * originalScale / 96))
            : options.PaperSizeInches;
        double margin = drawingSize ? 0 : options.MarginInches;
        double contentWidth = (widthInches - margin * 2) * 96;
        double contentHeight = (heightInches - margin * 2) * 96;
        if (contentWidth <= 0 || contentHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "The margins leave no room for the drawing.");
        bool tile = !drawingSize && options.Pagination == DrawingPdfPagination.Tile;
        double scale = tile ? options.ScalePercent / 100 : Math.Min(contentWidth / width, contentHeight / height);
        double columns = tile ? Math.Ceiling(width * scale / contentWidth - 1e-9) : 1;
        double rows = tile ? Math.Ceiling(height * scale / contentHeight - 1e-9) : 1;
        columns = Math.Max(1, columns);
        rows = Math.Max(1, rows);
        if (columns * rows > MaximumPages)
            throw new InvalidDataException($"This layout exceeds {MaximumPages} pages. Reduce the scale, choose larger paper, or fit the drawing on one page.");

        NormalizeSvgNamespaces(root);
        // Reference one SVG symbol from each page, so embedded images/fonts are not duplicated for every tile.
        string symbolId = "pdf-drawing-" + Guid.NewGuid().ToString("N");
        XNamespace svgNamespace = "http://www.w3.org/2000/svg";
        XElement symbol = new(svgNamespace + "symbol", root.Attributes().Where(attribute =>
            (!attribute.IsNamespaceDeclaration || attribute.Value != svgNamespace.NamespaceName) &&
            attribute.Name.LocalName is not ("id" or "width" or "height" or "x" or "y")), root.Nodes());
        symbol.SetAttributeValue("id", symbolId);
        symbol.SetAttributeValue("preserveAspectRatio", "none");
        XElement definitions = new(svgNamespace + "svg", new XAttribute("xmlns", svgNamespace.NamespaceName),
            new XAttribute("class", "source"), new XAttribute("width", "0"), new XAttribute("height", "0"),
            new XElement(svgNamespace + "defs", symbol));
        StringBuilder pages = new();
        for (int row = 0; row < (int)rows; row++)
        {
            for (int column = 0; column < (int)columns; column++)
            {
                double left = tile ? -column * contentWidth : (contentWidth - width * scale) / 2;
                double top = tile ? -row * contentHeight : (contentHeight - height * scale) / 2;
                pages.Append(CultureInfo.InvariantCulture, $"""
                    <section class="page"><div class="viewport"><svg xmlns="http://www.w3.org/2000/svg" class="drawing" viewBox="0 0 {width} {height}" style="left:{left}px;top:{top}px;width:{width * scale}px;height:{height * scale}px"><use href="#{symbolId}" width="{width}" height="{height}" /></svg></div></section>
                    """);
            }
        }
        string pageSize = FormattableString.Invariant($"{widthInches}in {heightInches}in");
        string html = $$"""
            <!doctype html><html><head><meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; font-src data:; style-src 'unsafe-inline';">
            <style>@page { size: {{pageSize}}; margin: 0; }
            html, body { margin: 0; padding: 0; }
            body { width: {{Number(widthInches)}}in; }
            .source { position: absolute; width: 0; height: 0; overflow: hidden; }
            .page { width: {{Number(widthInches)}}in; height: {{Number(heightInches)}}in; position: relative; overflow: hidden; break-inside: avoid; break-after: page; background: white; }
            .page:last-child { break-after: auto; }
            .viewport { position: absolute; left: {{Number(margin)}}in; top: {{Number(margin)}}in; width: {{Number(contentWidth)}}px; height: {{Number(contentHeight)}}px; overflow: hidden; }
            .drawing { display: block; position: absolute; max-width: none; max-height: none; }
            </style></head><body>{{definitions.ToString(SaveOptions.DisableFormatting)}}{{pages}}</body></html>
            """;
        return new(html, widthInches, heightInches) { PageColumns = (int)columns, PageRows = (int)rows };
    }

    private static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);

    private static void NormalizeSvgNamespaces(XElement root)
    {
        const string svgNamespace = "http://www.w3.org/2000/svg";
        foreach (XElement element in root.DescendantsAndSelf())
        {
            // SVG aliases make LINQ to XML emit <ns:path>, which the HTML parser cannot render.
            foreach (XAttribute attribute in element.Attributes().Where(attribute => attribute.Name.NamespaceName == svgNamespace).ToArray())
            {
                if (element.Attribute(attribute.Name.LocalName) is null)
                    element.SetAttributeValue(attribute.Name.LocalName, attribute.Value);
                attribute.Remove();
            }
            foreach (XAttribute alias in element.Attributes().Where(attribute => attribute.IsNamespaceDeclaration &&
                attribute.Name.LocalName != "xmlns" && attribute.Value == svgNamespace).ToArray())
                alias.Remove();
        }
        if (root.Name.NamespaceName == svgNamespace) root.SetAttributeValue("xmlns", svgNamespace);
    }
}
