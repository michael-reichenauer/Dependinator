using Dependinator.UI.Diagrams;
using Dependinator.UI.Modeling;
using Dependinator.UI.Modeling.Dtos;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Modeling.Sharing;
using Dependinator.UI.Shared;
using Dependinator.UI.Shared.CloudSync;
using Shared;

namespace Dependinator.UI.Tests.Shared;

// The sync of a model with its cloud copy, tried with devices that share one cloud (FakeCloud):
// a device that parses the model (VS Code) and devices that only show it (the browser app).
public class AppCloudSyncServiceTests
{
    const string ModelPath = FakeCloud.DefaultModelPath;
    const string Core = "App.Core";
    const string Api = "App.Api";
    const string Web = "App.Web";

    [Fact]
    public async Task Sync_ShouldSendTheSnapshotAndTheUsersPart_WhenTheCloudHasNoModel()
    {
        FakeCloud cloud = new();
        Device device = new(cloud, isParsedHere: true);
        device.SetAlias(Core, "The core");

        await device.Sut.RefreshSyncStateAsync();
        Assert.Equal(CloudSyncState.HasLocalChanges, device.Sut.GetCloudSyncState());
        Assert.False(device.Sut.IsCurrentModelSynced);
        AssertOk(await device.Sut.SyncNowAsync());

        Assert.Equal(1, cloud.SnapshotPushes);
        Assert.Equal(1, cloud.UserPartPushes);
        Assert.Contains("The core", cloud.UserPart!.Layout);
        Assert.Equal(CloudSyncState.IsSynced, device.Sut.GetCloudSyncState());
        Assert.True(device.Sut.IsCurrentModelSynced);
        Assert.Equal(0, device.ModelChanges);
    }

    [Fact]
    public async Task Sync_ShouldSendOnlyTheUsersPart_WhenTheUserEdited()
    {
        FakeCloud cloud = new();
        Device device = new(cloud, isParsedHere: true);
        AssertOk(await device.Sut.SyncNowAsync());
        cloud.UserPartPulls = 0;

        device.SetAlias(Core, "The core");
        await device.Sut.RefreshSyncStateAsync();
        Assert.Equal(CloudSyncState.HasLocalChanges, device.Sut.GetCloudSyncState());
        AssertOk(await device.Sut.SyncNowAsync());

        Assert.Equal(1, cloud.SnapshotPushes);
        Assert.Equal(2, cloud.UserPartPushes);
        Assert.Equal(0, cloud.UserPartPulls); // The cloud's part is the one this device stored
        Assert.Equal(0, device.ModelChanges); // The model is not loaded anew for its own edit
        Assert.Equal(CloudSyncState.IsSynced, device.Sut.GetCloudSyncState());
    }

    [Fact]
    public async Task Sync_ShouldDoNothing_WhenNothingChanged()
    {
        FakeCloud cloud = new();
        Device device = new(cloud, isParsedHere: true);
        AssertOk(await device.Sut.SyncNowAsync());
        cloud.UserPartPulls = 0;
        long stamp = device.Stamp;

        AssertOk(await device.Sut.SyncNowAsync());

        Assert.Equal(
            (1, 1, 0, 0),
            (cloud.SnapshotPushes, cloud.UserPartPushes, cloud.SnapshotPulls, cloud.UserPartPulls)
        );
        Assert.Equal(stamp, device.Stamp);
    }

    // The browser app takes the model from the cloud, and what is edited there reaches VS Code
    [Fact]
    public async Task Sync_ShouldGiveBothDevicesBothEdits_WhenEachEditedAnotherThing()
    {
        FakeCloud cloud = new();
        Device vsCode = new(cloud, isParsedHere: true);
        AssertOk(await vsCode.Sut.SyncNowAsync());
        Device browser = await Device.OpenedFromCloudAsync(cloud);

        vsCode.SetAlias(Core, "The core");
        browser.SetAlias(Api, "The API");
        AssertOk(await vsCode.Sut.SyncNowAsync());
        await browser.Sut.RefreshSyncStateAsync();
        Assert.True(browser.Sut.HasLocalChangesSinceLastSync);
        Assert.True(browser.Sut.HasRemoteChangesSinceLastSync);
        AssertOk(await browser.Sut.SyncNowAsync());
        AssertOk(await vsCode.Sut.SyncNowAsync());

        Assert.Equal(("The core", "The API"), (browser.AliasOf(Core), browser.AliasOf(Api)));
        Assert.Equal(("The core", "The API"), (vsCode.AliasOf(Core), vsCode.AliasOf(Api)));
        Assert.Equal(1, cloud.SnapshotPushes);
        Assert.Equal(0, cloud.SnapshotPulls); // But for the one that opened the model
        Assert.Equal(["Updated this model with changes from another device."], browser.Infos);
        Assert.Equal(CloudSyncState.IsSynced, vsCode.Sut.GetCloudSyncState());
        Assert.Equal(CloudSyncState.IsSynced, browser.Sut.GetCloudSyncState());
    }

    [Fact]
    public async Task Sync_ShouldKeepTheEditSyncedLast_WhenBothEditedTheSameThing()
    {
        FakeCloud cloud = new();
        Device vsCode = new(cloud, isParsedHere: true);
        AssertOk(await vsCode.Sut.SyncNowAsync());
        Device browser = await Device.OpenedFromCloudAsync(cloud);

        vsCode.SetAlias(Core, "From VS Code");
        browser.SetAlias(Core, "From the browser");
        AssertOk(await vsCode.Sut.SyncNowAsync());
        AssertOk(await browser.Sut.SyncNowAsync());
        AssertOk(await vsCode.Sut.SyncNowAsync());

        Assert.Equal("From the browser", browser.AliasOf(Core));
        Assert.Equal("From the browser", vsCode.AliasOf(Core));
    }

    [Fact]
    public async Task Sync_ShouldRemoveOnTheOtherDevice_WhatWasRemovedOnOne()
    {
        FakeCloud cloud = new();
        Device vsCode = new(cloud, isParsedHere: true);
        vsCode.SetAlias(Core, "The core");
        vsCode.SetAlias(Api, "The API");
        AssertOk(await vsCode.Sut.SyncNowAsync());
        Device browser = await Device.OpenedFromCloudAsync(cloud);
        Assert.Equal("The core", browser.AliasOf(Core));

        browser.SetAlias(Core, null);
        AssertOk(await browser.Sut.SyncNowAsync());
        AssertOk(await vsCode.Sut.SyncNowAsync());

        Assert.Equal((null, "The API"), (vsCode.AliasOf(Core), vsCode.AliasOf(Api)));
    }

    // A parse changes what the model is made of: the device that parsed sends the snapshot, a
    // device that shows the model takes it and keeps what the user set
    [Fact]
    public async Task Sync_ShouldSendTheSnapshotOfANewParse_WhichADeviceThatShowsTheModelTakes()
    {
        FakeCloud cloud = new();
        Device vsCode = new(cloud, isParsedHere: true);
        AssertOk(await vsCode.Sut.SyncNowAsync());
        Device browser = await Device.OpenedFromCloudAsync(cloud);
        browser.SetAlias(Core, "The core");

        vsCode.Parse([Core, Api, Web]);
        await vsCode.Sut.RefreshSyncStateAsync();
        Assert.Equal(CloudSyncState.HasLocalChanges, vsCode.Sut.GetCloudSyncState());
        AssertOk(await vsCode.Sut.SyncNowAsync());
        await browser.Sut.RefreshSyncStateAsync();
        Assert.True(browser.Sut.HasRemoteChangesSinceLastSync);
        AssertOk(await browser.Sut.SyncNowAsync());

        Assert.Equal(2, cloud.SnapshotPushes);
        Assert.True(browser.HasNode(Web));
        Assert.Equal("The core", browser.AliasOf(Core));
        Assert.Equal(CloudSyncState.IsSynced, browser.Sut.GetCloudSyncState());

        // ... and the device that shows it never sends it back
        AssertOk(await browser.Sut.SyncNowAsync());
        AssertOk(await vsCode.Sut.SyncNowAsync());
        Assert.Equal(2, cloud.SnapshotPushes);
        Assert.Equal("The core", vsCode.AliasOf(Core));
    }

    // Two devices that parse other code (two branches) each send their parse once, and do not
    // take the other's: sent over each other again and again, the cloud copy never came to rest
    [Fact]
    public async Task Sync_ShouldSendAParseOnce_WhenAnotherDeviceParsesOtherCode()
    {
        FakeCloud cloud = new();
        Device first = new(cloud, isParsedHere: true);
        Device second = new(cloud, isParsedHere: true);
        second.Parse([Core, Api, Web]);

        for (int i = 0; i < 3; i++)
        {
            AssertOk(await first.Sut.SyncNowAsync());
            AssertOk(await second.Sut.SyncNowAsync());
        }

        Assert.Equal(2, cloud.SnapshotPushes);
        Assert.Equal(0, cloud.SnapshotPulls);
        Assert.False(first.HasNode(Web));
        Assert.True(second.HasNode(Web));
        Assert.Equal(CloudSyncState.IsSynced, first.Sut.GetCloudSyncState());
        Assert.Equal(CloudSyncState.IsSynced, second.Sut.GetCloudSyncState());
    }

    // What the user set for code that this device does not have (another branch) stays in the
    // cloud for the devices that have it
    [Fact]
    public async Task Sync_ShouldKeepWhatIsSetForCodeThisDeviceDoesNotHave()
    {
        FakeCloud cloud = new();
        Device second = new(cloud, isParsedHere: true);
        second.Parse([Core, Api, Web]);
        second.SetAlias(Web, "The web");
        AssertOk(await second.Sut.SyncNowAsync());
        Device first = new(cloud, isParsedHere: true);

        first.SetAlias(Core, "The core");
        AssertOk(await first.Sut.SyncNowAsync());
        first.SetAlias(Api, "The API");
        AssertOk(await first.Sut.SyncNowAsync());
        AssertOk(await second.Sut.SyncNowAsync());

        Assert.Contains("The web", cloud.UserPart!.Layout);
        Assert.Equal(
            ("The core", "The API", "The web"),
            (second.AliasOf(Core), second.AliasOf(Api), second.AliasOf(Web))
        );
    }

    // A new device (a codespace), a model deleted here and parsed anew, a saved model that
    // could not be read: the model has no mark of a sync, and its emptiness is not an edit
    // that removes what the cloud has.
    [Fact]
    public async Task Sync_ShouldTakeTheCloudsPart_WhenTheModelWasParsedAnew()
    {
        FakeCloud cloud = new();
        Device vsCode = new(cloud, isParsedHere: true);
        vsCode.SetAlias(Core, "The core");
        AssertOk(await vsCode.Sut.SyncNowAsync());

        Device codespace = new(cloud, isParsedHere: true);
        codespace.SetAlias(Api, "Set before the first sync");
        await codespace.Sut.RefreshSyncStateAsync();
        Assert.False(codespace.Sut.IsCurrentModelSynced);
        AssertOk(await codespace.Sut.SyncNowAsync());
        AssertOk(await vsCode.Sut.SyncNowAsync());

        Assert.Equal(("The core", "Set before the first sync"), (codespace.AliasOf(Core), codespace.AliasOf(Api)));
        Assert.Equal(("The core", "Set before the first sync"), (vsCode.AliasOf(Core), vsCode.AliasOf(Api)));
        Assert.Equal(1, cloud.SnapshotPushes); // The same code: the same snapshot
        Assert.True(codespace.Sut.IsCurrentModelSynced);
    }

    // The first sync after the update: the cloud's copy was made by a version that kept the
    // user's part in the model alone. What that copy says is the cloud's side, on a device
    // that takes its snapshot and on one that sends its own over it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sync_ShouldTakeTheUsersPartOfACloudCopyMadeWithoutOne(bool isParsedHere)
    {
        FakeCloud cloud = new();
        Device other = new(new FakeCloud(), isParsedHere: true);
        other.SetAlias(Core, "Newer, in the cloud");
        cloud.StoreSnapshotOnly(other.Model);

        Device device = new(cloud, isParsedHere);
        device.SetAlias(Core, "Older, saved here");
        device.SetAlias(Api, "Only here");
        AssertOk(await device.Sut.SyncNowAsync());

        Assert.Equal(("Newer, in the cloud", "Only here"), (device.AliasOf(Core), device.AliasOf(Api)));
        Assert.Contains("Newer, in the cloud", cloud.UserPart!.Layout);
        Assert.Contains("Only here", cloud.UserPart.Layout);
        Assert.Equal(0, cloud.SnapshotPushes); // The same code
    }

    // A preview of the app with the released service: its snapshots and marks are not what
    // the released apps expect, so it sends nothing until the service has the user's part
    [Fact]
    public async Task Sync_ShouldSendNothing_WhenTheServiceIsFromBeforeTheUsersPart()
    {
        FakeCloud cloud = new() { IsOldService = true };
        Device device = new(cloud, isParsedHere: true);
        device.SetAlias(Core, "The core");

        Error error = AssertError(await device.Sut.SyncNowAsync());

        Assert.Contains("older than this app", error.Message);
        Assert.Equal((0, 0), (cloud.SnapshotPushes, cloud.UserPartPushes));
        Assert.Null(device.Model.CloudSync);
    }

    // What is in the model in the middle of a parse is not the model: sent as a snapshot it
    // lacked the nodes to come, and what the cloud says of those looked removed here
    [Fact]
    public async Task Sync_ShouldWait_WhileTheModelIsBeingParsed()
    {
        FakeCloud cloud = new();
        Device device = new(cloud, isParsedHere: true) { IsBeingParsed = true };

        AssertOk(await device.Sut.SyncNowAsync());
        Assert.Equal((0, 0), (cloud.SnapshotPushes, cloud.UserPartPulls));

        device.IsBeingParsed = false;
        AssertOk(await device.Sut.SyncNowAsync());
        Assert.Equal(1, cloud.SnapshotPushes);
    }

    // The cloud's model is deleted on another device while this one sends its part: a part
    // that is gone says nothing, which is not that everything was removed
    [Fact]
    public async Task Sync_ShouldKeepTheUsersPart_WhenTheCloudModelIsDeletedMeanwhile()
    {
        FakeCloud cloud = new();
        Device device = new(cloud, isParsedHere: true);
        device.SetAlias(Core, "The core");
        AssertOk(await device.Sut.SyncNowAsync());

        device.SetAlias(Api, "The API");
        cloud.OnUserPartPush = () =>
        {
            cloud.Delete();
            cloud.OnUserPartPush = null;
            return Task.CompletedTask;
        };
        AssertOk(await device.Sut.SyncNowAsync());
        Assert.NotEqual(CloudSyncState.IsSynced, device.Sut.GetCloudSyncState());
        AssertOk(await device.Sut.SyncNowAsync());

        Assert.Equal(("The core", "The API"), (device.AliasOf(Core), device.AliasOf(Api)));
        Assert.NotNull(cloud.Snapshot);
        Assert.Contains("The core", cloud.UserPart!.Layout);
        Assert.Contains("The API", cloud.UserPart.Layout);
        Assert.Equal(CloudSyncState.IsSynced, device.Sut.GetCloudSyncState());
    }

    // A sync that stored the user's part and could not send the snapshot of a new parse: the
    // edits made until the next one are edits, not differences from a cloud copy to give way to
    [Fact]
    public async Task Sync_ShouldKeepLaterEdits_WhenTheSnapshotCouldNotBeSent()
    {
        FakeCloud cloud = new();
        Device device = new(cloud, isParsedHere: true);
        AssertOk(await device.Sut.SyncNowAsync());

        device.Parse([Core, Api, Web]);
        device.SetAlias(Core, "The core");
        cloud.PushError = new Error("Push failed.");
        AssertError(await device.Sut.SyncNowAsync());
        Assert.Contains("The core", cloud.UserPart!.Layout);

        device.SetAlias(Core, "Renamed since");
        cloud.PushError = null;
        AssertOk(await device.Sut.SyncNowAsync());

        Assert.Equal("Renamed since", device.AliasOf(Core));
        Assert.Contains("Renamed since", cloud.UserPart!.Layout);
        Assert.Contains(cloud.Snapshot!.Model.Nodes, n => n.Name == Web);
        Assert.Equal(0, device.ModelChanges);
    }

    // The first sync sent the snapshot and failed before the user's part was stored: the
    // next one reads the part from that snapshot, this device's own, which must not win over
    // what was edited since
    [Fact]
    public async Task Sync_ShouldKeepLaterEdits_WhenTheFirstSyncStoredOnlyTheSnapshot()
    {
        FakeCloud cloud = new() { UserPartPushError = new Error("Not stored.") };
        Device device = new(cloud, isParsedHere: true);
        device.SetAlias(Core, "The core");
        device.SetAlias(Api, "The API");
        AssertError(await device.Sut.SyncNowAsync());
        Assert.NotNull(cloud.Snapshot);

        device.SetAlias(Core, "Renamed since");
        device.SetAlias(Api, null);
        cloud.UserPartPushError = null;
        AssertOk(await device.Sut.SyncNowAsync());

        Assert.Equal(("Renamed since", null), (device.AliasOf(Core), device.AliasOf(Api)));
        Assert.Contains("Renamed since", cloud.UserPart!.Layout);
        Assert.DoesNotContain("The API", cloud.UserPart.Layout);
    }

    // Two devices sync a model the cloud does not have at the same moment: the later one
    // meets the other's part when it sends its own, and what only it has is added
    [Fact]
    public async Task Sync_ShouldKeepBothDevicesParts_WhenBothSyncForTheFirstTimeAtOnce()
    {
        FakeCloud cloud = new();
        Device first = new(cloud, isParsedHere: true);
        Device second = new(cloud, isParsedHere: true);
        first.SetAlias(Core, "The core");
        second.SetAlias(Api, "The API");
        cloud.OnUserPartPull = () =>
        {
            cloud.OnUserPartPull = null;
            AssertOk(second.Sut.SyncNowAsync().GetAwaiter().GetResult());
        };

        AssertOk(await first.Sut.SyncNowAsync());
        AssertOk(await second.Sut.SyncNowAsync());

        Assert.Equal(("The core", "The API"), (first.AliasOf(Core), first.AliasOf(Api)));
        Assert.Equal(("The core", "The API"), (second.AliasOf(Core), second.AliasOf(Api)));
    }

    // Nothing of a model is left in the cloud when its first snapshot cannot be sent: a part
    // without a snapshot is in no list, and nobody could delete it
    [Fact]
    public async Task Sync_ShouldStoreNoUsersPart_WhenTheFirstSnapshotCouldNotBeSent()
    {
        FakeCloud cloud = new() { PushError = new Error("Push failed.") };
        Device device = new(cloud, isParsedHere: true);
        device.SetAlias(Core, "The core");

        AssertError(await device.Sut.SyncNowAsync());

        Assert.Null(cloud.UserPart);
        Assert.Null(device.Model.CloudSync);
    }

    // Signed in with another account, the model's mark is of another cloud copy: merged from
    // it, all that copy had and this account's copy has not would be removed here
    [Fact]
    public async Task Sync_ShouldNotGoByAMarkOfAnotherAccount()
    {
        FakeCloud firstCloud = new();
        Device device = new(firstCloud, isParsedHere: true);
        device.SetAlias(Core, "The core");
        AssertOk(await device.Sut.SyncNowAsync());

        FakeCloud secondCloud = new() { User = new CloudUserInfo("user-2", "second@example.com") };
        Device other = new(secondCloud, isParsedHere: true);
        other.SetAlias(Api, "The API");
        AssertOk(await other.Sut.SyncNowAsync());
        Device signedInAnew = new(secondCloud, isParsedHere: true, device.Model);
        AssertOk(await signedInAnew.Sut.SyncNowAsync());

        Assert.Equal(("The core", "The API"), (signedInAnew.AliasOf(Core), signedInAnew.AliasOf(Api)));
    }

    // The cloud is asked while the user goes on. An edit made meanwhile is not replaced by
    // what was merged without it: the model is left, and the next sync merges the edit too.
    [Fact]
    public async Task Sync_ShouldLeaveAModelThatWasEditedMeanwhile_AndMergeTheEditNextTime()
    {
        FakeCloud cloud = new();
        Device vsCode = new(cloud, isParsedHere: true);
        AssertOk(await vsCode.Sut.SyncNowAsync());
        Device browser = await Device.OpenedFromCloudAsync(cloud);
        vsCode.SetAlias(Core, "The core");
        AssertOk(await vsCode.Sut.SyncNowAsync());

        cloud.OnUserPartPull = () => browser.SetAlias(Api, "Edited meanwhile");
        AssertOk(await browser.Sut.SyncNowAsync());

        Assert.Equal((null, "Edited meanwhile"), (browser.AliasOf(Core), browser.AliasOf(Api)));
        await browser.Sut.RefreshSyncStateAsync();
        Assert.NotEqual(CloudSyncState.IsSynced, browser.Sut.GetCloudSyncState());

        cloud.OnUserPartPull = null;
        AssertOk(await browser.Sut.SyncNowAsync());
        AssertOk(await vsCode.Sut.SyncNowAsync());

        Assert.Equal(("The core", "Edited meanwhile"), (browser.AliasOf(Core), browser.AliasOf(Api)));
        Assert.Equal(("The core", "Edited meanwhile"), (vsCode.AliasOf(Core), vsCode.AliasOf(Api)));
    }

    // Two devices send at the same moment: the cloud stores the first, and the second merges
    // with it and sends again
    [Fact]
    public async Task Sync_ShouldMergeAgain_WhenAnotherDeviceStoredItsPartFirst()
    {
        FakeCloud cloud = new();
        Device vsCode = new(cloud, isParsedHere: true);
        AssertOk(await vsCode.Sut.SyncNowAsync());
        Device browser = await Device.OpenedFromCloudAsync(cloud);
        vsCode.SetAlias(Core, "The core");
        browser.SetAlias(Api, "The API");

        bool isFirst = true;
        cloud.OnUserPartPush = () =>
        {
            if (!isFirst)
                return Task.CompletedTask;
            isFirst = false;
            return vsCode.Sut.SyncNowAsync();
        };
        AssertOk(await browser.Sut.SyncNowAsync());

        Assert.Equal(("The core", "The API"), (browser.AliasOf(Core), browser.AliasOf(Api)));
        Assert.Contains("The core", cloud.UserPart!.Layout);
        Assert.Contains("The API", cloud.UserPart.Layout);
    }

    // A cloud copy that is gone (deleted from another device) is made again from this
    // device's model
    [Fact]
    public async Task Sync_ShouldSendTheModelAgain_WhenItsCloudCopyIsGone()
    {
        FakeCloud cloud = new();
        Device device = new(cloud, isParsedHere: false);
        device.SetAlias(Core, "The core");
        AssertOk(await device.Sut.SyncNowAsync());

        AssertOk(await cloud.DeleteAsync(ModelPath));
        await device.Sut.RefreshSyncStateAsync();
        Assert.Equal(CloudSyncState.HasLocalChanges, device.Sut.GetCloudSyncState());
        AssertOk(await device.Sut.SyncNowAsync());

        Assert.Equal(2, cloud.SnapshotPushes);
        Assert.Contains("The core", cloud.UserPart!.Layout);
        Assert.Equal("The core", device.AliasOf(Core));
    }

    // A cloud model from before the two parts has its rules and layout in the snapshot only
    [Fact]
    public async Task LoadCloudModelAsync_ShouldSendTheUsersPart_OfAModelStoredWithoutOne()
    {
        FakeCloud cloud = new();
        cloud.StoreSnapshotOnly(
            Device.ModelOf([Core, Api]) with
            {
                Nodes =
                [
                    .. Device.ModelOf([Core, Api]).Nodes.Select(n => n.Name == Core ? n with { Alias = "Old" } : n),
                ],
            }
        );

        Device browser = await Device.OpenedFromCloudAsync(cloud);
        Assert.Equal("Old", browser.AliasOf(Core));
        AssertOk(await browser.Sut.SyncNowAsync());

        Assert.Contains("Old", cloud.UserPart!.Layout);
        Assert.Equal(0, cloud.SnapshotPushes);
        Assert.Equal(CloudSyncState.IsSynced, browser.Sut.GetCloudSyncState());
    }

    [Fact]
    public async Task AutoSync_ShouldSync_WhenTheUiChanged()
    {
        FakeCloud cloud = new();
        Device device = new(cloud, isParsedHere: true, timings: CreateFastTimings());
        device.SetAlias(Core, "The core");

        device.ApplicationEvents.TriggerUIStateChanged();

        await WaitUntilAsync(() => cloud.UserPartPushes > 0);
        await WaitUntilAsync(() => device.Sut.GetCloudSyncState() == CloudSyncState.IsSynced);
    }

    [Fact]
    public async Task AutoSync_ShouldThrottleAttempts_ByConfiguredMinimumInterval()
    {
        AppCloudSyncTimings timings = new(
            ActiveRefreshInterval: TimeSpan.FromMilliseconds(5),
            AutoSyncMinInterval: TimeSpan.FromMinutes(5),
            IdleRefreshInterval: TimeSpan.FromHours(1),
            MaxIdleRefreshDuration: TimeSpan.Zero
        );
        // The clock is controlled by the test so the throttle window cannot expire behind its
        // back on a slow machine; refreshes still run on real (short) timers.
        DateTimeOffset currentUtc = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        FakeCloud cloud = new();
        Device device = new(cloud, isParsedHere: true, timings: timings, utcNow: () => currentUtc);

        device.ApplicationEvents.TriggerUIStateChanged();
        await WaitUntilAsync(() => cloud.UserPartPushes > 0);
        int firstPushCount = cloud.UserPartPushes;

        device.SetAlias(Core, "The core");
        device.ApplicationEvents.TriggerUIStateChanged();
        await Task.Delay(100);
        Assert.Equal(firstPushCount, cloud.UserPartPushes);

        currentUtc += timings.AutoSyncMinInterval;
        device.ApplicationEvents.TriggerUIStateChanged();
        await WaitUntilAsync(() => cloud.UserPartPushes > firstPushCount);
    }

    [Fact]
    public async Task AutoSync_ShouldRunIdleChecks_ForConfiguredWindowThenStop()
    {
        AppCloudSyncTimings timings = new(
            ActiveRefreshInterval: TimeSpan.FromMilliseconds(5),
            AutoSyncMinInterval: TimeSpan.FromHours(1),
            IdleRefreshInterval: TimeSpan.FromMilliseconds(20),
            MaxIdleRefreshDuration: TimeSpan.FromMilliseconds(60)
        );
        // The idle loop stops as soon as the clock passes its deadline, so with a real clock the
        // delays' overshoot on a loaded machine decides how many idle checks fit into the window
        // (a CI flake saw two instead of three). The test controls the clock instead: the window
        // cannot expire until the test moves the clock, while the checks themselves still run on
        // real (short) timers.
        DateTimeOffset currentUtc = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        FakeCloud cloud = new();
        Device device = new(cloud, isParsedHere: true, timings: timings, utcNow: () => currentUtc);
        int listCallsAfterInitialize = cloud.ListCalls;

        device.ApplicationEvents.TriggerUIStateChanged();
        await WaitUntilAsync(() => cloud.ListCalls >= listCallsAfterInitialize + 3, timeoutMilliseconds: 2000);

        // Past the deadline the loop stops at its next iteration without queuing another check;
        // one check whose delay was already running may still land. On a loaded CI machine it
        // landed more than 100 ms later, after a fixed wait had taken its snapshot (4 calls
        // instead of 3, Nov 2026). So wait for the checks to go quiet instead: a loop that never
        // stopped would keep checking every 20 ms and never be quiet for ten intervals.
        currentUtc += timings.MaxIdleRefreshDuration + TimeSpan.FromMilliseconds(1);
        await WaitUntilQuietAsync(() => cloud.ListCalls, quietMilliseconds: 200);
    }

    [Fact]
    public async Task BackgroundSyncError_ShouldOnlyNotifyFirstFailurePerMessage()
    {
        AppCloudSyncTimings timings = new(
            ActiveRefreshInterval: TimeSpan.FromMilliseconds(5),
            AutoSyncMinInterval: TimeSpan.FromMilliseconds(10),
            IdleRefreshInterval: TimeSpan.FromHours(1),
            MaxIdleRefreshDuration: TimeSpan.Zero
        );
        FakeCloud cloud = new() { PushError = new Error("Push failed.") };
        Device device = new(cloud, isParsedHere: true, timings: timings);
        List<string> errorMessages = [];
        device.Sut.BackgroundSyncError += message => errorMessages.Add(message);

        device.ApplicationEvents.TriggerUIStateChanged();
        await WaitUntilAsync(() => cloud.SnapshotPushes > 0);

        await Task.Delay(25);
        device.ApplicationEvents.TriggerUIStateChanged();
        await WaitUntilAsync(() => cloud.SnapshotPushes > 1);

        Assert.Single(errorMessages);
        Assert.Equal("Push failed.", errorMessages[0]);
    }

    // The sync of a model was on its way when the user opened another one: nothing of it is
    // loaded into that model, and there is nothing to tell the user
    [Fact]
    public async Task Sync_ShouldNotReportAnError_WhenAnotherModelWasOpenedMeanwhile()
    {
        FakeCloud cloud = new();
        Device vsCode = new(cloud, isParsedHere: true);
        AssertOk(await vsCode.Sut.SyncNowAsync());
        Device browser = await Device.OpenedFromCloudAsync(cloud);
        vsCode.SetAlias(Core, "The core");
        AssertOk(await vsCode.Sut.SyncNowAsync());

        cloud.OnUserPartPull = () => browser.OpenedPath = "/models/other.sln";
        AssertOk(await browser.Sut.SyncNowAsync());

        Assert.Equal(0, browser.ModelChanges);
    }

    [Fact]
    public async Task HasLoadedCloudModels_ShouldTurnTrue_OnceTheModelListHasBeenRead()
    {
        FakeCloud cloud = new();
        AssertOk(await new Device(cloud, isParsedHere: true).Sut.SyncNowAsync());
        Device device = new(cloud, isParsedHere: true);

        // Before the first refresh nothing is known: a share link to a cloud model has to wait.
        Assert.False(device.Sut.HasLoadedCloudModels);
        Assert.Empty(device.Sut.CloudModels);

        await device.Sut.RefreshSyncStateAsync();

        Assert.True(device.Sut.HasLoadedCloudModels);
        Assert.Single(device.Sut.CloudModels);
    }

    [Fact]
    public async Task LogoutAsync_ShouldClearSyncSnapshot()
    {
        FakeCloud cloud = new();
        Device device = new(cloud, isParsedHere: true);
        AssertOk(await device.Sut.SyncNowAsync());
        device.SetAlias(Core, "The core");
        await device.Sut.RefreshSyncStateAsync();

        AssertOk(await device.Sut.LogoutAsync());

        Assert.False(device.Sut.IsCurrentModelSynced);
        Assert.False(device.Sut.HasLocalChangesSinceLastSync);
        Assert.False(device.Sut.HasRemoteChangesSinceLastSync);
        Assert.Empty(device.Sut.CloudModels);
        Assert.Equal(CloudSyncState.NotAuthenticated, device.Sut.GetCloudSyncState());
    }

    [Fact]
    public async Task IsConnecting_ShouldBeTrueUntilInitialAuthResolves()
    {
        Device device = new(new FakeCloud(), isParsedHere: true);

        Assert.True(device.Sut.IsConnecting);

        await device.Sut.RefreshSyncStateAsync();

        Assert.False(device.Sut.IsConnecting);
    }

    [Fact]
    public async Task IsConnecting_ShouldBecomeFalse_EvenWhenAuthStateCallFails()
    {
        Device device = new(new FakeCloud { AuthError = new Error("auth failed") }, isParsedHere: true);

        Assert.True(device.Sut.IsConnecting);

        await device.Sut.RefreshSyncStateAsync();

        Assert.False(device.Sut.IsConnecting);
    }

    [Fact]
    public async Task DeleteCurrentCloudModel_ShouldClearTheMarkAndTheCloudModelList()
    {
        FakeCloud cloud = new();
        Device device = new(cloud, isParsedHere: true);
        AssertOk(await device.Sut.SyncNowAsync());
        Assert.NotNull(device.Model.CloudSync);

        AssertOk(await device.Sut.DeleteCurrentCloudModelAsync());

        Assert.Null(cloud.Snapshot);
        Assert.Null(cloud.UserPart);
        Assert.Null(device.Model.CloudSync);
        Assert.Empty(device.Sut.CloudModels);
        Assert.False(device.Sut.HasRemoteChangesSinceLastSync);
    }

    [Fact]
    public async Task DeleteCurrentCloudModel_ShouldReturnError_WhenTransportFails()
    {
        FakeCloud cloud = new();
        Device device = new(cloud, isParsedHere: true);
        AssertOk(await device.Sut.SyncNowAsync());
        cloud.DeleteError = new Error("delete failed");

        var error = AssertError(await device.Sut.DeleteCurrentCloudModelAsync());

        Assert.Contains("delete failed", error.Message);
        Assert.NotNull(device.Model.CloudSync);
        Assert.Single(device.Sut.CloudModels);
    }

    [Fact]
    public async Task Sync_ShouldStampTheSnapshotAndTheEditsWithTheBranch()
    {
        FakeCloud cloud = new();
        Device code = new(cloud, isParsedHere: true) { Head = new("main", "abc1234def") };
        code.SetAlias(Core, "The core");
        AssertOk(await code.Sut.SyncNowAsync());

        Assert.Equal(new ParsedFromDto("main", "abc1234def"), cloud.Snapshot!.Model.ParsedFrom);
        Assert.Equal("main", cloud.UserPart!.Branch);
        Assert.Null(code.Sut.ShownSnapshotSource); // Parsed here: the code itself says

        // A device that shows the snapshot says what its picture is of, and its edits are of
        // that branch
        Device viewer = await Device.OpenedFromCloudAsync(cloud);
        AssertOk(await viewer.Sut.SyncNowAsync());
        await viewer.Sut.RefreshSyncStateAsync();
        Assert.Equal(new ParsedFromDto("main", "abc1234def"), viewer.Sut.ShownSnapshotSource);

        viewer.SetAlias(Api, "The api");
        AssertOk(await viewer.Sut.SyncNowAsync());
        Assert.Equal("main", cloud.UserPart!.Branch);
        Assert.Contains("The api", cloud.UserPart.Layout);
    }

    // The stamp is what a viewer's edits are said to be of: sent again though the code of the
    // two branches is the same.
    [Fact]
    public async Task Sync_ShouldSendTheSnapshotAgain_WhenTheBranchChanged()
    {
        FakeCloud cloud = new();
        Device code = new(cloud, isParsedHere: true) { Head = new("main", "111") };
        AssertOk(await code.Sut.SyncNowAsync());
        AssertOk(await code.Sut.SyncNowAsync());
        Assert.Equal(1, cloud.SnapshotPushes);

        code.Head = new("main", "222"); // A new commit of the same structure is no new snapshot
        AssertOk(await code.Sut.SyncNowAsync());
        Assert.Equal(1, cloud.SnapshotPushes);

        code.Head = new("feature", "222");
        AssertOk(await code.Sut.SyncNowAsync());
        AssertOk(await code.Sut.SyncNowAsync());

        Assert.Equal(2, cloud.SnapshotPushes);
        Assert.Equal(new ParsedFromDto("feature", "222"), cloud.Snapshot!.Model.ParsedFrom);
    }

    [Fact]
    public async Task Sync_ShouldLeaveEditsOfAnotherBranchWaiting_WhenTheDiagramIsSharedInTheRepo()
    {
        FakeCloud cloud = new();
        Device code = new(cloud, isParsedHere: true) { Head = new("main", "111"), IsShared = true };
        AssertOk(await code.Sut.SyncNowAsync());
        Device viewer = await Device.OpenedFromCloudAsync(cloud);
        AssertOk(await viewer.Sut.SyncNowAsync());
        viewer.SetAlias(Api, "The api");
        AssertOk(await viewer.Sut.SyncNowAsync());

        // The repo is on another branch by the time the edit arrives
        code.Head = new("feature", "111");
        code.SetAlias(Core, "The core");
        int pushes = cloud.UserPartPushes + cloud.SnapshotPushes;
        AssertOk(await code.Sut.SyncNowAsync());

        Assert.Equal(new WaitingEdits("main", "feature", cloud.UserPart!.Version), code.Sut.WaitingEdits);
        Assert.Null(code.AliasOf(Api));
        Assert.Equal(pushes, cloud.UserPartPushes + cloud.SnapshotPushes); // Nothing is synced meanwhile
        Assert.Single(code.Infos, info => info.Contains("'main'"));

        // Asked once, and the cloud is not read again for the same edits
        cloud.UserPartPulls = 0;
        AssertOk(await code.Sut.SyncNowAsync());
        Assert.Equal(0, cloud.UserPartPulls);
        Assert.Single(code.Infos);

        // Taken here: merged with this device's own edit, and now edits of this branch
        AssertOk(await code.Sut.TakeWaitingEditsAsync());
        Assert.Null(code.Sut.WaitingEdits);
        Assert.Equal("The api", code.AliasOf(Api));
        Assert.Contains("The core", cloud.UserPart!.Layout);
        Assert.Equal("feature", cloud.UserPart.Branch);

        AssertOk(await code.Sut.SyncNowAsync());
        Assert.Null(code.Sut.WaitingEdits);
    }

    [Fact]
    public async Task Sync_ShouldTakeWaitingEdits_WhenTheRepoIsBackOnTheirBranch()
    {
        FakeCloud cloud = new();
        Device code = new(cloud, isParsedHere: true) { Head = new("main", "111"), IsShared = true };
        AssertOk(await code.Sut.SyncNowAsync());
        Device viewer = await Device.OpenedFromCloudAsync(cloud);
        AssertOk(await viewer.Sut.SyncNowAsync());
        viewer.SetAlias(Api, "The api");
        AssertOk(await viewer.Sut.SyncNowAsync());
        code.Head = new("feature", "111");
        AssertOk(await code.Sut.SyncNowAsync());
        Assert.NotNull(code.Sut.WaitingEdits);

        code.Head = new("main", "111");
        AssertOk(await code.Sut.SyncNowAsync());

        Assert.Null(code.Sut.WaitingEdits);
        Assert.Equal("The api", code.AliasOf(Api));
    }

    // A branch switch that changes neither code nor diagram is told by VS Code (.git/HEAD):
    // the check it starts takes the edits that waited for the branch, without the user syncing
    [Fact]
    public async Task CheckNow_ShouldTakeWaitingEdits_WhenTheRepoIsBackOnTheirBranch()
    {
        FakeCloud cloud = new();
        Device code = new(cloud, isParsedHere: true) { Head = new("main", "111"), IsShared = true };
        AssertOk(await code.Sut.SyncNowAsync());
        Device viewer = await Device.OpenedFromCloudAsync(cloud);
        AssertOk(await viewer.Sut.SyncNowAsync());
        viewer.SetAlias(Api, "The api");
        AssertOk(await viewer.Sut.SyncNowAsync());
        code.Head = new("feature", "111");
        AssertOk(await code.Sut.SyncNowAsync());
        Assert.NotNull(code.Sut.WaitingEdits);

        code.Head = new("main", "111");
        code.Sut.CheckNow();
        for (int i = 0; i < 100 && code.Sut.WaitingEdits is not null; i++)
            await Task.Delay(20);

        Assert.Null(code.Sut.WaitingEdits);
        Assert.Equal("The api", code.AliasOf(Api));
    }

    // The same code on another branch is the same structure: the branch is in the snapshot's
    // hash, so a device that shows it takes it again and says the new branch.
    [Fact]
    public async Task Sync_ShouldTellAViewerTheNewBranch_WhenOnlyTheBranchChanged()
    {
        FakeCloud cloud = new();
        Device code = new(cloud, isParsedHere: true) { Head = new("main", "111") };
        AssertOk(await code.Sut.SyncNowAsync());
        Device viewer = await Device.OpenedFromCloudAsync(cloud);
        AssertOk(await viewer.Sut.SyncNowAsync());

        code.Head = new("feature", "111");
        AssertOk(await code.Sut.SyncNowAsync());
        await viewer.Sut.RefreshSyncStateAsync();
        Assert.Equal(CloudSyncState.HasRemoteChanges, viewer.Sut.GetCloudSyncState());
        AssertOk(await viewer.Sut.SyncNowAsync());
        await viewer.Sut.RefreshSyncStateAsync();

        Assert.Equal(new ParsedFromDto("feature", "111"), viewer.Sut.ShownSnapshotSource);
        Assert.Equal(CloudSyncState.IsSynced, viewer.Sut.GetCloudSyncState());
        viewer.SetAlias(Api, "The api");
        AssertOk(await viewer.Sut.SyncNowAsync());
        Assert.Equal("feature", cloud.UserPart!.Branch);

        // And the device with the code is in sync with what it sent
        await code.Sut.RefreshSyncStateAsync();
        AssertOk(await code.Sut.SyncNowAsync());
        Assert.Equal(2, cloud.SnapshotPushes);
    }

    // A head that cannot be read is not "in no repo", and a detached head (a rebase) is no
    // other branch: waiting edits are not let through, and the snapshot keeps its stamp.
    [Fact]
    public async Task Sync_ShouldKeepEditsWaiting_WhenTheHeadCannotBeReadOrIsDetached()
    {
        FakeCloud cloud = new();
        Device code = new(cloud, isParsedHere: true) { Head = new("main", "111"), IsShared = true };
        AssertOk(await code.Sut.SyncNowAsync());
        Device viewer = await Device.OpenedFromCloudAsync(cloud);
        AssertOk(await viewer.Sut.SyncNowAsync());
        viewer.SetAlias(Api, "The api");
        AssertOk(await viewer.Sut.SyncNowAsync());
        code.Head = new("feature", "111");
        AssertOk(await code.Sut.SyncNowAsync());
        AssertOk(await code.Sut.SyncNowAsync());
        Assert.NotNull(code.Sut.WaitingEdits);
        int snapshotPushes = cloud.SnapshotPushes;

        code.HeadError = new Error("The repo's branch could not be read.");
        AssertError(await code.Sut.SyncNowAsync());
        Assert.NotNull(code.Sut.WaitingEdits);
        Assert.Null(code.AliasOf(Api));

        code.HeadError = null;
        code.Head = new("", "222");
        AssertOk(await code.Sut.SyncNowAsync());

        Assert.NotNull(code.Sut.WaitingEdits);
        Assert.Null(code.AliasOf(Api));
        Assert.Equal(snapshotPushes, cloud.SnapshotPushes);
    }

    // A checked out tag or commit is code of no branch (a rebase is read as its branch,
    // where the head is read): said so, and not as the branch the repo was on before.
    [Fact]
    public async Task Sync_ShouldStampTheSnapshotWithNoBranch_WhenTheHeadIsDetached()
    {
        FakeCloud cloud = new();
        Device code = new(cloud, isParsedHere: true) { Head = new("main", "111") };
        AssertOk(await code.Sut.SyncNowAsync());

        code.Head = new("", "222");
        code.SetAlias(Core, "The core");
        AssertOk(await code.Sut.SyncNowAsync());

        Assert.Equal(new ParsedFromDto("", "222"), cloud.Snapshot!.Model.ParsedFrom);
        // The part keeps the branch it had: without one, a device on another branch would
        // take its edits without a question
        Assert.Equal("main", cloud.UserPart!.Branch);
        Assert.Contains("The core", cloud.UserPart.Layout);
    }

    // A detached head is on no branch: edits of a branch are not written into whatever is
    // checked out there, whether they waited before or arrive now.
    [Fact]
    public async Task Sync_ShouldLeaveEditsOfABranchWaiting_WhenTheHeadIsDetached()
    {
        FakeCloud cloud = new();
        Device code = new(cloud, isParsedHere: true) { Head = new("main", "111"), IsShared = true };
        AssertOk(await code.Sut.SyncNowAsync());
        Device viewer = await Device.OpenedFromCloudAsync(cloud);
        AssertOk(await viewer.Sut.SyncNowAsync());

        code.Head = new("", "222");
        viewer.SetAlias(Api, "The api");
        AssertOk(await viewer.Sut.SyncNowAsync());
        AssertOk(await code.Sut.SyncNowAsync());
        Assert.Equal(new WaitingEdits("main", "", cloud.UserPart!.Version), code.Sut.WaitingEdits);

        // One more edit there: a new version of the part, which waits as well
        viewer.SetAlias(Core, "The core");
        AssertOk(await viewer.Sut.SyncNowAsync());
        AssertOk(await code.Sut.SyncNowAsync());
        Assert.Equal(new WaitingEdits("main", "", cloud.UserPart!.Version), code.Sut.WaitingEdits);
        Assert.Null(code.AliasOf(Api));

        code.Head = new("main", "111");
        AssertOk(await code.Sut.SyncNowAsync());
        Assert.Null(code.Sut.WaitingEdits);
        Assert.Equal("The api", code.AliasOf(Api));
        Assert.Equal("The core", code.AliasOf(Core));
    }

    // The cloud keeps a snapshot's hash where only plain letters go
    [Fact]
    public void GetSnapshotHash_ShouldBePlainLetters_WhateverTheBranchIsNamed()
    {
        string plain = CloudModelSerializer.GetSnapshotHash("abc", null);
        string main = CloudModelSerializer.GetSnapshotHash("abc", "main");
        string other = CloudModelSerializer.GetSnapshotHash("abc", "feature/ändra-layout");

        Assert.Equal("abc", plain);
        Assert.NotEqual(main, other);
        Assert.All([main, other], hash => Assert.All(hash, c => Assert.True(char.IsAsciiHexDigit(c))));
    }

    // Another device stores edits of another branch at the moment this one sends its own:
    // what the cloud answers with is held back like a part that was read.
    [Fact]
    public async Task Sync_ShouldLeaveEditsOfAnotherBranchWaiting_WhenTheyAreStoredWhileThisDeviceSends()
    {
        FakeCloud cloud = new();
        Device code = new(cloud, isParsedHere: true) { Head = new("main", "111"), IsShared = true };
        AssertOk(await code.Sut.SyncNowAsync());
        Device viewer = await Device.OpenedFromCloudAsync(cloud);
        AssertOk(await viewer.Sut.SyncNowAsync());

        code.Head = new("feature", "111");
        code.SetAlias(Core, "The core");
        bool isStored = false;
        cloud.OnUserPartPush = async () =>
        {
            if (isStored)
                return;
            isStored = true;
            viewer.SetAlias(Api, "The api");
            AssertOk(await viewer.Sut.SyncNowAsync());
        };
        AssertOk(await code.Sut.SyncNowAsync());

        Assert.Equal("main", code.Sut.WaitingEdits?.Branch);
        Assert.Null(code.AliasOf(Api));
        Assert.DoesNotContain("The core", cloud.UserPart!.Layout);
    }

    // A personal diagram is one for all branches on a device, and nothing is written to the
    // repo: edits are taken as they come.
    [Fact]
    public async Task Sync_ShouldTakeEditsOfAnotherBranch_WhenTheDiagramIsNotSharedInTheRepo()
    {
        FakeCloud cloud = new();
        Device code = new(cloud, isParsedHere: true) { Head = new("main", "111") };
        AssertOk(await code.Sut.SyncNowAsync());
        Device viewer = await Device.OpenedFromCloudAsync(cloud);
        AssertOk(await viewer.Sut.SyncNowAsync());
        viewer.SetAlias(Api, "The api");
        AssertOk(await viewer.Sut.SyncNowAsync());

        code.Head = new("feature", "111");
        AssertOk(await code.Sut.SyncNowAsync());

        Assert.Null(code.Sut.WaitingEdits);
        Assert.Equal("The api", code.AliasOf(Api));
    }

    // A device with the model open: the model as its saved form, which the test edits and
    // parses and the sync changes as ModelService does.
    sealed class Device
    {
        long stamp;

        public Device(
            FakeCloud cloud,
            bool isParsedHere,
            ModelDto? model = null,
            AppCloudSyncTimings? timings = null,
            Func<DateTimeOffset>? utcNow = null
        )
        {
            Model = model ?? ModelOf([Core, Api]);
            Mock<IModelService> modelService = new();
            Mock<IModelMgr> modelMgr = new();
            Mock<ICanvasService> canvasService = new();
            modelMgr.SetupGet(x => x.ModelPath).Returns(() => OpenedPath);
            modelService.Setup(x => x.GetCurrentModelDto()).Returns(() => Model);
            modelService.SetupGet(x => x.ContentStamp).Returns(() => new ModelContentStamp(OpenedPath, stamp));
            modelService.SetupGet(x => x.StructureStamp).Returns(() => new ModelContentStamp(OpenedPath, stamp));
            modelService.Setup(x => x.IsParsedHere(It.IsAny<string>())).Returns(isParsedHere);
            modelService.SetupGet(x => x.IsBeingParsed).Returns(() => IsBeingParsed);
            modelService
                .Setup(x => x.GetRepoHeadAsync(It.IsAny<string>()))
                .ReturnsAsync(() => HeadError is { } error ? error : Head);
            modelService
                .SetupGet(x => x.Sharing)
                .Returns(() => new SharingState(IsShared ? SharingStatus.Shared : SharingStatus.NotShared));
            modelService
                .Setup(x => x.SetCloudSync(ModelPath, It.IsAny<CloudSyncMark?>()))
                .Callback(
                    (string _, CloudSyncMark? mark) =>
                    {
                        if (Model.CloudSync != mark)
                            Set(Model with { CloudSync = mark });
                    }
                );
            modelService
                .Setup(x => x.ChangeCurrentModelAsync(It.IsAny<string>(), It.IsAny<Func<ModelDto, ModelDto?>>()))
                .Returns(
                    (string path, Func<ModelDto, ModelDto?> change) =>
                    {
                        if (path != OpenedPath)
                            return Task.FromResult<Result<bool>>(new Error("No longer the open model"));
                        if (change(Model) is not ModelDto changed)
                            return Task.FromResult<Result<bool>>(false);
                        ModelChanges++;
                        Set(changed);
                        return Task.FromResult<Result<bool>>(true);
                    }
                );
            modelService
                .Setup(x => x.WriteModelAsync(ModelPath, It.IsAny<ModelDto>()))
                .Callback((string _, ModelDto written) => Set(written))
                .ReturnsAsync(Result.Ok);
            canvasService.Setup(x => x.LoadAsync(It.IsAny<string>(), It.IsAny<bool?>())).Returns(Task.CompletedTask);

            ApplicationEvents = new ApplicationEvents(new Mock<IJSInterop>().Object);
            Sut = new AppCloudSyncService(
                new Lazy<ICanvasService>(() => canvasService.Object),
                cloud,
                new Lazy<IModelService>(() => modelService.Object),
                modelMgr.Object,
                ApplicationEvents,
                timings,
                utcNow
            );
            Sut.BackgroundSyncInfo += Infos.Add;
        }

        public AppCloudSyncService Sut { get; }
        public ApplicationEvents ApplicationEvents { get; }
        public ModelDto Model { get; private set; }
        public string OpenedPath { get; set; } = ModelPath;
        public bool IsBeingParsed { get; set; }

        // Where the repo of the code is at, and whether the diagram is shared through it
        public Dependinator.Core.Shared.RepoHead Head { get; set; } = Dependinator.Core.Shared.RepoHead.None;
        public bool IsShared { get; set; }
        public Error? HeadError { get; set; }
        public int ModelChanges { get; private set; }
        public List<string> Infos { get; } = [];
        public long Stamp => stamp;

        // A device that does not parse the model and opens it from the cloud's list
        public static async Task<Device> OpenedFromCloudAsync(FakeCloud cloud)
        {
            Device device = new(cloud, isParsedHere: false, ModelOf([]));
            await device.Sut.RefreshSyncStateAsync();
            AssertOk(await device.Sut.LoadCloudModelAsync(device.Sut.CloudModels.Single()));
            cloud.SnapshotPulls = 0;
            cloud.UserPartPulls = 0;
            return device;
        }

        public static ModelDto ModelOf(IReadOnlyList<string> names) =>
            new()
            {
                Name = ModelPath,
                Nodes =
                [
                    new NodeDto
                    {
                        Name = "App",
                        ParentName = "",
                        Type = "Assembly",
                    },
                    .. names.Select(name => new NodeDto
                    {
                        Name = name,
                        ParentName = "App",
                        Type = "Type",
                    }),
                ],
                Links = [],
            };

        public string? AliasOf(string name) => Model.Nodes.Single(n => n.Name == name).Alias;

        public bool HasNode(string name) => Model.Nodes.Any(n => n.Name == name);

        // An edit of the user's
        public void SetAlias(string name, string? alias) =>
            Set(Model with { Nodes = [.. Model.Nodes.Select(n => n.Name == name ? n with { Alias = alias } : n)] });

        // A parse of other code: the nodes that are still there keep what the user set
        public void Parse(IReadOnlyList<string> names)
        {
            var old = Model.Nodes.ToDictionary(n => n.Name);
            Set(Model with { Nodes = [.. ModelOf(names).Nodes.Select(n => old.GetValueOrDefault(n.Name, n))] });
        }

        void Set(ModelDto model)
        {
            Model = model;
            stamp++;
        }
    }

    static AppCloudSyncTimings CreateFastTimings()
    {
        return new AppCloudSyncTimings(
            ActiveRefreshInterval: TimeSpan.FromMilliseconds(5),
            AutoSyncMinInterval: TimeSpan.FromMilliseconds(5),
            IdleRefreshInterval: TimeSpan.FromHours(1),
            MaxIdleRefreshDuration: TimeSpan.Zero
        );
    }

    static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMilliseconds = 500)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMilliseconds(timeoutMilliseconds);
        while (!predicate() && DateTimeOffset.UtcNow < deadline)
            await Task.Delay(10);

        Assert.True(predicate());
    }

    // Waits until the value has not changed for quietMilliseconds, and fails if it never does.
    static async Task WaitUntilQuietAsync(Func<int> value, int quietMilliseconds, int timeoutMilliseconds = 5000)
    {
        var total = System.Diagnostics.Stopwatch.StartNew();
        var quiet = System.Diagnostics.Stopwatch.StartNew();
        int last = value();
        while (quiet.ElapsedMilliseconds < quietMilliseconds)
        {
            Assert.True(
                total.ElapsedMilliseconds < timeoutMilliseconds,
                $"The value kept changing for {timeoutMilliseconds} ms (now {last})."
            );
            await Task.Delay(10);
            int current = value();
            if (current != last)
            {
                last = current;
                quiet.Restart();
            }
        }
    }
}
