import { useState } from 'react'
import type { ImageDto } from '../api/types'

/**
 * Tracks an image that failed to load. The failure is remembered against the URL, so a different image later gets a
 * fresh attempt without any reset effect. Returns the image to show (null once it has failed) and the `onError` handler.
 */
export function useUsableImage(image: ImageDto | null): [ImageDto | null, () => void] {
  const [failedUrl, setFailedUrl] = useState<string | null>(null)
  const usable = image && image.url !== failedUrl ? image : null
  return [usable, () => image && setFailedUrl(image.url)]
}
