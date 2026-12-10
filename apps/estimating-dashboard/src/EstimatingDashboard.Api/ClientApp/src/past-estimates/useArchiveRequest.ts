import { useEffect, useState } from 'react'

export function useArchiveRequest<T>(url: string | null, delay = 0, refreshToken = 0) {
  const [result, setResult] = useState<{ url: string; data?: T; error?: string } | null>(null)
  const [attempt, setAttempt] = useState(0)
  useEffect(() => {
    if (!url) return
    const controller = new AbortController()
    const timer = window.setTimeout(async () => {
      try {
        const response = await fetch(url, { credentials: 'include', signal: controller.signal })
        if (!response.ok) {
          if (response.status === 404) throw new Error('This estimate or saved version is unavailable.')
          if (response.status === 403) throw new Error('Your account does not have access to these records.')
          throw new Error(`Unable to load Past Estimates (HTTP ${response.status}).`)
        }
        const data: T = await response.json()
        if (!controller.signal.aborted) setResult({ url, data })
      } catch (cause) {
        if (!controller.signal.aborted) setResult({ url, error: cause instanceof Error ? cause.message : 'Unable to load records.' })
      }
    }, delay)
    return () => {
      window.clearTimeout(timer)
      controller.abort()
    }
  }, [url, delay, attempt, refreshToken])
  function retry() {
    setResult(null)
    setAttempt(current => current + 1)
  }
  return { data: result?.url === url ? result?.data : undefined, error: result?.url === url ? result?.error : undefined,
    lastResponse: result, retry, refresh: () => setAttempt(current => current + 1) }
}
