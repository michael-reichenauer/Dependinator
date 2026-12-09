namespace Dependinator.UI.Diagrams.Ai;

// What a place that asks an AI needs from it: one answer to a prompt, lookups in the open model
// with Dependinator's tools while it answers (the Ask panel), or changes to the code.
[Flags]
public enum AiCapability
{
    None = 0,
    Answer = 1,
    ModelTools = 2,
    EditCode = 4,
}

// An AI the app can ask, named by its AiSource: how the provider menus and Settings › AI show it
// (icon, a line on what it uses and costs) and what it can do. Another provider (Codex, Gemini) is
// another AiSource value and another entry in All, asked through IAiService.
public sealed record AiProvider(AiSource Source, string Id, string Icon, string Detail, AiCapability Capabilities)
{
    public static readonly AiProvider Claude = new(
        AiSource.Claude,
        "claude",
        MudBlazor.Icons.Material.Outlined.AutoAwesome,
        "Your Anthropic API key, a few cents per answer",
        AiCapability.Answer | AiCapability.ModelTools
    );

    public static readonly AiProvider ClaudeCode = new(
        AiSource.ClaudeCode,
        "code",
        MudBlazor.Icons.Material.Outlined.Terminal,
        "Claude Code on this computer, your Claude login (experimental)",
        AiCapability.Answer | AiCapability.ModelTools | AiCapability.EditCode
    );

    // A model VS Code offers to extensions (its Language Model API), Copilot's unless the user picks
    // another in Settings › AI. Only in the VS Code host, and only where VS Code has a model. It
    // looks things up with the model tools (the Ask panel) like Claude. It changes code by handing
    // the prompt to Copilot Chat in agent mode ("Fix with Copilot"), which edits with its own tools.
    public static readonly AiProvider Copilot = new(
        AiSource.Copilot,
        "copilot",
        MudBlazor.Icons.Material.Outlined.Code,
        "A model VS Code offers, such as GitHub Copilot's, with your Copilot plan",
        AiCapability.Answer | AiCapability.ModelTools | AiCapability.EditCode
    );

    public static readonly AiProvider Chat = new(
        AiSource.Chat,
        "chat",
        MudBlazor.Icons.Material.Outlined.Forum,
        "Copy a prompt into claude.ai or any AI chat, then paste its answer back. Free",
        AiCapability.Answer
    );

    // Your AI chat where Settings › AI says the AI there reads and changes the code itself (a
    // Claude Code project on claude.ai, say): a coding agent like Claude Code, asked through a
    // copied prompt. IAiService.GetChoiceAsync offers it in place of Chat.
    public static readonly AiProvider CodingChat = Chat with
    {
        Capabilities = AiCapability.Answer | AiCapability.EditCode,
    };

    // In the order the menus list them.
    public static readonly IReadOnlyList<AiProvider> All = [Claude, ClaudeCode, Copilot, Chat];

    public string Name => Source.Name();

    // Claude's own routes (the API and Claude Code): their icons are in Claude's coral. Other
    // providers keep neutral icons, so the color says whose AI it is and the symbol how it runs.
    public bool IsClaude => Source is AiSource.Claude or AiSource.ClaudeCode;

    public string IconClass => IsClaude ? "dep-ai__claude-icon" : "";

    public bool Can(AiCapability need) => (Capabilities & need) == need;

    // What a menu says under the name, by what the place needs: where your AI chat changes the
    // code there is no answer to paste back.
    public const string CodingChatDetail = "Copy the prompt into your AI chat, which makes the change";

    public string DetailFor(AiCapability need) =>
        Source is AiSource.Chat && need.HasFlag(AiCapability.EditCode) ? CodingChatDetail : Detail;

    // The main button's text: "Ask Claude Code", or "Ask Claude Code again" once it answered.
    public string AskText(bool again) =>
        Source is AiSource.Chat ? "Use your AI chat"
        : again ? $"Ask {Name} again"
        : $"Ask {Name}";
}

// The providers the user can ask now (Claude Code only where it is turned on, Copilot only in VS
// Code with a model, only the AI chat in the standalone browser app) and the one they made the default, if any (Settings › AI).
public sealed record AiChoice(IReadOnlyList<AiProvider> Providers, AiSource? Default)
{
    public static readonly AiChoice ChatOnly = new([AiProvider.Chat], null);

    public bool Offers(AiSource source) => Providers.Any(p => p.Source == source);

    public bool IsDefault(AiProvider provider) => provider.Source == Default;

    // The default, where it can do what is needed, or else the first provider that can.
    public AiProvider? DefaultFor(AiCapability need) =>
        Providers.FirstOrDefault(p => p.Source == Default && p.Can(need)) ?? Providers.FirstOrDefault(p => p.Can(need));

    // Only the providers a place can use (one without a prompt to copy offers no AI chat).
    public AiChoice Where(Func<AiProvider, bool> predicate)
    {
        List<AiProvider> providers = [.. Providers.Where(predicate)];
        return new(providers, providers.Any(p => p.Source == Default) ? Default : null);
    }
}
