using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Xml;
using Microsoft.Win32;

namespace ExcalidrawZ.Packaging
{
    internal sealed partial class GitHubSetup
    {
        private const string PackageId = "Chocoford.ExcalidrawZ.Windows";
        private const string AppExecutable = "ExcalidrawZ.App";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MSI:" + PackageId;
        private const int RestartRequiredExitCode = 3010;
        private static readonly string LocalData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        private static readonly string ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        private static readonly string DefaultLocation = Path.Combine(ProgramFiles, AppName);

        private sealed class InstallationResult
        {
            public readonly string Location;
            public readonly bool RequiresRestart;

            public InstallationResult(string location, bool requiresRestart = false)
            {
                Location = location;
                RequiresRestart = requiresRestart;
            }
        }

        private static InstallationResult RunInstaller(string requestedLocation, Action<InstallationProgress> report = null)
        {
            string destination;
            try
            {
                destination = ValidateLocation(requestedLocation);
                CheckLocationIsWritable(destination);
            }
            catch (UnauthorizedAccessException error)
            {
                throw new IOException(Local(
                    "Setup cannot write to this location. Choose another folder or use the default location.",
                    "安装程序无法写入此位置。请选择其他文件夹，或使用默认位置。",
                    "安裝程式無法寫入此位置。請選擇其他資料夾，或使用預設位置。"), error);
            }
            // Windows Installer will consume the staged package with administrator privileges.
            string work = Path.Combine(ProgramFiles, "ExcalidrawZ-Setup-" + Guid.NewGuid().ToString("N"));
            var access = new DirectorySecurity();
            access.SetAccessRuleProtection(true, false);
            foreach (var identity in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
                access.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(identity, null), FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            Directory.CreateDirectory(work, access);
            string installer = Path.Combine(work, "ExcalidrawZ.msi");
            try
            {
                using (Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream("MachineInstaller"))
                using (Stream target = new FileStream(installer, FileMode.CreateNew, FileAccess.Write))
                {
                    if (source == null) throw new InvalidOperationException("The embedded Velopack installer is missing.");
                    ExtractInstaller(source, target, report);
                }

                destination = ValidateLocation(destination);
                CheckInstalledAppIsClosed(destination);
                uint result = InstallMsi(installer, destination, report);
                if (result == RestartRequiredExitCode) return new InstallationResult(destination, requiresRestart: true);
                if (result != 0)
                    throw new IOException(string.Format(Local("Windows Installer could not complete installation (code {0}).",
                        "Windows Installer 未能完成安装（错误码 {0}）。", "Windows Installer 無法完成安裝（錯誤碼 {0}）。"), result));

                if (report != null) report(new InstallationProgress(InstallationStage.Verifying, Local("Verifying the installed files…",
                    "正在验证安装文件…", "正在驗證安裝檔案…")));
                if (!IsExcalidrawZInstallation(destination))
                    throw new IOException(Local("The installation folder is incomplete.", "安装目录中的文件不完整。", "安裝目錄中的檔案不完整。"));
                VerifyInstalledPayload(destination);
                return new InstallationResult(destination);
            }
            finally
            {
                // Cleanup must not mask the installation result.
                try { File.Delete(installer); Directory.Delete(work); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static void ExtractInstaller(Stream source, Stream target, Action<InstallationProgress> report)
        {
            if (report == null)
            {
                source.CopyTo(target);
                return;
            }

            string activity = Local("Extracting the installation package…", "正在解包安装文件…", "正在解開安裝套件…");
            long length = source.Length;
            report(new InstallationProgress(InstallationStage.Preparing, activity, 0));
            byte[] buffer = new byte[1024 * 1024];
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) != 0)
            {
                target.Write(buffer, 0, read);
                report(new InstallationProgress(InstallationStage.Preparing, activity, (int)(100 * source.Position / length)));
            }
        }

        private static void VerifyInstalledPayload(string destination)
        {
            using (var expected = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("SetupPayload")))
            using (var sha256 = SHA256.Create())
            {
                foreach (string name in new[] { AppExecutable + ".dll", "ExcalidrawZ.Canvas.dll" })
                {
                    string path = Path.Combine(destination, "current", name);
                    if (File.Exists(path))
                    {
                        using (var file = File.OpenRead(path))
                        {
                            string actual = BitConverter.ToString(sha256.ComputeHash(file)).Replace("-", "");
                            if (string.Equals(expected.ReadLine(), actual, StringComparison.OrdinalIgnoreCase)) continue;
                        }
                    }
                    throw new IOException(Local("Setup couldn’t verify the installed files. Close ExcalidrawZ and try again.",
                        "无法确认安装文件已更新。请关闭 ExcalidrawZ 后重试。", "無法確認安裝檔案已更新。請關閉 ExcalidrawZ 後重試。"));
                }
            }
        }

        private static void CheckInstalledAppIsClosed(string destination)
        {
            string installedExe = Path.Combine(destination, "current", AppExecutable + ".exe");
            if (!File.Exists(installedExe)) return;
            ExcalidrawZ.App.ShellPreview.PreviewProcessLifetime.Stop(installedExe);

            Process[] processes = Process.GetProcessesByName(AppExecutable);
            try
            {
                foreach (Process process in processes)
                {
                    bool usesInstallation;
                    try
                    {
                        var module = process.MainModule;
                        usesInstallation = module != null && SamePath(installedExe, module.FileName);
                    }
                    catch (InvalidOperationException) { continue; }
                    catch (Win32Exception) { usesInstallation = true; }
                    if (usesInstallation)
                        throw new IOException(Local("Close ExcalidrawZ before installing again.",
                            "请关闭 ExcalidrawZ 后再安装。", "請關閉 ExcalidrawZ 後再安裝。"));
                }
            }
            finally { foreach (Process process in processes) process.Dispose(); }
        }

        private static void CheckLocationIsWritable(string destination)
        {
            var parent = new DirectoryInfo(destination);
            while (!parent.Exists && parent.Parent != null) parent = parent.Parent;

            // Check file and folder creation using the same privileges as the updater.
            string probe = Path.Combine(parent.FullName, ".ExcalidrawZ-Setup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(probe);
            try
            {
                using (var file = new FileStream(Path.Combine(probe, "write-test"), FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose))
                {
                    file.WriteByte(0);
                }
            }
            finally { Directory.Delete(probe); }
        }

        private static string ValidateLocation(string input)
        {
            string requested = input.Trim().Replace('/', '\\');
            if (requested.Length < 3 || requested[1] != ':' || requested[2] != '\\')
                throw new IOException(Local("Enter a full path on a local drive.", "请输入本地磁盘的完整路径。", "請輸入本機磁碟的完整路徑。"));

            string destination = Path.GetFullPath(requested).TrimEnd('\\');
            string driveRoot = Path.GetPathRoot(destination).TrimEnd('\\');
            if (SamePath(destination, driveRoot) || IsInside(destination, Path.Combine(LocalData, AppName)) ||
                IsInside(destination, Path.Combine(LocalData, AppName + ".Dev")))
                throw new IOException(Local("Choose a separate folder for the installation.", "请选择单独的安装文件夹。", "請選擇獨立的安裝資料夾。"));

            string existing = FindExistingInstallation();
            if (existing != null && !SamePath(destination, existing))
                throw new IOException(Local("ExcalidrawZ is already installed. Uninstall it first to change its location.",
                    "ExcalidrawZ 已安装。如需更换位置，请先卸载。", "ExcalidrawZ 已安裝。如需更換位置，請先解除安裝。"));

            for (var folder = new DirectoryInfo(destination); folder != null; folder = folder.Parent)
            {
                FileAttributes attributes;
                try { attributes = File.GetAttributes(folder.FullName); }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
                if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0)
                    throw new IOException(Local("Choose a regular folder on a local drive.", "请选择本地磁盘上的普通文件夹。", "請選擇本機磁碟上的一般資料夾。"));
            }

            if (!SamePath(destination, existing) && Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
                throw new IOException(Local("Choose a new or empty folder.", "请选择新建或空的文件夹。", "請選擇新建或空白的資料夾。"));
            return destination;
        }

        private static string FindExistingInstallation()
        {
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (RegistryKey key = machine.OpenSubKey(UninstallKey))
            {
                if (key != null)
                {
                    string location = key.GetValue("InstallLocation") as string;
                    // The machine registration also identifies an installation that needs repair.
                    if (!string.IsNullOrWhiteSpace(location)) return location.Trim().TrimEnd('\\');
                }
            }
            return IsExcalidrawZInstallation(DefaultLocation) ? DefaultLocation : null;
        }

        private static bool IsExcalidrawZInstallation(string directory)
        {
            if (!File.Exists(Path.Combine(directory, "Update.exe")) ||
                !File.Exists(Path.Combine(directory, "current", AppExecutable + ".exe"))) return false;
            var manifest = new XmlDocument { XmlResolver = null };
            try { manifest.Load(Path.Combine(directory, @"current\sq.version")); }
            catch (IOException) { return false; }
            catch (XmlException) { return false; }
            XmlNode id = manifest.SelectSingleNode("//*[local-name()='id']");
            return id != null && id.InnerText == PackageId;
        }

        private static bool SamePath(string left, string right)
        {
            return right != null && string.Equals(left, right.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsInside(string path, string root)
        {
            return SamePath(path, root) || path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
        }
    }
}
