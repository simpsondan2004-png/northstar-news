import type { LeanBucket, LeanCountDto } from './api/types'

/** Same order as the server's StoryQueries.LeanOrder. */
export const LEAN_ORDER = ['Left', 'Centre-left', 'Centre', 'Centre-right', 'Right', 'Unrated'] as const satisfies readonly LeanBucket[]

/** CSS class that sets `--lean` for a leaning. */
export const leanClass = (lean: LeanBucket) => `lean-${lean.toLowerCase().replace(/[^a-z]+/g, '-')}`

export function coverageLabel(leans: LeanCountDto[]): string {
  const present = leans.filter((l) => l.publications > 0)
  if (present.length === 0) return 'Coverage by publication leaning: none recorded.'
  if (present.every((l) => l.lean === 'Unrated'))
    return 'Coverage by publication leaning: leaning not rated for these publications.'
  return `Coverage by publication leaning: ${present.map((l) => `${l.publications} ${l.lean}`).join(', ')}.`
}
