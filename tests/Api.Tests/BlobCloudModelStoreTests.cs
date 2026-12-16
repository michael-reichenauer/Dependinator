using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace Api.Tests;

public sealed class BlobCloudModelStoreTests : IClassFixture<AzuriteFixture>
{
    readonly AzuriteFixture azuriteFixture;

    public BlobCloudModelStoreTests(AzuriteFixture azuriteFixture)
    {
        this.azuriteFixture = azuriteFixture;
    }

    [Fact]
    public async Task PutAsync_AndGetAsync_ShouldRoundTripModel()
    {
        CloudSyncOptions options = new()
        {
            ContainerName = $"models-{Guid.NewGuid():N}",
            MaxUserQuotaBytes = 1024 * 1024,
            StorageConnectionString = azuriteFixture.ConnectionString,
        };
        BlobCloudModelStore sut = new(Options.Create(options));
        CloudUserInfo user = new("user-1", "user@example.com");
        CloudModelDocument document = new(
            ModelKey: CloudModelPath.CreateKey("/models/test.model"),
            NormalizedPath: "/models/test.model",
            UpdatedUtc: DateTimeOffset.UtcNow,
            ContentHash: "hash",
            CompressedSizeBytes: 4,
            CompressedContentBase64: Convert.ToBase64String([1, 2, 3, 4])
        );

        CloudModelMetadata metadata = await sut.PutAsync(user, document, CancellationToken.None);
        CloudModelDocument? roundTrippedDocument = await sut.GetAsync(user, document.ModelKey, CancellationToken.None);

        Assert.Equal(document.ModelKey, metadata.ModelKey);
        Assert.NotNull(roundTrippedDocument);
        Assert.Equal(document.NormalizedPath, roundTrippedDocument.NormalizedPath);
        Assert.Equal(document.CompressedContentBase64, roundTrippedDocument.CompressedContentBase64);
    }

    [Fact]
    public async Task DeleteAsync_ShouldRemoveModel_AndReportMissingModel()
    {
        CloudSyncOptions options = new()
        {
            ContainerName = $"delete-{Guid.NewGuid():N}",
            MaxUserQuotaBytes = 1024 * 1024,
            StorageConnectionString = azuriteFixture.ConnectionString,
        };
        BlobCloudModelStore sut = new(Options.Create(options));
        CloudUserInfo user = new("user-1", "user@example.com");
        CloudModelDocument document = new(
            ModelKey: CloudModelPath.CreateKey("/models/test.model"),
            NormalizedPath: "/models/test.model",
            UpdatedUtc: DateTimeOffset.UtcNow,
            ContentHash: "hash",
            CompressedSizeBytes: 4,
            CompressedContentBase64: Convert.ToBase64String([1, 2, 3, 4])
        );
        await sut.PutAsync(user, document, CancellationToken.None);

        bool wasDeleted = await sut.DeleteAsync(user, document.ModelKey, CancellationToken.None);
        CloudModelDocument? remainingDocument = await sut.GetAsync(user, document.ModelKey, CancellationToken.None);
        bool wasDeletedAgain = await sut.DeleteAsync(user, document.ModelKey, CancellationToken.None);

        Assert.True(wasDeleted);
        Assert.Null(remainingDocument);
        Assert.False(wasDeletedAgain);
    }

    [Fact]
    public async Task PutAsync_ShouldThrow_WhenQuotaWouldBeExceeded()
    {
        CloudSyncOptions options = new()
        {
            ContainerName = $"quota-{Guid.NewGuid():N}",
            MaxUserQuotaBytes = 3,
            StorageConnectionString = azuriteFixture.ConnectionString,
        };
        BlobCloudModelStore sut = new(Options.Create(options));
        CloudUserInfo user = new("user-1", "user@example.com");
        CloudModelDocument document = new(
            ModelKey: CloudModelPath.CreateKey("/models/test.model"),
            NormalizedPath: "/models/test.model",
            UpdatedUtc: DateTimeOffset.UtcNow,
            ContentHash: "hash",
            CompressedSizeBytes: 4,
            CompressedContentBase64: Convert.ToBase64String([1, 2, 3, 4])
        );

        await Assert.ThrowsAsync<CloudSyncQuotaExceededException>(() =>
            sut.PutAsync(user, document, CancellationToken.None)
        );
    }

    [Fact]
    public async Task PutUserPartAsync_ShouldStoreTheFirstPart_AndListItsVersion()
    {
        (BlobCloudModelStore sut, CloudUserInfo user, CloudModelDocument document) = await StoreWithModelAsync();

        CloudUserPart none = await sut.GetUserPartAsync(user, document.ModelKey, CancellationToken.None);
        CloudUserPartResult result = await sut.PutUserPartAsync(
            user,
            document.ModelKey,
            new CloudUserPartUpdate(document.NormalizedPath, CloudUserPart.NoVersion, "rules 1", "layout 1", "main"),
            CancellationToken.None
        );
        CloudUserPart stored = await sut.GetUserPartAsync(user, document.ModelKey, CancellationToken.None);
        IReadOnlyList<CloudModelMetadata> models = await sut.ListAsync(user, CancellationToken.None);

        Assert.False(none.Exists);
        Assert.True(result.IsStored);
        Assert.True(stored.Exists);
        Assert.Equal(result.Current, stored);
        Assert.Equal(("rules 1", "layout 1", "main"), (stored.Rules, stored.Layout, stored.Branch));
        CloudModelMetadata model = Assert.Single(models);
        Assert.Equal(stored.Version, model.UserPartVersion);
    }

    [Fact]
    public async Task PutUserPartAsync_ShouldStoreOverTheVersionItWasMadeFrom_AndNotOverAnother()
    {
        (BlobCloudModelStore sut, CloudUserInfo user, CloudModelDocument document) = await StoreWithModelAsync();
        CloudUserPartUpdate Update(string baseVersion, string text) =>
            new(document.NormalizedPath, baseVersion, text, text);
        CloudUserPartResult first = await sut.PutUserPartAsync(
            user,
            document.ModelKey,
            Update(CloudUserPart.NoVersion, "1"),
            CancellationToken.None
        );

        CloudUserPartResult second = await sut.PutUserPartAsync(
            user,
            document.ModelKey,
            Update(first.Current.Version, "2"),
            CancellationToken.None
        );
        CloudUserPartResult fromOldVersion = await sut.PutUserPartAsync(
            user,
            document.ModelKey,
            Update(first.Current.Version, "3"),
            CancellationToken.None
        );
        CloudUserPartResult asFirstAgain = await sut.PutUserPartAsync(
            user,
            document.ModelKey,
            Update(CloudUserPart.NoVersion, "4"),
            CancellationToken.None
        );

        Assert.True(second.IsStored);
        Assert.NotEqual(first.Current.Version, second.Current.Version);
        Assert.False(fromOldVersion.IsStored);
        Assert.Equal(second.Current, fromOldVersion.Current);
        Assert.False(asFirstAgain.IsStored);
        Assert.Equal("2", asFirstAgain.Current.Rules);
    }

    [Fact]
    public async Task DeleteAsync_ShouldRemoveTheUserPartToo()
    {
        (BlobCloudModelStore sut, CloudUserInfo user, CloudModelDocument document) = await StoreWithModelAsync();
        await sut.PutUserPartAsync(
            user,
            document.ModelKey,
            new CloudUserPartUpdate(document.NormalizedPath, CloudUserPart.NoVersion, "rules", "layout"),
            CancellationToken.None
        );

        await sut.DeleteAsync(user, document.ModelKey, CancellationToken.None);

        Assert.False((await sut.GetUserPartAsync(user, document.ModelKey, CancellationToken.None)).Exists);
        Assert.Empty(await sut.ListAsync(user, CancellationToken.None));
    }

    async Task<(BlobCloudModelStore, CloudUserInfo, CloudModelDocument)> StoreWithModelAsync()
    {
        CloudSyncOptions options = new()
        {
            ContainerName = $"user-part-{Guid.NewGuid():N}",
            MaxUserQuotaBytes = 1024 * 1024,
            StorageConnectionString = azuriteFixture.ConnectionString,
        };
        BlobCloudModelStore sut = new(Options.Create(options));
        CloudUserInfo user = new("user-1", "user@example.com");
        CloudModelDocument document = new(
            ModelKey: CloudModelPath.CreateKey("/models/test.model"),
            NormalizedPath: "/models/test.model",
            UpdatedUtc: DateTimeOffset.UtcNow,
            ContentHash: "hash",
            CompressedSizeBytes: 4,
            CompressedContentBase64: Convert.ToBase64String([1, 2, 3, 4])
        );
        await sut.PutAsync(user, document, CancellationToken.None);
        return (sut, user, document);
    }

    [Fact]
    public async Task GetAsync_ShouldReturnSameModel_ForDifferentProviderIdsWithSameEmail()
    {
        CloudSyncOptions options = new()
        {
            ContainerName = $"shared-email-{Guid.NewGuid():N}",
            MaxUserQuotaBytes = 1024 * 1024,
            StorageConnectionString = azuriteFixture.ConnectionString,
        };
        BlobCloudModelStore sut = new(Options.Create(options));
        CloudUserInfo browserUser = new("swa-user-123", "user@example.com");
        CloudUserInfo vsCodeUser = new("oid-456", "user@example.com");
        CloudModelDocument document = new(
            ModelKey: CloudModelPath.CreateKey("/models/test.model"),
            NormalizedPath: "/models/test.model",
            UpdatedUtc: DateTimeOffset.UtcNow,
            ContentHash: "hash",
            CompressedSizeBytes: 4,
            CompressedContentBase64: Convert.ToBase64String([1, 2, 3, 4])
        );

        await sut.PutAsync(browserUser, document, CancellationToken.None);
        CloudModelDocument? roundTrippedDocument = await sut.GetAsync(
            vsCodeUser,
            document.ModelKey,
            CancellationToken.None
        );

        Assert.NotNull(roundTrippedDocument);
        Assert.Equal(document.CompressedContentBase64, roundTrippedDocument.CompressedContentBase64);
    }

    [Fact]
    public async Task GetAsync_ShouldKeepModelsSeparated_ForDifferentEmails()
    {
        CloudSyncOptions options = new()
        {
            ContainerName = $"separate-email-{Guid.NewGuid():N}",
            MaxUserQuotaBytes = 1024 * 1024,
            StorageConnectionString = azuriteFixture.ConnectionString,
        };
        BlobCloudModelStore sut = new(Options.Create(options));
        CloudUserInfo firstUser = new("swa-user-123", "first@example.com");
        CloudUserInfo secondUser = new("oid-456", "second@example.com");
        CloudModelDocument document = new(
            ModelKey: CloudModelPath.CreateKey("/models/test.model"),
            NormalizedPath: "/models/test.model",
            UpdatedUtc: DateTimeOffset.UtcNow,
            ContentHash: "hash",
            CompressedSizeBytes: 4,
            CompressedContentBase64: Convert.ToBase64String([1, 2, 3, 4])
        );

        await sut.PutAsync(firstUser, document, CancellationToken.None);
        CloudModelDocument? roundTrippedDocument = await sut.GetAsync(
            secondUser,
            document.ModelKey,
            CancellationToken.None
        );

        Assert.Null(roundTrippedDocument);
    }
}

public sealed class AzuriteFixture : IAsyncLifetime, IDisposable
{
    const string DevStoreAccountName = "devstoreaccount1";
    const string DevStoreAccountKey =
        "Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==";

    Process? process;
    string? tempDirectory;
    readonly ConcurrentQueue<string> standardOutput = new();
    readonly ConcurrentQueue<string> standardError = new();

    public string ConnectionString { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        int blobPort = GetFreePort();
        int queuePort = GetFreePort();
        int tablePort = GetFreePort();
        tempDirectory = Path.Combine(Path.GetTempPath(), $"dependinator-azurite-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirectory);

        (string fileName, string arguments, bool usesNpx) = ResolveCommand(
            blobPort,
            queuePort,
            tablePort,
            tempDirectory
        );
        process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };
        process.OutputDataReceived += (_, e) => EnqueueLine(standardOutput, e.Data);
        process.ErrorDataReceived += (_, e) => EnqueueLine(standardError, e.Data);

        if (!process.Start())
            throw new InvalidOperationException("Failed to start Azurite.");

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        ConnectionString =
            $"DefaultEndpointsProtocol=http;AccountName={DevStoreAccountName};AccountKey={DevStoreAccountKey};BlobEndpoint=http://127.0.0.1:{blobPort}/{DevStoreAccountName};";

        // With the npx fallback the first run also downloads and installs Azurite before
        // the server binds its port, which on a clean npm cache (a CI runner) takes far
        // longer than a plain start-up. Only hold the tight deadline when Azurite is
        // already installed.
        await WaitForPortAsync(blobPort, usesNpx ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(60));
    }

    public Task DisposeAsync()
    {
        Dispose();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        try
        {
            if (process is { HasExited: false })
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Ignore cleanup failures during test teardown.
        }

        if (!string.IsNullOrWhiteSpace(tempDirectory) && Directory.Exists(tempDirectory))
            Directory.Delete(tempDirectory, recursive: true);
    }

    static (string FileName, string Arguments, bool UsesNpx) ResolveCommand(
        int blobPort,
        int queuePort,
        int tablePort,
        string location
    )
    {
        string arguments =
            $"--silent --skipApiVersionCheck --disableProductStyleUrl --location \"{location}\" --blobPort {blobPort} --queuePort {queuePort} --tablePort {tablePort}";
        if (CommandExists("azurite"))
            return ("azurite", arguments, false);

        if (CommandExists("npx"))
            return ("npx", $"--yes azurite {arguments}", true);

        throw new InvalidOperationException("Azurite was not found. Install 'azurite' or ensure 'npx' is available.");
    }

    static bool CommandExists(string commandName)
    {
        string checker = OperatingSystem.IsWindows() ? "where" : "which";
        using Process process = new()
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = checker,
                Arguments = commandName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };

        process.Start();
        process.WaitForExit();
        return process.ExitCode == 0;
    }

    async Task WaitForPortAsync(int port, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow.Add(timeout);
        while (DateTime.UtcNow < deadline)
        {
            if (process is { HasExited: true })
                throw new InvalidOperationException(
                    $"Azurite exited before it started listening on port {port}.{Environment.NewLine}{FormatDiagnostics()}"
                );

            try
            {
                using TcpClient client = new();
                await client.ConnectAsync("127.0.0.1", port);
                return;
            }
            catch
            {
                await Task.Delay(200);
            }
        }

        throw new TimeoutException(
            $"Timed out after {timeout} waiting for Azurite on port {port}. Installing Azurite "
                + $"('npm install -g azurite') avoids the slower 'npx' fallback."
                + $"{Environment.NewLine}{FormatDiagnostics()}"
        );
    }

    static int GetFreePort()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    static void EnqueueLine(ConcurrentQueue<string> queue, string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;

        queue.Enqueue(line);
        while (queue.Count > 50 && queue.TryDequeue(out _)) { }
    }

    string FormatDiagnostics()
    {
        string output = string.Join(Environment.NewLine, standardOutput);
        string error = string.Join(Environment.NewLine, standardError);
        return $"Azurite stdout:{Environment.NewLine}{output}{Environment.NewLine}Azurite stderr:{Environment.NewLine}{error}";
    }
}
