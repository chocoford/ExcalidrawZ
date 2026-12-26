using ExcalidrawZ.Storage.Documents;
using Windows.Storage.Pickers;

namespace ExcalidrawZ.App;

internal static class RecoveryKeyExport
{
    internal static string CreateText(string key) => $"ExcalidrawZ Recovery Key\n\n{key}\n\nKeep this file somewhere safe. This Recovery Key unlocks locked ExcalidrawZ content if Windows Hello is not available.\n";

    internal static async Task<bool> SaveAsync(nint owner, string key)
    {
        FileSavePicker picker = new() { SuggestedFileName = "ExcalidrawZ Recovery Key", SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeChoices.Add("Text document", [".txt"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, owner);
        if (await picker.PickSaveFileAsync() is not { } file) return false;
        await new AtomicFileDocumentStore().WriteTextAsync(file.Path, CreateText(key));
        return true;
    }
}
