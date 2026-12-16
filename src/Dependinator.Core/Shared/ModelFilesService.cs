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

// Reads and writes a model's shared files where the source is: in the language server for VS
// Code, in the web host itself. The texts are the UI's to make and to read (ModelFiles).
[Rpc]
interface IModelFilesService
{
    Task<Result<SharedModelFiles>> ReadAsync(string modelPath);

    // Writes the two files (only the ones whose text differs from the file), and the folder's
    // .gitattributes when it is not there.
    Task<Result> WriteAsync(string modelPath, string rules, string layout);
}

[Singleton]
class ModelFilesService(WorkspaceFileService workspaceFileService) : IModelFilesService
{
    public const string FolderName = ".dependinator";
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
