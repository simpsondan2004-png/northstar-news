import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useEffect, useRef, useState } from 'react'
import { ApiError, api } from '../api/client'
import { keys } from '../api/queries'
import type { OverviewDto, StoryDetailDto } from '../api/types'
import { ExternalLink } from './bits'

function errorMessage(error: unknown): string {
  if (error instanceof DOMException && error.name === 'AbortError') return 'Cancelled.'
  if (error instanceof ApiError) {
    switch (error.status) {
      case 429:
        return 'The hourly analysis limit has been reached. Try again later.'
      case 502:
        return `Analysis failed${error.detail ? `: ${error.detail}` : '.'}`
      case 503:
        return 'AI comparison is not configured on this server.'
      case 404:
        return 'This story is no longer available.'
    }
    return `Analysis failed: ${error.title}.`
  }
  return 'Analysis failed: could not reach the server.'
}

/**
 * The Claude framing comparison. The request can run for minutes (the server allows up to ~9), so it shows progress
 * and can be cancelled. Leaving the page does not cancel it: the result still lands in the story's cache.
 */
export function OverviewPanel({ story }: { story: StoryDetailDto }) {
  const queryClient = useQueryClient()
  const controller = useRef<AbortController | null>(null)
  const [startedAt, setStartedAt] = useState(0)
  const [now, setNow] = useState(0)

  const mutation = useMutation({
    onMutate: () => {
      const t = Date.now()
      setStartedAt(t)
      setNow(t)
    },
    mutationFn: () => {
      controller.current = new AbortController()
      return api.overview(story.id, controller.current.signal)
    },
    onSuccess: (overview: OverviewDto) =>
      queryClient.setQueryData<StoryDetailDto>(keys.story(story.id), (s) => (s ? { ...s, overview } : s)),
  })

  useEffect(() => {
    if (!mutation.isPending) return
    const timer = setInterval(() => setNow(Date.now()), 1000)
    return () => clearInterval(timer)
  }, [mutation.isPending])
  const elapsed = Math.max(0, Math.floor((now - startedAt) / 1000))

  const points = story.overview.points
  if (points) {
    return (
      <>
        <ul className="overview">
          {points.map((p, i) => (
            <li key={i}>
              {p.text}{' '}
              <span className="chips">
                {p.refs.map((r, j) => (
                  <span key={j} className="chip">
                    <ExternalLink href={r.url}>{r.publisher}</ExternalLink>
                  </span>
                ))}
              </span>
            </li>
          ))}
        </ul>
        <p className="note">
          <small>
            AI-generated from headlines and feed summaries only, not full articles. Not human reviewed. Check the
            linked sources.
          </small>
        </p>
      </>
    )
  }

  const disabled =
    !story.overview.enabled || (mutation.error instanceof ApiError && mutation.error.status === 503)
  if (disabled) return <p>AI comparison is off on this server.</p>

  if (mutation.isPending) {
    return (
      <div className="overview-pending" role="status">
        <p>
          Comparing how publications frame this story… {elapsed}s. This can take a few minutes.
        </p>
        <button type="button" className="secondary" onClick={() => controller.current?.abort()}>
          Cancel
        </button>
      </div>
    )
  }

  return (
    <>
      {mutation.isError && (
        <p className="error" role="alert">
          {errorMessage(mutation.error)}
        </p>
      )}
      <button type="button" onClick={() => mutation.mutate()}>
        Generate AI comparison
      </button>
    </>
  )
}
