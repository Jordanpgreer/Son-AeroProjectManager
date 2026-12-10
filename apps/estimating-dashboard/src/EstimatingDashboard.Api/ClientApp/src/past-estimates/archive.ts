export interface PastEstimateRow {
  id: string
  quoteNumber: number
  customer: string | null
  contact: string | null
  contactEmail: string | null
  priority: string | null
  estimator: string | null
  salesPerson: string | null
  outcome: string | null
  rfqReference: string | null
  rfqDueDate: string | null
  totalValue: number | null
  currency: string | null
  partNumbers: string[]
  partSearchMatches: { partNumber: string | null; revision: string | null; description: string | null }[]
}

export interface ArchiveList {
  items: PastEstimateRow[]
  totalCount: number
  page: number
  pageSize: number
}

export interface ArchiveFilters {
  outcomes: string[]
  customers: string[]
  estimators: string[]
  salesPeople: string[]
}

export const pastEstimateOutcomes = ['Sent', 'Won', 'Lost'] as const

export function normalizeArchiveHash(hash: string) {
  const [path, query] = hash.split('?')
  if (path !== '#/past-estimates') return hash
  const params = new URLSearchParams(query)
  const requested = params.get('outcome')
  if (requested === null) return hash
  const outcome = pastEstimateOutcomes.find(value => value.toLowerCase() === requested.trim().toLowerCase())
  if (outcome === requested) return hash
  return archiveLink(params, outcome ? { outcome } : { outcome: null, page: null })
}

export interface ArchiveVersion {
  id: number
  label: string
  sourceRevision: string | null
  isCurrent: boolean
  isFinal: boolean
  capturedUtc: string
  revisionDate?: string | null
}

interface ArchivedPart {
  id: string
  number: string | null
  revision: string | null
  description: string | null
  leadTime: string | null
  unit: string | null
  quantity: number | null
  unitPrice: number | null
  total: number | null
  tiers: ArchivedPriceTier[]
  baseTier?: ArchivedPriceTier | null
}

interface ArchivedPriceTier {
  quantity: number | null
  unitPrice: number | null
  showOnPdf?: boolean | null
}

interface ArchivedFee {
  id: string
  name: string | null
  description: string | null
  quantity: number | null
  unitPrice: number | null
  total: number | null
  partLineId: string | null
}

export interface ArchiveDetail {
  id: string
  versionId: number
  versionLabel: string
  sourceRevision: string | null
  isCurrent: boolean
  capturedUtc: string
  versions: ArchiveVersion[]
  document: {
    quoteNumber: number
    customer: string | null
    salesPerson: string | null
    estimator: string | null
    outcome: string | null
    rfqReference: string | null
    receivedDate: string | null
    assignedDate: string | null
    completedDate: string | null
    dueDate: string | null
    totalCurrency: string | null
    total: number | null
    currency: string | null
    contact: string | null
    customerNotes: string | null
    quotedDate: string | null
    closedDate: string | null
    expirationDate: string | null
    revision: string | null
    priority?: string | null
    createdUtc?: string | null
    modifiedUtc?: string | null
    presentation?: {
      subtotal?: number | null
      showItemPrices?: boolean | null
      showTotal?: boolean | null
      paymentTerms?: string | null
      billingAddress?: string | null
      shippingAddress?: string | null
      shippingMethod?: string | null
    } | null
    parts: ArchivedPart[]
    fees: ArchivedFee[]
  }
}

export function archiveLink(params: URLSearchParams, changes: Record<string, string | null>) {
  const next = new URLSearchParams(params)
  for (const [key, value] of Object.entries(changes)) {
    if (value) next.set(key, value)
    else next.delete(key)
  }
  return '#/past-estimates' + (next.size ? '?' + next.toString() : '')
}

export function revisionPdfUrl(sourceId: string, versionId: number, download = false) {
  const query = new URLSearchParams({ versionId: String(versionId) })
  if (download) query.set('download', 'true')
  return '/api/past-estimates/' + encodeURIComponent(sourceId) + '/revision.pdf?' + query
}

export function quoteRevisionName(value: string | null | undefined) {
  const source = value?.trim() ?? ''
  return /^(?:[A-Z]{1,3}|[a-z]{1,2}|[a-zA-Z]?\d+(?:[.-]\d+)*[a-zA-Z]?)$/.test(source) && source !== 'REV'
    ? 'Rev ' + source : source
}

export function revisionOptions(versions: ArchiveVersion[]) {
  const options = versions.map((version, index) => {
    const marker = version.isCurrent ? (version.isFinal ? 'Final' : 'Latest') : ''
    const position = versions.length - index
    const name = quoteRevisionName(version.sourceRevision) || (marker ? '' : `Saved version ${position}`)
    const date = version.revisionDate ? dateLabel(version.revisionDate) : ''
    const label = [marker, name, date].filter(Boolean).join(' · ')
    return { version, marker, name, date, label, position }
  })
  const labels = new Set<string>()
  const repeated = new Set<string>()
  for (const { label } of options) {
    if (labels.has(label)) repeated.add(label)
    labels.add(label)
  }
  return options.map(option => {
    const distinction = repeated.has(option.label) ? `Saved version ${option.position}` : ''
    return { ...option, distinction, label: [option.label, distinction].filter(Boolean).join(' · ') }
  })
}

export function money(value: number | null, currency: string | null) {
  if (value == null) return '—'
  if (currency && /^[A-Z]{3}$/.test(currency)) {
    return value.toLocaleString('en-US', { style: 'currency', currency, maximumFractionDigits: 8 })
  }
  return value.toLocaleString('en-US', { maximumFractionDigits: 8 }) + (currency ? ' ' + currency : '')
}

export function dateLabel(value: string | null) {
  if (!value) return '—'
  const match = /^(\d{4})-(\d{2})-(\d{2})/.exec(value)
  return match ? match[2] + '/' + match[3] + '/' + match[1] : value
}
