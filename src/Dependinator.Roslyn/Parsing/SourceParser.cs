using System.IO.Compression;
using Dependinator.Core.Shared;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

// Parses C# solutions (.sln, .slnx) into the items of the model with Roslyn. SourceParser opens
// the solution through MSBuild and compiles each project (so an installed .NET SDK is needed),
// and the type, member and namespace parsers turn the symbols into nodes and links, with
// comments as descriptions and file locations for "show source". Framework types and
// source-generator output are left out (IgnoredTypes, GeneratedCode).
namespace Dependinator.Roslyn.Parsing;

// The parser for C# solutions (.sln, .slnx), the entry point that Core's ParserService calls.
// Opens the solution with MSBuild and parses its projects in parallel into assembly,
// namespace, type and member items. A project that fails or has compile errors becomes a
// problem on a partial model rather than failing the whole parse. Test projects are left out
// unless the options include them, and the demo model is loaded pre-parsed from the dll.
[Transient]
class SourceParser : ISourceParser
{
    public bool CanParse(string path) => path == DemoModel.DemoSolutionName || ModelPaths.IsSolution(path);

    public async Task<Result<IReadOnlyList<Item>>> ParseAsync(string solutionPath, SolutionParseOptions options)
    {
        // The demo model is pre-parsed and embedded, so load it directly instead of
        // running Roslyn. Used as a fallback when no real model is available and by
        // UI/e2e tests (Build.IsTestMode) for a fast, deterministic model.
        if (solutionPath == DemoModel.DemoSolutionName)
            return await LoadEmbeddedDemoModelAsync();

        if (!File.Exists(solutionPath))
            return new Error($"Solution file not found: {solutionPath}");

        try
        {
            var workspaceResult = Compiler.CreateWorkspace();
            if (workspaceResult is not MSBuildWorkspace workspace)
                return workspaceResult.Error;
            using (workspace)
            {
                return await ParseSolutionAsync(workspace, solutionPath, options);
            }
        }
        catch (Exception e)
        {
            Log.Exception(e, $"Failed to parse {solutionPath}");
            return new Error($"Failed to parse '{Names.GetSolutionName(solutionPath)}'.", e);
        }
    }

    async Task<Result<IReadOnlyList<Item>>> ParseSolutionAsync(
        MSBuildWorkspace workspace,
        string solutionPath,
        SolutionParseOptions options
    )
    {
        Solution solution = await workspace.OpenSolutionAsync(solutionPath);

        foreach (var diag in workspace.Diagnostics)
            Log.Warn($"Workspace: [{diag.Kind}] {diag.Message}");

        var solutionName = Names.GetSolutionName(solutionPath);
        var description = SolutionDescriptionReader.TryReadFromReadme(solutionPath);
        var solutionNode = new Node(
            solutionName,
            new()
            {
                Type = NodeType.Solution,
                Description = description,
                IconName = LanguageIcons.CSharp,
            }
        );

        var csharpProjects = solution.Projects.Where(p => p.Language == LanguageNames.CSharp).ToList();

        // A solution where no project could be loaded would silently render as an empty diagram,
        // so report it, together with whatever MSBuild complained about while loading.
        if (csharpProjects.Count == 0)
            return new Error($"No C# projects could be loaded from '{solutionName}'.{GetDiagnosticsText(workspace)}");

        // Check the option first, so including tests skips the reference scan entirely.
        var projects = csharpProjects.Where(p => options.IncludeTestProjects || !IsTestProject(p)).ToList();
        if (projects.Count == 0)
            return new Error(
                $"'{solutionName}' contains only test projects. "
                    + "Turn on Include test projects in Menu > Settings to parse them."
            );

        Log.Info($"Solution projects: {projects.Count} ({string.Join(", ", projects.Select(p => p.Name))})");

        List<Item> solutionNodes = [];
        solutionNodes.Add(new Item(solutionNode, null));

        // Parse all projects in parallel
        var parseProjectTasks = projects
            .Select(p => (Project: p, Task: ParseProjectAsync(p, solutionNode.Name)))
            .ToList();

        Error? firstProjectError = null;
        var failedCount = 0;
        List<Project> failedProjects = [];
        Dictionary<string, ParseProblem> compileErrors = [];
        foreach (var (project, parseProjectTask) in parseProjectTasks)
        {
            var projectResult = await parseProjectTask;
            if (projectResult is not IReadOnlyList<Item> items)
            {
                Log.Warn($"Failed to parse project {project.Name}: {projectResult.Error.Message}");
                firstProjectError ??= projectResult.Error;
                failedCount++;
                failedProjects.Add(project);
                continue;
            }
            solutionNodes.AddRange(items.Where(i => i.Problem is null));

            // A multi-targeted project is loaded once per target framework, into the same module
            // node, so its compile errors are reported once, for the framework with the most.
            foreach (var problem in items.Select(i => i.Problem).OfType<ParseProblem>())
            {
                var key = problem.NodeName ?? problem.Message;
                if (!compileErrors.TryGetValue(key, out var other) || other.ErrorCount < problem.ErrorCount)
                    compileErrors[key] = problem;
            }
        }
        solutionNodes.AddRange(compileErrors.Values.Select(p => new Item(null, null, Problem: p)));

        // A project missing from the model is a problem the user should see, unless another of
        // its target frameworks parsed.
        var parsedPaths = projects.Except(failedProjects).Select(p => p.FilePath).ToHashSet();
        solutionNodes.AddRange(
            failedProjects
                .Where(p => !parsedPaths.Contains(p.FilePath))
                .DistinctBy(p => p.FilePath)
                .Select(p => new Item(null, null, Problem: new ParseProblem($"{p.Name} could not be parsed", 1)))
        );

        // Some projects failing still yields a usable (if partial) model, but all of them failing
        // means there is nothing to show, so report it instead of returning a lone solution node.
        if (failedCount == projects.Count)
            return new Error(
                $"Failed to parse all {projects.Count} projects in '{solutionName}'.{GetDiagnosticsText(workspace)}",
                firstProjectError!
            );

        if (failedCount > 0)
            Log.Warn($"Failed to parse {failedCount} of {projects.Count} projects in {solutionName}");

        return solutionNodes;
    }

    // The MSBuild failure diagnostics explain why projects did not load (e.g. an unsupported
    // project type or a missing SDK/workload); include the first few in the user-facing error.
    static string GetDiagnosticsText(MSBuildWorkspace workspace)
    {
        const int MaxDiagnostics = 3;
        const int MaxDiagnosticLength = 300;
        var failures = workspace
            .Diagnostics.Where(d => d.Kind == WorkspaceDiagnosticKind.Failure)
            .Select(d => d.Message)
            .Distinct()
            .Take(MaxDiagnostics)
            // MSBuild messages can be very long (whole build logs), so keep them readable.
            .Select(m => m.Length > MaxDiagnosticLength ? m[..MaxDiagnosticLength] + " ..." : m)
            .ToList();

        if (failures.Count == 0)
            return "";

        // Kept on one line; the message is shown in a snackbar (plain text) and logged.
        return " " + string.Join(" ", failures);
    }

    public async Task<Result<IReadOnlyList<Item>>> ParseProjectAsync(string projectPath)
    {
        try
        {
            var workspaceResult = Compiler.CreateWorkspace();
            if (workspaceResult is not MSBuildWorkspace workspace)
                return workspaceResult.Error;

            using (workspace)
            {
                var project = await workspace.OpenProjectAsync(projectPath);
                return await ParseProjectAsync(project, null);
            }
        }
        catch (Exception e)
        {
            Log.Exception(e, $"Failed to parse {projectPath}");
            return new Error($"Failed to parse '{Path.GetFileName(projectPath)}'.", e);
        }
    }

    public async Task<Result<IReadOnlyList<Item>>> ParseProjectAsync(Project project, string? parentName)
    {
        var compilationResult = await Compiler.GetCompilationAsync(project);
        if (compilationResult is not CompiledProject compiled)
            return compilationResult.Error;

        var items = ParseProjectCompilation(compiled.Compilation, parentName, project.FilePath).ToList();
        if (compiled.ErrorCount > 0)
            items.Add(CompileErrorsItem(compiled.ErrorCount, project.Name, Names.GetModuleName(compiled.Compilation)));
        return items;
    }

    static IEnumerable<Item> ParseProjectCompilation(Compilation compilation, string? parentName, string? projectPath)
    {
        var moduleName = Names.GetModuleName(compilation);
        var (description, fileSpan) = GetAssemblyDescription(compilation, projectPath);
        bool isExecutable =
            compilation.Options.OutputKind
            is OutputKind.ConsoleApplication
                or OutputKind.WindowsApplication
                or OutputKind.WindowsRuntimeApplication;
        yield return new Item(
            new Node(
                moduleName,
                new()
                {
                    Type = NodeType.Assembly,
                    Description = description,
                    Parent = parentName,
                    IsExecutable = isExecutable,
                    FileSpan = fileSpan,
                    ProjectFolder = Path.GetDirectoryName(projectPath),
                }
            ),
            null
        );

        foreach (var type in Compiler.GetAllTypes(compilation).Where(t => !t.IsImplicitlyDeclared))
        {
            foreach (var item in TypeParser.ParseType(type, compilation, moduleName))
                yield return item;
        }

        foreach (var item in NamespaceParser.ParseNamespaces(compilation, moduleName))
            yield return item;
    }

    // A project's compile errors in brief, on its assembly node.
    internal static Item CompileErrorsItem(int errorCount, string projectName, string moduleName) =>
        new(
            null,
            null,
            Problem: new ParseProblem(
                $"{errorCount} compile {(errorCount == 1 ? "error" : "errors")} in {projectName}",
                errorCount,
                moduleName
            )
        );

    // Reads the [assembly: AssemblyDescription("...")] value from the project's compiled
    // assembly attributes, used as the description for the assembly node, together with a
    // source location where the description can be edited or added ("show source").
    internal static (string? Description, FileSpan? FileSpan) GetAssemblyDescription(
        Compilation compilation,
        string? projectPath
    )
    {
        var attribute = compilation
            .Assembly.GetAttributes()
            .FirstOrDefault(a =>
                a.AttributeClass?.ToDisplayString() == "System.Reflection.AssemblyDescriptionAttribute"
            );

        var fileSpan = GetAssemblyDescriptionSpan(attribute, compilation, projectPath);

        if (attribute is null || attribute.ConstructorArguments.Length == 0)
            return (null, fileSpan);

        return (attribute.ConstructorArguments[0].Value as string, fileSpan);
    }

    // The assembly node has no single source definition, so pick the best editable location:
    // the hand-written [assembly: AssemblyDescription(...)] attribute if present, otherwise a
    // hand-written Usings.cs/AssemblyInfo.cs file, otherwise the project file itself (where a
    // <Description> property generates the attribute).
    static FileSpan? GetAssemblyDescriptionSpan(AttributeData? attribute, Compilation compilation, string? projectPath)
    {
        if (attribute?.ApplicationSyntaxReference is { } syntaxRef)
        {
            var lineSpan = syntaxRef.GetSyntax().GetLocation().GetLineSpan();
            if (!IsGeneratedPath(lineSpan.Path))
                return Locations.ToFileSpan(lineSpan);
        }

        foreach (var fileName in new[] { "Usings.cs", "AssemblyInfo.cs" })
        {
            var path = compilation
                .SyntaxTrees.Select(t => t.FilePath)
                .Where(p => !IsGeneratedPath(p))
                .FirstOrDefault(p => string.Equals(Path.GetFileName(p), fileName, StringComparison.OrdinalIgnoreCase));

            if (path is not null)
                return new FileSpan(path, 0, 0);
        }

        if (projectPath is not null && File.Exists(projectPath))
        {
            var line = GetProjectDescriptionLine(projectPath);
            return new FileSpan(projectPath, line, line);
        }

        return null;
    }

    static bool IsGeneratedPath(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || path.Contains("/obj/");

    static int GetProjectDescriptionLine(string projectPath)
    {
        try
        {
            var lineNumber = 0;
            foreach (var line in File.ReadLines(projectPath))
            {
                if (line.Contains("<Description>"))
                    return lineNumber;
                lineNumber++;
            }
        }
        catch (Exception e)
        {
            Log.Warn($"Failed to read project file {projectPath}: {e.Message}");
        }

        return 0;
    }

    // The pre-parsed demo model, embedded as Dependinator.Roslyn.demo.model (see DemoModel).
    static Task<Result<IReadOnlyList<Item>>> LoadEmbeddedDemoModelAsync() =>
        EmbeddedModel.LoadAsync(typeof(SourceParser).Assembly, "Dependinator.Roslyn.demo.model");

    static readonly string[] TestNameSuffixes = ["Test", "Tests", "Spec", "Specs"];

    static readonly HashSet<string> TestFrameworkAssemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "xunit.core",
        "xunit.assert",
        "xunit.v3.core",
        "xunit.v3.assert",
        "nunit.framework",
        "Microsoft.VisualStudio.TestPlatform.TestFramework",
        "Microsoft.VisualStudio.TestPlatform.ObjectModel",
        "TUnit.Core",
    };

    // A project is a test project if it references a test framework assembly, which is independent
    // of naming convention. MSBuildWorkspace resolves metadata references from files, so FilePath
    // is the reference's ".dll" path, and project-to-project references live in ProjectReferences
    // rather than here. Projects that failed to restore have no references at all, so the older
    // naming convention is kept as a fallback.
    internal static bool IsTestProject(Project project) =>
        IsTestProject(
            project.Name,
            project.MetadataReferences.OfType<PortableExecutableReference>().Select(r => r.FilePath)
        );

    internal static bool IsTestProject(string projectName, IEnumerable<string?> referencePaths) =>
        referencePaths.Any(p => p is not null && TestFrameworkAssemblies.Contains(Path.GetFileNameWithoutExtension(p)))
        || TestNameSuffixes.Any(s => projectName.EndsWith(s, StringComparison.OrdinalIgnoreCase));
}
