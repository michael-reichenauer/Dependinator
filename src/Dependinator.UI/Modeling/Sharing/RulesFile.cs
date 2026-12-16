using System.Text.Json.Nodes;
using Dependinator.UI.Modeling.Dtos;
using Dependinator.UI.Modeling.Models;

namespace Dependinator.UI.Modeling.Sharing;

// The decisions about a model's architecture as text (see LineFile), one per line: the rules,
// the dependencies allowed under them, the accepted cycles and the rules not to suggest again,
// each with its reason. A file of its own, so a pull request shows a new rule as one line.
//
//   {"rule":"must_not_use","nodes":["App.Core","App.UI"],"why":"Core ships without the UI"}
//   {"allow":"must_not_use","nodes":["App.Core","App.UI"],"source":"App.Core.A","target":"App.UI.B","why":"…","fix":true}
//   {"cycle":"App.UI","members":["App.UI.Editing","App.UI.Svg"],"why":"…"}
//   {"dismissed":"layers","nodes":["App.UI","App.Core","App.Shared"]}
//
// Nothing is ever left out because its nodes are gone: the model keeps such a rule and shows it
// as unresolved, for the user to remove.
static class RulesFile
{
    public const string FileKind = "rules";

    const string Rule = "rule";
    const string Allow = "allow";
    const string Cycle = "cycle";
    const string Dismissed = "dismissed";

    // The model's decisions as text. previous: the text they replace, for the lines in it of
    // a kind this version does not know.
    public static string Write(ModelDto model, string? previous = null)
    {
        Dictionary<LineSubject, JsonObject> lines = [];
        void Add(JsonObject json)
        {
            // A rule whose nodes do not fit its kind (never made by the app) is left out
            if (SubjectOf(json) is { } subject)
                lines[subject] = json;
        }

        foreach (var rule in Rules(model))
        {
            var json = new JsonObject { [Rule] = KindName(rule.Kind), ["nodes"] = rule.NodeNames.ToJsonArray() };
            json.SetText("why", rule.Reason);
            Add(json);
        }
        foreach (var allowed in AllowedViolations(model))
        {
            var json = new JsonObject
            {
                [Allow] = KindName(allowed.RuleKind),
                ["nodes"] = RuleNodeNames(allowed).ToJsonArray(),
                ["source"] = allowed.SourceName,
                ["target"] = allowed.TargetName,
            };
            json.SetText("why", allowed.Reason);
            json.SetFlag("fix", allowed.IsToFix);
            Add(json);
        }
        foreach (var cycle in model.AcceptedCycles)
        {
            var members = cycle.Members.Distinct().Order(StringComparer.Ordinal);
            var json = new JsonObject { [Cycle] = cycle.Container, ["members"] = members.ToJsonArray() };
            json.SetText("why", cycle.Reason);
            json.SetFlag("fix", cycle.IsToFix);
            Add(json);
        }
        foreach (var dismissed in DismissedRules(model))
        {
            var rule = dismissed.Rule;
            var json = new JsonObject { [Dismissed] = KindName(rule.Kind), ["nodes"] = rule.NodeNames.ToJsonArray() };
            json.SetText("why", dismissed.Reason);
            Add(json);
        }

        return LineFile.Write(FileKind, lines, LineFile.Read(previous, SubjectOf), KnownProperties);
    }

    // See LineFile.Merge
    public static string Merge(string? origin, string ours, string theirs) =>
        LineFile.Merge(FileKind, origin, ours, theirs, SubjectOf);

    // The model with the decisions of the text in place of its own.
    public static ModelDto Apply(ModelDto model, string? text)
    {
        List<ArchitectureRule> rules = [];
        List<DismissedRule> dismissedRules = [];
        List<AllowedViolation> allowedViolations = [];
        List<AcceptedCycleDto> acceptedCycles = [];

        foreach (var (subject, json) in LineFile.Read(text, SubjectOf).Lines.OrderBy(l => l.Key))
        {
            var why = json.Text("why") ?? "";
            var isToFix = json.Flag("fix");
            switch (subject.Order)
            {
                case RuleOrder when ToRule(json, Rule, why) is { } rule:
                    rules.Add(rule);
                    break;
                case AllowOrder when ToRule(json, Allow, "") is { } rule:
                    allowedViolations.Add(
                        new AllowedViolation(
                            rule.FromName,
                            rule.ToName,
                            json.Text("source") ?? "",
                            json.Text("target") ?? "",
                            why,
                            isToFix,
                            rule.Kind,
                            rule.LayersKey
                        )
                    );
                    break;
                case CycleOrder:
                    acceptedCycles.Add(
                        new AcceptedCycleDto
                        {
                            Container = json.Text(Cycle) ?? "",
                            Members = json.Texts("members") ?? [],
                            Reason = why,
                            IsToFix = isToFix,
                        }
                    );
                    break;
                case DismissedOrder when ToRule(json, Dismissed, "") is { } rule:
                    dismissedRules.Add(DismissedRule.Of(rule, why));
                    break;
            }
        }

        // Saved as the model saves them: "must not use" in lists of its own (see ModelDto.KindRules)
        return model with
        {
            Rules = [.. rules.Where(r => r.Kind == RuleKind.MustNotUse).Select(Model.ToDto)],
            KindRules = [.. rules.Where(r => r.Kind != RuleKind.MustNotUse).Select(Model.ToDto)],
            DismissedRules = [.. dismissedRules.Where(d => d.Rule.Kind == RuleKind.MustNotUse).Select(ToDto)],
            KindDismissedRules = [.. dismissedRules.Where(d => d.Rule.Kind != RuleKind.MustNotUse).Select(ToDto)],
            AllowedViolations =
            [
                .. allowedViolations.Where(a => a.RuleKind == RuleKind.MustNotUse).Select(Model.ToDto),
            ],
            KindAllowedViolations =
            [
                .. allowedViolations.Where(a => a.RuleKind != RuleKind.MustNotUse).Select(Model.ToDto),
            ],
            AcceptedCycles = acceptedCycles,
        };
    }

    static readonly HashSet<string> KnownProperties =
    [
        Rule,
        Allow,
        Cycle,
        Dismissed,
        "nodes",
        "source",
        "target",
        "members",
        "why",
        "fix",
    ];

    const int RuleOrder = 0;
    const int AllowOrder = 1;
    const int CycleOrder = 2;
    const int DismissedOrder = 3;

    // What a line is about; null for a kind of line, or a kind of rule, this version does not know.
    static LineSubject? SubjectOf(JsonObject json)
    {
        if (json.ContainsKey(Rule))
            return IsKnownRule(json, Rule) ? new(RuleOrder, RuleKey(json, Rule)) : null;
        if (json.ContainsKey(Allow))
            return IsKnownRule(json, Allow)
                ? new(
                    AllowOrder,
                    LineSubject.KeyOf([RuleKey(json, Allow), json.Text("source") ?? "", json.Text("target") ?? ""])
                )
                : null;
        if (json.ContainsKey(Cycle))
            return new(
                CycleOrder,
                LineSubject.KeyOf([
                    json.Text(Cycle) ?? throw new FormatException("A cycle needs its container"),
                    .. (json.Texts("members") ?? []).Distinct().Order(StringComparer.Ordinal),
                ])
            );
        if (json.ContainsKey(Dismissed))
            return IsKnownRule(json, Dismissed) ? new(DismissedOrder, RuleKey(json, Dismissed)) : null;
        return null;
    }

    static string RuleKey(JsonObject json, string property) =>
        LineSubject.KeyOf([json.Text(property) ?? "", .. json.Texts("nodes") ?? []]);

    static bool IsKnownRule(JsonObject json, string property) => ToRule(json, property, "") is not null;

    static ArchitectureRule? ToRule(JsonObject json, string property, string reason) =>
        json.Text(property) is { } kindName
        && ArchitectureRule.KindNames.TryGetValue(kindName, out var kind)
        && json.Texts("nodes") is { } nodes
            ? ArchitectureRule.Of(kind, nodes, reason)
            : null;

    static string KindName(RuleKind kind) => ArchitectureRule.KindName(kind);

    static IEnumerable<ArchitectureRule> Rules(ModelDto model) =>
        model
            .Rules.Select(r => new ArchitectureRule(r.From, r.To, r.Reason ?? ""))
            .Concat(model.KindRules.Select(Model.ToRule).OfType<ArchitectureRule>());

    static IEnumerable<DismissedRule> DismissedRules(ModelDto model) =>
        model
            .DismissedRules.Select(r => DismissedRule.Of(new ArchitectureRule(r.From, r.To), r.Reason ?? ""))
            .Concat(
                model
                    .KindDismissedRules.Select(r =>
                        Model.ToRule(r) is { } rule ? DismissedRule.Of(rule, r.Reason ?? "") : null
                    )
                    .OfType<DismissedRule>()
            );

    static IEnumerable<AllowedViolation> AllowedViolations(ModelDto model) =>
        model
            .AllowedViolations.Select(a => new AllowedViolation(
                a.From,
                a.To,
                a.Source,
                a.Target,
                a.Reason ?? "",
                a.IsToFix
            ))
            .Concat(model.KindAllowedViolations.Select(Model.ToAllowed).OfType<AllowedViolation>());

    // The nodes of the rule a dependency is allowed under, as the rule names them.
    static IReadOnlyList<string> RuleNodeNames(AllowedViolation allowed) =>
        allowed.RuleKind == RuleKind.Layers && allowed.LayersKey != "" ? allowed.LayersKey.Split('\n')
        : ArchitectureRule.IsOneNodeKind(allowed.RuleKind) ? [allowed.FromName]
        : [allowed.FromName, allowed.ToName];

    static RuleDto ToDto(DismissedRule dismissed) => Model.ToDto(dismissed.Rule) with { Reason = dismissed.Reason };
}
