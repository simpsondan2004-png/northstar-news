import type { ReactNode } from 'react'
import { Link } from 'react-router'
import { ApiError } from '../api/client'
import type { ImageDto, PlaceRef } from '../api/types'
import { formatTime } from '../lib'

export function TimeStamp({ value }: { value: string | null | undefined }) {
  return value ? <time dateTime={value}>{formatTime(value)}</time> : <>{formatTime(value)}</>
}

export function Section({
  heading,
  kicker,
  children,
  className,
}: {
  heading: ReactNode
  kicker?: ReactNode
  children: ReactNode
  className?: string
}) {
  return (
    <section className={className}>
      {kicker && <p className="eyebrow">{kicker}</p>}
      <h2>{heading}</h2>
      {children}
    </section>
  )
}

export function ExternalLink({ href, children }: { href: string | null | undefined; children: ReactNode }) {
  if (!href) return <>{children}</>
  return (
    <a href={href} target="_blank" rel="noopener noreferrer">
      {children}
    </a>
  )
}

export function PlaceLinks({ places, max = 4 }: { places: PlaceRef[]; max?: number }) {
  return (
    <>
      {places.slice(0, max).map((p, i) => (
        <span key={p.code}>
          {i > 0 && ', '}
          <Link to={`/geo/${p.code}`}>{p.name}</Link>
        </span>
      ))}
    </>
  )
}

/** Places as small outlined chips linking to their geo page. */
export function PlaceChips({ places, max = 3 }: { places: PlaceRef[]; max?: number }) {
  if (places.length === 0) return null
  return (
    <span className="chips">
      {places.slice(0, max).map((p) => (
        <Link key={p.code} className="chip" to={`/geo/${p.code}`}>
          {p.name}
        </Link>
      ))}
    </span>
  )
}

/** Wikimedia Commons image with the attribution its licence requires. Hidden if it fails to load. */
export function StoryImage({
  image,
  variant = 'story-image',
  linked = true,
}: {
  image: ImageDto | null
  variant?: 'story-image' | 'story-hero'
  /** Cards make the whole card a link to the story, so their image does not also link to Commons. */
  linked?: boolean
}) {
  if (!image) return <div className="image-placeholder">Photograph not available</div>
  const img = (
    <img
      className={variant}
      src={image.url}
      alt={image.title ?? ''}
      loading="lazy"
      referrerPolicy="no-referrer"
      onError={(e) => {
        const figure = e.currentTarget.closest('figure')
        if (figure) figure.style.display = 'none'
      }}
    />
  )
  return (
    <figure className={`${variant}-figure`}>
      {linked ? <ExternalLink href={image.source}>{img}</ExternalLink> : img}
      <figcaption>
        Photograph: {image.artist ?? 'unknown'}.{' '}
        {image.license && (
          <>
            {image.licenseUrl ? <ExternalLink href={image.licenseUrl}>{image.license}</ExternalLink> : image.license}.{' '}
          </>
        )}
        {image.source && <ExternalLink href={image.source}>Wikimedia Commons source</ExternalLink>}
      </figcaption>
    </figure>
  )
}

export function Loading({ label = 'Loading…' }: { label?: string }) {
  return (
    <div className="loading">
      <p role="status">{label}</p>
      <div className="skeleton-grid" aria-hidden="true">
        {[0, 1, 2].map((i) => (
          <div key={i} className="skeleton-card">
            <div className="skeleton skeleton-image" />
            <div className="skeleton skeleton-line" />
            <div className="skeleton skeleton-line short" />
          </div>
        ))}
      </div>
    </div>
  )
}

export function ErrorView({ error, retry }: { error: unknown; retry?: () => void }) {
  const message =
    error instanceof ApiError
      ? error.status === 429
        ? 'Too many requests. Wait a moment and try again.'
        : `The server answered: ${error.title}.`
      : 'Could not reach the Northstar API. Check your connection.'
  return (
    <div className="error panel" role="alert">
      <p>{message}</p>
      {retry && (
        <button type="button" onClick={retry}>
          Try again
        </button>
      )}
    </div>
  )
}
