namespace PartyBox.Api.Services;

// Ticket #62 (#47 part 1): thread-safe in-memory queue store — the core logic
// behind POST /api/v1/queue. Add turns an add request into a stored QueueItem
// (server-assigned id, timestamp, Queued status); GetSnapshot hands out queue
// snapshots in insertion order. Ticket #68 (#48 part 1) adds the current-item
// claim: ClaimCurrent/ReleaseCurrent make one queued item the current
// (Playing) item atomically, and GetSnapshot reports the real CurrentItemId.
// Endpoint wiring (item 2) and integration tests (item 3) follow.
public sealed class QueueStore
{
    private readonly object _gate = new();
    private readonly List<QueueItem> _items = new();
    private Guid? _currentItemId;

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

    // Ticket #68 (#48 part 1): atomically makes itemId the current item.
    // Succeeds only when no current item exists yet; otherwise a no-op that
    // returns null. On success the item's Status becomes Playing,
    // CurrentItemId becomes itemId, and the updated item is returned so the
    // caller can echo it in its response body.
    public QueueItem? ClaimCurrent(Guid itemId)
    {
        lock (_gate)
        {
            if (_currentItemId is not null)
            {
                return null;
            }

            var index = _items.FindIndex(i => i.Id == itemId);
            if (index < 0)
            {
                return null;
            }

            var claimed = _items[index] with { Status = QueueItemStatus.Playing };
            _items[index] = claimed;
            _currentItemId = itemId;
            return claimed;
        }
    }

    // Ticket #68 (#48 part 1): hands the claim back — clears CurrentItemId
    // and resets that item's Status to Queued. Silent no-op when itemId is
    // not the current item.
    public void ReleaseCurrent(Guid itemId)
    {
        lock (_gate)
        {
            if (_currentItemId != itemId)
            {
                return;
            }

            var index = _items.FindIndex(i => i.Id == itemId);
            if (index < 0)
            {
                return;
            }

            _items[index] = _items[index] with { Status = QueueItemStatus.Queued };
            _currentItemId = null;
        }
    }

    public QueueSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            // Copy, so callers cannot mutate the store through the snapshot.
            return new QueueSnapshot(_items.ToList(), _currentItemId);
        }
    }
}
