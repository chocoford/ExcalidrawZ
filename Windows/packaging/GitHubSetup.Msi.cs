using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace ExcalidrawZ.Packaging
{
    internal sealed partial class GitHubSetup
    {
        private const uint InstallUiNone = 2;
        private const int InstallStateDefault = 5;
        private const uint ActionStartMessage = 0x08000000;
        private const uint ActionDataMessage = 0x09000000;
        private const uint ProgressMessage = 0x0A000000;
        private const uint ProgressLogMode = (1u << 8) | (1u << 9) | (1u << 10);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int MsiUiHandler(IntPtr context, uint messageType, uint record);

        [DllImport("msi.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint MsiSetInternalUI(uint level, IntPtr windowHandle);

        [DllImport("msi.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint MsiSetExternalUIRecord(MsiUiHandler handler, uint filter, IntPtr context, IntPtr previousHandler);

        [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint MsiInstallProductW(string packagePath, string properties);

        [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int MsiQueryProductStateW(string productCode);

        [DllImport("msi.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int MsiRecordGetInteger(uint record, uint field);

        [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint MsiRecordGetStringW(uint record, uint field, StringBuilder text, ref uint length);

        private static uint InstallMsi(string package, string destination, Action<InstallationProgress> report)
        {
            uint previousUi = MsiSetInternalUI(InstallUiNone, IntPtr.Zero);
            MsiUiHandler callback = null;
            bool registered = false;
            try
            {
                if (report != null)
                {
                    var tracker = new MsiProgressTracker(report);
                    callback = tracker.OnMessage;
                    registered = MsiSetExternalUIRecord(callback, ProgressLogMode, IntPtr.Zero, IntPtr.Zero) == 0;
                    if (registered) tracker.ReportActivity();
                    else report(new InstallationProgress(InstallationStage.Installing,
                        Local("Installing ExcalidrawZ…", "正在安装 ExcalidrawZ…", "正在安裝 ExcalidrawZ…")));
                }
                return MsiInstallProductW(package, GetMsiInstallProperties(destination));
            }
            finally
            {
                if (registered) MsiSetExternalUIRecord(null, 0, IntPtr.Zero, IntPtr.Zero);
                GC.KeepAlive(callback);
                MsiSetInternalUI(previousUi, IntPtr.Zero);
            }
        }

        private static string GetMsiInstallProperties(string destination)
        {
            Guid product;
            using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("SetupProductCode")))
                product = Guid.Parse(reader.ReadToEnd().Trim());
            // Repair the exact installed product from this embedded MSI. A different product is a normal upgrade.
            bool repair = MsiQueryProductStateW(product.ToString("B").ToUpperInvariant()) == InstallStateDefault;
            string install = "REBOOT=ReallySuppress VELOPACK_INSTALLDIR=\"" + destination + "\"";
            return install + (repair ? " REINSTALL=ALL REINSTALLMODE=vamus" : " REINSTALLMODE=amus");
        }

        private sealed class MsiProgressTracker
        {
            private readonly Action<InstallationProgress> report;
            private string activity = Local("Checking system requirements…", "正在检查安装环境…", "正在檢查安裝環境…");
            private long totalTicks;
            private long completedTicks;
            private int ticksPerAction;
            private bool executing;
            private bool rollingBack;
            private int? lastPercent;

            public MsiProgressTracker(Action<InstallationProgress> report) { this.report = report; }

            public int OnMessage(IntPtr context, uint messageType, uint record)
            {
                if (record == 0) return 0;
                switch (messageType & 0xFF000000)
                {
                    case ActionStartMessage:
                        ticksPerAction = 0;
                        var name = new StringBuilder(96);
                        uint length = (uint)name.Capacity;
                        if (MsiRecordGetStringW(record, 1, name, ref length) == 0) StartAction(name.ToString());
                        break;
                    case ActionDataMessage:
                        if (ticksPerAction > 0) Advance(ticksPerAction);
                        break;
                    case ProgressMessage:
                        UpdateTicks(MsiRecordGetInteger(record, 1), MsiRecordGetInteger(record, 2),
                            MsiRecordGetInteger(record, 3), MsiRecordGetInteger(record, 4));
                        break;
                    default: return 0;
                }
                return 1;
            }

            private void StartAction(string name)
            {
                if (rollingBack) return;
                if (name == "RemoveExistingProducts")
                {
                    UpdateActivity(Local("Checking for earlier versions…", "正在检查并处理旧版本…", "正在檢查並處理舊版本…"));
                    return;
                }
                if (!executing) return;
                switch (name)
                {
                    case "InstallFiles":
                        UpdateActivity(Local("Copying the app files…", "正在复制应用文件…", "正在複製應用程式檔案…"));
                        break;
                    case "CreateShortcuts":
                    case "WriteRegistryValues":
                    case "RegisterProduct":
                    case "PublishProduct":
                        UpdateActivity(Local("Registering the app and shortcuts…", "正在注册应用和快捷方式…", "正在註冊應用程式和捷徑…"));
                        break;
                }
            }

            private void UpdateActivity(string text)
            {
                if (text == activity) return;
                activity = text;
                ReportActivity();
            }

            private void UpdateTicks(int kind, int ticks, int directionOrFlag, int script)
            {
                switch (kind)
                {
                    case 0:
                        totalTicks = Math.Max(0, ticks);
                        completedTicks = 0;
                        ticksPerAction = 0;
                        rollingBack = directionOrFlag == 1;
                        // MSI uses estimated ticks while it prepares the execution script.
                        executing = script == 0 && directionOrFlag == 0;
                        if (rollingBack)
                            activity = Local("Reverting installation changes…", "正在撤销安装更改…", "正在復原安裝變更…");
                        else if (executing)
                            activity = Local("Applying installation changes…", "正在应用安装更改…", "正在套用安裝變更…");
                        else
                            activity = Local("Preparing installation changes…", "正在准备安装更改…", "正在準備安裝變更…");
                        ReportActivity();
                        break;
                    case 1:
                        ticksPerAction = directionOrFlag == 1 ? Math.Max(0, ticks) : 0;
                        break;
                    case 2:
                        Advance(ticks);
                        break;
                    case 3:
                        if (ticks > 0)
                        {
                            totalTicks += ticks;
                            PublishProgress();
                        }
                        break;
                }
            }

            private void Advance(int ticks)
            {
                if (!executing || totalTicks <= 0 || ticks <= 0) return;
                completedTicks += ticks;
                PublishProgress();
            }

            public void ReportActivity() { PublishProgress(true); }

            private void PublishProgress(bool activityChanged = false)
            {
                int? percent = executing && totalTicks > 0 ? (int?)Math.Min(99, 100 * completedTicks / totalTicks) : null;
                if (!activityChanged && percent == lastPercent) return;
                lastPercent = percent;
                report(new InstallationProgress(InstallationStage.Installing, activity, percent));
            }
        }
    }
}
