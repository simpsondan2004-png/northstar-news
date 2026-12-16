import { useState } from 'react'
import { Link, useParams } from 'react-router'
import { isNotFound } from '../api/client'
import { useStory } from '../api/queries'
import type { LeanBucket, StoryDetailDto, StoryItemDto } from '../api/types'
import { ErrorView, ExternalLink, Loading, PlaceChips, Section, StoryImage, TimeStamp } from '../components/bits'
import { CoverageBar, LeanBadge, SourceCount } from '../components/Coverage'
import { LEAN_ORDER, leanClass } from '../lean'
import { OverviewPanel } from '../components/OverviewPanel'
import { useTitle } from '../lib'
import { useUsableImage } from '../components/useUsableImage'

function SourceList({ items }: { items: StoryItemDto[] }) {
  return (
    <ul className="source-list">
      {items.map((a) => (
        <li key={a.url}>
          <p className="eyebrow">
            {a.publisher} · {a.feedType}
          </p>
          <ExternalLink href={a.url}>{a.title}</ExternalLink>
          <small>
            Published <TimeStamp value={a.published} />. Accessed <TimeStamp value={a.retrieved} />.
          </small>
          <small className="url">{a.url}</small>
        </li>
      ))}
    </ul>
  )
}

/** Lean groups present in the items, in the server's order. */
function leanGroups(items: StoryItemDto[]): LeanBucket[] {
  const present = new Set(items.map((i) => i.lean))
  return LEAN_ORDER.filter((l) => present.has(l))
}

function Headlines({ items }: { items: StoryItemDto[] }) {
  const groups = leanGroups(items)
  const [filter, setFilter] = useState<LeanBucket | null>(null)
  const active = filter && groups.includes(filter) ? filter : null
  const shown = [...items]
    .sort((a, b) => groups.indexOf(a.lean) - groups.indexOf(b.lean))
    .filter((a) => active === null || a.lean === active)

  return (
    <>
      {groups.length > 1 && (
        <div className="filter-tabs" role="group" aria-label="Filter headlines by publication leaning">
          {[null, ...groups].map((g) => (
            <button
              key={g ?? 'all'}
              type="button"
              className="tab"
              aria-pressed={active === g}
              onClick={() => setFilter(g)}
            >
              {g ?? 'All'}
              <span className="tab-count">{g === null ? items.length : items.filter((i) => i.lean === g).length}</span>
            </button>
          ))}
        </div>
      )}
      <div className="tiles">
        {shown.map((a) => (
          <article key={a.url} className={`headline-card ${leanClass(a.lean)}`}>
            <div className="headline-meta">
              <span className="publisher">{a.publisher}</span>
              <LeanBadge lean={a.lean} />
            </div>
            <h3>
              <ExternalLink href={a.url}>{a.title}</ExternalLink>
            </h3>
            {a.summary && <p>{a.summary}</p>}
          </article>
        ))}
      </div>
    </>
  )
}

function CoverageAside({ story }: { story: StoryDetailDto }) {
  return (
    <aside className="story-aside panel" aria-labelledby="coverage-details">
      <h2 id="coverage-details">Coverage details</h2>
      <SourceCount count={story.publishers} large />
      <CoverageBar leans={story.leans} size="full" />
      <dl className="facts">
        <div>
          <dt>First seen</dt>
          <dd>
            <TimeStamp value={story.first} />
          </dd>
        </div>
        <div>
          <dt>Last updated</dt>
          <dd>
            <TimeStamp value={story.last} />
          </dd>
        </div>
      </dl>
      {story.places.length > 0 && (
        <div className="aside-places">
          <p className="eyebrow">Places</p>
          <PlaceChips places={story.places} max={8} />
        </div>
      )}
      <p className="aside-note">
        <small>
          Leaning describes the publication, not this article. <Link to="/method">Method and limits</Link>
        </small>
      </p>
    </aside>
  )
}

function Story({ story }: { story: StoryDetailDto }) {
  const [image, onImageError] = useUsableImage(story.image)
  return (
    <div className="story-layout">
      <div className="story-head">
        <p className="eyebrow">
          Updated <TimeStamp value={story.last} />
        </p>
        <h1>{story.title}</h1>
        <StoryImage image={image} variant="story-hero" onError={onImageError} />
        {story.summary && <p className="stand">{story.summary}</p>}
        <p className="note">
          Facts here have not been independently verified. Stories are grouped automatically by headline similarity.
        </p>
      </div>

      <CoverageAside story={story} />

      <div className="story-body">
        <Section heading="Headlines side by side" kicker="How each publication put it">
          <Headlines items={story.items} />
        </Section>

        <Section heading="Framing comparison" className="panel panel-ai" kicker="AI comparison">
          <OverviewPanel story={story} />
        </Section>

        <Section heading="Timeline">
          <ol className="timeline">
            {story.items.map((a) => (
              <li key={a.url}>
                <span className="timeline-time">
                  <TimeStamp value={a.published} />
                </span>
                <span className="timeline-what">{a.publisher}</span>
                {a.history.map((h, i) => (
                  <small key={i} className="revision">
                    Headline changed <TimeStamp value={h.until} />. Earlier: {h.title}
                  </small>
                ))}
              </li>
            ))}
          </ol>
        </Section>

        <Section heading="Coverage by publication leaning">
          {story.leans.map((g) => (
            <details key={g.lean} className={`lean-group ${leanClass(g.lean)}`}>
              <summary>
                <span className="swatch" aria-hidden="true" />
                <span className="lean-name">{g.lean}</span>
                <span className="mini-bar" aria-hidden="true">
                  <span style={{ width: `${story.publishers ? (g.publications / story.publishers) * 100 : 0}%` }} />
                </span>
                <span className="count">{g.publications}</span>
              </summary>
              {g.items.length > 0 ? (
                <ul>
                  {g.items.map((a) => (
                    <li key={a.url}>
                      {a.publisher}
                      {a.leanSource && ` (rating source: ${a.leanSource})`}:{' '}
                      <ExternalLink href={a.url}>{a.title}</ExternalLink>
                    </li>
                  ))}
                </ul>
              ) : (
                <p className="empty-inline">No monitored publication in this group covered the story.</p>
              )}
            </details>
          ))}
          <p>
            <small>
              {story.publishers} publications. <Link to="/method">Method and limits</Link>
            </small>
          </p>
        </Section>

        <Section heading="Original sources and references">
          <h3>Primary sources</h3>
          {story.primarySources.length ? (
            <SourceList items={story.primarySources} />
          ) : (
            <p className="empty">An original source has not been independently identified.</p>
          )}
          <h3>Secondary and institutional reporting</h3>
          <SourceList items={story.otherSources} />
          {story.wires.length ? (
            <p className="callout">
              Feed text mentions {story.wires.join(', ')}. Reports sharing a wire origin are not independent
              confirmation.
            </p>
          ) : (
            <p className="note">Shared wire origin: not determined from feed data.</p>
          )}
        </Section>
      </div>
    </div>
  )
}

export function StoryPage() {
  const { id = '' } = useParams()
  const query = useStory(id)
  useTitle(query.data?.title ?? (isNotFound(query.error) ? 'Not found' : undefined))

  if (query.isPending) return <Loading />
  if (isNotFound(query.error))
    return (
      <div className="panel empty-page">
        <h1>Story not found</h1>
        <p>
          It may be older than seven days. Try <Link to="/search">search</Link>.
        </p>
      </div>
    )
  if (query.isError) return <ErrorView error={query.error} retry={() => query.refetch()} />
  return <Story story={query.data} />
}
