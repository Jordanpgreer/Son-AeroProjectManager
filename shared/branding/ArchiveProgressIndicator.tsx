import { useEffect, useRef } from 'react'
import { AlertCircle, CheckCircle2, LoaderCircle } from 'lucide-react'
import { archiveCaptureKey, archiveProgressLabel, parseArchiveProgress, parseModuleProgress, progressIsActive } from './archiveProgress'
import { useArchiveProgress } from './useArchiveProgress'
import './archive-progress.css'

const moduleNames: Record<string, string> = {
  'estimating-quotes': 'Estimating quotes', 'project-tracker': 'Project Tracker',
  'quality-shipments': 'Quality shipments',
}
const moduleStates: Record<string, string> = {
  running: 'In progress', pulling: 'Pulling', loading: 'Loading', queued: 'Queued', completed: 'Completed',
  partial: 'Partially completed', failed: 'Failed', cancelled: 'Cancelled', interrupted: 'Interrupted', superseded: 'Replaced by a newer run',
}
function time(value: string | null) { return value ? new Date(value).toLocaleString() : 'Not yet' }

export default function ArchiveProgressIndicator({ endpoint, modulesEndpoint, accountKey, onCaptureChange, hideUnavailable = false }: {
  endpoint: string; modulesEndpoint?: string; accountKey: string; onCaptureChange?: () => void
  hideUnavailable?: boolean
}) {
  const archive = useArchiveProgress(endpoint, accountKey, parseArchiveProgress)
  const modules = useArchiveProgress(modulesEndpoint ?? null, accountKey, parseModuleProgress)
  const previousCapture = useRef<{ accountKey: string; key: string } | null>(null)
  const capture = archive.data ? archiveCaptureKey(archive.data) : null
  useEffect(() => {
    if (!capture) return
    const previous = previousCapture.current
    previousCapture.current = { accountKey, key: capture }
    if (previous?.accountKey === accountKey && previous.key !== capture) onCaptureChange?.()
  }, [capture, accountKey, onCaptureChange])
  if (hideUnavailable && archive.temporarilyUnavailable) return null
  const data = archive.data
  const run = data?.run
  const status = data ? archiveProgressLabel(data) : null
  const total = run?.totalQuotes
  return <section className="archive-progress" aria-label="Live Fulcrum progress">
    <div className="archive-progress-state" data-tone={archive.error ? 'warning' : status?.tone} role="status" aria-live="polite" aria-atomic="true">
      {archive.error || status?.tone === 'warning' ? <AlertCircle size={16} aria-hidden="true" />
        : status?.tone === 'success' ? <CheckCircle2 size={16} aria-hidden="true" />
          : <LoaderCircle size={16} className={status?.active ? 'archive-progress-spin' : undefined} aria-hidden="true" />}
      <div><strong>{archive.error ?? status?.label ?? 'Checking Fulcrum archive progress…'}</strong>
        {data && <p>{data.storedQuotes.toLocaleString()} quotes stored
          {run && <> · {run.trigger === 'manual' ? 'Manual' : 'Scheduled'} pull</>}
          {run && run.state !== 'pulling' && <> · {run.succeededQuotes.toLocaleString()}{total !== null && total !== undefined ? ` of ${total.toLocaleString()}` : ''} quotes ready
            {run.failedQuotes > 0 && <> · {run.failedQuotes.toLocaleString()} could not be captured</>}</>}
        </p>}
        {run && ['partial', 'failed', 'interrupted'].includes(run.state) && run.message && run.message !== status?.label
          && <p>{run.message}</p>}
      </div>
    </div>
    {run && status?.active && run.state === 'loading' && total != null && total > 0 && <progress
      aria-label="Past Estimates capture progress" max={total} value={Math.min(run.processedQuotes, total)} />}
    {data && <div className="archive-progress-times">
      <span>Last successful capture: {time(data.lastSuccessfulAt)}</span>
      <span>{data.scheduleEnabled ? `Next planned pull: ${data.nextScheduledAt ? time(data.nextScheduledAt) : 'Not available'}` : 'Scheduled pulls are disabled'}</span>
    </div>}
    {modulesEndpoint && <div className="archive-progress-modules" aria-label="Module data pulls">
      <strong>Module data pulls</strong>
      <p className="archive-progress-note">Latest pull per module. Past Estimates capture finishes separately.</p>
      {modules.error ? <p role="status">{modules.error}</p> : !modules.data ? <p role="status">Checking module activity…</p>
        : <ul>{Object.entries(moduleNames).map(([key, label]) => {
          const module = modules.data?.modules.find(item => item.module === key)
          const stale = module && progressIsActive(module.state) && Date.now() - Date.parse(module.updatedAt) > 120_000
          return <li key={key}><span>{label}</span><span>{!module ? 'No recorded run'
            : stale ? 'No recent update; completion unconfirmed' : moduleStates[module.state] ?? 'Status unavailable'}
            {module && ['partial', 'failed', 'interrupted', 'cancelled'].includes(module.state) && module.message && <small>{module.message}</small>}
            {module && <small>Last success: {time(module.lastSuccessfulAt)}</small>}</span></li>
        })}</ul>}
    </div>}
  </section>
}
