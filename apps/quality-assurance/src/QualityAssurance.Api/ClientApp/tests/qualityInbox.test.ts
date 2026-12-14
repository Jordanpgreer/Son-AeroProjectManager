import assert from 'node:assert/strict'
import test from 'node:test'
import { createQualityInboxSupplement, mergeQualityInbox, qualityMentionId, toQualityInboxItem } from '../src/qualityInbox.ts'

const mention = {
  id: 7, shipmentId: 14, commentId: 12, isShipped: true,
  actorAccountName: 'TEST\\sender', actorDisplayName: 'Sender', bodyPreview: 'Please review',
  createdAt: '2026-12-10T12:00:00Z', readAt: null, publishedToPortal: false,
}
const local = toQualityInboxItem(mention)
const portalCopy = { ...local, id: 'push:92', targetUrl: `https://quality.example.test${local.targetUrl}` }
const project = { ...portalCopy, id: 'project-tracker:7', sourceModule: 'project-tracker' }

test('local Quality mentions appear when Portal is delayed or unreachable', () => {
  assert.deepEqual(mergeQualityInbox(null, [local]), { items: [local], unreadCount: 1 })
  assert.deepEqual(mergeQualityInbox({ items: [project], unreadCount: 2 }, [local]).unreadCount, 3)
})

test('matching copies count once without losing other Portal notifications', () => {
  const merged = mergeQualityInbox({ items: [project, portalCopy], unreadCount: 2 }, [local])
  assert.deepEqual(merged.items, [project, portalCopy])
  assert.equal(merged.unreadCount, 2)
  assert.equal(qualityMentionId(project), null)
})

test('opening an unpublished mention keeps it visible without counting it as unread', () => {
  const readAt = '2026-12-10T12:05:00Z'
  const readLocal = toQualityInboxItem({ ...mention, readAt })
  const empty = { items: [], unreadCount: 0 }
  const readPage = { items: [readLocal], unreadCount: 0 }
  assert.deepEqual(mergeQualityInbox(empty, [readLocal]), readPage)
  assert.deepEqual(mergeQualityInbox(null, [readLocal]), readPage)
  const second = toQualityInboxItem({ ...mention, id: 8 })
  assert.deepEqual(mergeQualityInbox(null, [readLocal, second]).unreadCount, 1)
  const merged = mergeQualityInbox({ items: [portalCopy], unreadCount: 1 }, [readLocal])
  assert.deepEqual(merged, { items: [{ ...portalCopy, readAt }], unreadCount: 0 })
})

test('a healthy Portal owns published mentions and their dismissals', () => {
  const published = toQualityInboxItem({ ...mention, publishedToPortal: true })
  const empty = { items: [], unreadCount: 0 }
  assert.deepEqual(mergeQualityInbox(empty, [published]), empty)
  assert.deepEqual(mergeQualityInbox(empty, [{ ...published, readAt: mention.createdAt }]), empty)
  assert.deepEqual(mergeQualityInbox(null, [published]), { items: [published], unreadCount: 1 })
})

test('supplement opens through the shipment drawer and clears the appropriate Quality copy', async () => {
  const paths: string[] = []
  const opened: unknown[][] = []
  const supplement = createQualityInboxSupplement(async <T>(path: string): Promise<T> => {
    paths.push(path)
    return (path === '/api/notifications' ? [mention] : undefined) as T
  }, (...args) => opened.push(args))
  const [item] = await supplement.read()
  supplement.open(item)
  assert.deepEqual(opened, [[14, true, 7]])
  await supplement.dismiss(portalCopy)
  await supplement.dismiss(project)
  await supplement.dismiss()
  assert.deepEqual(paths, ['/api/notifications', '/api/notifications/7/dismiss', '/api/notifications/dismiss-all'])
})
