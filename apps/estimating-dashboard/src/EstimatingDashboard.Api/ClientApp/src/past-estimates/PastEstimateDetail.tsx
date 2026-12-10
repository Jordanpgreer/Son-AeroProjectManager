import { CalendarDays, ChevronDown, ChevronRight, Download, FileText, List } from 'lucide-react'
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { archiveLink, quoteRevisionName, revisionOptions, revisionPdfUrl, type ArchiveDetail } from './archive'
import { useArchiveRequest } from './useArchiveRequest'
import PastEstimateRevisionFiles from '../PastEstimateRevisionFiles'
import PastEstimatePricing from './PastEstimatePricing'
import RevisionPreview from './RevisionPreview'
import RevisionImport from './RevisionImport'

function RecordSection({ title, children }: { title: string; children: ReactNode }) {
  return <details className="pe-record-panel" open>
    <summary><h3>{title}</h3><ChevronDown size={15} aria-hidden="true" /></summary>
    {children}
  </details>
}

function Field({ label, value }: { label: string; value: ReactNode }) {
  return <div><dt>{label}</dt><dd>{value || '—'}</dd></div>
}

const dateFormat = new Intl.DateTimeFormat('en-US', { month: 'short', day: 'numeric', year: 'numeric', timeZone: 'UTC' })
function recordDate(value: string | null | undefined) {
  if (!value) return '—'
  const date = new Date(value.slice(0, 10) + 'T00:00:00Z')
  return Number.isNaN(date.valueOf()) ? value : dateFormat.format(date)
}

function DateField({ label, value }: { label: string; value: string | null }) {
  return <Field label={label} value={value && <span className="pe-record-date"><CalendarDays size={14} aria-hidden="true" />{recordDate(value)}</span>} />
}

function QuoteRevision({ detail, params }: { detail: ArchiveDetail; params: URLSearchParams }) {
  const options = revisionOptions(detail.versions)
  const selected = options.find(option => option.version.id === detail.versionId)
  if (!selected) return null
  const selectable = options.length > 1
  return <div className="pe-quote-revision" data-selectable={selectable}>
    <span className="pe-revision-face" aria-hidden={selectable || undefined}>
      {selected.marker && <span className="pe-revision-marker" data-final={selected.version.isFinal}>{selected.marker}</span>}
      {selected.name && <strong>{selected.name}</strong>}
      {selected.date && <span className="pe-revision-date">{selected.date}</span>}
      {selected.distinction && <small>{selected.distinction}</small>}
      {selectable && <ChevronDown size={15} aria-hidden="true" />}
    </span>
    {selectable && <select className="pe-revision-select" aria-label="Quote revision" value={detail.versionId} onChange={event => {
      const next = options.find(option => String(option.version.id) === event.target.value)
      if (next) window.location.hash = archiveLink(params, { version: next.version.isCurrent ? null : String(next.version.id) })
    }}>
      {options.map(option => <option value={option.version.id} key={option.version.id}>{option.label}</option>)}
    </select>}
  </div>
}

export default function PastEstimateDetail({ params, quote, canUpload }: { params: URLSearchParams; quote: string; canUpload: boolean }) {
  const version = params.get('version')
  const url = '/api/past-estimates/' + encodeURIComponent(quote) + (version ? '?versionId=' + encodeURIComponent(version) : '')
  const request = useArchiveRequest<ArchiveDetail>(url)
  const detail = request.data
  const doc = detail?.document
  const heading = useRef<HTMLHeadingElement>(null)
  const [showPreview, setShowPreview] = useState(false)
  const revision = quoteRevisionName(doc?.revision || detail?.sourceRevision)
  useEffect(() => { if (detail) heading.current?.focus({ preventScroll: true }) }, [detail])

  return <section className="quote-dashboard-page qd-dashboard pe-page pe-record">
    <header className="pe-record-heading">
      <div className="pe-record-identity">
        <a href={archiveLink(params, { quote: null, version: null })} className="pe-back">Past estimates</a>
        {detail && doc && <>
          <ChevronRight size={15} aria-hidden="true" />
          <h2 ref={heading} tabIndex={-1}>Quote #{doc.quoteNumber}{revision && <span> {revision}</span>}</h2>
        </>}
      </div>
      {detail && doc && <div className="pe-revision-bar">
          <QuoteRevision detail={detail} params={params} />
          <div className="pe-record-views" role="group" aria-label="Quote view">
            <button type="button" aria-pressed={!showPreview} onClick={() => setShowPreview(false)}><List size={15} aria-hidden="true" />Details</button>
            <button type="button" aria-pressed={showPreview} onClick={() => setShowPreview(true)}><FileText size={15} aria-hidden="true" />View revision</button>
          </div>
          <a className="pe-download" href={revisionPdfUrl(detail.id, detail.versionId, true)} download>
            <Download size={16} aria-hidden="true" />Download PDF</a>
      </div>}
    </header>
    {request.error ? <div className="qd-empty qd-table-card" role="alert">{request.error}<button className="qd-secondary-button" onClick={request.retry}>Retry</button></div>
      : !detail || !doc ? <div className="qd-empty qd-table-card" role="status">Loading quote details…</div>
      : <>
        {showPreview ? <RevisionPreview key={`preview-${detail.versionId}`} url={revisionPdfUrl(detail.id, detail.versionId)}
          title={`Quote ${doc.quoteNumber}${revision ? ' · ' + revision : ''} PDF preview`} /> :
        <div className="pe-record-columns" key={detail.versionId}>
          <div className="pe-record-stack">
            <RecordSection title="Details"><dl className="pe-record-fields">
              <Field label="Customer" value={doc.customer} />
              <Field label="Status" value={doc.outcome && <span className="pe-status-chip" data-outcome={doc.outcome}><i aria-hidden="true" />{doc.outcome}</span>} />
              <Field label="Currency" value={doc.currency} />
              <Field label="Priority" value={doc.priority} />
              <Field label="Salesperson" value={doc.salesPerson} />
              <Field label="Customer contact" value={doc.contact} />
            </dl></RecordSection>
            <PastEstimatePricing doc={doc} />
            {doc.customerNotes && <RecordSection title="Note to customer"><p className="pe-notes">{doc.customerNotes}</p></RecordSection>}
          </div>
          <div className="pe-record-stack">
            <RecordSection title="Deliverables timeline"><dl className="pe-record-fields pe-timeline-fields">
              <DateField label="Quoted" value={doc.quotedDate} />
              <DateField label="Expiration" value={doc.expirationDate} />
              <DateField label="Closed" value={doc.closedDate} />
            </dl></RecordSection>
            <RecordSection title="RFQ & estimating"><dl className="pe-record-fields">
              <Field label="RFQ reference" value={doc.rfqReference} />
              <Field label="Estimator" value={doc.estimator} />
              <DateField label="RFQ received" value={doc.receivedDate} />
              <DateField label="RFQ due" value={doc.dueDate} />
              <DateField label="Assigned to estimating" value={doc.assignedDate} />
              <DateField label="Estimating completed" value={doc.completedDate} />
            </dl></RecordSection>
            <PastEstimateRevisionFiles quoteId={detail.id} />
          </div>
        </div>}
        {canUpload && !showPreview && <RevisionImport sourceId={detail.id} onImported={request.refresh} />}
      </>}
  </section>
}
