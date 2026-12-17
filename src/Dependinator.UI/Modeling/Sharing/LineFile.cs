using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

// The user's part of a model as text files that can live in the repo beside the code and merge
// like it (the design: https://claude.ai/artifact/Xz9ESSxw857qJ5jq4UY4xA): what the parser and
// the layout make of the code is left out, since it can be made again.
namespace Dependinator.UI.Modeling.Sharing;

// What a line of a file is about: lines sort by the order of their kind, then by key, and of two
// lines with the same subject the last one wins.
readonly record struct LineSubject(int Order, string Key) : IComparable<LineSubject>
{
    public int CompareTo(LineSubject other) =>
        Order != other.Order ? Order.CompareTo(other.Order) : string.CompareOrdinal(Key, other.Key);

    // A key of several names: a tab cannot be in a name.
    public static string KeyOf(IEnumerable<string> parts) => string.Join('\t', parts);
}

// The lines read from a file.
sealed class FileLines
{
    public Dictionary<LineSubject, JsonObject> Lines { get; } = [];

    // The lines of a kind this version does not know (a teammate's newer version wrote them): kept
    // as they are and written back, so an older version never removes them.
    public List<string> Unknown { get; } = [];

    // The lines that could not be read (what a merge left behind, a half-written line).
    public int UnreadableCount { get; set; }
}

// The text format the model's files share: one small JSON object per line, so every line is
// valid by itself and a merge that takes lines from both sides (`merge=union`) cannot break the
// file. A reader skips what it cannot read; a writer sorts, so the same content is always the
// same text and changes to different things are changes to different lines.
static class LineFile
{
    // The first line of a file: which file it is and the version of its format.
    public const string HeaderProperty = "dependinator";
    public const int FormatVersion = 1;

    // Names are written as they are (`List<T>`, `å`), not as \u escapes: the files are read by
    // people in a diff, and never embedded in a web page.
    static readonly JsonSerializerOptions jsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // subjectOf: what a line is about, or null for a line of a kind that is not known.
    public static FileLines Read(string? text, Func<JsonObject, LineSubject?> subjectOf)
    {
        var lines = new FileLines();
        foreach (var rawLine in (text ?? "").Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;
            if (Parse(line) is not { } json)
            {
                lines.UnreadableCount++;
                continue;
            }
            if (json.ContainsKey(HeaderProperty))
                continue;

            LineSubject? subject;
            try
            {
                subject = subjectOf(json);
            }
            catch (FormatException)
            {
                // A known kind of line that does not say what it is about
                lines.UnreadableCount++;
                continue;
            }

            if (subject is { } known)
                lines.Lines[known] = json;
            else if (!lines.Unknown.Contains(line))
                lines.Unknown.Add(line);
        }
        return lines;
    }

    // old: the lines of the text that is replaced. Its lines of an unknown kind are written
    // again, and so is what an old line says in properties this version does not know
    // (knownProperties are the ones it does): a teammate's newer version wrote them.
    public static string Write(
        string fileKind,
        IReadOnlyDictionary<LineSubject, JsonObject> lines,
        FileLines old,
        IReadOnlySet<string> knownProperties
    )
    {
        foreach (var (subject, json) in lines)
        {
            if (!old.Lines.TryGetValue(subject, out var oldJson) || ReferenceEquals(oldJson, json))
                continue;
            foreach (var (name, value) in oldJson.Where(p => !knownProperties.Contains(p.Key)))
            {
                if (!json.ContainsKey(name))
                    json[name] = value?.DeepClone();
            }
        }

        var header = new JsonObject { [HeaderProperty] = fileKind, ["version"] = FormatVersion };
        var text = new System.Text.StringBuilder();
        text.Append(header.ToJsonString(jsonOptions)).Append('\n');
        foreach (var (_, json) in lines.OrderBy(l => l.Key))
            text.Append(json.ToJsonString(jsonOptions)).Append('\n');
        foreach (var line in old.Unknown.Order(StringComparer.Ordinal))
            text.Append(line).Append('\n');
        return text.ToString();
    }

    // One text of three: what both sides started from (origin), this side's text and the other
    // side's. Each thing is as this side has it where this side changed it (or removed it), and
    // as the other side has it elsewhere, so neither side's changes to different things are lost.
    public static string Merge(
        string fileKind,
        string? origin,
        string ours,
        string theirs,
        Func<JsonObject, LineSubject?> subjectOf
    )
    {
        var originLines = Read(origin, subjectOf);
        var ourLines = Read(ours, subjectOf);
        var theirLines = Read(theirs, subjectOf);

        var merged = new Dictionary<LineSubject, JsonObject>();
        foreach (var subject in ourLines.Lines.Keys.Union(theirLines.Lines.Keys))
        {
            var ourLine = ourLines.Lines.GetValueOrDefault(subject);
            var isOursChanged = !IsSame(ourLine, originLines.Lines.GetValueOrDefault(subject));
            if ((isOursChanged ? ourLine : theirLines.Lines.GetValueOrDefault(subject)) is { } line)
                merged[subject] = line;
        }

        var unknown = new FileLines();
        unknown.Unknown.AddRange(ourLines.Unknown.Union(theirLines.Unknown));
        return Write(fileKind, merged, unknown, new HashSet<string>());
    }

    static bool IsSame(JsonObject? line1, JsonObject? line2) =>
        line1?.ToJsonString(jsonOptions) == line2?.ToJsonString(jsonOptions);

    static JsonObject? Parse(string line)
    {
        if (!line.StartsWith('{'))
            return null; // A conflict marker, or anything else that is no line of ours
        try
        {
            return JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

// Reads the values of a line. A value that is missing or of another type is null (not set):
// one odd value, written by hand or left by a merge, must not stop the file from being read.
static class JsonLineExtensions
{
    public static string? Text(this JsonObject json, string name) => AsText(json[name]);

    public static bool Flag(this JsonObject json, string name) =>
        json[name] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    public static double? Number(this JsonObject json, string name) => AsNumber(json[name]);

    // The texts of an array; null when it is no array of only texts.
    public static IReadOnlyList<string>? Texts(this JsonObject json, string name) =>
        json[name] is JsonArray array && array.Select(AsText).ToList() is var texts && !texts.Contains(null)
            ? [.. texts.OfType<string>()]
            : null;

    // The numbers of an array; null when it is no array of only numbers.
    public static IReadOnlyList<double>? Numbers(this JsonNode? node) =>
        node is JsonArray array && array.Select(AsNumber).ToList() is var numbers && !numbers.Contains(null)
            ? [.. numbers.Select(n => n!.Value)]
            : null;

    static string? AsText(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    static double? AsNumber(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number) ? number : null;

    public static JsonArray ToJsonArray(this IEnumerable<string> texts) => new([.. texts.Select(t => (JsonNode)t)]);

    // Sets a text that has something in it; nothing is written for null or "".
    public static void SetText(this JsonObject json, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
            json[name] = value;
    }

    public static void SetFlag(this JsonObject json, string name, bool value)
    {
        if (value)
            json[name] = true;
    }
}
