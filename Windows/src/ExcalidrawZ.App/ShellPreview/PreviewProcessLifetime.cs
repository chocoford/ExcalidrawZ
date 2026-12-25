using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ExcalidrawZ.App.ShellPreview
{
    // Also compiled into the GitHub setup launcher, which still targets .NET Framework.
    internal static class PreviewProcessLifetime
    {
        internal static string StopEventName(string executable)
        {
            return Prefix(executable) + ".Stop";
        }

        internal static string MarkerName(string executable, int processId)
        {
            return Prefix(executable) + "." + processId.ToString(CultureInfo.InvariantCulture);
        }

        internal static void Stop(string executable)
        {
            EventWaitHandle signal;
            if (!TryOpen(StopEventName(executable), out signal)) return;
            using (signal)
            {
                signal.Set();
                var elapsed = Stopwatch.StartNew();
                Process[] processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
                try
                {
                    foreach (Process process in processes)
                    {
                        EventWaitHandle marker;
                        if (!TryOpen(MarkerName(executable, process.Id), out marker)) continue;
                        using (marker)
                        {
                            try { process.WaitForExit(Math.Max(0, 3000 - (int)elapsed.ElapsedMilliseconds)); }
                            catch (InvalidOperationException) { }
                            catch (Win32Exception) { }
                        }
                    }
                }
                finally { foreach (Process process in processes) process.Dispose(); }
            }
        }

        private static bool TryOpen(string name, out EventWaitHandle handle)
        {
#if NET
            EventWaitHandle? opened;
#else
            EventWaitHandle opened;
#endif
            try
            {
                if (EventWaitHandle.TryOpenExisting(name, out opened) && opened != null)
                {
                    handle = opened;
                    return true;
                }
            }
            catch (UnauthorizedAccessException) { }
#if NET
            handle = null!;
#else
            handle = null;
#endif
            return false;
        }

        private static string Prefix(string executable)
        {
            byte[] path = Encoding.UTF8.GetBytes(Path.GetFullPath(executable).ToUpperInvariant());
#if NET
            string id = Convert.ToHexString(SHA256.HashData(path));
#else
            string id;
            using (var hash = SHA256.Create())
                id = BitConverter.ToString(hash.ComputeHash(path)).Replace("-", "");
#endif
            return @"Local\ExcalidrawZ.Preview." + id;
        }
    }
}
