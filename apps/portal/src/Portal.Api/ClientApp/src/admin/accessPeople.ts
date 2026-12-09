import type { RegisteredUser } from './types'

export interface UserDraft {
  displayName: string
  groupIds: number[]
  isActive: boolean
}

export type PeopleStatusFilter = 'all' | 'awaiting-setup'

export function peopleStatusFromHash(hash: string): PeopleStatusFilter {
  const query = new URLSearchParams(hash.split('?')[1])
  return query.get('status') === 'awaiting-setup' ? 'awaiting-setup' : 'all'
}

export function orderPeopleForSetup(users: RegisteredUser[]) {
  return [...users].sort((left, right) => {
    if (left.isPendingSetup !== right.isPendingSetup) return left.isPendingSetup ? -1 : 1
    return left.displayName.localeCompare(right.displayName)
  })
}

export function filterPeopleForSetup(users: RegisteredUser[], search: string, status: PeopleStatusFilter) {
  const query = search.trim().toLowerCase()
  return orderPeopleForSetup(users.filter((user) => (
    (status === 'all' || user.isPendingSetup)
    && (user.displayName.toLowerCase().includes(query) || user.accountName.toLowerCase().includes(query))
  )))
}
