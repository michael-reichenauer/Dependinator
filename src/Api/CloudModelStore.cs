using System.Globalization;
using System.Text.Json;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Options;
using Shared;

namespace Api;

public interface ICloudModelStore
{
    Task<IReadOnlyList<CloudModelMetadata>> ListAsync(CloudUserInfo user, CancellationToken cancellationToken);
    Task<CloudModelDocument?> GetAsync(CloudUserInfo user, string modelKey, CancellationToken cancellationToken);
    Task<CloudModelMetadata> PutAsync(
        CloudUserInfo user,
        CloudModelDocument model,
        CancellationToken cancellationToken
    );
    Task<bool> DeleteAsync(CloudUserInfo user, string modelKey, CancellationToken cancellationToken);

    // The user's part of a model; one with no version when the model has none.
    Task<CloudUserPart> GetUserPartAsync(CloudUserInfo user, string modelKey, CancellationToken cancellationToken);

    // Stores the user's part when the stored one still has the update's base version.
    Task<CloudUserPartResult> PutUserPartAsync(
        CloudUserInfo user,
        string modelKey,
        CloudUserPartUpdate update,
        CancellationToken cancellationToken
    );
}

public sealed class BlobCloudModelStore : ICloudModelStore
{
    const string NormalizedPathMetadataKey = "normalizedpath";
    const string UpdatedUtcMetadataKey = "updatedutc";
    const string ContentHashMetadataKey = "contenthash";
    const string SnapshotExtension = ".json.gz";
    const string UserPartExtension = ".user.json";

    readonly CloudSyncOptions options;
    BlobContainerClient? cachedContainerClient;

    public BlobCloudModelStore(IOptions<CloudSyncOptions> options)
    {
        this.options = options.Value;
    }

    public async Task<CloudModelDocument?> GetAsync(
        CloudUserInfo user,
        string modelKey,
        CancellationToken cancellationToken
    )
    {
        BlobContainerClient containerClient = await GetContainerClientAsync(cancellationToken);
        BlobClient blobClient = containerClient.GetBlobClient(GetBlobName(user, modelKey));

        try
        {
            BlobDownloadResult downloadResult = await blobClient.DownloadContentAsync(cancellationToken);
            byte[] contentBytes = downloadResult.Content.ToArray();
            CloudModelMetadata metadata = ToModelMetadata(
                modelKey,
                downloadResult.Details.Metadata,
                contentBytes.LongLength
            );

            return new CloudModelDocument(
                metadata.ModelKey,
                metadata.NormalizedPath,
                metadata.UpdatedUtc,
                metadata.ContentHash,
                metadata.CompressedSizeBytes,
                Convert.ToBase64String(contentBytes)
            );
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<CloudModelMetadata>> ListAsync(
        CloudUserInfo user,
        CancellationToken cancellationToken
    )
    {
        BlobContainerClient containerClient = await GetContainerClientAsync(cancellationToken);
        string prefix = GetUserPrefix(user);
        List<CloudModelMetadata> models = [];
        Dictionary<string, string> userPartVersions = new(StringComparer.Ordinal);

        await foreach (
            BlobItem blobItem in containerClient.GetBlobsAsync(
                traits: BlobTraits.Metadata,
                states: BlobStates.None,
                prefix: prefix,
                cancellationToken: cancellationToken
            )
        )
        {
            string fileName = blobItem.Name[prefix.Length..];
            if (fileName.EndsWith(UserPartExtension, StringComparison.OrdinalIgnoreCase))
            {
                if (blobItem.Properties.ETag is { } etag)
                    userPartVersions[fileName[..^UserPartExtension.Length]] = ToVersion(etag);
                continue;
            }
            if (!fileName.EndsWith(SnapshotExtension, StringComparison.OrdinalIgnoreCase))
                continue;

            string modelKey = fileName[..^SnapshotExtension.Length];
            models.Add(ToModelMetadata(modelKey, blobItem.Metadata, blobItem.Properties.ContentLength ?? 0));
        }

        return models
            .Select(model => model with { UserPartVersion = userPartVersions.GetValueOrDefault(model.ModelKey) })
            .OrderByDescending(model => model.UpdatedUtc)
            .ToList();
    }

    public async Task<CloudModelMetadata> PutAsync(
        CloudUserInfo user,
        CloudModelDocument model,
        CancellationToken cancellationToken
    )
    {
        byte[] contentBytes = Convert.FromBase64String(model.CompressedContentBase64);
        BlobContainerClient containerClient = await GetContainerClientAsync(cancellationToken);
        string blobName = GetBlobName(user, model.ModelKey);
        BlobClient blobClient = containerClient.GetBlobClient(blobName);
        long otherModelsBytes = await GetUsedBytesAsync(containerClient, user, blobName, cancellationToken);
        long newUsedBytes = otherModelsBytes + contentBytes.LongLength;
        if (newUsedBytes > options.MaxUserQuotaBytes)
            throw new CloudSyncQuotaExceededException(newUsedBytes, options.MaxUserQuotaBytes);

        Dictionary<string, string> metadata = new(StringComparer.Ordinal)
        {
            [NormalizedPathMetadataKey] = model.NormalizedPath,
            [UpdatedUtcMetadataKey] = model.UpdatedUtc.ToString("O", CultureInfo.InvariantCulture),
            [ContentHashMetadataKey] = model.ContentHash,
        };

        using MemoryStream contentStream = new(contentBytes, writable: false);
        await blobClient.UploadAsync(
            contentStream,
            new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = "application/gzip" },
                Metadata = metadata,
            },
            cancellationToken
        );

        return new CloudModelMetadata(
            model.ModelKey,
            model.NormalizedPath,
            model.UpdatedUtc,
            model.ContentHash,
            contentBytes.LongLength
        );
    }

    public async Task<bool> DeleteAsync(CloudUserInfo user, string modelKey, CancellationToken cancellationToken)
    {
        BlobContainerClient containerClient = await GetContainerClientAsync(cancellationToken);
        BlobClient blobClient = containerClient.GetBlobClient(GetBlobName(user, modelKey));
        Response<bool> response = await blobClient.DeleteIfExistsAsync(cancellationToken: cancellationToken);
        await containerClient
            .GetBlobClient(GetUserPartBlobName(user, modelKey))
            .DeleteIfExistsAsync(cancellationToken: cancellationToken);
        return response.Value;
    }

    public async Task<CloudUserPart> GetUserPartAsync(
        CloudUserInfo user,
        string modelKey,
        CancellationToken cancellationToken
    )
    {
        BlobContainerClient containerClient = await GetContainerClientAsync(cancellationToken);
        BlobClient blobClient = containerClient.GetBlobClient(GetUserPartBlobName(user, modelKey));

        try
        {
            BlobDownloadResult download = await blobClient.DownloadContentAsync(cancellationToken);
            StoredUserPart? stored = JsonSerializer.Deserialize<StoredUserPart>(download.Content.ToArray());
            return new CloudUserPart(
                modelKey,
                ToVersion(download.Details.ETag),
                stored?.Rules ?? "",
                stored?.Layout ?? "",
                stored?.Branch
            );
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return new CloudUserPart(modelKey, CloudUserPart.NoVersion, "", "");
        }
    }

    public async Task<CloudUserPartResult> PutUserPartAsync(
        CloudUserInfo user,
        string modelKey,
        CloudUserPartUpdate update,
        CancellationToken cancellationToken
    )
    {
        byte[] contentBytes = JsonSerializer.SerializeToUtf8Bytes(
            new StoredUserPart(update.Rules, update.Layout, update.Branch)
        );
        BlobContainerClient containerClient = await GetContainerClientAsync(cancellationToken);
        string blobName = GetUserPartBlobName(user, modelKey);
        BlobClient blobClient = containerClient.GetBlobClient(blobName);
        long otherBytes = await GetUsedBytesAsync(containerClient, user, blobName, cancellationToken);
        long newUsedBytes = otherBytes + contentBytes.LongLength;
        if (newUsedBytes > options.MaxUserQuotaBytes)
            throw new CloudSyncQuotaExceededException(newUsedBytes, options.MaxUserQuotaBytes);

        // Stored only over the version the sender has seen (or as the first one): the storage
        // checks that as it writes, so two devices at the same moment cannot both win.
        BlobRequestConditions conditions =
            update.BaseVersion == CloudUserPart.NoVersion
                ? new() { IfNoneMatch = ETag.All }
                : new() { IfMatch = new ETag(update.BaseVersion) };
        try
        {
            using MemoryStream contentStream = new(contentBytes, writable: false);
            Response<BlobContentInfo> response = await blobClient.UploadAsync(
                contentStream,
                new BlobUploadOptions
                {
                    HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
                    Conditions = conditions,
                },
                cancellationToken
            );
            return new CloudUserPartResult(
                IsStored: true,
                new CloudUserPart(modelKey, ToVersion(response.Value.ETag), update.Rules, update.Layout, update.Branch)
            );
        }
        catch (RequestFailedException ex) when (ex.Status is 409 or 412)
        {
            return new CloudUserPartResult(IsStored: false, await GetUserPartAsync(user, modelKey, cancellationToken));
        }
    }

    sealed record StoredUserPart(string Rules, string Layout, string? Branch = null);

    // An ETag as it is on a blob and in a listing (the listing gives it without its quotes)
    static string ToVersion(ETag etag) => etag.ToString("H");

    // Cached after the container has been created once; concurrent first calls may
    // create the container twice, which is idempotent.
    async Task<BlobContainerClient> GetContainerClientAsync(CancellationToken cancellationToken)
    {
        BlobContainerClient? containerClient = cachedContainerClient;
        if (containerClient is not null)
            return containerClient;

        BlobServiceClient blobServiceClient = CreateBlobServiceClient();
        containerClient = blobServiceClient.GetBlobContainerClient(options.ContainerName);
        await containerClient.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        cachedContainerClient = containerClient;
        return containerClient;
    }

    BlobServiceClient CreateBlobServiceClient()
    {
        string? connectionString = options.StorageConnectionString;
        if (string.IsNullOrWhiteSpace(connectionString))
            connectionString = Environment.GetEnvironmentVariable("AzureWebJobsStorage");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("No blob storage connection string was configured.");

        return new BlobServiceClient(connectionString);
    }

    // Sums the user's stored bytes, excluding the blob about to be overwritten so the
    // quota check compares against the size after the upload replaces it.
    static async Task<long> GetUsedBytesAsync(
        BlobContainerClient containerClient,
        CloudUserInfo user,
        string excludedBlobName,
        CancellationToken cancellationToken
    )
    {
        long usedBytes = 0;
        string prefix = GetUserPrefix(user);
        await foreach (
            BlobItem blobItem in containerClient.GetBlobsAsync(
                traits: BlobTraits.None,
                states: BlobStates.None,
                prefix: prefix,
                cancellationToken: cancellationToken
            )
        )
        {
            if (string.Equals(blobItem.Name, excludedBlobName, StringComparison.Ordinal))
                continue;

            usedBytes += blobItem.Properties.ContentLength ?? 0;
        }

        return usedBytes;
    }

    static string GetBlobName(CloudUserInfo user, string modelKey) =>
        $"{GetUserPrefix(user)}{modelKey}{SnapshotExtension}";

    static string GetUserPartBlobName(CloudUserInfo user, string modelKey) =>
        $"{GetUserPrefix(user)}{modelKey}{UserPartExtension}";

    static string GetUserPrefix(CloudUserInfo user)
    {
        string storageKey = CloudUserStorageKey.Create(user);
        return $"users/{Uri.EscapeDataString(storageKey)}/models/";
    }

    static CloudModelMetadata ToModelMetadata(
        string modelKey,
        IDictionary<string, string> metadata,
        long compressedSizeBytes
    )
    {
        return new CloudModelMetadata(
            modelKey,
            GetMetadataValue(metadata, NormalizedPathMetadataKey),
            DateTimeOffset.Parse(
                GetMetadataValue(metadata, UpdatedUtcMetadataKey),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind
            ),
            GetMetadataValue(metadata, ContentHashMetadataKey),
            compressedSizeBytes
        );
    }

    static string GetMetadataValue(IDictionary<string, string> metadata, string key)
    {
        if (!metadata.TryGetValue(key, out string? value) || string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"Blob metadata '{key}' was missing.");

        return value;
    }
}
