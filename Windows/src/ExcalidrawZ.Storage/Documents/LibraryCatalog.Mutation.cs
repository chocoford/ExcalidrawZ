using System.Security.Cryptography;
using System.Text;
namespace ExcalidrawZ.Storage.Documents;
public sealed partial class LibraryCatalog
{
    private MutationLease EnterMutation() => new(database);
    private sealed class MutationLease : IDisposable
    {
        private readonly Mutex mutex;
        internal MutationLease(string path)
        {
            string identity = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + "|" + Path.GetFullPath(path).ToUpperInvariant())));
            mutex = new(false, "ExcalidrawZ.Library." + identity);
            try { if (!mutex.WaitOne(TimeSpan.FromSeconds(30))) { mutex.Dispose(); throw new IOException("Another library operation is still finishing. Try again."); } }
            catch (AbandonedMutexException) { }
        }
        public void Dispose() { mutex.ReleaseMutex(); mutex.Dispose(); }
    }
}
