namespace PartyBox.Api.Services;

// Ticket #62 (#47 part 1): thread-safe in-memory queue store — the core logic
// behind POST /api/v1/queue. Add turns an add request into a stored QueueItem
// (server-assigned id, timestamp, Queued status); GetSnapshot hands out queue
// snapshots in insertion order. CurrentItemId is always null here: the
// auto-start ticket introduces the current item. Endpoint wiring (item 2) and
// integration tests (item 3) follow; this file is intentionally not DI-registered yet.
public sealed class QueueStore
{
    private readonly object _gate = new();
    private readonly List<QueueItem> _items = new();

    public QueueItem Add(string videoId, string title, string? thumbnailUrl, int durationSeconds, string addedBy)
    {
        lock (_gate)
        {
            var item = new QueueItem(
                Guid.NewGuid(), videoId, title, thumbnailUrl,
                durationSeconds, addedBy, DateTimeOffset.UtcNow, QueueItemStatus.Queued);
            _items.Add(item);
            return item;
        }
    }

    public QueueSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            // Copy, so callers cannot mutate the store through the snapshot.
            return new QueueSnapshot(_items.ToList(), null);
        }
    }
}
