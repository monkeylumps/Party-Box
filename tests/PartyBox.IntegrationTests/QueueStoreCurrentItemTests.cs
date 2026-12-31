using PartyBox.Api;
using PartyBox.Api.Services;

namespace PartyBox.IntegrationTests;

// Ticket #68 (#48 part 1): direct unit tests of the QueueStore current-item
// claim primitive. QueueStore is a plain class, so no PartyBoxApiFactory and
// no HTTP — the store's public surface IS the seam. The auto-start endpoint
// (ticket #48 part 2) builds on these; nothing observable over HTTP changes
// in this ticket.
public class QueueStoreCurrentItemTests
{
    [Fact]
    public void ClaimCurrent_IdleStore_ReturnsPlayingItem_And_SnapshotReportsCurrentItemId()
    {
        var store = new QueueStore();
        var added = AddFirst(store);

        var claimed = store.ClaimCurrent(added.Id);

        // The claim hands back the updated item so the caller can echo it in
        // its response body (interface contract).
        Assert.NotNull(claimed);
        Assert.Equal(added.Id, claimed!.Id);
        Assert.Equal(QueueItemStatus.Playing, claimed.Status);

        // The snapshot reports the claim: real CurrentItemId, and the
        // claimed item's status is Playing (not the hardcoded Queued).
        var snapshot = store.GetSnapshot();
        Assert.Equal(added.Id, snapshot.CurrentItemId);
        Assert.Equal(QueueItemStatus.Playing,
            snapshot.Items.Single(i => i.Id == added.Id).Status);
    }

    [Fact]
    public void ClaimCurrent_SecondClaim_ReturnsNull_And_LeavesFirstClaimUntouched()
    {
        var store = new QueueStore();
        var first = AddFirst(store);
        var second = AddSecond(store);

        Assert.NotNull(store.ClaimCurrent(first.Id));

        // The auto-start decision "am I the first?" hinges on this: a second
        // claimant must lose, atomically, with no check-then-act race.
        Assert.Null(store.ClaimCurrent(second.Id));

        var snapshot = store.GetSnapshot();
        Assert.Equal(first.Id, snapshot.CurrentItemId);
        Assert.Equal(QueueItemStatus.Playing,
            snapshot.Items.Single(i => i.Id == first.Id).Status);
        Assert.Equal(QueueItemStatus.Queued,
            snapshot.Items.Single(i => i.Id == second.Id).Status);
    }

    [Fact]
    public void ClaimCurrent_UnknownId_ReturnsNull_And_ChangesNothing()
    {
        var store = new QueueStore();
        var added = AddFirst(store);

        Assert.Null(store.ClaimCurrent(Guid.NewGuid()));

        var snapshot = store.GetSnapshot();
        Assert.Null(snapshot.CurrentItemId);
        Assert.Equal(QueueItemStatus.Queued,
            snapshot.Items.Single(i => i.Id == added.Id).Status);
    }

    [Fact]
    public void ReleaseCurrent_ClearsCurrentItemId_And_ResetsReleasedItemToQueued()
    {
        var store = new QueueStore();
        var added = AddFirst(store);
        Assert.NotNull(store.ClaimCurrent(added.Id));

        store.ReleaseCurrent(added.Id);

        var snapshot = store.GetSnapshot();
        Assert.Null(snapshot.CurrentItemId);
        Assert.Equal(QueueItemStatus.Queued,
            snapshot.Items.Single(i => i.Id == added.Id).Status);
    }

    [Fact]
    public void ReleaseCurrent_NonCurrentId_IsSilentNoOp()
    {
        var store = new QueueStore();
        var first = AddFirst(store);
        var second = AddSecond(store);
        Assert.NotNull(store.ClaimCurrent(first.Id));

        // Releasing an id that is not the current item — and an id that is
        // not in the store at all — must leave the claim and statuses alone.
        store.ReleaseCurrent(second.Id);
        store.ReleaseCurrent(Guid.NewGuid());

        var snapshot = store.GetSnapshot();
        Assert.Equal(first.Id, snapshot.CurrentItemId);
        Assert.Equal(QueueItemStatus.Playing,
            snapshot.Items.Single(i => i.Id == first.Id).Status);
        Assert.Equal(QueueItemStatus.Queued,
            snapshot.Items.Single(i => i.Id == second.Id).Status);
    }

    // Single source of truth for the fixture items (QueueAddTests const
    // convention): a fixture change is one edit, not five.
    private static QueueItem AddFirst(QueueStore store) =>
        store.Add("dQw4w9WgXcQ", "Daft Punk - Around the World", null, 222, "dan");

    private static QueueItem AddSecond(QueueStore store) =>
        store.Add("kXYiU_JCYtU", "Daft Punk - Get Lucky", null, 249, "alice");
}