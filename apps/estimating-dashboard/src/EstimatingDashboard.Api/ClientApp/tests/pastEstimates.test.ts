import assert from 'node:assert/strict'
import test from 'node:test'
import { estimatingPermissions } from '../src/authorization.ts'
import { canViewEstimatingPage, firstAccessibleEstimatingPage, pageFromHash } from '../src/estimatingNavigation.ts'
import { archiveLink, dateLabel, money, revisionOptionLabel, revisionPdfUrl } from '../src/past-estimates/archive.ts'

test('Past Estimates is addressable with its own access permission', () => {
  const url = '#/past-estimates?quote=A4820&version=1'
  assert.equal(pageFromHash(url), 'past-estimates')
  assert.equal(canViewEstimatingPage([estimatingPermissions.viewHistory], 'past-estimates'), false)
  assert.equal(firstAccessibleEstimatingPage([estimatingPermissions.viewPastEstimates]), 'past-estimates')
})

test('drilling into snapshots and returning preserves the search and page', () => {
  const filters = new URLSearchParams({ search: '0907435443', customer: 'PPG & Co', page: '2' })
  const quote = archiveLink(filters, { quote: 'ABC-123' })
  const selected = archiveLink(new URLSearchParams(quote.split('?')[1]), { version: '19' })
  const back = archiveLink(new URLSearchParams(selected.split('?')[1]), { quote: null, version: null })
  assert.equal(back, '#/past-estimates?' + filters.toString())
})

test('historical pricing preserves precision, missing values, and quote currency', () => {
  assert.equal(money(13856.20, 'USD'), '$13,856.20')
  assert.equal(money(219.2712, 'USD'), '$219.2712')
  assert.equal(money(null, 'USD'), '—')
  assert.equal(money(700, null), '700')
  assert.equal(dateLabel('2026-11-20T00:00:00'), '11/20/2026')
})

test('preview and download are pinned to the selected version, including latest', () => {
  const preview = revisionPdfUrl('source/1', 17)
  assert.equal(preview, '/api/past-estimates/source%2F1/revision.pdf?versionId=17')
  assert.equal(revisionPdfUrl('source/1', 17, true), preview + '&download=true')
  assert.notEqual(revisionPdfUrl('source/1', 18), preview)
})

test('imported revisions display their original date even when imported years later', () => {
  assert.equal(revisionOptionLabel({ id: 15, label: 'Initial', sourceRevision: 'Initial', isCurrent: false,
    capturedUtc: '2026-12-09T10:00:00Z', revisionDate: '2020-01-18' }, 1), 'Initial · 01/18/2020')
})

test('saved versions stay distinguishable without exposing sync timestamps', () => {
  const version = { id: 19, label: 'Arda capture', sourceRevision: null, isCurrent: false, capturedUtc: '2026-12-09T10:00:00Z' }
  assert.equal(revisionOptionLabel(version, 1), 'Saved version 1')
  assert.equal(revisionOptionLabel({ ...version, sourceRevision: 'Rev A' }, 2), 'Rev A · Saved version 2')
  assert.equal(revisionOptionLabel({ ...version, isCurrent: true }, 3), 'Current version')
})
