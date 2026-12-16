import { fireEvent, render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { MemoryRouter } from 'react-router'
import { describe, expect, it } from 'vitest'
import { StoryCard } from './components/StoryCard'
import { ApiError, CLIENT_HEADER, api } from './api/client'
import { formatTime } from './lib'
import { card, story } from './test/fixtures'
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

describe('story images', () => {
  const feedImage = {
    url: 'https://img.example/p.jpg',
    source: 'https://www.theguardian.com/world/a-story',
    title: null,
    artist: 'Bernat Armangué/AP',
    license: null,
    licenseUrl: null,
    publisher: 'The Guardian',
  }
  const withImage = (image: typeof feedImage | typeof story.image, summary = 'A summary.') => ({
    ...card('ccccccccccc1', 'Card headline'),
    summary,
    image,
  })
  const renderCard = (s: ReturnType<typeof withImage>, variant: 'lead' | 'tile' | 'row' = 'tile') =>
    render(
      <MemoryRouter>
        <StoryCard story={s} variant={variant} />
      </MemoryRouter>,
    )

  it('credits a feed image to the artist via the publisher, linking to the article', async () => {
    server.use(http.get('*/api/stories/:id', () => HttpResponse.json({ ...story, image: feedImage })))
    renderAt(`/story/${story.id}`)
    const caption = (await screen.findByRole('heading', { level: 1 })).parentElement!.querySelector('figcaption')!
    expect(caption).toHaveTextContent('Photograph: Bernat Armangué/AP, via The Guardian')
    expect(caption).not.toHaveTextContent(/unknown|wikimedia/i)
    expect(within(caption).getByRole('link', { name: 'The Guardian' })).toHaveAttribute('href', feedImage.source)
    // The hero has no alt text, so its link is named after the publisher.
    expect(screen.getByRole('link', { name: 'View the original article at The Guardian' })).toHaveAttribute(
      'href',
      feedImage.source,
    )
  })

  it('credits a feed image without an artist to the publisher alone', () => {
    const { container } = renderCard(withImage({ ...feedImage, artist: null }))
    const caption = container.querySelector('figcaption')!
    expect(caption).toHaveTextContent(/^Image: The Guardian$/)
    expect(caption).not.toHaveTextContent(/unknown|wikimedia/i)
    expect(within(caption).getByRole('link', { name: 'The Guardian' })).toHaveAttribute('href', feedImage.source)
  })

  it('keeps the Wikimedia caption for an image with no publisher', () => {
    const { container } = renderCard(withImage(story.image))
    const caption = container.querySelector('figcaption')!
    expect(caption).toHaveTextContent('Photograph: Jane Doe. CC BY-SA 4.0. Wikimedia Commons source')
    expect(within(caption).getByRole('link', { name: 'CC BY-SA 4.0' })).toBeInTheDocument()
    expect(within(caption).getByRole('link', { name: 'Wikimedia Commons source' })).toHaveAttribute('href', story.image!.source)
  })

  it('shows a card without an image as a text card with its summary and no placeholder', () => {
    const { container } = renderCard(withImage(null, 'The summary text.'))
    expect(container.querySelector('article')).toHaveClass('card-text')
    expect(screen.getByText('The summary text.')).toBeInTheDocument()
    expect(container.querySelector('img, figure')).toBeNull()
    expect(screen.queryByText(/not available/i)).not.toBeInTheDocument()
  })

  it('leaves row cards unchanged', () => {
    const { container } = renderCard(withImage(null), 'row')
    expect(container.querySelector('article')).not.toHaveClass('card-text')
    expect(screen.queryByText('A summary.')).not.toBeInTheDocument()
  })

  it('turns a card whose image fails to load into the text card', () => {
    const { container } = renderCard(withImage(feedImage))
    const article = container.querySelector('article')!
    expect(article).not.toHaveClass('card-text')
    fireEvent.error(container.querySelector('img')!)
    expect(article).toHaveClass('card-text')
    expect(container.querySelector('img, figure')).toBeNull()
    expect(screen.getByText('A summary.')).toBeInTheDocument()
  })

  it('removes the story page hero when its image fails to load', async () => {
    renderAt(`/story/${story.id}`)
    const img = await screen.findByAltText('Factory')
    fireEvent.error(img)
    expect(screen.queryByAltText('Factory')).not.toBeInTheDocument()
    expect(screen.queryByText(/Photograph:/)).not.toBeInTheDocument()
  })
})
