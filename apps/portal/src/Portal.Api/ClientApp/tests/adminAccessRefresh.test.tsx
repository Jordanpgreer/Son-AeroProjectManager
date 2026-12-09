// @vitest-environment happy-dom
import React, { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import AdminConsole from '../src/admin/AdminConsole'
import { trackerApi, TrackerApiError } from '../src/admin/api'
import type { AccessOverview } from '../src/admin/types'

vi.mock('../src/admin/api', async importOriginal => ({
  ...await importOriginal<typeof import('../src/admin/api')>(), trackerApi: vi.fn(),
}))
let host: HTMLDivElement
let root: Root
let priorHash: string
let overview: AccessOverview
let permissionReads: number
let refreshFailure: number | 'revoked' | null
let rejectSecondWrite: boolean
const api = vi.mocked(trackerApi)

beforeEach(() => {
  vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true)
  priorHash = window.location.hash
  window.history.replaceState(null, '', '#/admin/access/people')
  host = document.createElement('div'); document.body.append(host); root = createRoot(host)
  permissionReads = 0; refreshFailure = 0; rejectSecondWrite = true
  overview = { groups: [], permissions: [], users: ['Alex', 'Morgan'].map((displayName, index) => ({
    id: index + 1, displayName, accountName: `SON4L\\${displayName}`, isActive: true,
    lastSeenAt: '2026-12-09T00:00:00Z', groupIds: [], isPendingSetup: false,
  })) }
  api.mockReset()
  api.mockImplementation(async (path, init) => {
    if (path === '/api/me') {
      permissionReads++
      if (permissionReads > 1 && typeof refreshFailure === 'number') throw new TrackerApiError('Unavailable', refreshFailure)
      return { accountName: 'SON4L\\Admin', displayName: 'Admin', isRegistered: true, isActive: true,
        groups: [], permissions: permissionReads > 1 && refreshFailure === 'revoked' ? [] : ['access.manageUsers'], canEdit: true, isAdmin: true }
    }
    if (path === '/api/admin/access') return structuredClone(overview)
    if (path === '/api/admin/users/2' && rejectSecondWrite) throw new Error('Second change failed.')
    const updated = JSON.parse(String(init?.body)) as AccessOverview['users'][number]
    overview.users[updated.id - 1] = updated
    return updated
  })
})
afterEach(async () => {
  await act(async () => root.unmount())
  host.remove(); window.history.replaceState(null, '', priorHash || '/'); vi.unstubAllGlobals()
})
async function partialSave() {
  await act(async () => root.render(<AdminConsole locationHash="#/admin/access/people" currentAccountName="SON4L\\Admin"
    currentPortalRole="Admin" onPreviewAccess={() => {}} onPreviewWalkthrough={async () => {}} />))
  const toggles = host.querySelectorAll<HTMLInputElement>('.admin-active-toggle input')
  await act(async () => { for (const toggle of toggles) toggle.click() })
  await act(async () => host.querySelector<HTMLButtonElement>('.admin-save-bar button')!.click())
}

it('retains remaining drafts after transient permission-refresh failure, blocks saves, and retries safely', async () => {
  await partialSave()
  expect(host.querySelector('.admin-permission-error')?.textContent).toContain('Your unsaved edits are kept')
  expect(host.querySelector('.admin-save-bar')?.textContent).toContain('1 pending change')
  const pendingInput = host.querySelectorAll<HTMLInputElement>('.admin-active-toggle input')[1]
  expect(pendingInput.checked).toBe(false)
  expect(pendingInput.disabled).toBe(true)
  expect(host.querySelector<HTMLButtonElement>('.admin-save-bar button')?.disabled).toBe(true)
  const writes = () => api.mock.calls.filter(([, init]) => init?.method === 'PUT').map(([path]) => path)
  expect(writes()).toEqual(['/api/admin/users/1', '/api/admin/users/2'])

  refreshFailure = null
  await act(async () => host.querySelector<HTMLButtonElement>('.admin-permission-error button')!.click())
  expect(host.querySelectorAll('.admin-active-toggle input')[1]).toBe(pendingInput)
  expect(pendingInput.checked).toBe(false)
  expect(pendingInput.disabled).toBe(false)
  rejectSecondWrite = false
  await act(async () => host.querySelector<HTMLButtonElement>('.admin-save-bar button')!.click())
  expect(writes()).toEqual(['/api/admin/users/1', '/api/admin/users/2', '/api/admin/users/2'])
  expect(host.querySelector('.admin-save-bar')).toBeNull()
})

it.each([401, 403, 'revoked'] as const)('does not retain the editor when permission is explicitly denied: %s', async denial => {
  refreshFailure = denial
  await partialSave()
  expect(host.querySelector('.access-management')).toBeNull()
  expect(host.querySelector('.admin-save-bar')).toBeNull()
})
