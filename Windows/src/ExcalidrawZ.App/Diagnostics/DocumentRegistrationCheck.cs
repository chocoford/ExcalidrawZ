#if DEBUG
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ExcalidrawZ.App.Diagnostics;

internal static class DocumentRegistrationCheck
{
    internal static object Run()
    {
        string executable = Environment.ProcessPath!;
        string icon = NativeDocumentRegistration.DocumentIcon(executable);
        byte[] bytes = File.ReadAllBytes(icon);
        int frames = BitConverter.ToUInt16(bytes, 4);
        if (BitConverter.ToUInt16(bytes, 0) != 0 || BitConverter.ToUInt16(bytes, 2) != 1 || frames != 10)
            throw new InvalidDataException("The drawing icon is not a multi-resolution ICO.");
        int[] expected = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];
        for (int index = 0; index < frames; index++)
        {
            int position = 6 + index * 16;
            int width = bytes[position] == 0 ? 256 : bytes[position];
            int offset = checked((int)BitConverter.ToUInt32(bytes, position + 12));
            int length = checked((int)BitConverter.ToUInt32(bytes, position + 8));
            if (width != expected[index] || offset < 6 + frames * 16 || length <= 0 || offset + length > bytes.Length)
                throw new InvalidDataException("A drawing icon frame is invalid.");
            nint image = LoadImageW(0, icon, 1, width, width, 0x10);
            if (image == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), $"Windows could not load the {width}px document icon.");
            _ = DestroyIcon(image);
        }
        var scene = ShellPreview.ExplorerPreviewContent.Parse(
            """{"type":"excalidraw","elements":[{"type":"rectangle","x":-10,"y":-5,"width":40,"height":30}]}"""u8);
        if (scene.State != ShellPreview.ExplorerPreviewState.Drawing || scene.Document is null ||
            ShellPreview.ExplorerPreviewContent.Parse("""{"type":"excalidraw","elements":[{"type":"rectangle","isDeleted":true}]}"""u8)
                .State != ShellPreview.ExplorerPreviewState.Empty ||
            ShellPreview.ExplorerPreviewContent.Parse("""{"magic":"EDZENC"}"""u8).State != ShellPreview.ExplorerPreviewState.Locked ||
            ShellPreview.ExplorerPreviewContent.Parse("""{"type":"excalidrawlib","elements":[]}"""u8).State != ShellPreview.ExplorerPreviewState.Unavailable)
            throw new InvalidDataException("Explorer drawing, empty, locked and invalid preview states are inconsistent.");
        string isolatedPath = @"Software\ExcalidrawZ\Diagnostics\FileTypes-" + Guid.NewGuid().ToString("N");
        try
        {
            using RegistryKey root = Registry.CurrentUser.CreateSubKey(isolatedPath, writable: true);
            if (!NativeDocumentRegistration.Register(root, executable, registerUnassignedExtension: true))
                throw new InvalidOperationException("Initial file registration did not write its entries.");
            if (NativeDocumentRegistration.Register(root, executable, registerUnassignedExtension: true))
                throw new InvalidOperationException("Unchanged registration is not idempotent.");
            using (RegistryKey command = root.OpenSubKey(@"Software\Classes\ExcalidrawZ.Drawing\shell\open\command")!)
                if ((string?)command.GetValue(null) != NativeDocumentRegistration.OpenCommand(executable))
                    throw new InvalidOperationException("File registration lost executable or document argument quoting.");
            using (RegistryKey defaultIcon = root.OpenSubKey(@"Software\Classes\ExcalidrawZ.Drawing\DefaultIcon")!)
                if ((string?)defaultIcon.GetValue(null) != $"\"{icon}\",0")
                    throw new InvalidOperationException("File registration did not use the dedicated document icon.");
            const string previewSlot = @"\shellex\{8895B1C6-B41F-4C1C-A562-0D564250836F}";
            string previewClsid = "{" + ShellPreview.ExplorerPreviewServer.ClassIdText + "}";
            string previewServerPath = @"Software\Classes\CLSID\" + previewClsid + @"\LocalServer32";
            string previewFallback = @"Software\Classes\SystemFileAssociations\.excalidraw" + previewSlot;
            using (RegistryKey server = root.OpenSubKey(previewServerPath)!)
                if ((string?)server.GetValue(null) != $"\"{executable}\" --explorer-preview")
                    throw new InvalidOperationException("Explorer is not registered to start the isolated preview server.");
            using (RegistryKey fallback = root.OpenSubKey(previewFallback, writable: true)!)
            {
                if ((string?)fallback.GetValue(null) != previewClsid) throw new InvalidOperationException("The preview fallback is missing.");
                fallback.SetValue("", "{D23A4AAA-593C-47E7-A621-8621447063D9}");
            }
            using (RegistryKey aliasIcon = root.OpenSubKey(@"Software\Classes\Applications\ExcalidrawZ.App.exe\DefaultIcon")!)
                if ((string?)aliasIcon.GetValue(null) != $"\"{icon}\",0")
                    throw new InvalidOperationException("The existing manual Open with alias still uses the application icon.");
            foreach (string id in new[] { NativeDocumentRegistration.LibraryProgId, "ExcalidrawZ.Image", "excalidrawz", "excalidraw" })
            {
                using RegistryKey target = root.OpenSubKey(@"Software\Classes\" + id + @"\shell\open\command")!;
                if ((string?)target.GetValue(null) != NativeDocumentRegistration.OpenCommand(executable)) throw new InvalidOperationException("An external entry lost argument quoting.");
            }
            using (RegistryKey image = root.CreateSubKey(@"Software\Classes\.png")) image.SetValue("", "Other.Image");
            NativeDocumentRegistration.Register(root, executable, registerUnassignedExtension: false);
            using (RegistryKey image = root.OpenSubKey(@"Software\Classes\.png")!)
                if ((string?)image.GetValue(null) != "Other.Image") throw new InvalidOperationException("Registration changed the image's default app.");
            using (RegistryKey extension = root.OpenSubKey(@"Software\Classes\.excalidraw", writable: true)!)
                extension.SetValue("", "Other.Drawing");
            using (RegistryKey choice = root.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.excalidraw\UserChoice"))
                choice.SetValue("ProgId", "Other.Drawing");
            NativeDocumentRegistration.Register(root, executable, registerUnassignedExtension: false);
            using (RegistryKey extension = root.OpenSubKey(@"Software\Classes\.excalidraw")!)
                if ((string?)extension.GetValue(null) != "Other.Drawing") throw new InvalidOperationException("Registration replaced another file association.");
            using (RegistryKey command = root.OpenSubKey(@"Software\Classes\ExcalidrawZ.Drawing\shell\open\command", writable: true)!)
                command.SetValue("", "\"C:\\Newer build\\ExcalidrawZ.App.exe\" \"%1\"");
            if (NativeDocumentRegistration.Unregister(root, executable)) throw new InvalidOperationException("An older build removed a newer build's registration.");
            NativeDocumentRegistration.Register(root, executable, registerUnassignedExtension: false);
            if (!NativeDocumentRegistration.Unregister(root, executable)) throw new InvalidOperationException("The owning build could not unregister itself.");
            using (RegistryKey? server = root.OpenSubKey(previewServerPath))
                if (server is not null) throw new InvalidOperationException("Uninstall left the preview COM server registered.");
            using (RegistryKey fallback = root.OpenSubKey(previewFallback)!)
                if ((string?)fallback.GetValue(null) != "{D23A4AAA-593C-47E7-A621-8621447063D9}")
                    throw new InvalidOperationException("Uninstall removed a different preview provider.");
            using RegistryKey choiceAfter = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.excalidraw\UserChoice")!;
            if ((string?)choiceAfter.GetValue("ProgId") != "Other.Drawing") throw new InvalidOperationException("Unregistration changed UserChoice.");
            return new { success = true, iconFrames = frames, nativeIconSizes = expected, dedicatedDocumentIcon = true,
                idempotent = true, quotedActivation = true, preservesUserChoice = true, ownershipCheckedUninstall = true,
                libraryAndImageEntries = true, invitationProtocols = true, preservesImageDefaults = true,
                explorerPreviewServer = true, preservesOtherPreviewProviders = true, explorerPreviewStates = true };
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(isolatedPath, throwOnMissingSubKey: false); }
    }

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint LoadImageW(nint instance, string path, uint type, int width, int height, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(nint icon);
}
#endif
