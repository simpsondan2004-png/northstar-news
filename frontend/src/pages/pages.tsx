import { Link, useParams, useSearchParams } from 'react-router'
import { isNotFound } from '../api/client'
import { useFront, useGeoArea, useGeoTree, useStories } from '../api/queries'
import type { GeoRef } from '../api/types'
import { ErrorView, Loading, Section } from '../components/bits'
import { useTitle } from '../lib'
import { FrontSections, StoryList } from '../components/StoryCard'

export function FrontPage() {
  useTitle('Front page')
  const query = useFront()
  if (query.isPending) return <Loading />
  if (query.isError) return <ErrorView error={query.error} retry={() => query.refetch()} />
  return <FrontSections front={query.data} />
}

function GeoList({ items }: { items: GeoRef[] }) {
  return (
    <ul className="cols geo-list">
      {items.map((g) => (
        <li key={g.code}>
          <Link to={`/geo/${g.code}`}>{g.name}</Link>
        </li>
      ))}
    </ul>
  )
}

const byName = (a: GeoRef, b: GeoRef) => a.name.localeCompare(b.name)

export function WorldPage() {
  useTitle('World')
  const query = useGeoTree()
  if (query.isPending) return <Loading />
  if (query.isError) return <ErrorView error={query.error} retry={() => query.refetch()} />
  return (
    <>
      <h1>World</h1>
      {query.data.length === 0 && <p>No UN M49 geography has been loaded on the server.</p>}
      {query.data.map((region) => (
        <Section key={region.code} heading={<Link to={`/geo/${region.code}`}>{region.name}</Link>}>
          <GeoList items={[...region.children].sort(byName)} />
        </Section>
      ))}
    </>
  )
}

function NotFound({ title }: { title: string }) {
  return <h1>{title}</h1>
}

export function GeoPage() {
  const { code: raw = '' } = useParams()
  const code = /^\d{1,4}$/.test(raw) ? Number(raw) : NaN
  return Number.isNaN(code) ? <NotFoundPage /> : <GeoArea code={code} />
}

function GeoArea({ code }: { code: number }) {
  const query = useGeoArea(code)
  useTitle(query.data?.area.name ?? (isNotFound(query.error) ? 'Not found' : undefined))
  if (query.isPending) return <Loading />
  if (isNotFound(query.error)) return <NotFound title="Place not found" />
  if (query.isError) return <ErrorView error={query.error} retry={() => query.refetch()} />
  const { area, chain, children, front } = query.data
  return (
    <>
      <p className="breadcrumb">
        {chain.map((g, i) => (
          <span key={g.code}>
            {i > 0 && ' / '}
            <Link to={`/geo/${g.code}`}>{g.name}</Link>
          </span>
        ))}{' '}
        (M49 {area.m49})
      </p>
      <h1>{area.name}</h1>
      {children.length > 0 && <GeoList items={[...children].sort(byName)} />}
      <FrontSections front={front} />
    </>
  )
}

export function SearchPage() {
  const [params] = useSearchParams()
  const q = (params.get('q') ?? '').trim().slice(0, 100)
  useTitle(q ? `Search: ${q}` : 'Search')
  const query = useStories({ q })

  return (
    <>
      <h1>{q ? <>Results for “{q}”</> : 'All recent stories'}</h1>
      {query.isPending ? (
        <Loading />
      ) : query.isError ? (
        <ErrorView error={query.error} retry={() => query.refetch()} />
      ) : (
        <StoryList stories={query.data.items} empty="No matches in the last seven days. Try a shorter term." />
      )}
    </>
  )
}

export function MethodPage() {
  useTitle('Method')
  return (
    <>
      <h1>Method, corrections and limits</h1>
      <p>
        Leaning describes a publication, not the framing of one article and not factual reliability. It never measures
        truth. Every publication is Unrated until an editor adds a rating and cites its source in the feeds file.
      </p>
      <p>
        Geography follows the UN M49 standard. Countries are matched by name in headlines and summaries, so mentions
        can be wrong or missed. A headline match is stronger than a summary mention.
      </p>
      <p>
        Story grouping compares headline words. It can merge distinct events or split one event. Coverage counts
        include only the monitored feeds.
      </p>
      <p>
        Headline changes seen in feeds are shown on each story. This version has no formal corrections desk; add a
        contact before publishing.
      </p>
    </>
  )
}

export function NotFoundPage() {
  useTitle('Not found')
  return (
    <>
      <h1>Page not found</h1>
      <p>
        <Link to="/">Go to the front page</Link>
      </p>
    </>
  )
}
