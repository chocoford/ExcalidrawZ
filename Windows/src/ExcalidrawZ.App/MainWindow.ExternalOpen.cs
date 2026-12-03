using ExcalidrawZ.Domain.Collaboration;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.App.ViewModels;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly string externalImageDirectory = Path.Combine(Path.GetTempPath(), "ExcalidrawZ", Guid.NewGuid().ToString("N"));
    private readonly HashSet<string> generatedTemporaryDrawings = new(StringComparer.OrdinalIgnoreCase);

    private async Task OpenExternalTargetAsync(string value)
    {
        ExternalOpenTarget target = ExternalOpenTarget.Parse(value) ?? throw new IOException("This file or invitation is not supported.");
        switch (target.Kind)
        {
            case ExternalOpenKind.Drawing: await OpenDocumentAsync(target.Value); break;
            case ExternalOpenKind.Library: await ImportCanvasLibraryFilesAsync([target.Value]); break;
            case ExternalOpenKind.Image:
                var document = await ExternalImageDocument.ReadAsync(target.Value);
                Directory.CreateDirectory(externalImageDirectory);
                string path = Path.Combine(externalImageDirectory, Path.GetFileNameWithoutExtension(target.Value) + ".excalidraw");
                for (int i = 2; File.Exists(path); i++) path = Path.Combine(externalImageDirectory, Path.GetFileNameWithoutExtension(target.Value) + $" {i}.excalidraw");
                await documentStore.WriteTextAsync(path, document.ToJson());
                generatedTemporaryDrawings.Add(path); temporaryDocuments.Register(path); AddOrPromoteRecentDocument(path);
                RefreshRecentDocumentNavigationItems(); TemporaryFilesHeader.RefreshVisibility(reveal: true);
                await OpenDocumentAsync(path); break;
            case ExternalOpenKind.Collaboration:
                if (!CollaborationRoomLink.TryParse(target.Value, out var link) || link is null) throw new IOException("The invitation is invalid.");
                string username = CollaborationNameTextBox.Text.Trim();
                if (string.IsNullOrWhiteSpace(username))
                {
                    ShowPage(MainPage.Collaboration);
                    username = await ShowNameDialogAsync("Your name", "Enter your name for collaboration.", "", "Join") ?? "";
                    if (username.Length == 0) return;
                    CollaborationNameTextBox.Text = username;
                }
                CollaborationRoomItem room = new(link.SuggestedName ?? "Untitled", link.RoomId, link.InvitationUrl, IsOwner: false, DateTimeOffset.UtcNow);
                await AddAndEnterRoomAsync(room, username); break;
        }
    }
}
