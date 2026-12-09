import { ChevronDown } from 'lucide-react'
import type { UserDraft } from './accessPeople'
import type { AccessGroup, RegisteredUser } from './types'

interface AccessPersonRowProps {
  user: RegisteredUser
  groups: AccessGroup[]
  currentAccountName: string | null
  draft: UserDraft
  disabled: boolean
  onChange: (update: (draft: UserDraft) => UserDraft) => void
}

function accountKey(value: string | null) {
  return value?.trim().replaceAll('/', '\\').toLowerCase() ?? ''
}

function initials(name: string) {
  const words = name.trim().split(/\s+/).filter(Boolean)
  if (!words.length) return '?'
  return `${words[0][0]}${words.length > 1 ? words.at(-1)?.[0] : words[0][1] ?? ''}`.toUpperCase()
}

function formatLastSeen(value: string) {
  const date = new Date(value)
  if (!Number.isFinite(date.getTime()) || date.getUTCFullYear() <= 1970) return null
  return new Intl.DateTimeFormat('en-US', { month: 'short', day: 'numeric', year: 'numeric' }).format(date)
}

export default function AccessPersonRow({ user, groups, currentAccountName, draft, disabled, onChange }: AccessPersonRowProps) {
  const displayName = draft.displayName.trim() || user.displayName
  const isCurrent = accountKey(currentAccountName) === accountKey(user.accountName)
  const lastSeen = formatLastSeen(user.lastSeenAt)

  return (
    <li>
      <details className="admin-user-card">
        <summary>
          <span className="admin-user-avatar" aria-hidden="true">{initials(displayName)}</span>
          <span className="admin-user-identity">
            <strong>
              <span>{displayName}</span>
              {isCurrent && <small>You</small>}
              {user.isPendingSetup && <small className="pending">Awaiting setup</small>}
              {!draft.isActive && <small className="inactive">Inactive</small>}
            </strong>
            <span>{user.accountName}</span>
          </span>
          <span className="access-person-details">
            <span>{user.isPendingSetup ? 'No access assigned' : `${draft.groupIds.length} ${draft.groupIds.length === 1 ? 'group' : 'groups'}`}</span>
            {lastSeen
              ? <time dateTime={user.lastSeenAt}>{user.isPendingSetup ? 'First signed in ' : 'Last seen '}{lastSeen}</time>
              : <span>Never signed in</span>}
          </span>
          <ChevronDown size={17} aria-hidden="true" />
        </summary>
        <div className="admin-user-card-body">
          <label className="admin-display-name-field">
            <span>Application display name</span>
            <input
              type="text"
              value={draft.displayName}
              maxLength={160}
              disabled={disabled}
              onChange={(event) => onChange((current) => ({ ...current, displayName: event.target.value }))}
            />
            <small>This is how the user&apos;s name appears throughout Project Tracker.</small>
          </label>
          <fieldset>
            <legend>Shared groups</legend>
            {groups.map((group) => (
              <label className="admin-check-row compact" key={group.id}>
                <input
                  type="checkbox"
                  checked={draft.groupIds.includes(group.id)}
                  disabled={disabled}
                  onChange={(event) => onChange((current) => ({
                    ...current,
                    groupIds: (event.target.checked
                      ? [...current.groupIds, group.id]
                      : current.groupIds.filter((id) => id !== group.id))
                      .filter((id, index, values) => values.indexOf(id) === index)
                      .sort((a, b) => a - b),
                  }))}
                />
                <span><strong>{group.name}</strong><small>{group.description}</small></span>
              </label>
            ))}
          </fieldset>
          <label className="admin-active-toggle">
            <input
              type="checkbox"
              checked={draft.isActive}
              disabled={disabled}
              onChange={(event) => onChange((current) => ({ ...current, isActive: event.target.checked }))}
            />
            <span>Account active</span>
          </label>
        </div>
      </details>
    </li>
  )
}
