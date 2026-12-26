using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private async void NewFileFromClipboard_Click(object sender, RoutedEventArgs args) =>
        await RunMenuActionAsync(AppText.Get("NewFileFromClipboard_f94206f"), CreateFileFromClipboardAsync);

    private async Task CreateFileFromClipboardAsync()
    {
        if (isDisposed || isCreatingDocument || !CanCreateDrawingHere) return;
        isCreatingDocument = true;
        try
        {
            DataPackageView clipboard = Clipboard.GetContent();
            if (!clipboard.Contains(StandardDataFormats.Bitmap))
                throw new InvalidOperationException(AppText.Get("CopyAnImageToThe_3fcd254"));
            RandomAccessStreamReference reference = await clipboard.GetBitmapAsync();
            using IRandomAccessStreamWithContentType input = await reference.OpenReadAsync();
            if (input.Size > 32 * 1024 * 1024) throw new InvalidOperationException(AppText.Get("TheClipboardImageIsToo_d97e836"));
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(input);
            if (decoder.PixelWidth > 32768 || decoder.PixelHeight > 32768 || (long)decoder.PixelWidth * decoder.PixelHeight > 64_000_000)
                throw new InvalidOperationException(AppText.Get("TheClipboardImageIsToo_d97e836"));
            using SoftwareBitmap bitmap = await decoder.GetSoftwareBitmapAsync();
            using InMemoryRandomAccessStream output = new();
            BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync();
            using Stream stream = output.AsStreamForRead();
            stream.Position = 0;
            byte[] png = new byte[checked((int)output.Size)];
            await stream.ReadExactlyAsync(png);
            if (isDisposed || !await FlushCurrentDocumentAsync()) return;
            ExcalidrawDocument document = ImageDrawingFactory.Create(png, bitmap.PixelWidth is > 0 ? (uint)bitmap.PixelWidth : 0,
                (uint)bitmap.PixelHeight, JsonNode.Parse(preferencesService.Preferences.CreateInitialAppState().GetRawText())!.AsObject());
            InvalidateCurrentDocumentCoverIfNeeded();
            _ = GetWorkspaceForPath(activeGroupPath);
            CreatedLibraryDocument created = await defaultLibraryDocuments.CreateFromDocumentAsync(document, activeGroupPath);
            await RefreshLinkedDocumentFolderAsync(created.Path);
            await OpenDocumentAsync(created.Path);
        }
        finally { isCreatingDocument = false; }
    }
}
