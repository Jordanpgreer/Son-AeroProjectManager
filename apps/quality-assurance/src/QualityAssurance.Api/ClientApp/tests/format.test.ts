import assert from 'node:assert/strict'
import test from 'node:test'

import { formatCompletionDays, formatShipDate } from '../src/format.ts'

test('formatCompletionDays formats singular and fractional completion times', () => {
  assert.equal(formatCompletionDays(1), '1 day')
  assert.equal(formatCompletionDays(2.25), '2.3 days')
})

test('formatCompletionDays handles missing values', () => {
  assert.equal(formatCompletionDays(null), 'Not recorded')
  assert.equal(formatCompletionDays(undefined), 'Not recorded')
})

test('formatShipDate preserves the date shown in Fulcrum and does not invent missing dates', () => {
  assert.equal(formatShipDate('2026-09-09T20:00:00-06:00'), 'Sep 9, 2026')
  assert.equal(formatShipDate('2026-09-10T00:00:00Z'), 'Sep 10, 2026')
  assert.equal(formatShipDate(null), 'Not recorded')
})
