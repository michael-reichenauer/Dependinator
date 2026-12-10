using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Dependinator.Core.Parsing.Utils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.MSBuild;

namespace Dependinator.Roslyn.Parsing;

// A project's compilation, with its compile errors counted.
record CompiledProject(Compilation Compilation, int ErrorCount);

// Turns a project into the Roslyn compilation that the parsers read symbols from. Creates the
// MSBuild workspace (which needs an installed .NET SDK), runs the source generators the
// workspace could not load (Razor, or .razor components would be missing), and counts the
// compile errors. Also keeps one semantic model per syntax tree, since Roslyn makes a new one
// on every request.
static class Compiler
{
    public static Result<MSBuildWorkspace> CreateWorkspace()
    {
        // Registering MSBuild fails when no .NET SDK is installed; report that instead of
        // letting MSBuildWorkspace.Create() fail later with an obscure type load error.
        if (MSBuildLocatorHelper.Register() is Error e)
            return e;

        try
        {
            return MSBuildWorkspace.Create();
        }
        catch (Exception ex)
        {
            Log.Exception(ex, "Failed to create MSBuild workspace");
            return new Error("Failed to create an MSBuild workspace. Is the .NET SDK installed?", ex);
        }
    }

    public static async Task<Result<CompiledProject>> GetCompilationAsync(Project project)
    {
        var compilation = await WithUsableLanguageVersion(project).GetCompilationAsync();
        if (compilation is null)
            return new Error($"No compilation (project may not be supported/loaded) for {project.FilePath}.");

        // MSBuildWorkspace.GetCompilationAsync runs the source generators it can load, but not
        // the Razor generator, so .razor components would be missing. Run that one manually.
        compilation = RunUnloadableSourceGenerators(project, compilation);
        GeneratedCode.MarkGeneratorOutput(compilation, project.Documents.Select(d => d.FilePath));

        // Compile errors (e.g. missing references) can cause missing nodes/links in the model,
        // so they are reported (as a parse problem, see SourceParser). The parse still proceeds
        // with whatever Roslyn could resolve.
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        var errorCount = errors.Count;
        if (errorCount > 0)
            Log.Warn(
                $"{errorCount} errors in {project.Name}, e.g.: "
                    + string.Join(" | ", errors.Take(5).Select(e => e.ToString()))
            );

        return new CompiledProject(compilation, errorCount);
    }

    // The parser's own Roslyn can be older than the user's SDK. It then does not know the
    // project's language version (say "15"), falls back to its default and reports every newer
    // feature as a "currently in Preview" error (CS8652), which nothing in the source can fix.
    // An unrecognized (or unset) version shows as Default, so compile those with all the features
    // this Roslyn has.
    internal static Project WithUsableLanguageVersion(Project project)
    {
        if (
            project.ParseOptions is not CSharpParseOptions { SpecifiedLanguageVersion: LanguageVersion.Default } options
        )
            return project;
        return project.WithParseOptions(options.WithLanguageVersion(LanguageVersion.Preview));
    }

    public static IEnumerable<INamedTypeSymbol> GetAllTypes(Compilation compilation)
    {
        return GetAllNamedTypes(compilation.Assembly.GlobalNamespace);
    }

    // Compilation.GetSemanticModel creates a fresh model (empty binding cache) on every call,
    // so cache one model per syntax tree to reuse binding work across the many members parsed
    // from the same file. Weak-keyed by compilation so models are released with it.
    static readonly ConditionalWeakTable<Compilation, ConcurrentDictionary<SyntaxTree, SemanticModel>> semanticModels =
        new();

    public static SemanticModel GetSemanticModel(Compilation compilation, SyntaxTree syntaxTree)
    {
        var models = semanticModels.GetOrCreateValue(compilation);
        return models.GetOrAdd(syntaxTree, tree => compilation.GetSemanticModel(tree));
    }

    internal static IEnumerable<INamedTypeSymbol> GetAllNamedTypes(INamespaceSymbol ns)
    {
        foreach (var member in ns.GetMembers())
        {
            if (member is INamespaceSymbol childNs)
            {
                foreach (var t in GetAllNamedTypes(childNs))
                    yield return t;
            }
            else if (member is INamedTypeSymbol namedType)
            {
                foreach (var t in GetAllNamedTypes(namedType))
                    yield return t;
            }
        }
    }

    static IEnumerable<INamedTypeSymbol> GetAllNamedTypes(INamedTypeSymbol type)
    {
        yield return type;

        foreach (var nested in type.GetTypeMembers())
        {
            foreach (var t in GetAllNamedTypes(nested))
                yield return t;
        }
    }

    static Compilation RunUnloadableSourceGenerators(Project project, Compilation compilation)
    {
        var generators = new List<ISourceGenerator>();
        foreach (var reference in project.AnalyzerReferences)
        {
            // The workspace already ran the generators Roslyn's loader finds (their output is
            // in the compilation): running them again would define every generated type twice
            // (49 false "already contains a definition" errors in the Functions project).
            if (reference.GetGenerators(project.Language).Any())
                continue;

            // Roslyn's analyzer loader silently returns no generators for the Razor source
            // generator because it can't resolve its sibling DLLs. Fall back to manual loading.
            if (reference is AnalyzerFileReference fileRef && File.Exists(fileRef.FullPath))
            {
                foreach (var generator in LoadGeneratorsFromFile(fileRef.FullPath))
                    generators.Add(generator);
            }
        }

        if (generators.Count == 0)
            return compilation;

        var parseOptions = compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions;
        var additionalTexts = project
            .AdditionalDocuments.Select(d => (AdditionalText)new ProjectAdditionalText(d))
            .ToArray();
        var configOptionsProvider = project.AnalyzerOptions.AnalyzerConfigOptionsProvider;

        var driver = CSharpGeneratorDriver.Create(generators, additionalTexts, parseOptions, configOptionsProvider);

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);

        foreach (var d in diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
            Log.Warn($"Generator Error in {project.Name}: {d}");

        return updated;
    }

    // Cache load contexts per generator path so repeat compilations don't re-load the assembly
    // (AssemblyLoadContext does not allow loading the same path twice into different contexts).
    static readonly ConcurrentDictionary<string, GeneratorLoadContext> generatorContexts = new();

    static IEnumerable<ISourceGenerator> LoadGeneratorsFromFile(string path)
    {
        Assembly assembly;
        try
        {
            var ctx = generatorContexts.GetOrAdd(path, p => new GeneratorLoadContext(p));
            assembly = ctx.LoadFromAssemblyPath(path);
        }
        catch (Exception ex)
        {
            Log.Warn($"Failed to load generator assembly {path}: {ex.Message}");
            yield break;
        }

        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            // Some types failing to load is expected (generator-internal dependencies);
            // use the types that did load.
            types = ex.Types.Where(t => t is not null).ToArray()!;
        }

        foreach (var type in types)
        {
            if (type is null || type.IsAbstract)
                continue;

            if (typeof(IIncrementalGenerator).IsAssignableFrom(type))
            {
                IIncrementalGenerator? incremental = null;
                try
                {
                    incremental = (IIncrementalGenerator)Activator.CreateInstance(type)!;
                }
                catch (Exception ex)
                {
                    Log.Warn($"Failed to instantiate generator {type.FullName}: {ex.Message}");
                }
                if (incremental is not null)
                    yield return incremental.AsSourceGenerator();
            }
            else if (typeof(ISourceGenerator).IsAssignableFrom(type))
            {
                ISourceGenerator? source = null;
                try
                {
                    source = (ISourceGenerator)Activator.CreateInstance(type)!;
                }
                catch (Exception ex)
                {
                    Log.Warn($"Failed to instantiate generator {type.FullName}: {ex.Message}");
                }
                if (source is not null)
                    yield return source;
            }
        }
    }

    // Resolves a generator's dependencies from its own directory, but prefers assemblies
    // already loaded in the default context. This is critical for type identity: the generator's
    // IIncrementalGenerator reference must resolve to the same assembly as typeof(IIncrementalGenerator)
    // in our code, which lives in the default context. Without this, the type check silently fails
    // in hosts (like dotnet watch) where assembly resolution differs from the test runner.
    sealed class GeneratorLoadContext : AssemblyLoadContext
    {
        readonly string directory;

        public GeneratorLoadContext(string generatorPath)
            : base(isCollectible: false)
        {
            directory = Path.GetDirectoryName(generatorPath)!;
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // Return the assembly from the default context if already loaded there (match by
            // name only, ignoring version). This keeps type identity intact: the generator's
            // IIncrementalGenerator resolves to the same type as typeof(IIncrementalGenerator)
            // in our code. Version-tolerant matching is needed because the SDK's Razor generator
            // targets a newer Microsoft.CodeAnalysis than the app's NuGet packages.
            var loaded = Default.Assemblies.FirstOrDefault(a =>
                string.Equals(a.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase)
            );
            if (loaded is not null)
                return loaded;

            // Fall back to sibling DLLs for generator-specific dependencies
            var candidate = Path.Combine(directory, assemblyName.Name + ".dll");
            if (File.Exists(candidate))
            {
                try
                {
                    return LoadFromAssemblyPath(candidate);
                }
                catch
                {
                    return null;
                }
            }
            return null;
        }
    }

    // Gives a project's additional file (such as a .razor file) to the source generators that
    // Compiler runs itself, which read their input as AdditionalText.
    sealed class ProjectAdditionalText(TextDocument doc) : AdditionalText
    {
        public override string Path { get; } = doc.FilePath ?? doc.Name;

        public override Microsoft.CodeAnalysis.Text.SourceText? GetText(CancellationToken cancellationToken = default)
        {
            return doc.GetTextAsync(cancellationToken).GetAwaiter().GetResult();
        }
    }
}
