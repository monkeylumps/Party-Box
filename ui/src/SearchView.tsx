import { useState } from 'react'
import type { FormEvent } from 'react'

// Ticket #4: the guest-facing search flow — type a song name on a phone,
// see pickable results (thumbnail, title, duration, channel). Adding a
// result to the queue is ticket #5; this component stops at presenting
// search results. States follow the acceptance criteria: idle, empty
// query, searching, results, no results, and failure (backend 502).

// Mirror of the backend YouTubeSearchResult contract (camelCase JSON), per
// api/PartyBox.Api/Contracts.cs — same pattern as App.tsx's QueueSnapshot.
interface SearchResult {
  videoId: string
  title: string
  thumbnailUrl: string | null
  durationSeconds: number
  channel: string
}

type SearchState =
  | { kind: 'idle' }
  | { kind: 'emptyQuery' }
  | { kind: 'loading'; query: string }
  | { kind: 'results'; query: string; results: SearchResult[] }
  | { kind: 'error' }

// Seconds -> "m:ss" or "h:mm:ss" (e.g. 212 -> "3:32", 5047 -> "1:24:07").
function formatDuration(totalSeconds: number): string {
  const s = Math.max(0, Math.round(totalSeconds))
  const hours = Math.floor(s / 3600)
  const minutes = Math.floor((s % 3600) / 60)
  const seconds = s % 60
  const mm = hours > 0 ? String(minutes).padStart(2, '0') : String(minutes)
  const ss = String(seconds).padStart(2, '0')
  return hours > 0 ? `${hours}:${mm}:${ss}` : `${mm}:${ss}`
}

export function SearchView() {
  const [query, setQuery] = useState('')
  const [state, setState] = useState<SearchState>({ kind: 'idle' })

  async function onSubmit(event: FormEvent) {
    event.preventDefault()
    const trimmed = query.trim()
    if (!trimmed) {
      // Empty-query state: nothing to search for; the API is not called.
      setState({ kind: 'emptyQuery' })
      return
    }

    setState({ kind: 'loading', query: trimmed })
    try {
      const response = await fetch(`/api/v1/search?q=${encodeURIComponent(trimmed)}`)
      if (!response.ok) {
        // Includes the backend's 502 (yt-dlp upstream failure).
        setState({ kind: 'error' })
        return
      }
      const results = (await response.json()) as SearchResult[]
      setState({ kind: 'results', query: trimmed, results })
    } catch {
      // Network-level failure (server unreachable): same user-facing state
      // as a non-OK response — "search failed, try again".
      setState({ kind: 'error' })
    }
  }

  return (
    <section className="search" aria-label="YouTube search">
      <form className="search-form" onSubmit={onSubmit}>
        <label className="search-label" htmlFor="search-input">
          Search YouTube
        </label>
        <div className="search-row">
          <input
            id="search-input"
            className="search-input"
            type="search"
            placeholder="Song name or artist"
            value={query}
            onChange={(event) => setQuery(event.target.value)}
          />
          <button className="search-button" type="submit">
            Search
          </button>
        </div>
      </form>

      {state.kind === 'emptyQuery' && (
        <p className="search-hint" role="status">
          Type a song name to search.
        </p>
      )}

      {state.kind === 'loading' && (
        <p className="search-hint" role="status">
          Searching for &ldquo;{state.query}&rdquo;&hellip;
        </p>
      )}

      {state.kind === 'error' && (
        <p className="search-error" role="alert">
          Search failed &mdash; please try again.
        </p>
      )}

      {state.kind === 'results' && state.results.length === 0 && (
        <p className="search-hint" role="status">
          No results for &ldquo;{state.query}&rdquo;.
        </p>
      )}

      {state.kind === 'results' && state.results.length > 0 && (
        <ul className="search-results">
          {state.results.map((result) => (
            <li className="search-result" key={result.videoId}>
              {result.thumbnailUrl && (
                <img
                  className="search-thumb"
                  src={result.thumbnailUrl}
                  alt={result.title}
                  loading="lazy"
                />
              )}
              <div className="search-result-text">
                <span className="search-result-title">{result.title}</span>
                <span className="search-result-meta">
                  {formatDuration(result.durationSeconds)} &middot; {result.channel}
                </span>
              </div>
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}