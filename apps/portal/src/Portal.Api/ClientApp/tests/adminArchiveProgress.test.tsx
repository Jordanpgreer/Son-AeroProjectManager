// @vitest-environment happy-dom
import React, { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import PastEstimatesBackupPanel from '../src/admin/PastEstimatesBackupPanel'
import IntegrationCredentialsPanel from '../src/admin/IntegrationCredentialsPanel'
import { estimatingAdminApi } from '../src/admin/estimatingApi'
import { portalApi } from '../src/admin/api'
import { projectTrackerAdminApi } from '../src/admin/projectTrackerApi'
import { qualityAdminApi } from '../src/admin/qualityApi'

vi.mock('../src/admin/estimatingApi', () => ({ estimatingAdminApi: vi.fn() }))
vi.mock('../src/admin/api', () => ({ portalApi: vi.fn(), toErrorMessage: () => 'Request unavailable.' }))
vi.mock('../src/admin/projectTrackerApi', () => ({ projectTrackerAdminApi: vi.fn() }))
vi.mock('../src/admin/qualityApi', () => ({ qualityAdminApi: vi.fn() }))
let host: HTMLDivElement
let root: Root
let ready: number
function progress() {
  const now = new Date().toISOString()
  return { observedAt: now, storedQuotes: ready, scheduleEnabled: false, nextScheduledAt: null, lastSuccessfulAt: null,
    run: { id: 'run-1', trigger: 'scheduled', state: 'loading', stage: 'archive', startedAt: now, updatedAt: now,
      completedAt: null, totalQuotes: 10, processedQuotes: ready, succeededQuotes: ready, failedQuotes: 0, message: '' } }
}
beforeEach(() => {
  ;(globalThis as typeof globalThis & { IS_REACT_ACT_ENVIRONMENT: boolean }).IS_REACT_ACT_ENVIRONMENT = true
  vi.useFakeTimers(); vi.resetAllMocks(); ready = 2
  vi.stubGlobal('fetch', vi.fn((url: string) => Promise.resolve(new Response(JSON.stringify(url.endsWith('/fulcrum-sync/progress')
    ? { observedAt: new Date().toISOString(), modules: [] } : progress()), { status: 200 }))))
  host = document.createElement('div'); document.body.append(host); root = createRoot(host)
})
afterEach(async () => { await act(async () => root.unmount()); host.remove(); vi.useRealTimers(); vi.unstubAllGlobals() })

it('refreshes backup coverage as capture advances while preserving its download control', async () => {
  vi.mocked(estimatingAdminApi).mockImplementation(async () => ({ storedQuotes: ready, lastFullPullQuotes: ready,
    lastFullPullUtc: null }) as never)
  await act(async () => root.render(<PastEstimatesBackupPanel accountKey="a" />))
  const download = host.querySelector('a')
  expect(host.textContent).toContain('Fulcrum returned 2 quotes')
  ready = 3
  await act(async () => vi.advanceTimersByTimeAsync(5_000))
  expect(estimatingAdminApi).toHaveBeenCalledTimes(2)
  expect(host.textContent).toContain('Fulcrum returned 3 quotes')
  expect(host.querySelector('a')).toBe(download)
})

it('names the executing module and reports partial requests separately from archive readiness', async () => {
  vi.mocked(portalApi).mockResolvedValue({ activeProvider: 'Fulcrum', supportedProviders: ['Fulcrum'], credentials: [{
    credentialKey: 'fulcrum-public-api', displayName: 'Fulcrum Public API', updatedAt: new Date().toISOString(),
    updatedBy: 'Admin', lastUsedAt: null, expiresAt: null, lastTestedAt: null,
  }] })
  let finish!: (value: unknown) => void
  vi.mocked(estimatingAdminApi).mockImplementation(() => new Promise(resolve => { finish = resolve }) as never)
  vi.mocked(projectTrackerAdminApi).mockRejectedValue(new Error('private upstream detail'))
  vi.mocked(qualityAdminApi).mockResolvedValue({ updatedRecords: 5 })
  await act(async () => root.render(<IntegrationCredentialsPanel accountKey="admin" />))
  const button = [...host.querySelectorAll('button')].find(item => item.textContent?.includes('Pull Fulcrum data globally'))!
  await act(async () => button.click())
  expect(host.textContent).toContain('Pulling Estimating quotes')
  expect(button.disabled).toBe(true)
  await act(async () => finish({ recordsReceived: 10, newRecords: 1, updatedRecords: 2 }))
  expect(host.textContent).toContain('Module pulls partially completed')
  expect(host.textContent).toContain('Past Estimates readiness is shown separately')
  expect(host.textContent).toContain('Some Fulcrum pulls failed')
  expect(host.textContent).not.toContain('global pull completed')
  expect(host.textContent).not.toContain('private upstream detail')
  expect(button.disabled).toBe(false)
})
