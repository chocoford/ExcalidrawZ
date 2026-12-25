using System.Globalization;
using System.Text.Json;
using System.Xml;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;
using CanvasPanel = Microsoft.UI.Xaml.Controls.Canvas;

namespace ExcalidrawZ.App.Views;

/// <summary>Fits saved scenes using native drawing primitives for history and Explorer.</summary>
internal sealed class FileHistoryScenePreview : Grid
{
    private readonly bool dark;
    private readonly bool explorerPreview;
    private readonly record struct SceneElement(JsonElement Properties, Rect Bounds, Rect FitBounds);

    public FileHistoryScenePreview(double width, double height, ElementTheme theme, bool explorerPreview = false)
    {
        dark = theme == ElementTheme.Dark;
        this.explorerPreview = explorerPreview;
        Width = width;
        Height = height;
        Background = new SolidColorBrush(dark ? Colors.Black : Colors.White);
        IsHitTestVisible = false;
    }

    public async Task ShowDocumentAsync(ExcalidrawDocument document, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Children.Clear();
        JsonElement source = Property(document.Root, "elements");
        if (source.ValueKind != JsonValueKind.Array) return;

        var elements = source.EnumerateArray()
            .Where(element => element.ValueKind == JsonValueKind.Object && Property(element, "isDeleted").ValueKind != JsonValueKind.True)
            .Where(element => !explorerPreview || CanPreview(Text(element, "type")))
            .Select(element =>
            {
                Rect bounds = new(Number(element, "x"), Number(element, "y"),
                    Math.Max(0, Number(element, "width")), Math.Max(0, Number(element, "height")));
                return new SceneElement(element, bounds, explorerPreview ? PreviewBounds(element, bounds) : bounds);
            })
            .ToArray();
        if (elements.Length == 0) return;

        double left = elements.Min(element => element.FitBounds.Left);
        double top = elements.Min(element => element.FitBounds.Top);
        double sceneWidth = Math.Max(1, elements.Max(element => element.FitBounds.Right) - left);
        double sceneHeight = Math.Max(1, elements.Max(element => element.FitBounds.Bottom) - top);
        double scale = Math.Min(Width / sceneWidth, Height / sceneHeight);
        if (!double.IsFinite(scale) || scale <= 0) return;
        double padding = explorerPreview ? 4 : 0;

        CanvasPanel scene = new()
        {
            Width = sceneWidth * scale + 2 * padding,
            Height = sceneHeight * scale + 2 * padding,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = BrushFor(Text(Property(document.Root, "appState"), "viewBackgroundColor")),
        };
        if (explorerPreview) { Width = scene.Width; Height = scene.Height; }
        Clip = new RectangleGeometry { Rect = new Rect(0, 0, Width, Height) };
        Children.Add(scene);
        JsonElement files = Property(document.Root, "files");
        List<(Image View, string DataUrl)> images = [];
        Dictionary<string, string?> previewImageSources = new(StringComparer.Ordinal);
        for (int index = 0; index < elements.Length; index++)
        {
            if (index > 0 && index % 128 == 0)
            {
                await Task.Yield();
                token.ThrowIfCancellationRequested();
            }
            var (element, bounds, _) = elements[index];
            string? type = Text(element, "type");
            double width = bounds.Width * scale, height = bounds.Height * scale;
            FrameworkElement? visual = type switch
            {
                "rectangle" or "diamond" or "ellipse" => ShapeFor(element, type, width, height, scale),
                "line" or "arrow" or "freedraw" => LineFor(element, type, scale),
                "text" => new Grid
                {
                    Children =
                    {
                        Label(DrawingText(element), Number(element, "fontSize", 20) * scale * .8,
                            BrushFor(Text(element, "strokeColor"))),
                    },
                },
                "image" => new Image { Stretch = Stretch.Fill },
                "pdf" => PdfPlaceholder(element, width, height),
                "frame" or "magicframe" when explorerPreview => new Rectangle
                {
                    Stroke = new SolidColorBrush(Themed(Colors.Gray)),
                    StrokeThickness = 1,
                },
                _ => null,
            };
            if (visual is null) continue;
            bool linear = type is "line" or "arrow" or "freedraw";
            if (!linear)
            {
                visual.Width = width;
                visual.Height = height;
                if (explorerPreview)
                    visual.RenderTransform = new RotateTransform { Angle = RotationDegrees(element), CenterX = width / 2, CenterY = height / 2 };
            }
            if (visual is Image image && Text(element, "fileId") is { } id && width > 0 && height > 0 &&
                (!explorerPreview || images.Count < 128))
            {
                if (!previewImageSources.TryGetValue(id, out string? dataUrl))
                {
                    dataUrl = Text(Property(files, id), "dataURL");
                    previewImageSources.Add(id, dataUrl);
                }
                if (dataUrl is not null) images.Add((image, dataUrl));
            }
            CanvasPanel.SetLeft(visual, (bounds.X - left) * scale + padding);
            CanvasPanel.SetTop(visual, (bounds.Y - top) * scale + padding);
            visual.Opacity = Math.Clamp(Number(element, "opacity", 100) / 100, 0, 1);
            scene.Children.Add(visual);
        }

        long remainingPixels = 10_000_000;
        foreach (var (image, dataUrl) in images)
        {
            token.ThrowIfCancellationRequested();
            if (explorerPreview)
            {
                double dpi = XamlRoot?.RasterizationScale ?? 1;
                long pixels = (long)Math.Min(768, Math.Ceiling(image.Width * dpi)) * (long)Math.Min(768, Math.Ceiling(image.Height * dpi));
                if (pixels > remainingPixels) continue;
                remainingPixels -= pixels;
            }
            await LoadImageAsync(image, dataUrl, token);
        }
    }

    private static bool CanPreview(string? type) => type is "rectangle" or "diamond" or "ellipse" or "line" or "arrow" or
        "freedraw" or "text" or "image" or "pdf" or "frame" or "magicframe";

    private string DrawingText(JsonElement element)
    {
        string text = Text(element, "text") ?? "";
        return explorerPreview && text.Length > 16_384 ? text[..16_384] : text;
    }

    private static Rect PreviewBounds(JsonElement element, Rect bounds)
    {
        double radians = RotationDegrees(element) * Math.PI / 180;
        double cos = Math.Cos(radians), sin = Math.Sin(radians);
        var points = Property(element, "points");
        double pivotX = bounds.Width / 2, pivotY = bounds.Height / 2;
        double left = double.PositiveInfinity, top = double.PositiveInfinity,
            right = double.NegativeInfinity, bottom = double.NegativeInfinity;
        void Add(double x, double y)
        {
            double px = bounds.X + pivotX + (x - pivotX) * cos - (y - pivotY) * sin;
            double py = bounds.Y + pivotY + (x - pivotX) * sin + (y - pivotY) * cos;
            left = Math.Min(left, px); right = Math.Max(right, px);
            top = Math.Min(top, py); bottom = Math.Max(bottom, py);
        }

        if (Text(element, "type") is "arrow" or "line" or "freedraw" &&
            points.ValueKind == JsonValueKind.Array && points.GetArrayLength() > 0)
        {
            bool first = true;
            foreach (JsonElement point in points.EnumerateArray())
            {
                if (point.ValueKind != JsonValueKind.Array || point.GetArrayLength() < 2) continue;
                double x = Number(point[0]), y = Number(point[1]);
                if (first) { pivotX = x; pivotY = y; first = false; }
                Add(x, y);
            }
        }
        if (!double.IsFinite(left))
        {
            Add(0, 0); Add(bounds.Width, 0); Add(0, bounds.Height); Add(bounds.Width, bounds.Height);
        }
        double outset = Text(element, "type") == "arrow" ? 10 : Math.Clamp(Number(element, "strokeWidth", 1) / 2, 0, 100);
        return new(left - outset, top - outset, right - left + 2 * outset, bottom - top + 2 * outset);
    }

    private Shape ShapeFor(JsonElement element, string type, double width, double height, double scale)
    {
        JsonElement roundness = Property(element, "roundness");
        double radius = Math.Min(width, height) * .25;
        Shape shape = type switch
        {
            "ellipse" => new Ellipse(),
            "diamond" => new Polygon { Points = [new(width / 2, 0), new(width, height / 2), new(width / 2, height), new(0, height / 2)] },
            _ => new Rectangle
            {
                RadiusX = Number(roundness, "type") switch
                {
                    1 or 2 => radius,
                    3 => Math.Clamp(Number(roundness, "value", 32), 0, radius),
                    _ => 0,
                },
                RenderTransform = new RotateTransform { Angle = Number(element, "angle") * (180 / Math.PI) },
            },
        };
        if (shape is Rectangle rectangle) rectangle.RadiusY = rectangle.RadiusX;
        shape.Fill = BrushFor(Text(element, "backgroundColor"));
        SetStroke(shape, element, scale, dashed: true);
        return shape;
    }

    private CanvasPanel? LineFor(JsonElement element, string type, double scale)
    {
        JsonElement source = Property(element, "points");
        if (source.ValueKind != JsonValueKind.Array) return null;
        PointCollection points = [];
        foreach (JsonElement point in source.EnumerateArray())
        {
            if (point.ValueKind == JsonValueKind.Array && point.GetArrayLength() >= 2)
                points.Add(new Point(Number(point[0]) * scale, Number(point[1]) * scale));
        }
        if (points.Count < 2) return null;
        var line = new Polyline { Points = points, Stretch = Stretch.None };
        SetStroke(line, element, scale, dashed: type != "freedraw");
        line.StrokeStartLineCap = line.StrokeEndLineCap = type == "line" ? PenLineCap.Flat : PenLineCap.Round;
        line.StrokeLineJoin = type == "line" ? PenLineJoin.Miter : PenLineJoin.Round;

        CanvasPanel drawing = new()
        {
            RenderTransform = new RotateTransform
            {
                Angle = RotationDegrees(element),
                CenterX = points[0].X,
                CenterY = points[0].Y,
            },
        };
        drawing.Children.Add(line);
        if (type == "arrow")
        {
            Point end = points[^1], previous = points[^2];
            double angle = Math.Atan2(end.Y - previous.Y, end.X - previous.X);
            Point Arm(double offset) => new(end.X - 10 * scale * Math.Cos(angle + offset), end.Y - 10 * scale * Math.Sin(angle + offset));
            drawing.Children.Add(new Polyline
            {
                Points = [Arm(-Math.PI / 6), end, Arm(Math.PI / 6)],
                Stretch = Stretch.None,
                Stroke = line.Stroke,
                StrokeThickness = line.StrokeThickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
            });
        }
        return drawing;
    }

    private void SetStroke(Shape shape, JsonElement element, double scale, bool dashed)
    {
        shape.Stroke = BrushFor(Text(element, "strokeColor"));
        shape.StrokeThickness = Math.Clamp(Number(element, "strokeWidth", 1) * scale, 0, explorerPreview ? 500 : double.MaxValue);
        if (dashed && Text(element, "strokeStyle") is "dashed" or "dotted" && shape.StrokeThickness > 0)
            shape.StrokeDashArray = [5 / shape.StrokeThickness];
    }

    private Grid PdfPlaceholder(JsonElement element, double width, double height)
    {
        var gray = new SolidColorBrush(Colors.Gray);
        Rectangle outline = new()
        {
            RadiusX = 4, RadiusY = 4, Fill = new SolidColorBrush(Color.FromArgb(26, 128, 128, 128)),
            Stroke = gray, StrokeThickness = 2, StrokeDashArray = [2.5, 2.5],
        };
        double iconSize = Math.Min(40, Math.Min(width, height) * .3);
        StackPanel page = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 3 };
        page.Children.Add(new Rectangle
        {
            Width = iconSize, Height = iconSize, RadiusX = 2, RadiusY = 2,
            Stroke = new SolidColorBrush(Themed(Colors.Red)), StrokeThickness = 2,
        });
        string pageNumber = $"{Number(element, "currentPage", 1):0}/{Number(element, "totalPages", 1):0}";
        page.Children.Add(Label($"PDF\n{AppText.Format("Page_502a795", pageNumber)}", Math.Min(width * .08, 12), gray));
        return new Grid { Children = { outline, page } };
    }

    private static TextBlock Label(string text, double fontSize, Brush foreground) => new()
    {
        Text = text, FontSize = Math.Clamp(fontSize, 1, 300), Foreground = foreground,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center,
    };

    private async Task LoadImageAsync(Image image, string dataUrl, CancellationToken token)
    {
        int separator = dataUrl.IndexOf(',');
        if (separator < 0 || !dataUrl.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) ||
            !dataUrl.AsSpan(0, separator).EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return;
        if (explorerPreview && dataUrl.Length - separator > 12 * 1024 * 1024) return;
        try
        {
            byte[] bytes = await Task.Run(() => Convert.FromBase64String(dataUrl[(separator + 1)..]), token);
            bool svg = dataUrl.StartsWith("data:image/svg+xml", StringComparison.OrdinalIgnoreCase);
            if (explorerPreview && svg && !IsStandaloneSvg(bytes)) return;
            using InMemoryRandomAccessStream stream = new();
            using (DataWriter writer = new(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync().AsTask(token);
                writer.DetachStream();
            }
            stream.Seek(0);
            if (svg)
            {
                SvgImageSource vector = new();
                await vector.SetSourceAsync(stream).AsTask(token);
                image.Source = vector;
            }
            else
            {
                await SetRasterImageAsync(image, stream, token);
            }
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or IOException or System.Runtime.InteropServices.COMException)
        {
            // An unreadable embedded image does not prevent previewing the rest of the scene.
        }
    }

    private static bool IsStandaloneSvg(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2 * 1024 * 1024,
            });
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.ProcessingInstruction) return false;
                if (reader.NodeType != XmlNodeType.Element) continue;
                if (reader.LocalName is "script" or "foreignObject" or "style") return false;
                while (reader.MoveToNextAttribute())
                {
                    string value = reader.Value;
                    if ((reader.LocalName is "href" or "src") && !value.StartsWith('#') ||
                        value.Contains("url(", StringComparison.OrdinalIgnoreCase) && !value.StartsWith("url(#", StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                _ = reader.MoveToElement();
            }
            return true;
        }
        catch (XmlException) { return false; }
    }

    private async Task SetRasterImageAsync(Image image, IRandomAccessStream stream, CancellationToken token)
    {
        double dpi = XamlRoot?.RasterizationScale ?? 1;
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream).AsTask(token);
        if (explorerPreview && (long)decoder.PixelWidth * decoder.PixelHeight > 64_000_000) return;
        uint limit = explorerPreview ? 768u : uint.MaxValue;
        uint width = Math.Min(decoder.PixelWidth, (uint)Math.Clamp(Math.Ceiling(image.Width * dpi), 1, limit));
        uint height = Math.Min(decoder.PixelHeight, (uint)Math.Clamp(Math.Ceiling(image.Height * dpi), 1, limit));
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, dark ? BitmapAlphaMode.Straight : BitmapAlphaMode.Premultiplied,
            new BitmapTransform { ScaledWidth = width, ScaledHeight = height, InterpolationMode = BitmapInterpolationMode.Fant },
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb).AsTask(token);
        byte[] pixels = data.DetachPixelData();
        if (dark)
        {
            for (int index = 0; index < pixels.Length; index += 4)
            {
                int adjustment = DarkAdjustment(pixels[index + 2], pixels[index + 1], pixels[index]);
                int alpha = pixels[index + 3];
                for (int channel = 0; channel < 3; channel++)
                    pixels[index + channel] = (byte)((pixels[index + channel] + adjustment) * alpha / 255);
            }
        }
        using DataWriter writer = new();
        writer.WriteBytes(pixels);
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Bgra8,
            (int)width, (int)height, BitmapAlphaMode.Premultiplied);
        SoftwareBitmapSource raster = new();
        await raster.SetBitmapAsync(bitmap).AsTask(token);
        image.Source = raster;
    }

    private SolidColorBrush BrushFor(string? value)
    {
        if (value is null || !value.StartsWith('#')) return new SolidColorBrush(Colors.Transparent);
        ReadOnlySpan<char> hex = value.AsSpan(1);
        if (hex.Length is not (3 or 6 or 8) ||
            !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
            return new SolidColorBrush(Colors.Transparent);
        if (hex.Length == 3)
            return new SolidColorBrush(Themed(Color.FromArgb(255, (byte)((rgb >> 8) * 17), (byte)(((rgb >> 4) & 15) * 17), (byte)((rgb & 15) * 17))));
        byte alpha = hex.Length == 8 ? (byte)rgb : (byte)255;
        if (hex.Length == 8) rgb >>= 8;
        return new SolidColorBrush(Themed(Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)));
    }

    private Color Themed(Color color)
    {
        if (!dark) return color;
        int adjustment = DarkAdjustment(color.R, color.G, color.B);
        return Color.FromArgb(color.A, (byte)(color.R + adjustment), (byte)(color.G + adjustment), (byte)(color.B + adjustment));
    }

    // Color inversion followed by a half-turn in hue preserves the original hue and inverts lightness.
    private static int DarkAdjustment(int r, int g, int b) => 255 - Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
    private static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;
    private static string? Text(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    private static double Number(JsonElement element, string name, double fallback = 0) => Number(Property(element, name), fallback);
    private static double Number(JsonElement value, double fallback = 0) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double n) && double.IsFinite(n) ? Math.Clamp(n, -1e7, 1e7) : fallback;
    private static double RotationDegrees(JsonElement element) => Math.IEEERemainder(Number(element, "angle"), Math.Tau) * 180 / Math.PI;
}
