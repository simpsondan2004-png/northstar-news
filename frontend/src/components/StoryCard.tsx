import { Link } from 'react-router'
import type { FrontDto, StoryCard as Card } from '../api/types'
import { PlaceLinks, Section, StoryImage, TimeStamp } from './bits'

export function StoryCard({ story, big = false }: { story: Card; big?: boolean }) {
  return (
    <article className={big ? 'lead' : undefined}>
      <StoryImage image={story.image} />
      <h3>
        <Link to={`/story/${story.id}`}>{story.title}</Link>
      </h3>
      {big && <p>{story.summary}</p>}
      <small>
        <TimeStamp value={story.last} />. {story.publishers} {story.publishers === 1 ? 'publication' : 'publications'}
        . <PlaceLinks places={story.places} />
      </small>
    </article>
  )
}

export function StoryList({ stories, empty = 'Nothing retrieved here yet.' }: { stories: Card[]; empty?: string }) {
  if (stories.length === 0) return <p>{empty}</p>
  return (
    <>
      {stories.map((s) => (
        <StoryCard key={s.id} story={s} />
      ))}
    </>
  )
}

/** The front-page layout, shared by `/` and `/geo/:code`. */
export function FrontSections({ front }: { front: FrontDto }) {
  return (
    <>
      <div className="grid">
        <div>
          <Section heading="Lead stories">
            {front.lead.length === 0 ? (
              <p>Waiting for the first feed retrieval.</p>
            ) : (
              front.lead.map((s, i) => <StoryCard key={s.id} story={s} big={i === 0} />)
            )}
          </Section>
        </div>
        <div>
          <Section heading="Latest updates">
            <StoryList stories={front.latest} />
          </Section>
        </div>
      </div>
      <Section heading="Most covered">
        <div className="cols">
          <StoryList stories={front.mostCovered} empty="No story matched across publications yet." />
        </div>
      </Section>
      <Section heading="Limited coverage in our monitored feeds">
        <p>
          One monitored publication only. This is a count, not a finding that anyone suppressed or ignored a story,
          and matching can miss related reports.
        </p>
        <div className="cols">
          <StoryList stories={front.limitedCoverage} />
        </div>
      </Section>
    </>
  )
}
