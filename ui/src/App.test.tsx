import { cleanup, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from './App'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('App', () => {
  it('fetches /api/v1/queue on mount and shows the empty-queue message when the snapshot is empty', async () => {
    const fetchMock = vi.fn().mockResolvedValue({
      ok: true,
      json: async () => ({ items: [], currentItemId: null }),
    })
    vi.stubGlobal('fetch', fetchMock)

    render(<App />)

    // While the request is in flight, the shell shows a loading state —
    // and not yet the empty-queue message.
    expect(screen.queryByText(/loading/i)).not.toBeNull()
    expect(screen.queryByText('queue is empty - add something!')).toBeNull()

    // The fetch targets the versioned endpoint, not the legacy /api/queue
    // alias (the API versioning ticket marks the alias for later removal).
    expect(fetchMock).toHaveBeenCalledWith('/api/v1/queue')

    // When the empty snapshot arrives, the friendly empty-queue message renders.
    await waitFor(() => {
      expect(screen.queryByText('queue is empty - add something!')).not.toBeNull()
    })
  })

  it('falls back to the empty-queue message when the fetch fails', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new Error('network down')))

    render(<App />)

    // The shell must not crash: it settles on the empty-queue message
    // (skeleton scope fallback) and leaves the loading state.
    await waitFor(() => {
      expect(screen.queryByText('queue is empty - add something!')).not.toBeNull()
    })
    expect(screen.queryByText(/loading/i)).toBeNull()
  })
})