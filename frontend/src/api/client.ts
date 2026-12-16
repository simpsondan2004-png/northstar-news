import createClient, { type Middleware } from 'openapi-fetch'
import type { paths } from './schema'
import type {
  FrontDto,
  GeoAreaDto,
  GeoNodeDto,
  OverviewDto,
  StoryDetailDto,
  StoryListDto,
} from './types'

/** The API's CSRF guard rejects any unsafe request without this header (see backend Auth/CsrfGuard.cs). */
export const CLIENT_HEADER = 'X-Northstar-Client'
const SAFE_METHODS = new Set(['GET', 'HEAD', 'OPTIONS', 'TRACE'])

/** A non-2xx API response. `title`/`detail` come from the server's ProblemDetails body when present. */
export class ApiError extends Error {
  readonly status: number
  readonly title: string
  readonly detail?: string

  constructor(status: number, title: string, detail?: string) {
    super(detail ? `${title}: ${detail}` : title)
    this.name = 'ApiError'
    this.status = status
    this.title = title
    this.detail = detail
  }

  static from(response: Response, body: unknown): ApiError {
    const problem = typeof body === 'object' && body !== null ? (body as { title?: unknown; detail?: unknown }) : {}
    const title = typeof problem.title === 'string' ? problem.title : response.statusText || `HTTP ${response.status}`
    const detail = typeof problem.detail === 'string' ? problem.detail : undefined
    return new ApiError(response.status, title, detail)
  }
}

export const csrfHeader: Middleware = {
  onRequest({ request }) {
    if (!SAFE_METHODS.has(request.method.toUpperCase())) request.headers.set(CLIENT_HEADER, '1')
    return request
  },
}

// The SPA is always served from the same origin as /api (Vite proxy in dev, reverse proxy in production).
// An absolute base keeps Request construction working outside the browser (tests).
const baseUrl = typeof window !== 'undefined' ? window.location.origin : 'http://localhost'

// Resolve fetch at call time (not at module load) so test mocks that patch globalThis.fetch apply.
export const client = createClient<paths>({ baseUrl, fetch: (request) => globalThis.fetch(request) })
client.use(csrfHeader)

type Result = { data?: unknown; error?: unknown; response: Response }

async function unwrap<T>(pending: Promise<Result>): Promise<T> {
  const { data, error, response } = await pending
  if (!response.ok || error !== undefined) throw ApiError.from(response, error)
  return data as T
}

export const api = {
  front: (signal?: AbortSignal) => unwrap<FrontDto>(client.GET('/api/front', { signal })),

  stories: (query: { q?: string; geo?: number; limit?: number }, signal?: AbortSignal) =>
    unwrap<StoryListDto>(
      client.GET('/api/stories', {
        params: { query: { q: query.q, geo: query.geo, limit: query.limit?.toString() } },
        signal,
      }),
    ),

  story: (id: string, signal?: AbortSignal) =>
    unwrap<StoryDetailDto>(client.GET('/api/stories/{id}', { params: { path: { id } }, signal })),

  overview: (id: string, signal?: AbortSignal) =>
    unwrap<OverviewDto>(client.POST('/api/stories/{id}/overview', { params: { path: { id } }, signal })),

  geoTree: (signal?: AbortSignal) => unwrap<GeoNodeDto[]>(client.GET('/api/geo', { signal })),

  geoArea: (code: number, signal?: AbortSignal) =>
    unwrap<GeoAreaDto>(client.GET('/api/geo/{code}', { params: { path: { code } }, signal })),
}

/** 400 (malformed id) and 404 both mean "there is nothing here" to a reader. */
export const isNotFound = (e: unknown) => e instanceof ApiError && (e.status === 404 || e.status === 400)
