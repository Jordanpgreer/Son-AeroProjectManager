import { useCallback, useEffect, useState } from 'react'
import { estimatingAdminApi } from './estimatingApi'
import { resolveModuleApplicationUrl } from './moduleUrls'
import ArchiveProgressIndicator from '../ArchiveProgressIndicator'

interface ArchiveCoverage {
  storedQuotes: number
  lastFullPullQuotes: number | null
  lastFullPullUtc: string | null
}

export default function PastEstimatesBackupPanel({ accountKey }: { accountKey: string }) {
  const [coverage, setCoverage] = useState<ArchiveCoverage | null>(null)
  const [error, setError] = useState('')
  const [revision, setRevision] = useState(0)
  const captured = useCallback(() => setRevision(value => value + 1), [])
  const estimatingUrl = resolveModuleApplicationUrl(window.location, 5160)
  useEffect(() => {
    const controller = new AbortController()
    estimatingAdminApi<ArchiveCoverage>('/api/past-estimates/coverage', { signal: controller.signal })
      .then(data => { if (!controller.signal.aborted) { setCoverage(data); setError('') } })
      .catch(() => { if (!controller.signal.aborted) { setCoverage(null); setError('Try again when the module is available.') } })
    return () => controller.abort()
  }, [revision, accountKey])

  return <section className="admin-surface" aria-labelledby="past-estimates-backup">
    <header className="admin-surface-head">
      <div>
        <h2 id="past-estimates-backup">Past Estimates backup</h2>
        <p>Download Sent, Won, and Lost quotes with their revisions, part lines, quantity prices, and fees.</p>
        {coverage && <p>{coverage.storedQuotes.toLocaleString()} quotes in Past Estimates.{' '}
          {coverage.lastFullPullQuotes == null ? 'Awaiting the first full Fulcrum pull.'
            : <>Fulcrum returned {coverage.lastFullPullQuotes.toLocaleString()} quotes across all statuses in the last full pull
              {coverage.lastFullPullUtc && <> on {new Date(coverage.lastFullPullUtc).toLocaleString()}</>}.</>}
        </p>}
        {error && <p role="alert">Archive counts could not be loaded. {error}</p>}
      </div>
      <a className="ghost-button" href={resolveModuleApplicationUrl(window.location, 5160) + '/api/past-estimates/backup.xlsx'}>Download Excel backup</a>
    </header>
    <ArchiveProgressIndicator endpoint={estimatingUrl + '/api/past-estimates/progress'} accountKey={accountKey} onCaptureChange={captured} />
  </section>
}
