using System.Text.Json.Serialization;
using Dependinator.UI.Shared.Types;

// Serializable data-transfer objects for persisting and loading the model to and from storage,
// including the versioned on-disk format.
namespace Dependinator.UI.Modeling.Dtos;

[Serializable]
record ModelDto
{
    public const string CurrentFormatVersion = "8";
    public string FormatVersion { get; init; } = CurrentFormatVersion;

    public required string Name { get; init; }
    public double Zoom { get; init; } = 0;
    public Pos Offset { get; init; } = Pos.None;
    public Rect ViewRect { get; init; } = Rect.None;

    // Defaulted, so models cached before this existed still deserialize (no FormatVersion bump).
    public bool IncludeTestProjects { get; init; }

    // The automatic layout version the model was saved with (NodeLayout.CurrentLayoutVersion);
    // 0 for models saved before it existed. Defaulted (no FormatVersion bump).
    public int LayoutVersion { get; init; }

    public required IReadOnlyList<NodeDto> Nodes { get; init; }
    public required IReadOnlyList<LinkDto> Links { get; init; }
    public IReadOnlyList<LineDto> Lines { get; init; } = [];

    // Defaulted, so models saved before rules existed still deserialize (no FormatVersion bump).
    public IReadOnlyList<RuleDto> Rules { get; init; } = [];

    // The rules not to suggest again (see DismissedRule). Defaulted (no FormatVersion bump).
    public IReadOnlyList<RuleDto> DismissedRules { get; init; } = [];

    // Defaulted, so models saved before allowed violations existed still deserialize (no FormatVersion bump).
    public IReadOnlyList<AllowedViolationDto> AllowedViolations { get; init; } = [];

    // The rules of the other kinds than "must not use" (RuleDto.Kind), and the dependencies allowed
    // under them, in lists of their own: a version that knows only "must not use" skips them,
    // instead of reading "only X may use Y" or layers as "X must not use Y". Defaulted (no
    // FormatVersion bump).
    public IReadOnlyList<RuleDto> KindRules { get; init; } = [];
    public IReadOnlyList<RuleDto> KindDismissedRules { get; init; } = [];
    public IReadOnlyList<AllowedViolationDto> KindAllowedViolations { get; init; } = [];

    // Defaulted, so models saved before accepted cycles existed still deserialize (no FormatVersion bump).
    public IReadOnlyList<AcceptedCycleDto> AcceptedCycles { get; init; } = [];

    // The problems the last parse found (compile errors), so the problem indicator shows them
    // for a model opened from the cache, before (or without) a new parse. Defaulted (no
    // FormatVersion bump).
    public IReadOnlyList<ParseProblemDto> ParseProblems { get; init; } = [];

    // For a workspace model: the sources the user chose it to be made of, and the ones left
    // out (see WorkspaceSource). Defaulted (no FormatVersion bump).
    public IReadOnlyList<WorkspaceSourceDto> WorkspaceSources { get; init; } = [];

    // What this model and its cloud copy had in common at their last sync (see CloudSyncMark);
    // null for a model that was never synced. It is this device's own: left out of the cloud
    // copy.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CloudSyncMark? CloudSync { get; init; }

    // Only in a snapshot sent to the cloud: the branch and commit of the code it was parsed
    // from. A device that takes the snapshot keeps it in its mark (CloudSyncMark.ParsedFrom).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ParsedFromDto? ParsedFrom { get; init; }
}

// The git branch ("" for a detached head) and commit of the code a model was parsed from.
[Serializable]
record ParsedFromDto(string Branch, string Commit);

// What a model on this device and its copy in the cloud had in common when they were last
// synced (AppCloudSyncService). Kept in the saved model, so the two are never out of step: a
// model that is parsed anew (nothing saved here, or a saved model that could not be read) has
// no mark, and takes what the cloud has instead of sending its own emptiness as a change.
// Account: whose cloud it was (a mark of another account's cloud is no mark).
// SnapshotHash: the hash of the cloud's snapshot (the parsed model) that this model was last
// sent as or taken from.
// UserPartVersion, Rules, Layout: the user's part as it was in the cloud then, which the next
// sync merges from: what the model says differently since is this device's change, and what
// the cloud says differently is another device's.
// ParsedFrom: the branch and commit of that snapshot (null: not known, or not in a repo). On a
// device that shows the snapshot it is what the picture is of, and the branch its edits are
// made on; on a device that parses the model it is what it last said the snapshot is of.
[Serializable]
record CloudSyncMark(
    string Account,
    string SnapshotHash,
    string UserPartVersion,
    string Rules,
    string Layout,
    ParsedFromDto? ParsedFrom = null
);

// A source of a workspace model and whether it is in the model (see Models.WorkspaceSource).
[Serializable]
record WorkspaceSourceDto
{
    public required string Path { get; init; }
    public bool IsIncluded { get; init; }
    public string? RootName { get; init; }
    public bool IsInModel { get; init; }

    // Where the user chose to show the source (see Models.WorkspaceSource): null is Automatic
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ShownIn { get; init; }
}

// A problem the last parse found (see Dependinator.Core.Parsing.ParseProblem).
[Serializable]
record ParseProblemDto
{
    public required string Message { get; init; }
    public int ErrorCount { get; init; }
    public string? NodeName { get; init; }

    // In a workspace model: the key of the source the problem is of (see ParseProblem).
    public string? Source { get; init; }
}

// An architecture rule of its kind: "From" must not depend on "To", only "From" may use "To", or
// layers (From the top one, To the bottom one), with why (node names, see ArchitectureRule); also
// a dismissed rule (see DismissedRule).
[Serializable]
record RuleDto
{
    public required string From { get; init; }
    public required string To { get; init; }
    public string Reason { get; init; } = "";

    // The rule's kind (RuleKind; only in ModelDto.KindRules) and a layers rule's layers, top first.
    // Defaulted (no FormatVersion bump).
    public int Kind { get; init; }
    public IReadOnlyList<string>? Layers { get; init; }
}

// A dependency that breaks the rule (its kind, From and To) and that the user allowed, with why:
// the units at both ends (node names, see AllowedViolation).
[Serializable]
record AllowedViolationDto
{
    public required string From { get; init; }
    public required string To { get; init; }
    public required string Source { get; init; }
    public required string Target { get; init; }
    public string Reason { get; init; } = "";

    // Marked to fix later, with the planned change as the Reason. Defaulted (no FormatVersion bump).
    public bool IsToFix { get; init; }

    // The kind of the rule it breaks (RuleKind; only in ModelDto.KindAllowedViolations) and, for
    // layers, the rule's layers. Defaulted (no FormatVersion bump).
    public int RuleKind { get; init; }
    public IReadOnlyList<string>? Layers { get; init; }
}

// A circular dependency the user accepted, with why, or marked to fix later, with the planned
// change (node names, see AcceptedCycle).
[Serializable]
record AcceptedCycleDto
{
    public required string Container { get; init; }
    public required IReadOnlyList<string> Members { get; init; }
    public string Reason { get; init; } = "";
    public bool IsToFix { get; init; }
}
