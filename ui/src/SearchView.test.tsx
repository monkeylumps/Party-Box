import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { SearchView } from './SearchView'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('SearchView', () => {
  it('shows the empty-query state without calling the API when the query is blank', () => {
    const fetchMock = vi.fn()
    vi.stubGlobal('fetch', fetchMock)

    render(<SearchView />)

    fireEvent.change(screen.getByLabelText('Song name or artist'), {
      target: { value: '   ' },
    })
    fireEvent.submit(screen.getByRole('form', { name: 'Song search' }))

    expect(screen.queryByText('type a song name to search!')).not.toBeNull()
    expect(fetchMock).not.toHaveBeenCalled()
  })

  it('shows the loading state while the fetch is pending, then settles', async () => {
    let resolveFetch!: (value: { ok: boolean; json: () => Promise<unknown> }) => void
    const fetchMock = vi.fn().mockImplementation(
      () =>
        new Promise((resolve) => {
          resolveFetch = resolve
        }),
    )
    vi.stubGlobal('fetch', fetchMock)

    render(<SearchView />)

    fireEvent.change(screen.getByLabelText('Song name or artist'), {
      target: { value: 'rickroll' },
    })
    fireEvent.submit(screen.getByRole('form', { name: 'Song search' }))

    // The request is in flight: loading state, and the relative versioned
    // endpoint is fetched with the query URL-encoded.
    expect(screen.queryByText('searching...')).not.toBeNull()
    expect(fetchMock).toHaveBeenCalledWith('/api/v1/search?q=rickroll')

    resolveFetch({ ok: true, json: async () => [] })

    await waitFor(() => {
      expect(screen.queryByText('searching...')).toBeNull()
    })
  })

  it('renders seeded results with title, channel, duration and thumbnail', async () => {
    const fetchMock = vi.fn().mockResolvedValue({
      ok: true,
      json: async () => [
        {
          videoId: 'abc123',
          title: 'Never Gonna Give You Up',
          thumbnailUrl: 'https://i.ytimg.com/vi/abc123/hqdefault.jpg',
          durationSeconds: 212,
          channel: 'Rick Astley',
        },
        {
          videoId: 'def456',
          title: 'Never Gonna Let You Down (Live)',
          thumbnailUrl: null,
          durationSeconds: 5047,
          channel: 'Never Gonna Be Late',
        },
      ],
    })
    vi.stubGlobal('fetch', fetchMock)

    render(<SearchView />)

    fireEvent.change(screen.getByLabelText('Song name or artist'), {
      target: { value: 'never gonna give you up' },
    })
    fireEvent.submit(screen.getByRole('form', { name: 'Song search' }))

    // The query is URL-encoded on the relative versioned endpoint.
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/v1/search?q=never%20gonna%20give%20you%20up',
    )

    await waitFor(() => {
      expect(screen.queryByText('Never Gonna Give You Up')).not.toBeNull()
    })

    // Title, channel and duration (m:ss and h:mm:ss) per result.
    expect(screen.queryByText('Rick Astley')).not.toBeNull()
    expect(screen.queryByText('Never Gonna Be Late')).not.toBeNull()
    expect(screen.queryByText('3:32')).not.toBeNull()
    expect(screen.queryByText('1:24:07')).not.toBeNull()

    // Thumbnail alt text for the result that has one; a placeholder stands
    // in when thumbnailUrl is null (only one real img in the list).
    expect(screen.getByAltText('Never Gonna Give You Up thumbnail')).not.toBeNull()
    expect(screen.queryAllByAltText(/thumbnail$/)).toHaveLength(1)
  })

  it('shows the no-results state when the API returns an empty list', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue({
        ok: true,
        json: async () => [],
      }),
    )

    render(<SearchView />)

    fireEvent.change(screen.getByLabelText('Song name or artist'), {
      target: { value: 'obscure b-side' },
    })
    fireEvent.submit(screen.getByRole('form', { name: 'Song search' }))

    await waitFor(() => {
      expect(screen.queryByText('no results - try another search')).not.toBeNull()
    })
  })

  it('shows the error state when the API responds with a non-ok status', async () => {
    // The backend surfaces a 502 when the yt-dlp seam fails (ticket #35);
    // any non-ok must read as "search failed", never as results.
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue({
        ok: false,
        status: 502,
        json: async () => ({ error: 'Search failed; please try again.' }),
      }),
    )

    render(<SearchView />)

    fireEvent.change(screen.getByLabelText('Song name or artist'), {
      target: { value: 'rickroll' },
    })
    fireEvent.submit(screen.getByRole('form', { name: 'Song search' }))

    await waitFor(() => {
      expect(screen.queryByText('search failed - try again')).not.toBeNull()
    })
  })

  it('shows the error state when the network request fails', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new Error('network down')))

    render(<SearchView />)

    fireEvent.change(screen.getByLabelText('Song name or artist'), {
      target: { value: 'rickroll' },
    })
    fireEvent.submit(screen.getByRole('form', { name: 'Song search' }))

    await waitFor(() => {
      expect(screen.queryByText('search failed - try again')).not.toBeNull()
    })
  })
})