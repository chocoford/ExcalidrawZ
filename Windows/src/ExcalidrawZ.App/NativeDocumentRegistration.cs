using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace ExcalidrawZ.App;

/// <summary>Per-user unpackaged registration; packaged installs use AppxManifest.xml.</summary>
internal static class NativeDocumentRegistration
{
    internal const string Extension = ".excalidraw";
    internal const string ProgId = "ExcalidrawZ.Drawing";
    internal const string LibraryProgId = "ExcalidrawZ.Library";
    private static readonly string[] ImageExtensions = [".png", ".svg", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".ico", ".avif"];
    private const string Capabilities = @"Software\ExcalidrawZ\Capabilities";
    private const string Classes = @"Software\Classes\";
    private const string PreviewSlot = @"\shellex\{8895B1C6-B41F-4C1C-A562-0D564250836F}";
    private const string PreviewHandlers = @"Software\Microsoft\Windows\CurrentVersion\PreviewHandlers";
    private const string SystemDrawingAssociation = @"SystemFileAssociations\.excalidraw";
    private static string PreviewClassId => "{" + ShellPreview.ExplorerPreviewServer.ClassIdText + "}";

    internal static string? TryRegister()
    {
        try { RegisterCurrentBuild(); return null; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        { return "Drawing file registration could not finish: " + exception.Message; }
    }

    internal static bool RegisterCurrentBuild()
    {
        if (AppProfile.IsDevelopment || HasPackageIdentity()) return false;
        string executable = Environment.ProcessPath ?? throw new IOException(AppText.Get("TheExecutablePathIsUnavailable_2396ea3"));
        using RegistryKey? existing = Registry.ClassesRoot.OpenSubKey(Extension);
        using RegistryKey? choice = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.excalidraw\UserChoice");
        // Claim only a new, unassigned file type. Windows/user choices always retain priority.
        bool unassigned = string.IsNullOrWhiteSpace(existing?.GetValue(null) as string) && choice is null;
        using RegistryKey? library = Registry.ClassesRoot.OpenSubKey(".excalidrawlib");
        using RegistryKey? libraryChoice = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.excalidrawlib\UserChoice");
        using RegistryKey? existingPreview = Registry.ClassesRoot.OpenSubKey(SystemDrawingAssociation + PreviewSlot);
        bool changed = Register(Registry.CurrentUser, executable, unassigned,
            string.IsNullOrWhiteSpace(library?.GetValue(null) as string) && libraryChoice is null,
            registerPreviewFallback: string.IsNullOrWhiteSpace(existingPreview?.GetValue(null) as string));
        if (changed) NotifyShell();
        return changed;
    }

    internal static bool Register(RegistryKey userRoot, string executablePath, bool registerUnassignedExtension,
        bool registerUnassignedLibrary = false, bool registerPreviewFallback = true)
    {
        string executable = Path.GetFullPath(executablePath);
        string icon = DocumentIcon(executable);
        if (!File.Exists(executable) || !executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || executable.Contains('"'))
            throw new IOException(AppText.Get("RunTheDesktopExecutableTo_713c4f1"));
        if (!File.Exists(icon)) throw new FileNotFoundException("The drawing file icon is missing. Rebuild the app assets.", icon);
        string command = OpenCommand(executable);
        string appIcon = $"\"{Path.Combine(Path.GetDirectoryName(executable)!, "Assets", "AppIcon.ico")}\",0";
        bool changed = false;
        void Set(string key, string name, string value)
        {
            using RegistryKey target = userRoot.CreateSubKey(key, writable: true);
            if (target.GetValue(name) is string current && string.Equals(current, value, StringComparison.Ordinal)) return;
            target.SetValue(name, value, RegistryValueKind.String); changed = true;
        }
        Set(Classes + ProgId, "", "Excalidraw drawing");
        Set(Classes + ProgId, "FriendlyTypeName", "Excalidraw drawing");
        Set(Classes + ProgId + @"\DefaultIcon", "", $"\"{icon}\",0");
        Set(Classes + ProgId + @"\shell\open\command", "", command);
        Set(Classes + Extension + @"\OpenWithProgids", ProgId, "");
        if (registerUnassignedExtension) Set(Classes + Extension, "", ProgId);
        string previewClass = Classes + @"CLSID\" + PreviewClassId;
        Set(previewClass, "", ShellPreview.ExplorerPreviewServer.Name);
        Set(previewClass + @"\LocalServer32", "", PreviewCommand(executable));
        Set(previewClass + @"\LocalServer32", "ServerExecutable", executable);
        Set(PreviewHandlers, PreviewClassId, ShellPreview.ExplorerPreviewServer.Name);
        Set(Classes + ProgId + PreviewSlot, "", PreviewClassId);
        // The extension fallback helps when the user chose another default app. Preserve any preview already registered there.
        if (registerPreviewFallback)
        {
            using RegistryKey? preview = userRoot.OpenSubKey(Classes + SystemDrawingAssociation + PreviewSlot);
            if (string.IsNullOrWhiteSpace(preview?.GetValue(null) as string))
                Set(Classes + SystemDrawingAssociation + PreviewSlot, "", PreviewClassId);
        }
        string application = Classes + @"Applications\" + Path.GetFileName(executable);
        Set(application, "FriendlyAppName", "ExcalidrawZ");
        // Explorer's manual "choose this .exe" flow can retain this alias as
        // UserChoice instead of our ProgID. It must show the same document icon.
        Set(application + @"\DefaultIcon", "", $"\"{icon}\",0");
        Set(application + @"\Application", "ApplicationName", "ExcalidrawZ");
        Set(application + @"\Application", "ApplicationIcon", appIcon);
        Set(application + @"\SupportedTypes", Extension, "");
        Set(application + @"\shell\open\command", "", command);
        Set(Capabilities, "ApplicationName", "ExcalidrawZ");
        Set(Capabilities, "ApplicationDescription", "Create and edit Excalidraw drawings.");
        Set(Capabilities, "ApplicationIcon", appIcon);
        Set(Capabilities + @"\FileAssociations", Extension, ProgId);
        Set(Classes + LibraryProgId, "", "Excalidraw library");
        Set(Classes + LibraryProgId + @"\DefaultIcon", "", $"\"{icon}\",0");
        Set(Classes + LibraryProgId + @"\shell\open\command", "", command);
        Set(Classes + @".excalidrawlib\OpenWithProgids", LibraryProgId, "");
        if (registerUnassignedLibrary) Set(Classes + ".excalidrawlib", "", LibraryProgId);
        Set(application + @"\SupportedTypes", ".excalidrawlib", "");
        Set(Capabilities + @"\FileAssociations", ".excalidrawlib", LibraryProgId);
        Set(Classes + "ExcalidrawZ.Image", "", "Open image as Excalidraw drawing");
        Set(Classes + @"ExcalidrawZ.Image\DefaultIcon", "", appIcon);
        Set(Classes + @"ExcalidrawZ.Image\shell\open\command", "", command);
        foreach (string extension in ImageExtensions)
        {
            Set(Classes + extension + @"\OpenWithProgids", "ExcalidrawZ.Image", "");
            Set(application + @"\SupportedTypes", extension, "");
            Set(Capabilities + @"\FileAssociations", extension, "ExcalidrawZ.Image");
        }
        foreach (string scheme in new[] { "excalidrawz", "excalidraw" })
        {
            Set(Classes + scheme, "", "URL:ExcalidrawZ invitation");
            Set(Classes + scheme, "URL Protocol", "");
            Set(Classes + scheme + @"\DefaultIcon", "", appIcon);
            Set(Classes + scheme + @"\shell\open\command", "", command);
            Set(Capabilities + @"\URLAssociations", scheme, scheme);
        }
        Set(@"Software\RegisteredApplications", "ExcalidrawZ", Capabilities);
        return changed;
    }

    internal static bool Unregister(RegistryKey userRoot, string executablePath)
    {
        string command = OpenCommand(Path.GetFullPath(executablePath));
        using (RegistryKey? owner = userRoot.OpenSubKey(Classes + ProgId + @"\shell\open\command"))
            if (!string.Equals(owner?.GetValue(null) as string, command, StringComparison.OrdinalIgnoreCase)) return false;
        UnregisterPreview(userRoot, Path.GetFullPath(executablePath));
        userRoot.DeleteSubKeyTree(Classes + ProgId, throwOnMissingSubKey: false);
        foreach (var (id, extensions) in new[] { (LibraryProgId, new[] { ".excalidrawlib" }), ("ExcalidrawZ.Image", ImageExtensions), ("excalidrawz", Array.Empty<string>()), ("excalidraw", Array.Empty<string>()) })
        {
            using RegistryKey? owner = userRoot.OpenSubKey(Classes + id + @"\shell\open\command");
            if (!string.Equals(owner?.GetValue(null) as string, command, StringComparison.OrdinalIgnoreCase)) continue;
            owner?.Dispose();
            userRoot.DeleteSubKeyTree(Classes + id, throwOnMissingSubKey: false);
            foreach (string extension in extensions)
            { using RegistryKey? openWith = userRoot.OpenSubKey(Classes + extension + @"\OpenWithProgids", writable: true); openWith?.DeleteValue(id, throwOnMissingValue: false); }
        }
        using (RegistryKey? openWith = userRoot.OpenSubKey(Classes + Extension + @"\OpenWithProgids", writable: true))
            openWith?.DeleteValue(ProgId, throwOnMissingValue: false);
        string application = Classes + @"Applications\" + Path.GetFileName(executablePath);
        bool ownsApplication;
        using (RegistryKey? owner = userRoot.OpenSubKey(application + @"\shell\open\command"))
            ownsApplication = string.Equals(owner?.GetValue(null) as string, command, StringComparison.OrdinalIgnoreCase);
        if (ownsApplication) userRoot.DeleteSubKeyTree(application, throwOnMissingSubKey: false);
        userRoot.DeleteSubKeyTree(Capabilities, throwOnMissingSubKey: false);
        using (RegistryKey? registered = userRoot.OpenSubKey(@"Software\RegisteredApplications", writable: true))
            registered?.DeleteValue("ExcalidrawZ", throwOnMissingValue: false);
        // Leave extension mappings/UserChoice intact, including choices made by other apps.
        return true;
    }

    private static void UnregisterPreview(RegistryKey userRoot, string executable)
    {
        string clsidPath = Classes + @"CLSID\" + PreviewClassId;
        using (RegistryKey? server = userRoot.OpenSubKey(clsidPath + @"\LocalServer32"))
            if (!string.Equals(server?.GetValue(null) as string, PreviewCommand(executable), StringComparison.OrdinalIgnoreCase)) return;
        userRoot.DeleteSubKeyTree(clsidPath, throwOnMissingSubKey: false);
        using (RegistryKey? handlers = userRoot.OpenSubKey(PreviewHandlers, writable: true))
            handlers?.DeleteValue(PreviewClassId, throwOnMissingValue: false);
        string keyPath = Classes + SystemDrawingAssociation + PreviewSlot;
        using RegistryKey? preview = userRoot.OpenSubKey(keyPath, writable: true);
        if (string.Equals(preview?.GetValue(null) as string, PreviewClassId, StringComparison.OrdinalIgnoreCase))
            preview?.DeleteValue("", throwOnMissingValue: false);
    }

    private static string PreviewCommand(string executable) => $"\"{executable}\" {ShellPreview.ExplorerPreviewServer.Argument}";
    internal static string DocumentIcon(string executable) => Path.Combine(Path.GetDirectoryName(executable)!, "Assets", "FileTypes", "ExcalidrawDocument.ico");
    internal static string OpenCommand(string executable) => $"\"{executable}\" \"%1\"";
    internal static void NotifyShell() => SHChangeNotify(0x08000000, 0, 0, 0);

    internal static bool HasPackageIdentity()
    {
        try { return Windows.ApplicationModel.Package.Current is not null; }
        catch (InvalidOperationException) { return false; }
        catch (COMException) { return false; }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void SHChangeNotify(uint eventId, uint flags, nint item1, nint item2);
}
