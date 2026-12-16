# Northstar API

ASP.NET Core 10 (minimal APIs) with PostgreSQL 17 and ASP.NET Core Identity. It is the JSON backend for Northstar, a news-framing reader.

## 1. Overview

The API does the following:

- **Ingests** RSS, Atom and RDF feeds every 15 minutes (the first run happens at startup). Articles are upserted by URL, and headline changes are kept as history.
- **Clusters** articles into stories (72-hour window, headline-word overlap). Articles expire after 7 days.
- **Geography**: matches stories to UN M49 regions and countries, so the API can filter by place.
- **Images**: shows the publisher's own image from the RSS feed, with credit. The image is hot-linked, never copied or stored. These images are the publishers' copyright, so check each publisher's terms before a public launch. The Wikimedia Commons headline search still exists but is off by default (`Wikimedia:SearchEnabled`).
- **Comparison** (optional): asks Claude to compare how publishers frame a story. See [AI comparison](#ai-comparison-story-overview).
- **Reader accounts**: registration and login, saved stories, followed places, and a feed of stories in followed places.

This backend replaces the backend logic in `../Northstar/northstar.mjs`. That Node app keeps running, unchanged, until the new SPA exists. Nothing here changes the Node app.

## 2. Prerequisites

- **.NET SDK 10**. The version is pinned in `global.json` (`10.0.405`, `rollForward: latestFeature`).
- **Docker** for the dev PostgreSQL container and for the integration tests (Testcontainers).

## 3. Development quick start

Run these from `backend/`:

```sh
docker compose up -d          # PostgreSQL 17 on localhost:5432 (dev only)
dotnet tool restore           # installs dotnet-ef (.config/dotnet-tools.json)
dotnet run --project src/Northstar.Api
```

- On startup the app applies migrations and seeds `geo_areas` (from `seed/m49.csv`) and `feeds` (from `seed/feeds.json`). This is controlled by `Database:MigrateOnStartup` (default `true`). Seeding only inserts rows that are missing (geo areas by code, feeds by name); it never updates existing rows. A feed's `lean` must be `Left`, `Centre-left`, `Centre`, `Centre-right`, `Right` or `null` (not rated); any other value in a newly seeded feed stops startup with an error naming the feed.
- The default `http` launch profile listens on `http://localhost:5140`. `Development` mode is set there, which enables `AllowedHosts=*`, HTTP-friendly cookies, the console email logger and the OpenAPI document.
- **OpenAPI** is served in Development only, at `http://localhost:5140/openapi/v1.json`. Generate the SPA client from that document.
- **Tests**: `dotnet test` from `backend/` (uses `Northstar.sln`). Testcontainers starts a PostgreSQL container, so Docker must be running.
- **Migrations**: after changing the model, run `dotnet ef migrations add <Name> --project src/Northstar.Api`. Migrations are applied automatically on startup.

To enable the Claude overview locally, set a key with user-secrets (see [Configuration](#5-configuration-reference)).

### Running everything with Aspire

`src/Northstar.AppHost` starts the whole dev stack and opens the Aspire dashboard (logs, traces, metrics, resource health):

```sh
dotnet run --project src/Northstar.AppHost                       # https dashboard (needs a trusted dev cert)
dotnet run --project src/Northstar.AppHost --launch-profile http # plain-http dashboard
```

- **postgres**: PostgreSQL 17 in a persistent container with the `northstar-aspire-pgdata` volume. It is separate from the `docker compose` database, so it starts empty and the API seeds it. Aspire generates the password and stores it in the AppHost's user-secrets. The container keeps running after the AppHost stops; remove it from Docker when you no longer need it.
- **dbgate**: the [DbGate](https://dbgate.org) database browser, already connected to the postgres resource. Open it from its URL in the dashboard.
- **api**: `Northstar.Api` on `http://localhost:5140`. It starts once the database is ready, and Aspire injects `ConnectionStrings__northstar`, which overrides the value in `appsettings.Development.json`. It still runs in Development, so its own user-secrets (such as `Anthropic:ApiKey`) apply.
- **frontend**: the Vite dev server in `../frontend`. Aspire runs `npm install` and points the `/api` proxy at the API through `NORTHSTAR_API`. Its URL is shown in the dashboard.

`src/Northstar.ServiceDefaults` adds OpenTelemetry (ASP.NET Core, HttpClient, runtime and Npgsql spans) plus `/health` and `/alive` endpoints (Development only). Telemetry is exported only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, which Aspire does. The template's standard HTTP resilience handler is left out on purpose, because the feed, Wikimedia and Anthropic clients enforce their own timeouts and retries.

## 4. One-time import of the Node JSON data

The Node app stores state in `../Northstar/northstar-data.json` (articles) and `../Northstar/northstar-images.json` (image cache). Import them once into PostgreSQL:

```sh
dotnet run --project src/Northstar.Api -- import --articles ../Northstar/northstar-data.json --images ../Northstar/northstar-images.json
```

- Flags: `--articles <path>` and `--images <path>`. Give one or both. Unknown arguments, a missing argument value, or a missing file exit with code **2**.
- The process runs migrations and seeding first, then the import, then a full story rebuild. It does not start the background ingest.
- **Idempotent**: articles whose URL already exists and image entries whose hash already exists are skipped. Re-running is safe.
- **Bad entries are skipped and counted**: article pairs that are not `[string, object]`, that have a non-HTTP(S) URL or an empty title, and image keys that are not 64-character hex. The log reports how many were skipped.
- Publishers in the articles file that are not in `feeds.json` get a placeholder feed row (`enabled = false`, URL `about:blank`). This keeps history attributable.
- **Lock**: the import takes the same ingest advisory lock as the background ingest. If an ingest run holds it, the import prints "An ingest run holds the lock; try again when it finishes." and exits with code **1**. Exit code 1 is also used for JSON, I/O or invalid-state errors.
- Images from the import are used only while they are fresh (30 days). Stale entries are kept but are not linked to stories.

## 5. Configuration reference

Configuration comes from `appsettings.json`, then `appsettings.{Environment}.json`, user-secrets (dev), and environment variables. Use `Section__Key` for environment variables (for example `Anthropic__ApiKey`). Arrays use `Section__0`, `Section__1`, and so on.

**Secrets** (`ConnectionStrings:Northstar` with real credentials, `Anthropic:ApiKey`) must never go in source-controlled files. In development, the project already has a `UserSecretsId`; just run `dotnet user-secrets set Anthropic:ApiKey <key> --project src/Northstar.Api`. In production, use environment variables or your secret store.

Defaults are the code defaults. "Dev" means `appsettings.Development.json` or `ASPNETCORE_ENVIRONMENT=Development`.

| Key | Default | Purpose |
|---|---|---|
| `ConnectionStrings:Northstar` | empty (startup fails if empty) | PostgreSQL connection string. Dev value is in `appsettings.Development.json`. |
| `Database:MigrateOnStartup` | `true` | Apply migrations and seeding at startup (always on for `import`). |
| `Ingest:Enabled` | `true` | Run the background feed ingest in this process. |
| `Ingest:IntervalMinutes` | `15` | Minutes between ingest runs (minimum 1). A run also starts at process start. |
| `Seed:FeedsFile` | unset (uses `seed/feeds.json`) | Path to a feeds seed file. Relative paths resolve against the content root. |
| `Seed:M49File` | unset (uses `seed/m49.csv`) | Path to the M49 geography CSV. |
| `Wikimedia:SearchEnabled` | `false` | Turns on the Commons headline search (cached 30 days). When off, no Commons request is made, no contact warning is logged, and cached Commons images are not linked to stories. When on, stories that already have a feed image are skipped. |
| `Wikimedia:Contact` | empty | Contact URL or email for the Wikimedia User-Agent. **Required outside Development**: without it, image enrichment is disabled. |
| `Wikimedia:RequestDelayMs` | `1000` | Delay between Commons requests in one enrichment run. |
| `Wikimedia:BudgetSeconds` | `120` | Time budget per enrichment run. |
| `Anthropic:ApiKey` | empty | Secret. Empty disables the overview feature (endpoint returns 503). Never logged. |
| `Anthropic:Model` | `claude-sonnet-5-5` | Model for overviews. Must support the server-side-fallback beta. |
| `Anthropic:MaxTokens` | `16000` | Output limit. Adaptive thinking counts toward it, so keep it generous. |
| `Anthropic:AttemptTimeoutSeconds` | `180` | SDK timeout per attempt. The SDK retries 2 times; the app adds no retry loop. |
| `Anthropic:TimeoutSeconds` | `(2 + 1) x AttemptTimeoutSeconds` = `540` | Overall budget for one model call. |
| `Anthropic:Effort` | empty (model default) | Optional `low`, `medium`, `high`, `xhigh` or `max`. Any other value stops startup. |
| `Anthropic:HourlyLimit` | `30` | Global model calls per rolling hour, counted with the database clock. Caps total cost. |
| `RateLimits:OverviewPerHour` | `30` | Overview calls per client IP per hour. |
| `RateLimits:AuthStrictPerMinute` | `10` | Per IP: login, register, forgotPassword, resetPassword, resendConfirmationEmail. |
| `RateLimits:AuthLoosePerMinute` | `60` | Per IP: other `/api/auth` routes. |
| `RateLimits:MePerMinute` | `60` | Per user: unsafe requests to `/api/me`. |
| `Auth:RequireConfirmedEmail` | `true` outside Dev, `false` in Dev | Block sign-in until the email is confirmed. Outside Development, startup fails while this is on and only `LoggingEmailSender` is registered. See [deployment](#7-deployment-checklist-production). |
| `Auth:RequireHttps` | `true` outside Dev, `false` in Dev | `/api/auth/*` answers 400 over plain HTTP. Judged after forwarded headers. |
| `Auth:CookieSameSite` | `Lax` | `Lax`, `Strict` or `None`. `None` forces the cookie to `Secure`. |
| `Auth:SecurityStampValidationMinutes` | `5` | How often cookie sessions re-check the security stamp. |
| `App:PublicBaseUrl` | empty (dev: `http://localhost:5140`) | Origin used for confirmation and reset links. Never the request Host. Outside Development it must be an absolute http(s) URL or startup fails. |
| `Proxy:KnownProxies` | `[]` | IP addresses of reverse proxies whose `X-Forwarded-For`/`X-Forwarded-Proto` are trusted. |
| `Proxy:KnownNetworks` | `[]` | CIDR ranges of trusted proxies. |
| `Cors:Origins` | `[]` | Exact origins allowed to call the API with credentials (`https://app.example.com`). No `*`, path or trailing slash. Empty means no CORS. |
| `AllowedHosts` | `localhost` (dev: `*`) | Standard host filtering. Set your public host in production. Outside Development, startup fails if it is empty, `*` or `localhost` (unless `Startup:AllowAnyHost=true`). |
| `Startup:AllowAnyHost` | `false` | Production only: knowingly waive the `AllowedHosts` startup check. |
| `Startup:SkipPublicBaseUrlCheck` | `false` | Production only: knowingly waive the `App:PublicBaseUrl` startup check. |
| `ASPNETCORE_ENVIRONMENT` | `Production` unless set | `Development` relaxes the defaults above and enables OpenAPI and dev email logging. |

## 6. API reference

All routes are under `/api`. Responses are JSON with camelCase properties.

**Conventions**

- **Client header**: every non-GET, non-HEAD, non-OPTIONS request must send `X-Northstar-Client: 1`, even if anonymous. Without it the API returns 403. This is the CSRF guard for cookie auth. A browser cannot add it with a plain cross-site form.
- **Auth**: cookie (`northstar.auth`, HttpOnly, 14-day sliding) or bearer token. Use `POST /api/auth/login?useCookies=true` for the cookie. Without `useCookies=true`, login returns JSON with `accessToken` (valid 15 minutes) and `refreshToken`, sent as `Authorization: Bearer <token>`. Unauthenticated requests get 401 (never a redirect).
- **Errors**: ProblemDetails (`application/problem+json`) with `title`, `status` and sometimes `detail`. Common codes: 400 (bad input), 403 (missing client header, wrong password), 404 (unknown id), 409 (limit reached), 429 (rate limited), 502 (analysis failed), 503 (feature not configured).
- **Login failures** are all reported as 401 `Invalid credentials`, including unconfirmed email and lockout, so accounts cannot be enumerated through login.

### Health, stories and geography

| Method | Path | Auth | Purpose |
|---|---|---|---|
| GET | `/api/health` | no | Counts (articles, stories, M49 entries), `database`, and per-feed status (`lastOk`, `lastAt`, `lastItems`, `lastError`; the error text is returned only in Development, `null` otherwise). `status` is `ok` or `degraded` (an enabled feed's last fetch failed). Returns 503 with `status: "unavailable"` if the database is down. |
| GET | `/api/front` | no | Front page: `justIn`, `lead`, `latest`, `mostCovered`, `limitedCoverage`. Story cards. |
| GET | `/api/stories` | no | Story list, in rank order. Query: `geo` (M49 code; matches the area and its descendants), `q` (text search over titles, summaries, publisher and place names; trimmed, max 100 characters), `limit` (default 60, clamped to 1-100). 400 for a non-integer `limit`. 404 for an unknown `geo`. |
| GET | `/api/stories/{id}` | no | Full story: `items`, `leans` (grouped by lean), `primarySources`, `otherSources`, `wires`, `image`, `places`, `overview` (cached overview if present). `id` is 12 lowercase hex characters (400 otherwise). 404 if missing. Stories expire after 7 days. |
| POST | `/api/stories/{id}/overview` | no (rate limited per IP) | Claude framing comparison, cached per story. Returns `{ enabled: true, points: [...] }`; each point has `text`, `sources` and `refs`. 503 if no API key. 429 if the hourly limit is reached. 502 if the model fails. |
| GET | `/api/geo` | no | Full region tree (`code`, `name`, `isCountry`, `children`). |
| GET | `/api/geo/{code}` | no | One area: `area`, `chain` (ancestors), `children`, and a `front`-shaped payload for stories in that area. 404 for an unknown code. |

### Accounts (`/api/auth`, from `MapIdentityApi`)

| Method | Path | Auth | Purpose |
|---|---|---|---|
| POST | `/api/auth/register` | no (strict limit) | Create an account. Body: `email`, `password` (minimum 12 characters, 4 unique). Sends a confirmation link via the mail sender. **Reveals whether an email is already registered** (known risk). |
| POST | `/api/auth/login` | no (strict limit) | Body: `email`, `password`, optional `twoFactorCode`/`twoFactorRecoveryCode`. Add `?useCookies=true` for a cookie session, or `?useSessionCookies=true` for a session-only cookie. Without either, returns bearer tokens. |
| POST | `/api/auth/refresh` | no | Body: `refreshToken`. Returns new bearer tokens. |
| GET | `/api/auth/confirmEmail` | no | Query: `userId`, `code`. Used by the confirmation link. |
| POST | `/api/auth/resendConfirmationEmail` | no (strict limit) | Body: `email`. |
| POST | `/api/auth/forgotPassword` | no (strict limit) | Body: `email`. Sends a reset link (or code). |
| POST | `/api/auth/resetPassword` | no (strict limit) | Body: `email`, `resetCode`, `newPassword`. |
| GET, POST | `/api/auth/manage/info` | yes | Read or change the account email or password. |
| POST | `/api/auth/manage/2fa` | yes | Two-factor settings. |
| POST | `/api/auth/logout` | yes | Sign out (ends the cookie session). |

### Reader (`/api/me`, all require auth)

| Method | Path | Purpose |
|---|---|---|
| GET | `/api/me` | Current user: `id`, `email`, `displayName`, `createdAt`, `emailConfirmed`. |
| PATCH | `/api/me` | Body: `{ "displayName": "..." }`. `null` or empty clears it. Max 80 characters, no control or format characters. Other properties are ignored. |
| DELETE | `/api/me` | Body: `{ "password": "..." }`. Deletes the account and its saved stories and follows. 403 on a wrong password or when the account is locked (10 wrong passwords lock it for 15 minutes, shared with login). |
| POST | `/api/me/sessions/revoke-all` | Invalidates all sessions. Cookies stop within `Auth:SecurityStampValidationMinutes`; bearer tokens stop within 15 minutes. |
| GET | `/api/me/saved` | Saved stories, newest first. Each item has `storyId`, `title`, `savedAt`, `available` and, if available, a live `card`. Saved items whose story has expired show `available: false` with the title at save time. |
| PUT | `/api/me/saved/{storyId}` | Save a story (idempotent). 404 if the story does not exist. 409 at 500 saved stories. |
| DELETE | `/api/me/saved/{storyId}` | Unsave (idempotent). |
| GET | `/api/me/follows` | Followed places, sorted by name, with their `chain`. |
| PUT | `/api/me/follows/{code}` | Follow an M49 area (idempotent). 404 for an unknown code. 409 at 100 follows. |
| DELETE | `/api/me/follows/{code}` | Unfollow (idempotent). |
| GET | `/api/me/feed` | Stories in followed places (including sub-areas), in rank order. `limit` as for `/api/stories`. |

Unsafe `/api/me` requests are rate limited per user (`RateLimits:MePerMinute`).

## 7. Deployment checklist (production)

Work through this list before going live.

- [ ] **`ConnectionStrings__Northstar`**: a dedicated PostgreSQL role. Do not reuse the dev credentials from `docker-compose.yml`.
- [ ] **`AllowedHosts`**: your API host, for example `AllowedHosts=api.news.example.org`. Startup fails outside Development if it is empty, `*` or `localhost`.
- [ ] **`App__PublicBaseUrl`**: your public origin, for example `https://news.example.org`. Startup fails outside Development if it is not an absolute http(s) URL. Confirmation and reset links always use this origin. Any future SMTP sender must pass links through `PublicLinks.Rewrite`.
- [ ] **`Cors__Origins__0`**: the SPA origin, for example `https://news.example.org`. Leave empty only if the SPA is served same-origin with the API.
- [ ] **`Proxy__KnownProxies__0`** and/or **`Proxy__KnownNetworks__0`** (CIDR): your reverse proxy's address. Without them only loopback proxies are trusted, so forwarded headers are ignored and rate limits see the proxy's IP. Outside Development, `/api/auth/*` requires HTTPS as judged after forwarded headers, so the proxy must set `X-Forwarded-Proto`.
- [ ] **Feed image terms**: article images come from the publishers' RSS feeds. They are the publishers' copyright, are hot-linked (not copied), and are shown with the feed's credit and a link to the article. Check each publisher's terms of use before a public launch, and drop or change feeds whose terms do not allow this.
- [ ] **`Wikimedia__SearchEnabled`** (optional, default `false`): enable the Commons headline search only if you want it. If you do, set `Wikimedia__Contact`.
- [ ] **`Wikimedia__Contact`** (only with `SearchEnabled`): a contact URL or email. Wikimedia's User-Agent policy requires it. Without it, image enrichment is off outside Development.
- [ ] **`Anthropic__ApiKey`** (optional): enables story overviews. Without it, the endpoint returns 503. Also review `Anthropic__Model` and `Anthropic__HourlyLimit`, which caps spend.
- [ ] **Data protection keys**: keys are stored in the `data_protection_keys` table so cookies survive restarts and work across instances. **TODO**: encrypt the key ring at rest with `ProtectKeysWith*` (certificate or KMS) before production.
- [ ] **Mail sender**: only `LoggingEmailSender` exists, and it sends nothing. With `Auth:RequireConfirmedEmail=true` (the default outside Development), **nobody can sign in** until a real `IEmailSender<ApplicationUser>` is registered. Outside Development the app refuses to start in that state. Set `Auth__RequireConfirmedEmail=false` only as a conscious, temporary choice: then new accounts can sign in without verifying their email.
- [ ] **TLS and HSTS**: serve only over HTTPS. HSTS is enabled outside Development.
- [ ] **Hosting**: serve the SPA on the same site as the API (for example `news.example.org` and `api.news.example.org`) and use `SameSite=Lax` cookies. Cross-site cookies need `Auth__CookieSameSite=None`, which forces `Secure` and is blocked by many browsers. Bearer tokens are the fallback.
- [ ] **Migrations**: run automatically at startup. Multiple instances are safe: seeding and ingestion use advisory locks, so only one instance ingests at a time.

### Known limitations

- **Register reveals existing emails.** The duplicate-email validation error is returned by `/api/auth/register`. This is accepted for now.
- **Bearer tokens outlive revocation** by up to 15 minutes (no refresh after revoke).
- **UN News feed URL returns 404.** `seed/feeds.json` still has `https://news.un.org/feed/subscribe/en/news/all/rss.xml`. Seeding never updates an existing row, so changing the file does not fix a database that is already seeded. Find a working URL, then update the row directly (`UPDATE feeds SET url = '...' WHERE name = 'UN News';`) and change the seed file so fresh databases get it too. The feed is `institutional` and will show as `degraded` in `/api/health` until fixed.
- **Wikimedia rate limits** (only with `Wikimedia:SearchEnabled=true`). Enrichment fetches at most 40 stories without a feed image per run, serially, with `Wikimedia:RequestDelayMs` between requests and a `Wikimedia:BudgetSeconds` budget. On HTTP 429 or 503 it backs off for `Retry-After` (default 5 minutes, capped at 1 hour), and no further requests are made until then. Errors are not cached, so they are retried on a later run.
- **Overview is anonymous** (no login required), limited only per IP and by the global hourly cap.

## 8. Architecture notes

**Ingest cycle** (`Ingestion/IngestionRunner.cs`, every `Ingest:IntervalMinutes`):

1. **Single runner.** Takes the session advisory lock `7296410002` on a dedicated, non-pooled connection. If another instance or an import holds it, the run is skipped.
2. **Fetch.** All enabled feeds in parallel. Each fetch has 3 attempts with 2 s then 4 s backoff, a 15 s timeout per attempt, and a 10 MB body limit. User-Agent: `Northstar/1.0 (RSS reader)`. Per-feed `last_*` status is updated.
3. **Parse.** Regex-based RSS 2.0, Atom and RDF parsing (`FeedParser`), ported from the Node version. Summaries are cut to 280 characters. Each item's image is the first usable source of: `media:content` (widest, images only), `media:thumbnail` (widest), an image `enclosure`, then the first `<img>` in `content:encoded` or `description`. Only absolute https URLs are kept; tracking pixels and `undefined` are skipped. BBC and NPR URLs are rewritten to a larger rendition (`FeedImageUrl`).
4. **Upsert.** Articles are upserted by URL. A changed title writes a `headline_revisions` row with the old title. `retrieved_at` is kept. The image URL, alt text and credit are set together; an item with no image keeps the stored one.
5. **Rebuild stories** in one transaction (`StoryRebuilder`), which first prunes articles older than 7 days (by `published_at`, falling back to `retrieved_at`). `Clusterer` runs over all articles in insertion order (order matters for the story IDs). Story ID is the first 12 hex characters of SHA-256 of the first URL. Stories, `story_articles` and `story_places` are replaced together, so readers never see a half-built set. Story `rank` is set in the order the clusters are produced.
6. **Cache cleanup.** After the rebuild, `ai_overviews` rows older than 8 days and `ai_calls` rows older than 1 hour are deleted. This cleanup only runs during ingestion, so with `Ingest:Enabled=false` those tables are not pruned.
7. **Images.** A story's image is the feed image of its first article (by position) that has one; the API returns it with the article URL as `source`, the credit as `artist` and the feed name as `publisher`. Only when no article has one does it fall back to a linked Commons image. With `Wikimedia:SearchEnabled=true`, `WikimediaImageService` links Commons images to up to 40 top-ranked stories that have no feed image (see the rate-limit notes above); results are cached in `image_cache` for 30 days and a rebuild links cached images to stories. With it off (the default) this step does nothing.

**Reads.** Endpoints that issue several statements run inside `ReadSnapshot.RunAsync`, a `REPEATABLE READ` read-only transaction. A response therefore reflects one consistent set of stories even while an ingest replaces them. Do not nest these calls.

**Parity with Node.** `tests/Northstar.Tests/ParityTests.cs` checks that `Clusterer` and `PlaceMatcher` produce the same cluster IDs, item URLs and place codes as the Node implementation, using `Fixtures/parity-input.json` and `Fixtures/parity-expected.json`. `FeedParser` tests use saved RSS, Atom and RDF samples. The golden file is generated by `tools/parity-dump.mjs`, a standalone copy of the Node clustering/M49 logic with a fixed clock; the regeneration command is in that script's header:

```sh
node tools/parity-dump.mjs ../Northstar/northstar-data.json src/Northstar.Api/seed/m49.csv tests/Northstar.Tests/Fixtures/parity-expected.json
```

Copy the same `northstar-data.json` over `Fixtures/parity-input.json` when regenerating.

## AI comparison (story overview)

`POST /api/stories/{id}/overview` asks Claude (official Anthropic C# SDK) to compare how publishers frame a story. Results are cached per story in `ai_overviews`, keyed by item count plus a hash of the ordered first-20 article URLs, so a rebuilt story with different items is recomputed. Each stored point keeps its article refs (id, url, publisher), so cached text stays correct when positions change.

- **`Anthropic:Model` must support the server-side-fallback beta** (`server-side-fallback-2026-07-01`), e.g. `claude-sonnet-5-5` (default) or `claude-opus-5-5`. Other models will be rejected with a 400 (logged at Error).
- Config keys are listed in [section 5](#5-configuration-reference): `Anthropic:ApiKey`, `Anthropic:Model`, `Anthropic:MaxTokens`, `Anthropic:AttemptTimeoutSeconds`, `Anthropic:TimeoutSeconds`, `Anthropic:Effort`, `Anthropic:HourlyLimit`, and `RateLimits:OverviewPerHour`.
- The API key is never logged. Without a key, the feature is off (503).
- The SDK timeout applies per attempt. The overall budget is enforced by the app.
- Concurrent requests for the same story share one model call, including across instances (per-key Postgres advisory lock).

**Advisory locks** (`Data/AdvisoryLocks.cs` holds every key). Single-bigint keys: seeder `7296410001`, ingest/import `7296410002`, overview hourly-limit check `0x4E4F525448`. Hashed keys use the two-int form with a namespace so they cannot collide with each other or with the bigint keys: per-user save/follow cap checks `pg_advisory_xact_lock(1, hashtext(userId))`, per-story overview computation `pg_advisory_lock(2, hashtext(key))`.
