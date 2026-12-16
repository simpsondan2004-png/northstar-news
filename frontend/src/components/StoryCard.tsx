import { Link } from 'react-router'
import type { FrontDto, StoryCard as Card } from '../api/types'
import { PlaceChips, Section, StoryImage, TimeStamp } from './bits'
import { CoverageBar, SourceCount } from './Coverage'
import { useUsableImage } from './useUsableImage'

export type CardVariant = 'lead' | 'tile' | 'row'

/**
 * A story card. The headline link is stretched over the whole card (see `.card-link::after`), so the card is one
 * click target with one accessible link; place chips and the image credit sit above it and stay separately usable.
 * The `row` variant has no image, so it never needs a photo credit in a narrow column. A lead or tile card with no
 * image, or whose image fails to load, becomes the text-only `card-text` card.
 */
export function StoryCard({ story, variant = 'tile' }: { story: Card; variant?: CardVariant }) {
  const [image, onImageError] = useUsableImage(variant === 'row' ? null : story.image)
  const textOnly = variant !== 'row' && !image
  return (
    <article className={`card card-${variant}${textOnly ? ' card-text' : ''}`}>
      <StoryImage image={image} linked={false} onError={onImageError} />
      <div className="card-body">
        {variant === 'lead' && <p className="eyebrow">Top story</p>}
        <h3>
          <Link className="card-link" to={`/story/${story.id}`}>
            {story.title}
          </Link>
        </h3>
        {(variant === 'lead' || textOnly) && story.summary && <p className="card-summary">{story.summary}</p>}
        <CoverageBar leans={story.leans} />
        <div className="card-meta">
          <SourceCount count={story.publishers} />
          <TimeStamp value={story.last} />
          <PlaceChips places={story.places} max={variant === 'row' ? 2 : 3} />
        </div>
      </div>
    </article>
  )
}

export function StoryList({
  stories,
  empty = 'Nothing retrieved here yet.',
  variant = 'row',
}: {
  stories: Card[]
  empty?: string
  variant?: CardVariant
}) {
  if (stories.length === 0) return <p className="empty">{empty}</p>
  return (
    <>
      {stories.map((s) => (
        <StoryCard key={s.id} story={s} variant={variant} />
      ))}
    </>
  )
}

/** The front-page layout, shared by `/` and `/geo/:code`. */
export function FrontSections({ front }: { front: FrontDto }) {
  const [top, ...more] = front.lead
  return (
    <>
      <div className="front-grid">
        <Section heading="Lead stories" className="front-lead">
          {top ? (
            <>
              <StoryCard story={top} variant="lead" />
              {more.length > 0 && (
                <div className="tiles tiles-2">
                  {more.map((s) => (
                    <StoryCard key={s.id} story={s} variant="tile" />
                  ))}
                </div>
              )}
            </>
          ) : (
            <p className="empty">Waiting for the first feed retrieval.</p>
          )}
        </Section>
        <Section heading="Latest updates" className="front-latest">
          <div className="rows">
            <StoryList stories={front.latest} />
          </div>
        </Section>
      </div>
      <Section heading="Most covered" kicker="Reported by the most publications">
        <div className="tiles">
          <StoryList stories={front.mostCovered} variant="tile" empty="No story matched across publications yet." />
        </div>
      </Section>
      <Section heading="Limited coverage in our monitored feeds" kicker="One publication">
        <p className="callout">
          One monitored publication only. This is a count, not a finding that anyone suppressed or ignored a story,
          and matching can miss related reports.
        </p>
        <div className="tiles">
          <StoryList stories={front.limitedCoverage} variant="tile" />
        </div>
      </Section>
    </>
  )
}
