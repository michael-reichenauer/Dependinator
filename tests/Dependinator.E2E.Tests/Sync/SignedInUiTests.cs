using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dependinator.E2E.Tests.Shared;
using Microsoft.Playwright;
using Shared;
using Xunit;
using Xunit.Abstractions;

namespace Dependinator.E2E.Tests.Sync;

// Signed-in cloud-sync UI flow. Runs only under `./scripts/e2e -s` (Azurite + Functions on 7071 +
// the test JWKS server). Stubs Clerk via AppPage.StubClerkSignInAsync (no real Clerk) and
// seeds a model via SeededSyncModel, then drives the browser: click the cloud button to sign
// in, and verify the signed-in UI reflects the authenticated session and lists the seeded
// model. This exercises the whole Clerk-stub -> Bearer token -> /api -> UI chain that the
// API-only SyncTests cannot reach.
public class SignedInUiTests : E2ETestBase, IClassFixture<SeededSyncModel>
{
    static readonly Regex Connecting = new("cloud-connecting");

    // SeededSyncModel is a class fixture: xUnit seeds the model (IAsyncLifetime) before this
    // test. Signing in as that same user is what makes the model appear in the cloud list.
    public SignedInUiTests(SeededSyncModel seededModel, ITestOutputHelper output)
        : base(output) => _ = seededModel;

    [SyncFact]
    public async Task CloudSignIn_ShouldAuthenticateAndListSeededModel()
    {
        // Stub Clerk so the cloud-button click signs in as the seed user, which makes
        // /api/models return the seeded model. The stub stays signed out until then, so
        // the app cannot authenticate (and auto-sync) in the background before the click.
        await App.StubClerkSignInAsync(sub: SeededSyncModel.UserSub);
        await App.GotoMainPageAsync();

        await SignInAsync();
        await Page.Keyboard.PressAsync("Escape");

        // The merged model list (the Models dialog) shows the seeded cloud model by name (its
        // presence proves the cloud model list was fetched and merged in).
        ILocator models = await App.OpenModelsDialogAsync();
        await Expect(models.Filter(new() { HasText = "seed-model.sln" })).ToBeVisibleAsync();
    }

    // An edit made here reaches the cloud's copy of the model's rules and layout, and an edit
    // another device stored there meanwhile reaches this model: both stay, nothing is asked.
    [SyncFact]
    public async Task CloudSync_ShouldSendAnEditAndTakeAnotherDevices()
    {
        // An account of its own: the cloud's models go by the email
        string sub = $"e2e-user-{Guid.NewGuid():N}";
        string email = $"{sub}@dependinator.test";
        using HttpClient api = new() { BaseAddress = new Uri(SeededSyncModel.ApiBaseUrl) };
        api.DefaultRequestHeaders.Authorization = new("Bearer", TestAuthToken.Create(sub, email));

        await App.StubClerkSignInAsync(sub, email);
        await App.GotoMainPageAsync();
        await App.WaitForModelRenderedAsync();
        await SignInAsync();
        await Page.Keyboard.PressAsync("Escape");

        // An edit here: sent with the next sync
        await App.EnableEditModeAsync();
        await App.SelectNodeByFullNameAsync("Externals");
        await App.ClickNodeMenuItemAsync("node-menu-alias");
        ILocator field = Page.GetByTestId("node-alias-text");
        await Expect(field).ToBeVisibleAsync();
        await App.FillReliablyAsync(field, "Third parties");
        await Page.GetByTestId("node-alias-save").ClickAsync();
        await Expect(App.NodeLabel("Third parties")).ToBeVisibleAsync();

        (CloudModelMetadata model, CloudUserPart part) = await WaitForUserPartAsync(api, "Third parties");

        // Another device's edit: stored in the cloud as that device would (a name's dots are
        // written as *)
        CloudUserPartUpdate update = new(
            model.NormalizedPath,
            part.Version,
            part.Rules,
            part.Layout.TrimEnd('\n') + "\n{\"node\":\"Demo*sln\",\"alias\":\"From the iPad\"}\n"
        );
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(update);
        using ByteArrayContent content = new(json);
        content.Headers.ContentType = new("application/json") { CharSet = "utf-8" };
        using HttpResponseMessage response = await api.PutAsync($"/api/models/{model.ModelKey}/user", content);
        response.EnsureSuccessStatusCode();
        CloudUserPartResult? stored = await response.Content.ReadFromJsonAsync<CloudUserPartResult>();
        Assert.True(stored!.IsStored);

        // The background check finds it (every 10 s while nothing happens) and both edits are there
        await Expect(App.NodeLabel("From the iPad")).ToBeVisibleAsync(new() { Timeout = 60_000 });
        await Expect(App.NodeLabel("Third parties")).ToBeVisibleAsync();
    }

    static async Task<(CloudModelMetadata, CloudUserPart)> WaitForUserPartAsync(HttpClient api, string text)
    {
        for (int attempt = 0; attempt < 60; attempt++)
        {
            CloudModelList? list = await api.GetFromJsonAsync<CloudModelList>("/api/models");
            if (list?.Models.FirstOrDefault(m => m.UserPartVersion is not null) is { } model)
            {
                CloudUserPart? part = await api.GetFromJsonAsync<CloudUserPart>($"/api/models/{model.ModelKey}/user");
                if (part is not null && part.Layout.Contains(text))
                    return (model, part);
            }
            await Task.Delay(1000);
        }
        throw new Xunit.Sdk.XunitException($"The cloud's copy of the layout never contained '{text}'");
    }

    async Task SignInAsync()
    {
        // Wait out the transient "connecting" state — the cloud button silently ignores
        // clicks while the initial auth probe is still running.
        await Expect(App.CloudButton).Not.ToHaveClassAsync(Connecting, new() { Timeout = 15_000 });

        // The cloud button opens the status popover; its "Enable device sync" button signs in
        // (clerkSignIn resolves as soon as the stubbed Clerk.openSignIn reports the user).
        await App.CloudButton.ClickAsync();
        await Page.GetByTestId("cloud-sign-in").ClickAsync();

        // Login is async (Functions round-trip) and closes the popover. Reopen it until it shows
        // the account: a single click can be lost, either ignored while connecting or toggling
        // the popover shut while the sign-in click is still closing it.
        ILocator account = Page.GetByTestId("cloud-account");
        for (int attempt = 0; attempt < 10 && !await account.IsVisibleAsync(); attempt++)
        {
            if (!await Page.GetByTestId("cloud-popover").IsVisibleAsync())
                await App.CloudButton.ClickAsync();
            await Page.WaitForTimeoutAsync(1000);
        }
        await Expect(account).ToContainTextAsync("Signed in as", new() { Timeout = 30_000 });
        await Expect(Page.GetByTestId("cloud-sign-out")).ToBeVisibleAsync();
    }
}
