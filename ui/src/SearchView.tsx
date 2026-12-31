import { useState } from 'react'
import type { FormEvent } from 'react'

// Mirror of the backend YouTubeSearchResult contract (camelCase JSON), per
// api/PartyBox.Api/Contracts.cs and the ticket #37 handoff spec.
interface SearchResult {
  videoId: string
  title: string
  thumbnailUrl: string | null
  durationSeconds: number
  channel: string
}

// State machine per the ticket #37 verified design: idle -> (submit) ->
// emptyQuery | loading -> results | error.
type SearchState =
  | { kind: 'idle' }
  | { kind: 'emptyQuery' }
  | { kind: 'loading'; query: string }
  | { kind: 'results'; query: string; results: SearchResult[] }
  | { kind: 'error' }

// Seconds -> "m:ss", or "h:mm:ss" when there are whole hours (ticket #37:
// 212 -> "3:32", 5047 -> "1:24:07").
function formatDuration(totalSeconds: number): string {
  const hours = Math.floor(totalSeconds / 3600)
  const minutes = Math.floor((totalSeconds % 3600) / 60)
  const seconds = totalSeconds % 60
  const mm = hours > 0 ? String(minutes).padStart(2, '0') : String(minutes)
  const ss = String(seconds).padStart(2, '0')
  return hours > 0 ? `${hours}:${mm}:${ss}` : `${minutes}:${ss}`
}

export function SearchView() {
  const [query, setQuery] = useState('')
  const [state, setState] = useState<SearchState>({ kind: 'idle' })

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const trimmed = query.trim()
    if (trimmed === '') {
      setState({ kind: 'emptyQuery' })
      return
    }
    setState({ kind: 'loading', query: trimmed })
    // Relative path: the dev proxy (vite.config.ts) forwards /api to the
    // backend in dev, and production serves same-origin (ticket #18).
    fetch(`/api/v1/search?q=${encodeURIComponent(trimmed)}`)
      .then((response) => {
        // Any non-ok (including the backend's 502 when the yt-dlp seam
        // fails) reads as "search failed", never as results.
        if (!response.ok) {
          setState({ kind: 'error' })
          return null
        }
        return response.json() as Promise<SearchResult[]>
      })
      .then((results) => {
        if (results !== null) {
          setState({ kind: 'results', query: trimmed, results })
        }
      })
      .catch(() => {
        // Network failure (or a body that never parsed): same error state.
        setState({ kind: 'error' })
      })
  }

  return (
    <section className="search">
      <form
        className="search-form"
        aria-label="Song search"
        onSubmit={handleSubmit}
      >
        <input
          className="search-input"
          type="search"
          aria-label="Song name or artist"
          placeholder="Song name or artist"
          value={query}
          onChange={(event) => setQuery(event.target.value)}
        />
        <button className="search-button" type="submit">
          Search
        </button>
      </form>
      {state.kind === 'emptyQuery' && (
        <p className="search-state">type a song name to search!</p>
      )}
      {state.kind === 'loading' && (
        <p className="search-state">searching...</p>
      )}
      {state.kind === 'error' && (
        <p className="search-state">search failed - try again</p>
      )}
      {state.kind === 'results' && state.results.length === 0 && (
        <p className="search-state">no results - try another search</p>
      )}
      {state.kind === 'results' && state.results.length > 0 && (
        <ul className="search-results">
          {state.results.map((result) => (
            <li className="search-result" key={result.videoId}>
              {result.thumbnailUrl ? (
                <img
                  className="search-thumb"
                  src={result.thumbnailUrl}
                  alt={`${result.title} thumbnail`}
                />
              ) : (
                // Placeholder tile when the backend has no thumbnail URL.
                <div
                  className="search-thumb search-thumb-placeholder"
                  aria-hidden="true"
                />
              )}
              <div className="search-result-text">
                <p className="search-result-title">{result.title}</p>
                <p className="search-result-channel">{result.channel}</p>
              </div>
              <span className="search-result-duration">
                {formatDuration(result.durationSeconds)}
              </span>
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}
