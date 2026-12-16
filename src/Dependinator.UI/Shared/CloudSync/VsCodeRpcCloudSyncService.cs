using Dependinator.Core;
using Dependinator.Core.CloudSync;
using Dependinator.UI.Modeling.Dtos;
using Dependinator.UI.Modeling.Sharing;
using Shared;

namespace Dependinator.UI.Shared.CloudSync;

// Cloud sync transport used when the app runs inside the VS Code webview.
interface IVsCodeCloudSyncService : ICloudSyncService
{
    Task<bool> IsAvailableAsync();
}

// Implements ICloudSyncService by calling the LSP-hosted ICloudSyncRpcService over the
// JSON-RPC tunnel (webview -> extension -> LSP). The LSP owns the access token and performs
// the HTTP calls; documents are gzip-compressed/decompressed here in the UI.
[Scoped]
class VsCodeRpcCloudSyncService : IVsCodeCloudSyncService
{
    readonly IJSInterop jSInterop;
    readonly ICloudSyncRpcService rpcService;
    readonly TimeSpan requestTimeout;
    readonly TimeSpan loginRequestTimeout;

    public VsCodeRpcCloudSyncService(IJSInterop jSInterop, ICloudSyncRpcService rpcService)
        : this(jSInterop, rpcService, TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(5)) { }

    internal VsCodeRpcCloudSyncService(
        IJSInterop jSInterop,
        ICloudSyncRpcService rpcService,
        TimeSpan requestTimeout,
        TimeSpan? loginRequestTimeout = null
    )
    {
        this.jSInterop = jSInterop;
        this.rpcService = rpcService;
        this.requestTimeout = requestTimeout;
        this.loginRequestTimeout = loginRequestTimeout ?? TimeSpan.FromMinutes(5);
    }

    public bool IsAvailable => true;

    // Checks whether the active host exposes the VS Code bridge object.
    public async Task<bool> IsAvailableAsync()
    {
        if (!Build.IsWasm)
            return false;
        return await jSInterop.Call<bool>("isVsCodeWebView");
    }

    // Starts the extension-hosted login flow (interactive, so a much longer timeout).
    public async Task<Result<CloudAuthState>> LoginAsync()
    {
        return await CallAsync("login", () => rpcService.LoginAsync(), loginRequestTimeout);
    }

    public async Task<Result<CloudAuthState>> LogoutAsync()
    {
        return await CallAsync("logout", () => rpcService.LogoutAsync());
    }

    public async Task<Result<CloudAuthState>> GetAuthStateAsync()
    {
        return await CallAsync("getAuthState", () => rpcService.GetAuthStateAsync());
    }

    public async Task<Result<CloudModelList>> ListAsync()
    {
        return await CallAsync("list", () => rpcService.ListAsync());
    }

    // Compresses the model locally and pushes the document via the LSP.
    public async Task<Result<CloudModelMetadata>> PushAsync(string modelPath, ModelDto modelDto)
    {
        CloudModelDocument document = CloudModelSerializer.CreateDocument(modelPath, modelDto);
        return await CallAsync("push", () => rpcService.PushAsync(document));
    }

    // Pulls a document via the LSP and decodes it back to a local model DTO.
    // Returns a NotFoundError when no remote model exists for the path.
    public async Task<Result<PulledModel>> PullAsync(string modelPath)
    {
        string modelKey = CloudModelPath.CreateKey(modelPath);
        Result<CloudModelDocument> documentResult = await CallAsync("pull", () => rpcService.PullAsync(modelKey));
        if (documentResult is not CloudModelDocument document)
            return documentResult.Error;

        return CloudModelSerializer.ReadPulledModel(document);
    }

    // Deletes the remote model for the path via the LSP.
    public async Task<Result> DeleteAsync(string modelPath)
    {
        string modelKey = CloudModelPath.CreateKey(modelPath);
        return await CallAsync("delete", () => rpcService.DeleteAsync(modelKey));
    }

    public async Task<Result<CloudUserPart>> PullUserPartAsync(string modelPath)
    {
        string modelKey = CloudModelPath.CreateKey(modelPath);
        return await CallAsync("pull user part", () => rpcService.PullUserPartAsync(modelKey));
    }

    public async Task<Result<CloudUserPartResult>> PushUserPartAsync(
        string modelPath,
        string baseVersion,
        ModelFiles files,
        string? branch = null
    )
    {
        string modelKey = CloudModelPath.CreateKey(modelPath);
        CloudUserPartUpdate update = CloudModelSerializer.CreateUserPartUpdate(modelPath, baseVersion, files, branch);
        return await CallAsync("push user part", () => rpcService.PushUserPartAsync(modelKey, update));
    }

    // Awaits an RPC call with a timeout; a dead or missing LSP must not hang the UI forever.
    async Task<Result<T>> CallAsync<T>(string action, Func<Task<Result<T>>> call, TimeSpan? timeoutOverride = null)
        where T : notnull
    {
        try
        {
            return await call().WaitAsync(timeoutOverride ?? requestTimeout);
        }
        catch (TimeoutException)
        {
            return new Error($"VS Code device sync action '{action}' timed out.");
        }
        catch (Exception ex)
        {
            return new Error(ex);
        }
    }

    async Task<Result> CallAsync(string action, Func<Task<Result>> call, TimeSpan? timeoutOverride = null)
    {
        try
        {
            return await call().WaitAsync(timeoutOverride ?? requestTimeout);
        }
        catch (TimeoutException)
        {
            return new Error($"VS Code device sync action '{action}' timed out.");
        }
        catch (Exception ex)
        {
            return new Error(ex);
        }
    }
}
