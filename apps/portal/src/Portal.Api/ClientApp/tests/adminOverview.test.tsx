// @vitest-environment happy-dom
import React, { act, type ComponentProps } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import AdminOverview from '../src/admin/AdminOverview'
import { trackerApi } from '../src/admin/api'

vi.mock('../src/admin/api', () => ({ trackerApi: vi.fn() }))

const props: ComponentProps<typeof AdminOverview> = {
  canManageUsers: true,
  canManageGroups: true,
  canPreviewAccess: true,
  applicationLinks: [{ label: 'Estimating', href: '#/admin/estimating/overview' }],
  operationLinks: [],
  systemLinks: [],
  permissionsLoading: false,
}

let host: HTMLDivElement
let root: Root

beforeEach(() => {
  vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true)
  vi.resetAllMocks()
  host = document.createElement('div')
  document.body.append(host)
  root = createRoot(host)
})

afterEach(async () => {
  await act(async () => root.unmount())
  host.remove()
  vi.unstubAllGlobals()
})

it('links to the setup filter and counts only accounts awaiting setup', async () => {
  vi.mocked(trackerApi).mockResolvedValue({ users: [
    { isPendingSetup: true }, { isPendingSetup: false }, { isPendingSetup: true },
  ] })

  await act(async () => root.render(<AdminOverview {...props} />))

  const link = host.querySelector('a[href="#/admin/access/people?status=awaiting-setup"]')
  expect(link?.textContent).toContain('2 awaiting setup')
  expect(host.textContent).toContain('Estimating')
  expect(host.textContent).not.toContain('Operations')
})

it('omits unavailable access tasks and skips the people request', async () => {
  await act(async () => root.render(<AdminOverview {...props} canManageUsers={false} canManageGroups={false} />))

  expect(trackerApi).not.toHaveBeenCalled()
  expect(host.textContent).not.toContain('People awaiting setup')
  expect(host.textContent).not.toContain('Permission groups')
  expect(host.textContent).toContain('Access preview')
})

it('keeps the setup link usable when the count fails', async () => {
  vi.mocked(trackerApi).mockRejectedValue(new Error('Service unavailable'))

  await act(async () => root.render(<AdminOverview {...props} />))

  const link = host.querySelector('a[href="#/admin/access/people?status=awaiting-setup"]')
  expect(link?.textContent).toContain('Setup count unavailable')
})
