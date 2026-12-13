import type { ReactNode } from 'react'
import { Link } from 'react-router'
import { ApiError } from '../api/client'
import type { ImageDto, PlaceRef } from '../api/types'
import { formatTime } from '../lib'

export function TimeStamp({ value }: { value: string | null | undefined }) {
  return value ? <time dateTime={value}>{formatTime(value)}</time> : <>{formatTime(value)}</>
}

export function Section({ heading, children }: { heading: ReactNode; children: ReactNode }) {
  return (
    <section>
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

/** Wikimedia Commons image with the attribution its licence requires. Hidden if it fails to load. */
export function StoryImage({ image, variant = 'story-image' }: { image: ImageDto | null; variant?: 'story-image' | 'story-hero' }) {
  if (!image) return <div className="image-placeholder">Photograph not available</div>
  return (
    <figure className={`${variant}-figure`}>
      <ExternalLink href={image.source}>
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
      </ExternalLink>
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
    <p className="loading" role="status">
      {label}
    </p>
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
    <div className="error" role="alert">
      <p>{message}</p>
      {retry && (
        <button type="button" onClick={retry}>
          Try again
        </button>
      )}
    </div>
  )
}
