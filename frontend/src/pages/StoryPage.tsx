import { Link, useParams } from 'react-router'
import { isNotFound } from '../api/client'
import { useStory } from '../api/queries'
import type { StoryDetailDto, StoryItemDto } from '../api/types'
import { ErrorView, ExternalLink, Loading, Section, StoryImage, TimeStamp } from '../components/bits'
import { useTitle } from '../lib'
import { OverviewPanel } from '../components/OverviewPanel'

function SourceList({ items }: { items: StoryItemDto[] }) {
  return (
    <ul>
      {items.map((a) => (
        <li key={a.url}>
          <ExternalLink href={a.url}>{a.title}</ExternalLink>
          <br />
          <small>
            {a.publisher}. {a.feedType}. Published <TimeStamp value={a.published} />. Accessed{' '}
            <TimeStamp value={a.retrieved} />.
            <br />
            {a.url}
          </small>
        </li>
      ))}
    </ul>
  )
}

function Story({ story }: { story: StoryDetailDto }) {
  return (
    <>
      <h1>{story.title}</h1>
      <StoryImage image={story.image} variant="story-hero" />
      {story.summary && <p className="stand">{story.summary}</p>}
      <p>Facts here have not been independently verified. Stories are grouped automatically by headline similarity.</p>

      <Section heading="Headlines side by side">
        <div className="cols">
          {story.items.map((a) => (
            <article key={a.url}>
              <small>{a.publisher}</small>
              <h3>
                <ExternalLink href={a.url}>{a.title}</ExternalLink>
              </h3>
              <p>{a.summary}</p>
            </article>
          ))}
        </div>
      </Section>

      <Section heading="Framing comparison">
        <OverviewPanel story={story} />
      </Section>

      <Section heading="Timeline">
        <ul>
          {story.items.map((a) => (
            <li key={a.url}>
              <TimeStamp value={a.published} />: {a.publisher}
              {a.history.map((h, i) => (
                <span key={i}>
                  <br />
                  <small>
                    Headline changed <TimeStamp value={h.until} />. Earlier: {h.title}
                  </small>
                </span>
              ))}
            </li>
          ))}
        </ul>
      </Section>

      <Section heading="Coverage by publication leaning">
        {story.leans.map((g) => (
          <details key={g.lean}>
            <summary>
              {g.lean}: {g.publications}{' '}
              <meter max={story.publishers} value={g.publications} aria-label={`${g.lean} publications`} />
            </summary>
            <ul>
              {g.items.map((a) => (
                <li key={a.url}>
                  {a.publisher}
                  {a.leanSource && ` (rating source: ${a.leanSource})`}:{' '}
                  <ExternalLink href={a.url}>{a.title}</ExternalLink>
                </li>
              ))}
            </ul>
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
          <p>An original source has not been independently identified.</p>
        )}
        <h3>Secondary and institutional reporting</h3>
        <SourceList items={story.otherSources} />
        {story.wires.length ? (
          <p>
            Feed text mentions {story.wires.join(', ')}. Reports sharing a wire origin are not independent
            confirmation.
          </p>
        ) : (
          <p>Shared wire origin: not determined from feed data.</p>
        )}
      </Section>
    </>
  )
}

export function StoryPage() {
  const { id = '' } = useParams()
  const query = useStory(id)
  useTitle(query.data?.title ?? (isNotFound(query.error) ? 'Not found' : undefined))

  if (query.isPending) return <Loading />
  if (isNotFound(query.error))
    return (
      <>
        <h1>Story not found</h1>
        <p>
          It may be older than seven days. Try <Link to="/search">search</Link>.
        </p>
      </>
    )
  if (query.isError) return <ErrorView error={query.error} retry={() => query.refetch()} />
  return <Story story={query.data} />
}
