using System.Net;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Shared;

// Azure Functions HTTP API for cloud sync. Validates Clerk-issued JWTs and stores, lists,
// and retrieves each user's models in blob storage, enforcing per-user storage quotas.
// Request/response contracts are shared with the client via the Shared project.
namespace Api;

public sealed class ModelFunctions
{
    readonly ICloudSyncUserProvider userProvider;
    readonly ICloudModelStore cloudModelStore;

    public ModelFunctions(ICloudSyncUserProvider userProvider, ICloudModelStore cloudModelStore)
    {
        this.userProvider = userProvider;
        this.cloudModelStore = cloudModelStore;
    }

    [Function("ListModels")]
    public async Task<HttpResponseData> ListModelsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "models")] HttpRequestData request,
        CancellationToken cancellationToken
    )
    {
        CloudUserInfo? user = await userProvider.TryGetCurrentUserAsync(request, cancellationToken);
        if (user is null)
            return await UnauthorizedAsync(request, cancellationToken);

        IReadOnlyList<CloudModelMetadata> models = await cloudModelStore.ListAsync(user, cancellationToken);
        return await ResponseFactory.JsonAsync(
            request,
            HttpStatusCode.OK,
            new CloudModelList(models),
            cancellationToken
        );
    }

    [Function("GetModel")]
    public async Task<HttpResponseData> GetModelAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "models/{modelKey}")] HttpRequestData request,
        string modelKey,
        CancellationToken cancellationToken
    )
    {
        CloudUserInfo? user = await userProvider.TryGetCurrentUserAsync(request, cancellationToken);
        if (user is null)
            return await UnauthorizedAsync(request, cancellationToken);

        CloudModelDocument? model = await cloudModelStore.GetAsync(user, modelKey, cancellationToken);
        if (model is null)
            return await ResponseFactory.ErrorAsync(
                request,
                HttpStatusCode.NotFound,
                $"No cloud model exists for key '{modelKey}'.",
                cancellationToken
            );

        return await ResponseFactory.JsonAsync(request, HttpStatusCode.OK, model, cancellationToken);
    }

    [Function("PutModel")]
    public async Task<HttpResponseData> PutModelAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "models/{modelKey}")] HttpRequestData request,
        string modelKey,
        CancellationToken cancellationToken
    )
    {
        CloudUserInfo? user = await userProvider.TryGetCurrentUserAsync(request, cancellationToken);
        if (user is null)
            return await UnauthorizedAsync(request, cancellationToken);

        CloudModelDocument? body = await request.ReadFromJsonAsync<CloudModelDocument>(cancellationToken);
        if (body is null)
            return await ResponseFactory.ErrorAsync(
                request,
                HttpStatusCode.BadRequest,
                "Request body was missing or invalid.",
                cancellationToken
            );

        string normalizedPath;
        string computedModelKey;
        try
        {
            normalizedPath = CloudModelPath.Normalize(body.NormalizedPath);
            computedModelKey = CloudModelPath.CreateKey(normalizedPath);
        }
        catch (ArgumentException ex)
        {
            return await ResponseFactory.ErrorAsync(request, HttpStatusCode.BadRequest, ex.Message, cancellationToken);
        }

        if (!string.Equals(body.ModelKey, modelKey, StringComparison.OrdinalIgnoreCase))
            return await ResponseFactory.ErrorAsync(
                request,
                HttpStatusCode.BadRequest,
                "Request body model key did not match route model key.",
                cancellationToken
            );

        if (!string.Equals(computedModelKey, modelKey, StringComparison.OrdinalIgnoreCase))
            return await ResponseFactory.ErrorAsync(
                request,
                HttpStatusCode.BadRequest,
                "Route model key did not match the normalized path hash.",
                cancellationToken
            );

        CloudModelDocument model = body with { ModelKey = computedModelKey, NormalizedPath = normalizedPath };

        try
        {
            CloudModelMetadata metadata = await cloudModelStore.PutAsync(user, model, cancellationToken);
            return await ResponseFactory.JsonAsync(request, HttpStatusCode.OK, metadata, cancellationToken);
        }
        catch (FormatException ex)
        {
            return await ResponseFactory.ErrorAsync(
                request,
                HttpStatusCode.BadRequest,
                $"Compressed model content was not valid base64. {ex.Message}",
                cancellationToken
            );
        }
        catch (CloudSyncQuotaExceededException ex)
        {
            return await ResponseFactory.ErrorAsync(request, HttpStatusCode.Conflict, ex.Message, cancellationToken);
        }
    }

    [Function("DeleteModel")]
    public async Task<HttpResponseData> DeleteModelAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "models/{modelKey}")] HttpRequestData request,
        string modelKey,
        CancellationToken cancellationToken
    )
    {
        CloudUserInfo? user = await userProvider.TryGetCurrentUserAsync(request, cancellationToken);
        if (user is null)
            return await UnauthorizedAsync(request, cancellationToken);

        bool wasDeleted = await cloudModelStore.DeleteAsync(user, modelKey, cancellationToken);
        if (!wasDeleted)
            return await ResponseFactory.ErrorAsync(
                request,
                HttpStatusCode.NotFound,
                $"No cloud model exists for key '{modelKey}'.",
                cancellationToken
            );

        return request.CreateResponse(HttpStatusCode.NoContent);
    }

    [Function("GetModelUserPart")]
    public async Task<HttpResponseData> GetUserPartAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "models/{modelKey}/user")] HttpRequestData request,
        string modelKey,
        CancellationToken cancellationToken
    )
    {
        CloudUserInfo? user = await userProvider.TryGetCurrentUserAsync(request, cancellationToken);
        if (user is null)
            return await UnauthorizedAsync(request, cancellationToken);

        CloudUserPart userPart = await cloudModelStore.GetUserPartAsync(user, modelKey, cancellationToken);
        return await ResponseFactory.JsonAsync(request, HttpStatusCode.OK, userPart, cancellationToken);
    }

    // Answers OK also when the part was not stored because the cloud's has changed since the
    // sender read it (CloudUserPartResult.IsStored): the answer then carries the cloud's part,
    // which the sender merges with and sends again.
    [Function("PutModelUserPart")]
    public async Task<HttpResponseData> PutUserPartAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "models/{modelKey}/user")] HttpRequestData request,
        string modelKey,
        CancellationToken cancellationToken
    )
    {
        CloudUserInfo? user = await userProvider.TryGetCurrentUserAsync(request, cancellationToken);
        if (user is null)
            return await UnauthorizedAsync(request, cancellationToken);

        CloudUserPartUpdate? body = await request.ReadFromJsonAsync<CloudUserPartUpdate>(cancellationToken);
        if (body?.BaseVersion is null || body.Rules is null || body.Layout is null)
            return await ResponseFactory.ErrorAsync(
                request,
                HttpStatusCode.BadRequest,
                "Request body was missing or invalid.",
                cancellationToken
            );

        string computedModelKey;
        try
        {
            computedModelKey = CloudModelPath.CreateKey(body.NormalizedPath);
        }
        catch (ArgumentException ex)
        {
            return await ResponseFactory.ErrorAsync(request, HttpStatusCode.BadRequest, ex.Message, cancellationToken);
        }

        if (!string.Equals(computedModelKey, modelKey, StringComparison.OrdinalIgnoreCase))
            return await ResponseFactory.ErrorAsync(
                request,
                HttpStatusCode.BadRequest,
                "Route model key did not match the normalized path hash.",
                cancellationToken
            );

        try
        {
            CloudUserPartResult result = await cloudModelStore.PutUserPartAsync(
                user,
                computedModelKey,
                body,
                cancellationToken
            );
            return await ResponseFactory.JsonAsync(request, HttpStatusCode.OK, result, cancellationToken);
        }
        catch (CloudSyncQuotaExceededException ex)
        {
            return await ResponseFactory.ErrorAsync(request, HttpStatusCode.Conflict, ex.Message, cancellationToken);
        }
    }

    static Task<HttpResponseData> UnauthorizedAsync(HttpRequestData request, CancellationToken cancellationToken)
    {
        return ResponseFactory.ErrorAsync(
            request,
            HttpStatusCode.Unauthorized,
            "User is not authenticated.",
            cancellationToken
        );
    }
}
