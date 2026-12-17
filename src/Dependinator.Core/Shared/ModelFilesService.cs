using Dependinator.Core.Rpc;

namespace Dependinator.Core.Shared;

// The files of a model that a team shares through the repo (docs/notes/MODEL-FILES.md): its
// rules and its layout as two texts in `.dependinator/` at the root of the repo the model is
// in. IsInRepo: the model is in a git repo of the workspace, so it can be shared. Rules and
// Layout are null for a file that is not there; a model is shared when either is.
record SharedModelFiles(bool IsInRepo, string RulesName, string LayoutName, string? Rules, string? Layout)
{
    public static readonly SharedModelFiles NotInRepo = new(false, "", "", null, null);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsShared => Rules is not null || Layout is not null;
}

// Where the repo of a model is at: the checked out branch ("" for a detached head) and the
// commit, both "" for a model outside a git repo of the workspace.
record RepoHead(string Branch, string Commit)
{
    public static readonly RepoHead None = new("", "");
}

// Reads and writes a model's shared files where the source is: in the language server for VS
// Code, in the web host itself. The texts are the UI's to make and to read (ModelFiles).
[Rpc]
interface IModelFilesService
{
    Task<Result<SharedModelFiles>> ReadAsync(string modelPath);

    // Writes the two files (only the ones whose text differs from the file), and the folder's
    // .gitattributes when it is not there.
    Task<Result> WriteAsync(string modelPath, string rules, string layout);

    // The branch and commit of the repo the model is in, which the cloud copy of the model is
    // stamped with.
    Task<Result<RepoHead>> GetHeadAsync(string modelPath);
}

[Singleton]
class ModelFilesService(WorkspaceFileService workspaceFileService) : IModelFilesService
{
    // The browser tests run the app on this repo (DEPENDINATOR_E2E), whose own shared diagrams
    // are in `.dependinator/`: there the app uses a folder of its own, so a test never meets
    // (or changes) a diagram the team shares for real.
    public static string FolderName => Build.IsTestMode ? ".dependinator-e2e" : ".dependinator";
    const string RulesExtension = ".rules";
    const string LayoutExtension = ".layout";
    const string AttributesFileName = ".gitattributes";

    // A merge takes the lines of both sides (the app reads the last line for a subject), and
    // the files have the same line ends on every system, so the same content is the same text.
    internal const string Attributes =
        "# Dependinator's shared diagram files: one JSON object per line, sorted.\n"
        + "# A merge keeps the lines of both sides, and Dependinator reads the last line about a thing.\n"
        + "*.rules text eol=lf merge=union\n"
        + "*.layout text eol=lf merge=union\n";

    // One read or write at a time: a write replaces a file in two steps
    readonly SemaphoreSlim gate = new(1, 1);

    public async Task<Result<SharedModelFiles>> ReadAsync(string modelPath)
    {
        if (Locate(modelPath) is not { } location)
            return SharedModelFiles.NotInRepo;

        await gate.WaitAsync();
        try
        {
            return Result.Catch(() =>
                new SharedModelFiles(
                    true,
                    $"{FolderName}/{location.Name}{RulesExtension}",
                    $"{FolderName}/{location.Name}{LayoutExtension}",
                    ReadText(location.RulesPath),
                    ReadText(location.LayoutPath)
                )
            );
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<Result> WriteAsync(string modelPath, string rules, string layout)
    {
        if (Locate(modelPath) is not { } location)
            return new Error($"Not in a git repo of the workspace: {modelPath}");

        await gate.WaitAsync();
        try
        {
            return Result.Catch(() =>
            {
                Directory.CreateDirectory(location.Folder);
                WriteAttributes(Path.Combine(location.Folder, AttributesFileName));
                WriteText(location.RulesPath, rules);
                WriteText(location.LayoutPath, layout);
            });
        }
        finally
        {
            gate.Release();
        }
    }

    public Task<Result<RepoHead>> GetHeadAsync(string modelPath)
    {
        if (Locate(modelPath) is not { } location || Path.GetDirectoryName(location.Folder) is not { } repoRoot)
            return Task.FromResult<Result<RepoHead>>(RepoHead.None);
        return Task.FromResult(Result.Catch(() => ReadHead(repoRoot)));
    }

    // Read from the repo's own files, without running git: `HEAD` names the branch
    // ("ref: refs/heads/main") or, detached, the commit; a branch's commit is a file of its
    // name or a line of `packed-refs`. A worktree's `.git` is a file that names its git
    // folder, whose branches are in the main repo's (`commondir`).
    internal static RepoHead ReadHead(string repoRoot)
    {
        var gitDir = Path.Combine(repoRoot, ".git");
        if (File.Exists(gitDir))
        {
            var pointer = File.ReadAllText(gitDir).Trim();
            if (!pointer.StartsWith("gitdir:", StringComparison.Ordinal))
                return RepoHead.None;
            gitDir = Path.GetFullPath(Path.Combine(repoRoot, pointer["gitdir:".Length..].Trim()));
        }
        var headPath = Path.Combine(gitDir, "HEAD");
        if (!File.Exists(headPath))
            return RepoHead.None;

        var head = File.ReadAllText(headPath).Trim();
        const string RefPrefix = "ref:";
        if (!head.StartsWith(RefPrefix, StringComparison.Ordinal))
        {
            var commit = Commit(head);
            return commit == "" ? RepoHead.None : new RepoHead(InterruptedBranch(gitDir), commit);
        }

        // Only a branch is read: what HEAD says is a path below the git folder, and what is
        // read there is sent to the cloud as the commit. A repo that keeps its refs as a
        // reftable has a HEAD that names no real branch ("refs/heads/.invalid"), and its
        // refs are not read here.
        var refName = head[RefPrefix.Length..].Trim();
        const string BranchPrefix = "refs/heads/";
        if (!refName.StartsWith(BranchPrefix, StringComparison.Ordinal))
            return RepoHead.None;
        var branch = refName[BranchPrefix.Length..];
        return IsBranchName(branch) ? new RepoHead(branch, ReadRef(gitDir, refName)) : RepoHead.None;
    }

    static bool IsBranchName(string branch) =>
        branch.Length > 0
        && !branch.Split('/').Any(part => part is "" or "." or ".." or ".invalid")
        && branch.IndexOfAny(['\\', ':', ' ', '\t', '\n', '\r']) < 0;

    // The branch of a detached head that is one only for a moment: git notes the branch a
    // rebase or a bisect was started on, and the code is still that branch's work. "" for
    // any other detached head (a checked out tag, commit or remote branch).
    static string InterruptedBranch(string gitDir)
    {
        const string BranchPrefix = "refs/heads/";
        string[] notes = ["rebase-merge/head-name", "rebase-apply/head-name", "BISECT_START"];
        foreach (var note in notes)
        {
            var path = Path.Combine(gitDir, note);
            if (!File.Exists(path))
                continue;
            var name = File.ReadAllText(path).Trim();
            if (name.StartsWith(BranchPrefix, StringComparison.Ordinal))
                name = name[BranchPrefix.Length..];
            // A rebase or bisect that was itself started on a detached head names a commit
            return IsBranchName(name) && Commit(name) == "" && name != "detached HEAD" ? name : "";
        }
        return "";
    }

    // A commit id as git writes it (40 or 64 hex digits), "" for anything else
    static string Commit(string text) => text.Length is 40 or 64 && text.All(char.IsAsciiHexDigit) ? text : "";

    // The commit of a branch, "" for one without a commit yet (a new repo).
    static string ReadRef(string gitDir, string refName)
    {
        var commonDirPath = Path.Combine(gitDir, "commondir");
        var commonDir = File.Exists(commonDirPath)
            ? Path.GetFullPath(Path.Combine(gitDir, File.ReadAllText(commonDirPath).Trim()))
            : gitDir;
        foreach (var dir in new[] { gitDir, commonDir }.Distinct())
        {
            var refPath = Path.Combine(dir, refName);
            if (File.Exists(refPath))
                return Commit(File.ReadAllText(refPath).Trim());
        }

        var packedPath = Path.Combine(commonDir, "packed-refs");
        if (!File.Exists(packedPath))
            return "";
        foreach (var line in File.ReadLines(packedPath))
        {
            // "<commit> <ref name>"; comments start with '#', a tag's own commit with '^'
            var parts = line.Split(' ', 2);
            if (parts.Length == 2 && parts[1].Trim() == refName)
                return Commit(parts[0]);
        }
        return "";
    }

    record Location(string Folder, string Name)
    {
        public string RulesPath => Path.Combine(Folder, Name + RulesExtension);
        public string LayoutPath => Path.Combine(Folder, Name + LayoutExtension);
    }

    // Where the files of a model are, or null for a model that has none: a design model, a model
    // outside the workspace folders (in VS Code the request comes from the webview) or outside
    // a git repo.
    Location? Locate(string modelPath)
    {
        if (string.IsNullOrWhiteSpace(modelPath) || !ModelPaths.IsParseable(modelPath))
            return null;
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(modelPath);
        }
        catch (Exception)
        {
            return null;
        }
        if (!workspaceFileService.IsInWorkspace(fullPath))
            return null;
        if (Path.GetDirectoryName(fullPath) is not { } modelFolder || RepoRoot(modelFolder) is not { } repoRoot)
            return null;

        return new Location(Path.Combine(repoRoot, FolderName), FilesName(repoRoot, fullPath));
    }

    // The folder with the repo's `.git` (a folder, or a file in a worktree or a submodule), at
    // or above the model's folder.
    static string? RepoRoot(string folder)
    {
        for (var current = new DirectoryInfo(folder); current is not null; current = current.Parent)
        {
            var git = Path.Combine(current.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git))
                return current.FullName;
        }
        return null;
    }

    // The name of a model's files, the same on every teammate's machine: the model file's name
    // after its folders below the repo root ("infra.main.bicep" for infra/main.bicep,
    // "web.tsconfig.json" for web/tsconfig.json), "workspace" for a workspace model. A
    // solution's is without the extension ("App" for App.sln), so an .sln and the .slnx it was
    // migrated to share their files.
    internal static string FilesName(string repoRoot, string modelFullPath)
    {
        var relative = Path.GetRelativePath(repoRoot, modelFullPath);
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fileName = parts[^1];
        var name =
            ModelPaths.IsWorkspace(modelFullPath) ? "workspace"
            : ModelPaths.IsSolution(modelFullPath) ? Path.GetFileNameWithoutExtension(fileName)
            : fileName;
        return string.Join('.', [.. parts[..^1], name]);
    }

    // The text of a file with the line ends the app writes (a checkout can have made them
    // CRLF), or null when the file is not there.
    static string? ReadText(string path) => File.Exists(path) ? File.ReadAllText(path).Replace("\r\n", "\n") : null;

    // Written beside the file and moved in place, so a reader (git, a teammate's editor, the
    // file watcher) never sees half a file.
    static void WriteText(string path, string text)
    {
        if (ReadText(path) == text)
            return;
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, text);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    // A .gitattributes of the folder that a team wrote or changed is left as it is.
    static void WriteAttributes(string path)
    {
        if (!File.Exists(path))
            File.WriteAllText(path, Attributes);
    }
}
