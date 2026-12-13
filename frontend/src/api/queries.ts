import { QueryClient, useQuery } from '@tanstack/react-query'
import { ApiError, api } from './client'

const FIVE_MINUTES = 5 * 60_000

export function createQueryClient() {
  return new QueryClient({
    defaultOptions: {
      queries: {
        staleTime: 60_000,
        // Client errors (bad id, unknown story, rate limit) will not fix themselves on retry.
        retry: (failures, error) => !(error instanceof ApiError && error.status < 500) && failures < 2,
        refetchOnWindowFocus: false,
      },
    },
  })
}

export const keys = {
  front: ['front'] as const,
  stories: (q: { q?: string; geo?: number; limit?: number }) => ['stories', q] as const,
  story: (id: string) => ['story', id] as const,
  geoTree: ['geo'] as const,
  geoArea: (code: number) => ['geo', code] as const,
}

// Ingest runs every 15 minutes; refetching every 5 replaces the Node app's <meta refresh>.
export const useFront = () =>
  useQuery({ queryKey: keys.front, queryFn: ({ signal }) => api.front(signal), refetchInterval: FIVE_MINUTES })

export const useStories = (q: { q?: string; geo?: number; limit?: number }) =>
  useQuery({ queryKey: keys.stories(q), queryFn: ({ signal }) => api.stories(q, signal) })

export const useStory = (id: string) =>
  useQuery({ queryKey: keys.story(id), queryFn: ({ signal }) => api.story(id, signal) })

// The M49 tree only changes when the seed file does.
export const useGeoTree = () =>
  useQuery({ queryKey: keys.geoTree, queryFn: ({ signal }) => api.geoTree(signal), staleTime: Infinity })

export const useGeoArea = (code: number) =>
  useQuery({
    queryKey: keys.geoArea(code),
    queryFn: ({ signal }) => api.geoArea(code, signal),
    refetchInterval: FIVE_MINUTES,
  })
