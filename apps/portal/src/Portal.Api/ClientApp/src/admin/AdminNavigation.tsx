import { useEffect, useRef, useState } from 'react'
import { ChevronDown, LayoutDashboard, Menu, X } from 'lucide-react'
import { ADMIN_OVERVIEW_HREF } from './adminRoute'
import type { AdminNavigationGroup, AdminNavigationLink } from './adminNavigationModel'

interface AdminNavigationProps {
  currentHref: string
  groups: AdminNavigationGroup[]
}

export default function AdminNavigation({ currentHref, groups }: AdminNavigationProps) {
  const currentGroup = groups.find(({ blocks }) =>
    blocks.some(({ links }) => links.some(({ href }) => href === currentHref)),
  )?.key
  const [openGroup, setOpenGroup] = useState<AdminNavigationGroup['key'] | null>(currentGroup ?? 'access')
  const [expanded, setExpanded] = useState(false)
  const navRef = useRef<HTMLElement>(null)
  const toggleRef = useRef<HTMLButtonElement>(null)

  useEffect(() => {
    setOpenGroup(currentGroup ?? 'access')
  }, [currentGroup, currentHref])

  useEffect(() => {
    const nav = navRef.current
    const link = nav?.querySelector('[aria-current="page"]')
    if (!nav || !link || nav.clientHeight === 0) return

    const { top, bottom } = nav.getBoundingClientRect()
    const active = link.getBoundingClientRect()
    if (active.top < top + 8) nav.scrollTop += active.top - top - 8
    if (active.bottom > bottom - 8) nav.scrollTop += active.bottom - bottom + 8
  }, [currentHref, expanded, openGroup])

  function renderLink({ href, icon: Icon, label }: AdminNavigationLink) {
    const active = href === currentHref
    return (
      <li key={href}>
        <a href={href} aria-current={active ? 'page' : undefined} className="admin-nav-link"
          onClick={() => {
            setExpanded(false)
            if (active) document.getElementById('admin-workspace-title')?.focus()
          }}
        >
          <Icon size={17} aria-hidden="true" />
          <span>{label}</span>
        </a>
      </li>
    )
  }

  return (
    <aside className={expanded ? 'admin-sidebar is-expanded' : 'admin-sidebar'} aria-label="Administration navigation"
      onKeyDown={(event) => {
        if (event.key === 'Escape' && expanded) {
          setExpanded(false)
          toggleRef.current?.focus()
        }
      }}
    >
      <div className="admin-sidebar-heading">
        <strong>Administration</strong>
        <button ref={toggleRef} type="button" className="admin-nav-toggle"
          aria-expanded={expanded} aria-controls="admin-sidebar-body"
          aria-label={expanded ? 'Close admin navigation' : 'Open admin navigation'}
          onClick={() => setExpanded(!expanded)}
        >
          {expanded ? <X size={18} aria-hidden="true" /> : <Menu size={18} aria-hidden="true" />}
          <span>Admin sections</span>
        </button>
      </div>
      <div className="admin-nav-disclosure arda-nav-disclosure" data-open={expanded}>
        <div>
          <nav ref={navRef} className="admin-sidebar-body" id="admin-sidebar-body" aria-label="Admin pages">
            <ul className="admin-nav-list">
              {renderLink({ href: ADMIN_OVERVIEW_HREF, label: 'Overview', icon: LayoutDashboard })}
            </ul>
            {groups.map(({ key, title, blocks }) => {
              const open = key === openGroup
              const id = 'admin-nav-group-' + key
              return (
                <div className="admin-nav-group" key={key} data-current={key === currentGroup || undefined}>
                  <button className="admin-nav-group-toggle" type="button"
                    aria-expanded={open} aria-controls={id}
                    onClick={() => setOpenGroup(open ? null : key)}
                  >
                    <span>{title}</span>
                    <ChevronDown size={16} aria-hidden="true" />
                  </button>
                  <div className="arda-nav-disclosure" id={id} data-open={open} inert={!open}>
                    <div className="admin-nav-group-body">
                      {blocks.map(({ label, links }) => (
                        <div key={label ?? links[0].href}>
                          {label && <p className="admin-nav-group-label">{label}</p>}
                          <ul className="admin-nav-list" aria-label={label}>
                            {links.map(renderLink)}
                          </ul>
                        </div>
                      ))}
                    </div>
                  </div>
                </div>
              )
            })}
          </nav>
        </div>
      </div>
    </aside>
  )
}
