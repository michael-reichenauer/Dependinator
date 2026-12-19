using System.Text.Json;
using Dependinator.E2E.Tests.Shared;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace Dependinator.E2E.Tests.Ui;

// A diagram shared through its repo (docs/notes/MODEL-FILES.md): its layout and rules are two
// files in `.dependinator/` at the repo root (`.dependinator-e2e/` in the test host, so the
// repo's own shared diagrams are left alone), written with the user's edits and read again when
// they change. Uses the example Bicep deployment (examples/bicep/webshop.bicep), whose repo is
// this one (the Blazor Server host's workspace folder), and removes the files it wrote. No
// other test opens that model: while the files are there, it is a shared diagram to them too.
public class ShareInRepoTests(ITestOutputHelper output) : E2ETestBase(output)
{
    const string FilesName = "examples.bicep.webshop.bicep";

    [E2EFact]
    public async Task Share_ShouldWriteTheDiagramsFiles_AndFollowThemWhenTheyChange()
    {
        var folder = Path.Combine(RepoRoot(), ".dependinator-e2e");
        var hadFolder = Directory.Exists(folder);
        var layoutPath = Path.Combine(folder, $"{FilesName}.layout");
        var rulesPath = Path.Combine(folder, $"{FilesName}.rules");
        Remove(layoutPath, rulesPath);
        try
        {
            await App.GotoMainPageAsync();
            await App.WaitForModelRenderedAsync();
            await App.OpenSubMenuItemAsync("menu-models", "menu-new-model");
            await App.MenuItem("menu-model-item").Filter(new() { HasText = "webshop.bicep" }).ClickAsync();
            await Expect(App.Node("webshop.bicep")).ToBeVisibleAsync(new() { Timeout = 60_000 });

            // Nothing is written until the user shares the diagram
            Assert.False(File.Exists(layoutPath));
            await Page.Mouse.MoveAsync(640, 400);
            ILocator shareItem = await App.OpenSubMenuItemAsync("menu-export", "menu-share-in-repo");
            await Expect(shareItem).ToContainTextAsync("Share Diagram in the Repo");
            await shareItem.ClickAsync();
            await Expect(Page.GetByTestId("sharing-files")).ToContainTextAsync($".dependinator-e2e/{FilesName}.layout");
            await Page.GetByTestId("sharing-share").ClickAsync();
            await Expect(Page.GetByTestId("sharing-title")).Not.ToBeVisibleAsync();
            await WaitForAsync(() => File.Exists(layoutPath) && File.Exists(rulesPath));
            Assert.Contains("merge=union", File.ReadAllText(Path.Combine(folder, ".gitattributes")));

            // An edit of the user's is written to the layout file
            await App.EnableEditModeAsync();
            await App.SelectNodeByFullNameAsync("webshop.bicep");
            await App.ClickNodeMenuItemAsync("node-menu-alias");
            ILocator aliasField = Page.GetByTestId("node-alias-text");
            await Expect(aliasField).ToBeVisibleAsync();
            await App.FillReliablyAsync(aliasField, "The shop");
            await Page.GetByTestId("node-alias-save").ClickAsync();
            await Expect(App.NodeLabel("The shop")).ToBeVisibleAsync();
            await WaitForAsync(() => File.ReadAllText(layoutPath).Contains("\"alias\":\"The shop\""));

            // A teammate's change arrives in the file (a pull): the diagram follows
            var changed = File.ReadAllLines(layoutPath)
                .Select(line =>
                {
                    if (!line.Contains("\"alias\":\"The shop\""))
                        return line;
                    var nodeName = JsonDocument.Parse(line).RootElement.GetProperty("node").GetString();
                    return JsonSerializer.Serialize(new { node = nodeName, alias = "From a teammate" });
                });
            File.WriteAllText(layoutPath, string.Join("\n", changed) + "\n");
            await Expect(App.NodeLabel("From a teammate")).ToBeVisibleAsync(new() { Timeout = 20_000 });

            // Lines about code that is gone stay in the file: the dialog lists them, and
            // removes them when the user says so
            File.AppendAllText(layoutPath, "{\"node\":\"gone.bicep\",\"alias\":\"Old\"}\n");
            await App.ClickSubMenuItemUntilVisibleAsync(
                "menu-export",
                "menu-share-in-repo",
                Page.GetByTestId("sharing-title")
            );
            await Expect(Page.GetByTestId("sharing-missing")).ToContainTextAsync("1 node");
            await Expect(Page.GetByTestId("sharing-missing")).ToContainTextAsync("gone.bicep");
            await App.ClickUntilGoneAsync(Page.GetByTestId("sharing-remove-missing"));
            await WaitForAsync(() => !File.ReadAllText(layoutPath).Contains("gone.bicep"));
            Assert.Contains("\"alias\":\"From a teammate\"", File.ReadAllText(layoutPath));
            await Page.GetByTestId("sharing-close").ClickAsync();
        }
        finally
        {
            Remove(layoutPath, rulesPath);
            if (!hadFolder && Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    static void Remove(params string[] paths)
    {
        foreach (var path in paths.Where(File.Exists))
            File.Delete(path);
    }

    static async Task WaitForAsync(Func<bool> condition)
    {
        var end = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!condition() && DateTime.UtcNow < end)
            await Task.Delay(100);
        Assert.True(condition());
    }

    // The folder with the solution file, above the test's output folder
    static string RepoRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "Dependinator.slnx")))
                return folder.FullName;
        }
        throw new InvalidOperationException("The repo root was not found");
    }
}
