import { describe, expect, it } from 'vitest'
import { filterPeopleForSetup, orderPeopleForSetup, peopleStatusFromHash } from '../src/admin/accessPeople'
import type { RegisteredUser } from '../src/admin/types'

function person(displayName: string, isPendingSetup: boolean): RegisteredUser {
  return {
    id: displayName.length,
    accountName: `SON4L\\${displayName.toLowerCase()}`,
    displayName,
    isActive: true,
    lastSeenAt: '2026-09-08T00:00:00Z',
    groupIds: [],
    isPendingSetup,
  }
}

describe('People setup queue', () => {
  it('places automatically discovered pending people before configured people', () => {
    const result = orderPeopleForSetup([
      person('Alice Configured', false),
      person('Zoe Pending', true),
      person('Adam Pending', true),
    ])

    expect(result.map((user) => user.displayName)).toEqual([
      'Adam Pending',
      'Zoe Pending',
      'Alice Configured',
    ])
  })

  it('combines the overview link filter with search by name or Windows account', () => {
    const alice = person('Alice Configured', false)
    const adam = { ...person('Adam Pending', true), accountName: 'SON4L\\candidate' }
    const zoe = person('Zoe Pending', true)
    const people = [alice, zoe, adam]
    const status = peopleStatusFromHash('#/admin/access/people?status=awaiting-setup')

    expect(filterPeopleForSetup(people, '', status)).toEqual([adam, zoe])
    expect(filterPeopleForSetup(people, 'SON4L\\CANDIDATE', status)).toEqual([adam])
    expect(filterPeopleForSetup(people, 'alice', status)).toEqual([])
    expect(filterPeopleForSetup(people, ' Alice ', peopleStatusFromHash('#/admin/access/people'))).toEqual([alice])
  })
})
