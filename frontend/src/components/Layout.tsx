import { useEffect, useRef, type FormEvent } from 'react'
import { Link, Outlet, ScrollRestoration, useLocation, useNavigate, useSearchParams } from 'react-router'
import { useFront, useGeoTree } from '../api/queries'

/** M49 regions linked from the header, as in the Node app (Africa, Americas, Asia, Europe, Oceania). */
const NAV_REGIONS = [2, 19, 142, 150, 9]

function SearchForm() {
  const navigate = useNavigate()
  const [params] = useSearchParams()
  const q = params.get('q') ?? ''
  const onSubmit = (e: FormEvent<HTMLFormElement>) => {
    e.preventDefault()
    const value = String(new FormData(e.currentTarget).get('q') ?? '').trim()
    navigate(`/search?q=${encodeURIComponent(value)}`)
  }
  return (
    <form role="search" onSubmit={onSubmit}>
      <input
        key={q}
        name="q"
        defaultValue={q}
        maxLength={100}
        aria-label="Search headlines, summaries, publications and places"
        placeholder="Search"
      />
      <button type="submit">Search</button>
    </form>
  )
}

function RegionLinks() {
  const { data: roots } = useGeoTree()
  if (!roots) return null
  return (
    <>
      {NAV_REGIONS.map((code) => roots.find((r) => r.code === code))
        .filter((r) => r !== undefined)
        .map((r) => (
          <Link key={r.code} to={`/geo/${r.code}`}>
            {r.name}
          </Link>
        ))}
    </>
  )
}

function JustIn() {
  const { data } = useFront()
  const story = data?.justIn
  if (!story) return null
  return (
    <div className="tick">
      Just in: <Link to={`/story/${story.id}`}>{story.title}</Link>
    </div>
  )
}

export function Layout() {
  const { pathname, search } = useLocation()
  const main = useRef<HTMLElement>(null)
  const first = useRef(true)

  // Move focus to the new page on client-side navigation so screen readers announce it.
  useEffect(() => {
    if (first.current) {
      first.current = false
      return
    }
    main.current?.focus()
  }, [pathname, search])

  return (
    <div className="wrap">
      <a className="skip-link" href="#main">
        Skip to content
      </a>
      <header>
        <Link className="brand" to="/">
          NORTHSTAR
        </Link>
        <p>Understand the news. Compare the coverage. Find the evidence.</p>
        <nav aria-label="Main">
          <Link to="/">Front page</Link>
          <Link to="/world">World</Link>
          <RegionLinks />
          <Link to="/method">Method</Link>
          <SearchForm />
        </nav>
      </header>
      <JustIn />
      <main id="main" ref={main} tabIndex={-1}>
        <Outlet />
      </main>
      <footer>
        <small>
          Headlines and summaries belong to their publishers and link to the originals. Refreshed from feeds every 15
          minutes.
        </small>
      </footer>
      <ScrollRestoration />
    </div>
  )
}
