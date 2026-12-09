export type ProgressState = 'pulling' | 'queued' | 'loading' | 'completed' | 'partial' | 'failed' | 'interrupted' | 'superseded'
export interface ArchiveRun {
  id: string; trigger: string; state: ProgressState; stage: 'quotes' | 'archive'
  startedAt: string; updatedAt: string; completedAt: string | null
  totalQuotes: number | null; processedQuotes: number; succeededQuotes: number; failedQuotes: number; message: string
}
export interface ArchiveProgress {
  observedAt: string; storedQuotes: number; scheduleEnabled: boolean
  nextScheduledAt: string | null; lastSuccessfulAt: string | null; run: ArchiveRun | null
}
export interface ModuleProgress {
  module: string; runId: string; trigger: string; state: string; startedAt: string; updatedAt: string
  completedAt: string | null; lastSuccessfulAt: string | null; message: string
}
export interface ModuleProgressSnapshot { observedAt: string; modules: ModuleProgress[] }
export interface ProgressSnapshot<T> { data: T | null; error: string | null; temporarilyUnavailable?: boolean }

const states = new Set(['pulling', 'queued', 'loading', 'completed', 'partial', 'failed', 'interrupted', 'superseded'])
const activeStates = new Set(['pulling', 'queued', 'loading', 'running'])
const date = (value: unknown) => typeof value === 'string' && Number.isFinite(Date.parse(value))
const optionalDate = (value: unknown) => value === null || date(value)
const count = (value: unknown) => Number.isSafeInteger(value) && Number(value) >= 0
function object(value: unknown): Record<string, unknown> {
  if (!value || typeof value !== 'object' || Array.isArray(value)) throw new Error('Invalid progress response.')
  return value as Record<string, unknown>
}
function observed(value: unknown) {
  if (!date(value) || Date.now() - Date.parse(String(value)) > 120_000) throw new Error('Progress response is out of date.')
}
export function parseArchiveProgress(value: unknown): ArchiveProgress {
  const result = object(value)
  observed(result.observedAt)
  if (!count(result.storedQuotes) || typeof result.scheduleEnabled !== 'boolean'
    || !optionalDate(result.nextScheduledAt) || !optionalDate(result.lastSuccessfulAt)) throw new Error('Invalid archive progress.')
  if (result.run !== null) {
    const run = object(result.run)
    if (typeof run.id !== 'string' || !states.has(String(run.state)) || !['quotes', 'archive'].includes(String(run.stage))
      || !date(run.startedAt) || !date(run.updatedAt) || !optionalDate(run.completedAt)
      || (run.totalQuotes !== null && !count(run.totalQuotes))
      || !count(run.processedQuotes) || !count(run.succeededQuotes) || !count(run.failedQuotes)) throw new Error('Invalid archive run.')
  }
  return value as ArchiveProgress
}
export function parseModuleProgress(value: unknown): ModuleProgressSnapshot {
  const result = object(value)
  observed(result.observedAt)
  if (!Array.isArray(result.modules)) throw new Error('Invalid module progress.')
  for (const value of result.modules) {
    const run = object(value)
    if (typeof run.module !== 'string' || typeof run.state !== 'string' || !date(run.updatedAt)
      || !optionalDate(run.lastSuccessfulAt)) throw new Error('Invalid module run.')
  }
  return value as ModuleProgressSnapshot
}
export function archiveCaptureKey(data: ArchiveProgress) {
  return JSON.stringify([data.storedQuotes, data.lastSuccessfulAt, data.run?.id, data.run?.succeededQuotes])
}
export function progressIsActive(state: string) { return activeStates.has(state) }
export function archiveProgressLabel(data: ArchiveProgress, now = Date.now()) {
  const run = data.run
  if (!run) return { label: 'Awaiting a Fulcrum pull', tone: 'neutral', active: false }
  const active = progressIsActive(run.state)
  if (active && now - Date.parse(run.updatedAt) > 120_000)
    return { label: 'Progress has not updated recently; completion is unconfirmed', tone: 'warning', active: false }
  const labels: Record<ProgressState, string> = {
    pulling: 'Pulling quotes from Fulcrum', queued: 'Past Estimates capture queued', loading: 'Loading Past Estimates',
    completed: 'Past Estimates capture complete', partial: 'Past Estimates capture partially complete',
    failed: 'Fulcrum pull or archive capture failed', interrupted: 'Archive capture interrupted', superseded: 'Replaced by a newer pull',
  }
  return { label: labels[run.state], tone: run.state === 'completed' ? 'success'
    : ['partial', 'failed', 'interrupted'].includes(run.state) ? 'warning' : 'neutral', active }
}

/** One request at a time; the interval starts only after that request settles. */
export function pollProgress<T>(url: string, parse: (value: unknown) => T, publish: (value: ProgressSnapshot<T>) => void,
  options: { intervalMs?: number; timeoutMs?: number; fetch?: typeof fetch } = {}) {
  let stopped = false
  let controller: AbortController | null = null
  let timer: ReturnType<typeof setTimeout> | undefined
  let timeout: ReturnType<typeof setTimeout> | undefined
  const get = options.fetch ?? fetch
  async function read() {
    controller = new AbortController()
    let timedOut = false
    timeout = setTimeout(() => {
      timedOut = true
      controller?.abort()
      if (!stopped) publish({ data: null, temporarilyUnavailable: true, error: 'Live progress timed out. Retrying automatically.' })
    }, options.timeoutMs ?? 15_000)
    try {
      const response = await get(url, { credentials: 'include', cache: 'no-store', signal: controller.signal })
      if (stopped || timedOut) return
      if (response.status === 401 || response.status === 403) {
        publish({ data: null, error: 'Your account does not have permission to view this progress.' })
        return
      }
      if (!response.ok) throw new Error('Unavailable')
      const data = parse(await response.json())
      if (!stopped && !timedOut) publish({ data, error: null })
    } catch {
      if (!stopped && !timedOut) publish({ data: null, temporarilyUnavailable: true, error: 'Live progress is unavailable. Completion cannot be confirmed. Retrying automatically.' })
    } finally {
      clearTimeout(timeout)
      if (!stopped) timer = setTimeout(() => void read(), options.intervalMs ?? 5_000)
    }
  }
  void read()
  return () => { stopped = true; clearTimeout(timer); clearTimeout(timeout); controller?.abort() }
}
