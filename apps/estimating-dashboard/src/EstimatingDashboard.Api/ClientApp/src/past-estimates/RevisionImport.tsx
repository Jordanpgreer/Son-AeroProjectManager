import { useRef, useState, type FormEvent } from 'react'

const endpoint = '/api/past-estimates/revision-import'

export default function RevisionImport({ sourceId, onImported }: { sourceId?: string; onImported?: () => void }) {
  const fileInput = useRef<HTMLInputElement>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  async function submit(event: FormEvent) {
    event.preventDefault()
    const file = fileInput.current?.files?.[0]
    if (!file || busy) return
    setError('')
    setMessage('')
    if (file.size > 20 * 1024 * 1024) {
      setError('Choose a JSON file of 20 MB or smaller.')
      return
    }
    setBusy(true)
    try {
      const response = await fetch(endpoint, {
        method: 'POST', credentials: 'include', headers: { 'Content-Type': 'application/json' }, body: file,
      })
      const result = await response.json().catch(() => null)
      if (!response.ok) throw new Error(result?.message || 'The revisions could not be imported.')
      if (fileInput.current) fileInput.current.value = ''
      setMessage(`${result.imported} imported · ${result.unchanged} already saved`)
      onImported?.()
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'The revisions could not be imported.')
    } finally {
      setBusy(false)
    }
  }

  return <details className="qd-table-card pe-card pe-revision-import">
    <summary>Import historical revision data</summary>
    <p>Download the JSON template and enter the values from each original revision, including its quote number, revision label, and revision date. Include the source ID if several archived quotes share that number.</p>
    {sourceId && <p>Source ID for this quote <code>{sourceId}</code></p>}
    <a href={endpoint + '/template.json'} download>Download import template</a>
    <form onSubmit={submit}>
      <label>Revision data (.json)<input ref={fileInput} type="file" accept=".json,application/json" required
        disabled={busy} onChange={() => { setError(''); setMessage('') }} /></label>
      <button className="qd-secondary-button" type="submit" disabled={busy}>{busy ? 'Importing…' : 'Import revisions'}</button>
    </form>
    {error && <p className="qd-error" role="alert">{error}</p>}
    {message && <p role="status">{message}</p>}
  </details>
}
