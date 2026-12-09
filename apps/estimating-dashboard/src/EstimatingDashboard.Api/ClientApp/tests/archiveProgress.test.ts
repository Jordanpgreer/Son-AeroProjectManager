import assert from 'node:assert/strict'
import test from 'node:test'
import { archiveCaptureKey, archiveProgressLabel, parseArchiveProgress, type ArchiveProgress } from '../src/archiveProgress.ts'

function sample(state: NonNullable<ArchiveProgress['run']>['state']): ArchiveProgress {
  const now = new Date().toISOString()
  return { observedAt: now, storedQuotes: 8, scheduleEnabled: true, nextScheduledAt: now, lastSuccessfulAt: null,
    run: { id: 'run-1', trigger: 'manual', state, stage: 'archive', startedAt: now, updatedAt: now,
      completedAt: null, totalQuotes: 10, processedQuotes: 9, succeededQuotes: 8, failedQuotes: 1, message: '' } }
}

test('archive pulling, queued and partial states never claim the archive is complete', () => {
  for (const state of ['pulling', 'queued', 'loading', 'partial', 'failed', 'interrupted', 'superseded'] as const) {
    const result = archiveProgressLabel(sample(state))
    assert.notEqual(result.tone, 'success')
  }
  assert.equal(archiveProgressLabel(sample('completed')).tone, 'success')
  assert.match(archiveProgressLabel(sample('partial')).label, /partially complete/)
})

test('stale running status cannot masquerade as current progress', () => {
  const data = sample('loading')
  data.run!.updatedAt = new Date(Date.now() - 180_000).toISOString()
  assert.equal(archiveProgressLabel(data).active, false)
  assert.match(archiveProgressLabel(data).label, /completion is unconfirmed/)
  data.observedAt = new Date(Date.now() - 180_000).toISOString()
  assert.throws(() => parseArchiveProgress(data), /out of date/)
})

test('capture invalidation advances only when captured data or successful capture changes', () => {
  const data = sample('loading')
  const previous = archiveCaptureKey(data)
  data.observedAt = new Date(Date.now() + 1000).toISOString()
  data.run!.processedQuotes++
  assert.equal(archiveCaptureKey(data), previous)
  data.run!.succeededQuotes++
  assert.notEqual(archiveCaptureKey(data), previous)
  const captured = archiveCaptureKey(data)
  data.lastSuccessfulAt = data.observedAt
  assert.notEqual(archiveCaptureKey(data), captured)
})

test('progress parser rejects malformed counts and unknown successful-looking state', () => {
  const data = sample('pulling')
  data.run!.totalQuotes = null
  assert.equal(parseArchiveProgress(data), data)
  assert.throws(() => parseArchiveProgress({ ...data, run: { ...data.run, state: 'done' } }))
  assert.throws(() => parseArchiveProgress({ ...data, storedQuotes: -1 }))
})
