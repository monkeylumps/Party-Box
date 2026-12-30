import { describe, it, expect, vi, afterEach } from 'vitest';
import { render, screen, fireEvent, waitFor, cleanup } from '@testing-library/react';
import { SearchView } from './SearchView';

// Ticket #4: component test for the search flow against a mocked fetch —
// the spec's Testing Decisions name "component-level tests for the queue
// view and the search flow" as the MVP test layer. Covers the AC states:
// results rendering, empty query, no results, and search failure (502).

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

const SAMPLE_RESULT = {
  videoId: 'dQw4w9WgXcQ',
  title: 'Never Gonna Give You Up',
  thumbnailUrl: 'https://i.ytimg.com/vi/dQw4w9WgXcQ/mqdefault.jpg',
  durationSeconds: 212,
  channel: 'Rick Astley',
};

function submitSearch(query: string) {
  fireEvent.change(screen.getByLabelText('Search YouTube'), { target: { value: query } });
  fireEvent.click(screen.getByRole('button', { name: 'Search' }));
}

describe('SearchView', () => {
  it('renders results with thumbnail, title, duration and channel', async () => {
    const fetchMock = vi.fn().mockResolvedValue({
      ok: true,
      json: async () => [SAMPLE_RESULT],
    });
    vi.stubGlobal('fetch', fetchMock);

    render(<SearchView />);
    submitSearch('rick astley');

    await waitFor(() => expect(screen.getByText('Never Gonna Give You Up')).toBeTruthy());

    // The request hits the versioned endpoint with the query URL-encoded.
    expect(fetchMock).toHaveBeenCalledWith('/api/v1/search?q=rick%20astley');
    // Thumbnail renders with the title as alt text.
    const thumb = screen.getByAltText('Never Gonna Give You Up') as HTMLImageElement;
    expect(thumb.src).toBe('https://i.ytimg.com/vi/dQw4w9WgXcQ/mqdefault.jpg');
    // Duration is formatted m:ss; channel is shown alongside it.
    expect(screen.getByText('3:32 · Rick Astley')).toBeTruthy();
  });

  it('formats hour-plus durations as h:mm:ss', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: async () => [{ ...SAMPLE_RESULT, durationSeconds: 5047 }],
    }));

    render(<SearchView />);
    submitSearch('daft punk');

    await waitFor(() => expect(screen.getByText('1:24:07 · Rick Astley')).toBeTruthy());
  });

  it('shows a hint and calls no API for an empty query', () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);

    render(<SearchView />);
    // Submit without typing anything: the empty-query state, no wasted call.
    fireEvent.click(screen.getByRole('button', { name: 'Search' }));

    expect(fetchMock).not.toHaveBeenCalled();
    expect(screen.getByText(/type a song name/i)).toBeTruthy();
  });

  it('shows the no-results message when the search comes back empty', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: async () => [],
    }));

    render(<SearchView />);
    submitSearch('xyzzy no such song');

    await waitFor(() => expect(screen.getByText(/no results/i)).toBeTruthy());
    // YouTube answered successfully with zero matches — not an error state.
    expect(screen.queryByText(/search failed/i)).toBeNull();
  });

  it('shows an error message when the search fails (e.g. 502)', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: false,
      status: 502,
      json: async () => ({ error: 'Search failed; please try again.' }),
    }));

    render(<SearchView />);
    submitSearch('daft punk');

    await waitFor(() => expect(screen.getByRole('alert')).toBeTruthy());
    expect(screen.getByText(/search failed/i)).toBeTruthy();
  });

  it('shows a searching state while the request is in flight', () => {
    let releaseFetch: ((value: unknown) => void) | undefined;
    vi.stubGlobal('fetch', vi.fn().mockImplementation(
      () => new Promise((resolve) => { releaseFetch = resolve; }),
    ));

    render(<SearchView />);
    submitSearch('daft punk');

    expect(screen.getByText(/searching/i)).toBeTruthy();
    // Resolve so the component does not leak a pending state into cleanup.
    releaseFetch?.({ ok: true, json: async () => [] });
  });
});