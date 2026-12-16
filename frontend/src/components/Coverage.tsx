import type { LeanBucket, LeanCountDto } from '../api/types'
import { coverageLabel, leanClass } from '../lean'

const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`

/**
 * Segmented bar of how many distinct publications in each leaning cover a story. Colour is never the only signal:
 * the compact form carries a text summary, the full form a legend with counts, and both expose every count to
 * assistive technology.
 */
export function CoverageBar({ leans, size = 'compact' }: { leans: LeanCountDto[]; size?: 'compact' | 'full' }) {
  const present = leans.filter((l) => l.publications > 0)
  const total = present.reduce((sum, l) => sum + l.publications, 0)
  const unratedOnly = present.length > 0 && present.every((l) => l.lean === 'Unrated')
  const label = coverageLabel(present)

  const bar = (
    <div className={`coverage-bar${unratedOnly ? ' is-unrated' : ''}`} aria-hidden="true">
      {present.map((l) => (
        <span
          key={l.lean}
          className={`seg ${leanClass(l.lean)}`}
          style={{ flexGrow: l.publications }}
          title={`${l.lean}: ${l.publications}`}
        />
      ))}
    </div>
  )

  if (size === 'compact') {
    return (
      <div className="coverage coverage-compact" role="img" aria-label={label}>
        {bar}
        <span className="coverage-text">
          {total === 0
            ? 'No leaning data'
            : unratedOnly
              ? 'Leaning not rated'
              : present.map((l) => `${l.lean} ${l.publications}`).join(' · ')}
        </span>
      </div>
    )
  }

  return (
    <div className="coverage coverage-full">
      <div role="img" aria-label={label}>
        {bar}
      </div>
      {unratedOnly ? (
        <p className="coverage-note">Leaning not rated for these publications.</p>
      ) : (
        <ul className="coverage-legend">
          {present.map((l) => (
            <li key={l.lean}>
              <span className={`swatch ${leanClass(l.lean)}`} aria-hidden="true" />
              {l.lean} <strong>{l.publications}</strong>
              <span className="pct"> {Math.round((l.publications / total) * 100)}%</span>
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}

export function SourceCount({ count, large = false }: { count: number; large?: boolean }) {
  return (
    <span className={`source-count${large ? ' is-large' : ''}`}>{plural(count, 'publication', 'publications')}</span>
  )
}

export function LeanBadge({ lean }: { lean: LeanBucket }) {
  return (
    <span className={`lean-badge ${leanClass(lean)}`}>
      <span className="swatch" aria-hidden="true" />
      {lean}
    </span>
  )
}
