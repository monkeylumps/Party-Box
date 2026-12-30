import { useEffect, useState } from 'react'
import { SearchView } from './SearchView'

// Mirror of the backend QueueSnapshot contract (camelCase JSON), per the
// ticket #15 handoff spec and api/PartyBox.Api/Contracts.cs.
type QueueItemStatus = 'Queued' | 'Playing' | 'Done' | 'Failed'

interface QueueItem {
  id: string
  videoId: string
  title: string
  thumbnailUrl: string | null
  durationSeconds: number
  addedBy: string
  addedAtUtc: string
  status: QueueItemStatus
}

interface QueueSnapshot {
  items: QueueItem[]
  currentItemId: string | null
}

function App() {
  const [snapshot, setSnapshot] = useState<QueueSnapshot | null>(null)
  const [loading, setLoading] = useState(true)

  useEffect(() => {
    let cancelled = false
    // Relative path: the dev proxy (vite.config.ts) forwards /api to the
    // backend in dev, and production serves same-origin (ticket #18).
    // Versioned endpoint on purpose — the unversioned /api/queue alias is
    // marked for later removal by the API versioning ticket (#12).
    fetch('/api/v1/queue')
      .then((res) => {
        if (!res.ok) throw new Error(`GET /api/v1/queue failed: ${res.status}`)
        return res.json() as Promise<QueueSnapshot>
      })
      .then((data) => {
        if (!cancelled) setSnapshot(data)
      })
      .catch((err) => {
        // Skeleton scope: a failed fetch must not crash the shell — the
        // empty-queue message below doubles as the fallback. Log it so a
        // dead backend is diagnosable instead of looking like an empty queue.
        console.error('Failed to load queue snapshot:', err)
      })
      .finally(() => {
        if (!cancelled) setLoading(false)
      })
    return () => {
      cancelled = true
    }
  }, [])

  const showEmpty = !loading && (snapshot === null || snapshot.items.length === 0)

  return (
    <main className="app">
      <h1 className="app-title">Party Box</h1>
      {loading ? (
        <p className="queue-loading">Loading queue...</p>
      ) : showEmpty ? (
        <p className="queue-empty">queue is empty - add something!</p>
      ) : (
        // Queue list rendering (playing highlight, attribution, controls)
        // arrives with ticket #5 (Add to queue + live queue view). The
        // skeleton backend queue is always empty, so there is nothing
        // meaningful to render here yet.
        null
      )}
      {/* Ticket #4: guest search — search YouTube and see pickable results.
          Adding a result to the queue arrives with ticket #5. */}
      <SearchView />
    </main>
  )
}

export default App