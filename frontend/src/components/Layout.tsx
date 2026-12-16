import { useEffect, useRef, type FormEvent } from 'react'
import { Link, NavLink, Outlet, ScrollRestoration, useLocation, useNavigate, useSearchParams } from 'react-router'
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
    <form role="search" className="search" onSubmit={onSubmit}>
      <span className="search-field">
        <svg className="search-icon" viewBox="0 0 20 20" width="16" height="16" aria-hidden="true" focusable="false">
          <circle cx="8.5" cy="8.5" r="5.5" fill="none" stroke="currentColor" strokeWidth="2" />
          <path d="M13 13l4.5 4.5" stroke="currentColor" strokeWidth="2" strokeLinecap="round" />
        </svg>
        <input
        key={q}
        name="q"
        defaultValue={q}
        maxLength={100}
        aria-label="Search headlines, summaries, publications and places"
          placeholder="Search stories, publications, places"
        />
      </span>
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
          <NavLink key={r.code} to={`/geo/${r.code}`}>
            {r.name}
          </NavLink>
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
      <span className="tick-label">
        <span className="pulse" aria-hidden="true" />
        Just in
      </span>
      <Link to={`/story/${story.id}`}>{story.title}</Link>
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
    <>
      <a className="skip-link" href="#main">
        Skip to content
      </a>
      <header className="site-header">
        <div className="wrap masthead">
          <div className="brand-block">
            <Link className="brand" to="/">
              NORTHSTAR
            </Link>
            <p className="tagline">Understand the news. Compare the coverage. Find the evidence.</p>
          </div>
          <SearchForm />
        </div>
        <nav className="wrap section-nav" aria-label="Main">
          <NavLink to="/" end>
            Front page
          </NavLink>
          <NavLink to="/world">World</NavLink>
          <RegionLinks />
          <NavLink to="/method">Method</NavLink>
        </nav>
      </header>
      <div className="wrap">
        <JustIn />
        <main id="main" ref={main} tabIndex={-1}>
          <Outlet />
        </main>
      </div>
      <footer className="site-footer">
        <div className="wrap footer-inner">
          <small>
            Headlines and summaries belong to their publishers and link to the originals. Refreshed from feeds every 15
            minutes.
          </small>
          <Link to="/method">Method and limits</Link>
        </div>
      </footer>
      <ScrollRestoration />
    </>
  )
}
