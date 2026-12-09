import { useEffect, useState } from 'react'
import { Activity, ArrowRight, ChevronRight, Eye, LayoutGrid, Settings2, ShieldCheck, UserRoundPlus } from 'lucide-react'
import { trackerApi } from './api'
import type { AccessOverview } from './types'
import './admin-overview.css'

export interface AdminOverviewLink {
  label: string
  href: string
}

interface AdminOverviewProps {
  canManageUsers: boolean
  canManageGroups: boolean
  canPreviewAccess: boolean
  applicationLinks: readonly AdminOverviewLink[]
  operationLinks: readonly AdminOverviewLink[]
  systemLinks: readonly AdminOverviewLink[]
  permissionsLoading: boolean
}

export default function AdminOverview({
  canManageUsers,
  canManageGroups,
  canPreviewAccess,
  applicationLinks,
  operationLinks,
  systemLinks,
  permissionsLoading,
}: AdminOverviewProps) {
  const [pendingPeople, setPendingPeople] = useState<number | 'unavailable' | null>(null)

  useEffect(() => {
    if (!canManageUsers) return

    const controller = new AbortController()
    void trackerApi<AccessOverview>('/api/admin/access', { signal: controller.signal })
      .then(({ users }) => {
        if (!controller.signal.aborted) setPendingPeople(users.filter((user) => user.isPendingSetup).length)
      })
      .catch(() => {
        if (!controller.signal.aborted) setPendingPeople('unavailable')
      })

    return () => controller.abort()
  }, [canManageUsers])

  let pendingStatus = 'Checking sign-ins…'
  if (pendingPeople === 'unavailable') pendingStatus = 'Setup count unavailable'
  else if (pendingPeople === 0) pendingStatus = 'No accounts awaiting setup'
  else if (pendingPeople !== null) pendingStatus = `${pendingPeople} awaiting setup`

  const accessCards = [
    {
      visible: canManageUsers,
      href: '#/admin/access/people?status=awaiting-setup',
      title: 'People awaiting setup',
      description: 'Review first sign-ins and assign permission groups.',
      icon: UserRoundPlus,
      status: pendingStatus,
    },
    {
      visible: canManageGroups,
      href: '#/admin/access',
      title: 'Permission groups',
      description: 'Manage the permissions shared by a group of people.',
      icon: ShieldCheck,
    },
    {
      visible: canPreviewAccess,
      href: '#/admin/access/preview',
      title: 'Access preview',
      description: 'See which applications a person or group can use.',
      icon: Eye,
    },
  ].filter((card) => card.visible)

  const sections = [
    { id: 'applications', title: 'Application settings', icon: LayoutGrid, links: applicationLinks },
    { id: 'operations', title: 'Operations', icon: Activity, links: operationLinks },
    { id: 'system', title: 'System & integrations', icon: Settings2, links: systemLinks },
  ].filter((section) => section.links.length > 0)

  return (
    <div className="admin-overview">
      {accessCards.length > 0 && (
        <section aria-labelledby="admin-overview-access">
          <h2 id="admin-overview-access">People &amp; access</h2>
          <ul className="admin-overview-grid">
            {accessCards.map(({ href, title, description, icon: Icon, status }) => (
              <li key={href}>
                <a className="admin-overview-card" href={href}>
                  <span className="admin-overview-icon"><Icon size={20} aria-hidden="true" /></span>
                  <ArrowRight className="admin-overview-arrow" size={17} aria-hidden="true" />
                  <strong>{title}</strong>
                  <span className="admin-overview-description">{description}</span>
                  {status && (
                    <span className="admin-overview-setup-status" data-pending={typeof pendingPeople === 'number' && pendingPeople > 0} aria-live="polite">
                      {status}
                    </span>
                  )}
                </a>
              </li>
            ))}
          </ul>
        </section>
      )}

      {sections.length > 0 && (
        <div className="admin-overview-grid admin-overview-settings">
          {sections.map(({ id, title, icon: Icon, links }) => (
            <section key={id} aria-labelledby={`admin-overview-${id}`}>
              <h2 id={`admin-overview-${id}`}>
                <Icon size={17} aria-hidden="true" />
                {title}
              </h2>
              <ul>
                {links.map(({ label, href }) => (
                  <li key={href}>
                    <a href={href}>{label}<ChevronRight size={16} aria-hidden="true" /></a>
                  </li>
                ))}
              </ul>
            </section>
          ))}
        </div>
      )}

      {permissionsLoading && <p className="admin-loading" role="status">Checking Admin permissions…</p>}
      {!permissionsLoading && accessCards.length === 0 && sections.length === 0 && (
        <p className="admin-overview-empty">Your account has no available Admin settings.</p>
      )}
    </div>
  )
}
