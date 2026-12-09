import { useEffect, useState } from 'react'

export default function RevisionPreview({ url, title }: { url: string; title: string }) {
  const [blobUrl, setBlobUrl] = useState('')
  const [error, setError] = useState('')
  const [attempt, setAttempt] = useState(0)
  useEffect(() => {
    const controller = new AbortController()
    let localUrl: string | undefined
    async function load() {
      try {
        const response = await fetch(url, { credentials: 'include', signal: controller.signal, cache: 'no-store' })
        if (!response.ok || !response.headers.get('content-type')?.toLowerCase().startsWith('application/pdf')) {
          throw new Error(response.status === 403 ? 'Access to this revision has changed.'
            : 'The revision PDF could not be generated.')
        }
        const blob = await response.blob()
        if (controller.signal.aborted) return
        localUrl = URL.createObjectURL(blob)
        setBlobUrl(localUrl)
      } catch (reason) {
        if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : 'Unable to open preview.')
      }
    }
    void load()
    return () => { controller.abort(); if (localUrl) URL.revokeObjectURL(localUrl) }
  }, [url, attempt])

  return <section id="past-estimate-preview" className="qd-table-card pe-preview" aria-label={title}>
    {error ? <div className="qd-empty" role="alert">{error}
      <button className="qd-secondary-button" onClick={() => { setError(''); setAttempt(value => value + 1) }}>Retry</button></div>
      : blobUrl ? <object data={blobUrl} type="application/pdf" aria-label={title}>
        <p><a href={url} target="_blank" rel="noreferrer">Open revision PDF in a new tab</a></p>
      </object> : <div className="qd-empty" role="status">Generating revision PDF…</div>}
  </section>
}
