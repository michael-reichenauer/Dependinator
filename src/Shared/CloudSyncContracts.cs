// DTOs and contracts shared between the client and the cloud-sync API (auth state, model metadata,
// quotas, and blob-name sanitization). This project must not reference other Dependinator projects.
namespace Shared;

public sealed record CloudUserInfo(string UserId, string? Email);

public sealed record CloudAuthState(bool IsAvailable, bool IsAuthenticated, CloudUserInfo? User);

// Reserved for a future quota/usage endpoint.
public sealed record CloudSyncQuota(long UsedBytes, long MaxBytes);

// Error payload returned by the API for non-success status codes.
public sealed record ErrorResponse(string Message);

// A model in the cloud is kept in two parts. The snapshot is the model as a device that parses
// the code made it (the document below; ContentHash is the hash of what it is made of). The
// user's part is what people decided about it (rules and layout, as the two texts a shared
// diagram has as files in its repo), which every device changes and merges line by line.
// UserPartVersion: the version of the user's part (CloudUserPart.Version), null while the model
// has none.
public sealed record CloudModelMetadata(
    string ModelKey,
    string NormalizedPath,
    DateTimeOffset UpdatedUtc,
    string ContentHash,
    long CompressedSizeBytes,
    string? UserPartVersion = null
);

public sealed record CloudModelList(IReadOnlyList<CloudModelMetadata> Models);

public sealed record CloudModelDocument(
    string ModelKey,
    string NormalizedPath,
    DateTimeOffset UpdatedUtc,
    string ContentHash,
    long CompressedSizeBytes,
    string CompressedContentBase64
);

// The user's part of a cloud model. Version changes with every stored change of it and is
// "" for a model that has no user's part (yet). Branch: the git branch of the code that the
// device which stored it last showed (null: not known, or not in a repo), so a device on
// another branch can ask before it takes the changes.
public sealed record CloudUserPart(string ModelKey, string Version, string Rules, string Layout, string? Branch = null)
{
    public const string NoVersion = "";

    public bool Exists => Version != NoVersion;
}

// A new user's part for a model. It is stored only when the cloud's version is still
// BaseVersion (the one the sender merged its changes with; NoVersion: the model has none), so
// of two devices that send at the same moment the second one merges again.
public sealed record CloudUserPartUpdate(
    string NormalizedPath,
    string BaseVersion,
    string Rules,
    string Layout,
    string? Branch = null
);

// The answer to an update. IsStored: Current is the sent part with its new version. Not stored:
// Current is what the cloud has, for the sender to merge with and send again.
public sealed record CloudUserPartResult(bool IsStored, CloudUserPart Current);

public static class CloudModelPath
{
    public static string Normalize(string modelPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);

        string normalizedPath = modelPath.Trim().Replace('\\', '/');
        while (normalizedPath.Contains("//", StringComparison.Ordinal))
            normalizedPath = normalizedPath.Replace("//", "/", StringComparison.Ordinal);

        return normalizedPath;
    }

    public static string CreateKey(string modelPath)
    {
        string normalizedPath = Normalize(modelPath);
        return BlobNameSanitizer.SanitizeForBlobName(
            normalizedPath,
            fallbackValue: null,
            parameterName: nameof(modelPath),
            makeLowerCase: true
        );
    }
}
