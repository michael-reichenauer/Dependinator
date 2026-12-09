using System.Text;
using Dependinator.Core.Shared;
using Dependinator.UI.Diagrams.Ai;
using Dependinator.UI.Modeling;
using Dependinator.UI.Modeling.Models;
using static Dependinator.UI.Diagrams.Ai.PromptParts;
using NodeType = Dependinator.Core.Parsing.NodeType;

namespace Dependinator.UI.Diagrams.NodeHelp;

// The text that asks an AI that can change the code (Claude Code) to add or improve the comments of
// some namespaces and types (or Bicep modules and resources, or TypeScript and JavaScript files and
// types), and the descriptions of projects (their
// [assembly: AssemblyDescription(...)] attribute), which Dependinator shows as their descriptions. Each one is listed with where it is declared, its comment now, and the parts
// outside it that it uses and that use it, which a good comment puts it among. It says where a
// comment must go for the parser to read it: right above the declaration, and for a namespace in
// one file only, since the parser shows the comments above every declaration of it.
static class CommentsPrompt
{
    // More than this in one run may not finish in time; the dialog warns.
    public const int ManyTargets = 150;

    const int MaxTargets = 400;
    const int MaxLinkedUnits = 5;

    // The nodes whose comments to improve: the given ones, and by the depth their children or
    // everything inside them, that the parser reads a comment for (projects, namespaces and types
    // with a place in the code, Bicep modules and resources), outermost first.
    public static IReadOnlyList<Node> Targets(IEnumerable<Node> nodes, CommentsDepth depth) =>
        [
            .. nodes
                .SelectMany(n =>
                    depth switch
                    {
                        CommentsDepth.All => n.DescendantsAndSelfPreOrder(),
                        CommentsDepth.Children => ShownChildren(n).Prepend(n),
                        _ => [n],
                    }
                )
                .Where(IsCommentable)
                .Distinct()
                .OrderBy(n => n.Name, StringComparer.Ordinal),
        ];

    // Whether the nodes and their children are another choice than the nodes alone and than
    // everything inside them; the dialog offers the middle choice only then.
    public static bool HasChildrenScope(IReadOnlyList<Node> nodes)
    {
        var children = Targets(nodes, CommentsDepth.Children).Count;
        return children > Targets(nodes, CommentsDepth.Node).Count
            && children < Targets(nodes, CommentsDepth.All).Count;
    }

    // The children as the diagram shows them: those of a pass-through child count as well as the
    // child itself, which the diagram leaves out but which has its comment in the code all the same.
    static IEnumerable<Node> ShownChildren(Node node) =>
        node.Children.SelectMany(child => child.IsPassThrough ? ShownChildren(child).Prepend(child) : [child]);

    public static bool IsCommentable(Node node) =>
        !node.IsManual
        && node.FileSpan is not null
        && (
            node.Type.IsType
            || node.Type
                is NodeType.Assembly
                    or NodeType.Namespace
                    or NodeType.Module
                    or NodeType.Resource
                    or NodeType.SourceFile
        );

    // A C# project, whose description is an attribute (or its project file's property), not a comment.
    public static bool IsProject(Node node) => node.Type is NodeType.Assembly;

    // Copied for another target (PromptTarget): an agent with its own copy of the repository also
    // gets where the paths start and to open a pull request; an AI chat, which cannot read the code,
    // writes each comment from what the prompt lists and gives them back to paste in.
    public static string Build(
        IModel model,
        IReadOnlyList<Node> targets,
        PromptTarget promptTarget = PromptTarget.LocalAgent
    )
    {
        if (targets.Count == 0)
            return "";

        var isBicep = targets.Any(IsBicep);
        var isProject = targets.Any(IsProject);
        var isScript = targets.Any(IsScript);
        var isCSharp = targets.Any(t => !IsBicep(t) && !IsProject(t) && !IsScript(t));
        var parts = Join([
            .. isProject ? ["projects"] : Array.Empty<string>(),
            .. isCSharp ? ["namespaces", "types"] : Array.Empty<string>(),
            .. isBicep ? ["modules", "resources"] : Array.Empty<string>(),
            .. isScript ? ["files", "types"] : Array.Empty<string>(),
        ]);

        var text = new StringBuilder();
        text.AppendLine(
            $"Please add or improve the code comments of the {parts} listed below. Dependinator, a tool that maps "
                + "the structure and dependencies of this codebase as a diagram, shows these comments as their "
                + "descriptions, so that a developer can see what each part is for without opening the code."
        );
        if (Codebase(targets[0]) is { } codebase)
            text.AppendLine().AppendLine(codebase);

        text.AppendLine()
            .Append(
                isCSharp ? GoodComment
                : isBicep ? GoodComment.Replace("namespace or type", "module or resource")
                : isScript ? GoodComment.Replace("namespace", "file")
                : GoodComment
            );
        if (isProject)
            text.Append(GoodProjectDescription);
        text.AppendLine().AppendLine("## Where a comment goes").AppendLine();
        if (isProject)
            text.Append(ProjectPlaces);
        if (isCSharp)
            text.Append(CSharpPlaces);
        if (isBicep)
            text.Append(BicepPlaces);
        if (isScript)
            text.Append(ScriptPlaces);
        text.AppendLine().Append(Rules);

        text.AppendLine().AppendLine($"## The {(targets.Count == 1 ? "one" : targets.Count)} to comment").AppendLine();
        foreach (var target in targets.Take(MaxTargets))
            AppendTarget(text, model, target);
        if (targets.Count > MaxTargets)
            text.AppendLine($"(… and {targets.Count - MaxTargets} more, left for another run.)").AppendLine();

        if (promptTarget is PromptTarget.CodingAgent)
        {
            AppendCodingAgentSection(text, model);
            text.AppendLine();
        }
        text.Append(promptTarget is PromptTarget.Chat ? ChatDone : Done);
        // An AI chat has only the prompt: what assumes reading the code is said for it instead.
        return promptTarget is PromptTarget.Chat
            ? text.ToString()
                .Replace("True to the code: read the code before you write.", "True to what this prompt says of it.")
                .Replace(
                    "If you cannot tell what something is for, write what you can tell from the code, and say in your summary which ones need a closer look.",
                    "If you cannot tell what something is for, say so instead of guessing."
                )
            : text.ToString();
    }

    const string GoodComment = """
        ## What a good comment says

        - What the namespace or type is for, and the role it plays among the parts that use it and that it uses. Not a restatement of its name.
        - Why it is there or built this way, when that is not obvious: a decision, a constraint, a trap.
        - Briefly: one to three sentences for a type, two to four for a namespace. Plain words, no marketing.
        - True to the code: read the code before you write. Keep what an existing comment says that is still right and useful, and correct what is wrong or out of date.

        """;

    const string GoodProjectDescription = """
        - For a project: what it does in the codebase and its place among the other projects, in one or two sentences.

        """;

    const string ProjectPlaces = """
        - A project's description is its `[assembly: AssemblyDescription("...")]` attribute (from `System.Reflection`), in the file named for it below. Rewrite the attribute where it is, or, if the project has none, add it in that file, below its `using` lines (with `using System.Reflection;` if the file lacks it). If the named file is the project file (`.csproj`), or the project file already sets a `<Description>` property, change or add that `<Description>` instead and add no attribute: the build generates the attribute from it, and a second one does not compile.

        """;

    const string CSharpPlaces = """
        - A type's comment goes right above its declaration (above its attributes), in the style the file or the codebase already uses: `//` lines or a `///` summary.
        - A namespace's comment goes right above its `namespace` line, with no blank line between them, and only in the file named for it below. Dependinator shows the comments above every declaration of a namespace, so do not add it to other files, and leave a comment in another file alone unless it describes the whole namespace (then move it into the named file). A comment with a blank line below it is read as a file header, not a description.

        """;

    const string BicepPlaces = """
        - A Bicep module's or resource's comment is its `@description('...')` decorator, right above its declaration.

        """;

    const string ScriptPlaces = """
        - A TypeScript or JavaScript file's comment goes at the very top of the file (below a `#!` line), as `//` lines or a `/* */` block, with an empty line below it. A comment directly above the first declaration is read as that declaration's, not the file's.
        - A class's, interface's, enum's or type's comment goes right above its declaration, with no blank line between them, in the style the file or the codebase already uses: a JSDoc comment (`/** ... */`) or `//` lines.

        """;

    const string Rules = """
        ## Rules

        - Change comments only (and a project's description attribute or property): no code, no formatting, no renames, and no comments on members.
        - Lines like `-> Some.Target: text` in a comment describe a dependency line in the diagram: keep them, below the description.
        - Leave a comment that is already good as it is.
        - If you cannot tell what something is for, write what you can tell from the code, and say in your summary which ones need a closer look.

        """;

    const string Done = """
        ## When you are done

        Summarize what you did: how many comments you added and rewrote, which you left as they were and why, and which need a closer look. List every file you changed.

        """;

    const string ChatDone = """
        ## Your task

        You see only this prompt, not the code. Write each comment from what is listed for it: its name, where it is, its comment now, and the parts it uses and that use it. Where that is not enough to tell what it is for, say so instead of guessing.

        Reply with one code block per comment, under the name of what it is for and its file and line, written as it goes in the code (`//` lines, a `///` summary, a Bicep `@description`, or the project's attribute), so that I can paste it in. Leave out the ones that are already good, and say which they are.

        """;

    static void AppendTarget(StringBuilder text, IModel model, Node target)
    {
        var span = target.FileSpan!;
        text.AppendLine($"### {Kind(target.Type)} {target.LongName}");
        var place =
            IsProject(target) ? "Its description goes in"
            : target.Type == NodeType.Namespace ? "Its comment goes in"
            : "Declared in";
        var now = IsProject(target) ? "Description now" : "Comment now";
        text.AppendLine($"{place} {DisplayPath(model, span.Path)}, line {span.StartLine + 1}");
        text.AppendLine(target.Description is { } description ? $"{now}: \"{Clip(description)}\"" : $"{now}: none");
        if (Names(NodePrompt.Uses(target)) is { } uses)
            text.AppendLine($"Uses: {uses}");
        if (Names(NodePrompt.UsedBy(target)) is { } usedBy)
            text.AppendLine($"Used by: {usedBy}");
        text.AppendLine();
    }

    static string? Names(IReadOnlyList<(Node Unit, int Links)> units)
    {
        if (units.Count == 0)
            return null;
        var names = string.Join(", ", units.Take(MaxLinkedUnits).Select(u => u.Unit.LongName));
        return units.Count > MaxLinkedUnits ? $"{names} and {units.Count - MaxLinkedUnits} more" : names;
    }

    static bool IsBicep(Node node) => node.Type is NodeType.Module or NodeType.Resource;

    // A TypeScript or JavaScript file, or a type declared in one
    static bool IsScript(Node node) => node.FileSpan is { } span && ModelPaths.IsScriptFile(span.Path);

    // "a", "a and b", "a, b and c".
    static string Join(IReadOnlyList<string> words) =>
        words.Count < 2 ? string.Concat(words) : $"{string.Join(", ", words.SkipLast(1))} and {words[^1]}";
}
