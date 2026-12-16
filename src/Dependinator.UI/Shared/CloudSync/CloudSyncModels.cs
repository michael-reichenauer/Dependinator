using Dependinator.UI.Modeling.Dtos;

namespace Dependinator.UI.Shared.CloudSync;

// A model's snapshot read from the cloud, with the hash the cloud has for it: the hash that
// the device that parsed it made of what it is made of (CloudModelSerializer.GetStructureHash).
// It is kept as it came (CloudSyncMark.SnapshotHash): a hash made here from the pulled model
// can differ (another app version writes the model differently), and the snapshot would look
// new at every check.
sealed record PulledModel(ModelDto Model, string ContentHash);

// UI-facing aggregate state for sync status computation.
enum CloudSyncState
{
    NotAvailable,
    NotAuthenticated,

    // Something here waits to be sent
    HasLocalChanges,

    // Something in the cloud waits to be taken
    HasRemoteChanges,
    IsSynced,
}
