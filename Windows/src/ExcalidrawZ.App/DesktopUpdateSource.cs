using System.Security.Cryptography;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace ExcalidrawZ.App;

internal sealed class DesktopUpdateSource(Func<VelopackAsset, string, CancellationToken, Task>? receivePackage = null)
    : SimpleWebSource("https://excalidrawz.chocoford.com/downloads/windows/")
{
    internal const string PackageId = "Chocoford.ExcalidrawZ.Windows";
    private const string GitHubReleasePrefix = "/chocoford/ExcalidrawZ/releases/download/";

    internal static string LocalPackagePath(string? packagesDirectory, VelopackAsset asset) =>
        Path.Combine(packagesDirectory ?? throw new IOException("The update packages directory is unavailable."),
            Path.GetFileName(asset.FileName));

    public override Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset asset, string localFile,
        Action<int> progress, CancellationToken cancelToken)
        => receivePackage is null ? base.DownloadReleaseEntry(logger, asset, localFile, progress, cancelToken)
            : receivePackage(asset, localFile, cancelToken);

    internal static async Task<bool> MatchesPackageAsync(Stream file, VelopackAsset asset, CancellationToken token) =>
        file.Length == asset.Size &&
        string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false)),
            asset.SHA256, StringComparison.OrdinalIgnoreCase);

    internal static async Task<bool> MatchesPackageAsync(string path, VelopackAsset asset, CancellationToken token)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            return await MatchesPackageAsync(file, asset, token).ConfigureAwait(false);
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    public override async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel,
        Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
    {
        VelopackAssetFeed feed = await base.GetReleaseFeed(logger, appId, channel, stagingId, latestLocalRelease).ConfigureAwait(false);
        foreach (VelopackAsset asset in feed.Assets)
        {
            if (!string.Equals(asset.PackageId, PackageId, StringComparison.Ordinal) ||
                !Uri.TryCreate(asset.FileName, UriKind.Absolute, out Uri? url) || url.Scheme != Uri.UriSchemeHttps ||
                !url.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || !url.IsDefaultPort || url.UserInfo.Length != 0 ||
                url.Query.Length != 0 || url.Fragment.Length != 0 ||
                url.AbsolutePath != $"{GitHubReleasePrefix}v{asset.Version}/ExcalidrawZ-{asset.Version}-{channel}-{asset.Type.ToString().ToLowerInvariant()}.nupkg" ||
                asset.Type is not (VelopackAssetType.Full or VelopackAssetType.Delta) ||
                asset.SHA256 is not { Length: 64 } hash || !hash.All(Uri.IsHexDigit) || asset.Size <= 0)
            {
                throw new InvalidDataException("The Windows update index contains an invalid package entry.");
            }
            // Velopack's full-download verifier compares SHA-256 with an ordinal comparison.
            asset.SHA256 = hash.ToUpperInvariant();
        }
        return feed;
    }
}
