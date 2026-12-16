using Dependinator.UI.Modeling.Dtos;
using Dependinator.UI.Modeling.Sharing;
using Dependinator.UI.Shared.CloudSync;
using Shared;

namespace Dependinator.UI.Tests.Shared;

// One user's cloud: the snapshot and the user's part of the one model the tests sync
sealed class FakeCloud(string modelPath = FakeCloud.DefaultModelPath) : ICloudSyncService
{
    public const string DefaultModelPath = "/models/sample.sln";

    string ModelPath => modelPath;

    int versions;

    public CloudUserInfo User { get; init; } = new("user-1", "first@example.com");
    public PulledModel? Snapshot { get; private set; }
    public CloudUserPart? UserPart { get; private set; }
    public int SnapshotPushes;
    public int SnapshotPulls;
    public int UserPartPushes;
    public int UserPartPulls;
    public int ListCalls;
    public Error? PushError;
    public Error? UserPartPushError;
    public Error? AuthError;
    public Error? DeleteError;

    // A cloud service from before the user's part: it has no such address
    public bool IsOldService;

    // Called when a device has read the user's part, and before one stores its own: what
    // happens meanwhile on that device or another one
    public Action? OnUserPartPull;
    public Func<Task>? OnUserPartPush;

    public bool IsAvailable => true;

    // As a version from before the user's part stored a model: read back, like every snapshot
    public void StoreSnapshotOnly(ModelDto model)
    {
        CloudModelDocument document = CloudModelSerializer.CreateDocument(ModelPath, model);
        Snapshot = new PulledModel(AssertOk(CloudModelSerializer.ReadModel(document)), document.ContentHash);
    }

    public Task<Result<CloudAuthState>> LoginAsync() => GetAuthStateAsync();

    public Task<Result<CloudAuthState>> LogoutAsync() =>
        Task.FromResult<Result<CloudAuthState>>(new CloudAuthState(true, false, null));

    public Task<Result<CloudAuthState>> GetAuthStateAsync() =>
        Task.FromResult<Result<CloudAuthState>>(AuthError is { } error ? error : new CloudAuthState(true, true, User));

    public Task<Result<CloudModelList>> ListAsync()
    {
        ListCalls++;
        CloudModelMetadata[] models = Snapshot is null ? [] : [Metadata()];
        return Task.FromResult<Result<CloudModelList>>(new CloudModelList(models));
    }

    public Task<Result<CloudModelMetadata>> PushAsync(string modelPath, ModelDto modelDto)
    {
        SnapshotPushes++;
        if (PushError is { } error)
            return Task.FromResult<Result<CloudModelMetadata>>(error);

        CloudModelDocument document = CloudModelSerializer.CreateDocument(modelPath, modelDto);
        Snapshot = new PulledModel(AssertOk(CloudModelSerializer.ReadModel(document)), document.ContentHash);
        return Task.FromResult<Result<CloudModelMetadata>>(Metadata() with { UserPartVersion = null });
    }

    public Task<Result<PulledModel>> PullAsync(string modelPath)
    {
        SnapshotPulls++;
        return Task.FromResult<Result<PulledModel>>(Snapshot is null ? new NotFoundError("No model") : Snapshot);
    }

    public Task<Result> DeleteAsync(string modelPath)
    {
        if (DeleteError is { } error)
            return Task.FromResult<Result>(error);
        Delete();
        return Task.FromResult(Result.Ok);
    }

    public Task<Result<CloudUserPart>> PullUserPartAsync(string modelPath)
    {
        UserPartPulls++;
        if (IsOldService)
            return Task.FromResult<Result<CloudUserPart>>(new NotFoundError("Not found"));
        CloudUserPart part = UserPart ?? new CloudUserPart(Key, CloudUserPart.NoVersion, "", "");
        OnUserPartPull?.Invoke();
        return Task.FromResult<Result<CloudUserPart>>(part);
    }

    public async Task<Result<CloudUserPartResult>> PushUserPartAsync(
        string modelPath,
        string baseVersion,
        ModelFiles files,
        string? branch = null
    )
    {
        if (OnUserPartPush is { } onPush)
            await onPush();
        if (UserPartPushError is { } error)
            return error;
        if ((UserPart?.Version ?? CloudUserPart.NoVersion) != baseVersion)
            return new CloudUserPartResult(false, UserPart ?? new CloudUserPart(Key, CloudUserPart.NoVersion, "", ""));

        UserPartPushes++;
        UserPart = new CloudUserPart(Key, $"version {++versions}", files.Rules, files.Layout, branch);
        return new CloudUserPartResult(true, UserPart);
    }

    public void Delete() => (Snapshot, UserPart) = (null, null);

    string Key => CloudModelPath.CreateKey(ModelPath);

    CloudModelMetadata Metadata() =>
        new(
            Key,
            CloudModelPath.Normalize(ModelPath),
            new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero),
            Snapshot!.ContentHash,
            10,
            UserPart?.Version
        );
}
