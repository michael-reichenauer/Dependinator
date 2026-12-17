using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Shared;

namespace Dependinator.Core.CloudSync;

// HTTP client for the cloud-sync API, shared by browser hosts (Clerk token via JS interop)
// and the LSP host (token provided by the VS Code extension).
interface ICloudSyncHttpClient
{
    Task<Result<CloudAuthState>> GetAuthStateAsync(CancellationToken ct = default);
    Task<Result<CloudModelList>> ListAsync(CancellationToken ct = default);
    Task<Result<CloudModelMetadata>> PushAsync(CloudModelDocument document, CancellationToken ct = default);

    // Returns a NotFoundError when no remote model exists for the key (API 404).
    Task<Result<CloudModelDocument>> PullAsync(string modelKey, CancellationToken ct = default);

    // Deletes a remote model; a missing model (API 404) counts as already deleted.
    Task<Result> DeleteAsync(string modelKey, CancellationToken ct = default);

    // The user's part of a remote model (rules and layout); one without a version when the
    // model has none.
    Task<Result<CloudUserPart>> PullUserPartAsync(string modelKey, CancellationToken ct = default);

    // Sends a new user's part, which is stored when the cloud's is still the update's base
    // version; else the answer carries the cloud's part to merge with.
    Task<Result<CloudUserPartResult>> PushUserPartAsync(
        string modelKey,
        CloudUserPartUpdate update,
        CancellationToken ct = default
    );
}

[Transient]
sealed class CloudSyncHttpClient : ICloudSyncHttpClient
{
    readonly HttpClient httpClient;
    readonly ICloudSyncApiContext context;

    public CloudSyncHttpClient(HttpClient httpClient, ICloudSyncApiContext context)
    {
        this.httpClient = httpClient;
        this.context = context;
    }

    // Reads authenticated user context from the API.
    public async Task<Result<CloudAuthState>> GetAuthStateAsync(CancellationToken ct = default)
    {
        return await SendAsync<CloudAuthState>(HttpMethod.Get, "/api/auth/me", ct: ct);
    }

    // Lists remote models for the signed-in user.
    public async Task<Result<CloudModelList>> ListAsync(CancellationToken ct = default)
    {
        return await SendAsync<CloudModelList>(HttpMethod.Get, "/api/models", ct: ct);
    }

    // Uploads a compressed model document via PUT.
    public async Task<Result<CloudModelMetadata>> PushAsync(CloudModelDocument document, CancellationToken ct = default)
    {
        return await SendAsync<CloudModelMetadata>(
            HttpMethod.Put,
            $"/api/models/{document.ModelKey}",
            document,
            ct: ct
        );
    }

    // Fetches a compressed remote model document; a NotFoundError when no remote model exists.
    public async Task<Result<CloudModelDocument>> PullAsync(string modelKey, CancellationToken ct = default)
    {
        return await SendAsync<CloudModelDocument>(
            HttpMethod.Get,
            $"/api/models/{modelKey}",
            notFoundAsNone: true,
            ct: ct
        );
    }

    // Deletes a remote model; success without a response body, and 404 counts as already deleted.
    public async Task<Result> DeleteAsync(string modelKey, CancellationToken ct = default)
    {
        string path = $"/api/models/{modelKey}";
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Delete, BuildApiUri(path));
            await AddAuthorizationHeaderAsync(request, ct);

            using HttpResponseMessage response = await httpClient.SendAsync(request, ct);
            if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound)
                return Result.Ok;

            string errorMessage = await ReadErrorMessageAsync(response, ct);
            return new Error(errorMessage);
        }
        catch (Exception ex)
        {
            return new Error(ex);
        }
    }

    public async Task<Result<CloudUserPart>> PullUserPartAsync(string modelKey, CancellationToken ct = default)
    {
        // A NotFoundError is of an API from before the user's part: one that has it answers
        // with an empty part for a model without one.
        return await SendAsync<CloudUserPart>(
            HttpMethod.Get,
            $"/api/models/{modelKey}/user",
            notFoundAsNone: true,
            ct: ct
        );
    }

    public async Task<Result<CloudUserPartResult>> PushUserPartAsync(
        string modelKey,
        CloudUserPartUpdate update,
        CancellationToken ct = default
    )
    {
        return await SendAsync<CloudUserPartResult>(HttpMethod.Put, $"/api/models/{modelKey}/user", update, ct: ct);
    }

    // Generic JSON helper for API calls with the host-provided Bearer token.
    async Task<Result<T>> SendAsync<T>(
        HttpMethod method,
        string path,
        object? content = null,
        bool notFoundAsNone = false,
        CancellationToken ct = default
    )
        where T : notnull
    {
        try
        {
            using HttpRequestMessage request = new(method, BuildApiUri(path));
            await AddAuthorizationHeaderAsync(request, ct);

            if (content is not null)
            {
                byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(content, content.GetType());
                request.Content = new ByteArrayContent(jsonBytes);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json")
                {
                    CharSet = "utf-8",
                };
            }

            using HttpResponseMessage response = await httpClient.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
            {
                T? value = await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct);
                if (value is null)
                    return new Error($"Device sync endpoint '{path}' returned an empty response.");

                return value;
            }

            if (notFoundAsNone && response.StatusCode == HttpStatusCode.NotFound)
                return new NotFoundError(await ReadErrorMessageAsync(response, ct));

            string errorMessage = await ReadErrorMessageAsync(response, ct);
            return new Error(errorMessage);
        }
        catch (Exception ex)
        {
            return new Error(ex);
        }
    }

    async Task AddAuthorizationHeaderAsync(HttpRequestMessage request, CancellationToken ct)
    {
        string? token = await context.GetAccessTokenAsync(ct);
        if (string.IsNullOrWhiteSpace(token))
            return;

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        // Azure SWA may strip the standard Authorization header before forwarding
        // to the managed Functions backend. Send via custom header as well.
        request.Headers.TryAddWithoutValidation("X-Dependinator-Authorization", $"Bearer {token}");
    }

    // Builds absolute API URI when a base address override is configured.
    string BuildApiUri(string path)
    {
        string normalizedPath = path.StartsWith("/", StringComparison.Ordinal) ? path : $"/{path}";
        if (string.IsNullOrWhiteSpace(context.ApiBaseAddress))
            return normalizedPath;

        return new Uri(new Uri(context.ApiBaseAddress), normalizedPath).ToString();
    }

    // Parses structured API errors and falls back to status-based user messages.
    static async Task<string> ReadErrorMessageAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            ErrorResponse? errorResponse = await response.Content.ReadFromJsonAsync<ErrorResponse>(
                cancellationToken: ct
            );
            if (!string.IsNullOrWhiteSpace(errorResponse?.Message))
                return errorResponse.Message;
        }
        catch (Exception)
        {
            // Error body was not the expected JSON (e.g. an HTML page from a proxy);
            // fall through to the status-code based message.
        }

        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Device sync is not enabled.",
            HttpStatusCode.NotFound => "Cloud model was not found.",
            _ => $"Device sync request failed with status code {(int)response.StatusCode}.",
        };
    }
}
