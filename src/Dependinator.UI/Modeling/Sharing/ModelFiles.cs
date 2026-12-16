using Dependinator.UI.Modeling.Dtos;

namespace Dependinator.UI.Modeling.Sharing;

// The user's part of a model as the texts of its two files (RulesFile, LayoutFile): what people
// decided, apart from what the parser and the layout make of the code. Not in them, since it is
// each device's own: the view (zoom, offset), unfolded member cards and the cloud sync's edit mark.
//
// Not used by the app yet (phase 1 of sharing a diagram through the repo): the model is still
// saved and synced as one document.
record ModelFiles(string Rules, string Layout)
{
    // The texts of a model. previous: the texts they replace (see LayoutFile.Write for what is
    // kept of them and what keepMissing means).
    public static ModelFiles Of(ModelDto model, ModelFiles? previous = null, bool keepMissing = true) =>
        new(RulesFile.Write(model, previous?.Rules), LayoutFile.Write(model, previous?.Layout, keepMissing));

    // The model with the user's part of these texts in place of its own.
    public ModelDto ApplyTo(ModelDto model) => LayoutFile.Apply(RulesFile.Apply(model, Rules), Layout);
}
