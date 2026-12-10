import { useCallback, useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { CheckCheck, MessageSquare, X } from 'lucide-react'
import { qualityApi } from './api'
import type { QualityMentionNotification } from './types'
import './quality-notifications.css'

function relativeTime(value: string) {
  const timestamp = new Date(value).getTime()
  if (Number.isNaN(timestamp)) return ''
  const seconds = Math.round((timestamp - Date.now()) / 1000)
  const formatter = new Intl.RelativeTimeFormat(undefined, { numeric: 'auto' })
  if (Math.abs(seconds) < 60) return formatter.format(seconds, 'second')
  const minutes = Math.round(seconds / 60)
  if (Math.abs(minutes) < 60) return formatter.format(minutes, 'minute')
  const hours = Math.round(minutes / 60)
  if (Math.abs(hours) < 24) return formatter.format(hours, 'hour')
  return formatter.format(Math.round(hours / 24), 'day')
}

export default function QualityNotificationCenter({
  onOpenShipment,
}: {
  onOpenShipment: (shipmentId: number, isShipped: boolean) => void
}) {
  const [notifications, setNotifications] = useState<QualityMentionNotification[]>([])
  const [open, setOpen] = useState(false)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [loading, setLoading] = useState(true)
  const [operationError, setOperationError] = useState<string | null>(null)
  const root = useRef<HTMLDivElement>(null)
  const panel = useRef<HTMLElement>(null)
  const request = useRef<AbortController | null>(null)
  const mutating = useRef(false)

  const load = useCallback(async (replacePending = false) => {
    if (mutating.current || (request.current && !replacePending)) return
    request.current?.abort()
    const controller = new AbortController()
    request.current = controller
    try {
      const next = await qualityApi<QualityMentionNotification[]>('/api/notifications', {
        cache: 'no-store',
        signal: AbortSignal.any([controller.signal, AbortSignal.timeout(10_000)]),
      })
      if (!controller.signal.aborted) {
        setNotifications(next)
        setLoadError(null)
      }
    } catch (cause) {
      if (!controller.signal.aborted)
        setLoadError(cause instanceof Error ? cause.message : 'Notifications unavailable.')
    } finally {
      if (request.current === controller) request.current = null
      if (!controller.signal.aborted) setLoading(false)
    }
  }, [])

  useEffect(() => {
    void load()
    const refreshVisible = () => {
      if (document.visibilityState === 'visible') void load()
    }
    const refreshAfterRead = () => void load(true)
    const interval = window.setInterval(refreshVisible, 15_000)
    document.addEventListener('visibilitychange', refreshVisible)
    window.addEventListener('focus', refreshVisible)
    window.addEventListener('online', refreshVisible)
    window.addEventListener('arda:quality-mentions-updated', refreshAfterRead)
    return () => {
      window.clearInterval(interval)
      document.removeEventListener('visibilitychange', refreshVisible)
      window.removeEventListener('focus', refreshVisible)
      window.removeEventListener('online', refreshVisible)
      window.removeEventListener('arda:quality-mentions-updated', refreshAfterRead)
      request.current?.abort()
      request.current = null
    }
  }, [load])

  useEffect(() => {
    if (!open) return
    const close = (event: MouseEvent | KeyboardEvent) => {
      if (event instanceof KeyboardEvent && event.key !== 'Escape') return
      if (event instanceof MouseEvent
        && (root.current?.contains(event.target as Node) || panel.current?.contains(event.target as Node))) return
      setOpen(false)
    }
    document.addEventListener('mousedown', close)
    document.addEventListener('keydown', close)
    return () => {
      document.removeEventListener('mousedown', close)
      document.removeEventListener('keydown', close)
    }
  }, [open])

  const unread = notifications.filter((notification) => !notification.readAt).length
  const unreadLabel = unread >= 50 ? '50+' : String(unread)

  async function markRead(path: string) {
    if (mutating.current) return
    mutating.current = true
    request.current?.abort()
    try {
      await qualityApi<void>(path, { method: 'POST', signal: AbortSignal.timeout(5_000) })
    } finally {
      mutating.current = false
      void load(true)
    }
  }

  async function openNotification(notification: QualityMentionNotification) {
    if (mutating.current) return
    setOperationError(null)
    try {
      if (!notification.readAt) {
        await markRead(`/api/notifications/${notification.id}/read`)
      }
    } catch (cause) {
      setOperationError(cause instanceof Error
        ? `The shipment will open, but the notification could not be marked read: ${cause.message}`
        : 'The shipment will open, but the notification could not be marked read.')
    } finally {
      setOpen(false)
      onOpenShipment(notification.shipmentId, notification.isShipped)
    }
  }

  async function markAllRead() {
    setOperationError(null)
    try {
      await markRead('/api/notifications/read-all')
    } catch (cause) {
      setOperationError(cause instanceof Error ? cause.message : 'Notifications could not be marked read.')
    }
  }

  return (
    <div className="quality-notifications" ref={root}>
      <button
        className="quality-notification-trigger"
        type="button"
        onClick={() => {
          if (!open) void load()
          setOpen((current) => !current)
        }}
        aria-label={unread ? `Quality Mentions, ${unreadLabel} unread` : 'Quality Mentions'}
        title="Quality Mentions (available independently of the Arda inbox)"
        aria-haspopup="dialog"
        aria-expanded={open}
      >
        <MessageSquare size={16} />
        <span>Quality Mentions</span>
        {unread > 0 && <b>{unreadLabel}</b>}
      </button>
      {open && createPortal(
        <section className="quality-notification-popover" ref={panel} role="dialog" aria-label="Quality notifications">
          <header>
            <div><h2>Quality Mentions</h2></div>
            <div className="quality-notification-header-actions">
              {unread > 0 && <button type="button" onClick={() => void markAllRead()}><CheckCheck size={14} /> Mark all read</button>}
              <button type="button" aria-label="Close Quality Mentions" onClick={() => setOpen(false)}><X size={17} /></button>
            </div>
          </header>
          {operationError && <p className="quality-notification-operation-error" role="alert">{operationError}</p>}
          <div className="quality-notification-list">
            {loadError && <div className="quality-notification-state error" role="status">{loadError} <button className="button ghost compact" type="button" onClick={() => void load(true)}>Retry</button></div>}
            {loading ? <p className="quality-notification-state" role="status">Loading mentions...</p>
              : notifications.length === 0 && !loadError ? <p className="quality-notification-state">Mentions from shipment comments will appear here.</p>
                : notifications.map((notification) => (
                  <button
                    className={`quality-notification-item ${notification.readAt ? '' : 'unread'}`}
                    type="button"
                    key={notification.id}
                    onClick={() => void openNotification(notification)}
                  >
                    <span className="quality-notification-icon"><MessageSquare size={15} /></span>
                    <span>
                      <strong>{notification.actorDisplayName} mentioned you</strong>
                      <p>{notification.bodyPreview}</p>
                      <small>{relativeTime(notification.createdAt)}</small>
                    </span>
                  </button>
                ))}
          </div>
        </section>,
        document.body,
      )}
      {!open && operationError && createPortal(
        <div className="quality-notification-operation-error is-toast" role="alert">
          <span>{operationError}</span>
          <button type="button" onClick={() => setOperationError(null)} aria-label="Dismiss notification error"><X size={14} /></button>
        </div>,
        document.body,
      )}
      <span className="sr-only" role="status">{unread > 0 ? `${unreadLabel} unread Quality mentions` : ''}</span>
    </div>
  )
}
