using Dependinator.UI.Modeling.Dtos;
using Dependinator.UI.Modeling.Sharing;
using Shared;

// Client-side cloud sync: the transports and services that sign in via Clerk and upload/download
// models to the API, including the browser (direct HTTP) and VS Code-hosted (extension proxy)
// variants and the sync state tracking.
namespace Dependinator.UI.Shared.CloudSync;

// Abstraction over all cloud-sync transports used by the app.
interface ICloudSyncService
{
    bool IsAvailable { get; }

    Task<Result<CloudAuthState>> LoginAsync();
    Task<Result<CloudAuthState>> LogoutAsync();
    Task<Result<CloudAuthState>> GetAuthStateAsync();
    Task<Result<CloudModelList>> ListAsync();
    Task<Result<CloudModelMetadata>> PushAsync(string modelPath, ModelDto modelDto);

    // Returns a NotFoundError when no remote model exists for the path.
    Task<Result<PulledModel>> PullAsync(string modelPath);

    // Deletes the remote model for the path; a missing remote copy counts as already deleted.
    Task<Result> DeleteAsync(string modelPath);

    // The user's part of the remote model (its rules and layout as texts); one without a
    // version when the model has none.
    Task<Result<CloudUserPart>> PullUserPartAsync(string modelPath);

    // Sends the user's part, which the cloud stores when its own is still baseVersion (the one
    // files were merged with); else the answer carries the cloud's part to merge with again.
    // branch: the git branch of the code this device shows the model of (CloudUserPart.Branch).
    Task<Result<CloudUserPartResult>> PushUserPartAsync(
        string modelPath,
        string baseVersion,
        ModelFiles files,
        string? branch = null
    );
}

// Fallback implementation used when cloud sync is not supported in the current host.
[Scoped]
class NoCloudSyncService : ICloudSyncService
{
    const string NotAvailableError = "Device sync is not available in this host.";

    static readonly CloudAuthState unavailableState = new(IsAvailable: false, IsAuthenticated: false, User: null);

    public bool IsAvailable => false;

    public Task<Result<CloudAuthState>> LoginAsync() => NotAvailableAsync<CloudAuthState>();

    public Task<Result<CloudAuthState>> LogoutAsync() => NotAvailableAsync<CloudAuthState>();

    public Task<Result<CloudAuthState>> GetAuthStateAsync() =>
        Task.FromResult<Result<CloudAuthState>>(unavailableState);

    public Task<Result<CloudModelList>> ListAsync() => NotAvailableAsync<CloudModelList>();

    public Task<Result<CloudModelMetadata>> PushAsync(string modelPath, ModelDto modelDto) =>
        NotAvailableAsync<CloudModelMetadata>();

    public Task<Result<PulledModel>> PullAsync(string modelPath) => NotAvailableAsync<PulledModel>();

    public Task<Result> DeleteAsync(string modelPath) => Task.FromResult<Result>(new Error(NotAvailableError));

    public Task<Result<CloudUserPart>> PullUserPartAsync(string modelPath) => NotAvailableAsync<CloudUserPart>();

    public Task<Result<CloudUserPartResult>> PushUserPartAsync(
        string modelPath,
        string baseVersion,
        ModelFiles files,
        string? branch = null
    ) => NotAvailableAsync<CloudUserPartResult>();

    static Task<Result<T>> NotAvailableAsync<T>()
        where T : notnull => Task.FromResult<Result<T>>(new Error(NotAvailableError));
}
