// @vitest-environment happy-dom
import React, { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import ArchiveProgressIndicator from '../src/ArchiveProgressIndicator'
import { pollProgress, type ArchiveProgress } from '../src/archiveProgress'

let host: HTMLDivElement
let root: Root
const endpoint = '/api/past-estimates/progress'
function sample(state: NonNullable<ArchiveProgress['run']>['state'] = 'loading', ready = 2): ArchiveProgress {
  const now = new Date().toISOString()
  return { observedAt: now, storedQuotes: ready, scheduleEnabled: true, nextScheduledAt: now, lastSuccessfulAt: null,
    run: { id: 'run-1', trigger: 'manual', state, stage: 'archive', startedAt: now, updatedAt: now,
      completedAt: null, totalQuotes: 4, processedQuotes: ready, succeededQuotes: ready, failedQuotes: 0, message: '' } }
}
const json = (value: unknown) => new Response(JSON.stringify(value), { status: 200, headers: { 'Content-Type': 'application/json' } })
beforeEach(() => {
  ;(globalThis as typeof globalThis & { IS_REACT_ACT_ENVIRONMENT: boolean }).IS_REACT_ACT_ENVIRONMENT = true
  vi.useFakeTimers()
  host = document.createElement('div'); document.body.append(host); root = createRoot(host)
})
afterEach(async () => {
  await act(async () => root.unmount())
  host.remove(); vi.useRealTimers(); vi.unstubAllGlobals()
})

it('reports partial readiness and refreshes captures without treating a new observation as changed data', async () => {
  const fetcher = vi.fn().mockResolvedValueOnce(json(sample())).mockResolvedValueOnce(json(sample()))
    .mockResolvedValueOnce(json({ ...sample('partial', 3), run: { ...sample('partial', 3).run, failedQuotes: 1, message: 'Some quotes could not be captured. The next pull will retry.' } }))
  vi.stubGlobal('fetch', fetcher)
  const changed = vi.fn()
  await act(async () => root.render(<ArchiveProgressIndicator endpoint={endpoint} accountKey="a" onCaptureChange={changed} />))
  expect(host.textContent).toContain('2 of 4 quotes ready')
  expect(host.querySelector('progress')?.value).toBe(2)
  await act(async () => vi.advanceTimersByTimeAsync(5_000))
  expect(changed).not.toHaveBeenCalled()
  await act(async () => vi.advanceTimersByTimeAsync(5_000))
  expect(changed).toHaveBeenCalledTimes(1)
  expect(host.textContent).toContain('partially complete')
  expect(host.textContent).toContain('1 could not be captured')
  expect(host.textContent).toContain('The next pull will retry.')
  expect(host.querySelector('progress')).toBeNull()
})

it('clears a previously successful display after failure and recovers on the next poll', async () => {
  const fetcher = vi.fn().mockResolvedValueOnce(json(sample('completed', 4)))
    .mockRejectedValueOnce(new Error('private server failure')).mockResolvedValueOnce(json(sample('pulling', 0)))
  vi.stubGlobal('fetch', fetcher)
  await act(async () => root.render(<ArchiveProgressIndicator endpoint={endpoint} accountKey="a" />))
  expect(host.textContent).toContain('capture complete')
  await act(async () => vi.advanceTimersByTimeAsync(5_000))
  expect(host.textContent).toContain('Completion cannot be confirmed')
  expect(host.textContent).not.toContain('capture complete')
  expect(host.textContent).not.toContain('private server failure')
  await act(async () => vi.advanceTimersByTimeAsync(5_000))
  expect(host.textContent).toContain('Pulling quotes from Fulcrum')
  expect(host.textContent).not.toContain('unavailable')
})

it('hides the transient progress banner on Past Estimates and resumes after a successful retry', async () => {
  vi.stubGlobal('fetch', vi.fn().mockRejectedValueOnce(new Error('offline')).mockResolvedValueOnce(json(sample())))
  await act(async () => root.render(<ArchiveProgressIndicator endpoint={endpoint} accountKey="a" hideUnavailable />))
  expect(host.childElementCount).toBe(0)
  await act(async () => vi.advanceTimersByTimeAsync(5_000))
  expect(host.textContent).toContain('2 of 4 quotes ready')
})

it('shows denied permission clearly without displaying previous counts', async () => {
  vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response('', { status: 403 })))
  await act(async () => root.render(<ArchiveProgressIndicator endpoint={endpoint} accountKey="a" />))
  expect(host.textContent).toContain('does not have permission')
  expect(host.textContent).not.toContain('quotes stored')
})

it('masks old account status immediately and ignores late responses after account changes and unmount', async () => {
  const requests: { signal: AbortSignal; resolve: (value: Response) => void }[] = []
  const fetcher = vi.fn((_url: string, init: RequestInit) => new Promise<Response>(resolve => requests.push({ signal: init.signal as AbortSignal, resolve })))
  vi.stubGlobal('fetch', fetcher)
  const changed = vi.fn()
  await act(async () => root.render(<ArchiveProgressIndicator endpoint={endpoint} accountKey="a" onCaptureChange={changed} />))
  await act(async () => root.render(<ArchiveProgressIndicator endpoint={endpoint} accountKey="b" onCaptureChange={changed} />))
  expect(requests[0].signal.aborted).toBe(true)
  await act(async () => requests[0].resolve(json(sample('completed', 99))))
  expect(host.textContent).not.toContain('99')
  await act(async () => requests[1].resolve(json(sample('loading', 1))))
  expect(host.textContent).toContain('1 of 4')
  expect(changed).not.toHaveBeenCalled()
  await act(async () => root.render(<div />))
  expect(requests[1].signal.aborted).toBe(true)
  await act(async () => vi.advanceTimersByTimeAsync(20_000))
  expect(fetcher).toHaveBeenCalledTimes(2)
})

it('does not overlap slow requests, times out honestly, and waits for settlement before retrying', async () => {
  const publish = vi.fn()
  let resolve!: (value: Response) => void
  let signal!: AbortSignal
  const fetcher = vi.fn((_url: string | URL | Request, init?: RequestInit) => {
    signal = init!.signal as AbortSignal
    return new Promise<Response>(done => { resolve = done })
  })
  const stop = pollProgress(endpoint, value => value, publish, { fetch: fetcher as typeof fetch })
  await vi.advanceTimersByTimeAsync(20_000)
  expect(fetcher).toHaveBeenCalledTimes(1)
  expect(signal.aborted).toBe(true)
  expect(publish.mock.lastCall?.[0].error).toContain('timed out')
  resolve(json(sample('completed')))
  await vi.advanceTimersByTimeAsync(4_999)
  expect(fetcher).toHaveBeenCalledTimes(1)
  await vi.advanceTimersByTimeAsync(1)
  expect(fetcher).toHaveBeenCalledTimes(2)
  stop()
  expect(signal.aborted).toBe(true)
})

it('keeps global module failure distinct from a completed archive and omits unknown module labels', async () => {
  const now = new Date().toISOString()
  vi.stubGlobal('fetch', vi.fn((url: string) => Promise.resolve(json(url === endpoint ? sample('completed', 4) : {
    observedAt: now, modules: [
      { module: 'project-tracker', state: 'failed', updatedAt: now, lastSuccessfulAt: null, message: 'Pull failed. Try again later.' },
      { module: 'secret-internal-name', state: 'completed', updatedAt: now, lastSuccessfulAt: null },
    ],
  }))))
  await act(async () => root.render(<ArchiveProgressIndicator endpoint={endpoint} modulesEndpoint="/api/fulcrum-sync/progress" accountKey="a" />))
  expect(host.textContent).toContain('Past Estimates capture complete')
  expect(host.textContent).toContain('Project TrackerFailed')
  expect(host.textContent).toContain('Pull failed. Try again later.')
  expect(host.textContent).toContain('Latest pull per module')
  expect(host.textContent).not.toContain('secret-internal-name')
})
