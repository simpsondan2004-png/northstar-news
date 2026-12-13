import { useEffect } from 'react'

/** "2026-12-13 16:45 UTC", as in the Node app. */
export function formatTime(value: string | null | undefined): string {
  if (!value) return 'date not supplied'
  const d = new Date(value)
  return Number.isNaN(d.getTime()) ? 'date not supplied' : d.toISOString().slice(0, 16).replace('T', ' ') + ' UTC'
}

export function useTitle(title: string | undefined) {
  useEffect(() => {
    document.title = title ? `${title} | NORTHSTAR` : 'NORTHSTAR'
  }, [title])
}
