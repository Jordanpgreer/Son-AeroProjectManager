import assert from 'node:assert/strict'
import test from 'node:test'
import { estimatingPermissions } from '../src/authorization.ts'
import { canViewEstimatingPage, firstAccessibleEstimatingPage, pageFromHash } from '../src/estimatingNavigation.ts'
import { archiveLink, dateLabel, money, normalizeArchiveHash, pastEstimateOutcomes, revisionOptions, revisionPdfUrl, type ArchiveVersion } from '../src/past-estimates/archive.ts'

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

test('Past Estimates offers Sent, Won and Lost and restores usable filters from old links', () => {
  assert.deepEqual(pastEstimateOutcomes, ['Sent', 'Won', 'Lost'])
  assert.equal(normalizeArchiveHash('#/past-estimates?outcome=Approved&page=3&customer=PPG'), '#/past-estimates?customer=PPG')
  assert.equal(normalizeArchiveHash('#/past-estimates?outcome=won&page=2'), '#/past-estimates?outcome=Won&page=2')
  assert.equal(normalizeArchiveHash('#/quotes?outcome=Draft'), '#/quotes?outcome=Draft')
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

const archivedVersion: ArchiveVersion = { id: 15, label: 'Arda capture', sourceRevision: 'Initial', isCurrent: false,
  isFinal: false, capturedUtc: '2026-12-09T10:00:00Z', revisionDate: '2020-01-18' }

test('the current quote label reflects closure and preserves source dates and revision codes', () => {
  const current = { ...archivedVersion, id: 16, sourceRevision: 'A', isCurrent: true }
  assert.equal(revisionOptions([current])[0].label, 'Latest · Rev A · 01/18/2020')
  assert.deepEqual(revisionOptions([{ ...current, isFinal: true, sourceRevision: '2' }, archivedVersion]).map(o => o.label),
    ['Final · Rev 2 · 01/18/2020', 'Initial · 01/18/2020'])
  assert.equal(revisionOptions([{ ...current, sourceRevision: 'Rev B' }])[0].label, 'Latest · Rev B · 01/18/2020')
})

test('partial records never invent revision identifiers or substitute the sync date', () => {
  const blank = { ...archivedVersion, sourceRevision: null, revisionDate: null }
  assert.equal(revisionOptions([blank])[0].label, 'Saved version 1')
  assert.equal(revisionOptions([{ ...blank, isCurrent: true, isFinal: true }])[0].label, 'Final')
  assert.equal(revisionOptions([{ ...archivedVersion, sourceRevision: null, isCurrent: true }])[0].label, 'Latest · 01/18/2020')
})

test('separate captures of the same historical revision remain distinguishable', () => {
  const labels = revisionOptions([archivedVersion, { ...archivedVersion, id: 14 }]).map(o => o.label)
  assert.deepEqual(labels, ['Initial · 01/18/2020 · Saved version 2', 'Initial · 01/18/2020 · Saved version 1'])
})
