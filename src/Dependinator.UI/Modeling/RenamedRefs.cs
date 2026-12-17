using Dependinator.UI.Modeling.Models;

namespace Dependinator.UI.Modeling;

// What names a node by its name follows the node when a refresh finds it moved or renamed
// (RenameGuess): the rules and what goes with them, and what the user set on its lines.
static class RenamedRefs
{
    // The renames that the rules have not followed yet. Rules are decisions, and nothing of
    // the old name is kept for them, so they follow only after a parse without errors, when
    // code that is gone is really gone: a rename seen by a parse with errors (common in the
    // middle of a change) waits here for the next parse without.
    public class Renames
    {
        string path = "";
        readonly Dictionary<string, string> names = new(StringComparer.Ordinal);

        // After a refresh of the model at path removed the nodes it did not get: adds the
        // renames it found and, when the parse had no errors, lets the rules follow all that
        // wait. A rename whose old node is there again was no rename. Returns whether a rule
        // (or what goes with them) names another node now.
        public bool Apply(IModel model, string path, IReadOnlyDictionary<string, string> found)
        {
            if (this.path != path)
                names.Clear();
            this.path = path;
            foreach (var (oldName, newName) in found)
            {
                // Renamed again since: what waits for the name in between goes on to the new one
                foreach (var waiting in names.Where(n => n.Value == oldName).Select(n => n.Key).ToList())
                    names[waiting] = newName;
                names[oldName] = newName;
            }
            if (names.Count == 0 || model.ParseProblems.Count > 0)
                return false;

            var ready = names
                .Where(n =>
                    !model.Nodes.ContainsKey(NodeId.FromName(n.Key))
                    && model.Nodes.ContainsKey(NodeId.FromName(n.Value))
                )
                .ToDictionary(n => n.Key, n => n.Value);
            names.Clear();
            return CarryRules(model, ready);
        }
    }

    // Rules, dismissed rules, allowed dependencies and accepted cycles that name a node that
    // is gone name the node it is now. Returns whether any did.
    public static bool CarryRules(IModel model, IReadOnlyDictionary<string, string> names)
    {
        if (names.Count == 0)
            return false;
        string Name(string name) => names.GetValueOrDefault(name, name);
        bool IsNamed(IEnumerable<string> used) => used.Any(names.ContainsKey);
        ArchitectureRule Rule(ArchitectureRule rule) =>
            rule with
            {
                FromName = Name(rule.FromName),
                ToName = Name(rule.ToName),
                LayerNames = rule.LayerNames is { } layers ? [.. layers.Select(Name)] : null,
            };
        IEnumerable<string> NamesOf(ArchitectureRule rule) => [rule.FromName, rule.ToName, .. rule.NodeNames];

        bool isCarried = false;
        foreach (var rule in model.Rules.Where(r => IsNamed(NamesOf(r))).ToList())
        {
            model.RemoveRule(rule);
            model.AddRule(Rule(rule));
            isCarried = true;
        }
        foreach (var dismissed in model.DismissedRules.Where(d => IsNamed(NamesOf(d.Rule))).ToList())
        {
            model.RemoveDismissedRule(dismissed);
            model.AddDismissedRule(dismissed with { Rule = Rule(dismissed.Rule) });
            isCarried = true;
        }
        foreach (
            var allowed in model
                .AllowedViolations.Where(a =>
                    IsNamed([a.FromName, a.ToName, a.SourceName, a.TargetName, .. a.LayersKey.Split('\n')])
                )
                .ToList()
        )
        {
            model.RemoveAllowedViolation(allowed);
            model.AddAllowedViolation(
                allowed with
                {
                    FromName = Name(allowed.FromName),
                    ToName = Name(allowed.ToName),
                    SourceName = Name(allowed.SourceName),
                    TargetName = Name(allowed.TargetName),
                    LayersKey =
                        allowed.LayersKey == "" ? "" : string.Join('\n', allowed.LayersKey.Split('\n').Select(Name)),
                }
            );
            isCarried = true;
        }
        foreach (var cycle in model.AcceptedCycles.Where(c => IsNamed([c.ContainerName, .. c.MemberNames])).ToList())
        {
            model.RemoveAcceptedCycle(cycle);
            model.AddAcceptedCycle(
                new AcceptedCycle(
                    Name(cycle.ContainerName),
                    [.. cycle.MemberNames.Select(Name)],
                    cycle.Reason,
                    cycle.IsToFix
                )
            );
            isCarried = true;
        }
        return isCarried;
    }

    // The label and the bends the user gave a line of a node that is going are given to the
    // same line of the node it is now, where that line has none of its own. Bends are places
    // in the diagram: they follow only when each renamed end got its place back (placed).
    // Returns the ids of the lines that got something.
    public static IReadOnlyList<string> CarryLines(
        IModel model,
        IReadOnlyDictionary<Node, Node> matches,
        IReadOnlySet<Node> placed
    )
    {
        List<string> carried = [];
        var lines = model
            .Lines.Values.Where(l =>
                (l.HasLabel || l.IsSegmentsUserSet) && (matches.ContainsKey(l.Source) || matches.ContainsKey(l.Target))
            )
            .ToList();
        foreach (var line in lines)
        {
            var source = matches.GetValueOrDefault(line.Source, line.Source);
            var target = matches.GetValueOrDefault(line.Target, line.Target);
            var id =
                line.IsDirect ? LineId.FromDirect(source.Name, target.Name)
                : line.IsInheritance ? LineId.FromInheritance(source.Name, target.Name)
                : LineId.From(source.Name, target.Name);
            if (!model.Lines.TryGetValue(id, out var newLine))
            {
                // Not drawn yet: the label waits for it, as for a line that comes back
                if (line.HasLabel && !model.PendingLineLabels.ContainsKey(id))
                {
                    model.SetPendingLineLabel(id, PendingLineLabel.From(line, source.Name, target.Name));
                    line.SetLabel(null);
                    carried.Add(id.Value);
                }
                continue;
            }

            bool isCarried = false;
            if (line.HasLabel && !newLine.HasLabel)
            {
                PendingLineLabel.From(line, source.Name, target.Name).ApplyTo(newLine);
                // The label has moved: the old line, which goes with its node, does not keep
                // one to come back with after the user changed it on the new line
                line.SetLabel(null);
                isCarried = true;
            }
            bool isPlaced =
                (source == line.Source || placed.Contains(source))
                && (target == line.Target || placed.Contains(target));
            if (line.IsSegmentsUserSet && !newLine.IsSegmentsUserSet && isPlaced)
            {
                newLine.SetSegmentPoints(line.SegmentPoints);
                newLine.IsSegmentsUserSet = true;
                isCarried = true;
            }
            if (isCarried)
                carried.Add(newLine.Id.Value);
        }
        return carried;
    }
}
