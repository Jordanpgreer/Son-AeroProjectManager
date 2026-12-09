import { useEffect, useMemo, useRef, useState } from 'react'
import type { FormEvent } from 'react'
import {
  AlertTriangle,
  CheckCircle2,
  Plus,
  Save,
  Search,
} from 'lucide-react'
import { toErrorMessage, trackerApi } from './api'
import { filterPeopleForSetup, peopleStatusFromHash } from './accessPeople'
import type { PeopleStatusFilter, UserDraft } from './accessPeople'
import { GroupCreationWizard, GroupEditor } from './AccessGroupManagement'
import type { AccessGroupTemplate, NewAccessGroup } from './AccessGroupManagement'
import AccessPersonRow from './AccessPersonRow'
import { useUnsavedChangesGuard } from './workflow/useWorkflowLeaveGuard'
import type {
  AccessGroup,
  AccessOverview,
  RegisteredUser,
} from './types'

function sameNumbers(left: number[], right: number[]) {
  return left.length === right.length && left.every((value, index) => value === right[index])
}

function sameStrings(left: string[], right: string[]) {
  return left.length === right.length && left.every((value, index) => value === right[index])
}

export default function AccessPanel({
  currentAccountName,
  canManageUsers,
  canManageGroups,
  view,
  onAccessChanged,
  verificationBlocked = false,
}: {
  currentAccountName: string | null
  canManageUsers: boolean
  canManageGroups: boolean
  view: 'people' | 'groups'
  onAccessChanged?: () => void
  verificationBlocked?: boolean
}) {
  const [overview, setOverview] = useState<AccessOverview | null>(null)
  const [loading, setLoading] = useState(true)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  const [search, setSearch] = useState('')
  const [peopleStatus, setPeopleStatus] = useState<PeopleStatusFilter>(() => peopleStatusFromHash(window.location.hash))
  const [groupSearch, setGroupSearch] = useState('')
  const [userDrafts, setUserDrafts] = useState<Record<number, UserDraft>>({})
  const [groupDrafts, setGroupDrafts] = useState<Record<number, string[]>>({})
  const [newUser, setNewUser] = useState({ accountName: '', displayName: '' })
  const [showNewUser, setShowNewUser] = useState(false)
  const [creatingUser, setCreatingUser] = useState(false)
  const [showGroupWizard, setShowGroupWizard] = useState(false)
  const [groupTemplate, setGroupTemplate] = useState<AccessGroupTemplate | null>(null)
  const [creatingGroup, setCreatingGroup] = useState(false)
  const [deletingGroupId, setDeletingGroupId] = useState<number | null>(null)
  const leaveDialogRef = useRef<HTMLDialogElement>(null)
  const addAccountRef = useRef<HTMLButtonElement>(null)
  const addGroupRef = useRef<HTMLButtonElement>(null)
  const mutating = verificationBlocked || saving || creatingUser || creatingGroup || deletingGroupId !== null

  async function load(preserveDrafts = false) {
    setLoading(true)
    setError(null)
    try {
      const next = await trackerApi<AccessOverview>('/api/admin/access')
      setOverview(next)
      setUserDrafts((current) => Object.fromEntries(next.users.map((user) => [
        user.id,
        preserveDrafts && current[user.id]
          ? current[user.id]
          : {
              displayName: user.displayName,
              groupIds: [...user.groupIds].sort((a, b) => a - b),
              isActive: user.isActive,
            },
      ])))
      setGroupDrafts((current) => Object.fromEntries(next.groups.map((group) => [
        group.id,
        preserveDrafts && current[group.id]
          ? current[group.id]
          : [...group.permissions].sort((a, b) => a.localeCompare(b)),
      ])))
    } catch (cause) {
      setError(toErrorMessage(cause))
    } finally {
      setLoading(false)
    }
  }

  useEffect(() => {
    void load()
  }, [])

  useEffect(() => {
    const syncPeopleStatus = () => setPeopleStatus(peopleStatusFromHash(window.location.hash))
    window.addEventListener('hashchange', syncPeopleStatus)
    return () => window.removeEventListener('hashchange', syncPeopleStatus)
  }, [])

  const dirtyUserIds = useMemo(() => (overview?.users ?? []).filter((user) => {
    const draft = userDrafts[user.id]
    return draft && (
      draft.displayName.trim() !== user.displayName
      || draft.isActive !== user.isActive
      || !sameNumbers(draft.groupIds, [...user.groupIds].sort((a, b) => a - b))
    )
  }).map((user) => user.id), [overview, userDrafts])

  const dirtyGroupIds = useMemo(() => (overview?.groups ?? []).filter((group) => {
    const draft = groupDrafts[group.id]
    return draft && !sameStrings(
      draft,
      [...group.permissions].sort((a, b) => a.localeCompare(b)),
    )
  }).map((group) => group.id), [groupDrafts, overview])

  const pendingCount = dirtyUserIds.length + dirtyGroupIds.length
  const leaveGuard = useUnsavedChangesGuard(pendingCount > 0)
  const filteredUsers = filterPeopleForSetup(overview?.users ?? [], search, peopleStatus)
  const pendingSetupCount = (overview?.users ?? []).filter((user) => user.isPendingSetup).length
  const filteredGroups = (overview?.groups ?? []).filter((group) => {
    const query = groupSearch.trim().toLowerCase()
    return !query
      || group.name.toLowerCase().includes(query)
      || group.description?.toLowerCase().includes(query)
  })

  useEffect(() => {
    if (leaveGuard.destination) {
      leaveDialogRef.current?.showModal()
      leaveDialogRef.current?.querySelector<HTMLButtonElement>('[data-primary-action]')?.focus()
    } else {
      leaveDialogRef.current?.close()
    }
  }, [leaveGuard.destination])

  function updateUser(id: number, update: (draft: UserDraft) => UserDraft) {
    setUserDrafts((current) => {
      const draft = current[id]
      return draft ? { ...current, [id]: update(draft) } : current
    })
  }

  async function createUser(event: FormEvent) {
    event.preventDefault()
    if (!canManageUsers || mutating) return
    setCreatingUser(true)
    setError(null)
    setMessage(null)
    try {
      await trackerApi<RegisteredUser>('/api/admin/users', {
        method: 'POST',
        body: JSON.stringify({
          accountName: newUser.accountName.trim(),
          displayName: newUser.displayName.trim() || null,
          isActive: true,
          groupIds: [],
        }),
      })
      setNewUser({ accountName: '', displayName: '' })
      setShowNewUser(false)
      addAccountRef.current?.focus()
      setMessage('Account added. Open the person’s entry to assign permission groups.')
      onAccessChanged?.()
      await load(true)
    } catch (cause) {
      setError(toErrorMessage(cause))
    } finally {
      setCreatingUser(false)
    }
  }

  async function createGroup(group: NewAccessGroup) {
    if (!canManageGroups || mutating) return
    setCreatingGroup(true)
    setError(null)
    setMessage(null)
    try {
      await trackerApi<AccessGroup>('/api/admin/groups', {
        method: 'POST',
        body: JSON.stringify({
          name: group.name,
          description: group.description || null,
          isSystemGroup: false,
          permissions: group.permissions,
        }),
      })
      closeGroupWizard()
      setMessage(groupTemplate
        ? `${group.name} was duplicated from ${groupTemplate.sourceName} with ${group.permissions.length} permissions. No people were assigned.`
        : `${group.name} was created with ${group.permissions.length} permissions. Assign members from People.`)
      onAccessChanged?.()
      await load(true)
    } catch (cause) {
      setError(toErrorMessage(cause))
    } finally {
      setCreatingGroup(false)
    }
  }

  async function deleteGroup(group: AccessGroup) {
    if (!canManageGroups || mutating) return false
    if (Object.values(userDrafts).some((draft) => draft.groupIds.includes(group.id))) {
      setError(`Remove ${group.name} from all pending user assignments and save those changes before deleting the group.`)
      return false
    }
    setDeletingGroupId(group.id)
    setError(null)
    setMessage(null)
    try {
      await trackerApi<void>(`/api/admin/groups/${group.id}`, { method: 'DELETE' })
      setMessage(`${group.name} was deleted.`)
      onAccessChanged?.()
      await load(true)
      return true
    } catch (cause) {
      setError(toErrorMessage(cause))
      return false
    } finally {
      setDeletingGroupId(null)
    }
  }

  async function saveAll() {
    if (!overview || !pendingCount || mutating) return false
    setSaving(true)
    setError(null)
    setMessage(null)
    let accessChanged = false
    try {
      for (const id of dirtyUserIds) {
        if (!canManageUsers) break
        const user = overview.users.find((candidate) => candidate.id === id)
        const draft = userDrafts[id]
        if (!user || !draft) continue
        await trackerApi<RegisteredUser>(`/api/admin/users/${id}`, {
          method: 'PUT',
          body: JSON.stringify({ ...user, ...draft }),
        })
        accessChanged = true
      }
      for (const id of dirtyGroupIds) {
        if (!canManageGroups) break
        const group = overview.groups.find((candidate) => candidate.id === id)
        const permissions = groupDrafts[id]
        if (!group || !permissions) continue
        await trackerApi<AccessGroup>(`/api/admin/groups/${id}`, {
          method: 'PUT',
          body: JSON.stringify({ ...group, permissions }),
        })
        accessChanged = true
      }
      setMessage('Access changes saved.')
      await load()
      return true
    } catch (cause) {
      if (accessChanged) await load(true)
      setError(`${toErrorMessage(cause)} Unsaved changes remain on this page.`)
      return false
    } finally {
      setSaving(false)
      if (accessChanged) onAccessChanged?.()
    }
  }

  async function saveAndLeave() {
    if (await saveAll()) leaveGuard.leave()
  }

  const groupWizardOpen = showGroupWizard || groupTemplate !== null

  function closeGroupWizard() {
    setShowGroupWizard(false)
    setGroupTemplate(null)
    addGroupRef.current?.focus()
  }

  return (
    <section className="admin-surface access-management" aria-label={view === 'people' ? 'People directory' : 'Permission group directory'} aria-busy={loading}>
      {error && <p className="admin-notice error" role="alert"><AlertTriangle size={16} aria-hidden="true" /> {error}</p>}
      {message && <p className="admin-notice success" role="status"><CheckCircle2 size={16} aria-hidden="true" /> {message}</p>}

      {loading && !overview ? (
        <div className="admin-loading" role="status">Loading {view === 'people' ? 'people' : 'permission groups'}…</div>
      ) : !overview ? (
        <div className="admin-empty access-load-error">
          <p>Access settings could not be loaded.</p>
          <button className="ghost-button" type="button" onClick={() => void load(true)}>Try again</button>
        </div>
      ) : view === 'people' ? (
        <>
          <div className="access-list-toolbar">
            <label className="admin-search access-list-search">
              <Search size={16} aria-hidden="true" />
              <span className="sr-only">Search people</span>
              <input
                type="search"
                value={search}
                onChange={(event) => setSearch(event.target.value)}
                placeholder="Search by name or Windows account"
              />
            </label>
            <div className="access-status-filter" role="group" aria-label="Filter people by setup status">
              <button type="button" aria-pressed={peopleStatus === 'all'} onClick={() => setPeopleStatus('all')}>All people</button>
              <button type="button" aria-pressed={peopleStatus === 'awaiting-setup'} onClick={() => setPeopleStatus('awaiting-setup')}>
                Awaiting setup <span>{pendingSetupCount}</span>
              </button>
            </div>
            {canManageUsers && (
              <button
                ref={addAccountRef}
                className="ghost-button access-toolbar-action"
                type="button"
                disabled={mutating}
                aria-expanded={showNewUser}
                aria-controls="access-add-account"
                onClick={() => setShowNewUser(!showNewUser)}
              >
                <Plus size={16} aria-hidden="true" /> Add account
              </button>
            )}
          </div>

          {canManageUsers ? (
            <div id="access-add-account" hidden={!showNewUser}>
              <form className="admin-create-form access-create-account" onSubmit={createUser}>
                <label>
                  <span>Windows account</span>
                  <input required value={newUser.accountName} disabled={mutating} onChange={(event) => setNewUser({ ...newUser, accountName: event.target.value })} placeholder="SON4L\firstname.lastname" aria-describedby="windows-account-help" />
                  <small id="windows-account-help">Use this form to register someone before their first sign-in.</small>
                </label>
                <label><span>Display name</span><input value={newUser.displayName} disabled={mutating} maxLength={160} onChange={(event) => setNewUser({ ...newUser, displayName: event.target.value })} placeholder="Optional" /></label>
                <button className="solid-button" type="submit" disabled={mutating}>{creatingUser ? 'Adding account…' : 'Register account'}</button>
              </form>
            </div>
          ) : (
            <p className="admin-readonly-note">User management requires the Manage Registered Users permission.</p>
          )}

          <div className="access-list-meta">
            <p role="status">{filteredUsers.length} of {overview.users.length} people shown</p>
            {peopleStatus === 'awaiting-setup' && pendingSetupCount > 0 && (
              <p>Open a person’s entry and assign a permission group to finish setup.</p>
            )}
          </div>
          {filteredUsers.length > 0 ? (
            <ul className="access-directory" role="list" aria-label="People">
              {filteredUsers.map((user) => (
                <AccessPersonRow
                  key={user.id}
                  user={user}
                  groups={overview.groups}
                  currentAccountName={currentAccountName}
                  draft={userDrafts[user.id] ?? user}
                  disabled={mutating || !canManageUsers}
                  onChange={(update) => updateUser(user.id, update)}
                />
              ))}
            </ul>
          ) : (
            <p className="admin-empty">
              {search.trim() ? 'No people match this search.' : peopleStatus === 'awaiting-setup' ? 'No one is awaiting setup.' : 'No people have registered yet.'}
            </p>
          )}
        </>
      ) : (
        <>
          <div className="access-list-toolbar">
            <label className="admin-search access-list-search">
              <Search size={16} aria-hidden="true" />
              <span className="sr-only">Search permission groups</span>
              <input type="search" value={groupSearch} onChange={(event) => setGroupSearch(event.target.value)} placeholder="Search permission groups" />
            </label>
            {canManageGroups && (
              <button
                ref={addGroupRef}
                className="solid-button access-toolbar-action"
                type="button"
                disabled={mutating}
                aria-expanded={groupWizardOpen}
                aria-controls="access-add-group"
                onClick={() => groupWizardOpen ? closeGroupWizard() : setShowGroupWizard(true)}
              >
                <Plus size={16} aria-hidden="true" /> Add group
              </button>
            )}
          </div>
          {canManageGroups ? (
            <div id="access-add-group" hidden={!groupWizardOpen} inert={verificationBlocked}>
              {groupWizardOpen && (
                <GroupCreationWizard
                  permissions={overview.permissions}
                  existingGroupNames={overview.groups.map((group) => group.name)}
                  template={groupTemplate}
                  creating={creatingGroup}
                  onCreate={createGroup}
                  onCancel={closeGroupWizard}
                />
              )}
            </div>
          ) : (
            <p className="admin-readonly-note">Permission editing requires the Manage Groups permission.</p>
          )}
          <div className="access-list-meta">
            <p role="status">{filteredGroups.length} of {overview.groups.length} groups shown</p>
            <p>People receive the combined permissions of their groups.</p>
          </div>
          {filteredGroups.length > 0 ? (
            <ul className="access-directory" role="list" aria-label="Permission groups">
              {filteredGroups.map((group) => (
                <li key={group.id}>
                  <GroupEditor
                    group={group}
                    permissions={overview.permissions}
                    draft={groupDrafts[group.id] ?? group.permissions}
                    disabled={mutating || !canManageGroups}
                    deleting={deletingGroupId === group.id}
                    saving={mutating}
                    pendingCount={pendingCount}
                    hasPendingUserAssignments={Object.values(userDrafts).some((draft) => draft.groupIds.includes(group.id))}
                    onChange={(permissions) => setGroupDrafts((current) => ({
                      ...current,
                      [group.id]: permissions,
                    }))}
                    onDuplicate={() => {
                      setShowGroupWizard(false)
                      setGroupTemplate({
                        sourceName: group.name,
                        description: group.description ?? '',
                        permissions: group.permissions,
                      })
                    }}
                    onDelete={() => deleteGroup(group)}
                    onSave={async () => { await saveAll() }}
                  />
                </li>
              ))}
            </ul>
          ) : (
            <p className="admin-empty">{groupSearch.trim() ? 'No permission groups match this search.' : 'No permission groups have been created.'}</p>
          )}
        </>
      )}

      {pendingCount > 0 && (
        <div className="admin-save-bar" role="status">
          <p aria-live="polite">{pendingCount} pending change{pendingCount === 1 ? '' : 's'}</p>
          <button className="solid-button" type="button" disabled={mutating} onClick={() => void saveAll()}>
            <Save size={15} /> {saving ? 'Saving…' : 'Save access changes'}
          </button>
        </div>
      )}

      <dialog
        className="access-leave-dialog"
        ref={leaveDialogRef}
        aria-labelledby="access-leave-title"
        onCancel={leaveGuard.stay}
      >
        <span className="access-leave-icon"><AlertTriangle size={22} aria-hidden="true" /></span>
        <h2 id="access-leave-title">Save access changes?</h2>
        <p>You have {pendingCount} unsaved access change{pendingCount === 1 ? '' : 's'}. Save before leaving, or leave without applying them.</p>
        <footer>
          <button className="ghost-button" type="button" disabled={saving} onClick={leaveGuard.stay}>Keep editing</button>
          <button className="ghost-button danger" type="button" disabled={saving} onClick={leaveGuard.leave}>Leave without saving</button>
          <button className="solid-button" type="button" disabled={mutating} data-primary-action onClick={() => void saveAndLeave()}>
            <Save size={15} aria-hidden="true" /> {saving ? 'Saving…' : 'Save and leave'}
          </button>
        </footer>
      </dialog>
    </section>
  )
}
