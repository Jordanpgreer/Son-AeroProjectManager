import React from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { afterAll, describe, expect, it, vi } from 'vitest'
import AdminNavigation from '../src/admin/AdminNavigation'
import { buildAdminNavigation } from '../src/admin/adminNavigationModel'
import { parseAdminRoute } from '../src/admin/adminRoute'
import { isAdminHash } from '../src/admin/api'

vi.hoisted(() => {
  vi.stubGlobal('window', {
    location: { hostname: 'localhost', origin: 'http://localhost:5140', protocol: 'http:' },
  })
})
afterAll(() => vi.unstubAllGlobals())

type Permissions = Parameters<typeof buildAdminNavigation>[0]

function navigationFor(overrides: Partial<Permissions> = {}) {
  return buildAdminNavigation({
    isArdaAdmin: true,
    canSeeBenny: true,
    canManageGroups: true,
    canManageUsers: true,
    canPreviewAccess: true,
    canOpenTrackerSection: () => true,
    canViewEngineeringSettings: true,
    canManageEstimating: true,
    canViewQualitySettings: true,
    canManageQualityTeams: true,
    canImportQualityShipments: false,
    ...overrides,
  })
}

function hrefs({ groups }: ReturnType<typeof navigationFor>) {
  return groups.flatMap(({ blocks }) => blocks.flatMap(({ links }) => links.map(({ href }) => href)))
}

describe('Admin navigation', () => {
  it('links to the Quality import independently of access to other Quality settings', () => {
    const navigation = navigationFor({ canViewQualitySettings: false, canImportQualityShipments: true })

    expect(hrefs(navigation)).toContain('#/admin/quality-assurance/shipping-import')
    expect(hrefs(navigation)).not.toContain('#/admin/quality-assurance/assignment-rules')
    expect(hrefs(navigation)).not.toContain('#/admin/quality-assurance/teams')
    expect(navigation.applicationLinks).toContainEqual({
      label: 'Quality Assurance', href: '#/admin/quality-assurance/shipping-import',
    })
  })

  it('requires the shipping import grant even for users with Quality settings access', () => {
    expect(hrefs(navigationFor())).not.toContain('#/admin/quality-assurance/shipping-import')
  })

  it('opens the current group and marks just the selected page current', () => {
    const markup = renderToStaticMarkup(<AdminNavigation
      currentHref="#/admin/project-tracker/work-centers"
      groups={navigationFor().groups}
    />)

    expect(markup).toMatch(/href="#\/admin\/project-tracker\/work-centers" aria-current="page"/)
    expect(markup).toContain('aria-expanded="true" aria-controls="admin-nav-group-applications"')
    expect(markup).toContain('href="#/admin/access/people"')
    expect(markup).toContain('href="#/admin"')
    expect(markup.match(/aria-current="page"/g)).toHaveLength(1)
  })

  it('omits destinations and groups with no allowed pages, including links from the overview', () => {
    const navigation = navigationFor({
      isArdaAdmin: false,
      canManageGroups: false,
      canManageUsers: false,
      canPreviewAccess: false,
      canOpenTrackerSection: (section) => section === 'work-centers',
      canViewEngineeringSettings: false,
      canManageEstimating: false,
      canViewQualitySettings: false,
      canSeeBenny: false,
    })

    expect(hrefs(navigation)).toEqual(['#/admin/project-tracker/work-centers'])
    expect(navigation.groups.map(({ key }) => key)).toEqual(['applications'])
    expect(navigation.applicationLinks).toEqual([{ label: 'Project Tracker', href: '#/admin/project-tracker/work-centers' }])
  })

  it('requires the separate Benny visibility grant even for Arda administrators', () => {
    expect(hrefs(navigationFor({ canSeeBenny: false }))).toContain('#/admin/errors/overview')
    expect(hrefs(navigationFor({ canSeeBenny: false }))).not.toContain('#/admin/benny/settings')
    expect(hrefs(navigationFor())).toContain('#/admin/benny/settings')
  })

  it('gives the narrow-screen navigation toggle a named controlled region', () => {
    const markup = renderToStaticMarkup(<AdminNavigation currentHref="#/admin" groups={navigationFor().groups} />)

    expect(markup).toMatch(/<button\b[^>]*aria-expanded="false"[^>]*aria-controls="admin-sidebar-body"[^>]*aria-label="Open admin navigation"/)
    expect(markup).toContain('id="admin-sidebar-body" aria-label="Admin pages"')
    expect(markup).toContain('href="#/admin" aria-current="page"')
  })
})

describe('Admin routes', () => {
  it('opens the overview from the Admin entry and preserves explicit group links', () => {
    expect(parseAdminRoute('#/admin')).toMatchObject({ module: 'overview', href: '#/admin' })
    expect(parseAdminRoute('#/admin/access')).toMatchObject({ section: 'groups', href: '#/admin/access' })
    expect(isAdminHash('#/admin?source=portal')).toBe(true)
    expect(isAdminHash('#/administrator')).toBe(false)
  })

  it('keeps existing shortcuts and preserves a People filter or RAID query when canonicalizing', () => {
    expect(parseAdminRoute('#/admin/people?status=awaiting-setup')).toMatchObject({
      section: 'people', href: '#/admin/access/people', query: '?status=awaiting-setup',
    })
    expect(parseAdminRoute('#/admin/hub')).toMatchObject({ section: 'preview', href: '#/admin/access/preview' })
    expect(parseAdminRoute('#/admin/raid-log/board?item=4')).toMatchObject({
      href: '#/admin/raid-log/board', query: '?item=4',
    })
  })
})
