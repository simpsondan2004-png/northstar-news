import type { components } from './schema'

/**
 * .NET 10's OpenAPI generator types integers as `number | string` because the server also accepts numbers sent as
 * strings. The API always sends JSON numbers, so narrow every such field to `number`.
 */
type NumFix<T> = number extends T ? (string extends T ? Exclude<T, string> : T) : T
export type Strict<T> = T extends readonly (infer U)[]
  ? Strict<NumFix<U>>[]
  : T extends object
    ? { [K in keyof T]: Strict<NumFix<T[K]>> }
    : T

type S = components['schemas']

export type StoryCard = Strict<S['StoryCard']>
export type FrontDto = Strict<S['FrontDto']>
export type StoryListDto = Strict<S['StoryListDto']>
export type StoryDetailDto = Strict<S['StoryDetailDto']>
export type StoryItemDto = Strict<S['StoryItemDto']>
export type ImageDto = Strict<S['ImageDto']>
export type LeanBucket = S['LeanBucket']
export type LeanCountDto = Strict<S['LeanCountDto']>
export type PlaceRef = Strict<S['PlaceRef']>
export type OverviewDto = Strict<S['OverviewDto']>
export type OverviewPointDto = Strict<S['OverviewPointDto']>
export type GeoNodeDto = Strict<S['GeoNodeDto']>
export type GeoAreaDto = Strict<S['GeoAreaDto']>
export type GeoRef = Strict<S['GeoRef']>
export type HealthDto = Strict<S['HealthDto']>
