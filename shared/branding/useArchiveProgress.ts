import { useEffect, useState } from 'react'
import { pollProgress, type ProgressSnapshot } from './archiveProgress'

export function useArchiveProgress<T>(url: string | null, accountKey: string, parse: (value: unknown) => T) {
  const key = JSON.stringify([url, accountKey])
  const [state, setState] = useState<{ key: string; value: ProgressSnapshot<T> } | null>(null)
  useEffect(() => {
    if (!url) return
    return pollProgress(url, parse, value => setState({ key, value }))
  }, [url, key, parse])
  return state?.key === key ? state.value : { data: null, error: null }
}
