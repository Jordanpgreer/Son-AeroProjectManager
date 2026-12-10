import { startTransition, useDeferredValue, useEffect, useMemo, useRef, useState } from 'react'
import {
  AlertTriangle,
  ArrowDown,
  ArrowDownUp,
  ArrowUp,
  CheckCircle2,
  ChevronRight,
  ClipboardList,
  Clock3,
  Download,
  ExternalLink,
  FileClock,
  GripVertical,
  ListFilter,
  MessageSquare,
  PackageCheck,
  Pencil,
  Plus,
  RotateCcw,
  Search,
  SlidersHorizontal,
  UserRoundCheck,
  X,
} from 'lucide-react'
import { QualityApiError, qualityApi } from './api'
import ShipmentAssignmentForm from './ShipmentAssignmentForm'
import CustomerFilterCombobox from './CustomerFilterCombobox'
import { ageInDays, formatCompletionDays, formatCurrency, formatDate, formatDateTime, formatShipDate } from './format'
import ShipmentCommentsDrawer from './ShipmentCommentsDrawer'
import { readShipmentDeepLink } from './shippingDeepLink'
import { normalizeShippingScope } from './shippingScope'
import { displayShipmentNumber } from './shipmentNumber'
import { useArdaAutoRefresh } from './useArdaAutoRefresh'
import { canRunQualityAction } from './workflowPermissions'
import type { ShippingScope } from './shippingScope'
import type {
  AssignmentOptions,
  AuditEntry,
  FieldAccess,
  QualityAssuranceUser,
  Shipment,
  ShipmentFieldKey,
  ShipmentList,
  ShipmentLookup,
  ShippingColumnLayout,
  ShippingLayout,
} from './types'

const PERMISSIONS = {
  create: 'quality-assurance.shipments.create',
  assignmentView: 'quality-assurance.assignments.view',
  assignmentGroup: 'quality-assurance.assignments.group',
  assignmentUser: 'quality-assurance.assignments.user',
  managerReview: 'quality-assurance.dashboard.manager-review',
  ship: 'quality-assurance.shipments.mark-shipped',
  audit: 'quality-assurance.audit.view',
  viewAll: 'quality-assurance.shipments.view-all',
  teamView: 'quality-assurance.dashboard.team-view',
} as const

const EDITABLE_STATUS_OPTIONS = [
  'WIP',
  'Pending Source',
  'Pending Customer Service',
  'Pending FAI Approval',
]

const FILTER_STATUS_OPTIONS = [...EDITABLE_STATUS_OPTIONS, 'Ready to Ship']

const TASK_TYPES = ['General', 'Source Inspection', 'FAI Approval', 'Customer Feedback', 'Documentation', 'Final Review']

interface ShipmentDraft {
  status: string
  salesOrderNumber: string
  qaArrivalDate: string
  purchaseOrderNumber: string
  customer: string
  taskType: string
  shipDate: string
  holdReason: string
  sourceRequestedDate: string
  nextAction: string
  comments: string
  parts: ShipmentPartDraft[]
}

interface ShipmentPartDraft {
  id: number | null
  partNumber: string
  quantity: string
  unitPrice: string
  lineItemNumber: string
}

type ScalarDraftKey = Exclude<keyof ShipmentDraft, 'parts'>

const FIELD_KEYS: ScalarDraftKey[] = [
  'status', 'salesOrderNumber', 'qaArrivalDate', 'purchaseOrderNumber',
  'customer', 'taskType', 'shipDate', 'holdReason',
  'sourceRequestedDate', 'nextAction', 'comments',
]

function draftFor(shipment?: Shipment | null): ShipmentDraft {
  const today = new Date()
  const localToday = `${today.getFullYear()}-${String(today.getMonth() + 1).padStart(2, '0')}-${String(today.getDate()).padStart(2, '0')}`
  return {
    status: shipment?.status ?? 'WIP',
    salesOrderNumber: shipment?.salesOrderNumber ?? '',
    qaArrivalDate: shipment?.qaArrivalDate ?? localToday,
    purchaseOrderNumber: shipment?.purchaseOrderNumber ?? '',
    customer: shipment?.customer ?? '',
    taskType: shipment?.taskType ?? 'General',
    shipDate: shipment?.shipDate ?? '',
    holdReason: shipment?.holdReason ?? '',
    sourceRequestedDate: shipment?.sourceRequestedDate ?? '',
    nextAction: shipment?.nextAction ?? '',
    comments: shipment?.comments ?? '',
    parts: shipment?.parts?.length
      ? shipment.parts.map((part) => ({
        id: part.id,
        partNumber: part.partNumber,
        quantity: part.quantity?.toString() ?? '',
        unitPrice: part.unitPrice?.toFixed(2) ?? '',
        lineItemNumber: part.lineItemNumber?.toString() ?? '',
      }))
      : [{
        id: null,
        partNumber: shipment?.partNumber ?? '',
        quantity: shipment?.quantity?.toString() ?? '',
        unitPrice: shipment?.quantity && shipment.dollarValue != null
          ? (shipment.dollarValue / shipment.quantity).toFixed(2)
          : '',
        lineItemNumber: '',
      }],
  }
}

function fieldValue(draft: ShipmentDraft, key: ScalarDraftKey) {
  const value = draft[key]
  return value === '' ? null : value
}

function partValues(draft: ShipmentDraft) {
  return draft.parts.map((part) => ({
    id: part.id,
    partNumber: part.partNumber.trim(),
    quantity: part.quantity === '' ? null : Number(part.quantity),
    unitPrice: part.unitPrice === '' ? null : Number(part.unitPrice),
    lineItemNumber: part.lineItemNumber.trim() || null,
  }))
}

function normalizeShipperNumber(value: string) {
  const normalized = value.trim()
  if (/^SHP-/i.test(normalized)) return normalized
  if (/^SO/i.test(normalized)) return `SHP-${normalized}`
  return normalized ? `SHP-SO${normalized}` : ''
}

function Highlight({ value, query }: { value: string; query: string }) {
  const search = query.trim()
  if (!search) return value
  const index = value.toLowerCase().indexOf(search.toLowerCase())
  if (index < 0) return value
  return <>{value.slice(0, index)}<mark>{value.slice(index, index + search.length)}</mark>{value.slice(index + search.length)}</>
}

type WorklistColumnKey =
  | 'status'
  | 'salesOrderNumber'
  | 'qaArrivalDate'
  | 'partNumber'
  | 'purchaseOrderNumber'
  | 'customer'
  | 'quantity'
  | 'dollarValue'
  | 'shipDate'
  | 'shippedAt'
  | 'holdReason'
  | 'sourceRequestedDate'
  | 'action'
  | 'lastWorkedAt'
  | 'comments'
  | 'queueAge'

interface WorklistColumn {
  key: WorklistColumnKey
  label: string
  width: number
}

const SORT_PARAMETERS: Record<WorklistColumnKey, string> = {
  status: 'status',
  salesOrderNumber: 'sales-order',
  qaArrivalDate: 'qa-arrival',
  partNumber: 'part-number',
  purchaseOrderNumber: 'purchase-order',
  customer: 'customer',
  quantity: 'quantity',
  dollarValue: 'dollar-value',
  shipDate: 'ship-date',
  shippedAt: 'shipped-at',
  holdReason: 'hold-reason',
  sourceRequestedDate: 'source-scheduled',
  action: 'action',
  lastWorkedAt: 'last-worked',
  comments: 'comments',
  queueAge: 'queue-age',
}

function actionOwner(shipment: Shipment, canViewAssignment: boolean) {
  if (!canViewAssignment) {
    return {
      primary: shipment.nextAction || 'Assignment Hidden',
      secondary: shipment.nextAction ? 'Current Action Owner' : 'No Owner Available',
      isUnassigned: !shipment.nextAction,
    }
  }
  if (shipment.assignedDisplayName) {
    return {
      primary: shipment.assignedDisplayName,
      secondary: shipment.assignedGroupName || 'Individual Owner',
      isUnassigned: false,
    }
  }
  if (shipment.assignedGroupName) {
    return {
      primary: 'Team Queue',
      secondary: shipment.assignedGroupName,
      isUnassigned: false,
    }
  }
  return {
    primary: shipment.nextAction || 'Unassigned',
    secondary: shipment.nextAction ? 'Not Linked To An Active User' : 'Needs Assignment',
    isUnassigned: true,
  }
}

function ShipmentForm({
  shipment,
  assignmentOptions,
  fields,
  canSave,
  onClose,
  onSaved,
}: {
  shipment?: Shipment | null
  assignmentOptions?: AssignmentOptions | null
  fields: FieldAccess[]
  canSave: boolean
  onClose: () => void
  onSaved: (shipment: Shipment) => void
}) {
  const [draft, setDraft] = useState(() => draftFor(shipment))
  const [groupId, setGroupId] = useState('')
  const [userId, setUserId] = useState('')
  const creationRequestId = useRef(crypto.randomUUID())
  const formRef = useRef<HTMLFormElement>(null)
  const [saving, setSaving] = useState(false)
  const [lookingUp, setLookingUp] = useState(false)
  const [lookupMessage, setLookupMessage] = useState<string | null>(null)
  const [matchedShipped, setMatchedShipped] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const editable = useMemo(() => new Map(fields.map((field) => [field.key, field.canEdit])), [fields])
  const creating = !shipment
  const creationTeams = assignmentOptions?.groups.filter((team) => assignmentOptions.creationGroupIds?.includes(team.id)) ?? []
  const creationMembers = assignmentOptions?.users.filter((member) => member.groupIds.includes(Number(groupId))
    && (member.id === assignmentOptions.currentUserId || assignmentOptions.userAssignableGroupIds?.includes(Number(groupId)))) ?? []

  useEffect(() => {
    const previousFocus = document.activeElement instanceof HTMLElement ? document.activeElement : null
    const firstRequired = formRef.current?.querySelector<HTMLElement>('input[required]:not([disabled])')
    const firstControl = formRef.current?.querySelector<HTMLElement>('select:not([disabled]), input:not([disabled]), textarea:not([disabled]), button:not([disabled])')
    if (firstRequired) firstRequired.focus()
    else firstControl?.focus()
    return () => previousFocus?.focus()
  }, [])

  function update(key: ScalarDraftKey, value: string) {
    if (key === 'salesOrderNumber' && value !== draft.salesOrderNumber) {
      setMatchedShipped(false)
      setLookupMessage(null)
    }
    setDraft((current) => ({ ...current, [key]: value }))
  }

  function updatePart(index: number, key: Exclude<keyof ShipmentPartDraft, 'id'>, value: string) {
    setDraft((current) => ({
      ...current,
      parts: current.parts.map((part, partIndex) => partIndex === index
        ? { ...part, [key]: value }
        : part),
    }))
  }

  function addPart() {
    setDraft((current) => ({
      ...current,
      parts: [...current.parts, { id: null, partNumber: '', quantity: '', unitPrice: '', lineItemNumber: '' }],
    }))
  }

  function removePart(index: number) {
    setDraft((current) => ({
      ...current,
      parts: current.parts.filter((_, partIndex) => partIndex !== index),
    }))
  }

  async function lookupShipment() {
    const shipperNumber = normalizeShipperNumber(draft.salesOrderNumber)
    if (!shipperNumber) {
      setError('Enter the Fulcrum shipper number first.')
      return
    }
    setLookingUp(true)
    setError(null)
    setLookupMessage(null)
    setMatchedShipped(false)
    try {
      const result = await qualityApi<ShipmentLookup>('/api/shipments/lookup', {
        method: 'POST',
        body: JSON.stringify({ shipperNumber }),
      })
      setDraft((current) => ({
        ...current,
        status: 'WIP',
        salesOrderNumber: result.shipperNumber,
        purchaseOrderNumber: result.purchaseOrderNumber ?? current.purchaseOrderNumber,
        customer: result.customer ?? current.customer,
        shipDate: result.shipByDate ?? current.shipDate,
        parts: result.parts.length
          ? result.parts.map((part) => ({
            id: null,
            partNumber: part.partNumber,
            quantity: part.quantity?.toString() ?? '',
            unitPrice: part.unitPrice?.toFixed(2) ?? '',
            lineItemNumber: part.lineItemNumber?.toString() ?? '',
          }))
          : current.parts,
      }))
      setMatchedShipped(result.isShipped)
      setLookupMessage(result.isShipped
        ? `Fulcrum shows ${result.shipperNumber} as shipped${result.shippedAt ? ` on ${formatShipDate(result.shippedAt)}` : ''}. Review the imported values before saving to Closed Shipments.`
        : `Fulcrum matched ${result.shipperNumber}${result.externalStatus ? ` · ${result.externalStatus}` : ''}. Review the imported values, then add it to the queue.`)
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : 'Fulcrum shipment lookup failed.')
    } finally {
      setLookingUp(false)
    }
  }

  async function submit(event: React.FormEvent) {
    event.preventDefault()
    if (!canSave) return
    setSaving(true)
    setError(null)
    try {
      let saved: Shipment
      const parts = partValues(draft)
      if (creating) {
        const body: Record<string, unknown> = Object.fromEntries(FIELD_KEYS
          .filter((key) => key !== 'taskType')
          .map((key) => [key, fieldValue(draft, key)]))
        const firstPart = parts[0]
        Object.assign(body, {
          partNumber: firstPart?.partNumber ?? null,
          quantity: firstPart?.quantity ?? null,
          dollarValue: firstPart?.quantity != null && firstPart.unitPrice != null
            ? firstPart.quantity * firstPart.unitPrice
            : null,
          parts,
          creationRequestId: creationRequestId.current,
          assignedGroupId: groupId ? Number(groupId) : null,
          assignedUserId: userId ? Number(userId) : null,
        })
        saved = await qualityApi<Shipment>('/api/shipments', { method: 'POST', body: JSON.stringify(body) })
      } else {
        const original = draftFor(shipment)
        const changes: Record<string, unknown> = Object.fromEntries(FIELD_KEYS
          .filter((key) => editable.get(key as ShipmentFieldKey))
          .filter((key) => fieldValue(draft, key) !== fieldValue(original, key))
          .map((key) => [key, fieldValue(draft, key)]))
        if (JSON.stringify(parts) !== JSON.stringify(partValues(original))) changes.parts = parts
        if (!Object.keys(changes).length) { onClose(); return }
        saved = await qualityApi<Shipment>(`/api/shipments/${shipment.id}`, {
          method: 'PATCH',
          body: JSON.stringify({ version: shipment.version, changes }),
        })
      }
      onSaved(saved)
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : 'Shipment could not be saved.')
    } finally {
      setSaving(false)
    }
  }

  const can = (key: ShipmentFieldKey) => editable.get(key) === true
  const canUse = (key: ShipmentFieldKey) => creating ? canSave : can(key)

  function handleDialogKeyDown(event: React.KeyboardEvent<HTMLElement>) {
    if (event.key === 'Escape') {
      event.preventDefault()
      onClose()
      return
    }
    if (event.key !== 'Tab') return
    const focusable = [...(event.currentTarget.querySelectorAll<HTMLElement>(
      'button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [href], [tabindex]:not([tabindex="-1"])',
    ))].filter((element) => element.getClientRects().length > 0)
    if (!focusable.length) return
    const first = focusable[0]
    const last = focusable[focusable.length - 1]
    if (event.shiftKey && document.activeElement === first) {
      event.preventDefault()
      last.focus()
    } else if (!event.shiftKey && document.activeElement === last) {
      event.preventDefault()
      first.focus()
    }
  }

  return (
    <div className="modal-backdrop" role="presentation" onMouseDown={(event) => { if (event.target === event.currentTarget) onClose() }}>
      <section className="modal shipment-form-modal" role="dialog" aria-modal="true" aria-labelledby="shipment-form-title" onKeyDown={handleDialogKeyDown}>
        <header><div><span className="eyebrow">{creating ? 'New Queue Item' : `Shipment ${shipment.salesOrderNumber ?? shipment.id}`}</span><h2 id="shipment-form-title">{creating ? 'Add Shipping Status Record' : 'Edit Shipment Details'}</h2></div><button className="icon-button" type="button" onClick={onClose} aria-label="Close"><X size={18} /></button></header>
        <form ref={formRef} onSubmit={submit}>
          {error && <p className="notice error"><AlertTriangle size={16} />{error}</p>}
          <div className="form-grid">
            {canUse('status') && <label><span>Status</span><select value={draft.status} onChange={(event) => update('status', event.target.value)}>{!EDITABLE_STATUS_OPTIONS.includes(draft.status) && <option value={draft.status} disabled>{draft.status} (system status)</option>}{EDITABLE_STATUS_OPTIONS.map((status) => <option key={status}>{status}</option>)}</select></label>}
            {!creating && can('taskType') && <label><span>Task Type</span><input list="qa-task-types" value={draft.taskType} onChange={(event) => update('taskType', event.target.value)} /><datalist id="qa-task-types">{TASK_TYPES.map((type) => <option key={type}>{type}</option>)}</datalist></label>}
            {canUse('salesOrderNumber') && <label className={creating ? 'shipper-lookup-field' : undefined}><span>Shipper Number <b className="required-marker" aria-hidden="true">*</b></span><span className="shipper-lookup-control"><input required aria-required="true" readOnly={lookingUp} placeholder="SHP-SO1234-1" value={draft.salesOrderNumber} onChange={(event) => update('salesOrderNumber', event.target.value)} onBlur={() => { if (creating && draft.salesOrderNumber.trim()) update('salesOrderNumber', normalizeShipperNumber(draft.salesOrderNumber)) }} />{creating && <button className="button ghost compact" type="button" disabled={lookingUp || !draft.salesOrderNumber.trim()} onClick={() => void lookupShipment()}>{lookingUp ? 'Checking...' : 'Confirm & pull'}</button>}</span><small>Enter the number after SHP-SO, or paste the complete Fulcrum shipper number.</small></label>}
            {canUse('purchaseOrderNumber') && <label><span>PO Number <b className="required-marker" aria-hidden="true">*</b></span><input required aria-required="true" value={draft.purchaseOrderNumber} onChange={(event) => update('purchaseOrderNumber', event.target.value)} /></label>}
            {canUse('customer') && <label><span>Customer <b className="required-marker" aria-hidden="true">*</b></span><input required aria-required="true" value={draft.customer} onChange={(event) => update('customer', event.target.value)} /></label>}
            {canUse('qaArrivalDate') && <label><span>Shipment Arrival Date <b className="required-marker" aria-hidden="true">*</b></span><input required aria-required="true" type="date" value={draft.qaArrivalDate} onChange={(event) => update('qaArrivalDate', event.target.value)} /></label>}
            {canUse('shipDate') && <label><span>Ship By Date</span><input type="date" value={draft.shipDate} onChange={(event) => update('shipDate', event.target.value)} /><small>Filled from Fulcrum when the shipment has a ship-by date.</small></label>}
            {canUse('partNumber') && <fieldset className="shipment-parts-editor span-2"><legend>Part Lines</legend>{draft.parts.map((part, index) => {
              const lineTotal = part.quantity !== '' && part.unitPrice !== ''
                ? Number(part.quantity) * Number(part.unitPrice)
                : null
              return <div className="shipment-part-row" key={index}>
                <label><span>Line Item</span><input disabled={!canUse('partNumber')} type="text" value={part.lineItemNumber} onChange={(event) => updatePart(index, 'lineItemNumber', event.target.value)} placeholder="From Fulcrum or enter manually" /></label>
                <label><span>Part Number <b className="required-marker" aria-hidden="true">*</b></span><input required aria-required="true" value={part.partNumber} onChange={(event) => updatePart(index, 'partNumber', event.target.value)} /></label>
                <label><span>Quantity {creating && <b className="required-marker" aria-hidden="true">*</b>}</span><input required={creating} aria-required={creating} disabled={!canUse('quantity')} type="number" min="0" step="1" value={part.quantity} onChange={(event) => updatePart(index, 'quantity', event.target.value)} /></label>
                <label className="currency-field"><span>Unit Price</span><div><b>$</b><input disabled={!canUse('dollarValue')} type="number" min="0" step="0.01" value={part.unitPrice} onChange={(event) => updatePart(index, 'unitPrice', event.target.value)} /></div></label>
                <span className="part-line-total"><small>Line Total</small><strong>{lineTotal == null || !Number.isFinite(lineTotal) ? 'Not Set' : formatCurrency(lineTotal)}</strong></span>
                {draft.parts.length > 1 && <button className="icon-button part-remove" type="button" onClick={() => removePart(index)} aria-label={`Remove part line ${index + 1}`}><X size={15} /></button>}
              </div>
            })}<button className="button ghost add-part-line" type="button" onClick={addPart}><Plus size={14} /> Add Part Number</button></fieldset>}
            {canUse('sourceRequestedDate') && <label><span>Source Scheduled</span><input type="date" value={draft.sourceRequestedDate} onChange={(event) => update('sourceRequestedDate', event.target.value)} /></label>}
            {canUse('nextAction') && <label className="span-2"><span>Next Action</span><textarea rows={2} value={draft.nextAction} onChange={(event) => update('nextAction', event.target.value)} /></label>}
            {canUse('holdReason') && <label className="span-2"><span>Hold Reason</span><textarea rows={3} value={draft.holdReason} onChange={(event) => update('holdReason', event.target.value)} /></label>}
            {creating && canUse('comments') && <label className="span-2"><span>Initial Comment</span><textarea rows={3} value={draft.comments} onChange={(event) => update('comments', event.target.value)} /></label>}
          </div>
          {creating && <fieldset className="assignment-fields shipment-creation-assignment">
            <legend>Assignment (Optional)</legend>
            <label><span>Responsible Team</span><select value={groupId} onChange={(event) => { setGroupId(event.target.value); setUserId('') }}>
              <option value="">Automatic Routing / Manager Review</option>
              {creationTeams.map((team) => <option key={team.id} value={team.id}>{team.name}</option>)}
            </select><small>If no team is selected and no rule matches, the shipment goes to Needs Assignment.</small></label>
            <label><span>Individual Owner</span><select value={userId} disabled={!groupId} onChange={(event) => setUserId(event.target.value)}>
              <option value="">{groupId ? 'Team Queue' : 'Choose a team first'}</option>
              {creationMembers.map((member) => <option key={member.id} value={member.id}>{member.id === assignmentOptions?.currentUserId ? 'Assign to me' : member.displayName}</option>)}
            </select></label>
          </fieldset>}
          {lookupMessage && <p className="notice success">{lookupMessage}</p>}
          {!canSave && <p className="notice error"><AlertTriangle size={16} />Your current access does not allow {creating ? 'creating shipments' : 'editing this shipment'}.</p>}
          <footer><button className="button ghost" type="button" onClick={onClose}>Cancel</button><button className="button primary" disabled={saving || lookingUp || !canSave} type="submit">{saving ? 'Saving...' : creating ? (matchedShipped ? 'Save Shipment' : 'Add to queue') : 'Save changes'}</button></footer>
        </form>
      </section>
    </div>
  )
}

function AssignmentDialog({
  shipment,
  onClose,
  onSaved,
}: {
  shipment: Shipment
  onClose: () => void
  onSaved: (shipment: Shipment) => void
}) {
  return (
    <div className="modal-backdrop" role="presentation">
      <section className="modal assignment-modal" role="dialog" aria-modal="true" aria-labelledby="assignment-title">
        <header><div><span className="eyebrow">Queue Routing</span><h2 id="assignment-title">Assign {shipment.salesOrderNumber ?? `Shipment ${shipment.id}`}</h2></div><button className="icon-button" type="button" onClick={onClose} aria-label="Close"><X size={18} /></button></header>
        <ShipmentAssignmentForm shipment={shipment} onCancel={onClose} onSaved={onSaved} />
      </section>
    </div>
  )
}

function DetailDrawer({
  shipment,
  user,
  fields,
  onClose,
  onEdit,
  onAssign,
  onOpenComments,
  onUpdated,
  canViewAssignment,
  canAssign,
}: {
  shipment: Shipment
  user: QualityAssuranceUser
  fields: FieldAccess[]
  onClose: () => void
  onEdit: () => void
  onAssign: () => void
  onOpenComments: () => void
  onUpdated: (shipment: Shipment) => void
  canViewAssignment: boolean
  canAssign: boolean
}) {
  const [audit, setAudit] = useState<AuditEntry[] | null>(null)
  const [auditError, setAuditError] = useState<string | null>(null)
  const [completingQa, setCompletingQa] = useState(false)
  const [workflowError, setWorkflowError] = useState<string | null>(null)
  const drawerScrollRef = useRef<HTMLDivElement>(null)
  const auditSectionRef = useRef<HTMLElement>(null)
  const canEdit = canRunQualityAction(user, 'shipment-updated', fields.some((field) => field.canEdit))
  const canAudit = user.permissions.includes(PERMISSIONS.audit)
  const canCompleteQa = user.permissions.includes(PERMISSIONS.ship)
    && canRunQualityAction(user, 'qa-completed', true)
    && !shipment.isShipped
    && shipment.status?.trim().toLowerCase() !== 'ready to ship'
  const owner = actionOwner(shipment, canViewAssignment)

  async function loadAudit() {
    if (audit) {
      auditSectionRef.current?.scrollIntoView({ behavior: 'smooth', block: 'start' })
      return
    }
    setAuditError(null)
    try { setAudit(await qualityApi<AuditEntry[]>(`/api/shipments/${shipment.id}/audit`)) }
    catch (cause) { setAuditError(cause instanceof Error ? cause.message : 'Audit history unavailable.') }
  }

  useEffect(() => {
    if (audit) auditSectionRef.current?.scrollIntoView({ behavior: 'smooth', block: 'start' })
  }, [audit])

  function closeAudit() {
    setAudit(null)
    drawerScrollRef.current?.scrollTo({ top: 0, behavior: 'smooth' })
  }

  async function markQaComplete() {
    if (!canCompleteQa) return
    setCompletingQa(true)
    setWorkflowError(null)
    try {
      const updated = await qualityApi<Shipment>(`/api/shipments/${shipment.id}/qa-complete`, {
        method: 'POST', body: JSON.stringify({ version: shipment.version }),
      })
      onUpdated(updated)
    } catch (cause) {
      setWorkflowError(cause instanceof Error ? cause.message : 'QA completion could not be saved.')
    } finally { setCompletingQa(false) }
  }

  const visible = (key: ShipmentFieldKey) => fields.some((field) => field.key === key && field.canView)
  return (
    <div className="drawer-layer" role="presentation" onMouseDown={(event) => { if (event.target === event.currentTarget) onClose() }}>
      <aside className="detail-drawer" role="dialog" aria-modal="true" aria-labelledby="drawer-title">
        <header className="drawer-head"><div><span className="eyebrow">Shipping Record</span><h2 id="drawer-title">{shipment.externalShipmentUrl && shipment.salesOrderNumber ? <a className="external-record-link" href={shipment.externalShipmentUrl} target="_blank" rel="noreferrer">{displayShipmentNumber(shipment.salesOrderNumber)}<ExternalLink size={15} /></a> : displayShipmentNumber(shipment.salesOrderNumber) ?? `Shipment ${shipment.id}`}</h2><p>{shipment.customer ?? 'Customer hidden'} · {shipment.partNumber ?? 'Part number hidden'}</p></div><button className="icon-button" type="button" onClick={onClose} aria-label="Close"><X size={19} /></button></header>
        <div className="drawer-actions">
          {canEdit && <button className="button ghost" type="button" onClick={onEdit}><Pencil size={14} /> Edit</button>}
          {canAssign && <button className="button ghost" type="button" onClick={onAssign}><UserRoundCheck size={14} /> Assign</button>}
          {canAudit && <button className="button ghost" type="button" onClick={() => void loadAudit()}><FileClock size={14} /> Audit Trail</button>}
          {canCompleteQa && <button className="button primary" disabled={completingQa} type="button" onClick={() => void markQaComplete()}><PackageCheck size={14} /> {completingQa ? 'Saving...' : 'QA Complete'}</button>}
        </div>
        <div className="drawer-scroll" ref={drawerScrollRef}>
          <section className="shipment-hero">
            <span className={`status-badge ${shipment.isShipped ? 'shipped' : ''}`}>{shipment.status ?? 'Status hidden'}</span>
            <span className={`due-pill ${shipment.dueState.toLowerCase().replaceAll(' ', '-')}`}><span />{shipment.dueState}</span>
            <span className="age-badge"><Clock3 size={13} /> {ageInDays(shipment.createdAt)} days in queue</span>
          </section>
          {(canViewAssignment || visible('nextAction')) && <section className="detail-section"><h3>Action</h3><dl><div><dt>Current Owner</dt><dd>{owner.primary}</dd></div><div><dt>{owner.isUnassigned && shipment.nextAction ? 'Assignment Status' : 'Responsible Team'}</dt><dd>{owner.secondary}</dd></div></dl></section>}
          <section className="detail-section"><h3>Shipment Details</h3><dl>
            {visible('qaArrivalDate') && <div><dt>Shipment Arrival</dt><dd>{formatDate(shipment.qaArrivalDate)}</dd></div>}
            {visible('shipDate') && <div><dt>Ship By</dt><dd>{formatDate(shipment.shipDate)}</dd></div>}
            {shipment.isShipped && visible('shipDate') && <div><dt>Ship Date</dt><dd>{formatShipDate(shipment.shippedAt)}</dd></div>}
            {visible('purchaseOrderNumber') && <div><dt>P.O.</dt><dd>{shipment.purchaseOrderNumber || 'Not set'}</dd></div>}
            {visible('salesOrderNumber') && <div><dt>Shipper Number</dt><dd>{shipment.salesOrderNumber || 'Not set'}</dd></div>}
            {visible('taskType') && <div><dt>Task Type</dt><dd>{shipment.taskType || 'Not set'}</dd></div>}
            {visible('quantity') && <div><dt>Quantity</dt><dd>{shipment.quantity?.toLocaleString() ?? 'Not set'}</dd></div>}
            {visible('dollarValue') && <div><dt>Dollar Value</dt><dd>{formatCurrency(shipment.dollarValue)}</dd></div>}
            {visible('sourceRequestedDate') && <div><dt>Source Scheduled</dt><dd>{formatDate(shipment.sourceRequestedDate)}</dd></div>}
            {visible('lastWorkedAt') && <div><dt>Last Worked</dt><dd>{formatDateTime(shipment.lastWorkedAt)}</dd></div>}
            {shipment.isShipped && <div><dt>Days To Completion</dt><dd>{formatCompletionDays(shipment.completionDays)}</dd></div>}
          </dl></section>
          {visible('partNumber') && <section className="detail-section"><h3>Part Lines</h3><div className="shipment-part-list"><div className="shipment-part-list-head"><span>Line</span><span>Part Number</span>{visible('quantity') && <span>Quantity</span>}{visible('dollarValue') && <><span>Unit Price</span><span>Total</span></>}</div>{shipment.parts.map((part) => <div className="shipment-part-list-row" key={part.id || `${part.displayOrder}-${part.partNumber}`}><span>{part.lineItemNumber ?? '—'}</span><strong>{part.partNumber}</strong>{visible('quantity') && <span>{part.quantity?.toLocaleString() ?? 'Not Set'}</span>}{visible('dollarValue') && <><span>{formatCurrency(part.unitPrice)}</span><span>{formatCurrency(part.totalValue)}</span></>}</div>)}</div></section>}
          {visible('holdReason') && <section className="detail-section narrative"><h3>Hold Reason</h3><p>{shipment.holdReason || 'No hold reason recorded.'}</p></section>}
          {visible('comments') && <section className="detail-section narrative"><h3>Comments</h3><p>{shipment.comments || 'No comments yet.'}</p><button className="button ghost" type="button" onClick={onOpenComments}><MessageSquare size={14} /> Open Conversation</button></section>}
          {auditError && <p className="notice error"><AlertTriangle size={15} />{auditError}</p>}
          {workflowError && <p className="notice error"><AlertTriangle size={15} />{workflowError}</p>}
          {audit && <section className="detail-section audit-section" ref={auditSectionRef}><div className="audit-section-head"><h3>Audit Trail</h3><button className="button ghost compact" type="button" onClick={closeAudit}><X size={13} /> Close Audit</button></div>{audit.map((entry) => <article className="audit-entry" key={entry.id}><span className="audit-dot" /><div><strong>{entry.eventType.replace(/([A-Z])/g, ' $1').trim()}</strong><p>{entry.fieldName && <><b>{entry.fieldName}</b>: </>}{entry.oldValue && <del>{entry.oldValue}</del>}{entry.oldValue && entry.newValue && ' → '}{entry.newValue && <ins>{entry.newValue}</ins>}</p><small>{entry.displayName} · {formatDateTime(entry.occurredAt)}</small></div></article>)}</section>}
        </div>
      </aside>
    </div>
  )
}

export default function ShippingStatus({ user, reloadKey }: { user: QualityAssuranceUser; reloadKey: number }) {
  const canTeam = user.permissions.includes(PERMISSIONS.teamView) || user.permissions.includes(PERMISSIONS.viewAll)
  const canAll = user.permissions.includes(PERMISSIONS.viewAll)
  const [data, setData] = useState<ShipmentList | null>(null)
  const [status, setStatus] = useState<'open' | 'closed' | 'all'>(() => {
    const value = new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('status')
    return value === 'closed' || value === 'shipped' ? 'closed' : value === 'all' ? 'all' : 'open'
  })
  const [scope, setScope] = useState<ShippingScope>(() => {
    const value = new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('scope')
    return normalizeShippingScope(value, canTeam, canAll)
  })
  const [sortKey, setSortKey] = useState<WorklistColumnKey>('shipDate')
  const [sortDirection, setSortDirection] = useState<'asc' | 'desc'>('asc')
  const [search, setSearch] = useState('')
  const [shipmentStatusFilter, setShipmentStatusFilter] = useState('')
  const [customerFilters, setCustomerFilters] = useState<string[]>([])
  const [customerQuery, setCustomerQuery] = useState('')
  const [customerOptions, setCustomerOptions] = useState<string[]>([])
  const [customerOptionsLoading, setCustomerOptionsLoading] = useState(false)
  const [assigneeFilter, setAssigneeFilter] = useState('')
  const [filtersOpen, setFiltersOpen] = useState(false)
  const [assignmentOptions, setAssignmentOptions] = useState<AssignmentOptions | null>(null)
  const [exporting, setExporting] = useState(false)
  const deferredSearch = useDeferredValue(search)
  const [error, setError] = useState<string | null>(null)
  const [loading, setLoading] = useState(true)
  const [selected, setSelected] = useState<Shipment | null>(null)
  const [commentsOpen, setCommentsOpen] = useState(false)
  const [creating, setCreating] = useState(false)
  const [editing, setEditing] = useState(false)
  const [assigning, setAssigning] = useState(false)
  const [assignmentOrigin, setAssignmentOrigin] = useState<'list' | 'detail'>('detail')
  const [refresh, setRefresh] = useState(0)
  useArdaAutoRefresh(() => setRefresh((value) => value + 1), !creating && !editing && !assigning && !loading)
  const [successMessage, setSuccessMessage] = useState<string | null>(null)
  const [layout, setLayout] = useState<ShippingLayout | null>(null)
  const [savingLayout, setSavingLayout] = useState(false)
  const layoutWritePending = useRef(false)
  const layoutRef = useRef<ShippingLayout | null>(null)
  const draggedColumn = useRef<WorklistColumnKey | null>(null)
  const pendingDeepLink = useRef<ReturnType<typeof readShipmentDeepLink>>(null)
  const interactionState = useRef({ selected, editing, assigning })
  const successTimer = useRef<ReturnType<typeof setTimeout> | null>(null)

  useEffect(() => { interactionState.current = { selected, editing, assigning } }, [selected, editing, assigning])

  useEffect(() => () => {
    if (successTimer.current) clearTimeout(successTimer.current)
  }, [])

  useEffect(() => {
    const deepLink = readShipmentDeepLink(window.location.hash)
    if (!deepLink) return
    pendingDeepLink.current = deepLink
    if (deepLink.notificationId) {
      void qualityApi<void>(`/api/notifications/${deepLink.notificationId}/read`, { method: 'POST' })
        .then(() => window.dispatchEvent(new Event('arda:quality-mentions-updated')))
        .catch(() => {
          // The shipment remains directly accessible even if the inbox marker
          // could not be updated. The consumed URL prevents reopen loops.
        })
    }
    window.history.replaceState(
      null,
      '',
      `${window.location.pathname}${window.location.search}${deepLink.cleanedHash}`,
    )
  }, [reloadKey])

  useEffect(() => {
    const requestedScope = new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('scope')
    const requestedStatus = new URLSearchParams(window.location.hash.split('?')[1] ?? '').get('status')
    if (requestedScope !== null) setScope(normalizeShippingScope(requestedScope, canTeam, canAll))
    if (requestedStatus === 'open') setStatus('open')
    if (requestedStatus === 'closed' || requestedStatus === 'shipped') setStatus('closed')
  }, [canAll, canTeam, reloadKey])

  useEffect(() => {
    let active = true
    void qualityApi<ShippingLayout>('/api/shipping-layout')
      .then((next) => {
        if (!active) return
        layoutRef.current = next
        setLayout(next)
      })
      .catch((cause) => { if (active) setError(cause instanceof Error ? cause.message : 'Your saved column layout could not be loaded.') })
    return () => { active = false }
  }, [user.accountName])

  function queryParameters() {
    const query = new URLSearchParams({
      status,
      scope,
      sort: SORT_PARAMETERS[sortKey],
      direction: sortDirection,
    })
    if (deferredSearch.trim()) query.set('search', deferredSearch.trim())
    if (shipmentStatusFilter) query.set('shipmentStatus', shipmentStatusFilter)
    customerFilters.forEach((customer) => query.append('customer', customer))
    if (assigneeFilter) query.set('assignee', assigneeFilter)
    return query
  }

  useEffect(() => {
    void qualityApi<AssignmentOptions>('/api/assignment-options')
      .then(setAssignmentOptions)
      .catch(() => setAssignmentOptions(null))
  }, [user.permissions])

  useEffect(() => {
    let active = true
    setCustomerOptionsLoading(true)
    const query = new URLSearchParams({ status, scope })
    void qualityApi<string[]>(`/api/shipments/customer-options?${query}`)
      .then((options) => { if (active) setCustomerOptions(options) })
      .catch(() => { if (active) setCustomerOptions([]) })
      .finally(() => { if (active) setCustomerOptionsLoading(false) })
    return () => { active = false }
  }, [status, scope, reloadKey, refresh])

  useEffect(() => {
    let active = true
    setLoading(true)
    setError(null)
    const query = queryParameters()
    void qualityApi<ShipmentList>(`/api/shipments?${query}`)
      .then((next) => {
        if (!active) return
        startTransition(() => {
          setData(next)
          const deepLink = pendingDeepLink.current
          if (deepLink) {
            pendingDeepLink.current = null
            const requestedShipment = next.items.find((shipment) => shipment.id === deepLink.shipmentId) ?? null
            if (requestedShipment) {
              setSelected(requestedShipment)
              if (deepLink.openComments) setCommentsOpen(true)
            } else {
              void qualityApi<Shipment>(`/api/shipments/${deepLink.shipmentId}`)
                .then((shipment) => {
                  if (!active) return
                  setSelected(shipment)
                  if (deepLink.openComments) setCommentsOpen(true)
                })
                .catch((cause) => {
                  if (active) setError(cause instanceof Error ? cause.message : 'The mentioned shipment is unavailable.')
                })
            }
          } else {
            const current = interactionState.current
            if (current.selected && !current.editing && !current.assigning) setSelected(next.items.find((shipment) => shipment.id === current.selected!.id) ?? null)
          }
        })
      })
      .catch((cause) => { if (active) setError(cause instanceof Error ? cause.message : 'Shipping Status unavailable.') })
      .finally(() => { if (active) setLoading(false) })
    return () => { active = false }
  }, [status, scope, sortKey, sortDirection, deferredSearch, shipmentStatusFilter, customerFilters, assigneeFilter, reloadKey, refresh, user.permissions, user.workflowRestrictedActions])

  const fields = data?.fields ?? []
  const canCreate = canRunQualityAction(user, 'shipment-created', user.permissions.includes(PERMISSIONS.create))
  const canEdit = canRunQualityAction(user, 'shipment-updated', fields.some((field) => field.canEdit))
  const canReviewUnassigned = user.permissions.includes(PERMISSIONS.managerReview)
  const visibleFields = useMemo(() => new Set(
    fields.filter((field) => field.canView).map((field) => field.key),
  ), [fields])
  const canViewAssignment = user.permissions.includes(PERMISSIONS.assignmentView)
    || assignmentOptions?.canViewAssignments === true
  const canAssignGroup = canRunQualityAction(user, 'assignment-changed',
    assignmentOptions?.canAssignGroup ?? user.permissions.includes(PERMISSIONS.assignmentGroup))
  const canAssignUser = canRunQualityAction(user, 'assignment-changed',
    assignmentOptions?.canAssignUser ?? user.permissions.includes(PERMISSIONS.assignmentUser))
  const canAssign = canViewAssignment && (canAssignGroup || canAssignUser)
  const canAssignShipment = (shipment: Shipment) => !shipment.isShipped
    && (canAssign || canRunQualityAction(user, 'assignment-changed', shipment.canClaim === true))
  const availableColumns = useMemo<WorklistColumn[]>(() => [
    visibleFields.has('status') && { key: 'status', label: 'Status', width: 145 },
    visibleFields.has('salesOrderNumber') && { key: 'salesOrderNumber', label: 'Shipper Number', width: 125 },
    visibleFields.has('qaArrivalDate') && { key: 'qaArrivalDate', label: 'Shipment Arrival', width: 105 },
    visibleFields.has('partNumber') && { key: 'partNumber', label: 'Part Number', width: 140 },
    visibleFields.has('purchaseOrderNumber') && { key: 'purchaseOrderNumber', label: 'P.O.', width: 105 },
    visibleFields.has('customer') && { key: 'customer', label: 'Customer', width: 165 },
    visibleFields.has('quantity') && { key: 'quantity', label: 'Quantity', width: 65 },
    visibleFields.has('dollarValue') && { key: 'dollarValue', label: 'Dollar Value', width: 105 },
    visibleFields.has('shipDate') && { key: 'shipDate', label: 'Ship By', width: 125 },
    status !== 'open' && visibleFields.has('shipDate') && { key: 'shippedAt', label: 'Ship Date', width: 125 },
    visibleFields.has('holdReason') && { key: 'holdReason', label: 'Hold Reason', width: 155 },
    visibleFields.has('sourceRequestedDate') && { key: 'sourceRequestedDate', label: 'Source Scheduled', width: 105 },
    (visibleFields.has('nextAction') || canViewAssignment) && { key: 'action', label: 'Action', width: 180 },
    visibleFields.has('lastWorkedAt') && { key: 'lastWorkedAt', label: 'Last Worked', width: 105 },
    visibleFields.has('comments') && { key: 'comments', label: 'Comments', width: 185 },
    { key: 'queueAge', label: 'Queue Age', width: 65 },
  ].filter(Boolean) as WorklistColumn[], [canViewAssignment, status, visibleFields])
  const worklistColumns = useMemo<WorklistColumn[]>(() => {
    const byKey = new Map(availableColumns.map((column) => [column.key, column]))
    const configured = layout?.columns ?? availableColumns.map((column) => ({
      key: column.key,
      width: column.width,
      isVisible: true,
    }))
    const ordered = configured
      .map((column) => {
        const definition = byKey.get(column.key as WorklistColumnKey)
        return definition && column.isVisible ? { ...definition, width: column.width } : null
      })
      .filter(Boolean) as WorklistColumn[]
    const statusColumn = ordered.find((column) => column.key === 'status')
    return statusColumn
      ? [statusColumn, ...ordered.filter((column) => column.key !== 'status')]
      : ordered
  }, [availableColumns, layout])
  const attentionCount = data?.items.filter((shipment) => shipment.dueState === 'Past due' || shipment.dueState === 'Due today').length ?? 0
  const unassignedCount = canViewAssignment
    ? data?.items.filter((shipment) => !shipment.assignedGroupId && !shipment.assignedUserId).length ?? 0
    : 0
  const activeFilterCount = customerFilters.length + [shipmentStatusFilter, assigneeFilter].filter(Boolean).length
  const hasResettableState = Boolean(search.trim() || activeFilterCount > 0 || sortKey !== 'shipDate' || sortDirection !== 'asc')

  function openShipment(shipment: Shipment) {
    setSelected(shipment)
  }

  function closeComments() {
    setCommentsOpen(false)
    const [path, rawQuery = ''] = window.location.hash.split('?')
    const query = new URLSearchParams(rawQuery)
    if (query.has('comments')) {
      query.delete('comments')
      const suffix = query.toString()
      window.history.replaceState(null, '', `${window.location.pathname}${window.location.search}${path}${suffix ? `?${suffix}` : ''}`)
    }
  }

  function openAssignment(event: React.MouseEvent, shipment: Shipment) {
    event.stopPropagation()
    setAssignmentOrigin('list')
    setSelected(shipment)
    setAssigning(true)
  }

  function closeAssignment() {
    setAssigning(false)
    if (assignmentOrigin === 'list') setSelected(null)
  }

  function toggleSort(key: WorklistColumnKey) {
    if (sortKey === key) {
      setSortDirection((current) => current === 'asc' ? 'desc' : 'asc')
      return
    }
    setSortKey(key)
    setSortDirection('asc')
  }

  async function persistColumns(columns: ShippingColumnLayout[]) {
    const current = layoutRef.current
    if (!current || layoutWritePending.current) return
    layoutWritePending.current = true
    setSavingLayout(true)
    const statusColumn = columns.find((column) => column.key === 'status')
    const normalized = statusColumn
      ? [statusColumn, ...columns.filter((column) => column.key !== 'status')]
      : columns
    const optimistic = { ...current, columns: normalized }
    layoutRef.current = optimistic
    setLayout(optimistic)
    try {
      const saved = await qualityApi<ShippingLayout>('/api/shipping-layout', {
        method: 'PUT',
        body: JSON.stringify({ columns: normalized, version: current.version }),
      })
      layoutRef.current = saved
      setLayout(saved)
    } catch (cause) {
      layoutRef.current = current
      setLayout(current)
      if (cause instanceof QualityApiError && cause.status === 409) {
        try {
          const latest = await qualityApi<ShippingLayout>('/api/shipping-layout')
          layoutRef.current = latest
          setLayout(latest)
          setError('Your column layout changed in another tab. The latest layout was loaded. Try the change again.')
        } catch {
          setError('Your column layout changed in another tab. Reload Shipping Status and try again.')
        }
      } else {
        setError(cause instanceof Error ? cause.message : 'Your column layout could not be saved.')
      }
    } finally {
      layoutWritePending.current = false
      setSavingLayout(false)
    }
  }

  function moveColumn(targetKey: WorklistColumnKey) {
    const sourceKey = draggedColumn.current
    draggedColumn.current = null
    if (!sourceKey || sourceKey === 'status' || targetKey === 'status' || sourceKey === targetKey || !layoutRef.current) return
    const columns = [...layoutRef.current.columns]
    const sourceIndex = columns.findIndex((column) => column.key === sourceKey)
    const targetIndex = columns.findIndex((column) => column.key === targetKey)
    if (sourceIndex < 0 || targetIndex < 0) return
    const [source] = columns.splice(sourceIndex, 1)
    columns.splice(targetIndex, 0, source)
    void persistColumns(columns)
  }

  function beginResize(event: React.PointerEvent, key: WorklistColumnKey) {
    if (!layoutRef.current || layoutWritePending.current || !event.isPrimary || event.button !== 0) return
    event.preventDefault()
    event.stopPropagation()
    const startX = event.clientX
    const pointerId = event.pointerId
    const starting = layoutRef.current.columns.find((column) => column.key === key)
    if (!starting) return
    const maximum = key === 'holdReason' || key === 'comments' || key === 'action' ? 640 : 480
    let latestWidth = starting.width
    const move = (moveEvent: PointerEvent) => {
      if (moveEvent.pointerId !== pointerId) return
      latestWidth = Math.max(28, Math.min(maximum, Math.round(starting.width + moveEvent.clientX - startX)))
      setLayout((current) => current ? {
        ...current,
        columns: current.columns.map((column) => column.key === key ? { ...column, width: latestWidth } : column),
      } : current)
    }
    const stop = (stopEvent: PointerEvent) => {
      if (stopEvent.pointerId !== pointerId) return
      window.removeEventListener('pointermove', move)
      window.removeEventListener('pointerup', stop)
      window.removeEventListener('pointercancel', stop)
      const current = layoutRef.current
      if (!current) return
      if (stopEvent.type === 'pointercancel' || layoutWritePending.current) {
        setLayout(current)
        return
      }
      if (latestWidth === starting.width) return
      void persistColumns(current.columns.map((column) => column.key === key ? { ...column, width: latestWidth } : column))
    }
    window.addEventListener('pointermove', move)
    window.addEventListener('pointerup', stop)
    window.addEventListener('pointercancel', stop)
  }

  async function resetColumns() {
    if (layoutWritePending.current) return
    layoutWritePending.current = true
    setSavingLayout(true)
    try {
      const defaults = await qualityApi<ShippingLayout>('/api/shipping-layout', { method: 'DELETE' })
      layoutRef.current = defaults
      setLayout(defaults)
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : 'The default column layout could not be restored.')
    } finally {
      layoutWritePending.current = false
      setSavingLayout(false)
    }
  }

  function resetFiltersAndSort() {
    setSearch('')
    setShipmentStatusFilter('')
    setCustomerFilters([])
    setCustomerQuery('')
    setAssigneeFilter('')
    setSortKey('shipDate')
    setSortDirection('asc')
  }

  function addCustomerFilter(customer: string) {
    setCustomerFilters((current) => current.some((value) => value.localeCompare(customer, undefined, { sensitivity: 'accent' }) === 0)
      ? current
      : [...current, customer])
  }

  function removeCustomerFilter(customer: string) {
    setCustomerFilters((current) => current.filter((value) => value !== customer))
  }

  async function downloadFilteredResults() {
    setExporting(true)
    setError(null)
    try {
      const response = await fetch(`/api/shipments/export?${queryParameters()}`, { credentials: 'include' })
      if (!response.ok) {
        const payload = await response.json().catch(() => null) as { message?: string } | null
        throw new Error(payload?.message ?? 'The filtered Shipping Status results could not be exported.')
      }
      const blob = await response.blob()
      const disposition = response.headers.get('content-disposition') ?? ''
      const filename = /filename\*?=(?:UTF-8''|")?([^";]+)/i.exec(disposition)?.[1]
        ? decodeURIComponent(/filename\*?=(?:UTF-8''|")?([^";]+)/i.exec(disposition)![1])
        : 'quality-shipping-results.xlsx'
      const url = URL.createObjectURL(blob)
      const link = document.createElement('a')
      link.href = url
      link.download = filename
      document.body.appendChild(link)
      link.click()
      link.remove()
      URL.revokeObjectURL(url)
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : 'The filtered Shipping Status results could not be exported.')
    } finally {
      setExporting(false)
    }
  }

  function renderAction(shipment: Shipment, compact = false) {
    const owner = actionOwner(shipment, canViewAssignment)
    const content = <><span className="action-owner-name">{owner.primary}</span><small>{owner.secondary}</small></>
    return canAssignShipment(shipment) ? (
      <button className={`action-owner ${owner.isUnassigned ? 'is-unassigned' : ''} ${compact ? 'compact' : ''}`} type="button" onClick={(event) => openAssignment(event, shipment)} aria-label={`Assign ${shipment.salesOrderNumber ?? `shipment ${shipment.id}`}. Current owner: ${owner.primary}`}>
        <UserRoundCheck size={15} aria-hidden="true" />
        <span>{content}</span>
      </button>
    ) : <div className={`action-owner readonly ${owner.isUnassigned ? 'is-unassigned' : ''} ${compact ? 'compact' : ''}`}><UserRoundCheck size={15} aria-hidden="true" /><span>{content}</span></div>
  }

  function renderCell(key: WorklistColumnKey, shipment: Shipment) {
    switch (key) {
      case 'status': return <td key={key}><span className={`status-badge ${shipment.isShipped ? 'shipped' : ''}`}>{shipment.status ?? 'Hidden'}</span></td>
      case 'salesOrderNumber': return <td className="sales-order-cell" key={key}><strong>{shipment.externalShipmentUrl && shipment.salesOrderNumber ? <a className="external-record-link" href={shipment.externalShipmentUrl} target="_blank" rel="noreferrer" onClick={(event) => event.stopPropagation()}><Highlight value={shipment.salesOrderNumber} query={deferredSearch} /><ExternalLink size={11} /></a> : <Highlight value={shipment.salesOrderNumber ?? 'Hidden'} query={deferredSearch} />}</strong></td>
      case 'qaArrivalDate': return <td key={key}>{formatDate(shipment.qaArrivalDate)}</td>
      case 'partNumber': return <td key={key}><Highlight value={shipment.partNumber ?? ''} query={deferredSearch} /></td>
      case 'purchaseOrderNumber': return <td key={key}><Highlight value={shipment.purchaseOrderNumber ?? ''} query={deferredSearch} /></td>
      case 'customer': return <td className="customer-cell" key={key}><Highlight value={shipment.customer ?? ''} query={deferredSearch} /></td>
      case 'quantity': return <td className="numeric" key={key}>{shipment.quantity?.toLocaleString() ?? '—'}</td>
      case 'dollarValue': return <td className="numeric" key={key}>{formatCurrency(shipment.dollarValue)}</td>
      case 'shipDate': return <td className="ship-by-cell" key={key}><strong>{formatDate(shipment.shipDate)}</strong><span className={`due-pill ${shipment.dueState.toLowerCase().replaceAll(' ', '-')}`}><span />{shipment.dueState}</span></td>
      case 'shippedAt': return <td key={key}>{shipment.isShipped ? formatShipDate(shipment.shippedAt) : null}</td>
      case 'holdReason': return <td className="long-cell" key={key}><Highlight value={shipment.holdReason ?? ''} query={deferredSearch} /></td>
      case 'sourceRequestedDate': return <td key={key}>{formatDate(shipment.sourceRequestedDate)}</td>
      case 'action': return <td className="action-cell" key={key}>{renderAction(shipment)}</td>
      case 'lastWorkedAt': return <td key={key}>{formatDate(shipment.lastWorkedAt)}</td>
      case 'comments': return <td className="long-cell" key={key}><Highlight value={shipment.comments ?? ''} query={deferredSearch} /></td>
      case 'queueAge': return <td key={key}><span className="queue-days">{ageInDays(shipment.createdAt)}d</span></td>
    }
  }

  function accepted(saved: Shipment) {
    setSelected(saved)
    setCreating(false)
    setEditing(false)
    setAssigning(false)
    setRefresh((value) => value + 1)
  }

  function created(saved: Shipment) {
    setSelected(null)
    setCreating(false)
    setEditing(false)
    setAssigning(false)
    setRefresh((value) => value + 1)
    if (saved.isShipped) setStatus('closed')
    setSuccessMessage(saved.isShipped ? 'Shipment saved to Closed Shipments' : 'Shipment successfully added')
    if (successTimer.current) clearTimeout(successTimer.current)
    successTimer.current = setTimeout(() => {
      setSuccessMessage(null)
      successTimer.current = null
    }, 3200)
  }

  function assignmentAccepted(saved: Shipment) {
    setSelected(assignmentOrigin === 'detail' ? saved : null)
    setAssigning(false)
    setRefresh((value) => value + 1)
  }

  return (
    <div className="view shipping-view">
      <section className="shipping-toolbar panel">
        <div className="toolbar-top">
          <div className="queue-view-summary">
            <span className="eyebrow">Live Worklist</span>
            <div className="queue-title-line"><h2>{status === 'open' ? 'Open Shipment Queue' : status === 'closed' ? 'Closed Shipments' : 'All Shipments'}</h2>{data && <span className="result-count">{data.total}</span>}</div>
            <p>{data ? status === 'open'
              ? `${attentionCount} need date attention${canViewAssignment ? ` · ${unassignedCount} need an owner` : ''}`
              : 'Searchable shipment history with full record details.'
              : 'Loading the shipment worklist...'}</p>
          </div>
          <div className="toolbar-actions-inline"><button className="button ghost" type="button" disabled={exporting} onClick={() => void downloadFilteredResults()}><Download size={15} /> {exporting ? 'Exporting...' : 'Export Results'}</button>{canCreate && <button className="button primary" type="button" onClick={() => setCreating(true)}><Plus size={15} /> Add Shipment</button>}</div>
        </div>
        <div className="filter-row">
          <label className="search-box"><Search size={16} /><span className="sr-only">Search Shipments</span><input type="search" value={search} onChange={(event) => setSearch(event.target.value)} placeholder="Search shipper, part, customer, action..." />{search && <button type="button" onClick={() => setSearch('')} aria-label="Clear search"><X size={14} /></button>}</label>
          <div className="segmented" aria-label="Shipment status"><button className={status === 'open' ? 'active' : ''} type="button" onClick={() => setStatus('open')}>Open</button><button className={status === 'closed' ? 'active' : ''} type="button" onClick={() => setStatus('closed')}>Closed</button>{canAll && <button className={status === 'all' ? 'active' : ''} type="button" onClick={() => setStatus('all')}>All</button>}</div>
          <label className="compact-select"><SlidersHorizontal size={15} /><span className="compact-select-label">Queue</span><select value={scope} onChange={(event) => setScope(event.target.value as typeof scope)} aria-label="Queue scope"><option value="mine">{canReviewUnassigned ? 'Mine + Unassigned' : 'My Queue'}</option>{canTeam && <option value="team">My Teams</option>}{canAll && <option value="all">All Shipments</option>}</select></label>
          <button className={`control-button ${filtersOpen || activeFilterCount ? 'active' : ''}`} type="button" onClick={() => setFiltersOpen((current) => !current)} aria-expanded={filtersOpen} aria-controls="shipping-filter-panel"><ListFilter size={15} /><span>Filters</span>{activeFilterCount > 0 && <b>{activeFilterCount}</b>}</button>
          {hasResettableState && <button className="control-button reset-control" type="button" onClick={resetFiltersAndSort}><RotateCcw size={14} /><span>Reset Filters</span></button>}
          <button className="control-button" type="button" disabled={savingLayout} onClick={() => void resetColumns()}><RotateCcw size={14} /><span>Reset Columns</span></button>
        </div>
        {filtersOpen && <section className="shipping-filter-panel" id="shipping-filter-panel" aria-label="Shipment filters">
          <div className="filter-panel-heading"><div><span className="eyebrow">Narrow The Worklist</span><strong>Filter Results</strong><p>Combine filters below. Customer selections match any chosen customer.</p></div></div>
          {visibleFields.has('customer') && <CustomerFilterCombobox options={customerOptions} selected={customerFilters} query={customerQuery} loading={customerOptionsLoading} onQueryChange={setCustomerQuery} onAdd={addCustomerFilter} onRemove={removeCustomerFilter} />}
          {visibleFields.has('status') && <label><span>Status</span><select value={shipmentStatusFilter} onChange={(event) => setShipmentStatusFilter(event.target.value)}><option value="">All Statuses</option>{visibleFields.has('shipDate') && <option value="__past_due__">Past Due</option>}{FILTER_STATUS_OPTIONS.map((option) => <option value={option} key={option}>{option}</option>)}</select></label>}
          {canViewAssignment && <label><span>Assigned To</span><select value={assigneeFilter} onChange={(event) => setAssigneeFilter(event.target.value)}><option value="">Anyone</option><option value="unassigned">Unassigned</option>{assignmentOptions?.groups.map((group) => <option value={`group:${group.id}`} key={`group-${group.id}`}>{group.name} Queue</option>)}{assignmentOptions?.users.map((candidate) => <option value={`user:${candidate.id}`} key={`user-${candidate.id}`}>{candidate.displayName}</option>)}</select></label>}
        </section>}
        {(deferredSearch.trim() || activeFilterCount > 0) && <p className="filter-summary" role="status"><Search size={13} /> Showing {data?.total ?? 0} filtered result{data?.total === 1 ? '' : 's'}{deferredSearch.trim() && <> for <mark>{deferredSearch.trim()}</mark></>}</p>}
      </section>

      {error && <p className="notice error"><AlertTriangle size={16} />{error}</p>}
      <section className="shipping-register panel" aria-busy={loading}>
        {loading && !data ? <div className="loading-panel" role="status">Loading Shipping Status...</div> : data?.items.length ? (<>
          <div className="shipping-table-wrap">
            <table className="shipping-table" style={{ minWidth: worklistColumns.reduce((sum, column) => sum + column.width, 44) }} aria-label={`${status === 'open' ? 'Open' : status === 'closed' ? 'Closed' : 'All'} shipments`}>
              <colgroup>{worklistColumns.map((column) => <col style={{ width: column.width }} key={column.key} />)}<col style={{ width: 44 }} /></colgroup>
              <thead><tr>{worklistColumns.map((column) => <th className={column.key === 'status' ? 'fixed-status-column' : undefined} aria-sort={sortKey === column.key ? sortDirection === 'asc' ? 'ascending' : 'descending' : 'none'} key={column.key} onDragOver={(event) => { if (column.key !== 'status') event.preventDefault() }} onDrop={() => moveColumn(column.key)}><span className="column-heading">{column.key !== 'status' && <span className="column-drag-handle" draggable onDragStart={() => { draggedColumn.current = column.key }} title={`Drag ${column.label} to reorder`} aria-label={`Drag ${column.label} to reorder`}><GripVertical size={12} /></span>}<button className="column-sort-button" type="button" onClick={() => toggleSort(column.key)}><span>{column.label}</span>{sortKey === column.key ? sortDirection === 'asc' ? <ArrowUp size={12} /> : <ArrowDown size={12} /> : <ArrowDownUp size={11} />}</button><span className="column-resize-handle" role="separator" aria-orientation="vertical" aria-label={`Resize ${column.label}`} onPointerDown={(event) => beginResize(event, column.key)} /></span></th>)}<th aria-label="Details" /></tr></thead>
              <tbody>{data.items.map((shipment) => (
                <tr className={`${shipment.dueState === 'Past due' ? 'past-due-row' : ''} ${shipment.isShipped ? 'shipped-row' : ''}`} key={shipment.id} onClick={() => openShipment(shipment)}>
                  {worklistColumns.map((column) => renderCell(column.key, shipment))}
                  <td><button className="row-open" type="button" onClick={(event) => { event.stopPropagation(); openShipment(shipment) }} aria-label={`Open details for ${shipment.salesOrderNumber ?? `shipment ${shipment.id}`}`}><ChevronRight size={16} /></button></td>
                </tr>
              ))}</tbody>
            </table>
          </div>
          <div className="shipping-card-list" aria-label={`${status === 'open' ? 'Open' : status === 'closed' ? 'Closed' : 'All'} shipments`}>
            {data.items.map((shipment) => (
              <article className={`shipping-card ${shipment.dueState === 'Past due' ? 'past-due' : ''}`} key={shipment.id}>
                <header><span className={`status-badge ${shipment.isShipped ? 'shipped' : ''}`}>{shipment.status ?? 'Status hidden'}</span><span className={`due-pill ${shipment.dueState.toLowerCase().replaceAll(' ', '-')}`}><span />{shipment.dueState}</span></header>
                <div className="shipping-card-identity"><strong><Highlight value={shipment.salesOrderNumber ?? `Shipment ${shipment.id}`} query={deferredSearch} /></strong><span><Highlight value={shipment.customer ?? 'Customer hidden'} query={deferredSearch} /> · <Highlight value={shipment.partNumber ?? 'Part hidden'} query={deferredSearch} /></span>{shipment.purchaseOrderNumber && <small>P.O. <Highlight value={shipment.purchaseOrderNumber} query={deferredSearch} /></small>}</div>
                <dl><div><dt>Ship By</dt><dd>{formatDate(shipment.shipDate)}</dd></div>{shipment.isShipped && visibleFields.has('shipDate') && <div><dt>Ship Date</dt><dd>{formatShipDate(shipment.shippedAt)}</dd></div>}<div><dt>Queue Age</dt><dd>{ageInDays(shipment.createdAt)} days</dd></div></dl>
                {(visibleFields.has('nextAction') || canViewAssignment || canAssignShipment(shipment)) && <div className="shipping-card-action"><span>Action</span>{renderAction(shipment, true)}</div>}
                <button className="shipping-card-details" type="button" onClick={() => openShipment(shipment)}>View Shipment Details <ChevronRight size={15} /></button>
              </article>
            ))}
          </div>
        </>
        ) : <div className="empty-state"><ClipboardList size={28} /><h3>{status === 'open' ? 'No Open Shipments In This Queue' : 'No Closed Shipments In This Queue'}</h3><p>Adjust the scope or search, or add a shipment if you have permission.</p></div>}
      </section>

      {selected && !editing && !assigning && !commentsOpen && <DetailDrawer shipment={selected} user={user} fields={fields} canViewAssignment={canViewAssignment} canAssign={canAssignShipment(selected)} onClose={() => setSelected(null)} onEdit={() => setEditing(true)} onAssign={() => { setAssignmentOrigin('detail'); setAssigning(true) }} onOpenComments={() => setCommentsOpen(true)} onUpdated={accepted} />}
      {selected && commentsOpen && <ShipmentCommentsDrawer shipment={selected} currentUser={user} canPost={fields.some((field) => field.key === 'comments' && field.canEdit)} onClose={closeComments} onMessageSent={() => setRefresh((value) => value + 1)} />}
      {creating && <ShipmentForm fields={fields} assignmentOptions={assignmentOptions} canSave={canCreate} onClose={() => setCreating(false)} onSaved={created} />}
      {editing && selected && <ShipmentForm shipment={selected} fields={fields} canSave={canEdit} onClose={() => setEditing(false)} onSaved={accepted} />}
      {assigning && selected && <AssignmentDialog shipment={selected} onClose={closeAssignment} onSaved={assignmentAccepted} />}
      {successMessage && <div className="shipment-success-toast" role="status" aria-live="polite"><CheckCircle2 size={17} /><span>{successMessage}</span><button type="button" onClick={() => setSuccessMessage(null)} aria-label="Dismiss success message"><X size={14} /></button></div>}
    </div>
  )
}
