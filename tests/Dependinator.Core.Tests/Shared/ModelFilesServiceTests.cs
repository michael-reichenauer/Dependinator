using Dependinator.Core.Shared;

namespace Dependinator.Core.Tests.Shared;

public class ModelFilesServiceTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), $"dep-model-files-{Guid.NewGuid():N}");
    readonly WorkspaceFileService workspace = new();
    readonly ModelFilesService service;

    public ModelFilesServiceTests()
    {
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        workspace.SetWorkspaceFolders([root]);
        service = new ModelFilesService(workspace);
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    string ModelPath(params string[] parts) => Path.Combine([root, .. parts]);

    [Fact]
    public async Task ReadAsync_ShouldSayNotShared_WhenTheRepoHasNoFiles()
    {
        var files = AssertOk(await service.ReadAsync(ModelPath("App.sln")));

        Assert.True(files.IsInRepo);
        Assert.False(files.IsShared);
        Assert.Equal(".dependinator/App.rules", files.RulesName);
        Assert.Equal(".dependinator/App.layout", files.LayoutName);
        Assert.False(Directory.Exists(Path.Combine(root, ".dependinator")));
    }

    [Fact]
    public async Task WriteAsync_ShouldWriteBothFilesAndTheMergeAttributes()
    {
        AssertOk(await service.WriteAsync(ModelPath("App.sln"), "rules\n", "layout\n"));

        var files = AssertOk(await service.ReadAsync(ModelPath("App.sln")));
        Assert.True(files.IsShared);
        Assert.Equal("rules\n", files.Rules);
        Assert.Equal("layout\n", files.Layout);
        var folder = Path.Combine(root, ".dependinator");
        Assert.Contains("*.layout text eol=lf merge=union", File.ReadAllText(Path.Combine(folder, ".gitattributes")));
        Assert.Equal(
            [".gitattributes", "App.layout", "App.rules"],
            Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal)
        );
    }

    // A file that is as the text says is not touched: git and the file watcher see no change.
    [Fact]
    public async Task WriteAsync_ShouldLeaveAFileWithTheSameText()
    {
        AssertOk(await service.WriteAsync(ModelPath("App.sln"), "rules\n", "layout\n"));
        var rulesPath = Path.Combine(root, ".dependinator", "App.rules");
        var written = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(rulesPath, written);

        AssertOk(await service.WriteAsync(ModelPath("App.sln"), "rules\n", "layout 2\n"));

        Assert.Equal(written, File.GetLastWriteTimeUtc(rulesPath));
        Assert.Equal("layout 2\n", AssertOk(await service.ReadAsync(ModelPath("App.sln"))).Layout);
    }

    [Fact]
    public async Task WriteAsync_ShouldKeepTheTeamsOwnAttributes()
    {
        var attributesPath = Path.Combine(root, ".dependinator", ".gitattributes");
        Directory.CreateDirectory(Path.GetDirectoryName(attributesPath)!);
        File.WriteAllText(attributesPath, "# ours\n");

        AssertOk(await service.WriteAsync(ModelPath("App.sln"), "rules\n", "layout\n"));

        Assert.Equal("# ours\n", File.ReadAllText(attributesPath));
    }

    // A checkout on Windows can give the files CRLF line ends: the text is the same.
    [Fact]
    public async Task ReadAsync_ShouldReadLineEndsAsWritten()
    {
        AssertOk(await service.WriteAsync(ModelPath("App.sln"), "a\nb\n", "layout\n"));
        File.WriteAllText(Path.Combine(root, ".dependinator", "App.rules"), "a\r\nb\r\n");

        Assert.Equal("a\nb\n", AssertOk(await service.ReadAsync(ModelPath("App.sln"))).Rules);
    }

    [Fact]
    public async Task ReadAsync_ShouldReadOneFile_WhenTheOtherIsMissing()
    {
        AssertOk(await service.WriteAsync(ModelPath("App.sln"), "rules\n", "layout\n"));
        File.Delete(Path.Combine(root, ".dependinator", "App.layout"));

        var files = AssertOk(await service.ReadAsync(ModelPath("App.sln")));

        Assert.True(files.IsShared);
        Assert.Equal("rules\n", files.Rules);
        Assert.Null(files.Layout);
    }

    // The files are at the root of the repo, named by where the model is in it.
    [Theory]
    [InlineData("App.sln", "App")]
    [InlineData("App.slnx", "App")]
    [InlineData("infra/main.bicep", "infra.main.bicep")]
    [InlineData("App.bicep", "App.bicep")]
    [InlineData("src/web/tsconfig.json", "src.web.tsconfig.json")]
    [InlineData(".workspace", "workspace")]
    [InlineData("src/.workspace", "src.workspace")]
    public async Task ReadAsync_ShouldNameTheFilesByTheModelsPlaceInTheRepo(string modelPath, string name)
    {
        var files = AssertOk(await service.ReadAsync(ModelPath(modelPath.Split('/'))));

        Assert.Equal($".dependinator/{name}.rules", files.RulesName);
        Assert.Equal($".dependinator/{name}.layout", files.LayoutName);
    }

    // The repo can start above the folder that is open: the files are at the repo's root.
    [Fact]
    public async Task WriteAsync_ShouldWriteAtTheRepoRoot_WhenTheWorkspaceIsAFolderOfTheRepo()
    {
        var folder = Path.Combine(root, "src");
        Directory.CreateDirectory(folder);
        workspace.SetWorkspaceFolders([folder]);

        AssertOk(await service.WriteAsync(Path.Combine(folder, "App.sln"), "rules\n", "layout\n"));

        Assert.True(File.Exists(Path.Combine(root, ".dependinator", "src.App.rules")));
    }

    [Fact]
    public async Task ReadAsync_ShouldSayNotInRepo_ForAModelWithoutARepoOrOutsideTheWorkspace()
    {
        var other = Path.Combine(Path.GetTempPath(), $"dep-model-files-other-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(other, ".git"));
        var plain = Path.Combine(Path.GetTempPath(), $"dep-model-files-plain-{Guid.NewGuid():N}");
        Directory.CreateDirectory(plain);
        try
        {
            // Outside the workspace folders
            Assert.False(AssertOk(await service.ReadAsync(Path.Combine(other, "App.sln"))).IsInRepo);
            AssertError(await service.WriteAsync(Path.Combine(other, "App.sln"), "rules\n", "layout\n"));
            Assert.False(Directory.Exists(Path.Combine(other, ".dependinator")));

            // A design model has no place in the repo
            Assert.False(AssertOk(await service.ReadAsync("My design")).IsInRepo);

            // In the workspace, but no git repo
            workspace.SetWorkspaceFolders([plain]);
            if (!IsInsideARepo(plain))
                Assert.False(AssertOk(await service.ReadAsync(Path.Combine(plain, "App.sln"))).IsInRepo);
        }
        finally
        {
            Directory.Delete(other, recursive: true);
            Directory.Delete(plain, recursive: true);
        }
    }

    // The temp folder itself can be in a repo on a developer's machine
    static bool IsInsideARepo(string folder)
    {
        for (var current = new DirectoryInfo(folder); current is not null; current = current.Parent)
        {
            if (Directory.Exists(Path.Combine(current.FullName, ".git")))
                return true;
        }
        return false;
    }

    [Fact]
    public async Task GetHeadAsync_ShouldGiveTheBranchAndItsCommit()
    {
        File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "ref: refs/heads/feature/login\n");
        Directory.CreateDirectory(Path.Combine(root, ".git", "refs", "heads", "feature"));
        File.WriteAllText(
            Path.Combine(root, ".git", "refs", "heads", "feature", "login"),
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n"
        );

        var head = AssertOk(await service.GetHeadAsync(ModelPath("App.sln")));

        Assert.Equal(new RepoHead("feature/login", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"), head);
    }

    [Fact]
    public async Task GetHeadAsync_ShouldReadACommitFromThePackedRefs()
    {
        File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(
            Path.Combine(root, ".git", "packed-refs"),
            "# pack-refs with: peeled fully-peeled sorted\nbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb refs/heads/dev\ncccccccccccccccccccccccccccccccccccccccc refs/heads/main\n^aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n"
        );

        var head = AssertOk(await service.GetHeadAsync(ModelPath("App.sln")));

        Assert.Equal(new RepoHead("main", "cccccccccccccccccccccccccccccccccccccccc"), head);
    }

    [Fact]
    public async Task GetHeadAsync_ShouldGiveNoBranch_WhenTheHeadIsDetached()
    {
        File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n");

        var head = AssertOk(await service.GetHeadAsync(ModelPath("App.sln")));

        Assert.Equal(new RepoHead("", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"), head);
    }

    // A worktree's .git is a file that names its git folder, and its branches are in the
    // main repo's.
    [Fact]
    public async Task GetHeadAsync_ShouldReadAWorktree()
    {
        var main = Path.Combine(root, "main-git");
        var own = Path.Combine(main, "worktrees", "tree");
        Directory.CreateDirectory(Path.Combine(main, "refs", "heads"));
        Directory.CreateDirectory(own);
        File.WriteAllText(Path.Combine(main, "refs", "heads", "fix"), "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\n");
        File.WriteAllText(Path.Combine(own, "HEAD"), "ref: refs/heads/fix\n");
        File.WriteAllText(Path.Combine(own, "commondir"), "../..\n");
        Directory.Delete(Path.Combine(root, ".git"));
        File.WriteAllText(Path.Combine(root, ".git"), $"gitdir: {own}\n");

        var head = AssertOk(await service.GetHeadAsync(ModelPath("App.sln")));

        Assert.Equal(new RepoHead("fix", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"), head);
    }

    [Fact]
    public async Task GetHeadAsync_ShouldGiveNone_OutsideARepo()
    {
        Directory.Delete(Path.Combine(root, ".git"));

        var head = AssertOk(await service.GetHeadAsync(ModelPath("App.sln")));

        Assert.Equal(RepoHead.None, head);
    }

    // What HEAD says is a path that is read, and what is read is sent to the cloud: only a
    // branch below the git folder, and only a commit id. A repo with a reftable has a HEAD
    // that names no real branch.
    [Theory]
    [InlineData("ref: refs/heads/.invalid")]
    [InlineData("ref: refs/heads/../../../secret")]
    [InlineData("ref: /etc/hostname")]
    [InlineData("ref: refs/tags/v1")]
    [InlineData("not a commit")]
    public async Task GetHeadAsync_ShouldGiveNone_WhenTheHeadNamesNoBranchOrCommit(string headText)
    {
        File.WriteAllText(Path.Combine(root, "secret"), "a secret\n");
        File.WriteAllText(Path.Combine(root, ".git", "HEAD"), headText + "\n");

        var head = AssertOk(await service.GetHeadAsync(ModelPath("App.sln")));

        Assert.Equal(RepoHead.None, head);
    }

    [Fact]
    public async Task GetHeadAsync_ShouldGiveNoCommit_WhenTheBranchFileIsNoCommitId()
    {
        File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "ref: refs/heads/main\n");
        Directory.CreateDirectory(Path.Combine(root, ".git", "refs", "heads"));
        File.WriteAllText(Path.Combine(root, ".git", "refs", "heads", "main"), "something else\n");

        var head = AssertOk(await service.GetHeadAsync(ModelPath("App.sln")));

        Assert.Equal(new RepoHead("main", ""), head);
    }

    // A rebase or a bisect detaches the head for as long as it runs, and git notes the branch
    // it is of: the code is still that branch's work.
    [Theory]
    [InlineData("rebase-merge/head-name", "refs/heads/feature/login", "feature/login")]
    [InlineData("rebase-apply/head-name", "refs/heads/fix", "fix")]
    [InlineData("BISECT_START", "main", "main")]
    [InlineData("rebase-merge/head-name", "detached HEAD", "")]
    [InlineData("BISECT_START", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "")]
    public async Task GetHeadAsync_ShouldGiveTheBranchOfARebaseOrBisect(string note, string text, string branch)
    {
        File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n");
        var notePath = Path.Combine(root, ".git", note);
        Directory.CreateDirectory(Path.GetDirectoryName(notePath)!);
        File.WriteAllText(notePath, text + "\n");

        var head = AssertOk(await service.GetHeadAsync(ModelPath("App.sln")));

        Assert.Equal(new RepoHead(branch, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"), head);
    }
}
