# Northstar News: Design System

This document describes the design system **as implemented** in [src/styles.css](src/styles.css) and the React components under `src/components/`. If the code and this file disagree, the code is the source of truth, so update this file.

## 1. Brand identity

- **Brand name:** NORTHSTAR. It appears as the wordmark in the header, and page titles read `<page> | NORTHSTAR`.
- **Tagline:** "Understand the news. Compare the coverage. Find the evidence."
- **Personality:** Calm, neutral, trustworthy, evidence-focused and accessible.
- **Product idea:** Coverage comes first. Every story shows *how many publications* cover it and *from which leaning*, in the style of a coverage-comparison service.
- **Visual direction:** A clean, light-first editorial layout. White cards sit on a pale grey-blue page, with a deep teal accent, a muted diverging lean palette and an automatic dark theme.
- **Principles:**
  - Readability and clarity come first.
  - Attribution is always shown: images carry a credit. Feed images are credited to the photographer (when known) and the publisher, linking to the article; Wikimedia images carry artist, licence and source.
  - Copy avoids implying suppression or bias. We say "Limited coverage in our monitored feeds", never "blindspot".
  - Leaning describes a publication, not an article.
- **Consistency:** All styling lives in a single global stylesheet as element and class CSS. There is no component library or CSS framework.

## 2. Typography

**Font family:** `Arial, Helvetica, sans-serif` (`--font`) throughout, with no web fonts. The base is `16px / 1.6`, antialiased.

| Element | Size | Weight | Notes |
|---|---|---|---|
| Brand wordmark (`.brand`) | 28px | 700 | line-height 1, letter-spacing −0.055em |
| Page title (`h1`) | `clamp(30px, 4vw, 44px)` | 700 | max-width 22em |
| Section heading (`h2`) | 22px | 700 | |
| Lead card headline (`.card-lead h3`) | `clamp(23px, 3vw, 32px)` | 700 | |
| Card / headline-card headline | 17px (15px in `row` cards) | 700 | |
| Standfirst (`.stand`) | 19px | 400 | line-height 1.55, max-width 42em, muted |
| Body text | 16px | 400 | line-height 1.6 |
| Nav links, inputs, buttons, notes, callouts | 14px | 600 for nav links and buttons | |
| Tagline | 13px | 400 | hidden at ≤760px |
| Metadata, chips, coverage text, figcaption | 12px | 400 | muted; 11px for card image credits |
| Eyebrow (`.eyebrow`, `dt`, ticker label) | 11px | 600 | uppercase, letter-spacing .06em, muted |

Rules:
- `h1`–`h3` use line-height 1.25 and letter-spacing −0.025em.
- Only weights 400, 600 and 700 are used.
- Counts and times use `font-variant-numeric: tabular-nums`.
- Pair an eyebrow with an `h2` through `Section`'s `kicker` prop.

## 3. Colour

All colours are CSS custom properties on `:root`. The dark set is applied automatically via `@media (prefers-color-scheme: dark)`; there is no manual toggle.

| Token | Light | Dark | Usage |
|---|---|---|---|
| `--bg` | `#f4f6f8` | `#111820` | Page background |
| `--surface` | `#ffffff` | `#1b2530` | Cards, panels, inputs, footer |
| `--surface-alt` | `#edf1f5` | `#222e3a` | Placeholders, search field, callouts, bar tracks |
| `--ink` | `#172334` | `#e8edf3` | Primary text, headings |
| `--muted` | `#596676` | `#a4b0be` | Secondary text, metadata, captions |
| `--rule` | `#e1e6ec` | `#34414e` | Borders and dividers |
| `--accent` | `#176b68` | `#68c4b5` | Links, primary buttons, focus ring, active nav |
| `--accent-hover` | `#105451` | `#8ad8ca` | Button hover |
| `--accent-soft` | `#e6f2f0` | `#1a3533` | Source-count pills, ticker label, AI panel tint |
| `--on-accent` | `#ffffff` | `#10201f` | Text on accent buttons |
| `--error` | `#b42318` | `#ff9b8f` | Error text and error-panel border |
| `--shadow` / `--shadow-hover` | soft two-layer | darker | Card rest and hover |
| `--header-bg` | white 88% | surface 88% | Translucent sticky header (with backdrop blur) |

### Lean palette

This is a muted diverging scale: desaturated blue, then slate in the centre, then desaturated terracotta. It deliberately avoids saturated party-style colours. **Colour is never the only signal**: every use also has a text label and a count.

| Token | Light | Dark |
|---|---|---|
| `--lean-left` | `#2f5d8f` | `#8db2e3` |
| `--lean-centre-left` | `#6b8db6` | `#6a8fbf` |
| `--lean-centre` | `#78838f` | `#8f9aa8` |
| `--lean-centre-right` | `#bd7a5f` | `#c28468` |
| `--lean-right` | `#9c4a30` | `#eaa184` |
| `--lean-unrated` | `#b9c2cc` | `#56636f` |

- Apply a palette colour with a `.lean-<slug>` class (from `leanClass()` in `src/lean.ts`). The class sets `--lean`, and components read `var(--lean, var(--lean-unrated))`, so unknown leaning values fall back to Unrated.
- Unrated segments carry a diagonal hatch, so they read as "no rating" rather than as a position.
- Lean order is always Left, Centre-left, Centre, Centre-right, Right, Unrated (`LEAN_ORDER`, which mirrors the server's `StoryQueries.LeanOrder`).

### Contrast (WCAG 2.1, measured)

- `--muted` was changed from `#687586` (4.33:1 on `--bg`, which fails AA) to `#596676`. It now measures 5.4:1 on `--bg`, 5.85:1 on `--surface` and 5.1:1 on `--accent-soft`.
- All other text tokens measure ≥5.5:1 on every background in both themes.
- Rated lean colours are ≥3.4:1 against `--surface` in both themes, which meets the 3:1 non-text minimum.
- Unrated is intentionally low-contrast (1.8:1 light, 2.5:1 dark). It always comes with the "Leaning not rated" text.

## 4. Spacing and layout

| Token | Value |
|---|---|
| `--space-1 … --space-8` | 4, 8, 12, 16, 24, 32, 48, 64px |
| `--radius-sm` | 8px: inputs, details, source items |
| `--radius-md` | 12px: cards, panels, hero image |
| `--radius-pill` | 999px: chips, badges, search, tabs, ticker, bars |

- **Page container (`.wrap`):** max-width 1320px, centred, horizontal padding 28px (16px at ≤760px). The header and footer are full-bleed, with a `.wrap` inside them.
- **Front page (`.front-grid`):** main column plus a Latest column of `minmax(300px, 380px)`, with a 32px gap. The Latest column is sticky and scrolls internally on desktop.
- **Tiles (`.tiles`):** `repeat(auto-fill, minmax(260px, 1fr))` with a 16px gap. `.tiles-2` makes a fixed two-column grid under the lead story.
- **Story page (`.story-layout`):** grid areas `head`/`body` on the left and a 340px sticky `aside` on the right.
- **Sections** have a 48px top margin (32px on mobile).
- **Breakpoints:**
  - At `max-width: 1080px`, the front grid and story layout go single-column. The aside moves between the story head and body.
  - At `max-width: 760px`, padding shrinks, the tagline is hidden, search goes full width, all tiles become one column, and the header is no longer sticky.

## 5. Components

### Header (`Layout.tsx`)
- Sticky at >760px, with a translucent `--header-bg` and backdrop blur.
- **Masthead row:** the wordmark and tagline, with the search form on the right.
- **Search:** a pill input with an inline magnifier icon (`aria-hidden`), plus a "Search" button. The input keeps its `aria-label` and `maxLength 100`.
- **Section nav (`.section-nav`, `aria-label="Main"`):** `NavLink`s for Front page, World, the five region links and Method. The active page gets `aria-current="page"`, shown as ink text with a 3px accent underline. On mobile the row scrolls horizontally instead of wrapping.
- A **skip link** appears on focus, and `main` receives focus on client-side navigation.

### "Just in" ticker (`.tick`)
A pill row with a `.tick-label` ("Just in", with a pulsing accent dot) and the latest headline, truncated with an ellipsis.

### Story card (`StoryCard`, an `<article class="card card-<variant>">`)
Three variants, set by the `variant` prop:
- **`lead`:** a 2:1 image (max 400px), "Top story" eyebrow, large headline, summary, coverage bar and meta.
- **`tile`:** a 16:9 image, headline, coverage bar and meta. Used under the lead story and in the Most covered and Limited coverage grids.
- **`row`:** no image (so it never needs a photo credit in a narrow column), with a headline, coverage bar and meta. Used for Latest and search results.
- **Text-only (`.card-text`):** a `lead` or `tile` card with no image, or whose image failed to load (tracked in React state, reset when the URL changes), gets this class instead of any placeholder box. It has a 3px `--accent` top border, a larger tile headline (21px), and the summary on tiles too, clamped to 4 lines and skipped when empty. Metadata stays at the bottom. It uses only existing tokens, so it works in the light and dark themes. `row` cards never change.

Shared behaviour:
- **Stretched link:** `.card-link::after` covers the card, so the whole card is one click target with one accessible link. Place chips and image-credit links sit above it (`z-index: 2`) and stay usable. Keyboard focus outlines the whole card through `:has(.card-link:focus-visible)`.
- **Hover:** the card lifts 2px with `--shadow-hover` and the headline gets a subtle underline. Under reduced motion there is no lift.
- **Meta row (`.card-meta`):** `SourceCount`, the timestamp and `PlaceChips` (up to 3, or 2 in `row` cards).
- Card images are not linked to their source, because the card is the link. The credit stays in the figcaption on one line.
- **Image credit (`StoryImage` figcaption):** a feed image reads "Photograph: {artist}, via {publisher}", or "Image: {publisher}" with no artist; the publisher name links to the source article. It never says "unknown" or mentions Wikimedia. On cards the artist part truncates with an ellipsis so the publisher stays visible (`.credit-split`). A Wikimedia image (no publisher) keeps "Photograph: {artist}. {licence}. Wikimedia Commons source". A hero image with no alt text gets an `aria-label` ("View the original article at {publisher}") on its link. On the story page a hero that fails to load disappears.

### CoverageBar (`components/Coverage.tsx`)
- **Compact** (cards): a 6px pill bar with segments sized by publication count, followed by a 12px muted summary like "Left 3 · Centre 4 · Unrated 3". When every publication is Unrated it reads "Leaning not rated". The whole thing is one `role="img"` with an `aria-label` listing every count (`coverageLabel()` in `src/lean.ts`).
- **Full** (story sidebar): a 14px bar (`role="img"`) plus a legend list showing a swatch, the lean, the count and a percentage.
- Data comes from `StoryCard.leans` / `StoryDetailDto.leans`: distinct publishers per leaning, with zero buckets left out on cards.

### SourceCount, LeanBadge, chips
- **`SourceCount`:** an `--accent-soft` pill reading "N publication(s)". The `large` variant is used in the story sidebar.
- **`LeanBadge`:** an outlined pill with a lean-coloured dot and the lean name. It appears on headline cards.
- **`.chip` / `PlaceChips`:** outlined 12px pills linking to `/geo/:code`. They are also used for AI-comparison refs and the World and geo lists (14px there).

### Story page (`StoryPage.tsx`)
- **Head:** an "Updated …" eyebrow, the h1, a hero image with credit, the standfirst, and the verification caveat (`.note`).
- **Coverage details aside (`.story-aside.panel`):** the large SourceCount, the full CoverageBar, First seen / Last updated (`dl.facts`), place chips, and the "Leaning describes the publication" note with a Method link.
- **Headlines side by side:** headline cards sorted by lean order. Each `.headline-card` has a 3px top border in its lean colour, the publisher, a LeanBadge, the headline link and the summary.
  - **Filter tabs** (`.filter-tabs`, `role="group"`) offer All plus each lean present. They are pill buttons with `aria-pressed` and counts; the pressed state is ink-filled. The tabs are hidden when there is only one leaning.
- **Framing comparison:** `.panel.panel-ai`, with an accent-tinted gradient and an "AI comparison" eyebrow. Points have publisher chips, and the AI disclaimer stays.
- **Timeline (`ol.timeline`):** a vertical rule with accent ring dots, times in muted tabular numbers, and headline changes as indented `.revision` lines.
- **Coverage by publication leaning:** a `<details class="lean-group">` for each lean. The summary row shows a swatch, the name, a mini bar of the share of all publications, the count and a rotating chevron.
- **Sources (`.source-list`):** bordered items, each with a publisher · feed-type eyebrow, the title link, dates and a truncated URL. The wire note is a `.callout`.

### Buttons and fields
- **Primary (`button`):** accent background with `--on-accent` text, 14px / 600, padding 10px 12px, `--radius-sm`. Hover uses `--accent-hover`.
- **Secondary (`button.secondary`):** a transparent background with an accent border and text. Hover fills with `--surface-alt`.
- **Tab (`button.tab`):** a surface pill. `aria-pressed="true"` shows an ink fill with bg-coloured text.
- **Disabled:** 60% opacity with `cursor: progress`.
- **Focus:** a 3px solid accent outline at a 3px offset (inset for nav tabs).

### Panels, callouts and states
- **`.panel`:** surface background, rule border, `--radius-md`, 24px padding (16px on mobile) and `--shadow`.
- **`.callout`:** a `--surface-alt` box with a 3px muted left rule. It holds the limited-coverage caveat and the wire note.
- **`.note`:** muted 14px text for caveats.
- **Loading (`Loading`):** a `role="status"` text label plus three shimmering skeleton cards (`aria-hidden`).
- **Error (`ErrorView`):** `.error.panel` with `role="alert"`, an error-tinted border and an optional "Try again" button.
- **Empty (`.empty`):** muted centred text in a dashed rounded box. `.empty-page` panels are used for not-found pages.

### Geography
- **Breadcrumb:** a `nav.breadcrumb` (`aria-label="Breadcrumb"`) running World / … / current (`aria-current="page"`), followed by a small "(M49 n)".
- **Geo list (`.geo-list`):** a wrapped list of chips.

### Footer
A full-bleed surface band with the publisher-ownership line and a "Method and limits" link.

## 6. Motion

- Card lift, chevron rotation, the ticker pulse and the skeleton shimmer are the only animations.
- Under `prefers-reduced-motion: reduce`, all of them are disabled and smooth scrolling is turned off.

## 7. Accessibility

- Visible focus rings on links, buttons, inputs and summaries. Cards show a whole-card ring.
- Skip link and programmatic focus of `main` on route change.
- Landmarks: `header`, labelled `nav`s (Main, Breadcrumb), the `role="search"` form, `main`, the labelled `aside`, and `footer`.
- `aria-current="page"` on the active nav link, and `aria-pressed` on the filter tabs.
- Coverage bars expose every count as text (`role="img"` with an `aria-label`). Colour is never the sole carrier of meaning.
- `role="status"` and `role="alert"` for loading and errors.
- Contrast was measured; see §3.

## 8. Not implemented

The following do not exist yet: Montserrat or other web fonts, a manual theme toggle, success and warning colours, pagination, dropdown menus, category tags, author profiles, notification banners and reading-time labels. Add them here only once they are built.
