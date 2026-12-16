using Dependinator.UI.Modeling.Dtos;

namespace Dependinator.UI.Modeling.Sharing;

// The user's part of a model as the texts of its two files (RulesFile, LayoutFile): what people
// decided, apart from what the parser and the layout make of the code. Not in them, since it is
// each device's own: the view (zoom, offset), unfolded member cards and the cloud sync's edit mark.
//
// A shared model has them as two files in the repo (ModelSharing); the model is still saved
// and synced as one document as well.
record ModelFiles(string Rules, string Layout)
{
    // The texts of a model. previous: the texts they replace (see LayoutFile.Write for what is
    // kept of them and what keepMissing means).
    public static ModelFiles Of(ModelDto model, ModelFiles? previous = null, bool keepMissing = true) =>
        new(RulesFile.Write(model, previous?.Rules), LayoutFile.Write(model, previous?.Layout, keepMissing));

    // One of three: what both sides started from, these texts and the other side's. A thing is
    // as these texts have it where they changed it, and as the other side has it elsewhere.
    public ModelFiles MergedWith(ModelFiles? origin, ModelFiles theirs) =>
        new(
            RulesFile.Merge(origin?.Rules, Rules, theirs.Rules),
            LayoutFile.Merge(origin?.Layout, Layout, theirs.Layout)
        );

    // Whether the texts say anything: a model nobody arranged or gave a rule has only the
    // header line of each file.
    public bool HasContent => HasLines(Rules) || HasLines(Layout);

    static bool HasLines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length > 1;

    // The model with the user's part of these texts in place of its own.
    public ModelDto ApplyTo(ModelDto model) => LayoutFile.Apply(RulesFile.Apply(model, Rules), Layout);
}
