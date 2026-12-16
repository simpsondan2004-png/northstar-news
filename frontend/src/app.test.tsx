import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'
import { ApiError, CLIENT_HEADER, api } from './api/client'
import { formatTime } from './lib'
import { story } from './test/fixtures'
import { renderAt } from './test/render'
import { server } from './test/setup'

describe('api client', () => {
  it('sends the client header on unsafe requests only', async () => {
    const seen: Record<string, string | null> = {}
    server.use(
      http.get('*/api/front', ({ request }) => {
        seen.get = request.headers.get(CLIENT_HEADER)
        return HttpResponse.json({ justIn: null, lead: [], latest: [], mostCovered: [], limitedCoverage: [] })
      }),
      http.post('*/api/stories/:id/overview', ({ request }) => {
        seen.post = request.headers.get(CLIENT_HEADER)
        return HttpResponse.json({ enabled: true, points: [] })
      }),
    )
    await api.front()
    await api.overview(story.id)
    expect(seen).toEqual({ get: null, post: '1' })
  })

  it('turns ProblemDetails into ApiError', async () => {
    server.use(
      http.post('*/api/stories/:id/overview', () =>
        HttpResponse.json({ title: 'Analysis failed', detail: 'model error', status: 502 }, { status: 502 }),
      ),
    )
    const error = await api.overview(story.id).catch((e: unknown) => e)
    expect(error).toBeInstanceOf(ApiError)
    expect(error).toMatchObject({ status: 502, title: 'Analysis failed', detail: 'model error' })
  })
})

describe('formatTime', () => {
  it('formats as UTC minutes and handles missing dates', () => {
    expect(formatTime('2026-12-13T16:45:03+01:00')).toBe('2026-12-13 15:45 UTC')
    expect(formatTime(null)).toBe('date not supplied')
  })
})

describe('front page', () => {
  it('renders the just-in banner, sections and region links', async () => {
    renderAt('/')
    expect(await screen.findByRole('heading', { name: 'Lead story one' })).toBeInTheDocument()
    expect(screen.getByText('Just in').closest('.tick')).toHaveTextContent('Just in story')
    expect(screen.getByText('No story matched across publications yet.')).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Lonely story' })).toBeInTheDocument()
    expect(await screen.findByRole('link', { name: 'Europe' })).toHaveAttribute('href', '/geo/150')
    expect(document.title).toBe('Front page | NORTHSTAR')
  })

  it('shows coverage by leaning on each card', async () => {
    renderAt('/')
    const lead = (await screen.findByRole('heading', { name: 'Lead story one' })).closest('article')!
    expect(within(lead).getByRole('img', { name: /leaning/ })).toHaveAccessibleName(
      'Coverage by publication leaning: 1 Left, 1 Centre, 1 Unrated.',
    )
    expect(within(lead).getByText('3 publications')).toBeInTheDocument()
    const unrated = screen.getByRole('heading', { name: 'Lead story two' }).closest('article')!
    expect(within(unrated).getByRole('img', { name: /leaning/ })).toHaveAccessibleName(
      'Coverage by publication leaning: leaning not rated for these publications.',
    )
  })

  it('marks the current section in the navigation', async () => {
    renderAt('/')
    const nav = screen.getByRole('navigation', { name: 'Main' })
    expect(within(nav).getByRole('link', { name: 'Front page' })).toHaveAttribute('aria-current', 'page')
    expect(within(nav).getByRole('link', { name: 'World' })).not.toHaveAttribute('aria-current')
  })

  it('shows an error with retry when the API is down', async () => {
    server.use(http.get('*/api/front', () => HttpResponse.error()))
    renderAt('/')
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not reach the Northstar API')
  })
})

describe('story page', () => {
  it('renders headlines, timeline history, leanings, wires and image credit', async () => {
    renderAt(`/story/${story.id}`)
    expect(await screen.findByRole('heading', { level: 1, name: story.title })).toBeInTheDocument()
    const headlines = screen.getByRole('heading', { name: 'Headlines side by side' }).closest('section')!
    expect(within(headlines).getByRole('link', { name: 'Blast rips through factory' })).toHaveAttribute('target', '_blank')
    expect(screen.getByText(/Earlier: Explosion reported/)).toBeInTheDocument()
    expect(screen.getByText(/Feed text mentions Reuters/)).toBeInTheDocument()
    expect(screen.getByText(/Photograph: Jane Doe/)).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'CC BY-SA 4.0' })).toBeInTheDocument()
    expect(screen.getByText('An original source has not been independently identified.')).toBeInTheDocument()
  })

  it('filters headlines by publication leaning', async () => {
    server.use(
      http.get('*/api/stories/:id', () =>
        HttpResponse.json({ ...story, items: [{ ...story.items[0], lean: 'Left' }, story.items[1]] }),
      ),
    )
    renderAt(`/story/${story.id}`)
    const headlines = (await screen.findByRole('heading', { name: 'Headlines side by side' })).closest('section')!
    const tabs = within(headlines).getByRole('group', { name: /Filter headlines/ })
    expect(within(tabs).getByRole('button', { name: /All/ })).toHaveAttribute('aria-pressed', 'true')
    await userEvent.click(within(tabs).getByRole('button', { name: /Left/ }))
    expect(within(tabs).getByRole('button', { name: /Left/ })).toHaveAttribute('aria-pressed', 'true')
    expect(within(headlines).getByRole('link', { name: 'Blast rips through factory' })).toBeInTheDocument()
    expect(within(headlines).queryByRole('link', { name: 'Factory explosion kills several' })).not.toBeInTheDocument()
  })

  it('hides lean filters when every headline shares one leaning', async () => {
    renderAt(`/story/${story.id}`)
    await screen.findByRole('heading', { name: 'Headlines side by side' })
    expect(screen.queryByRole('group', { name: /Filter headlines/ })).not.toBeInTheDocument()
  })

  it('explains a missing story', async () => {
    renderAt('/story/ffffffffffff')
    expect(await screen.findByRole('heading', { name: 'Story not found' })).toBeInTheDocument()
    expect(screen.getByText(/older than seven days/)).toBeInTheDocument()
  })
})

describe('framing comparison', () => {
  it('generates and shows points with source links', async () => {
    server.use(
      http.post('*/api/stories/:id/overview', () =>
        HttpResponse.json({
          enabled: true,
          points: [{ text: 'Paper A stresses casualties.', sources: [0], refs: [{ publisher: 'Paper A', url: 'https://a.example/1' }] }],
        }),
      ),
    )
    renderAt(`/story/${story.id}`)
    await userEvent.click(await screen.findByRole('button', { name: 'Generate AI comparison' }))
    const point = await screen.findByText(/Paper A stresses casualties/)
    expect(within(point).getByRole('link', { name: 'Paper A' })).toHaveAttribute('href', 'https://a.example/1')
    expect(screen.getByText(/AI-generated from headlines/)).toBeInTheDocument()
  })

  it('explains the hourly limit', async () => {
    server.use(
      http.post('*/api/stories/:id/overview', () =>
        HttpResponse.json({ title: 'Hourly analysis limit reached', status: 429 }, { status: 429 }),
      ),
    )
    renderAt(`/story/${story.id}`)
    await userEvent.click(await screen.findByRole('button', { name: 'Generate AI comparison' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('hourly analysis limit')
    expect(screen.getByRole('button', { name: 'Generate AI comparison' })).toBeInTheDocument()
  })

  it('says when the feature is off', async () => {
    server.use(http.get('*/api/stories/:id', () => HttpResponse.json({ ...story, overview: { enabled: false, points: null } })))
    renderAt(`/story/${story.id}`)
    expect(await screen.findByText('AI comparison is off on this server.')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Generate AI comparison' })).not.toBeInTheDocument()
  })
})

describe('search and geography', () => {
  it('searches from the header and passes q to the API', async () => {
    let q: string | null = null
    server.use(
      http.get('*/api/stories', ({ request }) => {
        q = new URL(request.url).searchParams.get('q')
        return HttpResponse.json({ items: [] })
      }),
    )
    const { router } = renderAt('/')
    await userEvent.type(screen.getByRole('textbox', { name: /Search headlines/ }), 'serbia{Enter}')
    expect(await screen.findByText('No matches in the last seven days. Try a shorter term.')).toBeInTheDocument()
    expect(q).toBe('serbia')
    expect(router.state.location.search).toBe('?q=serbia')
  })

  it('renders an area with breadcrumb, children and its front', async () => {
    renderAt('/geo/154')
    expect(await screen.findByRole('heading', { level: 1, name: 'Northern Europe' })).toBeInTheDocument()
    expect(screen.getByText(/\(M49 154\)/)).toBeInTheDocument()
    expect(screen.getByRole('list').querySelector('a')).toHaveAttribute('href', '/geo/826')
    expect(screen.getByRole('heading', { name: 'Lead story one' })).toBeInTheDocument()
  })

  it('reports an unknown area', async () => {
    renderAt('/geo/999')
    expect(await screen.findByRole('heading', { name: 'Place not found' })).toBeInTheDocument()
  })
})
