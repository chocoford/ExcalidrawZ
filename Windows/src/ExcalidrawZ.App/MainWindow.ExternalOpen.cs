using ExcalidrawZ.Domain.Collaboration;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.App.ViewModels;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly string externalImageDirectory = Path.Combine(Path.GetTempPath(), "ExcalidrawZ", Guid.NewGuid().ToString("N"));
    private readonly HashSet<string> generatedTemporaryDrawings = new(StringComparer.OrdinalIgnoreCase);

    private async Task OpenExternalTargetAsync(ExternalOpenTarget target)
    {
        switch (target.Kind)
        {
            case ExternalOpenKind.Drawing: await OpenDocumentAsync(target.Value); break;
            case ExternalOpenKind.Library: await ImportCanvasLibraryFilesAsync([target.Value]); break;
            case ExternalOpenKind.Image:
                var document = await ExternalImageDocument.ReadAsync(target.Value);
                if (isDisposed) return;
                string stem = Path.GetFileNameWithoutExtension(target.Value);
                string path = Path.Combine(externalImageDirectory, stem + ".excalidraw");
                for (int i = 2; File.Exists(path) || Directory.Exists(path); i++)
                    path = Path.Combine(externalImageDirectory, $"{stem} {i}.excalidraw");
                await documentStore.WriteTextAsync(path, document.ToJson());
                generatedTemporaryDrawings.Add(path);
                if (isDisposed)
                {
                    DisposeGeneratedTemporaryDrawings();
                    return;
                }
                temporaryDocuments.Register(path); AddOrPromoteRecentDocument(path);
                RefreshRecentDocumentNavigationItems(); TemporaryFilesHeader.RefreshVisibility(reveal: true);
                await OpenDocumentAsync(path); break;
            case ExternalOpenKind.Collaboration:
                if (!CollaborationRoomLink.TryParse(target.Value, out var link) || link is null) throw new IOException(AppText.Get("TheInvitationIsInvalid_21cc827"));
                string username = CollaborationNameTextBox.Text.Trim();
                if (string.IsNullOrWhiteSpace(username))
                {
                    ShowPage(MainPage.Collaboration);
                    username = await ShowNameDialogAsync(AppText.Get("YourName_2c6b2e2"), AppText.Get("EnterYourNameForCollaboration_abbd266"), "", AppText.Get("Join_fd30fe6")) ?? "";
                    if (username.Length == 0) return;
                    CollaborationNameTextBox.Text = username;
                }
                CollaborationRoomItem room = new(link.SuggestedName ?? "Untitled", link.RoomId, link.InvitationUrl, IsOwner: false, DateTimeOffset.UtcNow);
                await AddAndEnterRoomAsync(room, username); break;
        }
    }

    private void DeleteGeneratedTemporaryDrawing(string path)
    {
        if (!generatedTemporaryDrawings.Contains(path)) return;
        try { File.Delete(path); }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { System.Diagnostics.Debug.WriteLine(error.Message); return; }
        generatedTemporaryDrawings.Remove(path);
    }

    private void DisposeGeneratedTemporaryDrawings()
    {
        foreach (string path in generatedTemporaryDrawings.ToArray()) DeleteGeneratedTemporaryDrawing(path);
        try { if (Directory.Exists(externalImageDirectory)) Directory.Delete(externalImageDirectory); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(error.Message); }
    }
}
