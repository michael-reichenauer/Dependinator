using System.Text.Json.Serialization;
using Dependinator.UI.Shared.Types;

namespace Dependinator.UI.Modeling.Dtos;

[Serializable]
record LineDto
{
    public required string LineId { get; init; }
    public required IReadOnlyList<Pos> SegmentPoints { get; init; }

    // Always written on save; null only in caches from before auto-routing existed, where all
    // segment points were user-placed.
    public bool? IsSegmentsUserSet { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? Description { get; init; }

    // The user's label on the line, and (only together with it) the endpoint node names: line
    // ids are hashes, so a label kept for a line that does not exist right now (a split line
    // after a reload) needs the names to tell when its nodes are gone for good.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? Label { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? LabelDescription { get; init; }

    // Where along the line the label sits (Line.LabelPosition); null where the user has not dragged it (placed automatically).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double? LabelPosition { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? Source { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? Target { get; init; }

    // The line's end nodes, as the model that made the DTO knows them, for the model's layout
    // file (Sharing.LayoutFile), which names a line by its ends: the id is a hash of them. Never
    // saved (so the content hash of a saved model is what it was), and null in a DTO that was read.
    [JsonIgnore]
    public LineEndsDto? Ends { get; init; }
}

record LineEndsDto(string Source, string Target, bool IsInheritance);
