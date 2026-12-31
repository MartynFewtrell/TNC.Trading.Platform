using System.Security.Cryptography;
using System.Text;

namespace TNC.Trading.Platform.TestShared.Authentication;

/// <summary>
/// Serializes AppHost startup across test processes and fixtures for one AppHost project.
/// </summary>
/// <remarks>
/// Aspire's coordinated <c>dotnet build</c> of the AppHost's .NET projects can begin as early as testing builder
/// creation or build (<c>DistributedApplicationTestingBuilder.CreateAsync</c>/<c>BuildAsync</c>), and can still be
/// running when <c>DistributedApplication.StartAsync</c> returns. Concurrent test projects share those projects'
/// <c>obj</c>/<c>bin</c> outputs, so overlapping builds fail with file-in-use errors. Hold this exclusive OS file
/// lock from before builder creation until the <c>api</c> and <c>web</c> project resources have launched (the
/// coordinated build completes before project resources launch); resource health waits stay outside it so
/// readiness remains parallel.
/// </remarks>
internal sealed class AppHostStartupLock : IDisposable
{
    private const int WindowsSharingViolation = unchecked((int)0x80070020);
    private const int WindowsLockViolation = unchecked((int)0x80070021);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(250);
    private readonly FileStream lockStream;

    private AppHostStartupLock(FileStream lockStream)
    {
        this.lockStream = lockStream;
    }

    public static async Task<AppHostStartupLock> AcquireAsync(string appHostProjectPath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appHostProjectPath);

        var normalizedPath = Path.GetFullPath(appHostProjectPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();
        var pathHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath)))[..16];
        var lockFilePath = Path.Combine(Path.GetTempPath(), $"tnc-apphost-startup-{pathHash}.lock");

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                // The lock file is intentionally left in place; deleting it would race with other waiters.
                return new AppHostStartupLock(new FileStream(lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
            }
            catch (IOException exception) when (IsLockContention(exception))
            {
                await Task.Delay(RetryDelay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public void Dispose() => lockStream.Dispose();

    private static bool IsLockContention(IOException exception) =>
        exception is not FileNotFoundException and not DirectoryNotFoundException and not PathTooLongException
        && (!OperatingSystem.IsWindows() || exception.HResult is WindowsSharingViolation or WindowsLockViolation);
}
