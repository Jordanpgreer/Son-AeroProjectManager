// @vitest-environment happy-dom
import React, { act } from 'react'
import { createRoot } from 'react-dom/client'
import { expect, it, vi } from 'vitest'
import AccessPanel from '../src/admin/AccessPanel'
import { trackerApi } from '../src/admin/api'
import type { AccessOverview } from '../src/admin/types'

vi.mock('../src/admin/api', () => ({ trackerApi: vi.fn(), toErrorMessage: (error: Error) => error.message }))

it('refreshes navigation permissions after a partial save and retries only the remaining edit', async () => {
  const host = document.createElement('div')
  document.body.append(host)
  const root = createRoot(host)
  const onAccessChanged = vi.fn()
  const api = vi.mocked(trackerApi)
  const previousHash = window.location.hash
  const reactEnvironment = globalThis as typeof globalThis & { IS_REACT_ACT_ENVIRONMENT?: boolean }
  const previousActEnvironment = reactEnvironment.IS_REACT_ACT_ENVIRONMENT
  reactEnvironment.IS_REACT_ACT_ENVIRONMENT = true
  window.history.replaceState(null, '', '#/admin/access/people')

  const overview: AccessOverview = {
    groups: [],
    permissions: [],
    users: ['Alex', 'Morgan'].map((displayName, index) => ({
      id: index + 1, displayName, accountName: `SON4L\\${displayName}`, isActive: true,
      lastSeenAt: '2026-09-08T00:00:00Z', groupIds: [], isPendingSetup: false,
    })),
  }
  let rejectSecond = true
  api.mockImplementation(async (path, init) => {
    if (path === '/api/admin/access') return { ...overview, users: [...overview.users] }
    if (path === '/api/admin/users/2' && rejectSecond) throw new Error('Second change failed.')
    const updated = JSON.parse(String(init?.body)) as AccessOverview['users'][number]
    overview.users[updated.id - 1] = updated
    return updated
  })

  try {
    await act(async () => root.render(<AccessPanel view="people" currentAccountName={null} canManageUsers canManageGroups onAccessChanged={onAccessChanged} />))
    const toggles = host.querySelectorAll<HTMLInputElement>('.admin-active-toggle input')
    await act(async () => { for (const toggle of toggles) toggle.click() })
    const saveButton = host.querySelector<HTMLButtonElement>('.admin-save-bar button')!
    await act(async () => saveButton.click())
    expect(onAccessChanged).toHaveBeenCalledTimes(1)
    expect(host.querySelector('[role=alert]')?.textContent).toContain('Second change failed.')
    expect(host.querySelector('.admin-save-bar')?.textContent).toContain('1 pending change')

    rejectSecond = false
    await act(async () => saveButton.click())
    expect(onAccessChanged).toHaveBeenCalledTimes(2)
    expect(api.mock.calls.filter(([, init]) => init?.method === 'PUT').map(([path]) => path)).toEqual([
      '/api/admin/users/1', '/api/admin/users/2', '/api/admin/users/2',
    ])
    expect(host.querySelector('.admin-save-bar')).toBeNull()
  } finally {
    await act(async () => root.unmount())
    host.remove()
    window.history.replaceState(null, '', previousHash || '/')
    reactEnvironment.IS_REACT_ACT_ENVIRONMENT = previousActEnvironment
    api.mockReset()
  }
})
