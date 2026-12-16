# Northstar frontend

React 19 + TypeScript SPA (Vite) for the Northstar API in `../backend`. It replaces the server-rendered pages of
`../Northstar/northstar.mjs` and keeps the same URLs and look. This first release is read-only; accounts, saved
stories and follows come later.

## Development

```sh
# 1. API (from ../backend): Postgres + the .NET app on http://localhost:5140
docker compose up -d
dotnet run --project src/Northstar.Api

# 2. SPA (from here)
npm install
npm run dev        # http://localhost:5173
```

The Vite dev server proxies `/api` to `http://localhost:5140` (override with `NORTHSTAR_API`), so the browser sees one
origin: cookies stay same-site and no CORS configuration is needed.

| Script | Purpose |
|---|---|
| `npm run dev` | Dev server with the `/api` proxy. |
| `npm run build` | Type-check and build to `dist/`. |
| `npm test` | Vitest + Testing Library, API mocked with MSW. |
| `npm run lint` | oxlint. |
| `npm run gen:api` | Regenerate `src/api/schema.d.ts` from the running API's OpenAPI document (Development only). Commit the result. |

`openapi-typescript` runs through `npx` rather than as a dev dependency because it still declares a TypeScript 5 peer.

## Structure

- `src/api/`: generated `schema.d.ts`; `client.ts` (openapi-fetch client, `ApiError`, the `X-Northstar-Client: 1`
  header the API's CSRF guard requires on every unsafe request); `queries.ts` (TanStack Query hooks);
  `types.ts` (DTO aliases, with .NET's `number | string` integers narrowed to `number`).
- `src/components/`: layout, story cards, story image with its credit (publisher feed images, or Wikimedia Commons attribution), AI comparison panel.
- `src/pages/`: `/`, `/story/:id`, `/world`, `/geo/:code`, `/search?q=`, `/method`.
- `src/styles.css`: ported from the Node app's `CSS` and `IMAGE_CSS`, plus a few additions at the end.

When an endpoint is added or changed, give it `.Produces<T>()` metadata in the backend so its response type appears in
the OpenAPI document, then run `npm run gen:api`.

## Production

The API sends `Content-Security-Policy: default-src 'none'` on every response, so it cannot serve the SPA itself. Serve
`dist/` from a reverse proxy (nginx, Caddy, ...) on the same origin as the API:

- `/api/*` goes to Kestrel, with `X-Forwarded-For` and `X-Forwarded-Proto`; set `Proxy__KnownProxies` on the API.
- Every other path serves `dist/`, falling back to `index.html` for client-side routes.
- Give the SPA its own CSP, for example
  `default-src 'self'; img-src 'self' https:; frame-ancestors 'none'`. Feed images are hotlinked from each publisher's
  own host, so `img-src` cannot be limited to Wikimedia hosts (`upload.wikimedia.org`, `thumb.wikimedia.org`) any more.
- Story images: `ImageDto.publisher` is set for a publisher's feed image (credited "Photograph: artist, via publisher",
  or "Image: publisher", linking to the source article) and null for a Wikimedia Commons image (artist, licence and
  Commons source). A story with no image, or whose image fails to load, shows a text-only card.
