import '@testing-library/jest-dom/vitest'
import { cleanup } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { setupServer } from 'msw/node'
import { afterAll, afterEach, beforeAll } from 'vitest'
import { front, geoArea, geoTree, story } from './fixtures'

export const server = setupServer(
  http.get('*/api/front', () => HttpResponse.json(front)),
  http.get('*/api/geo', () => HttpResponse.json(geoTree)),
  http.get('*/api/geo/:code', ({ params }) =>
    params.code === '154'
      ? HttpResponse.json(geoArea)
      : HttpResponse.json({ title: 'Unknown geo code', status: 404 }, { status: 404 }),
  ),
  http.get('*/api/stories/:id', ({ params }) =>
    params.id === story.id
      ? HttpResponse.json(story)
      : HttpResponse.json({ title: 'Story not found', status: 404 }, { status: 404 }),
  ),
  http.get('*/api/stories', () => HttpResponse.json({ items: [] })),
)

beforeAll(() => server.listen({ onUnhandledFrame: 'error' }))
afterEach(() => {
  cleanup()
  server.resetHandlers()
})
afterAll(() => server.close())
