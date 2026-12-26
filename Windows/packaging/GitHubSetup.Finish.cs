using System;
using System.IO;
using System.Threading.Tasks;

namespace ExcalidrawZ.Packaging
{
    internal sealed partial class GitHubSetup
    {
        private const int DesktopWindow = 8;
        private const int NeedDispatch = 1;
        private const int DesktopDirectory = 16;
        private const int CommonPrograms = 23;
        private const int HideCopyProgressAndErrors = 0x0004 | 0x0400;

        private async Task CompleteInExplorerAsync()
        {
            bool launch = openApp.IsChecked == true;
            bool createShortcut = desktopShortcut.IsChecked == true;
            if (!launch && !createShortcut) return;

            // The desktop Explorer belongs to the signed-in user, even when UAC used another account.
            dynamic windows = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")));
            object location = 0, root = null;
            int windowHandle;
            dynamic window = windows.FindWindowSW(ref location, ref root, DesktopWindow, out windowHandle, NeedDispatch);
            if (window == null)
                throw new InvalidOperationException(Local("Windows Explorer is unavailable. Open ExcalidrawZ from the Start menu.",
                    "Windows 资源管理器不可用。请从「开始」菜单启动 ExcalidrawZ。", "Windows 檔案總管無法使用。請從「開始」功能表啟動 ExcalidrawZ。"));
            dynamic shell = window.Document.Application;

            if (createShortcut) await CreateDesktopShortcutAsync((object)shell);
            if (launch)
                shell.ShellExecute(Path.Combine(installation.Location, AppName + ".exe"), "", installation.Location, "open", 1);
        }

        private static async Task CreateDesktopShortcutAsync(dynamic shell)
        {
            string name = AppName + ".lnk";
            dynamic desktop = shell.NameSpace(DesktopDirectory);
            if (desktop != null && desktop.ParseName(name) != null) return;

            dynamic programs = shell.NameSpace(CommonPrograms);
            dynamic shortcut = programs == null ? null : programs.ParseName(name);
            if (desktop != null && shortcut != null)
            {
                desktop.CopyHere(shortcut, HideCopyProgressAndErrors);
                for (int attempt = 0; attempt < 30; attempt++)
                {
                    await Task.Delay(100);
                    if (desktop.ParseName(name) != null) return;
                }
            }

            throw new IOException(Local("Couldn’t create a desktop shortcut. Clear that option to finish setup.",
                "无法创建桌面快捷方式。取消勾选该选项即可完成安装。", "無法建立桌面捷徑。取消勾選該選項即可完成安裝。"));
        }
    }
}
