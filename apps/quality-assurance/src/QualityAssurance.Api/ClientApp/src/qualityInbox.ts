import type { ArdaInboxItem, ArdaInboxPage, ArdaInboxSupplement } from './ArdaNotificationInbox'
import type { QualityMentionNotification } from './types'

const qualityModule = 'quality-assurance'
const localPrefix = 'quality-mention:'

type QualityInboxItem = ArdaInboxItem & {
  publishedToPortal: boolean
  shipmentId: number
  isShipped: boolean
}

function validId(value: string | null): number | null {
  if (!value || !/^[1-9]\d*$/.test(value)) return null
  const id = Number(value)
  return Number.isSafeInteger(id) ? id : null
}

export function qualityMentionId(item: ArdaInboxItem): number | null {
  if (item.sourceModule !== qualityModule) return null
  if (item.id.startsWith(localPrefix)) return validId(item.id.slice(localPrefix.length))
  if (!item.targetUrl) return null
  try {
    const [route, query] = new URL(item.targetUrl).hash.split('?')
    if (route !== '#/shipping-status') return null
    return validId(new URLSearchParams(query).get('notification'))
  } catch {
    return null
  }
}

function localMention(item: ArdaInboxItem): item is QualityInboxItem {
  return item.sourceModule === qualityModule && item.id.startsWith(localPrefix)
}

export function toQualityInboxItem(mention: QualityMentionNotification): QualityInboxItem {
  const status = mention.isShipped ? 'closed' : 'open'
  return {
    id: `${localPrefix}${mention.id}`,
    sourceModule: qualityModule,
    title: `${mention.actorDisplayName} mentioned you in Quality`,
    body: mention.bodyPreview,
    createdAt: mention.createdAt,
    readAt: mention.readAt,
    targetUrl: `/#/shipping-status?shipment=${mention.shipmentId}&comments=1&notification=${mention.id}&status=${status}`,
    publishedToPortal: mention.publishedToPortal,
    shipmentId: mention.shipmentId,
    isShipped: mention.isShipped,
  }
}

export function mergeQualityInbox(portal: ArdaInboxPage | null, local: ArdaInboxItem[]): ArdaInboxPage {
  const localById = new Map(local.filter(localMention).map(item => [qualityMentionId(item), item]))
  const represented = new Set<number>()
  let unreadCount = portal?.unreadCount ?? 0
  const portalItems = (portal?.items ?? []).map(item => {
    const id = qualityMentionId(item)
    if (id === null) return item
    represented.add(id)
    const localCopy = localById.get(id)
    if (!item.readAt && localCopy?.readAt) {
      unreadCount--
      return { ...item, readAt: localCopy.readAt }
    }
    return item
  })
  const fallback = local.filter((item): item is QualityInboxItem => {
    // Quality omits dismissed rows. Opened mentions stay visible even before Portal delivery.
    if (!localMention(item)) return false
    const id = qualityMentionId(item)
    if (id === null || represented.has(id)) return false
    // If Portal is healthy, its inbox owns published rows and their dismissals.
    return !portal || !item.publishedToPortal
  })
  const items = [...portalItems, ...fallback]
    .sort((left, right) => Date.parse(right.createdAt) - Date.parse(left.createdAt))
  return { items, unreadCount: Math.max(0, unreadCount) + fallback.filter(item => !item.readAt).length }
}

type Request = <T>(path: string, init?: RequestInit) => Promise<T>

export function createQualityInboxSupplement(
  request: Request, openShipment: (id: number, isShipped: boolean, notificationId: number) => void,
): ArdaInboxSupplement {
  return {
    read: async () => (await request<QualityMentionNotification[]>('/api/notifications', {
      cache: 'no-store', signal: AbortSignal.timeout(5_000),
    })).map(toQualityInboxItem),
    merge: mergeQualityInbox,
    isLocal: localMention,
    open: (item) => {
      const id = qualityMentionId(item)
      if (id !== null && localMention(item)) openShipment(item.shipmentId, item.isShipped, id)
    },
    dismiss: async (item) => {
      const id = item ? qualityMentionId(item) : null
      if (item && id === null) return
      await request<void>(item ? `/api/notifications/${id}/dismiss` : '/api/notifications/dismiss-all', {
        method: 'POST', signal: AbortSignal.timeout(5_000),
      })
    },
  }
}
